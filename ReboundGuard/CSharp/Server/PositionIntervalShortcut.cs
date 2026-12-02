using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;
using Lidgren.Network;

namespace ReboundGuard
{
    // GameServer.ClientWriteIngame, for EVERY client, 20 times a second, walks every item:
    //     float updateInterval = item.GetPositionUpdateInterval(c);   // distance to the client etc.
    //     c.PositionUpdateLastSent.TryGetValue(item, out float lastSent);
    //     if (lastSent > NetTime.Now) remove ... else if (lastSent > NetTime.Now - updateInterval) continue;
    //     enqueue
    // Every loose item (body enabled, not in an inventory) has a finite PositionUpdateInterval that grows
    // to 30 s while it rests, so on a cluttered server nearly all of them reach the distance computation
    // and are then skipped. Measured with ~11,400 bodies and 8 clients: GetPositionUpdateInterval = 16.5%
    // of the main thread (the item loop scales with clients x items).
    //
    // Equivalent shortcut: GetPositionUpdateInterval(c) >= item.PositionUpdateInterval for every client
    // (it returns PositiveInfinity, Max(PUI, 0.5), PUI * 10, PUI * 2 or PUI). So when
    //     lastSent <= now  and  lastSent > now - PUI
    // the original comparison (lastSent > now - interval) is certainly true and the item is skipped:
    // the distance computation (pure, no side effects) is not needed. The helper then returns
    // PositiveInfinity, which makes the original IL take the same "skip" branch (lastSent <= now <= the
    // original's later clock read, so the "sent in the future" branch is not taken either). Otherwise
    // the original method is called. The clock is read like vanilla does (NetTime.Now, per item).
    // Fingerprint-gated (GetPositionUpdateInterval, the PositionUpdateInterval getter); shape-checked call
    // site (one call, its result used once); any other patch on them -> original every time.
    public static class PositionIntervalShortcut
    {
        internal static bool Installed;
        private static MethodInfo itemInterval, intervalGetter;
        private static long shortcuts, computed, mismatches;
        private static PatchSafety.Watch watch;

        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.ShortcutPositionIntervals) || !GameVersions.AllowsShapeValidatedPatches(GameVersions.Current)) return;
            MethodInfo target = AccessTools.Method(typeof(GameServer), "ClientWriteIngame");
            itemInterval = AccessTools.Method(typeof(Item), "GetPositionUpdateInterval", new[] { typeof(Client) });
            intervalGetter = AccessTools.PropertyGetter(typeof(Item), "PositionUpdateInterval");
            string problem = target == null || itemInterval == null || intervalGetter == null ? "methods not found" :
                !Fingerprints.Matches(itemInterval, Fingerprints.ItemPositionUpdateInterval) ? "unaudited Item.GetPositionUpdateInterval (" + SemanticFingerprint.Of(itemInterval) + ")" :
                !Fingerprints.Matches(intervalGetter, Fingerprints.ItemPositionUpdateIntervalGetter) ? "unaudited Item.PositionUpdateInterval getter" :
                PatchSafety.HasForeignPatch(itemInterval) || PatchSafety.HasForeignPatch(intervalGetter) ? "other patch on the interval methods" : null;
            if (problem != null) { Plugin.Log("position interval shortcut not installed: " + problem); return; }
            watch = new PatchSafety.Watch(itemInterval, intervalGetter);
            harmony.Patch(target, transpiler: new HarmonyMethod(typeof(PositionIntervalShortcut), nameof(Transpiler)));
            Installed = true;
            Plugin.Log("position interval shortcut installed: resting items whose base interval has not elapsed skip the per-client distance computation; same decisions");
        }

        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var sites = Enumerable.Range(0, code.Count).Where(i => code[i].Calls(itemInterval)).ToList();
            if (sites.Count != 1) throw new InvalidOperationException("Unknown ClientWriteIngame IL (item interval calls: " + sites.Count + ")");
            int site = sites[0];
            // The result must go straight into a local that is read exactly once (the "lastSent > now - interval" test).
            if (site + 1 >= code.Count || !code[site + 1].IsStloc()) throw new InvalidOperationException("Unknown ClientWriteIngame IL (interval not stored)");
            int Slot(CodeInstruction c) => c.opcode == OpCodes.Stloc_0 || c.opcode == OpCodes.Ldloc_0 ? 0 : c.opcode == OpCodes.Stloc_1 || c.opcode == OpCodes.Ldloc_1 ? 1 :
                c.opcode == OpCodes.Stloc_2 || c.opcode == OpCodes.Ldloc_2 ? 2 : c.opcode == OpCodes.Stloc_3 || c.opcode == OpCodes.Ldloc_3 ? 3 :
                c.operand is LocalBuilder lb ? lb.LocalIndex : c.operand is int i ? i : -1;
            int slot = Slot(code[site + 1]);
            int reads = code.Count(c => c.IsLdloc() && Slot(c) == slot);
            if (slot < 0 || reads != 1) throw new InvalidOperationException("Unknown ClientWriteIngame IL (interval local read " + reads + " times)");
            code[site].opcode = OpCodes.Call;
            code[site].operand = AccessTools.Method(typeof(PositionIntervalShortcut), nameof(Interval));
            return code;
        }

        // Stack: item, client -> the interval the original would use, or PositiveInfinity when the
        // original comparison is certain to skip the item.
        public static float Interval(Item item, Client c)
        {
            if (!Settings.ShortcutPositionIntervals || watch == null || watch.Foreign())
                return item.GetPositionUpdateInterval(c);
            float baseInterval = item.PositionUpdateInterval;
            if (!float.IsPositiveInfinity(baseInterval) && baseInterval >= 0f && c.PositionUpdateLastSent.TryGetValue(item, out float lastSent))
            {
                double now = NetTime.Now;
                if (lastSent <= now && lastSent > now - baseInterval)
                {
                    shortcuts++;
                    if (Settings.VerifyPositionIntervalShortcut && !(lastSent > now - item.GetPositionUpdateInterval(c))) mismatches++;
                    return float.PositiveInfinity;
                }
            }
            computed++;
            return item.GetPositionUpdateInterval(c);
        }

        internal static string Report()
        {
            MetricsCsv.Record("position_interval_shortcuts", shortcuts);
            string text = "position interval shortcut: installed=" + Installed + "; shortcuts=" + shortcuts + "; computed=" + computed +
                (Settings.VerifyPositionIntervalShortcut ? "; verify_mismatches=" + mismatches : "");
            shortcuts = computed = 0;
            return text;
        }
        internal static void Reset() { Installed = false; shortcuts = computed = mismatches = 0; }
    }
}
