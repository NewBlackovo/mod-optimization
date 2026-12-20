using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;

namespace ReboundGuard
{
    // ServerEntityEventManager.CreateEvent, for EVERY new entity event:
    //     events.RemoveAll(e => (IdMoreRecent(lastSentToAll, e.ID) || !inGameClientsPresent) &&
    //                           e.CreateTime < Timing.TotalTime - EventRemovalTime);
    //     for (int i = events.Count - 1; i >= 0; i--)
    //         if (events[i].IsDuplicate(newEvent) && !events[i].Sent) return;
    //     ...; events.Add(newEvent);
    // `events` keeps every event of the last EventRemovalTime seconds (and everything not yet acked by
    // all clients), so both loops are O(events) per event: with thousands of projectiles spawning,
    // launching and being removed the list holds tens of thousands of events and the server spends
    // its time scanning it (measured: CreateEvent ~11% of the main thread with ~2,000 live projectiles).
    //
    // Equivalent:
    // 1. RemoveAll: the predicate depends only on (lastSentToAll, inGameClientsPresent, Timing.TotalTime,
    //    EventRemovalTime) and on e.ID / e.CreateTime (CreateTime only ever increases: ctor / ResetCreateTime).
    //    After a RemoveAll every remaining event fails it; while those four values are unchanged and the
    //    list was only appended to, the old events still fail it, so only the appended ones need the
    //    predicate. If any appended one matches (or anything else changed) the original RemoveAll runs.
    // 2. Duplicate scan: IsDuplicate needs the same Entity reference, so per entity the events of the list
    //    are kept in list order; the newest unsent duplicate is looked up there (IsDuplicate and Sent read
    //    live, as the loop does) and the loop is started AT that event (it returns there, as vanilla does
    //    after skipping the newer non-matching events), or not at all when there is none.
    // The index follows the list lazily (count / first / last reference; rebuilt on any other change).
    // Shape-checked IL (one RemoveAll on `events`, the loop's Count read, one events.Add); the lambda is
    // checked to read exactly lastSentToAll, inGameClientsPresent, CreateTime, TotalTime, EventRemovalTime.
    public static class PendingEventIndex
    {
        internal static bool Installed;
        private static AccessTools.FieldRef<List<ServerEntityEvent>, int> listVersion;
        private static bool rankEnabled, prefixEnabled;
        private static PatchSafety.Watch cleanupWatch;
        private static long prefixHits, prefixSaved, prefixFallback, prefixVerified, windowMismatches;
        private static long direct, shadowChecks, rejected, invalidations;
        private static string reason = "not installed";
        private static AccessTools.FieldRef<object, ServerEntityEventManager> readManager;
        private static AccessTools.FieldRef<object, bool> readInGame;
        private static FieldInfo eventsField, lastSentToAllField, serverField, closureThis, closureInGame;
        private static AccessTools.FieldRef<ServerEntityEventManager, ushort> LastSentToAll;
        private static AccessTools.FieldRef<ServerEntityEventManager, GameServer> Server;
        private static long removeAllRun, removeAllSkipped, appendedChecked, lookups, found, rebuilds, mismatches, candidates;

        // One run of events of the list (same entity, same candidate class), in list order; removal only at the head.
        private sealed class Sub
        {
            internal readonly List<(long seq, ServerEntityEvent ev)> items = new List<(long, ServerEntityEvent)>(2);
            internal int head;
            internal int Live => items.Count - head;
            internal void PopHead()
            {
                // Logical removal must release the event before compaction.
                items[head++] = default;
                if (head == items.Count) { items.Clear(); head = 0; }
                else if (head > 32 && head * 2 > items.Count) { items.RemoveRange(0, head); head = 0; }
            }
        }
        // Per entity. Equals(e.Data, d) for a non-null d of a new event can only hold for: e.Data the same instance,
        // or e.Data of a type that overrides Equals (scanned one by one). Null d matches only null Data.
        private sealed class Bucket
        {
            internal readonly Dictionary<object, Sub> byInstance = new Dictionary<object, Sub>(ReferenceEqualityComparer.Instance);
            internal readonly Sub nullData = new Sub(), valueEquality = new Sub();
            internal Dictionary<object, Sub> stable;
            internal int live;
        }
        private sealed class State
        {
            // RemoveAll cache
            internal int version; internal bool observed; internal long revision;
            internal bool ordered = true;
            internal double lastStamp = double.NegativeInfinity;
            internal readonly Queue<double> stamps = prefixEnabled ? new Queue<double>() : null;
            internal bool cacheValid; internal ushort lastSentToAll; internal bool inGame; internal double totalTime; internal float removalTime;
            internal int checkedCount; internal ServerEntityEvent checkedFirst, checkedLast;
            // index of the list: mirror of its order (with the run each event went to) + per-entity buckets
            internal readonly Dictionary<object, Bucket> byEntity = new Dictionary<object, Bucket>(ReferenceEqualityComparer.Instance);
            internal readonly Queue<(ServerEntityEvent ev, Bucket bucket, Sub sub, object instance)> mirror = new Queue<(ServerEntityEvent, Bucket, Sub, object)>();
            internal ServerEntityEvent last; internal long seq;
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<List<ServerEntityEvent>, State> states = new System.Runtime.CompilerServices.ConditionalWeakTable<List<ServerEntityEvent>, State>();
        private static readonly object NullEntity = new object();

        internal static void Install(Harmony harmony)
        {
            Reset();
            if (!Settings.Wanted(Settings.IndexPendingEntityEvents) || !GameVersions.AllowsShapeValidatedPatches(GameVersions.Current)) { reason = "disabled"; return; }
            MethodInfo target = AccessTools.Method(typeof(ServerEntityEventManager), "CreateEvent");
            eventsField = AccessTools.Field(typeof(ServerEntityEventManager), "events");
            lastSentToAllField = AccessTools.Field(typeof(ServerEntityEventManager), "lastSentToAll");
            serverField = AccessTools.Field(typeof(ServerEntityEventManager), "server");
            if (target == null || eventsField == null || lastSentToAllField == null || serverField == null) { reason = "members not found"; Plugin.Log("pending entity event index not installed: " + reason); return; }
            LastSentToAll = AccessTools.FieldRefAccess<ServerEntityEventManager, ushort>(lastSentToAllField);
            Server = AccessTools.FieldRefAccess<ServerEntityEventManager, GameServer>(serverField);
            try
            {
                if (!EntityEventIndex.KnownDuplicateRule()) { reason = "unknown or patched IsDuplicate"; return; }
                if (PatchSafety.HasForeignPatch(target)) { reason = "foreign CreateEvent patch"; return; }
                EventDataRevision.Install(harmony);
                listVersion = AccessTools.FieldRefAccess<List<ServerEntityEvent>, int>("_version");
                bool known40 = GameVersions.Current == new Version(1,15,40,0) &&
                    SemanticFingerprint.Of(target) == "SB8E45DA064E69C6FBEB46D831005A1AC1716394269BC643902292AF378C84137";
                rankEnabled = Settings.LabEventIndex && (GameVersions.Current == new Version(1,15,38,1) || known40);
                prefixEnabled = known40 && Settings.LabPendingPrefix;
                harmony.Patch(target, transpiler: new HarmonyMethod(typeof(PendingEventIndex), nameof(Transpiler)));
                Installed = true; reason = "installed";
                Plugin.Log("pending entity event index installed: CreateEvent's per-event cleanup runs once per state change, duplicate scan per entity; same list, same ids");
            }
            catch (Exception e) { reason = "original fallback: " + e.Message; Plugin.Log("pending entity event index not installed: " + e.Message); }
        }

        private static bool IsEventsList(CodeInstruction c) => c.opcode == OpCodes.Ldfld && Equals(c.operand, eventsField);

        // The RemoveAll lambda must read exactly: <>4__this.lastSentToAll, e.ID, IdMoreRecent, inGameClientsPresent,
        // e.CreateTime, Timing.TotalTime, <>4__this.server.ServerSettings.EventRemovalTime (no other calls/fields).
        private static bool AuditLambda(MethodInfo lambda)
        {
            var body = PatchProcessor.GetOriginalInstructions(lambda).Where(i => i.opcode != OpCodes.Nop).ToList();
            var fields = body.Where(i => i.operand is FieldInfo).Select(i => ((FieldInfo)i.operand).Name).ToList();
            var calls = body.Where(i => i.operand is MethodBase).Select(i => ((MethodBase)i.operand).Name).ToList();
            bool stores = body.Any(i => i.opcode == OpCodes.Stfld || i.opcode == OpCodes.Stsfld);
            closureThis = lambda.DeclaringType.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).FirstOrDefault(f => f.FieldType == typeof(ServerEntityEventManager));
            closureInGame = lambda.DeclaringType.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).FirstOrDefault(f => f.Name == "inGameClientsPresent" && f.FieldType == typeof(bool));
            return !stores && closureThis != null && closureInGame != null &&
                calls.SequenceEqual(new[] { "IdMoreRecent", "get_CreateTime", "get_ServerSettings", "get_EventRemovalTime" }) &&
                fields.OrderBy(n => n).SequenceEqual(new[] { closureThis.Name, closureThis.Name, "ID", "inGameClientsPresent", "lastSentToAll", "server", "TotalTime" }.OrderBy(n => n));
        }

        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            MethodInfo removeAll = AccessTools.Method(typeof(List<ServerEntityEvent>), nameof(List<ServerEntityEvent>.RemoveAll));
            MethodInfo getCount = AccessTools.PropertyGetter(typeof(List<ServerEntityEvent>), nameof(List<ServerEntityEvent>.Count));
            MethodInfo add = AccessTools.Method(typeof(List<ServerEntityEvent>), nameof(List<ServerEntityEvent>.Add));
            MethodInfo isDuplicate = AccessTools.Method(typeof(NetEntityEvent), nameof(NetEntityEvent.IsDuplicate));

            var removeSites = Enumerable.Range(0, code.Count).Where(i => code[i].Calls(removeAll)).ToList();
            if (removeSites.Count != 1) throw new InvalidOperationException("RemoveAll sites " + removeSites.Count);
            int r = removeSites[0];
            // ldarg.0; ldfld events; ldloc closure; ldftn lambda; newobj Predicate; callvirt RemoveAll; pop
            if (r < 4 || !IsEventsList(code[r - 4]) || code[r - 2].opcode != OpCodes.Ldftn || !(code[r - 2].operand is MethodInfo lambda) || code[r - 1].opcode != OpCodes.Newobj)
                throw new InvalidOperationException("unknown RemoveAll shape");
            if (!AuditLambda(lambda)) throw new InvalidOperationException("unknown RemoveAll predicate");
            // Avoid boxing the closure boolean and reflection on every cleanup.
            try
            {
                readManager = AccessTools.FieldRefAccess<object, ServerEntityEventManager>(closureThis);
                readInGame = AccessTools.FieldRefAccess<object, bool>(closureInGame);
            }
            catch (Exception)
            {
                readManager = null;
                readInGame = null;
            }
            if (prefixEnabled)
            {
                var getter = AccessTools.PropertyGetter(typeof(ServerEntityEvent), nameof(ServerEntityEvent.CreateTime));
                var reset = AccessTools.Method(typeof(ServerEntityEvent), nameof(ServerEntityEvent.ResetCreateTime));
                cleanupWatch = new PatchSafety.Watch(lambda, getter, reset);
                prefixEnabled = SemanticFingerprint.Of(lambda) == "SA4450C28FFDE019029C427B18BA597ADEFD82D94DBFD6A06B3305A796E3036C4" &&
                    SemanticFingerprint.Of(getter) == "SF1C85F06CC53655BDADA7ED4D11C283C6612B12CC31D9E1E88D96429ECC14DC3" &&
                    SemanticFingerprint.Of(reset) == "SF7439DDB39C972226DD4E4DC1A3591753DE349AB7ACE8FA7BD48A031B7FE0ACD" &&
                    !cleanupWatch.Foreign();
            }
            code[r].opcode = OpCodes.Call; code[r].operand = AccessTools.Method(typeof(PendingEventIndex), nameof(RemoveAll));

            // the loop: ldarg.0; ldfld events; callvirt get_Count; ldc.i4.1; sub; stloc i   (first Count read on events after RemoveAll)
            int c = -1;
            for (int i = r + 1; i < code.Count; i++) if (code[i].Calls(getCount) && IsEventsList(code[i - 1])) { c = i; break; }
            if (c < 0 || code[c + 1].opcode != OpCodes.Ldc_I4_1 || code[c + 2].opcode != OpCodes.Sub || !code[c + 3].IsStloc()) throw new InvalidOperationException("unknown duplicate loop");
            // newEvent load used by the loop's IsDuplicate: ldloc closure; ldfld newEvent
            int d = -1;
            for (int i = c; i < code.Count; i++) if (code[i].Calls(isDuplicate)) { d = i; break; }
            if (d < 0 || code[d - 1].opcode != OpCodes.Ldfld || !(code[d - 1].operand is FieldInfo newEventField) || newEventField.FieldType != typeof(ServerEntityEvent) || !code[d - 2].IsLdloc())
                throw new InvalidOperationException("unknown duplicate test");
            var addSites = Enumerable.Range(0, code.Count).Where(i => code[i].Calls(add) && i >= 3 && IsEventsList(code[i - 3])).ToList();
            if (addSites.Count != 1) throw new InvalidOperationException("events.Add sites " + addSites.Count);
            code[addSites[0]].opcode = OpCodes.Call; code[addSites[0]].operand = AccessTools.Method(typeof(PendingEventIndex), nameof(Append));
            code[c].opcode = OpCodes.Call; code[c].operand = AccessTools.Method(typeof(PendingEventIndex), nameof(LoopCount));
            code.InsertRange(c, new[] { new CodeInstruction(code[d - 2].opcode, code[d - 2].operand), new CodeInstruction(OpCodes.Ldfld, newEventField) });
            return code;
        }

        // Count and endpoints alone cannot see an interior replacement. Accept
        // mutations from Append/RemoveAll only. Other writers invalidate both views.
        private static void Observe(State s, List<ServerEntityEvent> events)
        {
            int current = listVersion(events);
            long revision = EventDataRevision.Current;
            if (s.observed && (current != s.version || revision != s.revision))
            {
                invalidations++;
                Clear(s);
                s.cacheValid = false;
            }
            s.revision = revision;
            s.version = current;
            s.observed = true;
        }

        // Same effect and return value as events.RemoveAll(predicate).
        public static int RemoveAll(List<ServerEntityEvent> events, Predicate<ServerEntityEvent> predicate)
        {
            if (!Settings.IndexPendingEntityEvents || predicate.Target == null) { removeAllRun++; return events.RemoveAll(predicate); }
            var manager = readManager != null ? readManager(predicate.Target) : (ServerEntityEventManager)closureThis.GetValue(predicate.Target);
            bool inGame = readInGame != null ? readInGame(predicate.Target) : (bool)closureInGame.GetValue(predicate.Target);
            ushort lastSent = LastSentToAll(manager);
            float removalTime = Server(manager).ServerSettings.EventRemovalTime;
            double now = Timing.TotalTime;
            State s = states.GetValue(events, _ => new State());
            Observe(s, events);
            if (now < s.totalTime || now < s.lastStamp) { s.cacheValid = false; s.ordered = false; }
            if (s.cacheValid && s.lastSentToAll == lastSent && s.inGame == inGame && s.totalTime == now && s.removalTime == removalTime &&
                events.Count >= s.checkedCount && (s.checkedCount == 0 || (ReferenceEquals(events[0], s.checkedFirst) && ReferenceEquals(events[s.checkedCount - 1], s.checkedLast))))
            {
                bool any = false;
                for (int i = s.checkedCount; i < events.Count; i++) { appendedChecked++; if (predicate(events[i])) { any = true; break; } }
                if (!any && Settings.VerifyPendingEventIndex && events.Exists(predicate))
                {
                    mismatches++; windowMismatches++; any = true;
                }
                if (!any)
                {
                    removeAllSkipped++;
                    Remember(s, events, lastSent, inGame, now, removalTime);
                    return 0;
                }
            }
            int removed = -1;
            if (prefixEnabled && events.Count >= 128 && s.ordered && s.stamps?.Count == events.Count && s.mirror.Count == events.Count &&
                !cleanupWatch.Foreign())
            {
                removed = RemoveExpiredPrefix(s, events, predicate, now - removalTime);
                if (removed < 0) prefixFallback++;
            }
            if (removed < 0) { removeAllRun++; removed = events.RemoveAll(predicate); }
            s.version = listVersion(events);
            // Prefix removal preserves the rank interval. Sync validates the
            // retained count before accepting it. Drop a non-prefix cut.
            if (removed != 0 && events.Count != 0 && s.mirror.Count > 0 &&
                ReferenceEquals(events[0], s.mirror.Peek().ev)) Clear(s);
            Remember(s, events, lastSent, inGame, now, removalTime);
            return removed;
        }

        // Stamps are lower bounds, not the live creation times. The only native
        // reset moves a timestamp forward. An ordered suffix whose first stamp
        // is >= cutoff therefore fails the strict age test, regardless of ACK,
        // wrap or in-game clients. Do not predict whether an old event matches:
        // run the actual predicate. A hole sends the untouched list to RemoveAll.
        private static int RemoveExpiredPrefix(State s, List<ServerEntityEvent> events,
            Predicate<ServerEntityEvent> predicate, double cutoff)
        {
            int count = 0;
            foreach (double stamp in s.stamps)
            {
                if (stamp >= cutoff) break;
                if (!predicate(events[count])) return -1;
                count++;
            }
            if (Settings.VerifyPendingEventIndex)
            {
                prefixVerified++;
                for (int i = count; i < events.Count; i++)
                    if (predicate(events[i]))
                    {
                        mismatches++; windowMismatches++; prefixEnabled = false;
                        return -1;
                    }
            }
            prefixHits++;
            prefixSaved += events.Count - count;
            if (count > 0) events.RemoveRange(0, count);
            return count;
        }

        private static void Remember(State s, List<ServerEntityEvent> events, ushort lastSent, bool inGame, double now, float removalTime)
        {
            s.cacheValid = true; s.lastSentToAll = lastSent; s.inGame = inGame; s.totalTime = now; s.removalTime = removalTime;
            s.checkedCount = events.Count; s.checkedFirst = events.Count > 0 ? events[0] : null; s.checkedLast = events.Count > 0 ? events[events.Count - 1] : null;
        }

        // Replaces `events.Count` in `for (int i = events.Count - 1; ...)`: index+1 of the newest unsent duplicate, else 0.
        public static int LoopCount(List<ServerEntityEvent> events, ServerEntityEvent newEvent)
        {
            if (!Settings.IndexPendingEntityEvents) return events.Count;
            lookups++;
            State s = states.GetValue(events, _ => new State());
            Observe(s, events);
            Sync(s, events);
            ServerEntityEvent best = null; long bestSeq = -1;
            if (s.byEntity.TryGetValue((object)newEvent.Entity ?? NullEntity, out Bucket bucket))
            {
                object data = newEvent.Data;
                if (data is null) Newest(bucket.nullData, newEvent, ref best, ref bestSeq);
                else
                {
                    if (bucket.byInstance.TryGetValue(data, out Sub same)) Newest(same, newEvent, ref best, ref bestSeq);
                    if (bucket.stable != null && StableEventData.Eligible(data) && bucket.stable.TryGetValue(data, out Sub equal))
                        Newest(equal, newEvent, ref best, ref bestSeq);
                    Newest(bucket.valueEquality, newEvent, ref best, ref bestSeq);
                }
            }
            int result = 0;
            if (best != null)
            {
                found++;
                int rank = rankEnabled ? EventRank.Locate(events, best, bestSeq, s.seq) : -1;
                if (rank > 0 && !Settings.LabEventShadow) { direct++; result = rank; }
                else
                {
                    for (int i = events.Count - 1; i >= 0; i--)
                        if (ReferenceEquals(events[i], best)) { result = i + 1; break; }
                    if (rankEnabled)
                    {
                        shadowChecks++;
                        if (rank != result)
                        {
                            rejected++; rankEnabled = false;
                            Clear(s); s.cacheValid = false;
                            return events.Count;
                        }
                    }
                }
            }
            if (Settings.VerifyPendingEventIndex)
            {
                int expected = 0;
                for (int i = events.Count - 1; i >= 0; i--) if (events[i].IsDuplicate(newEvent) && !events[i].Sent) { expected = i + 1; break; }
                if (expected != result) { mismatches++; windowMismatches++; rankEnabled = false; Clear(s); s.cacheValid = false; return events.Count; }
            }
            return result;
        }

        private static void Newest(Sub sub, ServerEntityEvent newEvent, ref ServerEntityEvent best, ref long bestSeq)
        {
            for (int i = sub.items.Count - 1; i >= sub.head; i--)
            {
                var (seq, e) = sub.items[i];
                if (seq <= bestSeq) return;
                candidates++;
                if (e.IsDuplicate(newEvent) && !e.Sent) { best = e; bestSeq = seq; return; }
            }
        }

        // Same as events.Add(e), keeping the index in step.
        public static void Append(List<ServerEntityEvent> events, ServerEntityEvent e)
        {
            if (!Settings.IndexPendingEntityEvents || !states.TryGetValue(events, out State s)) { events.Add(e); return; }
            Observe(s, events);
            events.Add(e);
            s.version = listVersion(events);
            if (s.mirror.Count == events.Count - 1 && (s.mirror.Count == 0 || (ReferenceEquals(events[0], s.mirror.Peek().ev) && ReferenceEquals(events[events.Count - 2], s.last))))
                AddToIndex(s, e);
        }

        private static void AddToIndex(State s, ServerEntityEvent e)
        {
            object key = (object)e.Entity ?? NullEntity;
            if (!s.byEntity.TryGetValue(key, out Bucket bucket)) s.byEntity[key] = bucket = new Bucket();
            object data = e.Data; Sub sub; object instance = null;
            if (data is null) { EventDataRevision.TrackNull(e); sub = bucket.nullData; }
            else if (EntityEventIndex.UsesReferenceEquality(data.GetType()))
            {
                instance = data;
                if (!bucket.byInstance.TryGetValue(data, out sub)) bucket.byInstance[data] = sub = new Sub();
            }
            else if ((bucket.stable != null || bucket.valueEquality.Live >= StableEventData.LinearLimit) && StableEventData.Eligible(data))
            {
                instance = data;
                if (bucket.stable == null) bucket.stable = new Dictionary<object, Sub>(StableEventData.Comparer);
                if (!bucket.stable.TryGetValue(data, out sub)) bucket.stable[data] = sub = new Sub();
            }
            else sub = bucket.valueEquality;
            sub.items.Add((s.seq++, e));
            bucket.live++;
            if (s.stamps != null)
            {
                double stamp = e.CreateTime;
                if (!(stamp >= s.lastStamp)) s.ordered = false;
                s.lastStamp = stamp;
                s.stamps.Enqueue(stamp);
            }
            s.mirror.Enqueue((e, bucket, sub, instance));
            s.last = e;
        }

        private static void Clear(State s)
        {
            s.byEntity.Clear(); s.mirror.Clear(); s.stamps?.Clear();
            s.cacheValid = false; s.checkedFirst = s.checkedLast = s.last = null;
            s.seq = 0; s.ordered = true; s.lastStamp = double.NegativeInfinity; rebuilds++;
        }

        private static void Sync(State s, List<ServerEntityEvent> events)
        {
            int n = events.Count;
            if (s.mirror.Count == n && (n == 0 || (ReferenceEquals(events[0], s.mirror.Peek().ev) && ReferenceEquals(events[n - 1], s.last)))) return;
            // Old events removed from the front (the RemoveAll above): drop them from the index.
            if (n == 0 || !ReferenceEquals(events[0], s.mirror.Count > 0 ? s.mirror.Peek().ev : null))
            {
                ServerEntityEvent first = n > 0 ? events[0] : null;
                while (s.mirror.Count > 0 && !ReferenceEquals(s.mirror.Peek().ev, first))
                {
                    var (ev, bucket, sub, instance) = s.mirror.Dequeue();
                    s.stamps?.Dequeue();
                    if (sub.Live == 0 || !ReferenceEquals(sub.items[sub.head].ev, ev)) { Clear(s); break; }
                    sub.PopHead();
                    if (instance != null && sub.Live == 0)
                    {
                        if (StableEventData.Eligible(instance))
                        {
                            bucket.stable.Remove(instance);
                            if (bucket.stable.Count == 0) bucket.stable = null;
                        }
                        else bucket.byInstance.Remove(instance);
                    }
                    if (--bucket.live == 0) s.byEntity.Remove((object)ev.Entity ?? NullEntity);
                }
            }
            // The rest must be the old list (minus that prefix) followed by appended events.
            int kept = s.mirror.Count;
            bool prefixOk = kept <= n && (kept == 0 || (ReferenceEquals(events[0], s.mirror.Peek().ev) && ReferenceEquals(events[kept - 1], s.last)));
            if (!prefixOk) { Clear(s); kept = 0; }
            if (kept == 0) s.last = null;
            for (int i = kept; i < n; i++) AddToIndex(s, events[i]);
        }

        internal static string Report()
        {
            MetricsCsv.Record("pending_event_cleanups_skipped", removeAllSkipped);
            MetricsCsv.Record("pending_event_lookups", lookups);
            MetricsCsv.Record("pending_event_candidates", candidates);
            MetricsCsv.Record("pending_event_duplicates", found);
            MetricsCsv.Record("pending_event_full_scans", removeAllRun);
            MetricsCsv.Record("pending_prefix_hits", prefixHits);
            MetricsCsv.Record("pending_prefix_saved", prefixSaved);
            MetricsCsv.Record("pending_prefix_fallback", prefixFallback);
            MetricsCsv.Record("pending_prefix_verified", prefixVerified);
            if (Settings.VerifyPendingEventIndex) MetricsCsv.Record("pending_event_mismatches", windowMismatches);
            MetricsCsv.Record("event_rank_direct", direct);
            MetricsCsv.Record("event_rank_shadow", shadowChecks);
            MetricsCsv.Record("event_rank_rejected", rejected);
            string text = "pending entity event index: " + reason + "; cleanups_run=" + removeAllRun + "; cleanups_skipped=" + removeAllSkipped +
                "; appended_checked=" + appendedChecked + "; lookups=" + lookups + "; candidates=" + candidates + "; duplicates=" + found + "; rebuilds=" + rebuilds +
                "; prefix_enabled=" + prefixEnabled + "; prefix_hits=" + prefixHits + "; skipped_tail=" + prefixSaved +
                "; rank_enabled=" + rankEnabled + "; direct=" + direct + "; shadow=" + shadowChecks + "; rejected=" + rejected + "; external_edits=" + invalidations +
                (Settings.VerifyPendingEventIndex ? "; verify_mismatches=" + mismatches : "");
            direct = shadowChecks = rejected = prefixHits = prefixSaved = prefixFallback = prefixVerified = windowMismatches = 0;
            removeAllRun = removeAllSkipped = appendedChecked = lookups = found = rebuilds = candidates = 0;
            return text;
        }
        internal static void ReleaseRound() => RoundRetention.Detach(states);
        internal static void Reset() { ReleaseRound(); rankEnabled = prefixEnabled = false; cleanupWatch = null; prefixHits = prefixSaved = prefixFallback = prefixVerified = windowMismatches = 0; direct = shadowChecks = rejected = invalidations = 0; Installed = false; removeAllRun = removeAllSkipped = appendedChecked = lookups = found = rebuilds = mismatches = 0; }
    }
}
