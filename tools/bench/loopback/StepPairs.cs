using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;

// Disposable server process only. Compare adjacent live updates without replaying
// side effects or changing network settings, tick rate, AI, physics or disk config.
internal static class StepPairs
{
    internal static volatile bool Requested;
    private const int Length = 12, Periods = 48;
    private static FieldInfo[] flags;
    private static int tick;
    private static long start, allocated, ticks, bytes;
    private static string Mode => "ABBA"[tick / Length % 4].ToString();

    internal static void Install()
    {
        var method = AccessTools.Method(AccessTools.TypeByName("Barotrauma.GameScreen"), "Update", new[] { typeof(double) });
        new Harmony("ra.tests.step-pairs").Patch(method,
            prefix: new HarmonyMethod(typeof(StepPairs), nameof(Begin)) { priority = Priority.First },
            postfix: new HarmonyMethod(typeof(StepPairs), nameof(End)) { priority = Priority.Last });
    }

    private static void Begin(out bool __state)
    {
        __state = Requested;
        if (!__state) return;
        if (flags == null)
        {
            var plugin = AppDomain.CurrentDomain.GetData("ReboundGuard.ActiveInstance");
            var type = plugin.GetType().Assembly.GetType("ReboundGuard.Settings", true);
            bool dev2 = Environment.GetEnvironmentVariable("RA_DEV2_PAIRS") == "1";
            bool dev3 = Environment.GetEnvironmentVariable("RA_DEV3_PAIRS") == "1";
            if (dev2 && dev3) throw new InvalidOperationException("Choose only one comparison");
            var names = dev3 ? new[] { "IndexEntityIds", "IndexPathFrontier", "IndexItemAttributes" }
                        : dev2 ? new[] { "ScheduleActiveItems", "IndexRemovalQueue", "ShareCrewCandidates", "AccelerateItemCreation" }
                             : new[] { "ShareTargetPlans", "IndexPowerDispatch", "BatchFreeIslands", "ShareCrewCandidates" };
            flags = names.Select(key => type.GetField(key)).ToArray();
            if (dev3)
            {
                foreach (string name in new[] { "EntityIdPrefix", "PathFrontier", "ItemXmlLookup" })
                {
                    var module = type.Assembly.GetType("ReboundGuard." + name,true);
                    if (!(bool)AccessTools.Field(module,"Installed").GetValue(null))
                        throw new InvalidOperationException("Inactive module "+name);
                    Console.WriteLine("[step-pairs] "+name+" installed=True");
                }
                if (!(bool)type.GetField("AccelerateItemCreation").GetValue(null))
                    throw new InvalidOperationException("Missing item creation prerequisite");
            }
            if (dev2)
                foreach (string name in new[] { "ItemDispatch", "RemovalQueue", "CrewCandidates", "ItemCreation" })
                {
                    var module = type.Assembly.GetType("ReboundGuard." + name, true);
                    Console.WriteLine("[step-pairs] " + name + " installed=" + AccessTools.Field(module, "Installed").GetValue(null));
                    if (name == "ItemDispatch")
                        Console.WriteLine("[step-pairs] native loop eligible=" + AccessTools.Method(module, "Enabled").Invoke(null, null));
                    if (name == "ItemCreation")
                        foreach (var key in new[] { "typesActive", "defaultsActive" })
                            Console.WriteLine("[step-pairs] " + key + "=" + AccessTools.Field(module, key).GetValue(null));
                }
            if (!flags.All(f => (bool)f.GetValue(null))) throw new InvalidOperationException("Unexpected initial switches");
            Console.WriteLine("[step-pairs] started");
        }
        if (tick % Length == 0)
            foreach (var f in flags) f.SetValue(null, Mode == "B");
        allocated = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
    }

    private static void End(bool __state)
    {
        if (!__state) return;
        ticks += Stopwatch.GetTimestamp() - start;
        bytes += GC.GetAllocatedBytesForCurrentThread() - allocated;
        if ((tick+1) % Length == 0)
        {
            Console.WriteLine(FormattableString.Invariant(
                $"[step-block] {tick / (4 * Length)},{tick / Length % 4},{Mode},{Length},{ticks * 1000.0 / Stopwatch.Frequency:F6},{bytes}"));
            ticks = bytes = 0;
        }
        if (++tick != Length * 4 * Periods) return;
        Requested = false;
        foreach (var f in flags) f.SetValue(null, true);
        Console.WriteLine("[step-pairs] done");
    }
}
