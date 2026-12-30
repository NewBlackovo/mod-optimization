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
    public partial class Plugin
    {
        static partial void InstallServerPatch(Harmony patcher)
        {
            TryInstall("server position queue index", () => NetworkQueuePatch.Install(patcher));
            TryInstall("server input backlog monitor", () => InputBacklogMonitor.Install(patcher));
            TryInstall("unique entity event index", () => EntityEventIndex.Install(patcher));
            TryInstall("pending entity event index", () => PendingEventIndex.Install(patcher));
            TryInstall("item spawn event order", () => ItemSpawnEventOrder.Install(patcher));
            TryInstall("event selection", () => EventSelection.Install(patcher));
            TryInstall("history capacity", () => JoinSafety.Install(patcher,true));
            TryInstall("stalled join isolation", () => JoinSafety.Install(patcher,false));
            TryInstall("server network update timer", () => NetUpdateTimer.Install(patcher));
            TryInstall("position interval shortcut", () => PositionIntervalShortcut.Install(patcher));
            TryInstall("recipient position index", () => RecipientIndex.Install(patcher));
            TryInstall("live event templates", () => LiveWriter.Install(patcher));
            TryInstall("round load notice", () => RoundLoadBroadcast.Install(patcher));
            TryInstall("large rosters", () => RosterPackets.Install(patcher));
            TryInstall("campaign metadata", () => CampaignMetadataReuse.Install(patcher));
            TryInstall("single transfer read", () => TransferRead.Install(patcher));
            if (Settings.DetailedProfiling && Settings.ProfileNetworkUpdates)
                TryInstall("network diagnosis", () => NetworkTimings.Install(patcher));
            if (Settings.DetailedProfiling && Settings.ProfileItemLifecycle)
                TryInstall("item lifecycle diagnostics", () => ItemLifecycleProbe.Install(patcher));
            if (Settings.DetailedProfiling) SubsystemProfiler.Add(patcher,AccessTools.Method(typeof(GameServer),"Update",new[]{typeof(float)}));
        }
        static partial void ReportServer() { Log(ItemSpawnEventOrder.Report()); Log(NetworkQueuePatch.Report()); Log(InputBacklogMonitor.Report()); Log(EntityEventIndex.Report()); Log(PendingEventIndex.Report()); Log(PositionIntervalShortcut.Report()); Log(EventSelection.Report()); ItemLifecycleProbe.Report(); }
        static partial void ResetServerCaches() { ItemSpawnEventOrder.Reset(); RoundLoadBroadcast.Reset(); TransferRead.Reset(); CampaignMetadataReuse.Reset(); RosterPackets.Reset(); NetworkQueuePatch.Reset(); EventDataRevision.Reset(); EntityEventIndex.Reset(); PendingEventIndex.Reset(); RecipientIndex.Reset(); LiveWriter.Reset(); PositionIntervalShortcut.Reset(); EventSelection.Reset(); JoinSafety.Reset(); ItemLifecycleProbe.Reset(); }
    }

    public static class NetworkQueuePatch
    {
        private static readonly AccessTools.FieldRef<Queue<Entity>,int> Version = AccessTools.FieldRefAccess<Queue<Entity>,int>("_version");
        [ThreadStatic] private static QueueMembershipCache<Entity> indexes;
        private static long lookups, indexedLookups;
        internal static bool Installed;
        private static int maxPending;
        internal static void Install(Harmony harmony)
        {
            indexes = null;
            if (!Settings.Wanted(Settings.OptimizePositionQueue) || !GameVersions.AllowsShapeValidatedPatches(GameVersions.Current)) { return; }
            harmony.Patch(AccessTools.Method(typeof(GameServer), "ClientWriteIngame"),
                transpiler: new HarmonyMethod(typeof(NetworkQueuePatch), nameof(Transpiler)),
                finalizer: new HarmonyMethod(typeof(NetworkQueuePatch), nameof(Finish)));
            harmony.Patch(AccessTools.Method(typeof(GameSession), "EndRound"),
                finalizer: new HarmonyMethod(typeof(NetworkQueuePatch), nameof(Reset)));
            Installed = true;
            Plugin.Log("server position queue membership index installed; incremental dequeue and weak per-queue reuse; FIFO and packet budgets unchanged");
        }
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            MethodInfo contains = typeof(Queue<Entity>).GetMethod("Contains");
            MethodInfo enqueue = typeof(Queue<Entity>).GetMethod("Enqueue");
            MethodInfo dequeue = typeof(Queue<Entity>).GetMethod("Dequeue");
            if (code.Count(i=>i.Calls(contains)) != 3 || code.Count(i=>i.Calls(enqueue)) != 3 || code.Count(i=>i.Calls(dequeue)) != 2)
                throw new InvalidOperationException("Unknown position-queue IL");
            foreach (var instruction in code)
            {
                string replacement = instruction.Calls(contains) ? nameof(Contains) : instruction.Calls(enqueue) ? nameof(Enqueue) : instruction.Calls(dequeue) ? nameof(Dequeue) : null;
                if (replacement == null) { continue; }
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(NetworkQueuePatch), replacement);
            }
            return code;
        }
        private static QueueMembership<Entity> Index(Queue<Entity> queue) =>
            (indexes ?? (indexes = new QueueMembershipCache<Entity>(value => Version(value)))).Get(queue);
        // Short queues use the plain Queue calls: measured with 32 clients (queues <= 33 entries) the
        // index bookkeeping cost more than the linear Contains it replaced (+7% GameServer.Update).
        // The index only serves long queues (bandwidth-limited sends with many moving entities).
        // Mixing is safe: every indexed call checks the queue's _version and rebuilds after any
        // change it did not make itself, so plain-path mutations are never trusted stale.
        // Hysteresis: lookups use the index from 64 entries, but Enqueue/Dequeue keep it maintained
        // down to 32, so a queue hovering around 64 does not rebuild the index on every call; at
        // most one rebuild per excursion from below 32 to 64+.
        internal const int IndexFromCount = 64, MaintainFromCount = 32;
        public static bool Contains(Queue<Entity> queue, Entity entity)
        {
            lookups++;
            maxPending = Math.Max(maxPending,queue.Count);
            if (!Settings.OptimizePositionQueue || queue.Count < IndexFromCount) return queue.Contains(entity);
            indexedLookups++;
            return Index(queue).Contains(queue,entity);
        }
        public static void Enqueue(Queue<Entity> queue, Entity entity)
        {
            if (Settings.OptimizePositionQueue && queue.Count >= MaintainFromCount) Index(queue).Enqueue(queue,entity); else queue.Enqueue(entity);
            PendingRecipients.Changed(queue,entity,true);
        }
        // No membership probes remain after an ordered, deduplicated item
        // pass. Native queue edits invalidate any older index by _version.
        [ThreadStatic] private static Queue<Entity> unique;
        internal static void BeginUnique(Queue<Entity> queue) => unique=queue;
        public static Entity Dequeue(Queue<Entity> queue) {
            var e=!ReferenceEquals(unique,queue) && Settings.OptimizePositionQueue && queue.Count > MaintainFromCount ? Index(queue).Dequeue(queue) : queue.Dequeue();
            PendingRecipients.Changed(queue,e,false);
            return e;
        }
        public static void Finish() { unique=null; indexes?.Finish(); }
        internal static void ReleaseQueues() { unique=null; indexes?.Clear(); indexes=null; }
        internal static void Reset() { unique=null; HistoryWriter.ClearSnapshots(); NetworkScope.Reset(); RecipientIndex.Clear(); LiveWriter.Clear(); indexes?.Clear(); indexes = null; lookups = 0; indexedLookups = 0; maxPending = 0; }
        internal static string Report()
        {
            MetricsCsv.Record("position_queue_checks", lookups); MetricsCsv.Record("position_queue_indexed_checks", indexedLookups); MetricsCsv.Record("position_queue_max_pending", maxPending);
            string result = "server position queue: membership_checks="+lookups+"; indexed_checks="+indexedLookups+" (queues >= "+IndexFromCount+"); max_pending="+maxPending;
            lookups=0; indexedLookups=0; maxPending=0;
            return result;
        }
    }
}
