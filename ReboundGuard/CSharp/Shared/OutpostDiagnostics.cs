using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Barotrauma;
using Barotrauma.Plugins;
using HarmonyLib;

namespace ReboundGuard
{
    // Explicitly enabled observer. It never calls DLC getters that create state
    // or suppresses original methods. Samples retain only numbers and strings.
    internal static partial class OutpostDiagnostics
    {
        private const int WindowSeconds = 10;
        private static readonly TimeSpan Interval = TimeSpan.FromSeconds(WindowSeconds);
        private static readonly object Gate = new object();
        private static readonly Dictionary<MethodBase, Timer> Timers = new Dictionary<MethodBase, Timer>();
        private static readonly double[] Bounds = { .01, .05, .1, .25, .5, 1, 2, 4, 8, 12, 16.667, 20, 25, 33.334, 50, 75, 100, 150, 250, 500, 1000, 3000 };
        private static readonly Timer FrameIntervals = new Timer("client.frame_interval"), FrameDraw = new Timer("client.draw");
        private static string path, label = "unmarked", lastSummary;
        private static long windowStart, lastDraw, allocatedStart;
        private static TimeSpan pauseStart;
        private static int entry, windowGen0, windowGen1, windowGen2;
        private static bool installed, dlcScanned;
        private static PropertyInfo ownedProperty, populationProperty;
        private static Assembly dlcAssembly;
        private static Type workstationType;
        private static Harmony observer;
        private static double simulatedSeconds;

        internal sealed class Timer
        {
            internal readonly string Name;
            private readonly int[] bins = new int[Bounds.Length + 1];
            internal int Count, Faults;
            internal double Total, Max;
            internal long Allocated;
            internal Timer(string name) { Name = name; }

            internal void Add(double ms, long bytes, bool fault)
            {
                int index = Array.BinarySearch(Bounds, ms);
                bins[index < 0 ? ~index : index]++;
                Count++;
                Total += ms;
                Max = Math.Max(Max, ms);
                Allocated += bytes;
                if (fault) Faults++;
            }

            internal double Quantile(double p)
            {
                int target = (int)Math.Ceiling(Count * p), seen = 0;
                for (int i = 0; i < Bounds.Length; i++)
                {
                    seen += bins[i];
                    if (seen >= target) return Math.Min(Bounds[i], Max);
                }
                return Max;
            }

            internal void Clear()
            {
                Array.Clear(bins);
                Count = Faults = 0;
                Total = Max = 0;
                Allocated = 0;
            }
        }

        internal static void Install()
        {
            if (!Settings.OutpostDiagnostics || installed) return;
            if (!GameVersions.IsPluginEra(GameVersions.Current))
            {
                Plugin.Log("outpost diagnostics unavailable: unsupported game version");
                return;
            }

            observer = new Harmony(Plugin.HarmonyId + ".outpost-observer");
            path = DiagnosticLog.CurrentPath is string logPath ? Path.ChangeExtension(logPath, null) + "_outpost.csv" : null;
            var tick = AccessTools.DeclaredMethod(typeof(GameScreen), "Update", new[] { typeof(double) });
            if (!Add(tick, "simulation.step", nameof(FinishTick)))
            {
                Stop();
                Plugin.Log("outpost diagnostics unavailable: simulation update target missing or incompatible");
                return;
            }
            installed = true;
            Add(AccessTools.DeclaredMethod(typeof(GameSession), "StartRound", new[] { typeof(LevelData), typeof(bool) }), "load.round", nameof(FinishRound));
            Add(typeof(OutpostGenerator), "Generate", "load.outpost", typeof(OutpostGenerationParams), typeof(Location), typeof(bool), typeof(bool));
            Add(typeof(Level), "CreateOutposts", "load.create_outposts", Type.EmptyTypes);
            Add(typeof(SubmarineInfo), "OnNPCsChanged", "outpost.npcs_changed", Type.EmptyTypes);
            InstallRole();
            if (Settings.OutpostDetailedDiagnostics)
            {
                Add(AccessTools.Method(typeof(Character), "UpdateAll"), "simulation.characters");
                Add(AccessTools.Method(typeof(MapEntity), "UpdateAll"), "simulation.map_entities");
                Add(AccessTools.Method(typeof(Barotrauma.Items.Components.Powered), "UpdatePower"), "simulation.power");
                Add(AccessTools.Method(typeof(FarseerPhysics.Dynamics.World), "Step", new[] { typeof(float) }), "simulation.physics");
                if (Settings.OutpostLuaSignalDiagnostics)
                    Add(AccessTools.DeclaredMethod(typeof(Barotrauma.LuaCs.HarmonyEventPatchesService), "Connection_SendSignal_Post"), "luacs.signal_dispatch_entry");
            }
            AttachDlc();
            Begin();
            Plugin.Log("outpost observer enabled; detailed=" + Settings.OutpostDetailedDiagnostics + "; csv=" + (path ?? "(unavailable)"));
        }

        internal static void AttachDlc()
        {
            if (!installed || dlcScanned) return;
            Assembly dlc = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a =>
                (a.GetName().Name == "HomeAndHarborClient" || a.GetName().Name == "HomeAndHarborServer") &&
                a.GetType("HomeAndHarbor.PersistentOutpostData", false) != null);
            if (dlc == null) return;
            dlcScanned = true;
            dlcAssembly = dlc;

            Type data = dlc.GetType("HomeAndHarbor.PersistentOutpostData", false);
            ownedProperty = AccessTools.Property(data, "IsPlayerOwned");
            Type dwellers = dlc.GetType("HomeAndHarbor.OutpostDwellerManager", false);
            populationProperty = dwellers == null ? null : AccessTools.Property(dwellers, "CurrentPopulation");
            workstationType = dlc.GetType("HomeAndHarbor.WorkstationComponent", false);

            Add(dlc.GetType("HomeAndHarbor.OutpostBuilder", false), "LoadOutpost", "dlc.load_outpost", typeof(OutpostGenerationParams), data, typeof(bool), typeof(bool));
            Add(dlc.GetType("HomeAndHarbor.OutpostDwellerManager", false), "SpawnNPCs", "dlc.spawn_residents", typeof(Submarine));
            Type economy = dlc.GetType("HomeAndHarbor.EconomyHooks", false);
            Add(economy, "OnEnterOutpost", "dlc.enter_economy", typeof(CampaignMode), typeof(Location), typeof(Submarine));
            Add(economy, "OnLeaveOutpost", "dlc.leave_economy", typeof(CampaignMode));
            Add(economy, "OnOutpostNPCsChanged", "dlc.npcs_changed", typeof(CampaignMode), typeof(Location), typeof(Submarine));
            Add(economy, "RefreshResourceGenerators", "dlc.refresh_generators", typeof(Submarine), data);
            Add(dlc.GetType("HomeAndHarbor.Resources.NPCResource", false), "RefreshAmount", "dlc.refresh_npc_resource", typeof(Submarine), data);
            if (Settings.OutpostDetailedDiagnostics)
            {
                Add(workstationType, "ShouldResourceGeneratorBeActive", "dlc.workstation_check", Type.EmptyTypes);
                Add(workstationType, "CrewAIOperate", "dlc.workstation_ai", typeof(float), typeof(Character), typeof(AIObjectiveOperateItem));
                if (!GameVersions.IsServer)
                {
                    Type management = dlc.GetType("HomeAndHarbor.OutpostManagementUI", false);
                    Add(management, "UpdateUI", "dlc.management_ui_tick", typeof(GameMode), typeof(float));
                    Add(management, "GetResourceGenerationForResource", "dlc.management_resource_estimate",
                        dlc.GetType("HomeAndHarbor.Resource", false));
                    Add(dlc.GetType("HomeAndHarbor.OutpostResourcesUI", false), "UpdateUI", "dlc.resources_ui", typeof(float).MakeByRefType());
                }
            }
            Plugin.Log("outpost observer DLC assembly detected: " + dlc.GetName().FullName);
        }

        private static void Add(Type type, string name, string metric, params Type[] parameters) =>
            Add(type == null || parameters.Any(p => p == null) ? null : AccessTools.DeclaredMethod(type, name, parameters), metric);

        private static bool Add(MethodInfo method, string metric, string finalizer = nameof(Finish))
        {
            if (method == null || method.IsAbstract || method.ContainsGenericParameters || method.GetMethodBody() == null)
            {
                Plugin.Log("outpost observer target unavailable: " + metric);
                return false;
            }
            try
            {
                lock (Gate) Timers[method] = new Timer(metric);
                observer.Patch(method, prefix: SubsystemProfiler.TimerPrefix(method, typeof(OutpostDiagnostics), nameof(Start)),
                    finalizer: new HarmonyMethod(typeof(OutpostDiagnostics), finalizer));
                Plugin.Log("outpost observer target installed: " + metric);
                return true;
            }
            catch (Exception error)
            {
                lock (Gate) Timers.Remove(method);
                Plugin.Log("outpost observer target skipped: " + metric + "; " + error.GetType().Name);
                return false;
            }
        }

        private static void Start(out (long timestamp, long bytes) __state)
        {
            __state = (Stopwatch.GetTimestamp(), Settings.OutpostDetailedDiagnostics ? GC.GetAllocatedBytesForCurrentThread() : 0);
        }

        private static void Finish(MethodBase __originalMethod, (long timestamp, long bytes) __state, Exception __exception)
        {
            if (__state.timestamp == 0) return;
            long end = Stopwatch.GetTimestamp();
            long bytes = Settings.OutpostDetailedDiagnostics ? GC.GetAllocatedBytesForCurrentThread() - __state.bytes : 0;
            lock (Gate)
                if (Timers.TryGetValue(__originalMethod, out var timer))
                    timer.Add(Elapsed(__state.timestamp, end), bytes, __exception != null);
        }

        private static void FinishTick(MethodBase __originalMethod, (long timestamp, long bytes) __state, Exception __exception, double __0)
        {
            if (!installed || __exception != null || __state.timestamp == 0 || GameMain.GameSession == null) return;
            Finish(__originalMethod, __state, null);
            simulatedSeconds += __0;
            long now = Stopwatch.GetTimestamp();
            if (Stopwatch.GetElapsedTime(windowStart, now) < Interval) return;
            // DLC can be enabled after LuaCs starts. Retry only at a report boundary.
            Guard(AttachDlc);
            Guard(Flush);
        }

        private static void Begin()
        {
            windowStart = Stopwatch.GetTimestamp();
            allocatedStart = GC.GetTotalAllocatedBytes(false);
            pauseStart = GC.GetTotalPauseDuration();
            windowGen0 = GC.CollectionCount(0);
            windowGen1 = GC.CollectionCount(1);
            windowGen2 = GC.CollectionCount(2);
            simulatedSeconds = 0;
        }

        private static double Elapsed(long start, long end) => (end - start) * 1000.0 / Stopwatch.Frequency;

        internal static string Command(string[] args)
        {
            if (!installed) return "哨站诊断未启用。设置 OutpostDiagnostics=true 后重启。";
            if (args.Length > 1 && args[1] == "mark")
            {
                if (args.Length != 3 || args[2].Length > 48 || args[2].Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_' && c != '-'))
                    return "用法 rg outpost mark <1–48位英数字、下划线或连字符>";
                Guard(Flush);
                label = args[2];
                return "哨站诊断阶段标记已设为 " + label;
            }
            if (args.Length == 2 && args[1] == "flush") Guard(Flush);
            return (lastSummary ?? "等待第一个诊断窗口") + " · 当前标记 " + label + " · " + (path ?? "CSV 路径不可用");
        }

        internal static string Summary => installed ? lastSummary ?? "哨站诊断已启用，等待首个窗口。" : null;

        private static void Guard(Action action)
        {
            try { action(); }
            catch (Exception error) { Plugin.Log("outpost observer error: " + error.GetType().Name + "; " + error.Message); }
        }

        internal static void Stop()
        {
            if (installed) Guard(Flush);
            observer?.UnpatchSelf();
            observer = null;
            lock (Gate)
            {
                Timers.Clear();
                FrameIntervals.Clear();
                FrameDraw.Clear();
            }
            installed = dlcScanned = false;
            lastDraw = 0;
            entry = 0;
            label = "unmarked";
            lastSummary = path = null;
            dlcAssembly = null;
            ownedProperty = populationProperty = null;
            workstationType = null;
        }

        static partial void InstallRole();
        static partial void ObserveRole(Level level, ref string site, ref string mode);
        static partial void ObserveRoleCounters(StringBuilder context);

        private static void Flush()
        {
            long now = Stopwatch.GetTimestamp();
            string context = BuildContext();
            var rows = new StringBuilder();
            string time = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            lock (Gate)
            {
                if (!Timers.Values.Any(t => t.Count != 0) && FrameDraw.Count == 0)
                {
                    Begin();
                    lastDraw = 0;
                    return;
                }
                foreach (var timer in Timers.Values.Concat(new[] { FrameIntervals, FrameDraw }))
                {
                    if (timer.Count != 0)
                    {
                        rows.Append(FormattableString.Invariant(
                            $"{time},{entry},{label},{Elapsed(windowStart, now):F3},{timer.Name},{timer.Count},{timer.Total:F4},{timer.Quantile(.50):F4},{timer.Quantile(.95):F4},{timer.Quantile(.99):F4},{timer.Max:F4},{timer.Allocated},{timer.Faults},{context}\n"));
                    }
                    timer.Clear();
                }
            }
            Begin();
            lastSummary = "哨站诊断 · 进入计数 " + entry + " · 阶段 " + label;
            if (path == null) return;
            try
            {
                if (!File.Exists(path))
                    File.AppendAllText(path, "utc,round_starts,marker,window_ms,metric,calls,total_ms,p50_ms_upper,p95_ms_upper,p99_ms_upper,max_ms,thread_alloc_bytes,faults,context\n");
                File.AppendAllText(path, rows.ToString());
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                Plugin.Log("outpost CSV unavailable: " + error.GetType().Name);
                path = null;
            }
        }

        private static string BuildContext()
        {
            var session = GameMain.GameSession;
            Level level = session == null ? null : Level.Loaded;
            string site = "not_applicable", mode = GameVersions.IsServer ? "dedicated" : "client";
            ObserveRole(level, ref site, ref mode);
            var context = new StringBuilder();
            context.Append(FormattableString.Invariant(
                $"game={GameVersions.Current};rg={Plugin.ModVersion};role={mode};position={site};level={level?.Type.ToString() ?? "none"};level_seed={level?.Seed ?? "none"};location_type={level?.StartLocation?.Type?.Identifier.ToString() ?? "none"};has_dlc_assembly={dlcScanned};detailed={Settings.OutpostDetailedDiagnostics}"));
            double wall = Stopwatch.GetElapsedTime(windowStart).TotalSeconds;
            context.Append(FormattableString.Invariant(
                $";allocated_bytes={GC.GetTotalAllocatedBytes(false) - allocatedStart};gc_pause_ms={(GC.GetTotalPauseDuration() - pauseStart).TotalMilliseconds:F3};gen0={GC.CollectionCount(0) - windowGen0};gen1={GC.CollectionCount(1) - windowGen1};gen2={GC.CollectionCount(2) - windowGen2};working_set_bytes={Environment.WorkingSet};managed_bytes={GC.GetTotalMemory(false)}"));
            if (wall > 0) context.Append(FormattableString.Invariant($";simulation_per_wall={simulatedSeconds / wall:F4};alloc_mib_per_s={(GC.GetTotalAllocatedBytes(false) - allocatedStart) / 1048576.0 / wall:F4}"));
            ObserveRoleCounters(context);
            if (level?.StartOutpost is Submarine station)
            {
                int items = 0, active = 0, containers = 0, workstations = 0, electrical = 0, hulls = 0, gaps = 0, waypoints = 0, npcs = 0;
                var stationSubs = new HashSet<Submarine>(station.GetConnectedSubs().Where(s => s.Info?.IsOutpost == true));
                stationSubs.Add(station);
                foreach (Item item in Item.ItemList)
                {
                    if (!stationSubs.Contains(item.Submarine)) continue;
                    items++;
                    if (item.IsActive) active++;
                    if (item.OwnInventory != null) containers++;
                    bool powered = false;
                    foreach (var component in item.Components)
                    {
                        if (workstationType?.IsInstanceOfType(component) == true) workstations++;
                        powered |= component is Barotrauma.Items.Components.Powered;
                    }
                    if (powered) electrical++;
                }
                foreach (Hull hull in Hull.HullList) if (stationSubs.Contains(hull.Submarine)) hulls++;
                foreach (Gap gap in Gap.GapList) if (stationSubs.Contains(gap.Submarine)) gaps++;
                foreach (WayPoint point in WayPoint.WayPointList) if (stationSubs.Contains(point.Submarine)) waypoints++;
                foreach (Character _ in station.Info.GetOutpostNPCs()) npcs++;
                string owned = "unknown", residents = "unknown";
                if (dlcAssembly != null && level.StartLocation != null)
                {
                    Guard(() =>
                    {
                        var plugin = PluginLoader.TryFindPluginDataForAssembly(dlcAssembly);
                        if (plugin == null || !plugin.StoredFields.TryGetValue(level.StartLocation, out var fields)) return;
                        object data = fields.Get<object>("PersistentOutpostData");
                        if (data == null) return;
                        owned = ownedProperty?.GetValue(data)?.ToString() ?? "unknown";
                        object dweller = AccessTools.Field(data.GetType(), "DwellerManager")?.GetValue(data);
                        if (dweller != null) residents = populationProperty?.GetValue(dweller)?.ToString() ?? "unknown";
                    });
                }
                context.Append(FormattableString.Invariant(
                    $";station={station.Info.Name};ownership={owned};team1_proxy={Level.IsLoadedTeam1Outpost};station_items={items};station_active_items={active};station_npcs={npcs};resident_population={residents};station_workstations={(workstationType == null ? "unknown" : workstations.ToString(CultureInfo.InvariantCulture))};station_containers={containers};station_hulls={hulls};station_gaps={gaps};station_waypoints={waypoints};station_powered_items={electrical}"));
            }
            context.Append(FormattableString.Invariant(
                $";world_items={Item.ItemList.Count};world_characters={Character.CharacterList.Count};world_bodies={PhysicsBody.List.Count};world_active_bodies={PhysicsBody.ActiveBodyList.Count}"));
            context.Append(";packages=");
            foreach (ContentPackage package in ContentPackageManager.EnabledPackages.All)
                context.Append(package.Name).Append('@').Append(package.ModVersion).Append('|');
            return "\"" + context.ToString().Replace("\"", "\"\"").Replace('\r', ' ').Replace('\n', ' ') + "\"";
        }

        private static void FinishRound(MethodBase __originalMethod, (long timestamp, long bytes) __state, Exception __exception)
        {
            Finish(__originalMethod, __state, __exception);
            if (__state.timestamp != 0 && __exception == null) entry++;
        }
    }
}
