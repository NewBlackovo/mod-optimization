using Barotrauma;
using Barotrauma.Networking;

namespace ReboundGuard
{
    internal static partial class CaptureProfiler
    {
        static partial void ReadServer(CaptureContext window)
        {
            if (GameMain.Server?.EntityEventManager is ServerEntityEventManager events)
                window.Pending.Events = events.Events.Count;
            if (InputBacklogMonitor.Installed && window.Pending.Dropped < 0)
                window.Pending.Dropped = 0;
        }

        internal static void Input(int queued, int discarded)
        {
            if (!Recording) return;
            ref var p = ref context.Pending;
            p.Queue = System.Math.Max(queued, p.Queue);
            p.Dropped = System.Math.Max(0, p.Dropped) + discarded;
        }

        internal static void Network(double ms)
        {
            if (Recording) context.Pending.Network = ms;
        }
    }
}
