using System;
using System.Diagnostics;
using System.Reflection;
using Barotrauma.Networking;
using HarmonyLib;

namespace ReboundGuard
{
    // Capture children of ONE real GameServer.Update, not the independent maxima
    // of unrelated calls. Never read a message, name, endpoint, save or client id.
    // All child timings are inclusive. Missing hooks are represented by -1.
    internal static class NetworkPeak
    {
        private enum Phase { Peer, Dispatch, Lobby, Ingame, Request, Transfer, FileUpdate, Start, FinalizeRound, History, Write, Count }
        private static readonly string[] labels = { "peer", "dispatch", "lobby", "ingame", "request", "transfer",
            "files", "start", "finalize", "history", "write" };
        private struct Stat { internal long Ticks, Longest; internal int Calls; }
        private sealed class Frame
        {
            internal readonly Stat[] Stats = new Stat[(int)Phase.Count];
            internal long Bytes, Start;
            internal double Milliseconds;
        }
        private static readonly int N = (int)Phase.Count;
        private static readonly double TickMs = 1000.0 / Stopwatch.Frequency;
        private static int installed;
        [ThreadStatic] private static Frame current;
        [ThreadStatic] private static Frame worst;
        [ThreadStatic] private static int stalls;
        [ThreadStatic] private static int generation;
        [ThreadStatic] private static bool active;
        private static int epoch;
        private static int Mask(Phase phase) => 1 << (int)phase;

        internal static void Install(Harmony harmony)
        {
            Reset();
            if (!Settings.Diagnostics || !Settings.MeasureNetworkPeaks || !NetUpdateTimer.Installed ||
                !GameVersions.IsServer || GameVersions.Current != new Version(1,15,40,0)) return;
            var server = typeof(GameServer);
            var file = server.Assembly.GetType("Barotrauma.Networking.FileSender");
            Attach(server.Assembly.GetType("Barotrauma.Networking.LidgrenServerPeer"), "Update", Phase.Peer);
            Attach(server,"ReadDataMessageInternal",Phase.Dispatch);
            Attach(server,"ClientReadLobby",Phase.Lobby);
            Attach(server,"ClientReadIngame",Phase.Ingame);
            Attach(file,"ReadFileRequest",Phase.Request);
            Attach(file,"StartTransfer",Phase.Transfer);
            Attach(file,"Update",Phase.FileUpdate);
            Attach(server,"SendStartMessage",Phase.Start);
            Attach(server,"SendRoundStartFinalize",Phase.FinalizeRound);
            Attach(typeof(ServerEntityEventManager),"InitClientMidRoundSync",Phase.History);
            Attach(server,"ClientWriteIngame",Phase.Write);
            Plugin.Log("network peak observation mask="+installed+" of "+((1<<N)-1));
            void Attach(Type type,string name,Phase phase)
            {
                if (type==null) return;
                Plugin.TryInstall("network peak "+name,() => {
                    const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                    var method=phase==Phase.Start
                        ? type.GetMethod(name,flags,null,new[] { typeof(int),typeof(string),typeof(Barotrauma.GameSession),typeof(Client),typeof(bool) },null)
                        : type.GetMethod(name,flags);
                    if (method==null || method.IsAbstract || method.GetMethodBody()==null) return;
                    harmony.Patch(method, prefix:new HarmonyMethod(typeof(NetworkPeak),nameof(Before)),
                        postfix:new HarmonyMethod(typeof(NetworkPeak),"After"+phase));
                    installed |= Mask(phase);
                });
            }
        }

        internal static void Reset()
        {
            installed=0;
            epoch++;
            current=worst=null;
            ResetWindow();
        }

        internal static void ResetWindow()
        {
            active=false;
            stalls=0;
            if (worst!=null) worst.Milliseconds=0;
        }

        internal static void Begin()
        {
            active=false;
            if (installed==0 || !Settings.MeasureNetworkPeaks) return;
            current ??= new Frame();
            worst ??= new Frame();
            if (generation!=epoch) { ResetWindow(); generation=epoch; }
            Array.Clear(current.Stats,0,N);
            current.Bytes=GC.GetAllocatedBytesForCurrentThread();
            current.Start=Stopwatch.GetTimestamp();
            active=true;
        }

        private static void Before(out long __state) => __state=active ? Stopwatch.GetTimestamp() : 0;
        private static void AfterPeer(long __state) => Sample(Phase.Peer,__state);
        private static void AfterDispatch(long __state) => Sample(Phase.Dispatch,__state);
        private static void AfterLobby(long __state) => Sample(Phase.Lobby,__state);
        private static void AfterIngame(long __state) => Sample(Phase.Ingame,__state);
        private static void AfterRequest(long __state) => Sample(Phase.Request,__state);
        private static void AfterTransfer(long __state) => Sample(Phase.Transfer,__state);
        private static void AfterFileUpdate(long __state) => Sample(Phase.FileUpdate,__state);
        private static void AfterStart(long __state) => Sample(Phase.Start,__state);
        private static void AfterFinalizeRound(long __state) => Sample(Phase.FinalizeRound,__state);
        private static void AfterHistory(long __state) => Sample(Phase.History,__state);
        private static void AfterWrite(long __state) => Sample(Phase.Write,__state);
        private static void Sample(Phase phase,long start)
        {
            if (!active || start==0 || current==null || start<current.Start) return;
            long ticks=Stopwatch.GetTimestamp()-start;
            ref Stat row=ref current.Stats[(int)phase];
            row.Ticks+=ticks;
            if (ticks>row.Longest) row.Longest=ticks;
            row.Calls++;
        }

        internal static void End(double ms)
        {
            if (!active) return;
            active=false;
            if (ms>=50) stalls++;
            if (worst==null || ms<=worst.Milliseconds) return;
            current.Milliseconds=ms;
            current.Bytes=GC.GetAllocatedBytesForCurrentThread()-current.Bytes;
            var old=worst; worst=current; current=old;
        }

        internal static void Capture()
        {
            if (installed==0 || !Settings.MeasureNetworkPeaks) return;
            bool measured=worst!=null && worst.Milliseconds>0;
            MetricsCsv.Record("np_mask",installed);
            MetricsCsv.Record("np_over50",stalls);
            MetricsCsv.Record("np_ms",measured ? worst.Milliseconds : 0);
            MetricsCsv.Record("np_thread_bytes",measured ? worst.Bytes : 0);
            for (int i=0;i<N;i++)
            {
                bool hooked=(installed & (1<<i))!=0;
                Stat row=measured ? worst.Stats[i] : default;
                MetricsCsv.Record("np_"+labels[i]+"_ms",hooked ? row.Ticks*TickMs : -1);
                MetricsCsv.Record("np_"+labels[i]+"_calls",hooked ? row.Calls : -1);
                if (i==(int)Phase.Dispatch || i==(int)Phase.Write)
                    MetricsCsv.Record("np_"+labels[i]+"_max_ms",hooked ? row.Longest*TickMs : -1);
            }
        }
    }
}
