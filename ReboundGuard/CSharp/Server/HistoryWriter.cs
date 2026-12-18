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
    // Only the audited mid-round caller can consume a view: it tests Count
    // for zero, bypasses live warnings, then passes the list to the native
    // serializer. That method enumerates it once and reads [0] for the header.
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
            internal List<NetEntityEvent> Result;
            internal Window() : base(1) { }
        }

        private static readonly ConditionalWeakTable<List<ServerEntityEvent>, Snapshot> snapshots = new();
        private static AccessTools.FieldRef<List<ServerEntityEvent>, int> version;
        private static Func<ServerEntityEventManager, Client, List<NetEntityEvent>> select;
        private static PatchSafety.Watch watch;
        [ThreadStatic] private static Window active;
        private static long windows, candidates, copied, read, builds;
        private static bool installed;
        private static MethodInfo Helper(string name) => AccessTools.Method(typeof(HistoryWriter),name);

        internal static void Install(Harmony h)
        {
            if (GameVersions.Current != new Version(1,15,40,0)) return;
            var type = typeof(ServerEntityEventManager);
            var selector = AccessTools.Method(type,"GetEventsToSync");
            var creator = AccessTools.Method(type,"CreateEvent");
            var writer = Array.Find(type.GetMethods(BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.DeclaredOnly),
                m => m.Name == "Write" && m.GetParameters().Length == 4);
            var serializer = AccessTools.Method(typeof(NetEntityEventManager),"Write");
            if (SemanticFingerprint.Of(selector)!="S6BF24DBEE2C8DB7006DFD260BECDE74CF4D0CD66B8FF72FFFA60EAE645AADF08" ||
                SemanticFingerprint.Of(creator)!="SB8E45DA064E69C6FBEB46D831005A1AC1716394269BC643902292AF378C84137" ||
                SemanticFingerprint.Of(writer)!="S837859790E5DEAFB24DA6BC05EC010FED5E84B697E51843FC157BF7A1336E80F" ||
                SemanticFingerprint.Of(serializer)!="S8B4CBDC8E398AD116C3D63C5E9CE89A57F319AE5811F0A6412F775B8CF01063E") return;
            watch = new PatchSafety.Watch(selector, creator, writer, serializer, AccessTools.Method(type,"InitClientMidRoundSync"));
            if (watch.Foreign()) return;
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
            return code;
        }

        // The caller is known, and only the history arm permits a view.
        // Other selector users (including diagnostic tools) get full Lists.
        internal static List<NetEntityEvent> SelectForWrite(ServerEntityEventManager manager, Client client)
        {
            var previous=active;
            active=null;
            try
            {
                if (installed && Settings.StreamHistoryWrites && client.NeedsMidRoundSync &&
                    client.UnreceivedEntityEventCount>=256 && manager.UniqueEvents.Count>=client.UnreceivedEntityEventCount &&
                    (manager.UniqueEvents.Count<=ushort.MaxValue || LongHistory.KnownPrefix(manager.UniqueEvents,client)) &&
                    !watch.ForeignNow())
                    active=new Window { End=client.UnreceivedEntityEventCount };
                var result=select(manager,client);
                return active?.Entries!=null && ReferenceEquals(result,active.Result) ? active : result;
            }
            finally { active=previous; }
        }

        internal static int Count(List<NetEntityEvent> result) =>
            active?.Entries!=null && ReferenceEquals(result,active.Result) ? active.End-active.First : result.Count;

        internal static bool TrySelect(List<NetEntityEvent> result,List<ServerEntityEvent> source,int index,int length)
        {
            var view=active;
            if (view==null || view.Entries!=null || length<256 || index+length!=view.End ||
                source[0]?.ID!=1 || source[index]?.ID!=index+1 || source[view.End-1]?.ID!=view.End) return false;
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
            }
            view.Entries=snapshot.Entries;
            view.First=index;
            view.At=index-1;
            view.Result=result;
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
        private static bool Next(ref List<NetEntityEvent>.Enumerator it,List<NetEntityEvent> list)
        {
            if (!(list is Window w)) return it.MoveNext();
            return ++w.At<w.End;
        }
        private static NetEntityEvent Current(ref List<NetEntityEvent>.Enumerator it,List<NetEntityEvent> list)
        {
            if (!(list is Window w)) return it.Current;
            read++;
            return w.Entries[w.At];
        }

        internal static string Report() => $" historyWriter={installed} views={windows} candidates={candidates} snapshotRefs={copied} attempted={read} snapshots={builds}";
        internal static void ClearSnapshots() => snapshots.Clear();
        internal static void Reset()
        {
            installed=false;
            snapshots.Clear();
            active=null;
            windows=candidates=copied=read=builds=0;
        }
    }
}
