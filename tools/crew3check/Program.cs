// CPU-only checks against the loaded game DLL. Never calls GameMain.Run.
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Barotrauma;
using HarmonyLib;
using Path = System.IO.Path;
#if CLIENT
[assembly:IgnoresAccessChecksTo("Barotrauma")]
#else
[assembly:IgnoresAccessChecksTo("DedicatedServer")]
#endif

static partial class Program
{
    static Assembly mod;
    static Harmony owner;
    static void Main(string[] args)
    {
        AssemblyLoadContext.Default.Resolving += (ctx,name) =>
        {
            foreach (var dir in args.Skip(1))
            {
                var file = Path.GetFullPath(Path.Combine(dir,name.Name + ".dll"));
                if (File.Exists(file)) return ctx.LoadFromAssemblyPath(file);
            }
            return null;
        };
        mod = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(args[0]));
        Test();
    }
    static Type Module(string name) => mod.GetType("ReboundGuard." + name, true);
    static T Stub<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    static void Expect(bool valid, string name) { if (!valid) throw new Exception(name); }
    static void Set(object obj, string field, object value) =>
        (AccessTools.Field(obj.GetType(), field) ?? AccessTools.Field(obj.GetType(), "<"+field+">k__BackingField")
            ?? throw new MissingFieldException(obj.GetType().Name,field)).SetValue(obj,value);
    static bool Ready(string name) => (bool)AccessTools.Field(Module(name), "Installed").GetValue(null);
    static void Switch(string key, bool value) => AccessTools.Field(Module("Settings"), key).SetValue(null,value);
    static void Install(string name)
    {
        AccessTools.Method(Module(name), "Install").Invoke(null,new object[] { owner });
        Expect(Ready(name), name + " not installed");
    }
    static long Field(string name) => (long)AccessTools.Field(Module("PathFrontier"),name).GetValue(null);
    static long Count(string type, string name) => (long)AccessTools.PropertyGetter(Module(type),name).Invoke(null,null);
    static object Call(string type, string method) => AccessTools.Method(Module(type),method).Invoke(null,null);
    static int cases;
    static int Bits(float x) => BitConverter.SingleToInt32Bits(x);
    delegate SteeringPath Find(PathFinder f, PathNode first, PathNode end, Func<PathNode,bool> filter, string tag, float gap, float outside);
    static Find find;
    static void Bind() => find=AccessTools.DeclaredMethod(typeof(PathFinder),"FindPath",
        new[]{typeof(PathNode),typeof(PathNode),typeof(Func<PathNode,bool>),typeof(string),typeof(float),typeof(float)}).CreateDelegate<Find>();

    sealed class Graph
    {
        public PathFinder Finder=Stub<PathFinder>();
        public List<PathNode> Nodes=new();
        public Graph(int count, int width=0, bool addPenalty=true)
        {
            if (width==0) width=count;
            for(int i=0;i<count;i++)
            {
                var w=Stub<WayPoint>();
                Set(w,"ObstructedConnections",new HashSet<WayPoint>());
                var n=Stub<PathNode>();
                Set(n,"Waypoint",w);
                Set(n,"connections",new List<PathNode>());
                n.TempPosition=new Microsoft.Xna.Framework.Vector2(i%width,i/width);
                Nodes.Add(n);
                void Link(int j) { n.connections.Add(Nodes[j]); Nodes[j].connections.Add(n); }
                if(i%width!=0) Link(i-1);
                if(i>=width) Link(i-width);
            }
            Set(Finder,"nodes",Nodes);
            if(addPenalty) Finder.GetNodePenalty=AccessTools.Method(typeof(IndoorsSteeringManager),"GetNodePenalty")
               .CreateDelegate<PathFinder.GetNodePenaltyHandler>(Stub<IndoorsSteeringManager>());
        }
        public SteeringPath Search(int start,int end,float outside=0,float gap=0,Func<PathNode,bool> filter=null) =>
            find(Finder,Nodes[start],Nodes[end],filter,"crew3check",gap,outside);
        public object State(PathNode n) => (n.state,n.Parent,Bits(n.F),Bits(n.G),Bits(n.H));
        public void Check(int start,int end,float outside=0,float gap=0,Func<PathNode,bool> filter=null,
            List<PathNode> calls=null)
        {
            Switch("IndexPathFrontier",false);
            calls?.Clear();
            var a=Search(start,end,outside,gap,filter);
            var trace=calls?.ToArray();
            var expected=Nodes.Select(State).ToArray();
            Switch("IndexPathFrontier",true);
            calls?.Clear();
            var b=Search(start,end,outside,gap,filter);
            Expect(a.Unreachable==b.Unreachable && Bits(a.Cost)==Bits(b.Cost) &&
                a.HasOutdoorsNodes==b.HasOutdoorsNodes && a.Nodes.SequenceEqual(b.Nodes)
                && expected.SequenceEqual(Nodes.Select(State)) && (calls==null || trace.SequenceEqual(calls)),
                "path mismatch, case "+cases);
            cases++;
        }
    }
    static void CrewCounters()
    {
        var sub=Stub<Submarine>();
        Set(sub,"connectedSubs",new HashSet<Submarine>());
        Set(sub,"Info",Stub<SubmarineInfo>());
        var list=Hull.HullList;
        for(int i=0;i<127;i++) list.Add(Stub<Hull>());
        var query=sub.GetHulls(true);
        Expect(Count("CrewCandidates","Calls")==1 && Count("CrewCandidates","Fallbacks")==1,"small fallback");
        var hit=Stub<Hull>();
        hit.Submarine=sub;
        list.Add(hit);
        query=sub.GetHulls(true);
        Expect(query.Count==1 && query[0]==hit && Count("CrewCandidates","Hits")==1,"crew hit");
        Switch("ShareCrewCandidates",false);
        _=sub.GetHulls(true);
        Switch("ShareCrewCandidates",true);
        var pool=Module("CrewCandidates").GetNestedType("Pool`1",BindingFlags.NonPublic).MakeGenericType(typeof(Hull));
        var cache=AccessTools.Field(pool,"Cache").GetValue(null);
        bool Cached() => (bool)AccessTools.Method(cache.GetType(),"TryGetValue").Invoke(cache,new object[]{sub,null});
        Expect(Cached(),"missing candidate cache");
        Call("CrewCandidates","ReleaseRound");
        Expect(!Cached() && Ready("CrewCandidates") && Count("CrewCandidates","Calls")==2,"crew release");
        list.Clear();
    }
    static void Observer() { }
    static IEnumerable<CodeInstruction> InsertNops(IEnumerable<CodeInstruction> instructions)
    {
        foreach(var op in instructions)
        {
            if(op.opcode==System.Reflection.Emit.OpCodes.Stfld &&
                op.operand is FieldInfo f && f.DeclaringType==typeof(PathNode) && f.Name=="state")
                yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Nop);
            yield return op;
        }
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Test()
    {
        owner = new Harmony((string)AccessTools.Field(Module("Plugin"), "HarmonyId").GetRawConstantValue());
        AccessTools.PropertySetter(typeof(GameMain),"MainThread").Invoke(null,new object[] {Thread.CurrentThread});
        GameMain.GameSession=Stub<GameSession>();
#if !CLIENT
        if (Environment.GetEnvironmentVariable("RA_CHECK_ENEMY") == "1")
        {
            if (typeof(EnemyAIController).Assembly.GetName().Version == new Version(1,15,41,0))
            {
                if (Environment.GetEnvironmentVariable("RA_SCAN_MICRO") is string arm)
                {
                    EnemyChecks(arm);
                    return;
                }
                EnemyChecks();
                TagScreenChecks();
            }
            else
            {
                foreach(var name in new[]{"CandidateLocals","ItemTargetRules","ItemTagScreen"})
                {
                    Switch("Lab"+name,true);
                    if(name=="ItemTagScreen") Call(name,"Install");
                    else AccessTools.Method(Module(name),"Install").Invoke(null,new object[]{owner});
                    Expect(!Ready(name),name+" enabled on unknown version");
                    Switch("Lab"+name,false);
                }
                Console.WriteLine("AI filter version rejection passed");
            }
        }
#endif
        Install("CrewCandidates");
        CrewCounters();
        Bind();
        var first=new Graph(384,24);
        var original=first.Search(2,362);
        var expected=first.Nodes.Select(first.State).ToArray();
        Install("PathFrontier");
        Bind();
        var patched=first.Search(2,362);
        Expect(original.Nodes.SequenceEqual(patched.Nodes) && Bits(original.Cost)==Bits(patched.Cost)
            && expected.SequenceEqual(first.Nodes.Select(first.State)) && Field("indexed")==1,"native vs patched");
        var rng=new Random(9413);
        foreach(int count in new[]{12,95,96,224,448,768,1024})
        {
            var g=new Graph(count,16,count%3==0);
            var gap=Stub<Gap>();
            Set(g.Nodes[4].Waypoint,"ConnectedGap",gap);
            for(int j=0;j<96;j++)
            {
                if(j%8==0) g.Nodes.Reverse();
                if(j%9==0) g.Nodes[rng.Next(count)].connections.Add(g.Nodes[rng.Next(count)]);
                if(j%7==0)
                {
                    var node=g.Nodes[rng.Next(count)];
                    foreach(var neighbor in node.connections)
                        if(!node.Waypoint.ObstructedConnections.Add(neighbor.Waypoint))
                            node.Waypoint.ObstructedConnections.Clear();
                }
                Set(gap,"rect",new Microsoft.Xna.Framework.Rectangle(0,0,j%12,j%12));
                g.Check(rng.Next(count),rng.Next(count),j%4*0.5f,j%9);
            }
            g.Check(0,0);
            g.Nodes[0].connections.Clear();
            g.Check(0,count-1);
        }
        var special=new Graph(256);
        var closure=typeof(AIObjectiveGoTo).GetNestedType("<>c",BindingFlags.Public|BindingFlags.NonPublic);
        var predicates=new List<Func<PathNode,bool>>();
        foreach(var method in new[]{"<Act>b__110_14","<Act>b__110_15","<Act>b__110_16"})
        {
            var predicate=AccessTools.Method(closure,method)
                .CreateDelegate<Func<PathNode,bool>>(RuntimeHelpers.GetUninitializedObject(closure));
            predicates.Add(predicate);
            special.Check(0,255,filter:predicate);
            foreach(var node in special.Nodes)
            {
                Set(node.Waypoint,"CurrentHull",Stub<Hull>());
                Set(node.Waypoint,"Submarine",Stub<Submarine>());
            }
            special.Check(0,255,filter:predicate);
            foreach(var node in special.Nodes)
            {
                Set(node.Waypoint,"CurrentHull",null);
                Set(node.Waypoint,"Submarine",null);
            }
        }
        Expect(Field("nativeFilters")==6,"pure predicates");
        var trace=new List<PathNode>();
        long skips=Field("filters");
        special.Check(0,255,filter:n=>{trace.Add(n);return n!=special.Nodes[20];},calls:trace);
        var native=special.Finder.GetNodePenalty;
        special.Finder.GetNodePenalty=(a,b)=> {trace.Add(b); return 0;};
        special.Check(0,255,calls:trace);
        special.Finder.GetNodePenalty+=native;
        special.Check(0,255,calls:trace);
        Expect(Field("filters")==skips+3 && trace.Count>0,"non-native callback gate");
        special.Finder.GetNodePenalty=native;
        special.Nodes[0].connections.AddRange(special.Nodes.Skip(1));
        special.Check(0,255);
        Expect(Field("changes")>0,"wide frontier did not fall back");
        var tie=new Graph(128,2);
        foreach(var n in tie.Nodes) n.TempPosition=default;
        tie.Check(0,127);
        tie.Nodes.Reverse();
        tie.Check(0,127);
        tie.Nodes.Add(tie.Nodes[1]);
        tie.Check(0,127);
        var churn=new Graph(128);
        churn.Check(0,127);
        var span=System.Runtime.InteropServices.CollectionsMarshal.AsSpan(churn.Nodes);
        (span[4],span[17])=(span[17],span[4]);
        long changed=Field("changes");
        churn.Check(0,127);
        Expect(Field("changes")==changed+1,"unversioned reorder");
        churn.Check(0,127);
        churn.Nodes[64].TempPosition=new Microsoft.Xna.Framework.Vector2(float.NaN,float.PositiveInfinity);
        churn.Check(0,127);
        Call("CrewCandidates","ReleaseRound");
        var before=Field("rebuilt");
        first.Check(0,333);
        Expect(Field("rebuilt")==before+1 && Ready("PathFrontier"),"unload + rebuild");
        Expect(Count("PathFrontier","Calls")==Count("PathFrontier","Hits")+Count("PathFrontier","Fallbacks")
            && Count("PathFrontier","Hits")==Field("indexed")-Field("changes"),"counters");
        Console.WriteLine("DLL="+typeof(PathFinder).Assembly.GetName()+" cases="+cases);
        Console.WriteLine(Call("PathFrontier","Report"));
        if(Environment.GetEnvironmentVariable("RA_CREW3_TIMING")=="1") Bench();
        Switch("DetailedProfiling",true);
        Switch("ProfileCharacterUpdates",true);
        AccessTools.Method(Module("CrewTimings"),"Install").Invoke(null,new object[] { owner });
        var metrics=(System.Collections.IDictionary)AccessTools.Field(Module("SubsystemProfiler"),"Metrics").GetValue(null);
        Expect(metrics.Count==17,"timing probes count "+metrics.Count);
        var other=new Harmony("crew3.check.foreign");
        other.Patch(predicates[1].Method,postfix:new HarmonyMethod(typeof(Program),nameof(Observer)));
        long custom=Field("filters");
        first.Check(1,55,filter:predicates[1]);
        Expect(Field("filters")==custom+1 && Ready("PathFrontier"),"foreign predicate isolation");
        other.Patch(AccessTools.Method(typeof(Gap),"CanFitThrough"),postfix:new HarmonyMethod(typeof(Program),nameof(Observer)));
        first.Check(1,55);
        Expect(!Ready("PathFrontier") && Ready("CrewCandidates"),"late patch retirement");
        var target=AccessTools.DeclaredMethod(typeof(PathFinder),"FindPath",new[]{
            typeof(PathNode),typeof(PathNode),typeof(Func<PathNode,bool>),typeof(string),typeof(float),typeof(float)});
        other.UnpatchSelf();
        owner.Unpatch(target,HarmonyPatchType.Transpiler,owner.Id);
        Call("PathFrontier","Reset");
        Install("PathFrontier");
        Bind();
        first.Check(1,55);
        Expect(Count("PathFrontier","Hits")==1,"reinstall before foreign rewrite");
        other.Patch(target,transpiler:new HarmonyMethod(typeof(Program),nameof(InsertNops)){priority=Priority.First});
        Expect(!Ready("PathFrontier") && !PatchProcessor.GetCurrentInstructions(target).Any(op=>op.operand is MethodInfo info &&
            info.DeclaringType==Module("PathFrontier")),"late incompatible transpiler");
        Bind();
        first.Check(1,55);
        Console.WriteLine("PASS native paths, all costs and parents, callbacks, width fallback, round release, 17 probes, late patch and foreign transpiler");
    }

    static void Bench()
    {
        foreach(var (n,width,end,iters) in new[]{(96,96,1,1000),(96,96,95,180),(256,16,255,50),(512,32,511,20),(1024,1024,1023,6),(2048,64,2047,3)})
        {
            var g=new Graph(n,width);
            g.Check(0,end);
            var data=new List<(bool on,double us,double bytes)>();
            for(int i=0;i<24;i++)
            {
                bool on="ABBA"[i%4]=='B';
                Switch("IndexPathFrontier",on);
                for(int j=0;j<2;j++) g.Search(0,end);
                long begin=GC.GetAllocatedBytesForCurrentThread(), start=Stopwatch.GetTimestamp();
                for(int j=0;j<iters;j++) g.Search(0,end);
                double us=Stopwatch.GetElapsedTime(start).TotalMicroseconds/iters;
                double bytes=(GC.GetAllocatedBytesForCurrentThread()-begin)/(double)iters;
                if(i>=4) data.Add((on,us,bytes));
            }
            double Mid(IEnumerable<double> items) => items.OrderBy(n=>n).Skip(4).Take(2).Average();
            foreach(bool on in new[]{false,true})
            {
                var row=data.Where(d=>d.on==on).ToArray();
                Console.WriteLine(FormattableString.Invariant($"nodes={n} width={width} end={end} n={iters} on={on} median_us={Mid(row.Select(v=>v.us)):F2} bytes={Mid(row.Select(v=>v.bytes)):F0} raw_us=")+
                    string.Join(",",row.Select(v=>v.us.ToString("F2",System.Globalization.CultureInfo.InvariantCulture))));
            }
        }
        Console.WriteLine(Call("PathFrontier","Report"));
    }
}
namespace System.Runtime.CompilerServices
{
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple=true)]
    internal sealed class IgnoresAccessChecksToAttribute(string name):Attribute { public string AssemblyName {get;}=name; }
}
