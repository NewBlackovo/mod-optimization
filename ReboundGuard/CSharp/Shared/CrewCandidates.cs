using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Barotrauma;
using HarmonyLib;

namespace ReboundGuard
{
    // The crew keeps its own mutable list over several frames. Share the selection
    // work, never the list, the search cursor, priority, access or item filters.
    internal static class CrewCandidates
    {
        internal static bool Installed;
        private static FeatureGate gate;
        private static readonly AccessTools.FieldRef<List<Item>, int> Revision =
            AccessTools.FieldRefAccess<List<Item>, int>("_version");
        private static ConditionalWeakTable<Submarine, Snapshot> cache = new();

        private sealed class Snapshot
        {
            private readonly List<Item> selected = new();
            private readonly Dictionary<Submarine, (Item example, bool include)> groups = new();
            private Submarine[] owners = Array.Empty<Submarine>();
            private int revision;
            private bool valid;

            private bool Current(Submarine origin, List<Item> source)
            {
                if (!valid || revision != Revision(source) || owners.Length != source.Count) return false;
                // A transfer does not modify ItemList. Read the owner directly so
                // even an inlined setter or a script moving an item invalidates us.
                for (int i = 0; i < source.Count; i++)
                    if (!ReferenceEquals(owners[i], source[i]?.Submarine)) return false;
                foreach (var group in groups.Values)
                    if (origin.IsEntityFoundOnThisSub(group.example, true) != group.include) return false;
                return true;
            }

            internal List<Item> Copy(Submarine origin, List<Item> source)
            {
                if (!Current(origin, source))
                {
                    valid = false;
                    revision = Revision(source);
                    selected.Clear();
                    groups.Clear();
                    if (owners.Length != source.Count) owners = new Submarine[source.Count];
                    Submarine previous = null;
                    bool include = false;
                    for (int i = 0; i < source.Count; i++)
                    {
                        Item item = source[i];
                        Submarine owner = owners[i] = item?.Submarine;
                        if (owner == null) continue;
                        if (!ReferenceEquals(owner, previous))
                        {
                            if (!groups.TryGetValue(owner, out var group))
                            {
                                group = (item, origin.IsEntityFoundOnThisSub(item, true));
                                groups.Add(owner, group);
                            }
                            previous = owner;
                            include = group.include;
                        }
                        if (include) selected.Add(item);
                    }
                    valid = true;
                }
                return new List<Item>(selected);
            }
        }

        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.ShareCrewCandidates)) return;
            var target = AccessTools.Method(typeof(Submarine), "GetItems", new[] { typeof(bool) });
            var predicate = AccessTools.Method(typeof(Submarine), "IsEntityFoundOnThisSub");
            var query = typeof(Submarine).GetMethods().Single(m => m.Name == "GetEntities" && m.IsGenericMethodDefinition &&
                m.GetParameters().Length == 2 && m.GetParameters()[1].ParameterType.IsGenericType &&
                m.GetParameters()[1].ParameterType.GetGenericTypeDefinition() == typeof(List<>));
            gate = FeatureGate.Prepare("crew item selection",
                FeatureGate.Audited(target, "SCD9252BF5FB421E8BAB712F46102298703C066DA021DCB7F7D21F9B4021B2F21") &&
                FeatureGate.Audited(predicate, "SFBF5963BD237B6692A2FE4DCEA67DA38946019DE6A4A6F5021D087163929AE69") &&
                FeatureGate.Audited(query, "SC6BC9044F98CB16B51875BDDD38B9330CEB3978374DCEA0A5325078D896D3F7D",
                    "SF7143837710E7F8C10EA52B60AF3E215582EA825561E934EAE4DB5CE7FA23164"),
                target, query, query.MakeGenericMethod(typeof(Item)), predicate,
                AccessTools.PropertyGetter(typeof(Entity), "Submarine"), AccessTools.PropertyGetter(typeof(Submarine), "TeamID"),
                AccessTools.PropertyGetter(typeof(Submarine), "Info"), AccessTools.PropertyGetter(typeof(SubmarineInfo), "Type"));
            if (gate == null) return;
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(CrewCandidates), nameof(Before)));
            gate.Activate(value => Installed = value);
        }

        private static bool Before(Submarine __instance, bool __0, ref List<Item> __result)
        {
            if (!Installed || !Settings.ShareCrewCandidates || !__0 || Item.ItemList.Count < 256 ||
                Thread.CurrentThread != GameMain.MainThread || GameMain.GameSession == null || !gate.Allow(true)) return true;
            __result = cache.GetValue(__instance, _ => new Snapshot()).Copy(__instance, Item.ItemList);
            return false;
        }

        internal static void Reset() { Installed = false; cache = new(); }
    }
}
