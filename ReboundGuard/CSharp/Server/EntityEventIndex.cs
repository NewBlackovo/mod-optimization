using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;

namespace ReboundGuard
{
    // ServerEntityEventManager.CreateEvent checks every new entity event against uniqueEvents,
    // the list of all distinct events of the round (kept for clients that join mid-round):
    //     if (!uniqueEvents.Any(e => e.IsDuplicate(newEvent))) { ... uniqueEvents.Add(copy) }
    // The list only grows during a round, so every event costs O(round length): a long round
    // with many spawned items/projectiles/characters slows down quadratically.
    // NetEntityEvent.IsDuplicate is "same Entity reference && Equals(Data, other.Data)", so a
    // per-entity bucket answers the same question: only events of the same entity can match.
    // Inside it, Data types without an Equals override (e.g. the spawner's SpawnEntity /
    // RemoveEntity, which hold every spawn/removal of the round) match only the same Data
    // instance, so they are looked up by reference; value-equality Data is still tested with
    // the original IsDuplicate, one candidate at a time. The list itself is
    // untouched (order, ids, mid-round sync); the side index follows it lazily and is rebuilt
    // whenever the list shrinks or its last element is not the one indexed (Clear, edits by
    // other code). Installed only when the call site and the lambda have the audited shape.
    public static class EntityEventIndex
    {
        // Per entity: events whose Data type keeps object's reference equality are found by Data
        // reference (object.Equals(a, b) is then exactly ReferenceEquals); events with null Data
        // match only null; events whose Data type overrides Equals (records, structs) are kept in
        // a list and tested with the original IsDuplicate, one by one.
        private sealed class Bucket
        {
            internal readonly HashSet<object> ByReference = new HashSet<object>(ReferenceEqualityComparer.Instance);
            internal HashSet<object> Stable;
            internal bool HasNullData;
            internal readonly List<ServerEntityEvent> ValueEquality = new List<ServerEntityEvent>();
        }
        private sealed class Index
        {
            internal readonly Dictionary<Entity, Bucket> ByEntity = new Dictionary<Entity, Bucket>(ReferenceEqualityComparer.Instance);
            internal readonly Bucket NoEntity = new Bucket();
            internal int Count, Version;
            internal long Revision;
            internal ServerEntityEvent Last;
            internal void Clear() { ByEntity.Clear(); NoEntity.ByReference.Clear(); NoEntity.HasNullData = false; NoEntity.ValueEquality.Clear(); NoEntity.Stable = null; Count = 0; Last = null; }
            internal Bucket Get(Entity entity, bool create)
            {
                if (entity is null) return NoEntity;
                if (ByEntity.TryGetValue(entity, out var bucket)) return bucket;
                if (!create) return null;
                return ByEntity[entity] = new Bucket();
            }
            internal void Add(ServerEntityEvent ev)
            {
                Bucket bucket = Get(ev.Entity, true);
                object data = ev.Data;
                if (data is null) { EventDataRevision.TrackNull(ev); bucket.HasNullData = true; }
                else if (UsesReferenceEquality(data.GetType())) bucket.ByReference.Add(data);
                else if (bucket.ValueEquality.Count >= StableEventData.LinearLimit && StableEventData.Eligible(data))
                {
                    if (bucket.Stable == null) bucket.Stable = new HashSet<object>(StableEventData.Comparer);
                    bucket.Stable.Add(data);
                }
                else bucket.ValueEquality.Add(ev);
            }
        }

        private static readonly Dictionary<Type, bool> referenceEquality = new Dictionary<Type, bool>();
        internal static bool UsesReferenceEquality(Type type)
        {
            if (referenceEquality.TryGetValue(type, out bool result)) return result;
            MethodInfo equals = type.GetMethod("Equals", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(object) }, null);
            result = !type.IsValueType && equals != null && equals.DeclaringType == typeof(object);
            referenceEquality[type] = result;
            return result;
        }

        private static readonly ConditionalWeakTable<List<ServerEntityEvent>, Index> Indexes = new ConditionalWeakTable<List<ServerEntityEvent>, Index>();
        internal static bool Installed;
        private static FieldInfo closureEvent;
        private static long lookups, candidates, rebuilds, mismatches;
        private static int maxUnique;
        private static string reason = "not installed";

        private static AccessTools.FieldRef<List<ServerEntityEvent>, int> listVersion;
        internal static bool KnownDuplicateRule() =>
            IsDuplicate != null && !PatchSafety.HasForeignPatch(IsDuplicate) &&
            SemanticFingerprint.Of(IsDuplicate) == "S27CE98DE92193998723CFD3BD2698619517AEC66337D97BDC4D0B67B238776F2";

        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.IndexUniqueEntityEvents) || !GameVersions.AllowsShapeValidatedPatches(GameVersions.Current)) { reason = "disabled"; return; }
            MethodInfo target = AccessTools.Method(typeof(ServerEntityEventManager), "CreateEvent");
            if (target == null || PatchSafety.HasForeignPatch(target)) { reason = "original fallback: unknown or patched CreateEvent"; Plugin.Log("unique entity event index not installed: " + reason); return; }
            if (!KnownDuplicateRule()) { reason = "unknown or patched IsDuplicate"; return; }
            EventDataRevision.Install(harmony);
            listVersion = AccessTools.FieldRefAccess<List<ServerEntityEvent>, int>("_version");
            harmony.Patch(target, transpiler: new HarmonyMethod(typeof(EntityEventIndex), nameof(Transpiler)));
            Installed = true; reason = "installed";
            Plugin.Log("unique entity event index installed: per-entity buckets for CreateEvent's duplicate check; list, order and ids unchanged");
        }

        private static readonly MethodInfo IsDuplicate = AccessTools.Method(typeof(NetEntityEvent), nameof(NetEntityEvent.IsDuplicate));
        private static readonly FieldInfo UniqueEvents = AccessTools.Field(typeof(ServerEntityEventManager), "uniqueEvents");

        // The lambda must be exactly: (e) => e.IsDuplicate(<closure>.newEvent)
        private static FieldInfo AuditLambda(MethodInfo lambda)
        {
            var body = PatchProcessor.GetOriginalInstructions(lambda).Where(i => i.opcode != OpCodes.Nop).ToList();
            if (body.Count != 5) return null;
            bool shape = body[0].opcode == OpCodes.Ldarg_1 && body[1].opcode == OpCodes.Ldarg_0 &&
                body[2].opcode == OpCodes.Ldfld && body[2].operand is FieldInfo field && field.FieldType == typeof(ServerEntityEvent) &&
                field.DeclaringType == lambda.DeclaringType &&
                (body[3].opcode == OpCodes.Callvirt || body[3].opcode == OpCodes.Call) && Equals(body[3].operand, IsDuplicate) &&
                body[4].opcode == OpCodes.Ret;
            return shape ? (FieldInfo)body[2].operand : null;
        }

        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            int hits = 0;
            for (int i = 3; i < code.Count; i++)
            {
                if (!(code[i].operand is MethodInfo any) || any.Name != "Any" || any.DeclaringType != typeof(Enumerable) ||
                    any.GetParameters().Length != 2 || !any.IsGenericMethod || any.GetGenericArguments()[0] != typeof(ServerEntityEvent)) continue;
                // ... ldarg.0; ldfld uniqueEvents; ldloc closure; ldftn lambda; newobj Func; call Any
                if (code[i - 1].opcode != OpCodes.Newobj || code[i - 2].opcode != OpCodes.Ldftn || !(code[i - 2].operand is MethodInfo lambda)) continue;
                int listLoad = i - 4;
                if (listLoad < 0 || code[listLoad].opcode != OpCodes.Ldfld || !Equals(code[listLoad].operand, UniqueEvents)) continue;
                FieldInfo field = AuditLambda(lambda);
                if (field == null) throw new InvalidOperationException("Unknown uniqueEvents duplicate lambda");
                closureEvent = field;
                code[i - 2].opcode = OpCodes.Ldfld; code[i - 2].operand = field;       // closure -> newEvent
                code[i - 1].opcode = OpCodes.Nop; code[i - 1].operand = null;          // no delegate
                code[i].opcode = OpCodes.Call; code[i].operand = AccessTools.Method(typeof(EntityEventIndex), nameof(ContainsDuplicate));
                hits++;
            }
            if (hits != 1) throw new InvalidOperationException("Unknown CreateEvent IL (uniqueEvents.Any sites: " + hits + ")");
            return code;
        }

        // Same result as uniqueEvents.Any(e => e.IsDuplicate(newEvent)).
        public static bool ContainsDuplicate(List<ServerEntityEvent> uniqueEvents, ServerEntityEvent newEvent)
        {
            lookups++;
            maxUnique = Math.Max(maxUnique, uniqueEvents.Count);
            if (!Settings.IndexUniqueEntityEvents) return uniqueEvents.Any(e => e.IsDuplicate(newEvent));
            if (!Indexes.TryGetValue(uniqueEvents, out Index index)) { index = Indexes.GetValue(uniqueEvents, _ => new Index()); LiveIndexes.Add(new WeakReference<List<ServerEntityEvent>>(uniqueEvents)); }
            Sync(index, uniqueEvents);
            bool found = false;
            Bucket bucket = index.Get(newEvent.Entity, false);
            if (bucket != null)
            {
                object data = newEvent.Data;
                // e.Data reference-equality type: Equals(e.Data, data) <=> same instance (data non-null),
                // e.Data null: Equals(null, data) <=> data null.
                found = data is null ? bucket.HasNullData : bucket.ByReference.Contains(data) ||
                    (bucket.Stable != null && StableEventData.Eligible(data) && bucket.Stable.Contains(data));
                for (int i = 0; !found && i < bucket.ValueEquality.Count; i++)
                {
                    candidates++;
                    if (bucket.ValueEquality[i].IsDuplicate(newEvent)) found = true;
                }
            }
            if (Settings.VerifyEntityEventIndex && found != uniqueEvents.Any(e => e.IsDuplicate(newEvent))) { mismatches++; return !found; }
            return found;
        }

        private static void Sync(Index index, List<ServerEntityEvent> list)
        {
            // Between normal lookups the game appends at most one history item.
            // A setter, a remove/add pair or edits during a disabled period require a rebuild.
            int version = listVersion(list);
            long revision = EventDataRevision.Current;
            int growth = list.Count - index.Count;
            bool ordinary = index.Revision == revision && (growth == 0 || growth == 1) && unchecked(version - index.Version) == growth;
            if (index.Count > 0 && (!ordinary || !ReferenceEquals(list[index.Count - 1], index.Last)))
            {
                index.Clear(); rebuilds++;
            }
            for (int i = index.Count; i < list.Count; i++) index.Add(list[i]);
            index.Revision = revision;
            index.Version = version;
            index.Count = list.Count;
            index.Last = list.Count > 0 ? list[list.Count - 1] : null;
        }

        private static string Largest()
        {
            Bucket bucket = null; Entity owner = null;
            LiveIndexes.RemoveAll(w => !w.TryGetTarget(out _));
            foreach (var weak in LiveIndexes)
            {
                if (!weak.TryGetTarget(out var list) || !Indexes.TryGetValue(list, out var index)) continue;
                foreach (var pair in index.ByEntity)
                    if (bucket == null || pair.Value.ByReference.Count + pair.Value.ValueEquality.Count + (pair.Value.Stable?.Count ?? 0) > bucket.ByReference.Count + bucket.ValueEquality.Count + (bucket.Stable?.Count ?? 0)) { bucket = pair.Value; owner = pair.Key; }
            }
            if (bucket == null) return "none";
            var types = new Dictionary<string, int>();
            foreach (var ev in bucket.ValueEquality) { string t = ev.Data?.GetType().Name ?? "null"; types[t] = types.GetValueOrDefault(t) + 1; }
            return owner.GetType().Name + "#" + owner.ID + " by_reference=" + bucket.ByReference.Count + " stable=" + (bucket.Stable?.Count ?? 0) + " value_equality=" + bucket.ValueEquality.Count +
                " [" + string.Join(",", types.OrderByDescending(p => p.Value).Take(3).Select(p => p.Key + "=" + p.Value)) + "]";
        }
        private static readonly List<WeakReference<List<ServerEntityEvent>>> LiveIndexes = new List<WeakReference<List<ServerEntityEvent>>>();

        internal static string Report()
        {
            MetricsCsv.Record("event_index_lookups", lookups);
            MetricsCsv.Record("event_index_candidates", candidates);
            MetricsCsv.Record("event_index_max_unique", maxUnique);
            if (Settings.VerifyEntityEventIndex) MetricsCsv.Record("event_index_mismatches", mismatches);
            string result = "unique entity event index: " + reason + "; lookups=" + lookups + "; candidates=" + candidates +
                "; avoided_scans=" + Math.Max(0, (long)maxUnique * lookups - candidates) + "(upper bound); max_unique=" + maxUnique +
                "; rebuilds=" + rebuilds + "; largest_bucket=" + Largest() + (Settings.VerifyEntityEventIndex ? "; verify_mismatches=" + mismatches : "");
            lookups = candidates = mismatches = 0;
            return result;
        }
        internal static void ReleaseRound()
        {
            RoundRetention.Detach(Indexes);
            LiveIndexes.Clear();
        }
        internal static void Reset() { ReleaseRound(); referenceEquality.Clear(); Installed = false; lookups = candidates = rebuilds = mismatches = 0; maxUnique = 0; }
    }
}
