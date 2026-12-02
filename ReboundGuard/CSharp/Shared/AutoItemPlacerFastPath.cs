using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Barotrauma;
using HarmonyLib;

namespace ReboundGuard
{
    // AutoItemPlacer.CreateAndPlace (round start: initial supplies, outposts) classifies every
    // item prefab: a container prefab ip goes first if `itemPrefabs.Any(ip2 => CanSpawnIn(ip2, ip))`
    // where CanSpawnIn(item, container) = item.PreferredContainers.Any(pc =>
    //   ({container.Identifier} U container.Tags).Any(id => pc.Primary.Contains(id))).
    // That is |prefabs|^2 LINQ work per call (thousands of prefabs with large mods); it runs
    // twice per outpost round start. Measured: ~5% of a campaign level load.
    //
    // Equivalent form: the Any over all ip2 is true iff the container's identifier or one of its
    // tags is in U = union of pc.Primary over every PreferredContainer of every prefab in
    // itemPrefabs. U is rebuilt for each CreateAndPlace call from the same itemPrefabs sequence
    // (no caching across calls), so the classification - and therefore the shuffles, RNG use and
    // placed items that follow - is identical. Only that one Any call is redirected, after
    // auditing the lambda's IL: `ip2 => CanSpawnIn(ip2, <closure>.ip)`.
    public static class AutoItemPlacerFastPath
    {
        internal static bool Installed;
        private static FieldInfo containerField;
        private static MethodInfo canSpawnIn;
        private static readonly ConditionalWeakTable<object, HashSet<Identifier>> unions = new ConditionalWeakTable<object, HashSet<Identifier>>();
        private static long queries, mismatches, unionsBuilt;

        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.FastAutoItemPlacerClassification) || !GameVersions.AllowsShapeValidatedPatches(GameVersions.Current)) return;
            MethodInfo target = AccessTools.Method(typeof(AutoItemPlacer), "CreateAndPlace");
            canSpawnIn = typeof(AutoItemPlacer).GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic)
                .FirstOrDefault(m => m.Name.StartsWith("<CreateAndPlace>g__CanSpawnIn"));
            string problem = target == null ? "CreateAndPlace not found" : canSpawnIn == null ? "CanSpawnIn not found" :
                PatchSafety.HasForeignPatch(target) ? "other patch on CreateAndPlace" : PatchSafety.HasForeignPatch(canSpawnIn) ? "other patch on CanSpawnIn" :
                !Fingerprints.Matches(canSpawnIn, Fingerprints.AutoPlacerCanSpawnIn) ? "unaudited CanSpawnIn (" + SemanticFingerprint.Of(canSpawnIn) + ")" : null;
            if (problem != null) { Plugin.Log("auto item placer fast path not installed: " + problem); return; }
            harmony.Patch(target, transpiler: new HarmonyMethod(typeof(AutoItemPlacerFastPath), nameof(Transpiler)));
            Installed = true;
            Plugin.Log("auto item placer fast path installed: container classification via the union of preferred-container ids; same result, same RNG use");
        }

        // The lambda must be exactly: ldarg.1; ldarg.0; ldfld <ItemPrefab ip>; call CanSpawnIn; ret
        private static FieldInfo AuditLambda(MethodInfo lambda)
        {
            var body = PatchProcessor.GetOriginalInstructions(lambda).Where(i => i.opcode != OpCodes.Nop).ToList();
            bool ok = body.Count == 5 && body[0].opcode == OpCodes.Ldarg_1 && body[1].opcode == OpCodes.Ldarg_0 &&
                body[2].opcode == OpCodes.Ldfld && body[2].operand is FieldInfo f && f.FieldType == typeof(ItemPrefab) && f.DeclaringType == lambda.DeclaringType &&
                body[3].opcode == OpCodes.Call && Equals(body[3].operand, canSpawnIn) && body[4].opcode == OpCodes.Ret;
            return ok ? (FieldInfo)body[2].operand : null;
        }

        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            int hits = 0;
            for (int i = 2; i < code.Count; i++)
            {
                if (!(code[i].operand is MethodInfo any) || any.Name != "Any" || any.DeclaringType != typeof(Enumerable) ||
                    !any.IsGenericMethod || any.GetParameters().Length != 2 || any.GetGenericArguments()[0] != typeof(ItemPrefab)) continue;
                if (code[i - 1].opcode != OpCodes.Newobj || code[i - 2].opcode != OpCodes.Ldftn || !(code[i - 2].operand is MethodInfo lambda)) continue;
                FieldInfo field = AuditLambda(lambda);
                if (field == null) continue;
                containerField = field;
                code[i].operand = AccessTools.Method(typeof(AutoItemPlacerFastPath), nameof(AnyCanSpawnIn));
                hits++;
            }
            if (hits != 1) throw new InvalidOperationException("Unknown CreateAndPlace IL (CanSpawnIn Any sites: " + hits + ")");
            return code;
        }

        // Same result as itemPrefabs.Any(ip2 => CanSpawnIn(ip2, ip)).
        public static bool AnyCanSpawnIn(IEnumerable<ItemPrefab> itemPrefabs, Func<ItemPrefab, bool> predicate)
        {
            if (!Settings.FastAutoItemPlacerClassification || predicate.Target == null) return itemPrefabs.Any(predicate);
            queries++;
            var container = (ItemPrefab)containerField.GetValue(predicate.Target);
            if (!unions.TryGetValue(itemPrefabs, out HashSet<Identifier> union))
            {
                union = new HashSet<Identifier>();
                foreach (ItemPrefab prefab in itemPrefabs)
                    foreach (var preferred in prefab.PreferredContainers)
                        union.UnionWith(preferred.Primary);
                unions.AddOrUpdate(itemPrefabs, union);
                unionsBuilt++;
            }
            bool result = union.Contains(container.Identifier);
            if (!result) foreach (Identifier tag in container.Tags) if (union.Contains(tag)) { result = true; break; }
            if (Settings.VerifyAutoItemPlacerFastPath && result != itemPrefabs.Any(predicate)) { mismatches++; return !result; }
            return result;
        }

        internal static string Report()
        {
            MetricsCsv.Record("autoplacer_fast_queries", queries);
            return "auto item placer fast path: installed=" + Installed + "; queries=" + queries + "; unions=" + unionsBuilt +
                (Settings.VerifyAutoItemPlacerFastPath ? "; verify_mismatches=" + mismatches : "");
        }
        internal static long Queries => queries;
        internal static void Reset() { Installed = false; queries = mismatches = unionsBuilt = 0; }
    }
}
