using System;
using System.Diagnostics;
using System.Reflection;
using Barotrauma.Networking;
using HarmonyLib;

namespace ReboundGuard
{
    // Capture children of ONE real GameServer.Update, not the independent maxima
    // of unrelated calls. Window maxima use separate keys. No message contents,
    // name, endpoint, save or client id are recorded.
    // All child timings are inclusive. Missing hooks are represented by -1.
    internal static class NetworkPeak
    {
        private enum Phase { Peer, Dispatch, Lobby, Ingame, Request, Transfer, FileUpdate, Start, FinalizeRound, History, Write, LobbyWrite, EntityRead, PluginRead, Count }
        private static readonly string[] labels = { "peer", "dispatch", "lobby", "ingame", "request", "transfer",
            "files", "start", "finalize", "history", "write", "lobby_write", "entity_read", "plugin_read" };
        private struct Stat { internal long Ticks, Longest; internal int Calls; }
        private sealed class Frame
        {
            internal readonly Stat[] Stats = new Stat[(int)Phase.Count];
            internal long Bytes, Start, EndUnixMs;
            internal TimeSpan Pause;
            internal double Decompression;
            internal Stat HistoryWrites, LiveWrites;
            internal double Milliseconds;
        }
        // Snapshot the phase on entry. The writer can change it before returning.
        private struct WriteStart { internal long Start; internal bool History; }
        private static readonly int N = (int)Phase.Count;
        private static readonly double TickMs = 1000.0 / Stopwatch.Frequency;
        private static int installed;
        [ThreadStatic] private static Frame current;
        [ThreadStatic] private static Frame worst;
        [ThreadStatic] private static int stalls;
        [ThreadStatic] private static int generation;
        [ThreadStatic] private static bool active;
        // Window-wide single-call maxima are separate from the slowest frame.
        // No per-client state or changes to the game's accounting.
        [ThreadStatic] private static Stat[] window;
        [ThreadStatic] private static double decompressionMax;
        private static int epoch;
        private static int Mask(Phase phase) => 1 << (int)phase;

        internal static void Install(Harmony harmony)
        {
            Reset();
            if (!Settings.Diagnostics || !Settings.MeasureNetworkPeaks || !NetUpdateTimer.Installed ||
                !GameVersions.IsServer || !GameVersions.SupportsMethodAudit) return;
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
            Attach(server,"ClientWriteLobby",Phase.LobbyWrite);
            Attach(typeof(ServerEntityEventManager),"ReadEvent",Phase.EntityRead);
            Attach(server.Assembly.GetType("Barotrauma.PluginData"),"ReadServerEvent",Phase.PluginRead);
            Plugin.Log("network peak observation mask="+installed+" of "+((1<<N)-1));
            void Attach(Type type,string name,Phase phase)
            {
                if (type==null) return;
                Plugin.TryInstall("network peak "+name,() => {
                    const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                    var method=phase==Phase.Start
                        ? type.GetMethod(name,flags,null,new[] { typeof(int),typeof(string),typeof(Barotrauma.GameSession),typeof(Client),typeof(bool) },null)
                        : type.GetMethod(name,flags);
                    if (method==null || method.IsAbstract || method.GetMethodBody()==null) return;
                    if (phase==Phase.Dispatch)
                    {
                        var parameters=method.GetParameters();
                        if (parameters.Length<2 || parameters[1].ParameterType!=typeof(IReadMessage)) return;
                    }
                    if (phase==Phase.Write)
                    {
                        var parameters=method.GetParameters();
                        if (parameters.Length!=1 || parameters[0].ParameterType!=typeof(Client)) return;
                    }
                    string prefix=phase==Phase.Dispatch ? nameof(BeforeDispatch) :
                        phase==Phase.Write ? nameof(BeforeWrite) : nameof(Before);
                    harmony.Patch(method, prefix:new HarmonyMethod(typeof(NetworkPeak),prefix),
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
            window=null;
            ResetWindow();
        }

        internal static void ResetWindow()
        {
            active=false;
            stalls=0;
            decompressionMax=0;
            if (window!=null) Array.Clear(window,0,N);
            if (worst!=null) worst.Milliseconds=0;
        }

        internal static void Begin()
        {
            active=false;
            if (installed==0 || !Settings.MeasureNetworkPeaks) return;
            window ??= new Stat[N];
            current ??= new Frame();
            worst ??= new Frame();
            if (generation!=epoch) { ResetWindow(); generation=epoch; }
            Array.Clear(current.Stats,0,N);
            current.HistoryWrites=current.LiveWrites=default;
            current.Decompression=0;
            current.Pause=GC.GetTotalPauseDuration();
            current.Bytes=GC.GetAllocatedBytesForCurrentThread();
            current.Start=Stopwatch.GetTimestamp();
            active=true;
        }

        private static void Before(out long __state) => __state=active ? Stopwatch.GetTimestamp() : 0;
        private static void BeforeDispatch(IReadMessage __1,out long __state)
        {
            if (active && __1 is ReadOnlyMessage message)
            {
                current.Decompression=Math.Max(current.Decompression,message.DecompressionTime.TotalMilliseconds);
                decompressionMax=Math.Max(decompressionMax,current.Decompression);
            }
            Before(out __state);
        }
        private static void AfterLobbyWrite(long __state) => Sample(Phase.LobbyWrite,__state);
        private static void AfterEntityRead(long __state) => Sample(Phase.EntityRead,__state);
        private static void AfterPluginRead(long __state) => Sample(Phase.PluginRead,__state);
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
        private static void BeforeWrite(Client __0,out WriteStart __state)
        {
            __state=default;
            if (!active || __0==null) return;
            __state.History=__0.NeedsMidRoundSync;
            __state.Start=Stopwatch.GetTimestamp();
        }
        private static void AfterWrite(WriteStart __state)
        {
            if (!active || __state.Start==0 || current==null || __state.Start<current.Start) return;
            long ticks=Stopwatch.GetTimestamp()-__state.Start;
            Accumulate(Phase.Write,ticks);
            ref Stat part=ref (__state.History ? ref current.HistoryWrites : ref current.LiveWrites);
            part.Calls++;
            part.Ticks+=ticks;
            if (ticks>part.Longest) part.Longest=ticks;
        }
        private static void Sample(Phase phase,long start)
        {
            if (!active || start==0 || current==null || start<current.Start) return;
            Accumulate(phase,Stopwatch.GetTimestamp()-start);
        }
        private static void Accumulate(Phase phase,long ticks)
        {
            ref Stat row=ref current.Stats[(int)phase];
            row.Ticks+=ticks;
            if (ticks>row.Longest) row.Longest=ticks;
            row.Calls++;
            ref Stat all=ref window[(int)phase];
            if (ticks>all.Longest) all.Longest=ticks;
            if (ticks>=Stopwatch.Frequency/20) all.Calls++;
        }

        internal static void End(double ms)
        {
            if (!active) return;
            active=false;
            if (ms>=50) stalls++;
            if (worst==null || ms<=worst.Milliseconds) return;
            // Sample wall time only for a new maximum. GC totals are process-wide.
            current.EndUnixMs=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            current.Pause=GC.GetTotalPauseDuration()-current.Pause;
            current.Milliseconds=ms;
            current.Bytes=GC.GetAllocatedBytesForCurrentThread()-current.Bytes;
            var old=worst; worst=current; current=old;
        }

        private static void RecordWrites(string key,bool available,Stat part)
        {
            MetricsCsv.Record(key+"_calls",available ? part.Calls : -1);
            MetricsCsv.Record(key+"_ms",available ? part.Ticks*TickMs : -1);
            MetricsCsv.Record(key+"_max_ms",available ? part.Longest*TickMs : -1);
        }

        internal static void Capture()
        {
            if (installed==0 || !Settings.MeasureNetworkPeaks) return;
            bool measured=worst!=null && worst.Milliseconds>0;
            MetricsCsv.Record("np_mask",installed & 2047);
            MetricsCsv.Record("np_aux_mask",installed>>11);
            MetricsCsv.Record("np_w_decompress_max_ms",(installed & Mask(Phase.Dispatch))!=0 ? decompressionMax : -1);
            MetricsCsv.Record("np_over50",stalls);
            MetricsCsv.Record("np_ms",measured ? worst.Milliseconds : 0);
            MetricsCsv.Record("np_end_unix_ms",measured ? worst.EndUnixMs : -1);
            MetricsCsv.Record("np_gc_pause_ms",measured ? worst.Pause.TotalMilliseconds : -1);
            MetricsCsv.Record("np_decompress_max_ms",measured && (installed & Mask(Phase.Dispatch))!=0 ? worst.Decompression : -1);
            bool split=measured && (installed & Mask(Phase.Write))!=0;
            RecordWrites("np_write_history",split,worst?.HistoryWrites ?? default);
            RecordWrites("np_write_live",split,worst?.LiveWrites ?? default);
            MetricsCsv.Record("np_thread_bytes",measured ? worst.Bytes : 0);
            for (int i=0;i<N;i++)
            {
                bool hooked=(installed & (1<<i))!=0;
                Stat row=measured ? worst.Stats[i] : default;
                Stat summary=window==null ? default : window[i];
                MetricsCsv.Record("np_w_"+labels[i]+"_max_ms",hooked ? summary.Longest*TickMs : -1);
                MetricsCsv.Record("np_w_"+labels[i]+"_over50",hooked ? summary.Calls : -1);
                MetricsCsv.Record("np_"+labels[i]+"_ms",hooked ? row.Ticks*TickMs : -1);
                MetricsCsv.Record("np_"+labels[i]+"_calls",hooked ? row.Calls : -1);
                if (i==(int)Phase.Dispatch || i==(int)Phase.Write)
                    MetricsCsv.Record("np_"+labels[i]+"_max_ms",hooked ? row.Longest*TickMs : -1);
            }
        }
    }
}
