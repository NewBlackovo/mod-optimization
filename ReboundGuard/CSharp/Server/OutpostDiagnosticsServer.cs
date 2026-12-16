using System.Text;
using Barotrauma;
using Barotrauma.Networking;

namespace ReboundGuard
{
    internal static partial class OutpostDiagnostics
    {
        static partial void InstallRole() => Add(typeof(GameServer), "Update", "server.network", typeof(float));

        static partial void ObserveRoleCounters(StringBuilder context)
        {
            if (GameMain.Server?.EntityEventManager is ServerEntityEventManager events)
                context.Append(";unique_network_events=").Append(events.UniqueEvents.Count).Append(";pending_network_events=").Append(events.Events.Count);
        }
    }
}
