using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Barotrauma;
using HarmonyLib;

namespace ReboundGuard
{
    // Sample a pseudorandom subset of main-thread Item.Update calls; a fixed
    // stride could repeatedly pick the same slot of a stable item list.
    internal sealed class ItemSamples
    {
        internal static bool Installed;
        private const int MaxCalls = 16384, MaxGroups = 4096;
        private readonly int owner = Environment.CurrentManagedThreadId;
        private readonly bool filtered;
        private readonly Identifier filter;
        private uint state = 0x12345u;
        private int chosen, overflow, failures;
        private readonly Dictionary<(int,Identifier), Row> groups = new();
        private sealed class Row
        {
            internal string Prefab, Package;
            internal int Id, Count, Errors;
            internal long Ticks, Peak, Bytes;
        }
        private struct Stamp { internal ItemSamples Set; internal Row Row; internal long Start, Alloc; }

        internal ItemSamples(string prefab)
        {
            filtered = !string.IsNullOrWhiteSpace(prefab);
            if (filtered) filter = prefab.Trim().ToIdentifier();
        }

        internal static void Install(Harmony harmony)
        {
            var method = AccessTools.DeclaredMethod(typeof(Item), "Update", new[] { typeof(float), typeof(Camera) });
            if (GameVersions.Current != new Version(1,15,38,1) && !FeatureGate.Audited(method,
                "SFE7A0A0E520699A5CE0758EA191A989A6D7A71DF10F091D325C77AC7302156C1",
                "S78E1566B8F091E2BB3CA421159D2309C15BFB00AEE423E3A2488C169C246DC73")) return;
            if (method?.GetMethodBody() == null || PatchSafety.HasForeignPatch(method))
            {
                Plugin.Log("Item trace unavailable: missing or patched Update");
                return;
            }
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(ItemSamples), nameof(Before)),
                finalizer: new HarmonyMethod(typeof(ItemSamples), nameof(After)));
            Installed = true;
        }

        private static void Before(Item __instance, out Stamp __state)
        {
            __state = default;
            var set = CaptureProfiler.Items;
            if (set == null || set.owner != Environment.CurrentManagedThreadId || set.chosen >= MaxCalls || set.failures != 0) return;
            try
            {
                uint x = set.state;
                x ^= x << 13; x ^= x >> 17; x ^= x << 5;
                set.state = x;
                if ((x & 31) != 0 || __instance?.Prefab == null) return;
                var key = __instance.Prefab.Identifier;
                if (set.filtered && key != set.filter) return;
                set.chosen++;
                int id = __instance.ID;
                if (!set.groups.TryGetValue((id,key), out var row))
                {
                    if (set.groups.Count >= MaxGroups) { set.overflow++; return; }
                    row = new Row { Id = id, Prefab = Safe(key.ToString()), Package = Safe(__instance.Prefab.ContentPackage?.Name) };
                    set.groups.Add((id,key),row);
                }
                __state = new Stamp { Set = set, Row = row, Alloc = GC.GetAllocatedBytesForCurrentThread(), Start = Stopwatch.GetTimestamp() };
            }
            catch (Exception) { set.failures++; }
        }

        private static void After(Stamp __state, Exception __exception)
        {
            if (__state.Row == null || !ReferenceEquals(__state.Set, CaptureProfiler.Items)) return;
            long delta = Stopwatch.GetTimestamp() - __state.Start;
            Row row = __state.Row;
            row.Count++;
            row.Ticks += delta;
            row.Peak = Math.Max(row.Peak, delta);
            row.Bytes += GC.GetAllocatedBytesForCurrentThread() - __state.Alloc;
            if (__exception != null) row.Errors++;
        }

        private static string Safe(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.IndexOfAny(new[] {'/', '\\', ':'}) >= 0) return "unknown";
            string s = text.Trim();
            if (s.Length > 96) s = s.Substring(0,96);
            if ("=+-@".IndexOf(s[0]) >= 0) s = "_" + s;
            return "\"" + s.Replace("\"", "\"\"").Replace('\r',' ').Replace('\n',' ') + "\"";
        }

        internal void Write(TextWriter writer)
        {
            writer.WriteLine("entity_id,prefab,content_package,samples,total_ms,max_ms,thread_bytes,exceptions,limit_reached,overflow,errors");
            double ms = 1000.0 / Stopwatch.Frequency;
            foreach (var row in groups.Values.OrderByDescending(x => x.Ticks))
                writer.WriteLine(FormattableString.Invariant($"{row.Id},{row.Prefab},{row.Package},{row.Count},{row.Ticks*ms:F6},{row.Peak*ms:F6},{row.Bytes},{row.Errors},{chosen>=MaxCalls},{overflow},{failures}"));
        }
    }
}
