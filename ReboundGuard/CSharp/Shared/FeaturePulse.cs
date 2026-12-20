using System;
using System.Collections.Generic;
using System.Reflection;

namespace ReboundGuard
{
    // Counters survive rg/F7 reads and diagnostic resets. Only the 10 s boundary
    // advances a window. Units belong to each path, never summed across paths.
    internal sealed class FeaturePulse
    {
        private readonly string key, name;
        private readonly Func<bool> configured, installed;
        private readonly Func<string> dependency;
        private readonly Func<(long calls, long hits)> external;
        private long calls, hits, priorCalls, priorHits, windowCalls, windowHits;
        private string blocked, failure, lastReason, liveReason, logged;
        private bool sampled;

        internal FeaturePulse(string id, string label, Func<bool> on, Func<bool> ready,
            Func<string> why = null, Func<(long,long)> counters = null)
        {
            key = "effect_" + id;
            name = label;
            configured = on;
            installed = ready;
            dependency = why;
            external = counters;
        }
        internal void Attempt() => calls++;
        internal void Hit() => hits++;
        internal void Block(string reason) => blocked ??= reason;
        internal void Limit(string reason) => liveReason ??= reason;
        internal void Conflict(PatchSafety.Watch guard) => liveReason ??= guard.DescribeConflict();
        internal void Fail(string reason) => failure ??= reason;
        internal bool Match(MethodBase method, string expected)
        {
            if (method == null) { Block("missing method for " + expected); return false; }
            string actual = SemanticFingerprint.Of(method);
            if (actual == expected) return true;
            Block(method.DeclaringType?.Name + "." + method.Name + " expected=" + expected + " actual=" + actual);
            return false;
        }
        internal void Reset()
        {
            calls = hits = priorCalls = priorHits = windowCalls = windowHits = 0;
            blocked = failure = lastReason = liveReason = logged = null;
            sampled = false;
        }
        private (long calls,long hits) Totals => external == null ? (calls,hits) : external();
        internal string Describe(out bool active)
        {
            var total = Totals;
            bool on = configured(), ready = installed();
            string obstacle = blocked ?? dependency?.Invoke();
            string reason = failure ?? obstacle ?? liveReason ?? lastReason;
            long recentCalls = windowCalls, recentHits = windowHits;
            // Before the first complete window, use the current partial sample.
            if (!sampled) { recentCalls = total.calls; recentHits = total.hits; }
            string state = !on ? "配置关闭" : failure != null ? "验证失败停用" :
                !ready ? "安装受阻" : obstacle != null || recentCalls > recentHits || reason != null ? "部分回退" :
                recentHits > 0 ? "实际生效" : "已安装等待负载";
            active = state == "实际生效";
            return $"[{state}] {name} 开关={(on?1:0)} 安装={(ready?1:0)} " +
                $"窗 {recentHits}/{recentCalls} 回退 {recentCalls-recentHits} " +
                $"累计 {total.hits}/{total.calls} 回退 {total.calls-total.hits}" +
                (on && reason != null ? " · " + reason : "");
        }
        internal void Capture()
        {
            var total = Totals;
            sampled = true;
            windowCalls = total.calls - priorCalls;
            windowHits = total.hits - priorHits;
            priorCalls = total.calls;
            priorHits = total.hits;
            lastReason = liveReason;
            liveReason = null;
            MetricsCsv.Record(key + "_calls", windowCalls);
            MetricsCsv.Record(key + "_hits", windowHits);
            MetricsCsv.Record(key + "_fallback", windowCalls-windowHits);
            MetricsCsv.Record(key + "_installed", installed()?1:0);
            MetricsCsv.Record(key + "_on", configured()?1:0);
            MetricsCsv.Record(key + "_failed", failure!=null?1:0);
            string cause = configured() ? failure ?? blocked ?? dependency?.Invoke() ?? lastReason : null;
            if (cause != null && cause != logged && (blocked!=null || failure!=null || !installed() || Settings.FullDiagnostics))
                Plugin.Log(key + " " + cause);
            logged = cause;
        }
    }

    internal static partial class StatusReport
    {
        private static readonly FeaturePulse[] local = {
            new FeaturePulse("dispatch","物品调度",()=>Settings.ScheduleActiveItems,()=>ItemDispatch.Installed,
                ()=>FeatureGate.Reason("live item dispatch"),()=>(ItemDispatch.Attempts,ItemDispatch.Hits)),
            new FeaturePulse("components","组件类型",()=>Settings.AccelerateItemCreation,()=>ItemCreation.TypesReady,
                ()=>FeatureGate.Reason("component types"),()=>(ItemCreation.ComponentCalls,ItemCreation.ComponentHits)),
            new FeaturePulse("properties","属性初始化",()=>Settings.AccelerateItemCreation,()=>ItemCreation.DefaultsReady,
                ()=>FeatureGate.Reason("item property defaults"),()=>(ItemCreation.DefaultCalls,ItemCreation.DefaultHits)),
            new FeaturePulse("removal","移除队列",()=>Settings.IndexRemovalQueue,()=>RemovalQueue.Installed,
                ()=>FeatureGate.Reason("removal queue"),()=>(RemovalQueue.Attempts,RemovalQueue.Hits)),
            new FeaturePulse("ids","实体编号",()=>Settings.IndexEntityIds,()=>EntityIdPrefix.Installed,
                ()=>FeatureGate.Reason("entity ID prefix"),()=>(EntityIdPrefix.Attempts,EntityIdPrefix.Hits)),
            new FeaturePulse("xml","构造属性",()=>Settings.AccelerateItemCreation && Settings.IndexItemAttributes,()=>ItemXmlLookup.Installed,
                ()=>FeatureGate.Reason("item XML lookup"),()=>(ItemXmlLookup.Attempts,ItemXmlLookup.Hits)),
            new FeaturePulse("frontier","寻路",()=>Settings.IndexPathFrontier,()=>PathFrontier.Installed,
                ()=>FeatureGate.Reason("path frontier"),()=>(PathFrontier.Calls,PathFrontier.Hits)),
            new FeaturePulse("crew","船员查询",()=>Settings.ShareCrewCandidates,()=>CrewCandidates.Installed,
                counters:()=>(CrewCandidates.Calls,CrewCandidates.Hits))
        };
        static partial void NetworkPulses(ref FeaturePulse[] server);
        private static void VisitPulses(Action<FeaturePulse> action)
        {
            foreach(var pulse in local) action(pulse);
            FeaturePulse[] server = null;
            NetworkPulses(ref server);
            if(server!=null) foreach(var pulse in server) action(pulse);
        }
        internal static void CaptureEffects() => VisitPulses(p => p.Capture());
        internal static void ResetEffects() => VisitPulses(p => p.Reset());
        private static void Effects(List<Line> lines)
        {
            lines.Add(new Line("实际生效情况 · 最近完整窗口及本次启动 · 命中/机会",Kind.Header));
            VisitPulses(p => {
                string text = p.Describe(out bool active);
                lines.Add(new Line(text,active ? Kind.Good : Kind.Note));
            });
            lines.Add(new Line($"跨轮清理 · 卸载挂接={RoundRetention.Installed} 已清理={RoundRetention.Releases}" +
                (GameVersions.IsServer ? $" 断线挂接={RoundRetention.ConnectionHook} 断线={RoundRetention.Disconnects}" :
                 " · 服务端命中请在专服使用 rg net"), Kind.Note));
        }
    }
}
