using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Barotrauma.Networking;
using HarmonyLib;

namespace ReboundGuard
{
    // The stock selector copies every remaining reference for each packet.
    // Only the audited writer consumes a view. Adapt Count and the high
    // event-count warning as well as the serializer's iterator. The header
    // still uses [0]. Other callers always get the complete original list.
    // Its byte budget, exception handling, plugin calls and sent list are intact.
    internal static class HistoryWriter
    {
        private sealed class Snapshot
        {
            internal int Version;
            internal ServerEntityEvent[] Entries;
        }

        // Private to one Write call. Even a reentrant write or a List edit by
        // a serializer cannot change the event references in an active view.
        private sealed class Window : List<NetEntityEvent>
        {
            internal ServerEntityEvent[] Entries;
            internal int First, End, At;
            internal Window() : base(1) { }
        }

        // Most writes in a long round have an empty or small unsent suffix.
        // Keep only the bounds on this stack. Allocate a snapshot view (and
        // its identity-preserving list) only after the selector asks for one.
        private struct Selection
        {
            internal int End;
            internal List<ServerEntityEvent> Live;
            internal bool VerifyLive;
            internal List<NetEntityEvent> Result;
            internal Window View;
        }

        private static readonly ConditionalWeakTable<List<ServerEntityEvent>, Snapshot> snapshots = new();
        private static AccessTools.FieldRef<List<ServerEntityEvent>, int> version;
        private static Func<ServerEntityEventManager, Client, List<NetEntityEvent>> select;
        private static PatchSafety.Watch watch;
        [ThreadStatic] private static Selection active;
        [ThreadStatic] private static WeakReference<ServerEntityEvent[]> lastRange;
        private static long verifiedViews, reusedViews;
        private static long deferred;
        private static long windows, candidates, copied, read, builds;
        private static long liveViews, liveAvoided, liveStarts;
        internal static void ReportLive()
        {
            MetricsCsv.Record("ev_verified_views",verifiedViews);
            MetricsCsv.Record("ev_reused_views",reusedViews);
            verifiedViews=reusedViews=0;
            MetricsCsv.Record("ev_views",liveViews);
            MetricsCsv.Record("ev_deferred",deferred); deferred=0;
            MetricsCsv.Record("ev_saved",liveAvoided);
            MetricsCsv.Record("ev_starts",liveStarts);
            liveViews=liveAvoided=liveStarts=0;
        }
        private static bool installed;
        private static MethodInfo Helper(string name) => AccessTools.Method(typeof(HistoryWriter),name);

        internal static bool Installed => installed;
        internal static void Install(Harmony h)
        {
            if (GameVersions.Current != new Version(1,15,40,0)) return;
            var type = typeof(ServerEntityEventManager);
            var selector = AccessTools.Method(type,"GetEventsToSync");
            var creator = AccessTools.Method(type,"CreateEvent");
            var writer = Array.Find(type.GetMethods(BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.DeclaredOnly),
                m => m.Name == "Write" && m.GetParameters().Length == 4);
            var serializer = AccessTools.Method(typeof(NetEntityEventManager),"Write");
            if (!NetworkShapes.HistorySelector(selector) ||
                !NetworkHealth.History.Match(creator,"SB8E45DA064E69C6FBEB46D831005A1AC1716394269BC643902292AF378C84137") ||
                !NetworkHealth.History.Match(writer,"S837859790E5DEAFB24DA6BC05EC010FED5E84B697E51843FC157BF7A1336E80F") ||
                !NetworkHealth.History.Match(serializer,"S8B4CBDC8E398AD116C3D63C5E9CE89A57F319AE5811F0A6412F775B8CF01063E")) return;
            watch = new PatchSafety.Watch(selector, creator, writer, serializer, AccessTools.Method(type,"InitClientMidRoundSync"));
            if (watch.Foreign()) { NetworkHealth.History.Block(watch.DescribeConflict()); return; }
            version = AccessTools.FieldRefAccess<List<ServerEntityEvent>,int>("_version");
            select = (Func<ServerEntityEventManager, Client, List<NetEntityEvent>>)selector.CreateDelegate(
                typeof(Func<ServerEntityEventManager, Client, List<NetEntityEvent>>));
            // No view is emitted until all three edits have succeeded.
            h.Patch(creator, transpiler:new HarmonyMethod(Helper(nameof(TrackAppend))));
            h.Patch(serializer, transpiler:new HarmonyMethod(Helper(nameof(Enumerate))));
            h.Patch(writer, transpiler:new HarmonyMethod(Helper(nameof(Route))));
            installed=true;
        }

        private static IEnumerable<CodeInstruction> TrackAppend(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var field = AccessTools.Field(typeof(ServerEntityEventManager),"uniqueEvents");
            var add = AccessTools.Method(typeof(List<ServerEntityEvent>),"Add");
            int sites=0;
            for (int i=2; i<code.Count; ++i)
                if (code[i].Calls(add) && code[i-2].LoadsField(field))
                {
                    code[i].opcode=OpCodes.Call;
                    code[i].operand=Helper(nameof(Append));
                    sites++;
                }
            if (sites!=1) throw new InvalidOperationException("history append shape");
            return code;
        }

        private static void Append(List<ServerEntityEvent> list, ServerEntityEvent entry)
        {
            list.Add(entry);
            // Only advance over an append that this exact call witnessed.
            // An unobserved mutation instead forces a new snapshot at next use.
            if (installed && snapshots.TryGetValue(list,out var snap) &&
                version(list)==unchecked(snap.Version+1)) snap.Version=version(list);
        }

        private static IEnumerable<CodeInstruction> Route(IEnumerable<CodeInstruction> instructions)
        {
            var code=new List<CodeInstruction>(instructions);
            var selector=AccessTools.Method(typeof(ServerEntityEventManager),"GetEventsToSync");
            if (code.FindAll(c=>c.Calls(selector)).Count!=1) throw new InvalidOperationException("history writer shape");
            var call=code.Find(c=>c.Calls(selector));
            call.opcode=OpCodes.Call;
            call.operand=Helper(nameof(SelectForWrite));
            var count=AccessTools.PropertyGetter(typeof(List<NetEntityEvent>),"Count");
            int counts=0, warnings=0;
            for(int i=0;i<code.Count;i++)
            {
                if(code[i].Calls(count))
                {
                    code[i].opcode=OpCodes.Call;
                    code[i].operand=Helper(nameof(Length));
                    counts++;
                }
                if(code[i].operand is MethodInfo m && m.Name=="GetHighEventCountsWarning")
                {
                    if(i<2 || code[i-1].opcode!=OpCodes.Ldc_I4_3 ||
                        m.GetParameters()[0].ParameterType!=typeof(IEnumerable<NetEntityEvent>))
                        throw new InvalidOperationException("event warning shape");
                    code.Insert(i-1,new CodeInstruction(OpCodes.Call,Helper(nameof(ForWarning))));
                    i++; warnings++;
                }
            }
            if(counts<3 || warnings!=1) throw new InvalidOperationException("event count shape");
            return code;
        }

        internal static int Length(List<NetEntityEvent> list) =>
            list is Window w ? w.End-w.First : list.Count;
        internal static NetEntityEvent At(List<NetEntityEvent> list,int i) =>
            list is Window w ? w.Entries[w.First+i] : list[i];
        internal static IEnumerable<NetEntityEvent> ForWarning(List<NetEntityEvent> list) =>
            list is Window w ? new ArraySegment<ServerEntityEvent>(w.Entries,w.First,w.End-w.First) : list;

        // IDs are immutable. Prove the entire live sequence contiguous once
        // per list revision. Only skip the backward search inside a half-range.
        private static List<ServerEntityEvent> sequence;
        private static int revision;
        internal static int LiveStart(List<ServerEntityEvent> list,ushort ack)
        {
            int n=list.Count;
            if(active.VerifyLive || active.Live!=list || n<256 || n>=32768) return n;
            int v=version(list);
            if(!ReferenceEquals(list,sequence) || revision!=v)
            {
                ushort first=list[0].ID;
                for(int i=1;i<n;i++) if(list[i]?.ID!=unchecked((ushort)(first+i))) return n;
                sequence=list;
                revision=v;
            }
            int delta=unchecked((ushort)(list[n-1].ID-ack));
            if(delta>n) return n;
            liveStarts++;
            return n-delta;
        }
        internal static List<NetEntityEvent> SelectForWrite(ServerEntityEventManager manager, Client client)
        {
            var previous=active;
            var pulse=client.NeedsMidRoundSync ? NetworkHealth.History : NetworkHealth.LiveView;
            bool opportunity=installed && Settings.StreamHistoryWrites &&
                (client.NeedsMidRoundSync ? client.UnreceivedEntityEventCount>=256 :
                    Settings.ShareEventStream && manager.Events.Count>=256);
            active=default;
            try
            {
                if (installed && Settings.StreamHistoryWrites && client.NeedsMidRoundSync &&
                    client.UnreceivedEntityEventCount>=256 && manager.UniqueEvents.Count>=client.UnreceivedEntityEventCount &&
                    (manager.UniqueEvents.Count<=ushort.MaxValue || LongHistory.KnownPrefix(manager.UniqueEvents,client)) &&
                    !watch.ForeignNow())
                    active.End=client.UnreceivedEntityEventCount;
                else if(installed && Settings.StreamHistoryWrites && Settings.ShareEventStream &&
                    !client.NeedsMidRoundSync && manager.Events.Count>=256 &&
                    !watch.ForeignNow())
                    active=new Selection { Live=manager.Events,End=manager.Events.Count,VerifyLive=!NetworkScope.Known() };
                var result=select(manager,client);
                bool selected=active.View!=null && ReferenceEquals(result,active.Result);
                if(active.End!=0 && active.View==null) deferred++;
                // A long global list need not produce a long send range. Already
                // acknowledged and retry-delayed entries are not opportunities.
                if(opportunity && (selected || result?.Count>=256))
                {
                    pulse.Attempt();
                    if(selected) pulse.Hit();
                    else if(watch.ForeignNow()) pulse.Conflict(watch);
                    else if(!client.NeedsMidRoundSync && active.End==0) pulse.Limit(NetworkScope.Summary);
                    else pulse.Limit("range not eligible");
                }
                return selected ? active.View : result;
            }
            finally { active=previous; }
        }

        internal static int Count(List<NetEntityEvent> result) =>
            active.View!=null && ReferenceEquals(result,active.Result) ? active.View.End-active.View.First : result.Count;

        // Untrusted writers may change a slot without touching List._version.
        // Keep the original search and compare every selected object in order.
        // The immutable snapshot can outlive this call (including reentrancy).
        // A weak cache never keeps a campaign, packet or client alive by itself.
        private static ServerEntityEvent[] CurrentRange(List<ServerEntityEvent> source,int index,int length)
        {
            verifiedViews++;
            if (lastRange!=null && lastRange.TryGetTarget(out var entries) && entries.Length>=length)
            {
                int start=entries.Length-length, i=0;
                while (i<length && ReferenceEquals(entries[start+i],source[index+i])) i++;
                if (i==length)
                {
                    reusedViews++;
                    liveAvoided+=length;
                    return entries;
                }
            }
            var copy=new ServerEntityEvent[length];
            source.CopyTo(index,copy,0,length);
            if (lastRange==null) lastRange=new WeakReference<ServerEntityEvent[]>(copy);
            else lastRange.SetTarget(copy);
            builds++;
            copied+=length;
            return copy;
        }

        internal static bool TrySelect(List<NetEntityEvent> result,List<ServerEntityEvent> source,int index,int length)
        {
            if (active.End==0 || active.View!=null || length<256 || index+length!=active.End) return false;
            if(active.Live!=null)
            {
                if(!ReferenceEquals(active.Live,source) || source.Count!=active.End) return false;
                liveViews++;
                if (!active.VerifyLive) liveAvoided+=length;
            }
            else if(source[0]?.ID!=1 || source[index]?.ID!=index+1 || source[active.End-1]?.ID!=active.End) return false;
            var view=new Window { End=active.End };
            if (active.VerifyLive)
            {
                view.Entries=CurrentRange(source,index,length);
                view.End=view.Entries.Length;
                index=view.End-length;
            }
            else
            {
                var snapshot=snapshots.GetValue(source,_=>new Snapshot());
                int v=version(source);
                if (snapshot.Entries==null || snapshot.Entries.Length<view.End || snapshot.Version!=v)
                {
                    var entries=new ServerEntityEvent[view.End];
                    source.CopyTo(0,entries,0,entries.Length);
                    snapshot.Entries=entries;
                    snapshot.Version=v;
                    builds++;
                    copied+=entries.Length;
                    if(active.Live!=null) liveAvoided-=entries.Length;
                }
                view.Entries=snapshot.Entries;
            }
            view.First=index;
            view.At=index-1;
            active.View=view;
            active.Result=result;
            view.Add(view.Entries[index]);
            candidates+=length;
            windows++;
            return true;
        }

        private static IEnumerable<CodeInstruction> Enumerate(IEnumerable<CodeInstruction> instructions)
        {
            var code=new List<CodeInstruction>(instructions);
            var iterator=typeof(List<NetEntityEvent>.Enumerator);
            int next=0,current=0;
            for(int i=0;i<code.Count;i++)
            {
                var op=code[i];
                if (!(op.operand is MethodInfo m) || m.DeclaringType!=iterator ||
                    (m.Name!="MoveNext" && m.Name!="get_Current")) continue;
                if (m.Name=="MoveNext") next++; else current++;
                op.opcode=OpCodes.Ldarg_2;
                op.operand=null;
                code.Insert(++i,new CodeInstruction(OpCodes.Call, Helper(m.Name=="MoveNext"?nameof(Next):nameof(Current))));
            }
            if (next!=1 || current!=1) throw new InvalidOperationException("history serializer shape");
            return code;
        }
        internal static bool Next(ref List<NetEntityEvent>.Enumerator it,List<NetEntityEvent> list)
        {
            if (!(list is Window w)) return it.MoveNext();
            return ++w.At<w.End;
        }
        internal static NetEntityEvent Current(ref List<NetEntityEvent>.Enumerator it,List<NetEntityEvent> list)
        {
            if (!(list is Window w)) return it.Current;
            read++;
            return w.Entries[w.At];
        }

        internal static string Report() => $" historyWriter={installed} views={windows} candidates={candidates} snapshotRefs={copied} attempted={read} snapshots={builds}";
        internal static void ClearSnapshots()
        {
            sequence=null;
            lastRange=null;
            RoundRetention.Detach(snapshots);
        }
        internal static void Reset()
        {
            installed=false;
            ClearSnapshots();
            liveViews=liveAvoided=liveStarts=0;
            active=default;
            verifiedViews=reusedViews=0;
            deferred=0;
            windows=candidates=copied=read=builds=0;
        }
    }
}
