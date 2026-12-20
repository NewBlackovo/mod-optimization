using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Diagnostics;
using Barotrauma.Networking;
using HarmonyLib;

namespace ReboundGuard
{
    internal static partial class StatusReport
    {
        static partial void NetworkReport(ref string text) { text = NetworkHealth.Read() + "\n" + EventSelection.Report() + "\n" + JoinSafety.Report(); }
    }

    // 1.15.38.1 Linux. Only the local search origin and list materialization change.
    // The original retry filter, writer, ACK and cleanup paths stay in control.
    public static class EventSelection
    {
        private static bool cursor, copy;
        private static PatchSafety.Watch selectorWatch, historyWatch;
        private static long hits, rescued, fallback, copies;
        private static string state = "off";
        private static readonly Type Manager = typeof(ServerEntityEventManager);
        private static bool Matches(string name, string hash, bool diagnose=true)
        {
            var method = AccessTools.Method(Manager, name);
            if (diagnose && GameVersions.Current == new Version(1,15,40,0))
            {
                if (!NetworkHealth.History.Match(method,hash)) return false;
                if (!PatchSafety.HasForeignPatch(method)) return true;
                NetworkHealth.History.Block(new PatchSafety.Watch(method).DescribeConflict());
                return false;
            }
            return method != null && SemanticFingerprint.Of(method) == hash && !PatchSafety.HasForeignPatch(method);
        }

        public static void Install(Harmony h)
        {
            Reset();
            if (!Settings.LabHistoryCursor && !Settings.LabEventCopy && !Settings.NetworkIntegrity) return;
            state = "unknown selector or conflict";
            if (!Matches("GetEventsToSync","S9B66946D99824349B1D6577556302FA610C702A3E2965F24053A36F6EDED33F2",false) &&
                (GameVersions.Current != new Version(1, 15, 40, 0) || !Matches("GetEventsToSync","S6BF24DBEE2C8DB7006DFD260BECDE74CF4D0CD66B8FF72FFFA60EAE645AADF08"))) return;
            cursor = Settings.LabHistoryCursor &&
                Matches("CreateEvent","SB8E45DA064E69C6FBEB46D831005A1AC1716394269BC643902292AF378C84137") &&
                Matches("InitClientMidRoundSync","SDE3CD0288B7175E82C6B61D86FCBD1AED226645C38ADEC477A6613B975F61337");
            if (cursor && Settings.LabLongHistory)
            {
                try { LongHistory.Prepare(h); }
                catch (Exception ex) { LongHistory.Reset(); Plugin.Log("long history inactive: "+ex.GetType().Name); }
            }
            copy = Settings.LabEventCopy;
            selectorWatch = new PatchSafety.Watch(AccessTools.Method(Manager,"GetEventsToSync"));
            historyWatch = new PatchSafety.Watch(AccessTools.Method(Manager,"CreateEvent"),AccessTools.Method(Manager,"InitClientMidRoundSync"));
            state = "patch failed";
            if (cursor || copy || Settings.NetworkIntegrity)
                h.Patch(AccessTools.Method(Manager,"GetEventsToSync"),
                    postfix: Settings.NetworkIntegrity ? new HarmonyMethod(typeof(EventSelection),nameof(Observe)) : null,
                    transpiler: cursor || copy ? new HarmonyMethod(typeof(EventSelection),nameof(Rewrite)) : null);
            if (copy && cursor && Settings.StreamHistoryWrites)
            {
                try { HistoryWriter.Install(h); }
                catch (Exception ex) { NetworkHealth.History.Block(ex.GetBaseException().Message); HistoryWriter.Reset(); Plugin.Log("history stream inactive: "+ex.Message); }
            }
            state = $"cursor={cursor} copy={copy} observe={Settings.NetworkIntegrity}" +
                (Settings.LabHistoryCursor && !cursor ? " cursor guard rejected" : "");
        }

        private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var type = typeof(List<ServerEntityEvent>);
            int starts = 0, ranges = 0;
            for (int i = 1; i + 1 < code.Count; i++)
            {
                var op = code[i];
                if (op.opcode != OpCodes.Callvirt || !(op.operand is MethodInfo method) || method.DeclaringType != type) continue;
                if (cursor && method.Name == "get_Count" && code[i-1].opcode == OpCodes.Ldloc_1 &&
                    code[i+1].opcode == OpCodes.Stloc_2)
                {
                    op.opcode = OpCodes.Ldarg_1;
                    op.operand = null;
                    code.Insert(++i,new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(EventSelection),nameof(Start))));
                    starts++;
                }
                if (copy && method.Name == "GetRange" && code[i+1].Calls(AccessTools.Method(typeof(List<NetEntityEvent>),"AddRange")))
                {
                    op.opcode = OpCodes.Call;
                    op.operand = AccessTools.Method(typeof(EventSelection),nameof(Append));
                    code[i+1].opcode = OpCodes.Nop;
                    code[i+1].operand = null;
                    ranges++;
                }
            }
            if ((cursor && starts != 1) || (copy && ranges != 2))
                throw new InvalidOperationException("Unexpected event selector shape");
            if (cursor && LongHistory.Enabled)
            {
                int i=code.FindIndex(1,c => c.opcode==OpCodes.Stloc_3);
                if (i>0 && code[i-1].opcode==OpCodes.Ldloc_2 && code[i].labels.Count==0 &&
                    code[i].blocks.Count==0 && code.FindIndex(i+1,c=>c.opcode==OpCodes.Stloc_3)>i)
                {
                    code.InsertRange(i,new[]{
                        new CodeInstruction(OpCodes.Ldloc_1), new CodeInstruction(OpCodes.Ldarg_1),
                        new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(LongHistory),nameof(LongHistory.FirstAttempt)))
                    });
                }
                else LongHistory.Reset();
            }
            return code;
        }

        private static int Start(List<ServerEntityEvent> list, Client client)
        {
            int n = list.Count;
            if (!client.NeedsMidRoundSync) return HistoryWriter.LiveStart(list,client.LastRecvEntityEventID);
            if (n < 256) return n;
            int end = client.UnreceivedEntityEventCount, ack = client.LastRecvEntityEventID;
            // History IDs are one-based, unlike live IDs. Larger frozen sets
            // require the separately guarded attempt sweep. Never unwrap a truncated count.
            if (selectorWatch.Foreign() || historyWatch.Foreign() || end == 0 || (end > 32768 && !LongHistory.Enabled) || end > n || ack >= end ||
                list[0]?.ID != 1 || list[n-1]?.ID != unchecked((ushort)n) || list[end-1]?.ID != end ||
                (n > ushort.MaxValue && !LongHistory.AcceptGrowth(list,client)) ||
                (ack != 0 && list[ack-1]?.ID != ack) || list[ack]?.ID != ack+1)
            {
                fallback++;
                return n;
            }
            hits++;
            if (n-ack >= 32768) rescued++;
            // The vanilla loop stops immediately at ID == ack, including index 0.
            return ack;
        }

        private static void Append(List<NetEntityEvent> result, List<ServerEntityEvent> source, int index, int length)
        {
            if (selectorWatch.Foreign() || index < 0 || length < 0 || index > source.Count-length || result.Count != 0)
            {
                result.AddRange(source.GetRange(index,length));
                return;
            }
            if (HistoryWriter.TrySelect(result, source, index, length)) return;
            copies++;
            result.Capacity = length;
            for (int i=index, end=index+length; i<end; i++) result.Add(source[i]);
        }

        // Read-only sampled flight recorder; no client references are retained strongly.
        private sealed class Track
        {
            internal WeakReference<Client> Owner;
            internal long Seen, Changed;
            internal int Ack, End, First;
            internal bool Mid;
        }
        private static readonly Track[] tracks = new Track[64];
        private static readonly string[] ring = new string[16];
        private static int next, used;
        private static string lastRisk;
        private static bool observerFailed;
        private static void Observe(ServerEntityEventManager __instance, Client __0, List<NetEntityEvent> __result, ushort ___lastSentToAll)
        {
            if (observerFailed) return;
            try
            {
                long now = Stopwatch.GetTimestamp();
                int slot = 0;
                for (int i=0; i<tracks.Length; i++)
                {
                    var t = tracks[i];
                    if (t == null || !t.Owner.TryGetTarget(out Client current)) { slot=i; break; }
                    if (ReferenceEquals(current,__0)) { slot=i; break; }
                    if (t.Seen < tracks[slot].Seen) slot=i;
                }
                var row = tracks[slot];
                bool mid = __0.NeedsMidRoundSync;
                int ack = __0.LastRecvEntityEventID, end = __0.UnreceivedEntityEventCount, first = __0.FirstNewEventID;
                if (row == null || !row.Owner.TryGetTarget(out Client owner) || !ReferenceEquals(owner,__0))
                    tracks[slot] = row = new Track { Owner = new WeakReference<Client>(__0), Changed=now };
                bool phase = row.Mid != mid || row.End != end || row.First != first;
                if (phase || row.Ack != ack) row.Changed=now;
                row.Mid=mid; row.Ack=ack; row.End=end; row.First=first;
                if (!phase && row.Seen != 0 && now-row.Seen < Stopwatch.Frequency) return;
                row.Seen=now;
                int n=__instance.UniqueEvents.Count;
                var live=__instance.Events;
                int tail=live.Count==0 ? -1 : live[live.Count-1].ID;
                long unchanged=(now-row.Changed)/Stopwatch.Frequency;
                string risk=n>65535 ? "history-capacity" :
                    mid && ack<end && n-ack>=32768 ? "history-half" :
                    live.Count>=32768 ? "large-live-list" :
                    mid && ack<end && unchanged>=10 ? "ack-unchanged" : "-";
                string sample=$"t={now/Stopwatch.Frequency} slot={slot} mid={mid} ack={ack} frozen={end} firstLive={first} unchangedSec={unchanged} history={n} live={live.Count} tail={tail} water={___lastSentToAll} selected={HistoryWriter.Count(__result)} risk={risk}";
                ring[next]=sample; next=(next+1)%ring.Length; used=Math.Min(used+1,ring.Length);
                if (risk!="-") lastRisk=sample;
            }
            catch (Exception) { observerFailed=true; }
        }

        public static void Reset()
        {
            HistoryWriter.Reset();
            LongHistory.Reset();
            Array.Clear(tracks,0,tracks.Length); Array.Clear(ring,0,ring.Length);
            next=used=0; lastRisk=null; observerFailed=false;
            hits=rescued=fallback=copies=0;
            state="off"; cursor=copy=false;
        }
        public static string Report()
        {
            string result=$"NetworkIntegrity {state} starts={hits} halfCrossings={rescued} fallback={fallback} copies={copies} observerFailed={observerFailed}";
            if (Settings.LabLongHistory) result+=LongHistory.Report();
            result+=HistoryWriter.Report();
            if (lastRisk!=null) result+="\nlast risk "+lastRisk;
            for (int i=used;i>0;i--) result+="\n"+ring[(next+ring.Length-i)%ring.Length];
            return result;
        }
    }
}
