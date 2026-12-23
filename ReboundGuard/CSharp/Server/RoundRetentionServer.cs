using System.Threading;
using Barotrauma.Networking;
using HarmonyLib;

namespace ReboundGuard
{
    internal static partial class RoundRetention
    {
        internal static long PayloadsReleased, RecipientBytesReleased;
        private static int pendingDisconnect;

        static partial void InstallServer(Harmony harmony)
        {
            Plugin.Safely("disconnect cache lifetime", () =>
            {
                var update = AccessTools.DeclaredMethod(typeof(GameServer), "Update", new[] { typeof(float) });
                var disconnect = AccessTools.DeclaredMethod(typeof(GameServer), "DisconnectClient",
                    new[] { typeof(Client), typeof(PeerDisconnectPacket) });
                if (update == null || disconnect == null) return;
                harmony.Patch(update, prefix: new HarmonyMethod(typeof(RoundRetention), nameof(BeforeNetworkUpdate)));
                harmony.Patch(disconnect, postfix: new HarmonyMethod(typeof(RoundRetention), nameof(AfterDisconnect)));
                ConnectionHook = true;
            });
        }

        // A disconnect can be raised from inside a write. Invalidate at the
        // next network boundary, on the thread that owns the queue mirrors.
        private static void AfterDisconnect(bool __runOriginal)
        {
            if (!__runOriginal) return;
            Interlocked.Increment(ref Disconnects);
            Volatile.Write(ref pendingDisconnect, 1);
        }

        private static void BeforeNetworkUpdate()
        {
            if (Volatile.Read(ref pendingDisconnect) == 0 ||
                Interlocked.Exchange(ref pendingDisconnect, 0) == 0) return;
            ReleaseConnections();
        }

        private static void ReleaseConnections()
        {
            Plugin.Safely("queue mirrors", NetworkQueuePatch.ReleaseQueues);
            Plugin.Safely("recipient index", RecipientIndex.Clear);
        }

        static partial void ReleaseServer()
        {
            ReleaseConnections();
            Plugin.Safely("round load notice", RoundLoadBroadcast.Reset);
            Plugin.Safely("AI immutable tags", ItemTagScreen.Clear);
            Plugin.Safely("recipient buffers", RecipientIndex.ReleaseCapacity);
            Plugin.Safely("campaign metadata", CampaignMetadataReuse.Clear);
            Plugin.Safely("roster snapshots", RosterPackets.Clear);
            Plugin.Safely("position wheel", PositionWheel.ReleaseCapacity);
            Plugin.Safely("event histories", HistoryWriter.ClearSnapshots);
            Plugin.Safely("event templates", LiveWriter.Clear);
            Plugin.Safely("network scope", NetworkScope.Reset);
            Plugin.Safely("unique event mirrors", EntityEventIndex.ReleaseRound);
            Plugin.Safely("pending event mirrors", PendingEventIndex.ReleaseRound);
        }

        static partial void RecordServer()
        {
            MetricsCsv.Record("ret_payload_entries_released", PayloadsReleased);
            MetricsCsv.Record("ret_recipient_bytes_released", RecipientBytesReleased);
        }

        static partial void ResetServer()
        {
            pendingDisconnect = 0;
            PayloadsReleased = RecipientBytesReleased = 0;
        }
    }
}
