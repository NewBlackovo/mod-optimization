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
    public static partial class PositionIntervalShortcut
    {
        internal static bool Installed;
        private static MethodInfo itemInterval, intervalGetter;
        private static long shortcuts, computed, mismatches;
        private static PatchSafety.Watch watch, branchWatch;
        private static bool branchInstalled;
        private static long earlyExits, checkedExits, unrecorded, unrecordedChecked;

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
            var clock = AccessTools.PropertyGetter(typeof(NetTime), nameof(NetTime.Now));
            if (Settings.LabPositionEarlyOut && GameVersions.Current == new Version(1,15,40,0) &&
                SemanticFingerprint.Of(target) == "S1C217BFAA4CE6092942C3DC24CF010A9A291DA136980FF21F495DB9A168336E8" &&
                SemanticFingerprint.Of(clock) == "S2CD1662B1A3BE887B9C12890356A3E3FB70447C2CC85A635C532ED747748F4B4" &&
                !PatchSafety.HasForeignPatch(target) && !PatchSafety.HasForeignPatch(clock))
                branchWatch = new PatchSafety.Watch(target, clock);
            PrepareBatch(target,clock);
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
            if (batchWatch != null && CanBranch(code,site,slot))
                site += InjectBatch(code,site);
            if(batchInstalled && batchWatch!=null) PositionWheel.Hook(code);
            branchInstalled = branchWatch != null && CanBranch(code, site, slot);
            if (branchInstalled)
            {
                // Keep all original instructions after the store: only proven skips
                // branch to the same MoveNext as the existing comparison.
                object local = code[site+1].operand;
                object next = code[site+24].operand;
                code[site].opcode = OpCodes.Ldloca;
                code[site].operand = local;
                code[site+1].opcode = OpCodes.Call;
                code[site+1].operand = AccessTools.Method(typeof(PositionIntervalShortcut), nameof(Evaluate));
                if (Settings.LabPositionUnrecorded && code[site+7].labels.Count == 0 && code[site+7].blocks.Count == 0)
                {
                    // Vanilla pops the result of its own TryGetValue. Consume it
                    // here, after the original interval call and dictionary read.
                    code[site+7] = new CodeInstruction(OpCodes.Ldloc, local);
                    code.Insert(site+8, new CodeInstruction(OpCodes.Call,
                        AccessTools.Method(typeof(PositionIntervalShortcut), nameof(SkipUnrecorded))));
                    code.Insert(site+9, new CodeInstruction(OpCodes.Brtrue, next));
                }
                code.Insert(site+2, new CodeInstruction(OpCodes.Brtrue, next));
                return code;
            }
            code[site].opcode = OpCodes.Call;
            code[site].operand = AccessTools.Method(typeof(PositionIntervalShortcut), nameof(Interval));
            return code;
        }

        private static bool CanBranch(List<CodeInstruction> code, int i, int slot)
        {
            if (slot != 12 || i+25 >= code.Count || !(code[i+1].operand is LocalBuilder) ||
                code[i+1].labels.Count != 0 || code[i+1].blocks.Count != 0 ||
                code[i+2].opcode != OpCodes.Ldarg_1 ||
                !code[i+3].LoadsField(AccessTools.Field(typeof(Client), nameof(Client.PositionUpdateLastSent))) ||
                !code[i+6].Calls(AccessTools.Method(typeof(Dictionary<Entity,float>), "TryGetValue")) ||
                code[i+7].opcode != OpCodes.Pop || code[i+23].opcode != OpCodes.Sub ||
                (code[i+24].opcode != OpCodes.Bgt_S && code[i+24].opcode != OpCodes.Bgt) ||
                !(code[i+24].operand is System.Reflection.Emit.Label next)) return false;
            var clock = AccessTools.PropertyGetter(typeof(NetTime), nameof(NetTime.Now));
            if (!code[i+10].Calls(clock) || !code[i+20].Calls(clock)) return false;
            int label = code.FindIndex(c => c.labels.Contains(next));
            return label > i+24 && label+1 < code.Count &&
                code[label+1].Calls(AccessTools.Method(typeof(List<Item>.Enumerator), "MoveNext"));
        }

        // Stack: item, client -> the interval the original would use, or PositiveInfinity when the
        // original comparison is certain to skip the item.
        public static float Interval(Item item, Client c)
        {
            Evaluate(item, c, out float interval);
            return interval;
        }

        // A successful bound already implies lastSent <= now. NetTime on this
        // build is monotonic. With a pure dictionary lookup, the future-stamp
        // removal is unreachable and the previous +Infinity result always skips.
        // Never infer a skip from +Infinity alone: vanilla also returns it.
        public static bool Evaluate(Item item, Client c, out float interval)
        {
            if (!Settings.ShortcutPositionIntervals || watch == null || watch.Foreign())
            {
                interval = item.GetPositionUpdateInterval(c);
                return false;
            }
            float baseInterval = item.PositionUpdateInterval;
            if (!float.IsPositiveInfinity(baseInterval) && baseInterval >= 0f && c.PositionUpdateLastSent.TryGetValue(item, out float lastSent))
            {
                double now = NetTime.Now;
                if (lastSent <= now && lastSent > now - baseInterval)
                {
                    if (Settings.VerifyPositionIntervalShortcut)
                    {
                        checkedExits++;
                        interval = item.GetPositionUpdateInterval(c);
                        if (!(lastSent > now - interval)) { mismatches++; return false; }
                    }
                    shortcuts++;
                    interval = float.PositiveInfinity;
                    if (branchInstalled && Settings.LabPositionEarlyOut && !branchWatch.Foreign() &&
                        ReferenceEquals(c.PositionUpdateLastSent.Comparer, EqualityComparer<Entity>.Default))
                    {
                        earlyExits++;
                        return true;
                    }
                    return false;
                }
            }
            computed++;
            interval = item.GetPositionUpdateInterval(c);
            return false;
        }

        // TryGetValue=false sets lastSent to zero. On the audited monotonic
        // clock zero is never in the future, and 0 > now - Infinity. A real
        // stamp, including NaN or a future record, always keeps vanilla IL.
        public static bool SkipUnrecorded(bool found, float interval)
        {
            if (found || !float.IsPositiveInfinity(interval) || !Settings.LabPositionUnrecorded ||
                !Settings.LabPositionEarlyOut || !branchInstalled || branchWatch.Foreign()) return false;
            if (Settings.VerifyPositionIntervalShortcut)
            {
                unrecordedChecked++;
                if (!(0d <= NetTime.Now && 0d > NetTime.Now - interval)) { mismatches++; return false; }
            }
            unrecorded++;
            return true;
        }

        internal static string Report()
        {
            MetricsCsv.Record("batch_clients", batchClients);
            MetricsCsv.Record("batch_visited", batchVisited);
            MetricsCsv.Record("batch_checked", batchChecked);
            MetricsCsv.Record("batch_mismatches", batchMismatches);
            MetricsCsv.Record("position_interval_shortcuts", shortcuts);
            MetricsCsv.Record("position_interval_computed", computed);
            MetricsCsv.Record("position_early_exits", earlyExits);
            MetricsCsv.Record("position_unrecorded", unrecorded);
            MetricsCsv.Record("position_unrecorded_verified", unrecordedChecked);
            MetricsCsv.Record("position_early_enabled", branchInstalled && Settings.LabPositionEarlyOut ? 1 : 0);
            MetricsCsv.Record("position_bound_checked", checkedExits);
            MetricsCsv.Record("position_bound_mismatches", mismatches);
            string text = "position interval shortcut: installed=" + Installed + "; batch=" + batchInstalled + "; batch_clients=" + batchClients + "; checked=" + batchChecked + "; mismatches=" + batchMismatches + "; branch=" + branchInstalled + "; unrecorded=" + unrecorded + "; early_exits=" + earlyExits + "; shortcuts=" + shortcuts + "; computed=" + computed +
                (Settings.VerifyPositionIntervalShortcut ? "; verify_mismatches=" + mismatches : "");
            batchClients=batchVisited=batchChecked=batchMismatches=0;
            shortcuts = computed = mismatches = earlyExits = checkedExits = unrecorded = unrecordedChecked = 0;
            return text + RecipientIndex.Report() + LiveWriter.Report();
        }
        internal static void Reset()
        {
            Installed = branchInstalled = batchInstalled = batchFailed = false;
            watch = branchWatch = batchWatch = null;
            shortcuts = computed = mismatches = earlyExits = checkedExits = unrecorded = unrecordedChecked = 0;
            batchClients = batchVisited = batchChecked = batchMismatches = 0;
        }
    }
}
