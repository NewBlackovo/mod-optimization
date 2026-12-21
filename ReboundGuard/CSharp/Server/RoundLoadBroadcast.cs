using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;

namespace ReboundGuard
{
    // One sample on the simulation thread. Process CPU time would also count
    // background workers and could exceed a single core's 100 percent.
    internal static class RoundLoadBroadcast
    {
        private const double SampleSeconds = 3.0, WaitSeconds = 20.0;
        private static WeakReference<Level> seen;
        private const int ClockThreadCpuTimeId = 3; // Linux CLOCK_THREAD_CPUTIME_ID
        private static readonly IntPtr CurrentThread = new IntPtr(-2); // Windows pseudo-handle
        private static long started, firstCpu, nextDelivery;
        private static int thread;
        private static string message;
        private static readonly List<Client> waiting = new List<Client>(32);
        private static bool done;

        internal static void Install(Harmony h)
        {
            if (!GameVersions.IsServer || !Settings.RoundLoadBroadcast) return;
            h.Patch(AccessTools.Method(typeof(GameServer),"Update",new[]{typeof(float)}),
                postfix:new HarmonyMethod(typeof(RoundLoadBroadcast),nameof(After)));
        }

        private static void After(GameServer __instance, bool __runOriginal)
        {
            if (!__runOriginal) return;
            try
            {
                var session=GameMain.GameSession;
                if (!Settings.RoundLoadBroadcast || !__instance.GameStarted || session==null ||
                    !session.IsRunning || session.Level==null)
                {
                    if (seen!=null) Reset();
                    return;
                }
                if (seen==null || !seen.TryGetTarget(out var previous) || !ReferenceEquals(previous,session.Level))
                {
                    Reset();
                    seen=new WeakReference<Level>(session.Level);
                }
                if (!done) Tick(__instance);
            }
            catch (Exception error)
            {
                Finish();
                Plugin.Log("round load unavailable: "+error.GetType().Name);
            }
        }

        private static void Tick(GameServer server)
        {
            long now=Stopwatch.GetTimestamp();
            var clients=server.ConnectedClients;
            if (started==0)
            {
                if (clients.Count==0) { Finish(); return; }
                thread=Environment.CurrentManagedThreadId;
                firstCpu=CpuTicks();
                started=now;
                nextDelivery=now+(long)(SampleSeconds*Stopwatch.Frequency);
                return;
            }
            if (now<nextDelivery) return;
            double seconds=(now-started)/(double)Stopwatch.Frequency;
            if (seconds<SampleSeconds) return;
            if (message==null)
            {
                if (thread!=Environment.CurrentManagedThreadId) { Finish(); return; }
                message=Format(CpuTicks()-firstCpu,seconds,Environment.WorkingSet,
                    GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);
                if (message==null) { Finish(); return; }
                for(int i=0;i<clients.Count;i++) waiting.Add(clients[i]);
                Plugin.Log("round load sample "+message+" recipients="+waiting.Count);
            }
            // Wait for slower loads without keeping an old sample for mid-round joiners.
            // Spectators do not need a character to receive the notice.
            for(int i=waiting.Count-1;i>=0;i--)
            {
                var client=waiting[i];
                bool present=false;
                for(int j=0;j<clients.Count;j++) if(ReferenceEquals(clients[j],client)) { present=true; break; }
                if (present && !client.InGame && seconds<WaitSeconds) continue;
                waiting.RemoveAt(i);
                if (!present || client.Connection==null) continue;
                try { server.SendDirectChatMessage(message,client,ChatMessageType.Server); }
                catch (Exception ex) { Plugin.Log("round load delivery failed: "+ex.GetType().Name); }
            }
            if(waiting.Count==0) Finish();
            else nextDelivery=now+Stopwatch.Frequency/4; // slow loaders, at most four checks per second
        }

        internal static string Format(long cpuTicks,double seconds,long workingSet,long available)
        {
            if(cpuTicks<0 || !(seconds>0) || !double.IsFinite(seconds) || workingSet<0 || available<=0) return null;
            int Percent(double value) => (int)Math.Round(Math.Clamp(value,0,100),MidpointRounding.AwayFromZero);
            int cpu=Percent(cpuTicks*100.0/TimeSpan.TicksPerSecond/seconds);
            int memory=Percent(workingSet*100.0/available);
            return string.Format(CultureInfo.InvariantCulture,"CPU 单核 {0}%  内存 {1}%",cpu,memory);
        }

        // Read only the calling thread's accumulated kernel and user CPU time.
        // No process enumeration, performance counter service or worker threads.
        [DllImport("kernel32.dll",ExactSpelling=true)]
        private static extern bool GetThreadTimes(IntPtr handle,out long created,out long exited,out long kernel,out long user);

        [StructLayout(LayoutKind.Sequential)]
        private struct Timespec { internal long Seconds, Nanoseconds; }

        [DllImport("libc",ExactSpelling=true)]
        private static extern int clock_gettime(int clock,out Timespec value);

        private static long CpuTicks()
        {
            if (OperatingSystem.IsWindows() &&
                GetThreadTimes(CurrentThread,out _,out _,out long kernel,out long user)) return kernel+user;
            if (OperatingSystem.IsLinux() && IntPtr.Size==8 && clock_gettime(ClockThreadCpuTimeId,out var ts)==0)
                return checked(ts.Seconds*TimeSpan.TicksPerSecond+ts.Nanoseconds/100);
            throw new PlatformNotSupportedException("thread CPU clock unavailable");
        }

        private static void Finish()
        {
            waiting.Clear();
            message=null;
            done=true;
        }

        internal static void Reset()
        {
            Finish();
            seen=null;
            started=firstCpu=nextDelivery=0;
            thread=0;
            done=false;
        }
    }
}
