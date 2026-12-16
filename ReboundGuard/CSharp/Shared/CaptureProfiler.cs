using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using Barotrauma;
using HarmonyLib;

namespace ReboundGuard
{
    // Capture commands and the observed frame/step run on the game's main thread.
    // Once handed off, a buffer is read exclusively by the export worker.
    internal static partial class CaptureProfiler
    {
        private static CaptureBuffer capture;
        private static CaptureContext context;
        internal static ItemSamples Items { get; private set; }
        internal static CaptureTree Tree { get; private set; }
        private static string lastSummary;
        static partial void ReadServer(CaptureContext window);

        internal static void Correction(double jump, double error)
        {
            if (!Recording) return;
            ref var p = ref context.Pending;
            if (p.Corrections < 0) p.Corrections = 0;
            if (p.Corrections++ == 0) { p.Jump = jump; p.Error = error; }
            else { p.Jump = Math.Max(p.Jump, jump); p.Error = Math.Max(p.Error, error); }
        }
        private static long start, deadline;
        private static DateTime utcAnchor;
        private static string outcome;
        private static int exporting;
        private static bool installed, markNext;
        private static string source;
        internal static string LastSummary => Volatile.Read(ref lastSummary);
        internal static bool Recording => capture != null;
        internal static int CollectionCount => GC.CollectionCount(0);

        internal static void Install(Harmony harmony)
        {
            if (!GameVersions.IsPluginEra(GameVersions.Current)) return;
            if (GameVersions.IsServer)
            {
                InstallServer(harmony);
                source = "simulation";
                installed = true;
                return;
            }
            InstallClient(harmony, ref installed);
            if (installed) source = "client_frame";
        }

        private static void InstallServer(Harmony harmony)
        {
            var method = AccessTools.DeclaredMethod(typeof(GameScreen), "Update", new[] { typeof(double) });
            if (method?.GetMethodBody() == null) throw new MissingMethodException(typeof(GameScreen).FullName, "Update(double)");
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(CaptureProfiler), nameof(BeforeStep)),
                finalizer: new HarmonyMethod(typeof(CaptureProfiler), nameof(AfterStep)));
        }

        static partial void InstallClient(Harmony harmony, ref bool available);
        static partial void ResetClient();

        internal static string Status
        {
            get
            {
                if (!installed) return "性能采样 / Capture: 未启用 / unavailable";
                if (capture != null) return capture.IsSpike && !capture.Triggered
                    ? "性能采样 / Capture: 等待尖峰 / armed"
                    : "性能采样 / Capture: 记录中 / recording";
                if (Volatile.Read(ref exporting) != 0) return "性能采样 / Capture: 导出中 / exporting";
                return Volatile.Read(ref outcome) ?? "性能采样 / Capture: 就绪 / ready";
            }
        }

        internal static string Command(string[] args)
        {
            if (!installed) return "在 ReboundGuardSettings.txt 设置 CaptureProfiler=true，重启。 / Enable CaptureProfiler=true and restart.";
            Expire(Stopwatch.GetTimestamp());
            string command = args.Length > 1 ? args[1].ToLowerInvariant() : "status";
            if (command == "last") return Volatile.Read(ref lastSummary) ?? "暂无上次报告 / No completed capture";
            if (command == "status") return Status;
            if (command == "stop")
            {
                if (capture != null) Complete("manual stop", true);
                return Status;
            }
            if (command == "mark")
            {
                if (capture == null) return Status;
                markNext = true;
                return "下一样本已标记 / next sample marked";
            }
            if (command != "start" && command != "spike") return Help;
            if (capture != null || Volatile.Read(ref exporting) != 0) return Status;
            int amount = command == "start" ? 10 : 40;
            if (args.Length > 3 || args.Length == 3 && !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out amount)) return Help;
            if (amount < 1 || amount > (command == "start" ? 30 : 10000)) return Help;

            markNext = false;
            ResetClient();
            utcAnchor = DateTime.UtcNow;
            start = Stopwatch.GetTimestamp();
            deadline = start + Stopwatch.Frequency * (command == "start" ? amount : 60);
            // A spike ring discards older samples. Do not mix their totals with
            // the retained window. Call trees are only for explicit manual ranges.
            Tree = command == "start" && Settings.TraceCalls && Settings.DetailedProfiling && Settings.Diagnostics
                ? new CaptureTree() : null;
            Items = command == "start" && ItemSamples.Installed ? new ItemSamples(Settings.TraceItemPrefab) : null;
            context = new CaptureContext(command == "spike");
            capture = new CaptureBuffer(command == "spike" ? amount : 0);
            Volatile.Write(ref outcome, null);
            return Status;
        }

        private const string Help = "rg capture status | last | start [1-30 seconds] | spike [1-10000 ms] | mark | stop";

        private static void BeforeStep(out (long timestamp, int collections) __state)
        {
            __state = default;
            if (!Recording) return;
            long now = Stopwatch.GetTimestamp();
            if (!Expire(now) && GameMain.GameSession != null)
            {
                context.BeginWork();
                __state = (now, CollectionCount);
            }
        }

        private static void AfterStep((long timestamp, int collections) __state, Exception __exception, double __0)
        {
            if (__exception != null || __state.timestamp == 0) return;
            long end = Stopwatch.GetTimestamp();
            Observe(end, Stopwatch.GetElapsedTime(__state.timestamp, end).TotalMilliseconds,
                Math.Max(0, CollectionCount - __state.collections), __0 * 1000);
        }

        internal static void Observe(long stamp, double duration, int collections, double simulated = double.NaN)
        {
            if (capture == null || Expire(stamp)) return;
            if (!double.IsFinite(duration) || duration < 0) return;
            if (Plugin.ClientPatchInstalled && context.Pending.Corrections < 0) context.Pending.Corrections = 0;
            ReadServer(context);
            context.Save();
            bool full = capture.Add(stamp, duration, simulated, collections, markNext);
            markNext = false;
            if (full) Complete(capture.IsSpike ? "spike window" : "sample limit", false);
        }

        private static bool Expire(long now)
        {
            if (capture == null || now < deadline) return false;
            Complete(capture.IsSpike && !capture.Triggered ? "threshold not reached" : "time limit", false);
            return true;
        }

        internal static void EndOnUnload()
        {
            if (capture != null) Complete("mod unload", true);
            installed = false;
            ResetClient();
        }

        private static void Complete(string reason, bool allowUntriggered)
        {
            var batch = capture;
            var window = context;
            var items = Items;
            Items = null;
            var tree = Tree;
            Tree = null;
            context = null;
            capture = null;
            markNext = false;
            ResetClient();
            if (batch.Count == 0 || batch.IsSpike && !batch.Triggered && !allowUntriggered)
            {
                Volatile.Write(ref outcome, "性能采样 / Capture: 无导出 / no export (" + reason + ")");
                return;
            }

            long anchor = start;
            DateTime utc = utcAnchor;
            string stream = source;
            Volatile.Write(ref exporting, 1);
            try
            {
                // LuaCs can expose two ThreadPool definitions to its compiler.
                // Use the same background-thread mechanism as DiagnosticLog.
                var writer = new Thread(() => Export(batch, window, tree, items, reason, anchor, utc, stream))
                {
                    IsBackground = true,
                    Name = "ReboundGuard capture export"
                };
                writer.Start();
            }
            catch (Exception error)
            {
                Volatile.Write(ref outcome, "Capture export worker error: " + error.GetType().Name);
                Volatile.Write(ref exporting, 0);
            }
        }

        private static void Export(CaptureBuffer batch, CaptureContext window, CaptureTree tree, ItemSamples items, string reason, long anchor, DateTime utc, string stream)
        {
            try
            {
                string directory = Path.Combine(AppContext.BaseDirectory, "ReboundGuardReports");
                Directory.CreateDirectory(directory);
                string name = $"rg_capture_{utc:yyyyMMdd_HHmmss_fff}_{stream}_{Guid.NewGuid():N}.csv";
                string path = Path.Combine(directory, name);
                string partial = path + ".partial";
                try
                {
                    using (var file = new StreamWriter(new FileStream(partial, FileMode.CreateNew, FileAccess.Write)))
                    {
                        batch.WriteCsv(file, anchor, utc, stream);
                    }
                    File.Move(partial, path);
                }
                finally { File.Delete(partial); }
                string summary = window.Summary(batch);
                string detail = Path.ChangeExtension(path, ".context.csv");
                try
                {
                    using (var file = new StreamWriter(new FileStream(detail + ".partial", FileMode.CreateNew, FileAccess.Write)))
                        window.Write(file, batch.Count);
                    File.Move(detail + ".partial", detail);
                    if (tree != null)
                    {
                        using (var file = new StreamWriter(new FileStream(detail + ".partial", FileMode.CreateNew, FileAccess.Write)))
                            tree.Write(file);
                        File.Move(detail + ".partial", Path.ChangeExtension(path, ".tree.csv"));
                    }
                    if (items != null)
                    {
                        using (var file = new StreamWriter(new FileStream(detail + ".partial", FileMode.CreateNew, FileAccess.Write)))
                            items.Write(file);
                        File.Move(detail + ".partial", Path.ChangeExtension(path, ".items.csv"));
                    }
                    File.WriteAllText(Path.ChangeExtension(path, ".txt"), summary + Environment.NewLine + reason);
                }
                catch (Exception error)
                {
                    Volatile.Write(ref outcome, $"Raw CSV saved: {name} / context incomplete: {error.GetType().Name}");
                    return;
                }
                finally { File.Delete(detail + ".partial"); }
                Volatile.Write(ref lastSummary, summary);
                Volatile.Write(ref outcome, $"性能采样 / Capture: {batch.Count} samples ({reason}) · {name}");
                DiagnosticLog.Append("capture exported: " + path + " reason=" + reason + " samples=" + batch.Count);
            }
            catch (Exception error)
            {
                Volatile.Write(ref outcome, "Capture export error: " + error.GetType().Name);
                DiagnosticLog.Append("capture export failed: " + error.GetType().Name);
            }
            finally { Volatile.Write(ref exporting, 0); }
        }
    }
}
