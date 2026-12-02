using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using HarmonyLib;

namespace ReboundGuard
{
    // UpgradeManager.SanityCheckUpgrades runs at every multiplayer-campaign round start (server
    // and clients, inside GameSession.InitializeLevel). For every wall and every item of the
    // submarine it tries every (UpgradeCategory x UpgradePrefab) pair: CanBeApplied ->
    // IsApplicable -> GetMaxLevel (formats "tiermodifiers.<id>" and reads campaign metadata),
    // then GetRealUpgradeLevel (formats "upgrade.<cat>.<prefab>" and reads metadata) and
    // GetMaxLevel again. Measured on a real server: 3.5-4.3 s per load with ~10k items.
    //
    // Equivalent version, same loops in the same order:
    //  - CanBeApplied(entity, prefab) only depends on the entity's prefab, whether it is a wall,
    //    its submarine's info and its DisallowedUpgradeSet. For entities whose disallowed set is
    //    empty the original method is called once per (prefab, wall, info, category, upgrade)
    //    and the result reused; entities with a non-empty set always call the original.
    //  - GetMaxLevel(info) and GetRealUpgradeLevel(prefab, category) read campaign metadata that
    //    the loop never writes (fixes only change the entity's own upgrades): called once each.
    //  - UpgradePrefab.IsWallUpgrade (a LINQ All over the prefab's categories) once per prefab.
    //  - Mismatches are fixed with the original DebugLog + FixUpgradeOnItem calls.
    // Fingerprint-gated (semantic IL of the method, its TryFixUpgrade local function and the
    // callees whose purity the cache relies on); any other patch on them -> original method.
    public static class UpgradeSanityFastPath
    {
        internal static bool Installed;
        private static MethodInfo target, tryFix, canBeApplied, getMaxLevel, realLevel, fixOnItem;
        private static MethodBase[] guarded;
        private static Action<ISerializableEntity, UpgradePrefab, int> FixUpgradeOnItem;
        private static long calls, entities, originalChecks, cachedChecks, fixes, mismatches;
        private static double lastMs, totalMs;
        private static string reason = "not installed";

        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.FastUpgradeSanityCheck)) { reason = "disabled"; return; }
            target = AccessTools.Method(typeof(UpgradeManager), "SanityCheckUpgrades");
            tryFix = typeof(UpgradeManager).GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic)
                .FirstOrDefault(m => m.Name.StartsWith("<SanityCheckUpgrades>g__TryFixUpgrade"));
            canBeApplied = AccessTools.Method(typeof(UpgradeCategory), "CanBeApplied", new[] { typeof(MapEntity), typeof(UpgradePrefab) });
            getMaxLevel = AccessTools.Method(typeof(UpgradePrefab), "GetMaxLevel", new[] { typeof(SubmarineInfo) });
            realLevel = AccessTools.Method(typeof(UpgradeManager), "GetRealUpgradeLevel", new[] { typeof(UpgradePrefab), typeof(UpgradeCategory) });
            fixOnItem = AccessTools.Method(typeof(UpgradeManager), "FixUpgradeOnItem");
            if (target == null || tryFix == null || canBeApplied == null || getMaxLevel == null || realLevel == null || fixOnItem == null)
            {
                reason = "unknown code; original behavior";
                Plugin.Log("upgrade sanity fast path not installed: methods not found (target=" + (target != null) + " tryFix=" + (tryFix != null) +
                    " canBeApplied=" + (canBeApplied != null) + " getMaxLevel=" + (getMaxLevel != null) + " realLevel=" + (realLevel != null) + " fixOnItem=" + (fixOnItem != null) + ")");
                return;
            }
            if (!Fingerprints.Matches(target, Fingerprints.UpgradeSanityCheck) || !Fingerprints.Matches(tryFix, Fingerprints.UpgradeTryFix) ||
                !Fingerprints.Matches(canBeApplied, Fingerprints.UpgradeCanBeApplied) || !Fingerprints.Matches(getMaxLevel, Fingerprints.UpgradeGetMaxLevel) ||
                !Fingerprints.Matches(realLevel, Fingerprints.UpgradeRealLevel) || !Fingerprints.Matches(fixOnItem, Fingerprints.UpgradeFixOnItem))
            { reason = "unaudited code; original behavior"; Plugin.Log("upgrade sanity fast path not installed: unaudited UpgradeManager code (" + GameVersions.Role + " " + GameVersions.Current + ")"); return; }
            FixUpgradeOnItem = (Action<ISerializableEntity, UpgradePrefab, int>)fixOnItem.CreateDelegate(typeof(Action<ISerializableEntity, UpgradePrefab, int>));
            guarded = new MethodBase[]
            {
                target, tryFix, canBeApplied, getMaxLevel, realLevel, fixOnItem,
                AccessTools.Method(typeof(UpgradePrefab), "IsDisallowed"), AccessTools.Method(typeof(UpgradePrefab), "IsApplicable"),
                AccessTools.PropertyGetter(typeof(UpgradePrefab), "IsWallUpgrade"), AccessTools.Method(typeof(MapEntity), "GetUpgrade"),
                AccessTools.Method(typeof(UpgradeManager), "DebugLog"),
            };
            if (guarded.Any(m => m == null)) { reason = "unknown code; original behavior"; return; }
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(UpgradeSanityFastPath), nameof(Before)));
            Installed = true; reason = "installed";
            Plugin.Log("upgrade sanity fast path installed: per-prefab CanBeApplied/GetMaxLevel/GetRealUpgradeLevel reuse; same loops, same fixes");
        }

        private sealed class KeyComparer : IEqualityComparer<(MapEntityPrefab, bool, SubmarineInfo)>
        {
            public bool Equals((MapEntityPrefab, bool, SubmarineInfo) a, (MapEntityPrefab, bool, SubmarineInfo) b) =>
                ReferenceEquals(a.Item1, b.Item1) && a.Item2 == b.Item2 && ReferenceEquals(a.Item3, b.Item3);
            public int GetHashCode((MapEntityPrefab, bool, SubmarineInfo) k) =>
                HashCode.Combine(RuntimeHelpers.GetHashCode(k.Item1), k.Item2, k.Item3 == null ? 0 : RuntimeHelpers.GetHashCode(k.Item3));
        }

        public static bool Before(UpgradeManager __instance)
        {
            if (!Settings.FastUpgradeSanityCheck) return true;
            foreach (MethodBase method in guarded)
                if (PatchSafety.HasForeignPatch(method)) { reason = "original fallback: other patch on " + method.DeclaringType.Name + "." + method.Name; return true; }
            long start = Stopwatch.GetTimestamp();
            try { Run(__instance); }
            catch (Exception error)
            {
                // Fixes are idempotent (they set the level the check computes), so the original
                // method can safely redo the whole check.
                reason = "original fallback after " + error.GetType().Name;
                Plugin.Log("upgrade sanity fast path failed, running the original: " + error);
                return true;
            }
            lastMs = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
            totalMs += lastMs; calls++;
            return false;
        }

        private static void Run(UpgradeManager manager)
        {
            Submarine submarine = GameMain.GameSession?.Submarine ?? Submarine.MainSub;
            if (submarine is null) { return; }
            UpgradeCategory[] categories = UpgradeCategory.Categories.ToArray();
            UpgradePrefab[] prefabs = UpgradePrefab.Prefabs.ToArray();
            int pairs = categories.Length * prefabs.Length;
            var wallUpgrade = new bool[prefabs.Length];
            for (int p = 0; p < prefabs.Length; p++) wallUpgrade[p] = prefabs[p].IsWallUpgrade;
            var real = new int?[pairs];
            var maxLevels = new Dictionary<(UpgradePrefab, SubmarineInfo), int>();
            var applicable = new Dictionary<(MapEntityPrefab, bool, SubmarineInfo), sbyte[]>(new KeyComparer());
            SubmarineInfo mainInfo = submarine.Info;
            bool verify = Settings.VerifyUpgradeSanityFastPath;

            int MaxLevel(UpgradePrefab prefab, SubmarineInfo info)
            {
                if (!maxLevels.TryGetValue((prefab, info), out int level)) maxLevels[(prefab, info)] = level = prefab.GetMaxLevel(info);
                return level;
            }

            void TryFix(MapEntity entity, int c, int p, sbyte[] row)
            {
                UpgradeCategory category = categories[c];
                UpgradePrefab prefab = prefabs[p];
                int index = c * prefabs.Length + p;
                bool ok;
                if (row == null) { ok = category.CanBeApplied(entity, prefab); originalChecks++; }
                else
                {
                    if (row[index] == 0) { row[index] = (sbyte)(category.CanBeApplied(entity, prefab) ? 1 : -1); originalChecks++; }
                    else cachedChecks++;
                    ok = row[index] > 0;
                    if (verify && ok != category.CanBeApplied(entity, prefab)) mismatches++;
                }
                if (!ok) { return; }
                int level = real[index] ??= manager.GetRealUpgradeLevel(prefab, category);
                int maxLevel = mainInfo is { } info ? MaxLevel(prefab, info) : prefab.MaxLevel;
                if (maxLevel < level) { level = maxLevel; }
                if (level == 0) { return; }
                Upgrade upgrade = entity.GetUpgrade(prefab.Identifier);
                if (upgrade == null || upgrade.Level != level)
                {
                    UpgradeManager.DebugLog($"{entity.Prefab.Name} has incorrect \"{prefab.Name}\" level! Expected {level} but got {upgrade?.Level ?? 0}. Fixing...");
                    FixUpgradeOnItem((ISerializableEntity)entity, prefab, level);
                    fixes++;
                }
            }

            sbyte[] Row(MapEntity entity)
            {
                // A non-empty DisallowedUpgradeSet makes the answer instance-specific.
                if (entity.DisallowedUpgradeSet.Count > 0) { return null; }
                var key = (entity.Prefab, entity is Structure, entity.Submarine?.Info);
                if (!applicable.TryGetValue(key, out sbyte[] row)) applicable[key] = row = new sbyte[pairs];
                return row;
            }

            foreach (Structure wall in submarine.GetWalls(UpgradeManager.UpgradeAlsoConnectedSubs))
            {
                entities++;
                sbyte[] row = Row(wall);
                for (int c = 0; c < categories.Length; c++)
                    for (int p = 0; p < prefabs.Length; p++)
                    {
                        if (!wallUpgrade[p]) { continue; }
                        TryFix(wall, c, p, row);
                    }
            }
            foreach (Item item in submarine.GetItems(UpgradeManager.UpgradeAlsoConnectedSubs))
            {
                entities++;
                sbyte[] row = Row(item);
                for (int c = 0; c < categories.Length; c++)
                    for (int p = 0; p < prefabs.Length; p++)
                        TryFix(item, c, p, row);
            }
        }

        internal static string Report()
        {
            MetricsCsv.Record("upgrade_check_cached", cachedChecks);
            MetricsCsv.Record("upgrade_check_ms", lastMs);
            string text = "upgrade sanity fast path: " + reason + "; calls=" + calls + "; last_ms=" + lastMs.ToString("F1") +
                "; total_ms=" + totalMs.ToString("F0") + "; entities=" + entities + "; original_checks=" + originalChecks +
                "; cached_checks=" + cachedChecks + "; fixes=" + fixes + (Settings.VerifyUpgradeSanityFastPath ? "; verify_mismatches=" + mismatches : "");
            return text;
        }
        internal static double LastMs => lastMs;
        internal static long CachedChecks => cachedChecks;
        internal static void Reset() { calls = entities = originalChecks = cachedChecks = fixes = mismatches = 0; lastMs = totalMs = 0; Installed = false; reason = "not installed"; }
    }
}
