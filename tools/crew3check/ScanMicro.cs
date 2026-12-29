#if !CLIENT
using Barotrauma;
using HarmonyLib;
using System.Diagnostics;
using System.Reflection;

static partial class Program
{
    // Offline only, one arm per fresh process. Never unpatch and reuse a JIT entry as native.
    private static void ScanMicro(string arm, EnemyAIController ai, AITarget item,
                                  MethodInfo read, MethodInfo update)
    {
        if (arm != "A" && arm != "I" && arm != "D") throw new ArgumentException("Expected A/I/D");
        var saved = AITarget.List;
        var modules = new[] { "CandidateLocals", "ItemTargetRules" };
        try
        {
            foreach (string module in modules)
            {
                if (arm != "A")
                {
                    Switch("Lab"+module, true);
                    Install(module);
                }
                Switch("Lab"+module, arm == "D");
            }
            Switch("LabItemTagScreen", false);
            AITarget.List = Enumerable.Range(0, 512).Select(_ => Stub<AITarget>()).ToList();
            var scan = update.CreateDelegate<Action<EnemyAIController>>();
            var query = read.CreateDelegate<SelectTags>();
            const int rounds = 16, scans = 256, queries = 8192;
            void Time(string method, int round, int count, Action action)
            {
                int gen0 = GC.CollectionCount(0);
                long before = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                for (int i=0; i<count; i++) action();
                long elapsed = Stopwatch.GetTimestamp() - start;
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                int collections = GC.CollectionCount(0) - gen0;
                Console.WriteLine($"scanbench,{arm},{method},{round},{count},{elapsed},{Stopwatch.Frequency},{bytes},{collections}");
            }
            for (int r=0; r<rounds; r++)
            {
                void Targets() => Time("ignored", r, scans, () => scan(ai));
                void Rules() => Time("rules", r, queries, () => query(ai, item));
                if (r % 2 == 0) { Targets(); Rules(); } else { Rules(); Targets(); }
                Expect(ai.SelectedAiTarget == null && query(ai,item).Count() == 4, "unexpected results");
            }
            foreach (string module in modules)
            {
                long hits = (long)AccessTools.Field(Module(module), "Scans").GetValue(null);
                long expected = arm == "D" ? rounds * (module == "CandidateLocals" ? scans : queries+1) : 0;
                Expect(Ready(module) == (arm != "A") && hits == expected, "unexpected hits: " + module);
            }
            Console.WriteLine("scanbench verified " + arm);
        }
        finally
        {
            AITarget.List = saved;
            owner.UnpatchSelf();
            foreach (string module in modules) Call(module, "Reset");
        }
    }
}
#endif
