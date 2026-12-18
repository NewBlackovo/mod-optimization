using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;

namespace ReboundGuard
{
    // Admission and isolation only. No ACK synthesis, renumbering, timeout edits or manual pruning.
    internal static class JoinSafety
    {
        private sealed class Progress
        {
            internal ushort First, End, Ack;
            internal double Since, Last, Deadline, Advanced;
            internal bool TrackingLive;
        }
        private static ConditionalWeakTable<Client, Progress> observed = new ConditionalWeakTable<Client, Progress>();
        private static PatchSafety.Watch admissionWatch, stallWatch;
        private static int refused, isolated;
        private static string last;
        internal static void Reset()
        {
            observed = new ConditionalWeakTable<Client, Progress>();
            admissionWatch = stallWatch = null;
            refused = isolated = 0;
            last = "none";
        }
        internal static string Report() => $"capacityGuard={admissionWatch!=null} stallGuard={stallWatch!=null} refused={refused} isolated={isolated} last={last} valueTypes={StableEventData.Types}";

        internal static void Install(Harmony h, bool capacity)
        {
            if (!(capacity ? Settings.GuardHistoryCapacity : Settings.GuardStalledJoin)) return;
            var disconnect = AccessTools.Method(typeof(GameServer),"DisconnectClient",new[]{typeof(Client),typeof(PeerDisconnectPacket)});
            var init = AccessTools.Method(typeof(ServerEntityEventManager),"InitClientMidRoundSync");
            var target = capacity ? AccessTools.Method(typeof(GameServer),"ClientReadIngame") :
                AccessTools.Method(typeof(ServerEntityEventManager),"Update",new[]{typeof(List<Client>)});
            // DisconnectClient is a public call, not a patch target. Keep the game's
            // complete disconnect pipeline including LuaCs notifications.
            var watch = new PatchSafety.Watch(target,init);
            foreach (var m in new[]{target,init,disconnect})
            {
                if (m==null) continue;
                var hooks=Harmony.GetPatchInfo(m);
                if(hooks!=null && PatchSafety.HasForeignPatch(hooks))
                    Plugin.Log("join compatibility "+m.Name+" owners="+string.Join(",",hooks.Owners));
            }
            if (target == null || disconnect == null || init == null ||
                SemanticFingerprint.Of(disconnect)!=(capacity ? "S5FD150CB4EFEAD91B983BA7DAD987E7278BC7C2D3073D41B554DDF79400D4308" :
                    "S5E7B6DCE9A9ECD708EF1B60FD49E6B74D6C039753FF640484CCD3D633A28174D") ||
                SemanticFingerprint.Of(init)!="SDE3CD0288B7175E82C6B61D86FCBD1AED226645C38ADEC477A6613B975F61337" ||
                SemanticFingerprint.Of(target)!=(capacity ? "S22683278E20737D132D18B87682B0E026146A4D4C88A2F0BB5C8F0DA64B72788" :
                    "S58EE9DBD2F5F6E20BA953E86D29DF1D9A98CBB16D14DC39C332492D87B533A9E") || watch.Foreign())
            {
                Plugin.Log("join guard inactive: unknown or patched "+target?.Name);
                return;
            }
            h.Patch(target,prefix:new HarmonyMethod(typeof(JoinSafety),capacity?nameof(Admit):nameof(CheckPressure)));
            if (capacity)
            {
                admissionWatch=watch;
                Plugin.Log("history admission guard installed");
            } else stallWatch=watch;
        }

        internal static bool Overflow(int count, bool inGame, bool owner) =>
            count > ushort.MaxValue && !inGame && !owner;

        private static bool Admit(GameServer __instance, IReadMessage __0)
        {
            if (admissionWatch == null || !__instance.GameStarted) return true;
            var manager = __instance.EntityEventManager;
            if (manager == null || manager.UniqueEvents.Count <= ushort.MaxValue || admissionWatch.Foreign()) return true;
            var sender = __0.Sender;
            if (sender == null || sender == __instance.OwnerConnection) return true;
            foreach (var c in __instance.ConnectedClients)
            {
                if (c.Connection != sender) continue;
                if (!Overflow(manager.UniqueEvents.Count,c.InGame,false)) return true;
                // ClientReadIngame invokes InitClientMidRoundSync only for
                // a false first bit. Leave the real parser at the exact bit.
                int position=__0.BitPosition;
                if(position>=__0.LengthBits) return true;
                bool regular;
                try { regular=__0.ReadBoolean(); }
                finally { __0.BitPosition=position; }
                if(regular || (c.LastRecvEntityEventID==0 && LongHistory.LiveSuffix(manager,out _))) return true;
                refused++;
                last="history-overflow count="+manager.UniqueEvents.Count;
                Plugin.Log("join declined before history count truncation: "+last);
                __instance.DisconnectClient(c, PeerDisconnectPacket.Kicked("Round history exceeds the 16-bit sync limit. Join next round."));
                return false;
            }
            return true;
        }

        // Track a continuous history phase. A missed observation, changed deadline,
        // progressing ACK or a different join resets the clock.
        internal static bool Stalled(Client c, double now)
        {
            if (!c.InGame || !c.NeedsMidRoundSync || c.UnreceivedEntityEventCount == 0 ||
                c.LastRecvEntityEventID >= c.UnreceivedEntityEventCount || !(now < c.MidRoundSyncTimeOut))
            {
                observed.Remove(c);
                return false;
            }
            var row = observed.GetValue(c, _ => new Progress());
            if (row.Deadline != c.MidRoundSyncTimeOut || row.First != c.FirstNewEventID ||
                row.End != c.UnreceivedEntityEventCount || row.Ack != c.LastRecvEntityEventID ||
                now < row.Last || now-row.Last > 2)
            {
                row.TrackingLive=false; row.Deadline=c.MidRoundSyncTimeOut; row.First=c.FirstNewEventID;
                row.End=c.UnreceivedEntityEventCount; row.Ack=c.LastRecvEntityEventID;
                row.Since=now;
            }
            row.Last=now;
            return now-row.Since >= 10;
        }

        private static bool Moving(Client c,double now)
        {
            var row=observed.GetValue(c,_=>new Progress());
            if (!row.TrackingLive || now<row.Last || now-row.Last>2)
            {
                row.TrackingLive=true;
                row.Advanced=double.NegativeInfinity;
                row.Deadline=0;
            }
            else
            {
                int delta=unchecked((ushort)(c.LastRecvEntityEventID-row.Ack));
                if (delta>0 && delta<32768) row.Advanced=now;
            }
            row.Last=now;
            row.Ack=c.LastRecvEntityEventID;
            return now-row.Advanced<=2;
        }

        internal static bool Pinned(List<ServerEntityEvent> live, ushort first, ushort water, ushort latest, ushort healthyAck)
        {
            if (live.Count < 24576 || live.Count >= 65536 || water != unchecked((ushort)(first-1))) return false;
            // Derive the window from actual objects in a single contiguous suffix,
            // never from the difference of two IDs alone.
            int start = live.Count - 1 - unchecked((ushort)(latest-first));
            if (start < 0 || live.Count-start < 24576 || live.Count-start >= 32768) return false;
            int peer = live.Count - 1 - unchecked((ushort)(latest-healthyAck));
            if (peer < start || peer < live.Count-257) return false;
            for (int i=start;i<live.Count;i++)
                if (live[i]?.ID != unchecked((ushort)(first+i-start))) return false;
            return true;
        }

        private static void CheckPressure(ServerEntityEventManager __instance, List<Client> __0,
            GameServer ___server, ushort ___lastSentToAll, ushort ___ID)
        {
            if (stallWatch == null || ___server == null || !___server.GameStarted || __0.Count<2 ||
                __instance.Events.Count<8192 || stallWatch.Foreign()) return;
            Evaluate(__instance,__0,___server,___lastSentToAll,___ID,Timing.TotalTime);
        }

        internal static Client Blocker(List<ServerEntityEvent> events, List<Client> clients, NetworkConnection owner, ushort water, ushort latest, double now)
        {
            Client healthy=null;
            foreach (var peer in clients)
            {
                if (peer.InGame && !peer.NeedsMidRoundSync && peer.Connection!=null &&
                    Moving(peer,now) && unchecked((ushort)(latest-peer.LastRecvEntityEventID))<=256) healthy=peer;
            }
            foreach (var c in clients)
            {
                if (!c.NeedsMidRoundSync || c.Connection==null || c.Connection==owner || !Stalled(c,now)) continue;
                if (healthy!=null && Pinned(events,c.FirstNewEventID,water,latest,healthy.LastRecvEntityEventID)) return c;
            }
            return null;
        }

        private static void Evaluate(ServerEntityEventManager manager,List<Client> clients,GameServer server,ushort water,ushort latest,double now)
        {
            var c=Blocker(manager.Events,clients,server.OwnerConnection,water,latest,now);
            if (c==null) return;
            observed.Remove(c);
            isolated++;
            last=$"stalled-history live={manager.Events.Count} first={c.FirstNewEventID} ack={c.LastRecvEntityEventID}";
            Plugin.Log("isolating stalled join: "+last);
            server.DisconnectClient(c, PeerDisconnectPacket.Kicked("History sync stalled under server event pressure. Please rejoin."));
        }
    }
}
