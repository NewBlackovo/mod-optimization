using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using HarmonyLib;

// Optional diagnostic run only. Inclusive timings can overlap; never sum phases.
internal static class PhaseProbe
{
    struct Counter { internal long Time; internal int Calls; }
    struct Stamp { internal long Start; internal int Index; }
    static MethodInfo[] methods;
    static Counter[] rows;
    static int thread, offset = -1;
    static volatile bool invalid;

    internal static void Install(Func<string,Type> game, int steps, string layout)
    {
        string mode = Environment.GetEnvironmentVariable("RA_NT_PHASES");
        if (string.IsNullOrEmpty(mode) || mode == "0") return;
        if (mode != "1" && mode != "crew") throw new InvalidOperationException("unknown phase mode");
        if (layout == null || Environment.GetEnvironmentVariable("RA_NT_PHYSICS") != "1" ||
            Environment.GetEnvironmentVariable("RA_NT_CALLBACKS") == "1")
            throw new InvalidOperationException("phase probe requires isolated medical physics run without callbacks");
        Type[] update = {typeof(float),game("Camera")};
        Type[] delta = {typeof(float)};
        methods = new[] {
            AccessTools.DeclaredMethod(game("Character"), "UpdateAll", update),
            AccessTools.DeclaredMethod(game("MapEntity"), "UpdateAll", update),
            AccessTools.DeclaredMethod(game("CharacterHealth"), "Update", delta),
            AccessTools.DeclaredMethod(game("StatusEffect"), "UpdateAll", delta)
        };
        // A foreign MapEntity prefix makes ItemDispatch refuse installation. For
        // crew-only runs do not touch this method at all; keep all guards intact.
        if (mode == "crew") methods = new[] {methods[0],methods[2],methods[3]};
        rows = new Counter[steps * methods.Length];
        var hook = new Harmony("local.ra.ntcs.phases");
        foreach (var method in methods)
        {
            if (method == null) throw new MissingMethodException("NT phase entry");
            // Include work done by normal-priority LuaCs replacement prefixes.
            hook.Patch(method, prefix:new HarmonyMethod(typeof(PhaseProbe),nameof(Begin)) { priority=Priority.First },
                finalizer:new HarmonyMethod(typeof(PhaseProbe),nameof(End)) { priority=Priority.Last });
        }
        Console.WriteLine(mode == "crew" ? "RA_NT_PHASES crew-v1" : "RA_NT_PHASES inclusive-v1");
    }

    static void Begin(MethodBase __originalMethod, out Stamp __state)
    {
        __state = default;
        if (offset < 0) return;
        int phase = Array.IndexOf<MethodBase>(methods,__originalMethod);
        if (phase < 0 || thread != Environment.CurrentManagedThreadId) { invalid = true; return; }
        __state.Index = offset + phase;
        __state.Start = Stopwatch.GetTimestamp();
    }

    static void End(Stamp __state, Exception __exception)
    {
        if (__state.Start == 0) return;
        long elapsed = Stopwatch.GetTimestamp() - __state.Start;
        if (__exception != null || __state.Index < offset || __state.Index >= offset+methods.Length)
        { invalid = true; return; }
        ref var counter = ref rows[__state.Index];
        counter.Calls++;
        counter.Time += elapsed;
    }

    internal static void Boundary(int tick)
    {
        if (rows == null) return;
        if (tick == 0) thread = Environment.CurrentManagedThreadId;
        if (invalid || thread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("invalid phase timing");
        offset = tick * methods.Length;
        if (offset < rows.Length) return;
        offset = -1;
        using var file = new StreamWriter("phases.csv", false);
        file.WriteLine("tick,characters_calls,characters_ns," + (methods.Length == 4 ? "map_calls,map_ns," : "") +
            "health_calls,health_ns,effects_calls,effects_ns");
        for (int i=0; i<rows.Length; i+=methods.Length)
        {
            file.Write(i/methods.Length + 1);
            for (int j=0; j<methods.Length; j++) file.Write($",{rows[i+j].Calls},{rows[i+j].Time}");
            file.WriteLine();
        }
    }
}
