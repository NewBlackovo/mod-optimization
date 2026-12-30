using System;
using System.Diagnostics;
using System.Reflection;
using Barotrauma;
using Barotrauma.LuaCs;
using HarmonyLib;

[assembly: System.Runtime.CompilerServices.IgnoresAccessChecksTo("Barotrauma")]
[assembly: System.Runtime.CompilerServices.IgnoresAccessChecksTo("BarotraumaCore")]
[assembly: System.Runtime.CompilerServices.IgnoresAccessChecksTo("DedicatedServer")]
// Since 1.15 LuaCs is a separate plugin assembly. The Lua bridge and the loader
// lifetime fix read its private members, which needs a runtime access grant too.
[assembly: System.Runtime.CompilerServices.IgnoresAccessChecksTo("LuaCsForBarotraumaPluginClient")]
[assembly: System.Runtime.CompilerServices.IgnoresAccessChecksTo("LuaCsForBarotraumaPluginServer")]

namespace ReboundGuard
{
    public partial class Plugin : IAssemblyPlugin
    {
        internal const string HarmonyId = "barotrauma.reboundguard.experimental.v0510rc1";
        internal const string ModVersion = "1.0.0";
        internal const string BuildLabel = "v11541-dev-1000-21";
        private Harmony harmony;
        private static long windowStart;
        private static int steps;
        private static double simulated, workMs, worstMs;
        private static bool activeWindow;
        [ThreadStatic] private static long stepGcStart;
        internal static int LargeCorrections, AdjustedCorrections;
        internal static double WorstOriginalJump, WorstAdjustedJump;
        internal static bool ClientPatchInstalled;

        // LuaCs can (rarely, observed once in ~40 dedicated-server starts) instantiate this plugin
        // twice in one process. Every instance shares the Harmony owner id, so a second
        // instance that failed or was disposed would UnpatchSelf() the first one's patches and
        // silently disable the mod. The process-wide marker (AppDomain data, shared even by two
        // separately compiled copies of this assembly) keeps exactly one active instance.
        private const string ActiveInstanceKey = "ReboundGuard.ActiveInstance";
        private bool attempted, loaded;
        private bool OwnsInstance => ReferenceEquals(AppDomain.CurrentDomain.GetData(ActiveInstanceKey), this);

        public void Initialize()
        {
            // LuaCs lifecycle callbacks run on the game thread. Keep the cross-assembly
            // reservation atomic and never hold its lock across calls into the game.
            bool duplicate;
            lock (AppDomain.CurrentDomain)
            {
                if (attempted) return;
                attempted = true;
                duplicate = AppDomain.CurrentDomain.GetData(ActiveInstanceKey) != null;
                if (!duplicate) AppDomain.CurrentDomain.SetData(ActiveInstanceKey, this);
            }
            if (duplicate)
            {
                Console.WriteLine("[ReboundGuard] duplicate plugin instance ignored; the first instance stays active");
                return;
            }
            try
            {
                harmony = new Harmony(HarmonyId);
                DiagnosticLog.Start();
                SettingsOverrides.Load();
                MetricsCsv.Start();
                CrashEvidence.Start();
                NativeModHotPaths.Start();
                ResetServerCaches();
                StatusReport.ResetEffects();
                TryInstall("round cache lifetime", () => RoundRetention.Install(harmony));
                GcPacing.Reset();
                ResetWindow();
                SubsystemProfiler.Reset();
                BinaryEvidence.Report();
                if (Settings.Diagnostics || Settings.GcPacingMegabytes > 0)
                {
                    harmony.Patch(AccessTools.Method(typeof(GameScreen), "Update", new[] { typeof(double) }),
                        prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeStep)),
                        postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterStep)),
                        finalizer: new HarmonyMethod(typeof(Plugin), nameof(FinishStep)));
                }
                InstallClientPatch(harmony);
                InstallServerPatch(harmony);
#if SERVER
                TryInstall("network peaks", () => NetworkPeak.Install(harmony));
                TryInstall("AI candidate locals", () => CandidateLocals.Install(harmony));
                TryInstall("AI item rules", () => ItemTargetRules.Install(harmony));
                TryInstall("AI item tag screen", ItemTagScreen.Install);
#endif
                LuaBridgeOptimizer.Install(harmony);
                LoadingLifecyclePatch.Install(harmony);
                BodyMaintenance.Install(harmony);
                ContainerEffectFastPath.Install(harmony);
                // The runtime CPU count is fixed for the life of this process. Keep the
                // normal probes for detailed reports. Never bypass the >=4 CPU safety checks.
                bool serialLabEligible =
                    Environment.ProcessorCount < 4 && !Settings.FullDiagnostics &&
                    !Settings.DetailedProfiling && !Settings.CaptureProfiler;
                bool omitPreparation = serialLabEligible &&
                    (Settings.LabSkipIneligibleConstraintHooks || Settings.LabSkipIneligiblePreparation);
                bool omitSolver = serialLabEligible &&
                    (Settings.LabSkipIneligibleConstraintHooks || Settings.LabSkipIneligibleSolver);
                if (omitPreparation && omitSolver)
                    Log("lab: native serial constraints; parallel hooks omitted; processors=" + Environment.ProcessorCount);
                else if (omitPreparation || omitSolver)
                    Log("lab: native serial constraints; omitted=" + (omitPreparation ? "preparation" : "solver") +
                        "; processors=" + Environment.ProcessorCount);
                if (!omitPreparation)
                    ParallelConstraintPreparation.Install(harmony);
                NearbyItemIndex.Install(harmony);
                TryInstall("target plans", () => TargetPlans.Install(harmony));
                TryInstall("power dispatch", () => PowerDispatch.Install(harmony));
                TryInstall("crew candidates", () => CrewCandidates.Install(harmony));
                TryInstall("path frontier", () => PathFrontier.Install(harmony));
                if (Settings.DetailedProfiling && Settings.ProfileCharacterUpdates)
                    TryInstall("character diagnosis", () => CrewTimings.Install(harmony));
                TryInstall("item dispatch", () => ItemDispatch.Install(harmony));
                TryInstall("removal queue", () => RemovalQueue.Install(harmony));
                TryInstall("item creation", () => ItemCreation.Install(harmony));
                TryInstall("free islands", () => FreeIslandBatch.Install(harmony));
                ColliderUpdateFix.Install(harmony);
                LuaEventFastPath.Install(harmony);
                TryInstall("wearable conditions", () => WearableConditions.Install(harmony));
                ActiveBodyIndex.Install(harmony);
                VoltageFastPath.Install(harmony);
                TryInstall("upgrade sanity fast path", () => UpgradeSanityFastPath.Install(harmony));
                TryInstall("cleanable item index", () => CleanableItemIndex.Install(harmony));
                TryInstall("auto item placer fast path", () => AutoItemPlacerFastPath.Install(harmony));
                TryInstall("physics joint timer skip", () => IslandTimerFix.Install(harmony));
                TryInstall("enum range cache", () => EnumRangeCache.Install(harmony));
                TryInstall("AI target priority fast path", () => AiTargetPriorityFastPath.Install(harmony));
                TryInstall("property change list cache", () => PropertyListCache.Install(harmony));
                Safely("status command", StatusReport.InstallCommand);
                Safely("status window", () => StatusReport.InstallWindow(harmony));
                if (!omitSolver) ConstraintSolverResearch.Install(harmony);
                Safely("ProjectEP check", ProjectEpCompat.CheckOwnPatches);
                if (Settings.CaptureProfiler) Safely("capture profiler", () => CaptureProfiler.Install(harmony));
                ItemSamples.Installed = false;
                if (Settings.CaptureProfiler && Settings.TraceItems) Safely("item samples", () => ItemSamples.Install(harmony));
                if (Settings.OutpostDiagnostics) Safely("outpost observer", OutpostDiagnostics.Install);
                if (Settings.DetailedProfiling) { SubsystemProfiler.Install(harmony); }
                Log("loaded; version=" + ModVersion + "; build=" + BuildLabel + "; game=" + GameVersions.Current + "; role=" + GameVersions.Role +
                    "; profile=" + SettingsOverrides.Profile + " (" + SettingsOverrides.Source + "); metrics_csv=" + MetricsCsv.CurrentPath +
                    "; simulation monitor=" + Settings.Diagnostics +
                    "; full diagnostics=" + Settings.FullDiagnostics +
                    "; gc pacing threshold_mib=" + Settings.GcPacingMegabytes +
                    "; client correction patch=" + ClientPatchInstalled +
                    "; experimental correction=" + Settings.ApplyExperimentalCorrection +
                    "; diagnostic_file=" + DiagnosticLog.CurrentPath + "; diagnostic_error=" + DiagnosticLog.Failure);
                Log(GameVersions.IsServer ? "控制台输入 rg 查看中文运行状态 (status report)" : "按 F3 输入 rg 打开中文状态窗口 (status window)；rg text 输出到控制台");
                loaded = true;
            }
            catch (Exception exception)
            {
                Cleanup("initialization failed; rolling back: " + exception.GetType().Name + ": " + exception.Message);
            }
        }

        static partial void InstallClientPatch(Harmony patcher);
        static partial void InstallServerPatch(Harmony patcher);
        public void PreInitPatching() { }
        public void OnLoadCompleted()
        {
            if (!loaded || !OwnsInstance) return;
            BodyMaintenance.RefreshSafety();
            Safely("1.0 patch owners", FeatureGate.Refresh);
            if (Settings.OutpostDiagnostics) Safely("outpost observer DLC", OutpostDiagnostics.AttachDlc);
        }
        public void Dispose()
        {
            if (!loaded || !OwnsInstance) return;
            loaded = false;
            Cleanup("unloaded; version=" + ModVersion);
        }

        private void Cleanup(string message)
        {
            // A late Dispose or OnLoadCompleted on a failed instance must never
            // unpatch a replacement. Reserve the owner until cleanup has finished.
            try
            {
                Safely("lifecycle log", () => Log(message));
                ReleaseResources();
            }
            finally
            {
                harmony = null;
                lock (AppDomain.CurrentDomain)
                {
                    if (OwnsInstance) AppDomain.CurrentDomain.SetData(ActiveInstanceKey, null);
                }
            }
        }

        private void ReleaseResources()
        {
            // Each step is independent: a failure in one must not leave our Harmony
            // patches installed in a process that is unloading this assembly.
            Safely("native hot paths", () => NativeModHotPaths.Stop(true));
            Safely("Lua bridge", LuaBridgeOptimizer.Stop);
            if (Settings.OutpostDiagnostics) Safely("outpost observer", OutpostDiagnostics.Stop);
            Safely("feature gates", FeatureGate.Reset);
            Safely("path frontier", PathFrontier.Reset);
            Safely("round cache lifetime", RoundRetention.Reset);
            Safely("harmony", () => harmony?.UnpatchSelf());
            if (Settings.CaptureProfiler) Safely("capture profiler", CaptureProfiler.EndOnUnload);
            Safely("background work", () => ModWorkScope.Shutdown());
            Safely("status command", StatusReport.RemoveCommand);
            Safely("crash handler", CrashEvidence.Stop);
#if SERVER
            Safely("item spawn event order", ItemSpawnEventOrder.Stop);
            Safely("network peaks", NetworkPeak.Reset);
            Safely("AI candidate locals", CandidateLocals.Reset);
            Safely("AI item rules", ItemTargetRules.Reset);
            Safely("AI item tag screen", ItemTagScreen.Reset);
#endif
            Safely("server caches", () => ResetServerCaches());
            Safely("client network", () => ResetClientNetwork());
            ClientPatchInstalled = false;
            Safely("body maintenance", BodyMaintenance.Reset);
            Safely("container effects", ContainerEffectFastPath.Reset);
            Safely("target plans", TargetPlans.Reset);
            Safely("power dispatch", PowerDispatch.Reset);
            Safely("crew candidates", CrewCandidates.Reset);
            Safely("item dispatch", ItemDispatch.Reset);
            Safely("removal queue", RemovalQueue.Reset);
            Safely("item creation", ItemCreation.Reset);
            Safely("free islands", FreeIslandBatch.Reset);
            Safely("nearby items", NearbyItemIndex.Reset);
            Safely("constraint preparation", ParallelConstraintPreparation.Reset);
            Safely("collider update", ColliderUpdateFix.Reset);
            Safely("Lua events", LuaEventFastPath.Reset);
            Safely("wearables", WearableConditions.Reset);
            Safely("active bodies", ActiveBodyIndex.Reset);
            Safely("voltage", VoltageFastPath.Reset);
            Safely("upgrade sanity", UpgradeSanityFastPath.Reset);
            Safely("cleanable items", CleanableItemIndex.Reset);
            Safely("island timer", IslandTimerFix.Reset);
            Safely("enum ranges", EnumRangeCache.Reset);
            Safely("AI priority", AiTargetPriorityFastPath.Reset);
            Safely("item placement", AutoItemPlacerFastPath.Reset);
            Safely("property lists", PropertyListCache.Reset);
            Safely("subsystem profiler", SubsystemProfiler.Reset);
            Safely("metrics window", () => ResetWindow());
            Safely("diagnostic log", DiagnosticLog.Stop);
        }

        // Local step metrics are opt-in. Keep the normal network-only monitor unchanged.
        private static readonly bool ClientRuntime = !GameVersions.IsServer;
        private static bool InMeasuredSession => GameMain.GameSession != null &&
            (GameMain.NetworkMember != null || (ClientRuntime && Settings.DetailedProfiling));

        private static void BeforeStep(out long __state)
        {
            __state = 0;
            if (!Settings.Diagnostics || !InMeasuredSession) return;
            if (!activeWindow)
            {
                MetricsCsv.BeginWindow();
                if (Settings.FullDiagnostics) StepHealth.Reset();
            }
            if (Settings.DetailedProfiling)
            {
                ObserveClientStep();
                SubsystemProfiler.BeginStep();
            }
            if (Settings.FullDiagnostics) stepGcStart = StepHealth.CollectionTotal();
            __state = Stopwatch.GetTimestamp();
        }

        private static void FinishStep(Exception __exception)
        {
            if (Settings.DetailedProfiling) SubsystemProfiler.EndStep();
            if (__exception != null) CrashEvidence.Record("GameScreen.Update exception (not suppressed)", __exception);
        }

        private static void AfterStep(double deltaTime, long __state)
        {
            if (Settings.GcPacingMegabytes > 0)
            {
                // Keep pacing independent of telemetry. When measuring, include its pause.
                try { GcPacing.Tick(); }
                catch (Exception error) { Settings.GcPacingMegabytes = 0; Log("gc pacing disabled after error: " + error.GetType().Name); }
            }
            if (!InMeasuredSession)
            {
                if (activeWindow) ResetWindow();
                return;
            }
            if (__state == 0) return;
            long now = Stopwatch.GetTimestamp();
            if (!activeWindow)
            {
                windowStart = __state;
                activeWindow = true;
            }
            double elapsedMs = (now - __state) * 1000.0 / Stopwatch.Frequency;
            if (Settings.FullDiagnostics) StepHealth.Observe(elapsedMs, __state, now, stepGcStart);
            if (Settings.DetailedProfiling) SaveLifecycleStep(steps+1, elapsedMs, stepGcStart);
            MetricsCsv.ObserveStep(elapsedMs);
            steps++;
            simulated += deltaTime;
            workMs += elapsedMs;
            worstMs = Math.Max(worstMs, elapsedMs);
            double wall = (now - windowStart) / (double)Stopwatch.Frequency;
            if (wall < 10.0) return;
            Log(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "simulation window={0:F1}s updates/s={1:F1} sim/wall={2:F2} avg_update_ms={3:F2} max_update_ms={4:F2}; " +
                "large_corrections={5} adjusted={6} max_original_jump={7:F2} max_adjusted_jump={8:F2} sim_units; correction_enabled={9}",
                wall, steps / wall, simulated / wall, workMs / steps, worstMs,
                LargeCorrections, AdjustedCorrections, WorstOriginalJump, WorstAdjustedJump,
                Settings.ApplyExperimentalCorrection && ClientPatchInstalled));
            MetricsCsv.Record("correction_large", LargeCorrections);
            MetricsCsv.Record("correction_adjusted", AdjustedCorrections);
#if SERVER
            MetricsCsv.Record("ai_capture_scans_total", CandidateLocals.Scans);
            MetricsCsv.Record("ai_item_scans_total", ItemTargetRules.Scans);
            MetricsCsv.Record("ai_tag_screen_queries_total", ItemTagScreen.Queries);
            MetricsCsv.Record("ai_tag_screen_rejected_total", ItemTagScreen.Rejected);
            MetricsCsv.Record("ai_tag_screen_checked_total", ItemTagScreen.Checked);
#endif
            if (!GameVersions.IsServer && ClientPatchInstalled) CorrectionTelemetry.RecordWindow();
            StatusReport.CaptureEffects();
            ItemDispatch.CaptureWindow();
#if SERVER
            NetworkPeak.Capture();
            RosterPackets.Capture();
            CampaignMetadataReuse.Capture();
            TransferRead.Capture();
#endif
            if (Settings.FullDiagnostics) ReportDiagnosticWindow(now);
            else GcPacing.RecordWindow();
            if (DiagnosticLog.Failure != null) DebugConsole.NewMessage("[ReboundGuard] report file error: " + DiagnosticLog.Failure);
            MetricsCsv.EndWindow(wall, simulated);
            ResetWindow(false);
        }

        private static void ReportDiagnosticWindow(long now)
        {
            RoundRetention.Sample();
            Log(PathFrontier.Report());
            Log("body maintenance: " + BodyMaintenance.Report());
            Log(ContainerEffectFastPath.Report());
            Log(GcPacing.Report());
            Log(ParallelConstraintPreparation.Report());
            Log(NearbyItemIndex.Report());
            Log(ColliderUpdateFix.Report());
            Log(LuaEventFastPath.Report());
            if (WearableConditions.Installed) Log(WearableConditions.Report());
            Log(ActiveBodyIndex.Report());
            Log(VoltageFastPath.Report());
            Log(UpgradeSanityFastPath.Report());
            Log(CleanableItemIndex.Report());
            Log(IslandTimerFix.Report());
            Log(EnumRangeCache.Report());
            Log(AiTargetPriorityFastPath.Report());
            Log(PropertyListCache.Report());
            Log(AutoItemPlacerFastPath.Report());
            if (ProjectEpCompat.Detected) Log(ProjectEpCompat.Report());
            Log(StepHealth.Report(now));
            ReportClientFrames();
            Log(CrashEvidence.MemoryReport());
            Log(CorrectionTelemetry.Report());
            Log(NativeModHotPaths.Report());
            Log(LuaBridgeOptimizer.Report());
            if (Settings.ParallelConstraintSolver) Log(ConstraintSolverResearch.Report());
            if (Settings.DetailedProfiling) { Log(SubsystemProfiler.WorstStepReport()); Log(SubsystemProfiler.Report()); }
            ReportServer();
        }

        static partial void SaveLifecycleStep(int index, double elapsed, long gcStart);
        static partial void ReportServer();
        static partial void ObserveClientStep();
        static partial void ReportClientFrames();
        static partial void ResetServerCaches();
        static partial void ResetClientNetwork();

        private static void ResetWindow(bool inactive = true)
        {
            windowStart = Stopwatch.GetTimestamp();
            activeWindow = !inactive;
            if (Settings.FullDiagnostics) StepHealth.Reset(inactive);
            if (inactive) MetricsCsv.BeginWindow();
            CorrectionTelemetry.Reset();
            steps = LargeCorrections = AdjustedCorrections = 0;
            simulated = workMs = worstMs = WorstOriginalJump = WorstAdjustedJump = 0;
        }

        internal static void Safely(string step, Action action)
        {
            try { action(); }
            catch (Exception error)
            {
                string message = "step failed (" + step + "): " + error.GetType().Name + ": " + error.Message;
                try { Log(message); }
                catch { DiagnosticLog.Append(message); } // DebugConsole can itself be unavailable during teardown.
            }
        }

        // For features enabled on a new game build: an unknown IL shape disables only
        // that feature instead of unwinding every other patch in Initialize.
        internal static bool TryInstall(string feature, Action install)
        {
            try { install(); return true; }
            catch (Exception error) { Log(feature + " not installed: " + error.GetType().Name + ": " + error.Message); return false; }
        }

        // Everything goes to the report file (ReboundGuardReports/*.log). The F3 console only shows what a
        // player needs to see: the load line, failures/fallbacks and switch changes. The 10 s window reports
        // and per-feature "installed" lines stay out of it unless Settings.ConsoleVerbose is on.
        internal static void Log(string message)
        {
            if (Settings.ConsoleVerbose || ConsoleWorthy(message)) DebugConsole.NewMessage("[ReboundGuard] " + message);
            DiagnosticLog.Append(message);
        }
        internal static bool ConsoleAvailable = true; // the console switch always exists (F7 status lookup)
        private static bool ConsoleWorthy(string m) =>
            m.StartsWith("loaded;", StringComparison.Ordinal) || m.StartsWith("unloaded;", StringComparison.Ordinal) ||
            m.StartsWith("live switch", StringComparison.Ordinal) || m.StartsWith("控制台输入", StringComparison.Ordinal) || m.StartsWith("按 F3", StringComparison.Ordinal) ||
            (m.Contains("not installed", StringComparison.Ordinal) && !m.Contains("disabled", StringComparison.Ordinal)) ||
            m.Contains("failed", StringComparison.Ordinal) || m.Contains("error:", StringComparison.Ordinal) || m.Contains(" error", StringComparison.Ordinal) ||
            m.Contains("Exception", StringComparison.Ordinal) || m.Contains("unreadable", StringComparison.Ordinal) || m.Contains("unavailable", StringComparison.Ordinal) ||
            m.Contains("fallback:", StringComparison.Ordinal) || m.Contains("patches removed", StringComparison.Ordinal);
    }
}
