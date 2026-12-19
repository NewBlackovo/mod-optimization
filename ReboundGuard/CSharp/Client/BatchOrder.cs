using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework.Graphics;

namespace ReboundGuard
{
    // Cache a permutation learned from MonoGame itself, never draw commands,
    // textures, vertices or effects. Equal-depth items must follow the exact
    // unstable native sort, even when a different set of objects is submitted.
    internal static class BatchOrder
    {
        internal static bool Installed;
        private static FeatureGate gate;
        private static Type item;
        private static Action clear;

        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.ReuseBatchOrder)) return;
            var graphics = typeof(SpriteBatch).Assembly;
            var batcher = graphics.GetType("Microsoft.Xna.Framework.Graphics.SpriteBatcher", true);
            item = graphics.GetType("Microsoft.Xna.Framework.Graphics.SpriteBatchItem", true);
            var draw = AccessTools.DeclaredMethod(batcher, "DrawBatch");
            var compare = AccessTools.DeclaredMethod(item, "CompareTo");
            gate = FeatureGate.Prepare("sprite batch order",
                FeatureGate.Audited(draw, "S22C97F8201170EB0BA8C91E84CCEB507012F31B5A539CF3FA1AFA1FF70FCAE63") &&
                FeatureGate.Audited(compare, "S029B7E550F02066A40672EEB5C5DB94D2E5C816C4B92ECD0B4EF41ED04859983"),
                draw, compare);
            if (gate == null) return;
            clear = (Action)AccessTools.Method(typeof(Cache<>).MakeGenericType(item), "Reset").CreateDelegate(typeof(Action));
            clear();
            harmony.Patch(draw, transpiler: new HarmonyMethod(typeof(BatchOrder), nameof(Rewrite)) { priority = Priority.Last });
            gate.Activate(value => Installed = value);
        }

        private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var sort = code.SingleOrDefault(op => op.operand is MethodInfo m && m.DeclaringType == typeof(Array) &&
                m.Name == "Sort" && m.IsGenericMethod && m.GetGenericArguments()[0] == item && m.GetParameters().Length == 3);
            if (sort != null) sort.operand = AccessTools.Method(typeof(BatchOrder), nameof(Sort)).MakeGenericMethod(item);
            return code;
        }

        private static void Sort<T>(T[] items, int start, int count) where T : class
        {
            if (!Installed || !Settings.ReuseBatchOrder || start != 0 || count < 128 || count > 16384 ||
                Thread.CurrentThread != GameMain.MainThread || Screen.Selected != GameMain.GameScreen || !gate.Allow())
            {
                Array.Sort(items, start, count);
                return;
            }
            Cache<T>.Submit(items, count);
        }

        private sealed class Plan
        {
            internal float[] Keys = Array.Empty<float>();
            internal int[] Order = Array.Empty<int>();
            internal int Count, Probe;
            internal float Last;
            internal bool Learned;
        }

        // Keep the internal MonoGame type behind a closed generic method.
        private static class Cache<T> where T : class
        {
            private static readonly AccessTools.FieldRef<T, float> Key = AccessTools.FieldRefAccess<T, float>("SortKey");
            private static readonly Plan[] plans = new Plan[16];
            private static readonly Dictionary<T, int> positions = new(ReferenceEqualityComparer.Instance);
            private static T[] scratch = Array.Empty<T>();

            internal static void Submit(T[] items, int n)
            {
                // Compare the last failing key first. Moving batches should
                // cost one probe, not a second full pass on every draw.
                int slot = (int)(unchecked((uint)n * 2654435761u) >> 28);
                var p = plans[slot] ??= new Plan();
                if (p.Count != n)
                {
                    p.Count = n;
                    p.Probe = n - 1;
                    p.Learned = false;
                    p.Last = items[p.Probe] == null ? float.NaN : Key(items[p.Probe]);
                    Array.Sort(items, 0, n);
                    return;
                }
                if (p.Probe >= 0)
                {
                    float key = items[p.Probe] == null ? float.NaN : Key(items[p.Probe]);
                    if (p.Last != key) { p.Last = key; Array.Sort(items, 0, n); return; }
                    if (p.Keys.Length < n) p.Keys = new float[Capacity(n)];
                    for (int j = 0; j < n; j++)
                    {
                        if (items[j] == null) { Array.Sort(items, 0, n); return; }
                        p.Keys[j] = Key(items[j]);
                    }
                    p.Probe = -1;
                    Array.Sort(items, 0, n);
                    return;
                }
                int i = 0;
                while (i < n && items[i] != null && p.Keys[i] == Key(items[i])) i++;
                if (i != n)
                {
                    p.Learned = false;
                    p.Probe = i;
                    p.Last = items[i] == null ? float.NaN : Key(items[i]);
                    Array.Sort(items, 0, n);
                    return;
                }
                if (!p.Learned)
                {
                    // One-off and changing batches never build an index.
                    try
                    {
                        for (i = 0; i < n; i++)
                            if (!positions.TryAdd(items[i], i)) { Array.Sort(items, 0, n); return; }
                        Array.Sort(items, 0, n);
                        if (p.Order.Length < n) p.Order = new int[Capacity(n)];
                        for (i = 0; i < n; i++) p.Order[i] = positions[items[i]];
                        p.Learned = true;
                    }
                    finally { positions.Clear(); }
                    return;
                }
                if (scratch.Length < n) scratch = new T[Capacity(n)];
                for (i = 0; i < n; i++) scratch[i] = items[p.Order[i]];
                Array.Copy(scratch, items, n);
                Array.Clear(scratch, 0, n);
            }

            private static int Capacity(int n) => (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)n);
            internal static void Reset()
            {
                Array.Clear(plans, 0, plans.Length);
                scratch = Array.Empty<T>();
                positions.Clear();
            }
        }

        internal static void Reset() { Installed = false; clear?.Invoke(); clear = null; }
    }
}
