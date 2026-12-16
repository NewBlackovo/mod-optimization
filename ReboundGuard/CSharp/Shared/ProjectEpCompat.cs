using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Barotrauma;
using HarmonyLib;

namespace ReboundGuard
{
    // ProjectEP (BarotraumaEP) is a recompiled game executable that runs Hull/Gap water updates in
    // parallel by connected component. It turns that off - silently - while any Harmony patch
    // (from any owner) sits on one of its listed targets (Plugins.ModCompability: shared, hull and
    // gap target arrays, checked at dispatch time).
    //
    // This class only observes: it detects ProjectEP, reports which targets are patched and by
    // whom (so a server owner can see why the water batch stays serial), and checks that Rebound
    // Guard itself never patches one of them. It changes nothing in ProjectEP or in other mods.
    internal static class ProjectEpCompat
    {
        private static Type compat;
        private static (string group, MethodBase[] targets)[] groups;
        private static bool checkedOnce;
        internal static bool Detected => Load();

        private static bool Load()
        {
            if (checkedOnce) return compat != null;
            checkedOnce = true;
            try
            {
                compat = typeof(Hull).Assembly.GetType("Barotrauma.Plugins.ModCompability");
                if (compat == null) return false;
                var list = new List<(string, MethodBase[])>();
                foreach (string name in new[] { "sharedTargets", "hullTargets", "gapTargets" })
                {
                    FieldInfo field = compat.GetField(name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                    if (!(field?.GetValue(null) is MethodBase[] targets) || targets.Length == 0) return true;
                    list.Add((name.Replace("Targets", ""), targets));
                }
                groups = list.ToArray();
            }
            catch (Exception error) { Plugin.Log("ProjectEP compatibility layout unavailable: " + error.GetType().Name + ": " + error.Message); }
            return compat != null;
        }

        private static string Name(MethodBase m) => m.DeclaringType?.Name + "." + m.Name;

        // Patched targets per group: "Gap.UpdateOxygen<-owner1,owner2". Report-time only.
        private static List<string> Blockers(MethodBase[] targets)
        {
            var blockers = new List<string>();
            foreach (MethodBase target in targets)
            {
                if (target == null) { blockers.Add("(missing target)"); continue; }
                Patches info = Harmony.GetPatchInfo(target);
                if (info != null && info.Owners.Count > 0) blockers.Add(Name(target) + "<-" + string.Join(",", info.Owners));
            }
            return blockers;
        }

        // ProjectEP's water batch: hull batch needs hull+shared unpatched, gap batch needs gap+shared.
        internal static (bool? hull, bool? gap, List<string> blockers) State()
        {
            var shared = new List<string>(); var hull = new List<string>(); var gap = new List<string>();
            if (groups == null) return (null, null, new List<string>());
            foreach (var (group, targets) in groups)
            {
                List<string> b = Blockers(targets);
                if (group == "shared") shared.AddRange(b); else if (group == "hull") hull.AddRange(b); else gap.AddRange(b);
            }
            var all = shared.Concat(hull).Concat(gap).Distinct().ToList();
            return (shared.Count == 0 && hull.Count == 0, shared.Count == 0 && gap.Count == 0, all);
        }

        // Rebound Guard must never be the reason ProjectEP falls back. Logged at load.
        internal static void CheckOwnPatches()
        {
            if (!Load()) return;
            if (groups == null)
            {
                Plugin.Log("ProjectEP detected: water-batch compatibility unknown (unsupported target layout)");
                return;
            }
            var own = groups.SelectMany(g => g.targets).Where(t => t != null)
                .Where(t => Harmony.GetPatchInfo(t)?.Owners.Contains(Plugin.HarmonyId) == true).Select(Name).ToList();
            Plugin.Log(own.Count == 0
                ? "ProjectEP detected: Rebound Guard patches none of its " + groups.Sum(g => g.targets.Length) + " water-batch targets"
                : "ProjectEP detected: WARNING Rebound Guard patches water-batch targets: " + string.Join(", ", own));
        }

        private static string summary; private static DateTime summaryUtc;

        // Status window line (Chinese), refreshed at most every 5 s: the check reads Harmony state.
        internal static string Summary()
        {
            if (!Load()) return null;
            if (summary != null && (DateTime.UtcNow - summaryUtc).TotalSeconds < 5) return summary;
            var (hull, gap, blockers) = State();
            summary = hull == null
                ? "检测到 ProjectEP。此版本的水体补丁检查结构无法识别，并行兼容状态未知。"
                : "检测到 ProjectEP。舱室水体并行" + (hull == true ? "未被补丁阻止" : "被补丁阻止") +
                    "，缝隙并行" + (gap == true ? "未被补丁阻止" : "被补丁阻止") +
                    "。是否实际并行还取决于 ProjectEP 的工作量门槛。" +
                    (blockers.Count == 0 ? "" : " 检出的冲突补丁：" + string.Join("、", blockers));
            summaryUtc = DateTime.UtcNow;
            return summary;
        }

        internal static string Report()
        {
            if (!Load()) return "ProjectEP: not detected";
            var (hull, gap, blockers) = State();
            if (hull == null) return "ProjectEP: detected; water_batch_compatibility=unknown; reason=unsupported_target_layout";
            return "ProjectEP: detected; hull_batch_allowed=" + hull + "; gap_batch_allowed=" + gap +
                "; patched_targets=" + (blockers.Count == 0 ? "none" : string.Join("; ", blockers));
        }
    }
}
