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
        internal static long Calls { get; private set; }
        internal static long Hits { get; private set; }
        internal static long Fallbacks => Calls-Hits;
        private sealed class Snapshot<T> where T : MapEntity
        {
            private readonly List<T> selected = new();
            private readonly Dictionary<Submarine, (T example, bool include)> groups = new();
            private Submarine[] owners = Array.Empty<Submarine>();
            private static readonly AccessTools.FieldRef<List<T>, int> Revision =
                AccessTools.FieldRefAccess<List<T>, int>("_version");
            private List<T> list;
            private int revision, count;
            private bool valid;

            private bool Current(Submarine origin, List<T> source)
            {
                if (!valid || !ReferenceEquals(source, list) || revision != Revision(source) || count != source.Count) return false;
                // A transfer does not modify ItemList. Read the owner directly so
                // even an inlined setter or a script moving an item invalidates us.
                for (int i = 0; i < source.Count; i++)
                    if (!ReferenceEquals(owners[i], source[i]?.Submarine)) return false;
                foreach (var group in groups.Values)
                    if (origin.IsEntityFoundOnThisSub(group.example, true) != group.include) return false;
                return true;
            }

            internal List<T> Copy(Submarine origin, List<T> source)
            {
                if (!Current(origin, source))
                {
                    valid = false;
                    revision = Revision(source);
                    selected.Clear();
                    groups.Clear();
                    // Projectiles change the list length frequently. Keep capacity,
                    // without retaining submarines in the unused suffix.
                    list = source;
                    if (owners.Length < source.Count) owners = new Submarine[Math.Max(owners.Length * 2, source.Count)];
                    else if (count > source.Count) Array.Clear(owners, source.Count, count - source.Count);
                    count = source.Count;
                    Submarine previous = null;
                    bool include = false;
                    for (int i = 0; i < source.Count; i++)
                    {
                        T item = source[i];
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
                return new List<T>(selected);
            }
        }

        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.ShareCrewCandidates)) return;
            Bind<Item>(harmony, "GetItems", "SCD9252BF5FB421E8BAB712F46102298703C066DA021DCB7F7D21F9B4021B2F21", () => Item.ItemList);
            Bind<Hull>(harmony, "GetHulls", "SFC149B893F2CD5173C3D639AB15BDC3E92A3C6436C3429D01E5DC5FC65EB74BC", () => Hull.HullList);
            Bind<Gap>(harmony, "GetGaps", "SAB3513310F89AB45BCA301D3141078579B22B92B0790DE9E0A5668D052DF1D6F", () => Gap.GapList);
            Bind<WayPoint>(harmony, "GetWaypoints", "S9AB111D8CA5E7F201B2A20C14D62F79ABA8BD6DA1272CC844BE151810651C917", () => WayPoint.WayPointList);
            Bind<Structure>(harmony, "GetWalls", "SC7CE39A3327E956A65091DF9EECDE6FCC706C082E266F3AE1B9780207BAB5938", () => Structure.WallList);
        }

        private static void Bind<T>(Harmony harmony, string name, string hash, Func<List<T>> source) where T : MapEntity
        {
            var target = AccessTools.DeclaredMethod(typeof(Submarine), name, new[] { typeof(bool) });
            var predicate = AccessTools.Method(typeof(Submarine), "IsEntityFoundOnThisSub");
            var query = typeof(Submarine).GetMethods().Single(m => m.Name == "GetEntities" && m.IsGenericMethodDefinition &&
                m.GetParameters().Length == 2 && m.GetParameters()[1].ParameterType.IsGenericType &&
                m.GetParameters()[1].ParameterType.GetGenericTypeDefinition() == typeof(List<>));
            var gate = FeatureGate.Prepare("crew " + name,
                FeatureGate.Audited(target, hash) &&
                (FeatureGate.Audited(predicate, "SFBF5963BD237B6692A2FE4DCEA67DA38946019DE6A4A6F5021D087163929AE69")
                 || Linux11540.Match(predicate, "S430C97D1B63D58BE51C6081D233EAFA2ADA142CCE49439697980516A21C0E5E4")) &&
                FeatureGate.Audited(query, "SC6BC9044F98CB16B51875BDDD38B9330CEB3978374DCEA0A5325078D896D3F7D",
                    "SF7143837710E7F8C10EA52B60AF3E215582EA825561E934EAE4DB5CE7FA23164"),
                target, query, query.MakeGenericMethod(typeof(T)), predicate,
                AccessTools.PropertyGetter(typeof(Entity), "Submarine"), AccessTools.PropertyGetter(typeof(Submarine), "TeamID"),
                AccessTools.PropertyGetter(typeof(Submarine), "Info"), AccessTools.PropertyGetter(typeof(SubmarineInfo), "Type"));
            if (gate == null) return;
            Pool<T>.Gate = gate;
            Pool<T>.Source = source;
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(Pool<T>), nameof(Pool<T>.Before)));
            gate.Activate(value =>
            {
                Pool<T>.Ready = value;
                Installed = Pool<Item>.Ready || Pool<Hull>.Ready || Pool<Gap>.Ready || Pool<WayPoint>.Ready || Pool<Structure>.Ready;
            });
        }

        private static class Pool<T> where T : MapEntity
        {
            internal static FeatureGate Gate;
            internal static bool Ready;
            internal static Func<List<T>> Source;
            internal static readonly ConditionalWeakTable<Submarine, Snapshot<T>> Cache = new();

            internal static bool Before(Submarine __instance, bool __0, ref List<T> __result)
            {
                if (!Ready || !Settings.ShareCrewCandidates || !__0 || Thread.CurrentThread != GameMain.MainThread ||
                    GameMain.GameSession == null) return true;
                Calls++;
                var list = Source();
                if (list.Count < 128 || !Gate.Allow(true)) return true;
                __result = Cache.GetValue(__instance, _ => new Snapshot<T>()).Copy(__instance, list);
                Hits++;
                return false;
            }
        }

        internal static void Reset()
        {
            Installed = false;
            Hits = Calls = 0;
            ReleaseRound();
        }

        internal static void ReleaseRound()
        {
            PathFrontier.ReleaseRound();
            RoundRetention.Detach(Pool<Item>.Cache);
            RoundRetention.Detach(Pool<Hull>.Cache);
            RoundRetention.Detach(Pool<Gap>.Cache);
            RoundRetention.Detach(Pool<WayPoint>.Cache);
            RoundRetention.Detach(Pool<Structure>.Cache);
        }
    }
}
