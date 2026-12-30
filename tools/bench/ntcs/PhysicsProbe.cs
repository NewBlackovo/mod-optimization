using System;
using System.Diagnostics;
using System.IO;
using System.Linq.Expressions;
using System.Runtime.InteropServices;
using HarmonyLib;

// Optional private Linux lab only. One world, one main thread, one Step per measured interval.
// Keep counters in memory until after the last tick, never traverse the contact list.
internal static class PhysicsProbe
{
    struct Row
    {
        internal int Before, After, Bodies, Calls;
        internal long Wall, Cpu, Thread;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct TimeSpec { internal long Seconds, Nanoseconds; }

    [DllImport("libc", EntryPoint="clock_gettime")]
    static extern int Clock(int id, out TimeSpec time);

    static long CpuNow()
    {
        if (Clock(3, out var t) != 0) throw new InvalidOperationException("thread CPU clock");
        return t.Seconds * 1000000000L + t.Nanoseconds;
    }

    static Func<object, int> contacts, bodies;
    static Row[] rows;
    static int thread, slot = -1;
    static long previous, start, cpu;
    static object world;
    static volatile bool foreign;

    internal static void Install(Type game, int steps, string layout)
    {
        if (Environment.GetEnvironmentVariable("RA_NT_PHYSICS") != "1") return;
        if (layout == null || !OperatingSystem.IsLinux() || !Environment.Is64BitProcess ||
            Stopwatch.Frequency != 1000000000 || !File.Exists(".ra-isolated-lab"))
            throw new InvalidOperationException("physics probe requires isolated Linux x64 layout run");
        var type = AccessTools.Property(game, "World").PropertyType;
        var instance = Expression.Parameter(typeof(object));
        var cast = Expression.Convert(instance,type);
        contacts = Expression.Lambda<Func<object,int>>(
            Expression.PropertyOrField(cast,"ContactCount"),instance).Compile();
        bodies = Expression.Lambda<Func<object,int>>(
            Expression.PropertyOrField(Expression.PropertyOrField(cast,"BodyList"),"Count"),instance).Compile();
        rows = new Row[steps];
        CpuNow();
        new Harmony("local.ra.ntcs.physics").Patch(AccessTools.Method(type,"Step",new[]{typeof(float)}),
            prefix:new HarmonyMethod(typeof(PhysicsProbe),nameof(Begin)),
            postfix:new HarmonyMethod(typeof(PhysicsProbe),nameof(End)));
        Console.WriteLine("RA_NT_PHYSICS single-world thread-cpu");
    }

    public static void Begin(object __instance)
    {
        if (slot < 0) return;
        if (thread != Environment.CurrentManagedThreadId || !ReferenceEquals(world,__instance))
        {
            foreign = true;
            return;
        }
        ref var row = ref rows[slot];
        row.Calls++;
        row.Before = contacts(__instance);
        cpu = CpuNow();
        start = Stopwatch.GetTimestamp();
    }

    public static void End(object __instance)
    {
        if (slot < 0 || foreign) return;
        long end = Stopwatch.GetTimestamp();
        ref var row = ref rows[slot];
        row.Cpu = CpuNow()-cpu;
        row.Wall = end-start;
        row.After = contacts(__instance);
        row.Bodies = bodies(__instance);
    }

    internal static void Boundary(int tick, Type game)
    {
        if (rows == null) return;
        if (tick == 0)
        {
            world = AccessTools.Property(game,"World").GetValue(null);
            thread = Environment.CurrentManagedThreadId;
            contacts(world);
            bodies(world);
        }
        else
        {
            long now = CpuNow();
            if (foreign || thread != Environment.CurrentManagedThreadId || rows[slot].Calls != 1)
                throw new InvalidOperationException("ambiguous world timing");
            rows[slot].Thread = now-previous;
        }
        slot = tick < rows.Length ? tick : -1;
        previous = CpuNow();
    }

    internal static void Save()
    {
        if (rows == null) return;
        using var file = new StreamWriter("physics.csv",false);
        file.WriteLine("tick,contacts_before,contacts_after,bodies,step_ns,step_cpu_ns,thread_ns");
        for (int i=0; i<rows.Length; i++)
        {
            var r = rows[i];
            file.WriteLine($"{i+1},{r.Before},{r.After},{r.Bodies},{r.Wall},{r.Cpu},{r.Thread}");
        }
    }
}
