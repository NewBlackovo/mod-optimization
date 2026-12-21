using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using HarmonyLib;

namespace ReboundGuard
{
    // Share only the pure tag intersection. The caller still evaluates rooms,
    // target component, container, skill, conditionals and Lua on every call.
    internal static class TargetPlans
    {
        private sealed class Plan
        {
            internal readonly Identifier[] Keys;
            internal Plan(ImmutableHashSet<Identifier> keys)
            {
                Keys = new Identifier[keys.Count];
                int n = 0;
                foreach (Identifier key in keys) Keys[n++] = key;
            }
        }

        private sealed class Matches
        {
            internal HashSet<Identifier> Dynamic;
            internal ImmutableHashSet<Identifier> Prefab;
            internal int Version, Count, GameVersion;
            internal readonly Plan[] Queries = new Plan[4];
            internal readonly bool[] Results = new bool[4];
        }

        private static ConditionalWeakTable<ImmutableHashSet<Identifier>, Plan> plans = new();
        private static ConditionalWeakTable<Item, Matches> items = new();
        private static readonly ConditionalWeakTable<ImmutableHashSet<Identifier>, Plan>.CreateValueCallback Compile = keys => new Plan(keys);
        private static readonly ConditionalWeakTable<Item, Matches>.CreateValueCallback Create = _ => new Matches();
        private static readonly AccessTools.FieldRef<HashSet<Identifier>, int> Revision = AccessTools.FieldRefAccess<HashSet<Identifier>, int>("_version");
        private static FeatureGate gate;
        internal static bool Installed;

        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.ShareTargetPlans)) return;
            MethodInfo target = AccessTools.Method(typeof(Item), "HasTag", new[] { typeof(IEnumerable<Identifier>) });
            MethodInfo single = AccessTools.Method(typeof(Item), "HasTag", new[] { typeof(Identifier) });
            gate = FeatureGate.Prepare("item target plans",
                FeatureGate.Audited(target, "SDF935E21F0597F33C80774DDF1362B8BEDCB027BBC9219A67F3F907FADCCC2AB") &&
                FeatureGate.Audited(single, "S591742685207683CC690B1760AA690B28CDEBE1E733D661EBCC350FD2F3D45D5"),
                target, single, AccessTools.Method(typeof(Item), "GetTags"), AccessTools.PropertyGetter(typeof(ItemPrefab), "Tags"),
                AccessTools.PropertyGetter(typeof(Item), "Prefab"),
                AccessTools.PropertyGetter(typeof(Item), "TagsVersion"));
            if (gate == null) return;
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(TargetPlans), nameof(Before)));
            gate.Activate(value => Installed = value);
        }

        private static bool Before(Item __instance, IEnumerable<Identifier> __0, ref bool __result)
        {
            if (!Settings.ShareTargetPlans || !Installed || System.Threading.Thread.CurrentThread != GameMain.MainThread || !(__0 is ImmutableHashSet<Identifier> keys) ||
                !ReferenceEquals(keys.KeyComparer, EqualityComparer<Identifier>.Default) || !gate.Allow() ||
                __instance.GetType() != typeof(Item)) return true;
            var prefab = __instance.Prefab;
            if (prefab == null || prefab.GetType() != typeof(ItemPrefab) || prefab.Tags == null ||
                !ReferenceEquals(prefab.Tags.KeyComparer, EqualityComparer<Identifier>.Default) ||
                !(__instance.GetTags() is HashSet<Identifier> dynamicTags) ||
                !ReferenceEquals(dynamicTags.Comparer, EqualityComparer<Identifier>.Default)) return true;
            Plan plan = plans.GetValue(keys, Compile);
            Matches row = items.GetValue(__instance, Create);
            // HashSet.Remove/Clear need not bump _version on .NET 8. Include count,
            // native revision, set identity and immutable prefab identity as well.
            if (!ReferenceEquals(row.Dynamic, dynamicTags) || !ReferenceEquals(row.Prefab, prefab.Tags) ||
                row.GameVersion != __instance.TagsVersion || row.Version != Revision(dynamicTags) || row.Count != dynamicTags.Count)
            {
                row.Dynamic = dynamicTags;
                row.Prefab = prefab.Tags;
                row.Version = Revision(dynamicTags);
                row.GameVersion = __instance.TagsVersion;
                row.Count = dynamicTags.Count;
                Array.Clear(row.Queries, 0, row.Queries.Length);
            }
            int slot = RuntimeHelpers.GetHashCode(plan) & 3;
            if (!ReferenceEquals(row.Queries[slot], plan))
            {
                bool hit = false;
                foreach (var key in plan.Keys)
                {
                    if (dynamicTags.Contains(key) || row.Prefab.Contains(key)) { hit = true; break; }
                }
                row.Results[slot] = hit;
                row.Queries[slot] = plan;
            }
            __result = row.Results[slot];
            return false;
        }

        // Drop per-item answers even when a mod keeps the old item alive.
        // Immutable query plans remain reusable and contain no world objects.
        internal static void ReleaseRound() => RoundRetention.TargetsReleased += RoundRetention.Detach(items);

        internal static void Reset() { plans = new(); items = new(); Installed = false; }
    }
}
