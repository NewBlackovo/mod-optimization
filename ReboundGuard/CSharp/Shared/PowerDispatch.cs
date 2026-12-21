using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

namespace ReboundGuard
{
    // Compile the three component walks in UpdatePower against the game's live
    // type index. Do not replay a wiring graph across callbacks: a component may
    // change its own grid or cause a nested update while resolving the first pin.
    internal static class PowerDispatch
    {
        internal static bool Installed;
        private static FeatureGate gate;
        private static MethodInfo components;
        private static bool matched;
        [ThreadStatic] private static Cursor idle;

        private sealed class Cursor : IEnumerator<Powered>
        {
            internal List<ItemComponent>.Enumerator Items;
            public Powered Current => (Powered)Items.Current;
            object IEnumerator.Current => Current;
            public bool MoveNext() => Items.MoveNext();
            public void Reset() => throw new NotSupportedException();
            public void Dispose()
            {
                Items = default;
                idle = this;
            }
        }

        // Keep the original foreach's mutation check and exception handler. Only
        // one cursor per thread is retained, and it is never shared while in use.
        private static IEnumerator<Powered> Open(Item item)
        {
            if (!Installed || !Settings.IndexPowerDispatch || !gate.Allow())
                return item.GetComponents<Powered>().GetEnumerator();
            if (!item.componentsByType.TryGetValue(typeof(Powered), out var list))
                return Enumerable.Empty<Powered>().GetEnumerator();
            var cursor = idle ?? new Cursor();
            idle = null;
            cursor.Items = list.GetEnumerator();
            return cursor;
        }

        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.IndexPowerDispatch)) return;
            var update = AccessTools.Method(typeof(Powered), "UpdatePower");
            var definition = AccessTools.Method(typeof(Item), "GetComponents", Type.EmptyTypes);
            components = definition.MakeGenericMethod(typeof(Powered));
            gate = FeatureGate.Prepare("power component dispatch",
                (FeatureGate.Audited(update, "S569A69FF3FF4ACC7E1F16AC466111530271940FEC460BF57B3947F4E8D045D5D",
                    "S04CE5D966A7A4585758F948C9CF673E8464BBCBC23B52CEDCE90136B28333447")
                 || Linux11540.Match(update, "S7B1740EF1586CE7C6B864A83E75B554BCEA9FB189D0D4FA35F4300526C92BAEE")) &&
                FeatureGate.Audited(definition, "SEF638A602E41584257173CAC49DA04AC6C70FA0FE9F853D18D377030DC193BA7"),
                update, definition, components);
            if (gate == null) return;
            matched = false;
            harmony.Patch(update, transpiler: new HarmonyMethod(typeof(PowerDispatch), nameof(Rewrite)));
            if (matched) gate.Activate(value => Installed = value);
            else Plugin.Log("power component dispatch: native (component loop shape)");
        }

        private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var get = AccessTools.Method(typeof(IEnumerable<Powered>), "GetEnumerator");
            var sites = new List<int>();
            for (int i = 0; i + 1 < code.Count; i++)
                if (code[i].Calls(components) && code[i+1].Calls(get) &&
                    code[i+1].labels.Count == 0 && code[i+1].blocks.Count == 0) sites.Add(i);
            matched = sites.Count == 3;
            if (!matched)
            {
                gate?.Retire("component loop shape changed");
                return code;
            }
            var open = AccessTools.Method(typeof(PowerDispatch), nameof(Open));
            foreach (int i in sites)
            {
                code[i].opcode = OpCodes.Call;
                code[i].operand = open;
                code[i+1].opcode = OpCodes.Nop;
                code[i+1].operand = null;
            }
            return code;
        }

        internal static void Reset() { Installed = matched = false; idle = null; }
    }
}
