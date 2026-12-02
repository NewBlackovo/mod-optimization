using System;
using System.Collections.Concurrent;
using System.Reflection;
using Barotrauma;
using HarmonyLib;

namespace ReboundGuard
{
    // NetSerializableProperties.GetEnumRange(Type) runs for every enum field written by the network
    // struct serializer: every segment-table entry (one per position update / event block / chat
    // message in every packet) and every packet's peer headers (DeliveryMethod, PacketHeader).
    // Each call does Enum.GetValues(type).Cast<int>().ToImmutableArray() and Min/Max over it.
    // Measured with 32 protocol-level clients: 1.8% of the server main thread, plus the allocations.
    //
    // The result is a pure function of the enum type (an enum's values cannot change at run time),
    // so it is cached per Type. If the original throws for a type (e.g. a non-int underlying type),
    // nothing is cached and it throws again on the next call, as before. Fingerprint-gated.
    public static class EnumRangeCache
    {
        internal static bool Installed;
        private static readonly ConcurrentDictionary<Type, Range<int>> ranges = new ConcurrentDictionary<Type, Range<int>>();
        private static long hits;

        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.CacheEnumRanges)) return;
            MethodInfo target = AccessTools.Method(typeof(NetSerializableProperties), "GetEnumRange", new[] { typeof(Type) });
            string problem = target == null ? "GetEnumRange not found" : PatchSafety.HasForeignPatch(target) ? "other patch on GetEnumRange" :
                !Fingerprints.Matches(target, Fingerprints.GetEnumRange) ? "unaudited GetEnumRange (" + SemanticFingerprint.Of(target) + ")" : null;
            if (problem != null) { Plugin.Log("enum range cache not installed: " + problem); return; }
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(EnumRangeCache), nameof(Before)), postfix: new HarmonyMethod(typeof(EnumRangeCache), nameof(After)));
            Installed = true;
            Plugin.Log("enum range cache installed: network serializer enum ranges cached per type");
        }

        public static bool Before(Type type, ref Range<int> __result, out bool __state)
        {
            __state = false;
            if (!Settings.CacheEnumRanges || type == null || !ranges.TryGetValue(type, out Range<int> range)) return true;
            hits++;
            __result = range;
            __state = true;
            return false;
        }

        // Runs only when the original returned normally; a cached hit (__state) is not re-stored.
        public static void After(Type type, Range<int> __result, bool __state)
        {
            if (!__state && type != null) ranges.TryAdd(type, __result);
        }

        internal static string Report()
        {
            MetricsCsv.Record("enum_range_cache_hits", hits);
            string text = "enum range cache: installed=" + Installed + "; hits=" + hits + "; types=" + ranges.Count;
            hits = 0;
            return text;
        }
        internal static void Reset() { Installed = false; hits = 0; ranges.Clear(); }
    }
}
