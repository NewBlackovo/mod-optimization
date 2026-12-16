using System;
using System.Diagnostics;

namespace ReboundGuard
{
    // .NET sizes its gen0 budget from the CPU's largest cache. A typical desktop CPU (16-32 MB
    // L3) gets ~8-16 MB and collects about once a second for a few milliseconds. Large-cache
    // CPUs - cloud/hosting Xeons and EPYCs, X3D desktop parts - get budgets of hundreds of MB
    // up to >1 GB: measured on a 260 MB-L3 Xeon, a dedicated server collected every ~40 s and
    // every gen0 collection froze the game loop for 650-870 ms (rubberbanding for everyone).
    //
    // GC pacing: if no collection happened while PacingMegabytes were allocated, run a gen0
    // collection at the end of the simulation step. On a desktop-sized budget the runtime's own
    // collection always comes first, so this never fires there. Nothing in the game changes -
    // only when the GC runs (finalizer/weak-reference timing is already nondeterministic).
    // The pause is taken inside the measured step, so the tick metrics include it.
    internal static class GcPacing
    {
        private static int lastGen0 = -1;
        private static long baseline;
        private static long paced;
        private static double pacedMs, pacedMaxMs, windowMaxMs;
        private static long windowPaced;

        internal static void Tick()
        {
            if (Settings.GcPacingMegabytes <= 0) return;
            int gen0 = GC.CollectionCount(0);
            long allocated = GC.GetTotalAllocatedBytes(false);
            if (gen0 != lastGen0) { lastGen0 = gen0; baseline = allocated; return; }
            if (allocated - baseline < (long)Settings.GcPacingMegabytes << 20) return;
            long start = Stopwatch.GetTimestamp();
            GC.Collect(0, GCCollectionMode.Forced, blocking: true);
            double ms = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
            lastGen0 = GC.CollectionCount(0);
            baseline = GC.GetTotalAllocatedBytes(false);
            paced++; windowPaced++; pacedMs += ms;
            pacedMaxMs = Math.Max(pacedMaxMs, ms); windowMaxMs = Math.Max(windowMaxMs, ms);
        }

        internal static string Report()
        {
            string text = "gc pacing: threshold_mb=" + Settings.GcPacingMegabytes + "; paced_window=" + windowPaced +
                "; paced_total=" + paced + "; avg_ms=" + (paced > 0 ? pacedMs / paced : 0).ToString("F1") +
                "; max_ms=" + pacedMaxMs.ToString("F1") + "; gen0_budget_mb~=" + Gen0BudgetMb();
            RecordWindow();
            return text;
        }

        internal static void RecordWindow()
        {
            MetricsCsv.Record("gc_paced", windowPaced);
            MetricsCsv.Record("gc_paced_max_ms", windowMaxMs);
            windowPaced = 0;
            windowMaxMs = 0;
        }

        internal static void Reset()
        {
            lastGen0 = -1;
            baseline = paced = windowPaced = 0;
            pacedMs = pacedMaxMs = windowMaxMs = 0;
        }

        internal static long Gen0BudgetMb()
        {
            try
            {
                var info = GC.GetGCMemoryInfo(GCKind.Any);
                return info.GenerationInfo.Length > 0 ? info.GenerationInfo[0].SizeBeforeBytes >> 20 : -1;
            }
            catch { return -1; }
        }

        internal static long Paced => paced;
        internal static double AverageMs => paced > 0 ? pacedMs / paced : 0;
    }
}
