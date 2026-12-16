using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework.Graphics;

namespace ReboundGuard
{
    // Per-frame garbage in client rendering, removed with identical results (Settings.ReduceRenderAllocations,
    // live switch). Each site is shape-checked; an unknown shape leaves that method untouched.
    //
    // 1. LightManager.UpdateObstructVision (line-of-sight shadows, every frame):
    //        graphics.DrawUserPrimitives(..., ShadowVertices.ToArray(), 0, ShadowVertices.Count / 3, ...)
    //    and the same for PenumbraVertices. DrawUserPrimitives reads exactly primitiveCount*3 vertices from
    //    offset 0 and does not keep the array, so the list's own backing array (same first Count elements)
    //    draws the same triangles. Measured on a player PC: this method allocated ~4 MB/s.
    // 2. Ragdoll.Draw: LimbJoints.ForEach(j => j.Draw(spriteBatch)) builds an Action and boxes the array
    //    enumerator for every character every draw. Replaced by a plain loop over the same array in the
    //    same order calling the same lambda body (LimbJoint.Draw(spriteBatch)); spriteBatch is read from the
    //    method's own closure object, which vanilla already created.
    // 3. Limb.Draw (tint-mask shader parameters of every human limb, every draw): five
    //    `parameters["name"] = (object)floatValue` writes box a float each time. When the dictionary already
    //    holds a float with the same bits under that key, the existing box is kept (same value, nothing
    //    compares the boxes); otherwise it is written as before.
    public static class RenderAllocationFixes
    {
        internal static bool Installed;
        private static long losArrays, jointLoops, floatsReused, floatsWritten;
        private static FieldInfo closureSpriteBatch;
        private static Func<object, SpriteBatch> readSpriteBatch;

        private static class Backing<T>
        {
            internal static readonly AccessTools.FieldRef<List<T>, T[]> Items = AccessTools.FieldRefAccess<List<T>, T[]>("_items");
        }

        internal static void Install(Harmony harmony)
        {
            Reset();
            if (!Settings.Wanted(Settings.ReduceRenderAllocations) || !GameVersions.AllowsShapeValidatedPatches(GameVersions.Current)) return;
            var parts = new List<string>();
            MethodInfo los = AccessTools.Method(typeof(Barotrauma.Lights.LightManager), "UpdateObstructVision");
            MethodInfo ragdollDraw = AccessTools.GetDeclaredMethods(typeof(Ragdoll)).FirstOrDefault(m => m.Name == "Draw" && m.GetParameters().Length == 3);
            MethodInfo limbDraw = AccessTools.GetDeclaredMethods(typeof(Limb)).FirstOrDefault(m => m.Name == "Draw" && m.GetParameters().Length == 4);
            void Try(string name, MethodInfo target, string transpiler)
            {
                if (target == null) { Plugin.Log("render allocation fix skipped (" + name + "): method not found"); return; }
                if (PatchSafety.HasForeignPatch(target)) { Plugin.Log("render allocation fix skipped (" + name + "): other patch on it"); return; }
                try { harmony.Patch(target, transpiler: new HarmonyMethod(typeof(RenderAllocationFixes), transpiler)); parts.Add(name); }
                catch (Exception e) { Plugin.Log("render allocation fix not installed (" + name + "): " + e.GetType().Name + ": " + e.Message); }
            }
            Try("line-of-sight vertices", los, nameof(LosTranspiler));
            if (los != null && parts.Count > 0)
            {
                try { ShadowBatch.Install(harmony,los); }
                catch (Exception ex) { Plugin.Log("shadow batch disabled: " + ex.Message); }
            }
            Try("ragdoll joints", ragdollDraw, nameof(RagdollTranspiler));
            Try("limb tint parameters", limbDraw, nameof(LimbTranspiler));
            Installed = parts.Count > 0;
            if (Installed) Plugin.Log("render allocation fixes installed: " + string.Join(", ", parts));
        }

        // ---- 1. line-of-sight vertex arrays ----
        public static IEnumerable<CodeInstruction> LosTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            // Matched by name: List<VertexPositionColor>.ToArray / List<VertexPositionTexture>.ToArray (MonoGame types).
            static Type ListElement(CodeInstruction c) => c.operand is MethodInfo m && m.Name == "ToArray" && m.DeclaringType is Type t &&
                t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>) ? t.GetGenericArguments()[0] : null;
            int shadow = 0, penumbra = 0;
            for (int i = 0; i < code.Count; i++)
            {
                Type element = ListElement(code[i]);
                if (element == null) continue;
                if (element.FullName == "Microsoft.Xna.Framework.Graphics.VertexPositionColor") { Redirect(code, i, element); shadow++; }
                else if (element.FullName == "Microsoft.Xna.Framework.Graphics.VertexPositionTexture") { Redirect(code, i, element); penumbra++; }
            }
            if (shadow != 1 || penumbra != 1) throw new InvalidOperationException("unknown UpdateObstructVision IL (ToArray " + shadow + "/" + penumbra + ")");
            // each array must go straight into DrawUserPrimitives (not stored anywhere)
            return code;
        }
        private static void Redirect(List<CodeInstruction> code, int i, Type element)
        {
            // The array must flow straight into DrawUserPrimitives: within the remaining arguments (offset, Count / 3,
            // vertex declaration) nothing may store a value or call anything but property getters.
            int next = i + 1;
            for (; next < code.Count && next <= i + 12; next++)
            {
                CodeInstruction c = code[next];
                if (c.IsStloc() || c.opcode == OpCodes.Stfld || c.opcode == OpCodes.Stsfld || c.Branches(out _)) break;
                if (c.operand is MethodInfo m && (m.Name == "DrawUserPrimitives" || !m.Name.StartsWith("get_", StringComparison.Ordinal))) break;
            }
            if (next >= code.Count || !(code[next].operand is MethodInfo call) || call.Name != "DrawUserPrimitives")
                throw new InvalidOperationException("ToArray result not passed to DrawUserPrimitives");
            code[i].opcode = OpCodes.Call;
            code[i].operand = AccessTools.Method(typeof(RenderAllocationFixes), nameof(VertexArray)).MakeGenericMethod(element);
        }
        // Same first Count elements as list.ToArray(); the draw call reads only those.
        public static T[] VertexArray<T>(List<T> list)
        {
            if (!Settings.ReduceRenderAllocations || list.Count == 0) return list.ToArray();
            losArrays++;
            return Backing<T>.Items(list);
        }

        // ---- 2. ragdoll joint loop ----
        public static IEnumerable<CodeInstruction> RagdollTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            int site = -1;
            for (int i = 2; i < code.Count; i++)
            {
                if (!(code[i].operand is MethodInfo m) || m.Name != "ForEach" || !m.IsGenericMethod || m.GetGenericArguments()[0] != typeof(LimbJoint)) continue;
                if (code[i - 1].opcode != OpCodes.Newobj || code[i - 2].opcode != OpCodes.Ldftn || !(code[i - 2].operand is MethodInfo lambda)) continue;
                if (site >= 0) throw new InvalidOperationException("more than one LimbJoints.ForEach");
                // lambda body must be exactly: ldarg.1; ldarg.0; ldfld spriteBatch; callvirt LimbJoint.Draw(SpriteBatch); ret
                var body = PatchProcessor.GetOriginalInstructions(lambda).Where(x => x.opcode != OpCodes.Nop).ToList();
                if (body.Count != 5 || body[0].opcode != OpCodes.Ldarg_1 || body[1].opcode != OpCodes.Ldarg_0 || body[2].opcode != OpCodes.Ldfld ||
                    !(body[2].operand is FieldInfo field) || field.FieldType.FullName != typeof(SpriteBatch).FullName || field.DeclaringType != lambda.DeclaringType ||
                    !(body[3].operand is MethodInfo draw) || draw.DeclaringType != typeof(LimbJoint) || draw.Name != "Draw" || draw.GetParameters().Length != 1 || body[4].opcode != OpCodes.Ret)
                    throw new InvalidOperationException("unknown joint draw lambda");
                closureSpriteBatch = field;
                site = i;
            }
            if (site < 0) throw new InvalidOperationException("LimbJoints.ForEach not found");
            // stack before: joints, closure  ->  call DrawJoints(joints, closure)
            code[site - 2].opcode = OpCodes.Nop; code[site - 2].operand = null;
            code[site - 1].opcode = OpCodes.Nop; code[site - 1].operand = null;
            code[site].opcode = OpCodes.Call; code[site].operand = AccessTools.Method(typeof(RenderAllocationFixes), nameof(DrawJoints));
            var getter = new DynamicMethod("ReadSpriteBatch", typeof(SpriteBatch), new[] { typeof(object) }, typeof(RenderAllocationFixes).Module, true);
            var il = getter.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Castclass, closureSpriteBatch.DeclaringType); il.Emit(OpCodes.Ldfld, closureSpriteBatch); il.Emit(OpCodes.Ret);
            readSpriteBatch = (Func<object, SpriteBatch>)getter.CreateDelegate(typeof(Func<object, SpriteBatch>));
            return code;
        }
        // Same as joints.ForEach(j => j.Draw(closure.spriteBatch)): foreach over the same sequence, same order.
        public static void DrawJoints(IEnumerable<LimbJoint> joints, object closure)
        {
            SpriteBatch spriteBatch = readSpriteBatch(closure);
            if (Settings.ReduceRenderAllocations && joints is LimbJoint[] array)
            {
                jointLoops++;
                for (int i = 0; i < array.Length; i++) array[i].Draw(spriteBatch);
                return;
            }
            foreach (LimbJoint joint in joints) joint.Draw(spriteBatch); // null still throws like the original foreach
        }

        // ---- 3. limb tint shader parameters ----
        public static IEnumerable<CodeInstruction> LimbTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            MethodInfo setItem = AccessTools.PropertySetter(typeof(Dictionary<string, object>), "Item");
            int sites = 0;
            for (int i = 0; i + 1 < code.Count; i++)
            {
                if (code[i].opcode != OpCodes.Box || !Equals(code[i].operand, typeof(float)) || !code[i + 1].Calls(setItem)) continue;
                code[i].opcode = OpCodes.Nop; code[i].operand = null;
                code[i + 1].opcode = OpCodes.Call; code[i + 1].operand = AccessTools.Method(typeof(RenderAllocationFixes), nameof(SetFloat));
                sites++;
            }
            if (sites == 0 || sites > 8) throw new InvalidOperationException("unknown Limb.Draw shader parameter IL (" + sites + " float writes)");
            return code;
        }
        // Same dictionary contents as parameters[key] = (object)value.
        public static void SetFloat(Dictionary<string, object> parameters, string key, float value)
        {
            if (Settings.ReduceRenderAllocations && parameters.TryGetValue(key, out object old) && old is float f &&
                BitConverter.SingleToInt32Bits(f) == BitConverter.SingleToInt32Bits(value)) { floatsReused++; return; }
            floatsWritten++;
            parameters[key] = value;
        }

        internal static string Report()
        {
            MetricsCsv.Record("render_allocations_avoided", losArrays + jointLoops + floatsReused);
            string text = "render allocation fixes: installed=" + Installed + "; los_arrays_reused=" + losArrays + "; joint_loops=" + jointLoops +
                "; tint_floats_reused=" + floatsReused + "; tint_floats_written=" + floatsWritten;
            losArrays = jointLoops = floatsReused = floatsWritten = 0;
            return ShadowBatch.Installed ? text + ShadowBatch.Window() : text;
        }
        internal static void Reset() { ShadowBatch.Reset(); Installed = false; losArrays = jointLoops = floatsReused = floatsWritten = 0; }
    }
}
