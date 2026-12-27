using System.Diagnostics;
using System.Runtime.CompilerServices;
using A = Baseline.MetricsCsv;
using B = ReboundGuard.MetricsCsv;
using Old = Baseline.QueueMembership<object>;
using New = ReboundGuard.QueueMembership<object>;

static class Program
{
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name="_version")]
    static extern ref int Version(Queue<object> q);
    static int Read(Queue<object> q) => Version(q);
    static void Check(bool ok) { if(!ok) throw new Exception("differential mismatch"); }

    static void QueueTest()
    {
        var rng=new Random(31);
        var map=new New(Read);
        var queues=new[]{new Queue<object>(),new Queue<object>()};
        var keys=Enumerable.Range(0,100).Cast<object>().Append(null).ToArray();
        for(int i=0;i<50000;i++)
        {
            var q=queues[(i/1237)%2];
            var key=keys[rng.Next(keys.Length)];
            if(i%1009==0) q.Clear();
            if(i%311==0) map.Reset();
            switch(rng.Next(5))
            {
                case 0: q.Enqueue(key); break;
                case 1 when q.Count>0: q.Dequeue(); q.Enqueue(key); break;
                case 2 when q.Count>0: var first=q.Peek(); Check(ReferenceEquals(first,map.Dequeue(q))); break;
                default: map.Enqueue(q,key); break;
            }
            Check(map.Contains(q,key)==q.Contains(key));
            Check(map.Contains(q,null)==q.Contains(null));
        }
        var unique=new Queue<object>(Enumerable.Range(0,1024).Select(_=>new object()));
        var tail=unique.Last();
        Check(map.Contains(unique,tail));
        while(unique.Count>0)
        {
            var first=unique.Peek();
            Check(ReferenceEquals(map.Dequeue(unique),first));
            Check(!map.Contains(unique,first) && map.Contains(unique,tail)==(unique.Count>0));
        }
        var bad=new Bad();
        var dirty=new Queue<object>(new object[]{null,bad,new object()});
        try { map.Contains(dirty,bad); throw new Exception("missing fault"); }
        catch(ArithmeticException) { }
        bad.Fail=false;
        Check(map.Contains(dirty,bad) && map.Contains(dirty,dirty.Last()));
    }

    sealed class Bad
    {
        internal bool Fail=true;
        public override int GetHashCode() => Fail ? throw new ArithmeticException() : 0;
    }

    static void MetricsTest()
    {
        double[] edge={double.NaN,double.PositiveInfinity,double.NegativeInfinity,-0d,double.MaxValue,
            double.Epsilon,-123.456789,0.00005,999999999999999d, 1e90};
        for(int i=0;i<4;i++)
        {
            DiagnosticLog.CurrentPath="a.txt"; A.Start();
            DiagnosticLog.CurrentPath="b.txt"; B.Start();
            for(int w=0;w<4;w++)
            {
                A.ObserveStep(5); B.ObserveStep(5);
                if(w==1){A.ObserveNet(3);B.ObserveNet(3);}
                foreach(string key in new[]{"np_a","max","total","z","a","total"})
                { A.Record(key,w+0.123456); B.Record(key,w+0.123456); }
                for(int k=w;k<edge.Length;k++)
                { A.Record("e"+k,edge[k]); B.Record("e"+k,edge[k]); }
                A.EndWindow(10,9); B.EndWindow(10,9);
                Check(A.Totals.Count==B.Totals.Count && A.Totals.All(p=>B.Totals[p.Key].Equals(p.Value)));
                Check(A.LastWindow.Count==B.LastWindow.Count);
                foreach(var p in A.LastWindow)
                    if(!Variable(p.Key)) Check(p.Value.Equals(B.LastWindow[p.Key]));
            }
        }
        var left=File.ReadAllLines(A.CurrentPath);
        var right=File.ReadAllLines(B.CurrentPath);
        Check(left.Length==right.Length && left.Length>0);
        string[] keys=null;
        for(int i=0;i<left.Length;i++)
        {
            if(left[i].StartsWith("utc,")){Check(left[i]==right[i]); keys=left[i].Split(',');continue;}
            var a=left[i].Split(','); var b=right[i].Split(',');
            Check(a.Length==keys.Length && b.Length==keys.Length);
            for(int k=0;k<a.Length;k++) if(!Variable(keys[k])) Check(a[k]==b[k]);
        }
        static bool Variable(string key) => key=="utc" || key.StartsWith("gc_") || key=="working_set_mb" || key=="alloc_mb_per_s";
    }

    static void Pair(string name,int iterations,Action a,Action b)
    {
        for(int block=-4;block<16;block++)
        for(int pass=0;pass<2;pass++)
        {
            int arm=(block+pass)&1;
            if(block==0 && pass==0 && Environment.GetEnvironmentVariable("RA_JIT_WAIT")=="1") Thread.Sleep(500);
            var run=arm==0?a:b;
            long bytes=GC.GetAllocatedBytesForCurrentThread(), start=Stopwatch.GetTimestamp();
            for(int i=0;i<iterations;i++) run();
            long ticks=Stopwatch.GetTimestamp()-start;
            bytes=GC.GetAllocatedBytesForCurrentThread()-bytes;
            Console.WriteLine($"{name},{block},{arm},{iterations},{ticks},{Stopwatch.Frequency},{bytes}");
        }
    }

    static void Main()
    {
        QueueTest();
        Console.WriteLine("case,block,arm,count,ticks,hz,bytes");
        var keys=Enumerable.Range(0,384).Select(i=>"metric_"+i).ToArray();
        void WindowA(){ A.ObserveStep(15);for(int i=0;i<keys.Length;i++) A.Record(keys[i],i%4==0?i/7.0:i);A.EndWindow(10,10); }
        void WindowB(){ B.ObserveStep(15);for(int i=0;i<keys.Length;i++) B.Record(keys[i],i%4==0?i/7.0:i);B.EndWindow(10,10); }
        Pair("panel",40,WindowA,WindowB);
        MetricsTest();
        Pair("csv",30,WindowA,WindowB);
        var items=Enumerable.Range(0,1024).Select(_=>new object()).ToArray();
        foreach(int distinct in new[]{1,1024})
        {
            var q=new Queue<object>(items.Select((_,i)=>items[i%distinct]));
            Pair("build"+distinct,100,()=>Check(new Old(Read).Contains(q,items[0])),
                ()=>Check(new New(Read).Contains(q,items[0])));
        }
        var queue=new Queue<object>(items);
        var old=new Old(Read); var next=new New(Read);
        Pair("coldEdit",30000,()=>old.Enqueue(queue,old.Dequeue(queue)),()=>next.Enqueue(queue,next.Dequeue(queue)));
        var second=new Queue<object>(items);
        Pair("tracked",20000,()=>{Check(old.Contains(queue,items[0]));old.Enqueue(queue,old.Dequeue(queue));},
            ()=>{Check(next.Contains(second,items[0]));next.Enqueue(second,next.Dequeue(second));});
    }
}

// Isolated counters and collections stand in for the game. No network or renderer.
static class RoundRetention { internal static void Detach(object table) {} }
static class Settings { internal static bool SaveDiagnostics=true; }
static class DiagnosticLog { internal static string CurrentPath; }
static class GameVersions { internal const string Role="server", Current="test"; }
static class SettingsOverrides { internal const string Profile="test"; }
static class Plugin { internal const string ModVersion="test"; internal static void Log(string error)=>throw new Exception(error); }
namespace Barotrauma
{
    static class Item { internal static List<int> ItemList=new(); }
    static class Character { internal static List<int> CharacterList=new(); }
    static class Hull { internal static List<int> HullList=new(); }
    static class Gap { internal static List<int> GapList=new(); }
    static class PhysicsBody { internal static List<int> List=new(); }
}
