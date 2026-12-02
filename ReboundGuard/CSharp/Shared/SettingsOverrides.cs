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
        internal static string Source { get; private set; } = "defaults";

        private static readonly string[] Optimizations =
        {
            nameof(Settings.OptimizePositionQueue), nameof(Settings.SkipIrrelevantContainerSearches),
            nameof(Settings.UseNearbyItemIndex), nameof(Settings.ParallelBodyMaintenance),
            nameof(Settings.ParallelConstraintPreparation), nameof(Settings.NativeKnownModHotPaths),
            nameof(Settings.FixExitDisposalOrder), nameof(Settings.OptimizeLuaBridge),
            nameof(Settings.FixReferenceEnumerationLifetime), nameof(Settings.FixDoubleColliderUpdate),
            nameof(Settings.OptimizeLuaEvents), nameof(Settings.IndexActiveBodyList),
            nameof(Settings.AllocationFreeVoltage), nameof(Settings.IndexMixedNearbyQueries),
            nameof(Settings.ParallelConstraintSolver), nameof(Settings.ApplyExperimentalCorrection),
            nameof(Settings.IndexUniqueEntityEvents), nameof(Settings.FastUpgradeSanityCheck), nameof(Settings.IndexCleanableItems), nameof(Settings.FastAutoItemPlacerClassification),
            nameof(Settings.SkipUnreadPhysicsTimers), nameof(Settings.CacheEnumRanges), nameof(Settings.PoolLimbWearableViews), nameof(Settings.ShortcutPositionIntervals), nameof(Settings.CachePropertyChangeLists),
        };

        internal static void Load()
        {
            string profile = Environment.GetEnvironmentVariable("REBOUNDGUARD_PROFILE");
            string path = Environment.GetEnvironmentVariable("REBOUNDGUARD_SETTINGS");
            if (string.IsNullOrEmpty(path)) path = Path.Combine(AppContext.BaseDirectory, "ReboundGuardSettings.txt");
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
            Set(nameof(Settings.GcPacingMegabytes), "0");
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
