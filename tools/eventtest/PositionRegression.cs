using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;
using Lidgren.Network;

// Only in the isolated offline test process. The reference follows
// ClientWriteIngame's original per-item decisions and FIFO membership.
static class PositionRegression
{
    const BindingFlags All=BindingFlags.Static|BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    static T Blank<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    static void Check(bool result,string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }

    internal static void Run(Assembly mod,Harmony h)
    {
        Type type=mod.GetType("ReboundGuard.PositionIntervalShortcut");
        if (type?.GetMethod("TryBatch",All)==null) return;
        Type settings=mod.GetType("ReboundGuard.Settings",true);
        void Set(string f,bool v) => settings.GetField(f,All).SetValue(null,v);
        Set("LabPositionEarlyOut",false);
        Set("LabPositionUnrecorded",false);
        Set("VerifyBatchItemPositions",true);
        type.GetMethod("Reset",All).Invoke(null,null);
        mod.GetType("ReboundGuard.NetworkQueuePatch").GetMethod("Install",All).Invoke(null,new object[]{h});
        type.GetMethod("Install",All).Invoke(null,new object[]{h});
        Check((bool)type.GetField("batchInstalled",All).GetValue(null),"position batch not installed");
        var tryBatch=type.GetMethod("TryBatch",All).CreateDelegate<Func<Client,bool>>();
        var client=Blank<Client>();
        var stamps=typeof(Client).GetField("PositionUpdateLastSent",All);
        var pending=typeof(Client).GetField("PendingPositionUpdates",All);
        var interval=typeof(Item).GetField("<PositionUpdateInterval>k__BackingField",All);
        var delay=typeof(Item).GetField("<DelayPositionUpdatesUntil>k__BackingField",All);
        var body=typeof(Item).GetField("body",All);
        var items=Item.ItemList;
        var prior=items.ToArray();
        var queue=new Queue<Entity>();
        var times=new Dictionary<Entity,float>();
        stamps.SetValue(client,times);
        pending.SetValue(client,queue);
        try
        {
            items.Clear();
            Check(!tryBatch(client),"short list");
            for(int i=0;i<320;i++) items.Add(Blank<Item>());
            Set("BatchItemPositions",false);
            Check(!tryBatch(client),"position disabled");
            Set("BatchItemPositions",true);
            client.NeedsMidRoundSync=true;
            Check(!tryBatch(client),"position while syncing");
            client.NeedsMidRoundSync=false;
            stamps.SetValue(client,new Dictionary<Entity,float>(ReferenceEqualityComparer.Instance));
            Check(!tryBatch(client),"custom comparer");
            stamps.SetValue(client,times);
            var random=new Random(513);
            for (int pass=0;pass<128;pass++)
            {
                times.Clear();
                queue.Clear();
                float now=(float)NetTime.Now;
                var bases=new[]{float.NaN,float.NegativeInfinity,-1,0,30,30,30,float.PositiveInfinity};
                var sent=new[]{float.NaN,float.NegativeInfinity,now-500,now-1,now+100,float.PositiveInfinity};
                foreach(var item in items)
                {
                    body.SetValue(item,random.Next(4)==0 ? null : Blank<PhysicsBody>());
                    interval.SetValue(item,bases[random.Next(bases.Length)]);
                    delay.SetValue(item,random.Next(6)==0 ? now+100 : now-100);
                    if (random.Next(3)!=0) times[item]=sent[random.Next(sent.Length)];
                    if (pass%2==1 && random.Next(3)==0) queue.Enqueue(item);
                }
                var expected=new Queue<Entity>(queue);
                var expectedTimes=new Dictionary<Entity,float>(times);
                foreach(var item in items)
                {
                    if(float.IsPositiveInfinity(item.PositionUpdateInterval) || item.DelayPositionUpdatesUntil>NetTime.Now) continue;
                    float value=item.GetPositionUpdateInterval(client);
                    expectedTimes.TryGetValue(item,out var last);
                    if(last>NetTime.Now) expectedTimes.Remove(item);
                    else if(last>NetTime.Now-value) continue;
                    if(!expected.Contains(item)) expected.Enqueue(item);
                }
                Check(tryBatch(client),"unexpected position fallback "+pass);
                if(!queue.SequenceEqual(expected,ReferenceEqualityComparer.Instance))
                {
                    double end=NetTime.Now;
                    int offset=queue.Zip(expected).TakeWhile(p=>ReferenceEquals(p.First,p.Second)).Count();
                    int Index(Queue<Entity> q)=>q.Count<=offset ? -1 :
                        items.FindIndex(i=>ReferenceEquals(i,q.ElementAt(offset)));
                    throw new InvalidOperationException($"FIFO mismatch {pass} first={offset} expectedItem={Index(expected)} actualItem={Index(queue)} start={now:R} end={end:R}");
                }
                Check(times.Count==expectedTimes.Count && expectedTimes.All(e=>times.TryGetValue(e.Key,out var value)
                    && value.Equals(e.Value)),"timestamp mismatch "+pass);
            }
            Check(!(bool)type.GetField("batchFailed",All).GetValue(null),"batch verification mismatch");
            Console.WriteLine("position batch: 128 x 320 items, FIFO, stamps, verification, 4 fallback controls OK");
        }
        finally
        {
            items.Clear();
            items.AddRange(prior);
            h.UnpatchSelf();
        }
    }
}
