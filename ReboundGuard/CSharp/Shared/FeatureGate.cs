using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace ReboundGuard
{
    // A gate belongs to one optimization. Defer activation until all its hooks
    // are attached. A later foreign owner permanently retires only this gate.
    internal sealed class FeatureGate
    {
        private static readonly List<FeatureGate> All = new List<FeatureGate>();
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string,string> reasons = new();
        internal static string Reason(string name) => reasons.TryGetValue(name,out var why) ? why : null;
        private readonly string name;
        private readonly PatchSafety.Watch watch;
        private long due;
        private volatile bool enabled;
        private Action disable;
        private FeatureGate(string name, MethodBase[] targets)
        {
            this.name = name;
            watch = new PatchSafety.Watch(targets);
        }

        internal static bool Audited(MethodBase method, string client, string server = null) =>
            GameVersions.Current == new Version(1, 15, 40, 0) && method != null &&
            SemanticFingerprint.Of(method) == (GameVersions.IsServer && server != null ? server : client);

        internal static FeatureGate Prepare(string name, bool audited, params MethodBase[] methods)
        {
            if (!audited) { reasons[name]="version or IL changed"; Plugin.Log(name + ": native (version or IL changed)"); return null; }
            var gate = new FeatureGate(name, methods);
            if (gate.watch.ForeignNow())
            {
                reasons[name]=gate.watch.DescribeConflict();
                Plugin.Log(name + ": native (" + reasons[name] + ")");
                return null;
            }
            return gate;
        }

        internal void Activate(Action<bool> setInstalled)
        {
            disable = () => setInstalled(false);
            All.Add(this);
            reasons.TryRemove(name,out _);
            enabled = true;
            setInstalled(true);
            Plugin.Log(name + ": installed");
        }

        internal bool Allow(bool immediate = false)
        {
            if (!enabled) return false;
            long now = Environment.TickCount64;
            if (!immediate && now < due) return true;
            due = now + 16;
            if (!watch.ForeignNow()) return true;
            Retire(watch.DescribeConflict());
            return false;
        }

        internal void Retire(string reason)
        {
            if (!enabled) return;
            enabled = false;
            reasons[name]=reason;
            disable();
            Plugin.Log(name + ": returning to native (" + reason + ")");
        }

        internal static void Refresh()
        {
            foreach (var gate in All) gate.Allow(true);
        }

        internal static void Reset()
        {
            foreach (var gate in All) { gate.enabled = false; gate.disable(); }
            All.Clear();
            reasons.Clear();
        }
    }
}
