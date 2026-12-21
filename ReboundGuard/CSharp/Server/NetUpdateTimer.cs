using System.Diagnostics;
using Barotrauma.Networking;
using HarmonyLib;

namespace ReboundGuard
{
    // Observation only: time spent in GameServer.Update (client packets in, per-client position/event/
    // chat writing out). The simulation step timer (avg_update_ms) covers GameScreen.Update only, so
    // with many players most of the per-client network work was invisible in the metrics.
    // Measured with 32 protocol-level clients: GameServer.Update ~31% of the main thread.
    public static class NetUpdateTimer
    {
        internal static bool Installed;
        internal static void Install(Harmony harmony)
        {
            if (!Settings.Diagnostics) return;
            harmony.Patch(AccessTools.Method(typeof(GameServer), "Update", new[] { typeof(float) }),
                prefix: new HarmonyMethod(typeof(NetUpdateTimer), nameof(Before)),
                postfix: new HarmonyMethod(typeof(NetUpdateTimer), nameof(After)));
            Installed = true;
        }
        public static void Before(out long __state)
        {
            NetworkPeak.Begin();
            __state = Stopwatch.GetTimestamp();
        }
        public static void After(long __state)
        {
            if (Barotrauma.GameMain.GameSession == null) { NetworkPeak.End(0); return; }
            double ms = (Stopwatch.GetTimestamp() - __state) * 1000.0 / Stopwatch.Frequency;
            NetworkPeak.End(ms);
            MetricsCsv.ObserveNet(ms);
            CaptureProfiler.Network(ms);
        }
    }
}
