using System;
using System.IO;
using System.Runtime.InteropServices;

// Optional, process-local diagnostic companion. Read cumulative counters at
// both tick boundaries, never write in the measured loop. Page faults include
// soft faults. A working-set drop alone does not establish swapping or GC.
internal static class HostSamples
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Memory
    {
        internal uint Size, Faults;
        internal nuint PeakRss, Rss, PeakPaged, Paged, PeakNonPaged, NonPaged, Commit, PeakCommit;
    }
    private struct Sample
    {
        internal ulong Cycles, Cpu;
        internal uint Thread, Faults;
        internal nuint Rss;
    }
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] private static extern bool QueryThreadCycleTime(IntPtr handle, out ulong cycles);
    [DllImport("kernel32.dll")] private static extern bool GetThreadTimes(IntPtr thread, out ulong start,
        out ulong end, out ulong kernel, out ulong user);
    [DllImport("psapi.dll")] private static extern bool GetProcessMemoryInfo(IntPtr process, ref Memory data, uint size);
    private static Sample[] samples;
    private static uint size;

    internal static void Enable(int ticks)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(".ra-isolated-lab"))
            throw new InvalidOperationException("Windows private lab only");
        samples = new Sample[ticks+1];
        size = (uint)Marshal.SizeOf<Memory>();
        Mark(0);
    }

    internal static void Mark(int index)
    {
        if (samples == null) return;
        ref var s = ref samples[index];
        var memory = new Memory { Size = size };
        var thread = GetCurrentThread();
        if (!GetProcessMemoryInfo(GetCurrentProcess(), ref memory, size) ||
            !GetThreadTimes(thread, out _, out _, out ulong kernel, out ulong user) ||
            !QueryThreadCycleTime(thread, out s.Cycles))
            throw new InvalidOperationException("Host counters unavailable");
        s.Thread = GetCurrentThreadId();
        s.Cpu = kernel + user;
        s.Faults = memory.Faults;
        s.Rss = memory.Rss;
    }

    internal static void Save(string path)
    {
        if (samples == null) return;
        using var f = new StreamWriter(path);
        f.WriteLine("tick,thread_cycles,thread_cpu_ms,process_faults,rss_before,rss_after");
        for (int i=1; i<samples.Length; ++i)
        {
            var a = samples[i-1];
            var b = samples[i];
            if (a.Thread != b.Thread || b.Cpu < a.Cpu || b.Cycles < a.Cycles)
                throw new InvalidOperationException("inconsistent thread counters");
            f.WriteLine(FormattableString.Invariant($"{i},{b.Cycles-a.Cycles},{(b.Cpu-a.Cpu)/10000.0:F4},{unchecked(b.Faults-a.Faults)},{a.Rss},{b.Rss}"));
        }
    }
}
