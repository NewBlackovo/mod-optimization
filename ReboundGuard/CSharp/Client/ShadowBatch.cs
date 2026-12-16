using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Barotrauma.Lights;
using HarmonyLib;
using Microsoft.Xna.Framework.Graphics;

namespace ReboundGuard
{
    // Only the two consecutive per-hull copy loops are bypassed. The original
    // still computes all vertices and controls visibility, order and drawing.
    public static class ShadowBatch
    {
        private const string Audited = "SE8123264357AF1D0DF2C046E27DF9C992B1E6D93F90912CD22C6DB7A8274EEAD";
        private static PatchSafety.Watch guard;
        private const int MinimumCandidates = 256;
        private static long hits, fallback, smallGroups, eligibleGroups, blockedGroups;
        private static bool matched;
        internal static bool Installed;
        internal static void Install(Harmony harmony, MethodInfo target)
        {
            if (!Settings.LabShadowBatches) return;
            Type hull = typeof(ConvexHull);
            var check = new PatchSafety.Watch(target,
                AccessTools.PropertyGetter(hull, "ShadowVertices"), AccessTools.PropertyGetter(hull, "PenumbraVertices"),
                AccessTools.PropertyGetter(hull, "ShadowVertexCount"), AccessTools.PropertyGetter(hull, "PenumbraVertexCount"));
            if (target == null || GameVersions.Current != new Version(1,15,38,1) ||
                SemanticFingerprint.Of(target) != Audited || check.Foreign())
            {
                Plugin.Log("shadow batch: native loop (version, fingerprint or patch)");
                return;
            }
            matched = false;
            harmony.Patch(target, transpiler: new HarmonyMethod(typeof(ShadowBatch), nameof(Insert)));
            if (!matched) { Plugin.Log("shadow batch: native loop (unrecognized IL)"); return; }
            guard = check;
            Installed = true;
            Plugin.Log("shadow batch: guarded copy branch installed");
        }

        public static IEnumerable<CodeInstruction> Insert(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = instructions.ToList();
            int i = code.FindIndex(c => c.operand is MethodInfo m && m.DeclaringType == typeof(ConvexHull) && m.Name == "CalculateLosVertices");
            // The audited second hull enumeration follows both vertex-list clears.
            int loop = i - 30;
            if (loop < 5 || i + 36 >= code.Count ||
                !code[loop-1].IsLdloc() ||
                !code[loop].Calls(AccessTools.Method(typeof(List<ConvexHull>), "GetEnumerator", Type.EmptyTypes)) ||
                code[loop].labels.Count != 0 || code[loop].blocks.Count != 0 ||
                !code[loop-4].Calls(AccessTools.Method(typeof(List<VertexPositionColor>), "Clear")) ||
                !code[loop-2].Calls(AccessTools.Method(typeof(List<VertexPositionTexture>), "Clear")) ||
                code[i+4].opcode != OpCodes.Ldsfld || code[i+21].opcode != OpCodes.Ldsfld ||
                !(code[i+4].operand is FieldInfo shadows) || shadows.FieldType != typeof(List<VertexPositionColor>) ||
                !(code[i+21].operand is FieldInfo edges) || edges.FieldType != typeof(List<VertexPositionTexture>) ||
                !code[i+5].IsLdloc() || !code[i+22].IsLdloc() || !Equals(code[i+5].operand, code[i+22].operand) ||
                code[i+17].opcode != OpCodes.Blt_S && code[i+17].opcode != OpCodes.Blt ||
                code[i+34].opcode != OpCodes.Blt_S && code[i+34].opcode != OpCodes.Blt ||
                !(code[i+36].operand is MethodInfo next) || next.Name != "MoveNext" ||
                code.Skip(i+1).Take(35).Any(c => c.blocks.Count != 0))
                return code;
            var useBatch = generator.DeclareLocal(typeof(bool));
            var native = generator.DefineLabel();
            code[i+1].labels.Add(native);
            var done = generator.DefineLabel();
            code[i+35].labels.Add(done);
            code.InsertRange(i+1,new [] {
                new CodeInstruction(OpCodes.Ldloc,useBatch), new CodeInstruction(OpCodes.Brfalse,native),
                new CodeInstruction(OpCodes.Ldsfld,shadows), new CodeInstruction(OpCodes.Ldsfld,edges),
                new CodeInstruction(code[i+5].opcode,code[i+5].operand),
                new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(ShadowBatch),nameof(TryAppend))),
                new CodeInstruction(OpCodes.Brtrue,done)
            });
            // Keep the original List on the stack for GetEnumerator. The decision
            // is local to this enumeration, including nested or re-entrant draws.
            code.InsertRange(loop, new [] {
                new CodeInstruction(OpCodes.Dup),
                new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(ShadowBatch),nameof(ShouldBatch))),
                new CodeInstruction(OpCodes.Stloc,useBatch)
            });
            matched = true;
            return code;
        }

        public static bool ShouldBatch(List<ConvexHull> candidates)
        {
            if (candidates == null || guard == null || !Settings.LabShadowBatches || !Settings.ReduceRenderAllocations)
                return false;
            // Candidate count is an upper bound. The engine still performs all
            // original intersection checks and calculates every required vertex.
            if (candidates.Count < MinimumCandidates) { smallGroups++; return false; }
            if (guard.Foreign()) { blockedGroups++; return false; }
            eligibleGroups++;
            return true;
        }

        public static bool TryAppend(List<VertexPositionColor> shadows, List<VertexPositionTexture> edges, ConvexHull hull)
        {
            if (guard == null || hull == null || shadows == null || edges == null || !Settings.LabShadowBatches || !Settings.ReduceRenderAllocations) return false;
            var a = hull.ShadowVertices;
            var b = hull.PenumbraVertices;
            int n = hull.ShadowVertexCount, m = hull.PenumbraVertexCount;
            // Validate BOTH sides before appending either. Never retry after a write.
            if (a == null || b == null || (uint)n > (uint)a.Length || (uint)m > (uint)b.Length)
            { fallback++; return false; }
            if (n != 0) shadows.AddRange(a.AsSpan(0,n));
            if (m != 0) edges.AddRange(b.AsSpan(0,m));
            hits++;
            return true;
        }
        internal static string Window()
        {
            string text = "; shadow_batches=" + hits + "; shadow_invalid=" + fallback
                + "; shadow_groups_small=" + smallGroups + "; shadow_groups_eligible=" + eligibleGroups
                + "; shadow_groups_blocked=" + blockedGroups;
            hits = fallback = smallGroups = eligibleGroups = blockedGroups = 0;
            return text;
        }
        internal static void Reset() { guard = null; matched = Installed = false; hits = fallback = smallGroups = eligibleGroups = blockedGroups = 0; }
    }
}
