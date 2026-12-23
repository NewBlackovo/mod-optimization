using System;
using System.IO;
using System.Runtime.InteropServices;

// Linux LP64 only. Thread CPU includes kernel time, excludes sleep and time
// scheduled away. It cannot distinguish preemption from lock or GC waits.
internal static class LinuxCpu
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Timespec { internal long Seconds, Nanoseconds; }

    [DllImport("libc", EntryPoint = "clock_gettime")]
    private static extern int Read(int clock, out Timespec time);
    [DllImport("libc", EntryPoint = "gettid")]
    private static extern int ThreadId();

    private static long[] stamps;
    private static int owner;

    internal static void Enable(int ticks)
    {
        if (!OperatingSystem.IsLinux() || IntPtr.Size != 8 || !File.Exists(".ra-isolated-lab"))
            throw new InvalidOperationException("Linux 64-bit private lab only");
        owner = ThreadId();
        stamps = new long[ticks + 1];
        Mark(0);
    }

    internal static void Mark(int index)
    {
        if (stamps == null) return;
        const int ClockThreadCpuTime = 3;
        if (ThreadId() != owner || Read(ClockThreadCpuTime, out var time) != 0)
            throw new InvalidOperationException("Thread changed or CPU clock unavailable");
        long ns = checked(time.Seconds * 1000000000 + time.Nanoseconds);
        if (index > 0 && ns < stamps[index - 1])
            throw new InvalidOperationException("CPU clock regressed");
        stamps[index] = ns;
    }

    internal static void Save(string path)
    {
        if (stamps == null) return;
        using var output = new StreamWriter(path);
        output.WriteLine("tick,thread_cpu_ns");
        for (int i = 1; i < stamps.Length; ++i)
            output.WriteLine(FormattableString.Invariant($"{i},{stamps[i] - stamps[i-1]}"));
    }
}
