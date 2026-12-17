using System;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace ReboundGuard
{
    internal static partial class SubsystemProfiler
    {
        static partial void ObserveLifecycleMethod(MethodBase method, long elapsed, long allocated)
        {
            if (ItemLifecycleProbe.Enabled) ItemLifecycleProbe.Coarse(method, elapsed, allocated);
        }
        static partial void BeginLifecycle() { if (ItemLifecycleProbe.Enabled) ItemLifecycleProbe.Begin(); }
        static partial void EndLifecycle() { if (ItemLifecycleProbe.Enabled) ItemLifecycleProbe.End(); }
    }

    public partial class Plugin
    {
        static partial void SaveLifecycleStep(int index, double elapsed, long gcStart)
        {
            if (ItemLifecycleProbe.Enabled) ItemLifecycleProbe.Save(index, elapsed, gcStart);
        }
    }

    // Inclusive current-thread measurements. No object identities, no per-call
    // logging, no gameplay branches. A slow frame can predate any window alarm.
    internal static class ItemLifecycleProbe
    {
        private const int Map=0, World=1, Queue=2, Create=3, Remove=4, Container=5, Outside=3;
        private static readonly string[] names = { "map", "world", "queue", "createIn", "removeIn", "setIn", "createOut", "removeOut", "setOut" };
        private struct Cost { internal long Ticks, Bytes, Calls; }
        private struct Stamp { internal int Key; internal long Start, Allocated; }
        private sealed class Frame
        {
            internal int Index;
            internal double Elapsed;
            internal long Collections;
            internal readonly Cost[] Costs = new Cost[names.Length];
            internal void CopyFrom(Frame source)
            {
                Index=source.Index; Elapsed=source.Elapsed; Collections=source.Collections;
                Array.Copy(source.Costs,Costs,Costs.Length);
            }
            internal void Add(int key, long ticks, long bytes, long calls=1)
            {
                ref Cost c=ref Costs[key];
                c.Calls+=calls; c.Ticks+=ticks; c.Bytes+=bytes;
            }
            internal void Write(string label)
            {
                var line=new StringBuilder("ItemLifecycle ");
                line.Append(label).Append(" step=").Append(Index)
                    .Append(" ms=").Append(Elapsed.ToString("F3",CultureInfo.InvariantCulture))
                    .Append(" gcDelta=").Append(Collections);
                for(int i=0;i<names.Length;i++)
                {
                    ref Cost c=ref Costs[i];
                    line.Append(' ').Append(names[i]).Append('=').Append(c.Calls).Append('/')
                        .Append((1000.0*c.Ticks/Stopwatch.Frequency).ToString("F3",CultureInfo.InvariantCulture))
                        .Append('/').Append(c.Bytes);
                }
                Plugin.Log(line.ToString());
            }
        }

        private static readonly Frame current=new(), totals=new(), worst=new(), peakMap=new(), peakBytes=new(), peakQueue=new();
        private static readonly Frame[] slow={new(),new(),new(),new(),new(),new(),new(),new()};
        private static int slowCount;
        [ThreadStatic] private static bool measuring;
        [ThreadStatic] private static int depth;
        internal static bool Enabled { get; private set; }

        internal static void Install(Harmony harmony)
        {
            if (GameVersions.Current!=new Version(1,15,40,0)) { Plugin.Log("ItemLifecycle inactive version"); return; }
            MethodBase[] methods={
                AccessTools.DeclaredMethod(typeof(EntitySpawner),"ProcessAll",new[]{typeof(bool)}),
                AccessTools.Constructor(typeof(Item),new[]{typeof(Rectangle),typeof(ItemPrefab),typeof(Submarine),typeof(bool),typeof(ushort)}),
                AccessTools.DeclaredMethod(typeof(Item),"Remove",Type.EmptyTypes),
                AccessTools.PropertySetter(typeof(Item),"Container")
            };
            foreach(var method in methods) if (method==null) { Plugin.Log("ItemLifecycle inactive shape"); return; }
            string[] prefixes={nameof(BeforeQueue),nameof(BeforeCreate),nameof(BeforeRemove),nameof(BeforeSet)};
            for(int i=0;i<methods.Length;i++)
                harmony.Patch(methods[i],prefix:new HarmonyMethod(typeof(ItemLifecycleProbe),prefixes[i]) { priority=Priority.First },
                    finalizer:new HarmonyMethod(typeof(ItemLifecycleProbe),nameof(After)));
            Enabled=true;
            Plugin.Log("ItemLifecycle active format=calls/ms/threadBytes inclusive nested");
        }

        internal static void Begin()
        {
            depth=0;
            Array.Clear(current.Costs);
            measuring=true;
        }
        internal static void End() { measuring=false; depth=0; }

        private static void BeforeQueue(out Stamp __state) => Start(Queue,out __state);
        private static void BeforeCreate(out Stamp __state) => Start(Create,out __state);
        private static void BeforeRemove(out Stamp __state) => Start(Remove,out __state);
        private static void BeforeSet(out Stamp __state) => Start(Container,out __state);
        private static void Start(int key,out Stamp stamp)
        {
            stamp=default;
            if (!measuring) return;
            if (key==Queue) depth++;
            else if (depth==0) key+=Outside;
            stamp.Key=key;
            stamp.Allocated=GC.GetAllocatedBytesForCurrentThread();
            stamp.Start=Stopwatch.GetTimestamp();
        }
        private static void After(Stamp __state)
        {
            if (__state.Start==0) return;
            current.Add(__state.Key,Stopwatch.GetTimestamp()-__state.Start,
                GC.GetAllocatedBytesForCurrentThread()-__state.Allocated);
            if (__state.Key==Queue) depth--;
        }

        internal static void Coarse(MethodBase method, long elapsed, long allocated)
        {
            if (!measuring) return;
            if (method.DeclaringType==typeof(MapEntity) && method.Name=="UpdateAll") current.Add(Map,elapsed,allocated);
            else if (method.Name=="Step" && method.DeclaringType?.Name=="World") current.Add(World,elapsed,allocated);
        }

        internal static void Save(int index, double elapsed, long gcStart)
        {
            End();
            if (index==1)
            {
                Array.Clear(totals.Costs);
                totals.Elapsed=0; totals.Collections=0; slowCount=0;
            }
            current.Index=index; current.Elapsed=elapsed; current.Collections=StepHealth.CollectionTotal()-gcStart;
            totals.Index=index; totals.Elapsed+=elapsed; totals.Collections+=current.Collections;
            for(int i=0;i<names.Length;i++)
            {
                ref Cost c=ref current.Costs[i];
                totals.Add(i,c.Ticks,c.Bytes,c.Calls);
            }
            if(index==1 || elapsed>worst.Elapsed) worst.CopyFrom(current);
            if(index==1 || current.Costs[Map].Ticks>peakMap.Costs[Map].Ticks) peakMap.CopyFrom(current);
            if(index==1 || current.Costs[Map].Bytes>peakBytes.Costs[Map].Bytes) peakBytes.CopyFrom(current);
            if(index==1 || current.Costs[Queue].Ticks>peakQueue.Costs[Queue].Ticks) peakQueue.CopyFrom(current);
            if(elapsed>1000.0/60 && slowCount++<slow.Length) slow[slowCount-1].CopyFrom(current);
        }
        internal static void Report()
        {
            if (!Enabled || totals.Index==0) return;
            totals.Write("total slow="+slowCount+" omitted="+Math.Max(0,slowCount-slow.Length));
            worst.Write("worst"); peakMap.Write("peakMap"); peakBytes.Write("peakBytes"); peakQueue.Write("peakQueue");
            for(int i=0;i<Math.Min(slowCount,slow.Length);i++) slow[i].Write("slow");
        }
        internal static void Reset() { Enabled=false; End(); totals.Index=0; }
    }
}
