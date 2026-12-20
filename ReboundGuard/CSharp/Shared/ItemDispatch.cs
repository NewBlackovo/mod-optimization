using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using Barotrauma;
using HarmonyLib;
using Label = System.Reflection.Emit.Label;

namespace ReboundGuard
{
    // IsActive and IsInRemoveQueue are writable fields. A list assembled at
    // step start can miss a wakeup from the preceding item, a wire or Lua.
    // Read the live flag at each cursor, in native list order.
    internal static class ItemDispatch
    {
        internal static bool Installed;
        internal static long Attempts, Hits;
        private static FeatureGate gate;
        private static MethodInfo loop, priority;

        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.ScheduleActiveItems)) return;
            loop = AccessTools.DeclaredMethod(typeof(MapEntity), "UpdateAll");
            var update = AccessTools.DeclaredMethod(typeof(Item), "Update", new[] { typeof(float), typeof(Camera) });
            if (loop == null || !Compatible()) { Plugin.Log("live item dispatch: native (competing map update)"); return; }
            gate = FeatureGate.Prepare("live item dispatch",
                FeatureGate.Audited(loop, "S72451C79D680869EE94E01AB907C5AF5B8ABE231A0D39C62D812671D95A06F78",
                    "SCA49053D34DF958DDA04CD7F920C8FC2122CFD5986AA68EC61AE6450BC887BBE") &&
                FeatureGate.Audited(update, "SFE7A0A0E520699A5CE0758EA191A989A6D7A71DF10F091D325C77AC7302156C1",
                    "S78E1566B8F091E2BB3CA421159D2309C15BFB00AEE423E3A2488C169C246DC73"), update);
            if (gate == null) return;
            harmony.Patch(loop, transpiler: new HarmonyMethod(typeof(ItemDispatch), nameof(Rewrite)) { priority = Priority.Last });
            gate.Activate(value => Installed = value);
        }

        // LuaCs's priority prefix either returns true or runs its own loop.
        // We only transform the former, never the priority service itself.
        private static bool Compatible()
        {
            var patches = Harmony.GetPatchInfo(loop);
            if (patches == null) return true;
            foreach (var patch in patches.Prefixes)
            {
                if (patch.owner == Plugin.HarmonyId) continue;
                if (patch.owner != "LuaCsForBarotrauma.UpdatePriority") return false;
                // Inspect the registered prefix, not a same-named type in a
                // different assembly load context.
                var pre = patch.PatchMethod;
                if (pre == null) return false;
                if (pre == priority) continue;
                if (pre.Name != "MapEntity_UpdateAll_Pre" || pre.DeclaringType?.FullName != "Barotrauma.LuaCs.UpdatePriorityService" ||
                    !FeatureGate.Audited(pre, "SA41FE4B0E94DE7364E3BD6CE6D96DA8CA610B39E851D88DE3C2AB528B59C4EF1",
                        "S94E44C8811FB9C2C3AC31DA8ABB43AAF043ADDD24AD67F91D9AFC7A3DB619D8B")) return false;
                priority = pre;
            }
            return !PatchSafety.Foreign(patches.Postfixes) && !PatchSafety.Foreign(patches.Transpilers) &&
                   !PatchSafety.Foreign(patches.Finalizers) && !PatchSafety.Foreign(patches.ILManipulators);
        }

        private static bool Enabled()
        {
            if (!Installed || !Settings.ScheduleActiveItems || (ItemSamples.Installed && CaptureProfiler.Items != null) || Thread.CurrentThread != GameMain.MainThread)
                return false;
            // Sampling chooses an implementation only. It never decides which
            // items update. Leave dense steps on the untouched native loop.
            Attempts++;
            var source = Item.ItemList;
            int stride = source.Count / 32;
            if (stride < 8) return false;
            int inactive = 0;
            for (int i = 0, at = stride / 2; i < 32; i++, at += stride)
                if (source[at] is Item x && !x.IsActive) inactive++;
            if (inactive < 16 || !gate.Allow(true)) return false;
            if (Compatible()) { Hits++; return true; }
            gate.Retire("competing map update");
            return false;
        }

        private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = instructions.ToList();
            int i = code.FindIndex(op => op.LoadsField(AccessTools.Field(typeof(Item), "ItemList")));
            int previous = GameVersions.IsServer ? 0 : 1;
            if (i < 1 || i + 21 >= code.Count || code[i-1].opcode != (previous == 0 ? OpCodes.Stloc_0 : OpCodes.Stloc_1) ||
                !code[i+1].Calls(AccessTools.Method(typeof(List<Item>), "GetEnumerator")) ||
                !code[i+12].Calls(AccessTools.Method(typeof(MapEntity), "Update", new[] {typeof(float), typeof(Camera)})) ||
                !code[i+14].Calls(AccessTools.Method(typeof(List<Item>.Enumerator), "MoveNext")) ||
                code[i+20].opcode != OpCodes.Endfinally || !(code[i+21].operand is Label exit) ||
                (code[i+21].opcode != OpCodes.Leave_S && code[i+21].opcode != OpCodes.Leave)) return code;
            // Enter inside the native catch block. Run owns and disposes its
            // enumerator, updating the same diagnostic 'previous item' local.
            var native = generator.DefineLabel();
            var test = CodeInstruction.Call(typeof(ItemDispatch), nameof(Enabled)).MoveBlocksFrom(code[i]).MoveLabelsFrom(code[i]);
            code[i].labels.Add(native);
            code.InsertRange(i, new[] {
                test, new CodeInstruction(OpCodes.Brfalse, native),
                new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldarg_1),
                new CodeInstruction(OpCodes.Ldloca_S, (byte)previous), CodeInstruction.Call(typeof(ItemDispatch), nameof(Run)),
                new CodeInstruction(OpCodes.Leave, exit)
            });
            return code;
        }

        private static void Run(float deltaTime, Camera camera, ref Item previous)
        {
            foreach (Item item in Item.ItemList)
            {
                previous = item;
                if (item != null && !item.IsActive && item.GetType() == typeof(Item)) continue;
                item.Update(deltaTime, camera);
            }
        }

        internal static void Reset() { Installed = false; Attempts=Hits=0; loop = priority = null; }
    }
}
