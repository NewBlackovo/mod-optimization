using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Barotrauma;
using HarmonyLib;

namespace ReboundGuard
{
    // Limb.ActiveWearingItems is `WearingItems.Where(static w => w.IsActive)`: every read allocates a
    // LINQ iterator. Limb.Draw reads it 4 times per limb per draw (hide check via ShouldHideLimb,
    // FirstOrDefault, foreach, Count) plus once per drawn wearable in DrawWearable - even when the
    // list is empty (husks, most monsters). With dozens of characters drawn in several passes per
    // frame this is tens of MB/s of client garbage (measured on a player PC: the map draw allocates
    // ~35 MB/s with 30 husks; this is the largest per-limb source found by the IL scan).
    //
    // Equivalent: only these call sites are redirected to Active(limb), which returns a cached
    // per-limb lazy view with the same semantics as the Where iterator: filtering happens during
    // MoveNext (IsActive read at that moment, like Where), over List<T>.Enumerator (same
    // "collection was modified" exception), started at the first MoveNext (like Where). Enumerators
    // are pooled per view and returned on Dispose, so nested enumerations get distinct instances.
    // The getter is fingerprint-checked; the callers are shape-checked (number of call sites).
    public static class LimbWearablesFastPath
    {
        internal static bool Installed;
        private static MethodInfo getter;
        private static readonly ConditionalWeakTable<List<WearableSprite>, View> views = new ConditionalWeakTable<List<WearableSprite>, View>();
        private static long views_created, enumerations;
        private static PatchSafety.Watch watch;

        internal static void Install(Harmony harmony)
        {
            Reset();
            if (!Settings.Wanted(Settings.PoolLimbWearableViews) || !GameVersions.AllowsShapeValidatedPatches(GameVersions.Current)) return;
            getter = AccessTools.PropertyGetter(typeof(Limb), "ActiveWearingItems");
            var targets = new List<(MethodInfo method, int sites)>
            {
                (AccessTools.GetDeclaredMethods(typeof(Limb)).FirstOrDefault(m => m.Name == "Draw" && m.GetParameters().Length == 4), 4),
                (AccessTools.GetDeclaredMethods(typeof(Limb)).FirstOrDefault(m => m.Name.StartsWith("<Draw>g__ShouldHideLimb")), 1),
                (AccessTools.GetDeclaredMethods(typeof(Limb)).FirstOrDefault(m => m.Name == "DrawWearable"), 1),
            };
            string problem = getter == null ? "ActiveWearingItems not found" :
                !Fingerprints.Matches(getter, Fingerprints.LimbActiveWearingItems) ? "unaudited ActiveWearingItems (" + SemanticFingerprint.Of(getter) + ")" :
                targets.Any(t => t.method == null) ? "Limb draw methods not found" :
                targets.Any(t => PatchSafety.HasForeignPatch(t.method)) ? "other patch on a Limb draw method" :
                PatchSafety.HasForeignPatch(getter) ? "other patch on ActiveWearingItems" : null;
            if (problem != null) { Plugin.Log("limb wearable view pooling not installed: " + problem); return; }
            watch = new PatchSafety.Watch(getter);
            foreach (var (method, _) in targets)
                harmony.Patch(method, transpiler: new HarmonyMethod(typeof(LimbWearablesFastPath), nameof(Transpiler)));
            Installed = true;
            Plugin.Log("limb wearable view pooling installed: Limb.ActiveWearingItems reads in Limb drawing use a pooled lazy view (same filtering and order)");
        }

        // Expected call sites per method (also correct when Harmony re-runs this transpiler because
        // another mod patches the same method later).
        private static int ExpectedSites(MethodBase method) => method.Name == "Draw" ? 4 : 1;
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var code = instructions.ToList();
            int expectedSites = ExpectedSites(__originalMethod);
            int sites = 0;
            foreach (CodeInstruction instruction in code)
            {
                if (!instruction.Calls(getter)) continue;
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(LimbWearablesFastPath), nameof(Active));
                sites++;
            }
            if (sites != expectedSites) throw new InvalidOperationException("Unknown Limb draw IL (ActiveWearingItems reads " + sites + ", expected " + expectedSites + ")");
            return code;
        }

        // Same value as limb.ActiveWearingItems, without allocating per read.
        public static IEnumerable<WearableSprite> Active(Limb limb)
        {
            if (!Settings.PoolLimbWearableViews || watch == null || watch.Foreign()) return limb.ActiveWearingItems;
            List<WearableSprite> list = limb.WearingItems; // readonly field, never null (Where would throw on null)
            if (!views.TryGetValue(list, out View view)) { view = new View(list); views.AddOrUpdate(list, view); views_created++; }
            return view;
        }

        private sealed class View : IEnumerable<WearableSprite>
        {
            private readonly List<WearableSprite> source;
            private readonly Stack<Enumerator> pool = new Stack<Enumerator>(2);
            internal View(List<WearableSprite> source) { this.source = source; }
            public IEnumerator<WearableSprite> GetEnumerator()
            {
                enumerations++;
                Enumerator e = pool.Count > 0 ? pool.Pop() : new Enumerator(this);
                e.Start(source);
                return e;
            }
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
            internal void Return(Enumerator e) { if (pool.Count < 8) pool.Push(e); }
        }

        private sealed class Enumerator : IEnumerator<WearableSprite>
        {
            private readonly View owner;
            private List<WearableSprite> source;
            private List<WearableSprite>.Enumerator inner;
            private int state; // 0 = not started, 1 = running, 2 = done, 3 = disposed/pooled
            internal Enumerator(View owner) { this.owner = owner; }
            internal void Start(List<WearableSprite> list) { source = list; state = 0; Current = null; }
            public WearableSprite Current { get; private set; }
            object IEnumerator.Current => Current;
            public bool MoveNext()
            {
                if (state == 0) { inner = source.GetEnumerator(); state = 1; } // like Where: list enumerator taken on first MoveNext
                if (state != 1) return false;
                while (inner.MoveNext())
                {
                    WearableSprite item = inner.Current;
                    if (item.IsActive) { Current = item; return true; }
                }
                state = 2; Current = null;
                return false;
            }
            public void Reset() => throw new NotSupportedException();
            public void Dispose()
            {
                if (state == 3) return;
                if (state == 1 || state == 2) inner.Dispose();
                state = 3; source = null; Current = null;
                owner.Return(this);
            }
        }

        internal static string Report()
        {
            MetricsCsv.Record("limb_wearable_enumerations", enumerations);
            string text = "limb wearable view pooling: installed=" + Installed + "; enumerations=" + enumerations + "; views=" + views_created;
            enumerations = 0;
            return text;
        }
        internal static void Reset() { Installed = false; enumerations = 0; }
    }
}
