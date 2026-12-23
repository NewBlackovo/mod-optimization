using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;
using Lidgren.Network;

// Isolated diagnostic only. All hooks and intentional stalls live in the test
// process. A rejected attempt is recorded as such and is never replayed.
internal static class QueueStages
{
    static int inject;
    static double start, filtered, verifying, verified;
    static void Enter(double __2)
    {
        start=__2;
        if(inject==1) Thread.Sleep(20);
    }
    static void Filtered() => filtered=NetTime.Now;
    static void Verify()
    {
        verifying=NetTime.Now;
        if(inject==2) Thread.Sleep(20);
    }
    static void Verified() => verified=NetTime.Now;

    internal static void Attach(Harmony probe,Type index)
    {
        probe.Patch(AccessTools.Method(index,"Filter"),new HarmonyMethod(typeof(QueueStages),nameof(Enter)),
            new HarmonyMethod(typeof(QueueStages),nameof(Filtered)));
        probe.Patch(AccessTools.Method(index,"Verify"),new HarmonyMethod(typeof(QueueStages),nameof(Verify)),
            new HarmonyMethod(typeof(QueueStages),nameof(Verified)));
    }

    internal static bool Initial(int slot,Client client,Queue<Entity> q,Dictionary<Entity,float> stamps,Func<Client,bool> write)
    {
        var prior=q.ToArray();
        var saved=stamps.ToArray();
        start=filtered=verifying=verified=-1;
        long gc=GC.GetTotalPauseDuration().Ticks;
        double before=NetTime.Now;
        bool ok=write(client);
        double stop=NetTime.Now;
        gc=GC.GetTotalPauseDuration().Ticks-gc;
        bool unchanged=!ok && q.SequenceEqual(prior,ReferenceEqualityComparer.Instance) &&
            stamps.Count==saved.Length && saved.All(p=>stamps.TryGetValue(p.Key,out float v) &&
                BitConverter.SingleToInt32Bits(p.Value)==BitConverter.SingleToInt32Bits(v));
        static int Time(double a,double b)=>a<0 || b<0 ? -1 : (int)Math.Round((b-a)*1e6);
        Console.WriteLine($"initial,{slot},{Time(start,filtered)},{Time(filtered,verifying)},{Time(verifying,verified)},{Time(verified,stop)},{Time(before,stop)},{gc/10},{(ok?1:0)},{(ok?-1:unchanged?1:0)}");
        if(!ok && !unchanged) throw new InvalidOperationException("initial fallback changed queue or stamps");
        return ok;
    }

    internal static void Run(Type index,Type settings,GameServer server,List<Client> peers,
        Client[] all,Queue<Entity>[] queues,Dictionary<Entity,float>[] clocks,
        Action<GameServer> begin,Action end,Func<Client,bool> write,Action finish)
    {
        var probe=new Harmony("ra.test.queue.stages");
        var verify=AccessTools.Field(settings,"VerifyBatchItemPositions");
        var live=AccessTools.Field(settings,"LabLiveQueuePass");
        var oldVerify=verify.GetValue(null);
        var oldLive=live.GetValue(null);
        var items=Item.ItemList;
        var stampCopy=new KeyValuePair<Entity,float>[items.Count];
        var prefixCopy=new Entity[64];
        long Count(string key)=>(long)AccessTools.Field(index,key).GetValue(null);
        bool Flag(string key)=>(bool)AccessTools.Field(index,key).GetValue(null);
        static int Us(double dt)=>(int)Math.Round(dt*1e6);
        static void Require(bool b,string reason)
        {
            if(!b) throw new InvalidOperationException(reason);
        }
        Require(!(bool)AccessTools.Field(settings,"VerifyPositionIntervalShortcut").GetValue(null),"extra verification");
        try
        {
            Attach(probe,index);
            bool experimental=Environment.GetEnvironmentVariable("RA_STAGE_LIVE_PASS")=="1";
            live.SetValue(null,experimental);
            if(experimental) Console.WriteLine("stage live FIFO experiment");
            Console.WriteLine("stage,peers,prefix,recent,block,verify,slot,inject,filter_us,gap_us,verify_us,after_us,total_us,gc_us,accepted,late,bad,unchanged");
            foreach(int n in new[]{16,32})
            {
                peers.Clear(); peers.AddRange(all.Take(n));
                foreach(int prefix in new[]{0,64})
                foreach(bool recent in new[]{false,true})
                {
                    // Dense: expired stamps plus a future entry whose removal is
                    // observable. Recent: keep 30s timers cold, let zero timers
                    // use native distance rules. Reject runs crossing a deadline.
                    var expected=new Entity[n][];
                    float stamp=recent ? (float)(NetTime.Now-2) : -1000f;
                    float Last(Item item) => !recent && ReferenceEquals(item,items[5]) ? stamp+10000f : stamp;
                    for(int j=0;j<n;j++)
                    {
                        var order=new Queue<Entity>();
                        for(int k=0;k<prefix;k++) order.Enqueue(items[(j+k)%items.Count]);
                        foreach(var item in items)
                        {
                            if(float.IsPositiveInfinity(item.PositionUpdateInterval) ||
                                item.DelayPositionUpdatesUntil>NetTime.Now) continue;
                            double now=NetTime.Now;
                            float interval=item.GetPositionUpdateInterval(peers[j]);
                            if(Last(item)<=now && Last(item)>now-interval) continue;
                            if(!order.Contains(item)) order.Enqueue(item);
                        }
                        expected[j]=order.ToArray();
                    }
                    for(int block=-1;block<8;block++)
                    for(int pass=0;pass<2;pass++)
                    {
                        bool check=((pass+block)&1)!=0;
                        verify.SetValue(null,check);
                        for(int j=0;j<n;j++)
                        {
                            var q=queues[j]; q.Clear();
                            for(int k=0;k<prefix;k++) q.Enqueue(items[(j+k)%items.Count]);
                            var times=clocks[j]; times.Clear();
                            foreach(var item in items) times[item]=Last(item);
                        }
                        begin(server);
                        try
                        {
                            for(int j=0;j<n;j++)
                            {
                                var q=queues[j];
                                var times=clocks[j];
                                q.CopyTo(prefixCopy,0);
                                ((ICollection<KeyValuePair<Entity,float>>)times).CopyTo(stampCopy,0);
                                long late=Count("late"), bad=Count("bad"), fallback=Count("fallbacks");
                                inject=block==-1 && j==1 ? (check ? 2 : 1) : 0;
                                start=filtered=verifying=verified=-1;
                                long gc=GC.GetTotalPauseDuration().Ticks;
                                double before=NetTime.Now;
                                bool ok=write(peers[j]);
                                double stop=NetTime.Now;
                                gc=GC.GetTotalPauseDuration().Ticks-gc;
                                finish();
                                long dLate=Count("late")-late, dBad=Count("bad")-bad;
                                bool unchanged=q.Count==prefix && times.Count==stampCopy.Length;
                                if(!ok && unchanged)
                                {
                                    int pos=0;
                                    foreach(var entry in q) unchanged &= ReferenceEquals(prefixCopy[pos++],entry);
                                    foreach(var pair in stampCopy)
                                        unchanged &= times.TryGetValue(pair.Key,out var v) &&
                                            BitConverter.SingleToInt32Bits(v)==BitConverter.SingleToInt32Bits(pair.Value);
                                }
                                bool ran=verifying>=0;
                                int gap=ran ? Us(verifying-filtered) : 0;
                                int cost=ran ? Us(verified-verifying) : 0;
                                Console.WriteLine($"stage,{n},{prefix},{(recent?1:0)},{block},{(check?1:0)},{j},{inject},{Us(filtered-start)},{gap},{cost},{Us(stop-(ran?verified:filtered))},{Us(stop-before)},{gc/10},{(ok?1:0)},{dLate},{dBad},{(ok?-1:unchanged?1:0)}");
                                Require(!recent || stop-stamp<29,"fixture crossed deadline");
                                Require(start>=before && filtered>=start && stop>=filtered && !Flag("scheduled") &&
                                    !Flag("stopped") && dBad==0,"invalid stage or route");
                                Require(!ran || check && verified>=verifying && verifying>=filtered,"verify stage order");
                                if(!ok)
                                {
                                    Require(unchanged && dLate==1 && Count("fallbacks")==fallback+1,"unsafe or unknown rejection");
                                    continue;
                                }
                                Require(inject==0 && ran==check && dLate==0 && Count("fallbacks")==fallback,"deadline failure");
                                if(!q.SequenceEqual(expected[j],ReferenceEqualityComparer.Instance))
                                {
                                    int at=q.Zip(expected[j]).TakeWhile(p=>ReferenceEquals(p.First,p.Second)).Count();
                                    int actual=at<q.Count ? q.ElementAt(at).ID : -1;
                                    int wanted=at<expected[j].Length ? expected[j][at].ID : -1;
                                    throw new InvalidOperationException($"stage FIFO slot={j} offset={at} expected={wanted} actual={actual}");
                                }
                                Require(times.Count==stampCopy.Length-(recent?0:1) && times.ContainsKey(items[5])==recent &&
                                    times.All(p=>p.Value==stamp),"stage timestamp mismatch");
                            }
                        }
                        finally { end(); }
                    }
                }
            }
        }
        finally
        {
            inject=0;
            probe.UnpatchSelf();
            peers.Clear(); peers.AddRange(all);
            verify.SetValue(null,oldVerify); live.SetValue(null,oldLive);
        }
    }
}
