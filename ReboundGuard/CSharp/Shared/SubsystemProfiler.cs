using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

namespace ReboundGuard
{
    internal static partial class SubsystemProfiler
    {
        // Coarse entry points only. Every invocation avoids fixed-period alias.
        private sealed class Metric { internal long Ticks, Maximum, Count, StepTicks, WorstStepTicks, Allocated; }
        private struct Stamp { internal long Ticks, Allocated; internal CaptureTree Tree; }
        private static readonly Dictionary<MethodBase,Metric> Metrics = new Dictionary<MethodBase,Metric>();
        [ThreadStatic] private static bool inStep;
        internal static void Install(Harmony harmony)
        {
            if (Settings.TraceCalls && Settings.CaptureProfiler)
                Add(harmony, AccessTools.DeclaredMethod(typeof(GameScreen), "Update", new[] { typeof(double) }));
            foreach (var pair in new[] { Tuple.Create(typeof(Character),"UpdateAll"), Tuple.Create(typeof(Character),"UpdateAnimAll"),
                Tuple.Create(typeof(StatusEffect),"UpdateAll"),Tuple.Create(typeof(MapEntity),"UpdateAll"),Tuple.Create(typeof(Ragdoll),"UpdateAll"),
                Tuple.Create(typeof(Powered),"UpdatePower") })
            {
                MethodInfo method=AccessTools.Method(pair.Item1,pair.Item2);
                Add(harmony,method);
            }
            Type world=AccessTools.TypeByName("FarseerPhysics.Dynamics.World");
            MethodInfo step=world==null?null:AccessTools.Method(world,"Step",new[]{typeof(float)});
            if(step!=null)
            {
                Add(harmony,step);
            }
        }
        internal static void Add(Harmony harmony,MethodBase method)
        {
            if(method==null || Metrics.ContainsKey(method))return;
            Metrics[method]=new Metric();
            harmony.Patch(method,
                prefix: TimerPrefix(method, typeof(SubsystemProfiler), nameof(Before)),
                finalizer: new HarmonyMethod(typeof(SubsystemProfiler), nameof(After)));
        }

        // LuaCs can perform the entire update in a normal-priority prefix. Start
        // both timers before that work. Ordering "before" a specific owner can
        // instead move that owner behind unrelated gameplay patches in HarmonyX.
        internal static HarmonyMethod TimerPrefix(MethodBase target, Type observer, string name)
        {
            var prefix = new HarmonyMethod(observer, name);
            if (target.Name == "UpdateAll" && (target.DeclaringType == typeof(Character) || target.DeclaringType == typeof(MapEntity)))
                prefix.priority = Priority.First;
            return prefix;
        }
        private static void Before(MethodBase __originalMethod, out Stamp __state)
        {
            __state = default;
            if (!Settings.Diagnostics || !Settings.DetailedProfiling) return;
            var tree = CaptureProfiler.Tree;
            if (tree != null && tree.Enter(__originalMethod)) __state.Tree = tree;
            __state.Allocated = GC.GetAllocatedBytesForCurrentThread(); __state.Ticks = Stopwatch.GetTimestamp();
        }
        private static void After(MethodBase __originalMethod,Stamp __state, Exception __exception)
        {
            if(__state.Ticks==0) return;
            long elapsed = Stopwatch.GetTimestamp() - __state.Ticks;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - __state.Allocated;
            if (__state.Tree != null && ReferenceEquals(__state.Tree, CaptureProfiler.Tree))
                __state.Tree.Leave(elapsed, bytes, __exception != null);
            Record(__originalMethod, elapsed, bytes);
        }
        internal static void Record(MethodBase method,long elapsed,long allocated)
        {
            Metric metric=Metrics[method];
            Interlocked.Add(ref metric.Ticks,elapsed); Interlocked.Increment(ref metric.Count);
            Interlocked.Add(ref metric.Allocated,allocated);
            long previous=Interlocked.Read(ref metric.Maximum);
            while(elapsed>previous)
            {
                long observed=Interlocked.CompareExchange(ref metric.Maximum,elapsed,previous);
                if(observed==previous) break;
                previous=observed;
            }
            if(inStep)
            {
                metric.StepTicks+=elapsed;
                ObserveLifecycleMethod(method,elapsed,allocated);
            }
        }
        static partial void ObserveLifecycleMethod(MethodBase method, long elapsed, long allocated);
        static partial void BeginLifecycle();
        static partial void EndLifecycle();
        internal static void BeginStep() { foreach(Metric metric in Metrics.Values) metric.StepTicks=0; inStep=true; BeginLifecycle(); }
        internal static void EndStep() { inStep=false; EndLifecycle(); }
        internal static void CaptureWorstStep() { foreach(Metric metric in Metrics.Values) metric.WorstStepTicks=metric.StepTicks; }
        internal static string WorstStepReport() => "worst step subsystem ms: "+string.Join("; ",Metrics.Select(pair=>pair.Key.DeclaringType.Name+"."+pair.Key.Name+"="+Milliseconds(pair.Value.WorstStepTicks)));
        private static string Milliseconds(long ticks) => (ticks*1000.0/Stopwatch.Frequency).ToString("F3",CultureInfo.InvariantCulture);
        internal static string Report()
        {
            return "subsystem timings (every invocation; nested totals overlap): "+string.Join("; ",Metrics.Select(pair=>
            {
                long count=Interlocked.Exchange(ref pair.Value.Count,0), ticks=Interlocked.Exchange(ref pair.Value.Ticks,0), maximum=Interlocked.Exchange(ref pair.Value.Maximum,0);
                long allocated=Interlocked.Exchange(ref pair.Value.Allocated,0);
                return pair.Key.DeclaringType.Name+"."+pair.Key.Name+" calls="+count+" avg_ms="+(count==0?0:ticks*1000.0/Stopwatch.Frequency/count).ToString("F3",CultureInfo.InvariantCulture)+" max_ms="+Milliseconds(maximum)+" thread_allocated_mb="+(allocated/1048576.0).ToString("F3",CultureInfo.InvariantCulture);
            }));
        }
        internal static void Reset() { inStep=false; Metrics.Clear(); }
    }
}
