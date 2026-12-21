using System;
using System.Collections.Generic;

namespace ReboundGuard
{
    internal static class NetworkHealth
    {
        internal static readonly FeaturePulse Recipients = new FeaturePulse("recipients","位置索引",
            ()=> Settings.IndexPositionRecipients, ()=> RecipientIndex.Installed && PositionIntervalShortcut.BatchReady,
            ()=> VersionReason() ?? (!Settings.BatchItemPositions ? "BatchItemPositions=off" :
                !Settings.ShortcutPositionIntervals ? "ShortcutPositionIntervals=off" :
                !NetworkQueuePatch.Installed ? "position queue unavailable" :
                !PositionIntervalShortcut.BatchReady ? "ClientWriteIngame batch unavailable" : null));
        internal static readonly FeaturePulse Wheel = new FeaturePulse("wheel","发送时间轮",
            ()=> Settings.ScheduleItemPositions, ()=> PositionWheel.Hooked && RecipientIndex.Installed,
            ()=> VersionReason() ?? (!Settings.IndexPositionRecipients || !RecipientIndex.Installed ?
                "recipient index unavailable" : !PositionWheel.Hooked ? "timestamp setter unavailable" : null));
        internal static readonly FeaturePulse Payload = new FeaturePulse("payload","单条载荷",
            ()=> Settings.TemplateSpawnEvents || Settings.PlanEventLengths, ()=> LiveWriter.Installed,VersionReason);
        internal static readonly FeaturePulse Stream = new FeaturePulse("stream","连续流",
            ()=> Settings.ShareEventStream, ()=> EventStream.Injected && LiveWriter.Installed,
            ()=> VersionReason() ?? (!Settings.TemplateSpawnEvents ? "TemplateSpawnEvents=off" :
                !LiveWriter.Installed ? "single writer unavailable" : !EventStream.Injected ? "iterator unavailable" : null));
        internal static readonly FeaturePulse History = new FeaturePulse("history","历史写入",
            ()=> Settings.StreamHistoryWrites, ()=> HistoryWriter.Installed,
            ()=> VersionReason() ?? (!Settings.LabEventCopy ? "LabEventCopy=off" :
                !Settings.LabHistoryCursor ? "LabHistoryCursor=off" : !HistoryWriter.Installed ? "history cursor or writer unavailable" : null));
        internal static readonly FeaturePulse LiveView = new FeaturePulse("liveview","实时事件窗口",
            ()=> Settings.StreamHistoryWrites && Settings.ShareEventStream, ()=> HistoryWriter.Installed,
            ()=> HistoryWriter.Installed ? null : "history writer unavailable");
        internal static readonly FeaturePulse[] Paths = { Recipients, Wheel, Payload, Stream, History, LiveView };
        private static string VersionReason() => GameVersions.SupportsMethodAudit ?
            null : "requires 1.15.40+ in 1.15 series, actual=" + GameVersions.Current;
        internal static string Read()
        {
            var text = new System.Text.StringBuilder("网络生效情况 · 命中/机会 · " + NetworkScope.Summary);
            foreach (var path in Paths) text.Append('\n').Append(path.Describe(out _));
            return text.ToString();
        }
    }

    internal static partial class StatusReport
    {
        static partial void NetworkPulses(ref FeaturePulse[] server) => server = NetworkHealth.Paths;
    }
}
