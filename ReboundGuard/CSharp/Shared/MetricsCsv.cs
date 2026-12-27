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
        private static readonly List<double> NetSteps = new List<double>(1024);
        private static readonly Dictionary<string, double> Counters = new Dictionary<string, double>(StringComparer.Ordinal);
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

        // Last completed window (for the status window) and per-process totals of counters.
        internal static readonly Dictionary<string, double> LastWindow = new Dictionary<string, double>(StringComparer.Ordinal);
        internal static readonly Dictionary<string, double> Totals = new Dictionary<string, double>(StringComparer.Ordinal);
        internal static DateTime LastWindowUtc { get; private set; }
        internal static int Windows { get; private set; }
        private static readonly DateTime Started = DateTime.UtcNow;
        internal static TimeSpan Uptime => DateTime.UtcNow - Started;

        internal static void ObserveStep(double milliseconds) => Steps.Add(milliseconds);
        // Server only: GameServer.Update duration per frame (see NetUpdateTimer).
        internal static void ObserveNet(double milliseconds) => NetSteps.Add(milliseconds);

        // Called by features while composing their window report (values are pre-reset).
        internal static void Record(string name, double value) => Counters[name] = value;
        private static bool IsGauge(string name) => name.Contains("max") || name == "active_body_rebuilds_now" ||
            name == "transfer_single_active" || name == "roster_active" || name == "cm_active" || name == "cm_entries" ||
            name.StartsWith("np_", StringComparison.Ordinal) || name.StartsWith("ret_", StringComparison.Ordinal);

        internal static void BeginWindow()
        {
#if SERVER
            NetworkPeak.ResetWindow();
#endif
            Steps.Clear(); NetSteps.Clear(); Counters.Clear();
            allocatedStart = GC.GetTotalAllocatedBytes(false);
            gen0 = GC.CollectionCount(0); gen1 = GC.CollectionCount(1); gen2 = GC.CollectionCount(2);
            pauseStart = GC.GetTotalPauseDuration();
        }

        internal static void EndWindow(double wallSeconds, double simulatedSeconds)
        {
            if (Steps.Count == 0) { BeginWindow(); return; }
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
            if (NetSteps.Count > 0)
            {
                NetSteps.Sort();
                double netSum = 0; foreach (double step in NetSteps) netSum += step;
                columns.Add(Pair("avg_net_ms", netSum / NetSteps.Count));
                columns.Add(Pair("p99_net_ms", NetSteps[Math.Min(NetSteps.Count - 1, Math.Max(0, (int)Math.Ceiling(.99 * NetSteps.Count) - 1))]));
                columns.Add(Pair("max_net_ms", NetSteps[NetSteps.Count - 1]));
                columns.Add(Pair("net_ms_per_s", netSum / wallSeconds));
            }
            Publish(columns);
            if (path == null) { BeginWindow(); return; }
            Write(columns);
            BeginWindow();
        }

        // The status panel reads rounded window values. Keep the CSV's exact
        // formatting semantics, including very large and non-finite values.
        private static double DisplayValue(double value)
        {
            if (value >= -999999999999999d && value <= 999999999999999d &&
                value == Math.Truncate(value)) return value;
            Span<char> text = stackalloc char[64];
            if (value.TryFormat(text, out int length, "0.####", CultureInfo.InvariantCulture))
                return double.Parse(text.Slice(0, length), NumberStyles.Float, CultureInfo.InvariantCulture);
            return double.Parse(value.ToString("0.####", CultureInfo.InvariantCulture),
                NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private static void Publish(List<KeyValuePair<string, string>> columns)
        {
            lock (LastWindow)
            {
                LastWindow.Clear();
                foreach (var column in columns)
                    if (double.TryParse(column.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)) LastWindow[column.Key] = number;
                foreach (var counter in Counters)
                {
                    LastWindow[counter.Key] = DisplayValue(counter.Value);
                    if (!IsGauge(counter.Key)) Totals[counter.Key] = (Totals.TryGetValue(counter.Key, out double total) ? total : 0) + counter.Value;
                }
                LastWindowUtc = DateTime.UtcNow; Windows++;
            }
        }

        private static readonly List<string> exportKeys = new List<string>();
        private static readonly StringBuilder names = new StringBuilder(), values = new StringBuilder();

        private static void Write(List<KeyValuePair<string, string>> columns)
        {
            try
            {
                exportKeys.AddRange(Counters.Keys);
                exportKeys.Sort(StringComparer.Ordinal);
                foreach (var column in columns)
                {
                    if (names.Length > 0) { names.Append(','); values.Append(','); }
                    names.Append(column.Key); values.Append(column.Value);
                }
                foreach (string key in exportKeys)
                {
                    names.Append(',').Append(key);
                    values.Append(',').Append(Counters[key].ToString("0.####", CultureInfo.InvariantCulture));
                }
                string currentHeader = names.ToString();
                // A changed column set (new feature counters) starts a new header line.
                if (currentHeader != header) { File.AppendAllText(path, currentHeader + Environment.NewLine); header = currentHeader; }
                File.AppendAllText(path, values + Environment.NewLine);
            }
            catch (Exception error) { Plugin.Log("metrics csv error: " + error.GetType().Name + ": " + error.Message); path = null; }
            finally
            {
                exportKeys.Clear();
                names.Clear();
                values.Clear();
            }
        }

        private static double Quantile(double q) => Steps[Math.Min(Steps.Count - 1, (int)Math.Ceiling(q * Steps.Count) - 1 < 0 ? 0 : (int)Math.Ceiling(q * Steps.Count) - 1)];
        private static KeyValuePair<string, string> Pair(string key, double value) => new KeyValuePair<string, string>(key, value.ToString("0.####", CultureInfo.InvariantCulture));
        private static KeyValuePair<string, string> Pair(string key, string value) => new KeyValuePair<string, string>(key, value);
    }
}
