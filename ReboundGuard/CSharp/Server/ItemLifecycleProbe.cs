using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection.Emit;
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

    // Current-thread measurements. No object identities, no per-call
    // logging, no gameplay branches. A slow frame can predate any window alarm.
    internal static class ItemLifecycleProbe
    {
        private const int Map=0, World=1, Queue=2, Create=3, Remove=4, Container=5, Outside=3;
        // Existing fields are inclusive. q* are mutually exclusive, including
        // reentrant ProcessAll from inside a callback. Keep the old order.
        private const int Self=9, Dequeue=10, Spawn=11, Destroy=12, Pending=13, Network=14,
            AfterSpawn=15, AfterRemove=16, Event=17, ItemCtor=18, Register=19, CharacterCtor=20,
            ItemLoop=21, ItemToExit=22, Unpaired=23;
        private static readonly string[] names = { "map", "world", "queue", "createIn", "removeIn", "setIn",
            "createOut", "removeOut", "setOut", "qSelf", "qDequeue", "qSpawn", "qRemove", "qPending",
            "qNetwork", "qOnSpawned", "qOnRemoved", "qEventMgr", "qItem", "qRegister", "qCharacter",
            "itemLoop", "itemToExit", "itemUnpaired" };
        private struct ItemRange
        {
            internal bool Active, Ambiguous;
            internal long Start, Bytes, End, EndBytes;
        }
        [ThreadStatic] private static ItemRange range;
        internal static bool LoopObserver { get; private set; }
        private struct Cost { internal long Ticks, Bytes, Calls; }
        private struct Stamp { internal int Key, Parent; internal long Start, Allocated; }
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
        [ThreadStatic] private static int depth, stage;
        [ThreadStatic] private static long stageTicks, stageBytes;
        internal static bool Split { get; private set; }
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
            bool audited=FeatureGate.Audited(methods[0],"S97322BD8CF60C27E11742A5230544BFE6E1327E8E5C00646A5696A25377BE405")
                && !PatchSafety.HasForeignPatch(methods[0]);
            for(int i=0;i<methods.Length;i++)
                harmony.Patch(methods[i],prefix:new HarmonyMethod(typeof(ItemLifecycleProbe),prefixes[i]) { priority=Priority.First },
                    transpiler:i==0 && audited ? new HarmonyMethod(typeof(ItemLifecycleProbe),nameof(TraceQueue)) : null,
                    finalizer:new HarmonyMethod(typeof(ItemLifecycleProbe),nameof(After)));
            bool registration=false, character=false;
            if (Split)
            {
                registration=ObserveCtor(harmony,typeof(Entity),new[]{typeof(Submarine),typeof(ushort)},nameof(BeforeRegister));
                character=ObserveCtor(harmony,typeof(Character),new[]{typeof(CharacterPrefab),typeof(Vector2),typeof(string),
                    typeof(CharacterInfo),typeof(ushort),typeof(bool),typeof(RagdollParams),typeof(bool),typeof(bool)},nameof(BeforeCharacter));
            }
            Plugin.TryInstall("item loop diagnostics",()=>ObserveLoop(harmony));
            Enabled=true;
            Plugin.Log($"ItemLifecycle active format=calls/ms/threadBytes inclusive nested qExclusive={Split} qRegister={registration} qCharacter={character} itemLoop={LoopObserver}");
        }

        // The native, ItemDispatch and LuaCs priority loops all run after
        // pending condition updates. Observe actual boundaries only. A LuaCs
        // partial tick may intentionally omit the spawner entirely.
        private static void ObserveLoop(Harmony harmony)
        {
            var map=AccessTools.DeclaredMethod(typeof(MapEntity),"UpdateAll",new[]{typeof(float),typeof(Camera)});
            var pending=AccessTools.DeclaredMethod(typeof(Item),"UpdatePendingConditionUpdates",new[]{typeof(float)});
            var spawner=AccessTools.DeclaredMethod(typeof(EntitySpawner),"Update",new[]{typeof(bool)});
            if (!FeatureGate.Audited(map,"SCA49053D34DF958DDA04CD7F920C8FC2122CFD5986AA68EC61AE6450BC887BBE") ||
                !FeatureGate.Audited(pending,"SB07E7959C0DDA0926923748708824C1A0737ED436CBADA032C0E2810852F812F") ||
                !FeatureGate.Audited(spawner,"S3C40906BD6228ED07ADD53D366C75F17A20FADF34050736DBDF56194736CCCD9")) return;
            harmony.Patch(pending,postfix:new HarmonyMethod(typeof(ItemLifecycleProbe),nameof(AfterPending)) { priority=Priority.Last });
            harmony.Patch(spawner,prefix:new HarmonyMethod(typeof(ItemLifecycleProbe),nameof(BeforeSpawner)) { priority=Priority.First });
            harmony.Patch(map,prefix:SubsystemProfiler.TimerPrefix(map,typeof(ItemLifecycleProbe),nameof(BeforeMap)),
                finalizer:new HarmonyMethod(typeof(ItemLifecycleProbe),nameof(AfterMap)));
            LoopObserver=true;
        }

        private static void BeforeMap(out ItemRange __state)
        {
            __state=range;
            range=new ItemRange { Active=measuring && Settings.DetailedProfiling && Settings.ProfileItemLifecycle };
        }
        private static void AfterPending()
        {
            if (!range.Active) return;
            if (range.Start!=0) { range.Ambiguous=true; return; }
            range.Bytes=GC.GetAllocatedBytesForCurrentThread();
            range.Start=Stopwatch.GetTimestamp();
        }
        private static void BeforeSpawner(EntitySpawner __instance,bool __0)
        {
            if (!range.Active || !__0 || !ReferenceEquals(__instance,Entity.Spawner)) return;
            if (range.Start==0 || range.End!=0) { range.Ambiguous=true; return; }
            range.End=Stopwatch.GetTimestamp();
            range.EndBytes=GC.GetAllocatedBytesForCurrentThread();
        }
        private static void AfterMap(ItemRange __state,Exception __exception)
        {
            var span=range;
            range=__state;
            if (!span.Active || !measuring) return;
            if (span.Ambiguous || span.Start==0 || __exception!=null) current.Add(Unpaired,0,0);
            else if (span.End!=0) current.Add(ItemLoop,span.End-span.Start,span.EndBytes-span.Bytes);
            else current.Add(ItemToExit,Stopwatch.GetTimestamp()-span.Start,GC.GetAllocatedBytesForCurrentThread()-span.Bytes);
        }

        private static bool ObserveCtor(Harmony harmony,Type type,Type[] args,string prefix)
        {
            var ctor=AccessTools.Constructor(type,args);
            if (PatchSafety.HasForeignPatch(ctor)) return false;
            harmony.Patch(ctor,prefix:new HarmonyMethod(typeof(ItemLifecycleProbe),prefix) { priority=Priority.First },
                finalizer:new HarmonyMethod(typeof(ItemLifecycleProbe),nameof(After)));
            return true;
        }

        // Measure the call sites, not all Action.Invoke or Entity.Remove calls.
        // Keep the original stack, dispatch and branch destinations. If a
        // callback throws, the queue finalizer closes the interrupted stage.
        private static IEnumerable<CodeInstruction> TraceQueue(IEnumerable<CodeInstruction> instructions)
        {
            var source=instructions.ToList();
            var result=new List<CodeInstruction>(source.Count+27);
            int seen=0, count=0;
            Split=false;
            foreach(var op in source)
            {
                int key=0;
                if ((op.opcode==OpCodes.Call || op.opcode==OpCodes.Callvirt) && op.operand is MethodInfo method)
                {
                    key=method.Name switch {
                        "Dequeue"=>Dequeue, "Spawn"=>Spawn, "Remove"=>Destroy, "SendPendingNetworkUpdates"=>Pending,
                        "CreateNetworkEventProjSpecific"=>Network, "OnSpawned"=>AfterSpawn, "Invoke"=>AfterRemove,
                        "EntitySpawned"=>Event, _=>0
                    };
                }
                if (key==0) { result.Add(op); continue; }
                if (op.labels.Count!=0 || op.blocks.Count!=0 || (key!=Network && (seen & (1<<key))!=0)) return source;
                seen|=1<<key;
                count++;
                result.Add(new CodeInstruction(OpCodes.Ldc_I4,key));
                result.Add(CodeInstruction.Call(typeof(ItemLifecycleProbe),nameof(EnterCall)));
                result.Add(op);
                result.Add(CodeInstruction.Call(typeof(ItemLifecycleProbe),nameof(ReturnToQueue)));
            }
            if (count!=9 || seen!=(1<<(Event+1))-(1<<Dequeue)) return source;
            Split=true;
            return result;
        }

        private static void EnterCall(int key)
        {
            if (measuring && depth>0) SwitchStage(key,true);
        }
        private static void ReturnToQueue()
        {
            if (measuring && depth>0) SwitchStage(Self,false);
        }
        private static void SwitchStage(int key,bool count)
        {
            long bytes=GC.GetAllocatedBytesForCurrentThread(), now=Stopwatch.GetTimestamp();
            if (stage!=0) current.Add(stage,now-stageTicks,bytes-stageBytes,0);
            stage=key;
            stageTicks=now;
            stageBytes=bytes;
            if (count) current.Costs[key].Calls++;
        }

        internal static void Begin()
        {
            range=default; stage=depth=0;
            Array.Clear(current.Costs);
            measuring=Settings.DetailedProfiling && Settings.ProfileItemLifecycle;
        }
        internal static void End() { measuring=false; range=default; stage=depth=0; }

        private static void BeforeQueue(out Stamp __state) => Start(Queue,out __state);
        private static void BeforeCreate(out Stamp __state) => Start(Create,out __state);
        private static void BeforeRemove(out Stamp __state) => Start(Remove,out __state);
        private static void BeforeSet(out Stamp __state) => Start(Container,out __state);
        private static void BeforeRegister(out Stamp __state) => Start(Register,out __state);
        private static void BeforeCharacter(out Stamp __state) => Start(CharacterCtor,out __state);
        private static void Start(int key,out Stamp stamp)
        {
            stamp=default;
            if (!measuring) return;
            if (key==Queue) depth++;
            else if (depth==0)
            {
                if (key>=Self) return;
                key+=Outside;
            }
            if (Split && (key==Queue || key==Create || key>=Self))
            {
                stamp.Parent=stage;
                SwitchStage(key==Queue ? Self : key==Create ? ItemCtor : key,true);
            }
            stamp.Key=key;
            // Share the exact boundary with qSelf, even on empty queues.
            stamp.Allocated=Split && key==Queue ? stageBytes : GC.GetAllocatedBytesForCurrentThread();
            stamp.Start=Split && key==Queue ? stageTicks : Stopwatch.GetTimestamp();
        }
        private static void After(Stamp __state)
        {
            if (__state.Start==0) return;
            if (Split && (__state.Key==Queue || __state.Key==Create || __state.Key>=Self))
                SwitchStage(__state.Parent,false);
            if (Split && __state.Key==Queue) current.Add(Queue,stageTicks-__state.Start,stageBytes-__state.Allocated);
            else if (__state.Key<Self) current.Add(__state.Key,Stopwatch.GetTimestamp()-__state.Start,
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
        internal static void Reset() { Enabled=Split=LoopObserver=false; End(); totals.Index=0; }
    }
}
