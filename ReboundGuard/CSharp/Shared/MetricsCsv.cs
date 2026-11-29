using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Barotrauma;

namespace ReboundGuard
{
    // One CSV row per 10 s simulation window (ReboundGuardReports/*_metrics.csv), for
    // A/B comparisons and charts. Cheap: per step only a double is stored; sorting and
    // the file write happen once per window. Feature counters are added by Record().
    internal static class MetricsCsv
    {
        private static readonly List<double> Steps = new List<double>(1024);
        private static readonly SortedDictionary<string, double> Counters = new SortedDictionary<string, double>(StringComparer.Ordinal);
        private static string path, header;
        private static long allocatedStart;
        private static int gen0, gen1, gen2;
        private static TimeSpan pauseStart;

        internal static string CurrentPath => path;

        internal static void Start()
        {
            if (!Settings.SaveDiagnostics || DiagnosticLog.CurrentPath == null) return;
            path = Path.ChangeExtension(DiagnosticLog.CurrentPath, null) + "_metrics.csv";
            header = null;
            BeginWindow();
        }

        internal static void ObserveStep(double milliseconds) { if (path != null) Steps.Add(milliseconds); }

        // Called by features while composing their window report (values are pre-reset).
        internal static void Record(string name, double value) { if (path != null) Counters[name] = value; }

        internal static void BeginWindow()
        {
            Steps.Clear(); Counters.Clear();
            allocatedStart = GC.GetTotalAllocatedBytes(false);
            gen0 = GC.CollectionCount(0); gen1 = GC.CollectionCount(1); gen2 = GC.CollectionCount(2);
            pauseStart = GC.GetTotalPauseDuration();
        }

        internal static void EndWindow(double wallSeconds, double simulatedSeconds)
        {
            if (path == null || Steps.Count == 0) { BeginWindow(); return; }
            Steps.Sort();
            double sum = 0; foreach (double step in Steps) sum += step;
            var columns = new List<KeyValuePair<string, string>>
            {
                Pair("utc", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)),
                Pair("role", GameVersions.Role), Pair("profile", SettingsOverrides.Profile), Pair("game", GameVersions.Current.ToString()),
                Pair("mod", Plugin.ModVersion), Pair("wall_s", wallSeconds), Pair("sim_per_wall", simulatedSeconds / wallSeconds),
                Pair("updates_per_s", Steps.Count / wallSeconds), Pair("avg_update_ms", sum / Steps.Count),
                Pair("p50_update_ms", Quantile(.50)), Pair("p95_update_ms", Quantile(.95)), Pair("p99_update_ms", Quantile(.99)),
                Pair("max_update_ms", Steps[Steps.Count - 1]),
                Pair("alloc_mb_per_s", (GC.GetTotalAllocatedBytes(false) - allocatedStart) / 1048576.0 / wallSeconds),
                Pair("gc_gen0", GC.CollectionCount(0) - gen0), Pair("gc_gen1", GC.CollectionCount(1) - gen1), Pair("gc_gen2", GC.CollectionCount(2) - gen2),
                Pair("gc_pause_ms", (GC.GetTotalPauseDuration() - pauseStart).TotalMilliseconds),
                Pair("working_set_mb", Environment.WorkingSet / 1048576.0),
                Pair("items", Item.ItemList.Count), Pair("characters", Character.CharacterList.Count),
                Pair("hulls", Hull.HullList.Count), Pair("gaps", Gap.GapList.Count), Pair("physics_bodies", PhysicsBody.List.Count),
            };
            foreach (var counter in Counters) columns.Add(Pair(counter.Key, counter.Value));
            var names = new StringBuilder(); var values = new StringBuilder();
            foreach (var column in columns)
            {
                if (names.Length > 0) { names.Append(','); values.Append(','); }
                names.Append(column.Key); values.Append(column.Value);
            }
            try
            {
                string currentHeader = names.ToString();
                // A changed column set (new feature counters) starts a new header line.
                if (currentHeader != header) { File.AppendAllText(path, currentHeader + Environment.NewLine); header = currentHeader; }
                File.AppendAllText(path, values + Environment.NewLine);
            }
            catch (Exception error) { Plugin.Log("metrics csv error: " + error.GetType().Name + ": " + error.Message); path = null; }
            BeginWindow();
        }

        private static double Quantile(double q) => Steps[Math.Min(Steps.Count - 1, (int)Math.Ceiling(q * Steps.Count) - 1 < 0 ? 0 : (int)Math.Ceiling(q * Steps.Count) - 1)];
        private static KeyValuePair<string, string> Pair(string key, double value) => new KeyValuePair<string, string>(key, value.ToString("0.####", CultureInfo.InvariantCulture));
        private static KeyValuePair<string, string> Pair(string key, string value) => new KeyValuePair<string, string>(key, value);
    }
}
