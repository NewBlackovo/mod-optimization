using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma.Networking;
using HarmonyLib;
using Lidgren.Network;

namespace ReboundGuard
{
    // A frozen one-based history fits in ushort, but the first partial
    // progress allowed by 1.15.40 is max(1, end - 32768). With a larger end,
    // repeated sends of the oldest packet can prevent reaching that point.
    // Rotate attempts through this prefix. A write timestamp is evidence of
    // an attempt only. It never becomes a received ID or a cleanup watermark.
    internal static class LongHistory
    {
        private sealed class Sweep
        {
            internal WeakReference<ServerEntityEvent> Head;
            internal ushort End, FirstLive;
            internal double Epoch, Deadline;
            internal int Position;
        }

        // An overflow join must first prove the complete live suffix. An already
        // frozen, checked prefix can still finish as new history is appended.
        private sealed class Frozen
        {
            internal WeakReference<List<ServerEntityEvent>> Source;
            internal WeakReference<ServerEntityEvent> Head, Tail;
            internal ushort End, FirstLive;
        }
        private static readonly ConditionalWeakTable<Client, Frozen> frozen = new();
        private static readonly ConditionalWeakTable<Client, Sweep> sweeps = new();
        private static PatchSafety.Watch watch;
        private static long begins, advanced, wraps, resumed, invalid, restarts, pinned, continued;
        private static int maxAttempt;
        internal static bool Enabled => watch != null && Settings.LabLongHistory && !watch.Foreign();

        internal static void Prepare(Harmony harmony)
        {
            if (!Settings.LabLongHistory || GameVersions.Current != new Version(1,15,40,0)) return;
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
            var manager = typeof(ServerEntityEventManager);
            MethodInfo writer = null;
            foreach (var m in manager.GetMethods(all))
                if (m.Name=="Write" && m.GetParameters().Length==4 && m.DeclaringType==manager) writer=m;
            var read = typeof(GameServer).GetNestedType("<>c__DisplayClass99_0",all)?.GetMethod("<ClientReadIngame>b__1",all);
            var valid = AccessTools.Method(typeof(NetIdUtils), "IsValidId");
            var recent = AccessTools.Method(typeof(NetIdUtils), "IdMoreRecent");
            var clock = AccessTools.PropertyGetter(typeof(NetTime), nameof(NetTime.Now));
            if (writer==null || read==null || valid==null || recent==null || clock==null ||
                SemanticFingerprint.Of(writer)!="S837859790E5DEAFB24DA6BC05EC010FED5E84B697E51843FC157BF7A1336E80F" ||
                SemanticFingerprint.Of(read)!="S4BB8D5E07BC804E1265D58FD3708C6448A745BB090F584445BF755ED5D9AC9A9" ||
                SemanticFingerprint.Of(valid)!="S43CD1DB1AC313A2AA63674AF9774A8EDE2E71199D12213787682CCFA2F8E0B91" ||
                SemanticFingerprint.Of(recent)!="SB1F95D1D775EE4F32B4554FE12F0FDFF59E3EB4307ACCC190C27A9A1549392DB" ||
                SemanticFingerprint.Of(clock)!="S2CD1662B1A3BE887B9C12890356A3E3FB70447C2CC85A635C532ED747748F4B4")
                return;
            var candidate = new PatchSafety.Watch(writer, read, valid, recent, clock);
            if (candidate.Foreign()) return;
            harmony.Patch(AccessTools.Method(manager,"InitClientMidRoundSync"),
                postfix:new HarmonyMethod(typeof(LongHistory),nameof(Freeze)));
            watch = candidate;
        }

        // A count cannot span the wire's 16-bit boundary. Keep the largest
        // representable prefix only when the *exact* remainder is still the
        // contiguous tail of the native live FIFO. No inferred ACK, duplicate
        // replay, event mutation, renumbering or change to the cleanup code.
        internal static bool LiveSuffix(ServerEntityEventManager manager,out ushort first)
        {
            first=0;
            var history=manager.UniqueEvents;
            var live=manager.Events;
            int extra=history.Count-ushort.MaxValue;
            if(!Enabled || extra<=0 || extra>live.Count || live.Count>=32768 ||
                live[0]==null || live[0].ID==1 || live[live.Count-extra]==null) return false;
            for(int i=0;i<ushort.MaxValue;i++) if(history[i]?.ID!=i+1) return false;
            first=live[live.Count-extra].ID;
            for(int i=0;i<extra;i++)
            {
                var h=history[ushort.MaxValue+i];
                var e=live[live.Count-extra+i];
                if(h==null || e==null || h.ID!=(ushort)i || e.ID!=unchecked((ushort)(first+i)) ||
                   h.EntityID!=e.EntityID || !ReferenceEquals(h.Serializable,e.Serializable) ||
                   !ReferenceEquals(h.Data,e.Data) || h.PluginContentPackageHash.TryUnwrap(out _) ||
                   e.PluginContentPackageHash.TryUnwrap(out _)) return false;
            }
            return true;
        }

        private static void Freeze(ServerEntityEventManager __instance, Client __0)
        {
            if (__0==null) return;
            sweeps.Remove(__0);
            frozen.Remove(__0);
            if (!Enabled || !__0.NeedsMidRoundSync) return;
            var list=__instance.UniqueEvents;
            int n=list.Count;
            if(n>ushort.MaxValue && __0.UnreceivedEntityEventCount==unchecked((ushort)n) &&
               __0.LastRecvEntityEventID==0 && LiveSuffix(__instance,out var first) &&
               __0.FirstNewEventID==unchecked((ushort)(first+n-ushort.MaxValue)))
            {
                __0.FirstNewEventID=first;
                n=__0.UnreceivedEntityEventCount=ushort.MaxValue;
                Plugin.Log("history overflow: verified live suffix length="+(list.Count-n));
            }
            if (n<=32768 || n!=__0.UnreceivedEntityEventCount) return;
            for(int i=0;i<n;i++) if (list[i]?.ID!=i+1) return;
            frozen.Add(__0,new Frozen { Source=new(list), Head=new(list[0]), Tail=new(list[n-1]),
                End=__0.UnreceivedEntityEventCount, FirstLive=__0.FirstNewEventID });
            pinned++;
        }

        internal static bool KnownPrefix(List<ServerEntityEvent> list, Client client)
        {
            return Enabled && frozen.TryGetValue(client,out var f) && f.End==client.UnreceivedEntityEventCount &&
                f.FirstLive==client.FirstNewEventID && list.Count>=f.End &&
                f.Source.TryGetTarget(out var source) && ReferenceEquals(source,list) &&
                f.Head.TryGetTarget(out var head) && ReferenceEquals(head,list[0]) &&
                f.Tail.TryGetTarget(out var tail) && ReferenceEquals(tail,list[f.End-1]);
        }

        internal static bool AcceptGrowth(List<ServerEntityEvent> list, Client client)
        {
            if (!KnownPrefix(list,client)) return false;
            continued++;
            return true;
        }

        // Called after vanilla's backward search, before its retry-time filter.
        // For a validated positive ACK the regular cursor already suffices.
        internal static int FirstAttempt(int origin, List<ServerEntityEvent> list, Client client)
        {
            if (!client.NeedsMidRoundSync || client.UnreceivedEntityEventCount<=32768 || !Enabled) return origin;
            if (client.LastRecvEntityEventID!=0)
            {
                if (sweeps.Remove(client)) resumed++;
                return origin;
            }
            int end = client.UnreceivedEntityEventCount;
            if (origin!=0 || list.Count < end || (list.Count > ushort.MaxValue && !KnownPrefix(list,client)) || list[0]?.ID!=1 ||
                list[end-1]?.ID!=end || list[list.Count-1]?.ID!=unchecked((ushort)list.Count) || client.EntityEventLastSent==null)
                return origin;
            double now = NetTime.Now;
            var s = sweeps.GetValue(client, _ => new Sweep());
            if (s.Head==null || s.End!=end || s.FirstLive!=client.FirstNewEventID ||
                s.Deadline!=client.MidRoundSyncTimeOut || now < s.Epoch ||
                !s.Head.TryGetTarget(out var first) || !ReferenceEquals(first,list[0]))
            {
                s.End=client.UnreceivedEntityEventCount;
                s.FirstLive=client.FirstNewEventID;
                s.Deadline=client.MidRoundSyncTimeOut;
                s.Head=new WeakReference<ServerEntityEvent>(list[0]);
                s.Epoch=now;
                s.Position=0;
                begins++;
            }
            if (s.Position>0 && (!client.EntityEventLastSent.TryGetValue((ushort)s.Position,out double last) ||
                !(last>=s.Epoch && last<=now)))
            {
                // A cleared/replaced send map invalidates this attempt frontier.
                s.Position=0;
                s.Epoch=now;
                restarts++;
            }
            int limit=end-32768;
            // Only skip an uninterrupted run written by this client's writer
            // since this pass started. No count-based inference from selection.
            while (s.Position<limit)
            {
                int id=s.Position+1;
                if (list[s.Position]?.ID!=id)
                {
                    sweeps.Remove(client);
                    invalid++;
                    return origin;
                }
                if (!client.EntityEventLastSent.TryGetValue((ushort)id,out double sent) ||
                    !(sent>=s.Epoch && sent<=now)) break;
                s.Position++;
            }
            maxAttempt=Math.Max(maxAttempt,s.Position);
            // Revisit every prefix on loss or absent ACK, even at the upper
            // boundary. Vanilla still applies the normal resend delay.
            if (s.Position==limit)
            {
                s.Position=0;
                s.Epoch=now;
                wraps++;
            }
            if (s.Position!=0) advanced++;
            return s.Position;
        }

        internal static string Report() =>
            $" longHistory={Enabled} sweeps={begins} ahead={advanced} passes={wraps} nativeProgress={resumed} maxAttempt={maxAttempt} invalid={invalid} restarts={restarts} pinned={pinned} continued={continued}";

        internal static void Reset()
        {
            sweeps.Clear();
            frozen.Clear();
            watch=null;
            begins=advanced=wraps=resumed=invalid=restarts=pinned=continued=0;
            maxAttempt=0;
        }
    }
}
