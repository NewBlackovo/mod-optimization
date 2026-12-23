using System.Diagnostics;
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;
using Lidgren.Network;

// Invoked only inside the isolated untrusted-package fixture. Both arms
// include index construction, eight dequeues and a later membership probe.
static class FutureQueue
{
    internal static void Run(Type index,Type settings,GameServer server,List<Client> peers,
        Client[] all,Queue<Entity>[] queues,Dictionary<Entity,float>[] clocks,
        Action<GameServer> begin,Action end,Func<Client,bool> write,Action finish)
    {
        var items=Item.ItemList;
        var network=index.Assembly.GetType("ReboundGuard.NetworkQueuePatch");
        var contains=AccessTools.Method(network,"Contains").CreateDelegate<Func<Queue<Entity>,Entity,bool>>();
        var pop=AccessTools.Method(network,"Dequeue").CreateDelegate<Func<Queue<Entity>,Entity>>();
        var live=AccessTools.Field(settings,"LabLiveQueuePass");
        var verify=AccessTools.Field(settings,"VerifyBatchItemPositions");
        object saved=live.GetValue(null), previous=verify.GetValue(null);
        long Count(string field)=>(long)AccessTools.Field(index,field).GetValue(null);
        static void Require(bool ok,string message)
        {
            if(!ok) throw new InvalidOperationException(message);
        }
        bool depthTest=Environment.GetEnvironmentVariable("RA_QUEUE_DEPTH")=="1";
        bool focus=depthTest && Environment.GetEnvironmentVariable("RA_QUEUE_FOCUS")=="1";
        var report=AccessTools.Method(index,"Report").CreateDelegate<Func<string>>();
        void ValidateWindow(int prefix,int expected,int anomalous)
        {
            report();
            var counters=(SortedDictionary<string,double>)AccessTools.Field(index.Assembly.GetType("ReboundGuard.MetricsCsv"),"Counters").GetValue(null);
            string bucket=prefix==0?"empty":prefix<32?"short":prefix<64?"warm":"long";
            foreach(string key in new[]{"empty","short","warm","long"})
            {
                Require(counters["ri_fifo_"+key]==(key==bucket?expected:0),"depth denominator");
                Require(counters["ri_future_"+key]==(key==bucket?anomalous:0),"future subset");
            }
        }
        try
        {
            if(depthTest) report();
            Console.WriteLine("future,n,prefix,recent,block,fast,ticks,hz,bytes,adds,late");
            foreach(int n in focus ? new[]{32} : new[]{16,32})
            foreach(int prefix in focus ? new[]{63} : depthTest ? new[]{0,1,31,32,63,64,512} : new[]{0,64,512})
            foreach(bool ordinary in depthTest ? new[]{true,false} : new[]{false})
            foreach(int recent in focus ? new[]{1} : new[]{0,1})
            {
                if(depthTest) Console.WriteLine($"depth,{n},{prefix},{recent},{(ordinary?0:1)}");
                peers.Clear(); peers.AddRange(all.Take(n));
                var expected=new Entity[n][];
                var drained=new Entity[n,8];
                var found=new bool[n];
                float stamp=recent==0 ? -1000f : (float)NetTime.Now-2;
                // #5 is already pending for some slots. #10 and #1000
                // test other mask words; #7 is inactive, #13 delayed.
                float Last(int i)=>ordinary ? stamp : i==5 || i==7 || i==10 || i==1000 ? float.PositiveInfinity :
                    i==13 ? float.MaxValue : stamp;
                for(int j=0;j<n;j++)
                {
                    var q=new Queue<Entity>();
                    for(int k=0;k<prefix;k++) q.Enqueue(items[j+k]);
                    for(int i=0;i<items.Count;i++)
                    {
                        var item=items[i];
                        if(float.IsPositiveInfinity(item.PositionUpdateInterval) || item.DelayPositionUpdatesUntil>NetTime.Now) continue;
                        float interval=item.GetPositionUpdateInterval(peers[j]);
                        if(Last(i)<=NetTime.Now && Last(i)>NetTime.Now-interval) continue;
                        if(!q.Contains(item)) q.Enqueue(item);
                    }
                    expected[j]=q.ToArray();
                }
                for(int block=-3;block<12;block++)
                for(int pass=0;pass<2;pass++)
                {
                    int fast=(block+pass)&1;
                    live.SetValue(null,fast==1);
                    verify.SetValue(null,block==-3);
                    for(int j=0;j<n;j++)
                    {
                        var q=queues[j]; q.Clear();
                        for(int k=0;k<prefix;k++) q.Enqueue(items[j+k]);
                        clocks[j].Clear();
                        for(int i=0;i<items.Count;i++) clocks[j][items[i]]=Last(i);
                    }
                    long adds=Count("directAdds"),late=Count("late"),bad=Count("bad");
                    long bytes=GC.GetAllocatedBytesForCurrentThread();
                    long start=Stopwatch.GetTimestamp();
                    int rejected=-1;
                    begin(server);
                    try
                    {
                        for(int j=0;j<n;j++)
                        {
                            var q=queues[j];
                            if(!write(peers[j])) { rejected=j; finish(); break; }
                            for(int k=0;k<8;k++) drained[j,k]=pop(q);
                            found[j]=contains(q,items[1000]);
                            finish();
                        }
                    }
                    finally { end(); }
                    long ticks=Stopwatch.GetTimestamp()-start;
                    bytes=GC.GetAllocatedBytesForCurrentThread()-bytes;
                    adds=Count("directAdds")-adds;
                    late=Count("late")-late;
                    Console.WriteLine($"future,{n},{prefix},{recent},{block},{fast},{ticks},{Stopwatch.Frequency},{bytes},{adds},{late}");
                    Require(rejected<0 && late==0 && bad==Count("bad") && !(bool)AccessTools.Field(index,"scheduled").GetValue(null),
                        $"future route failure slot={rejected} late={late}");
                    Require(recent==0 || NetTime.Now-stamp<29,"fixture deadline");
                    Require((adds>0)==(fast==1),"future direct path");
                    for(int j=0;j<n;j++)
                    {
                        for(int k=0;k<8;k++) Require(ReferenceEquals(expected[j][k],drained[j,k]),"future drain");
                        Require(queues[j].SequenceEqual(expected[j].Skip(8),ReferenceEqualityComparer.Instance),"future FIFO");
                        Require(found[j]==expected[j].Skip(8).Contains(items[1000]),"future membership");
                        var times=clocks[j];
                        Require(times.Count==items.Count-(ordinary?0:4),"future removal count");
                        for(int i=0;i<items.Count;i++)
                        {
                            bool has=times.TryGetValue(items[i],out var value);
                            Require(float.IsPositiveInfinity(Last(i)) ? !has : has && value==Last(i),"future timestamp");
                        }
                    }
                }
                if(depthTest) ValidateWindow(prefix,n*30,ordinary?0:n*30);
            }
            if(depthTest) ValidateWindow(0,0,0);
            Console.WriteLine("future queue controls OK");
        }
        finally
        {
            peers.Clear(); peers.AddRange(all);
            live.SetValue(null,saved); verify.SetValue(null,previous);
        }
    }
}
