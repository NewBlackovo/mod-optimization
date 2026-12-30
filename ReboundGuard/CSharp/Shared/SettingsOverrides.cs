using System;
using System.Globalization;
using System.IO;
using System.Reflection;

namespace ReboundGuard
{
    // Runtime switches without recompiling, so the same build can be A/B tested.
    //   REBOUNDGUARD_PROFILE=baseline|optimized   (environment variable), or
    //   ReboundGuardSettings.txt next to the game executable:
    //       profile=baseline
    //       UseNearbyItemIndex=false        (any public static bool/int/string field of Settings)
    // "baseline" turns every optimization and fix off but keeps diagnostics and the
    // metrics CSV, so a run measures vanilla behaviour with identical instrumentation.
    // (GcPacingMegabytes is an int: profile=baseline sets it to 0 explicitly in Apply.)
    internal static class SettingsOverrides
    {
        internal static string Profile { get; private set; } = "optimized";
        private static string settingsPath;
        internal static string Source { get; private set; } = "defaults";

        private static readonly string[] Optimizations =
        {
            nameof(Settings.RoundLoadBroadcast), nameof(Settings.FixItemSpawnEventOrder),
            nameof(Settings.LabSkipIneligiblePreparation), nameof(Settings.LabSkipIneligibleSolver),
            nameof(Settings.LabSkipIneligibleConstraintHooks),
            nameof(Settings.LabCandidateLocals), nameof(Settings.LabItemTargetRules),
            nameof(Settings.LabItemTagScreen),
            nameof(Settings.CacheMapGeometry), nameof(Settings.CacheLightGeometry), nameof(Settings.ShareTargetPlans),
            nameof(Settings.IndexPowerDispatch), nameof(Settings.BatchFreeIslands), nameof(Settings.ShareCrewCandidates),
            nameof(Settings.IndexPathFrontier), nameof(Settings.IndexEntityIds), nameof(Settings.IndexItemAttributes),
            nameof(Settings.ScheduleActiveItems), nameof(Settings.IndexRemovalQueue), nameof(Settings.AccelerateItemCreation),
            nameof(Settings.ReuseBatchOrder), nameof(Settings.CompactShadowLights),
            nameof(Settings.OptimizePositionQueue), nameof(Settings.SkipIrrelevantContainerSearches),
            nameof(Settings.UseNearbyItemIndex), nameof(Settings.AdaptiveNearbyQueries), nameof(Settings.ParallelBodyMaintenance),
            nameof(Settings.ParallelConstraintPreparation), nameof(Settings.NativeKnownModHotPaths),
            nameof(Settings.FixExitDisposalOrder), nameof(Settings.OptimizeLuaBridge),
            nameof(Settings.FixReferenceEnumerationLifetime), nameof(Settings.FixDoubleColliderUpdate),
            nameof(Settings.OptimizeLuaEvents), nameof(Settings.LabLuaReaderFallback), nameof(Settings.LabShadowBatches), nameof(Settings.LabSignalDispatch), nameof(Settings.LabWearableConditions), nameof(Settings.IndexActiveBodyList),
            nameof(Settings.AllocationFreeVoltage), nameof(Settings.IndexMixedNearbyQueries),
            nameof(Settings.ParallelConstraintSolver), nameof(Settings.ApplyExperimentalCorrection),
            nameof(Settings.LabValueBuckets), nameof(Settings.GuardLateHistory), nameof(Settings.GuardHistoryCapacity), nameof(Settings.GuardStalledJoin),
            nameof(Settings.LabHistoryCursor), nameof(Settings.LabLongHistory), nameof(Settings.LabEventCopy), nameof(Settings.StreamHistoryWrites), nameof(Settings.BatchItemPositions),
            nameof(Settings.ScheduleItemPositions), nameof(Settings.DistanceDeadlineMasks), nameof(Settings.TrustNetworkWriters),
            nameof(Settings.ShareEventStream), nameof(Settings.AssembleEventRanges),
            nameof(Settings.ShareVerifiedRemovals), nameof(Settings.ReuseSpawnFields), nameof(Settings.ClassifyLiveRecipients), nameof(Settings.LabLiveQueuePass),
            nameof(Settings.IndexPositionRecipients), nameof(Settings.UseSubmarineCells),
            nameof(Settings.TemplateSpawnEvents), nameof(Settings.PlanEventLengths),
            nameof(Settings.IndexUniqueEntityEvents), nameof(Settings.IndexPendingEntityEvents), nameof(Settings.LabEventIndex), nameof(Settings.LabPendingPrefix), nameof(Settings.FastUpgradeSanityCheck), nameof(Settings.IndexCleanableItems), nameof(Settings.FastAutoItemPlacerClassification),
            nameof(Settings.SkipUnreadPhysicsTimers), nameof(Settings.CacheEnumRanges), nameof(Settings.PoolLimbWearableViews), nameof(Settings.ShortcutPositionIntervals), nameof(Settings.LabPositionEarlyOut), nameof(Settings.LabPositionUnrecorded), nameof(Settings.CachePropertyChangeLists), nameof(Settings.SkipProjectileTrailParticles), nameof(Settings.ProjectileLightsNoShadows), nameof(Settings.ReduceRenderAllocations), nameof(Settings.FastAiTargetPriority),
        };

        internal static void Load()
        {
            string profile = Environment.GetEnvironmentVariable("REBOUNDGUARD_PROFILE");
            string path = Environment.GetEnvironmentVariable("REBOUNDGUARD_SETTINGS");
            if (string.IsNullOrEmpty(path)) path = Path.Combine(AppContext.BaseDirectory, "ReboundGuardSettings.txt");
            settingsPath = path;
            string[] lines = Array.Empty<string>();
            try { if (File.Exists(path)) { lines = File.ReadAllLines(path); Source = path; } }
            catch (Exception error) { Plugin.Log("settings file unreadable: " + error.GetType().Name); }
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.StartsWith("profile=", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(profile)) profile = line.Substring(8).Trim();
            }
            if (!string.IsNullOrEmpty(profile)) Apply(profile.Trim().ToLowerInvariant());
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#' || line.StartsWith("profile=", StringComparison.OrdinalIgnoreCase)) continue;
                int split = line.IndexOf('=');
                if (split > 0) Set(line.Substring(0, split).Trim(), line.Substring(split + 1).Trim());
            }
        }

        private static void Apply(string profile)
        {
            Profile = profile;
            if (profile != "baseline") return;
            foreach (string name in Optimizations) Set(name, "false");
            Set(nameof(Settings.LiveToggles), "false");
            Set(nameof(Settings.GcPacingMegabytes), "0");
        }

        // Live switch (F7 / "rg set"): change the field now and remember it in the settings file
        // (the line for this name is replaced or appended; other lines are kept as they are).
        internal static bool SetAndSave(string name, string value, out string error)
        {
            error = null;
            FieldInfo field = typeof(Settings).GetField(name, BindingFlags.Public | BindingFlags.Static);
            if (field == null || field.IsLiteral || field.IsInitOnly) { error = "unknown setting " + name; return false; }
            object before = field.GetValue(null);
            Set(name, value);
            if (Equals(before, field.GetValue(null)) && !string.Equals(Convert.ToString(before, CultureInfo.InvariantCulture), value, StringComparison.OrdinalIgnoreCase)) { error = "invalid value " + value; return false; }
            try
            {
                string path = settingsPath ?? Path.Combine(AppContext.BaseDirectory, "ReboundGuardSettings.txt");
                var lines = File.Exists(path) ? new System.Collections.Generic.List<string>(File.ReadAllLines(path)) : new System.Collections.Generic.List<string>();
                string text = name + "=" + Convert.ToString(field.GetValue(null), CultureInfo.InvariantCulture).ToLowerInvariant();
                // Load applies exact field names in file order. Replace the effective
                // (last) entry even when the user put spaces before the equals sign.
                int at = lines.FindLastIndex(line =>
                {
                    int split = line.IndexOf('=');
                    return split > 0 && line.Substring(0, split).Trim() == name;
                });
                if (at >= 0) lines[at] = text; else lines.Add(text);
                File.WriteAllLines(path, lines);
            }
            catch (Exception e) { error = "applied now, but not saved: " + e.GetType().Name; }
            Plugin.Log("live switch: " + name + "=" + field.GetValue(null) + (error != null ? " (" + error + ")" : ""));
            return true;
        }

        private static void Set(string name, string value)
        {
            FieldInfo field = typeof(Settings).GetField(name, BindingFlags.Public | BindingFlags.Static);
            if (field == null || field.IsLiteral || field.IsInitOnly) { Plugin.Log("settings override ignored: " + name); return; }
            if (field.FieldType == typeof(bool) && bool.TryParse(value, out bool flag)) field.SetValue(null, flag);
            else if (field.FieldType == typeof(int) && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number)) field.SetValue(null, number);
            else if (field.FieldType == typeof(string)) field.SetValue(null, value);
            else Plugin.Log("settings override ignored: " + name + "=" + value);
        }
    }
}
