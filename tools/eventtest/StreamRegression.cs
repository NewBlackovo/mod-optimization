using System.Diagnostics;
using System.Reflection;
using Barotrauma.Networking;
using HarmonyLib;
using E = Barotrauma.Networking.ServerEntityEvent;
using Manager = Barotrauma.Networking.ServerEntityEventManager;

static class StreamRegression
{
    private delegate void WritePacket(NetEntityEventManager manager, IWriteMessage output,
        List<NetEntityEvent> selected, out List<NetEntityEvent> written, Client recipient);
    static int attempted, bytes;
    static readonly byte[] Payload = new byte[2048];
    static bool Encode(IWriteMessage __0, NetEntityEvent __1, Client __2)
    {
        attempted++;
        int size=bytes<0 ? __1.ID%43 : bytes;
        if(size>0) Payload[0]=(byte)(__1.ID ^ __2.FirstNewEventID);
        __0.WriteBytes(Payload,0,size);
        return false;
    }

    private static void Foreign() { }
    static void Require(bool ok,string message)
    {
        if (!ok) throw new Exception(message);
    }
    internal static void Run(Assembly mod, Manager manager, Client client)
    {
        var writer=mod.GetType("ReboundGuard.HistoryWriter");
        if (writer==null) return;
        var route=AccessTools.Method(writer,"SelectForWrite").CreateDelegate<Func<Manager,Client,List<NetEntityEvent>>>();
        var normal=AccessTools.Method(typeof(Manager),"GetEventsToSync").CreateDelegate<Func<Manager,Client,List<NetEntityEvent>>>();
        var write=AccessTools.Method(typeof(NetEntityEventManager),"Write").CreateDelegate<WritePacket>();
        var enabled=mod.GetType("ReboundGuard.Settings").GetField("StreamHistoryWrites");
        var events=manager.UniqueEvents;
        client.NeedsMidRoundSync=true;
        client.EntityEventLastSent.Clear();
        client.UnreceivedEntityEventCount=65063;
        client.FirstNewEventID=61234;
        var encoder=new Harmony("ra.tests.payload");
        // Keep the real packet builder. Only the entity-specific bytes are synthetic.
        encoder.Patch(AccessTools.Method(typeof(Manager),"WriteEvent"),
            prefix:new HarmonyMethod(typeof(StreamRegression),nameof(Encode)));
        try
        {
            int cases=0;
            foreach (int length in new[]{-1,0,1,25,127,128,1024,1536})
            foreach (int offset in new[]{0,500,32768,64700,64807,64808,65062})
            {
                client.LastRecvEntityEventID=(ushort)offset;
                bytes=length;
                var reference=normal(manager,client);
                var selected=route(manager,client);
                Require(reference.Count==65063-offset,"baseline length");
                Require(selected.Count==(reference.Count>=256?1:reference.Count),"history view scope");
                var a=new WriteOnlyMessage();
                var b=new WriteOnlyMessage();
                attempted=0;
                write(manager,a,reference,out var expected,client);
                int expectedCount=attempted;
                attempted=0;
                write(manager,b,selected,out var actual,client);
                Require(attempted==expectedCount && expected.Count>0 &&
                    expected.SequenceEqual(actual,ReferenceEqualityComparer.Instance) &&
                    a.LengthBits==b.LengthBits && a.Buffer.AsSpan(0,a.LengthBytes).SequenceEqual(b.Buffer.AsSpan(0,b.LengthBytes)),
                    "serializer changed packet, callback count or sent list");
                cases++;
            }
            client.LastRecvEntityEventID=0;
            bytes=1;
            var before=route(manager,client);
            var old=events[2];
            events[2]=new E((IServerSerializable)old.Entity,old.ID,default);
            var after=route(manager,client);
            write(manager,new WriteOnlyMessage(),before,out var original,client);
            write(manager,new WriteOnlyMessage(),after,out var replaced,client);
            Require(ReferenceEquals(original[2],old) && ReferenceEquals(replaced[2],events[2]),"history snapshot isolation");
            events[2]=old;
            enabled.SetValue(null,false);
            Require(route(manager,client).Count==65063,"stream toggle");
            enabled.SetValue(null,true);
            Console.WriteLine($"stream: {cases} byte, identity and callback comparisons; mutation, opt-out OK");
            // Timings cover selection only. A is the unshortened RC1 copy
            // path in the same assembly. The cold snapshot is separately included.
            foreach (ushort end in new ushort[]{36640,65063})
            {
                enabled.SetValue(null,true);
                client.LastRecvEntityEventID=0;
                client.UnreceivedEntityEventCount=end;
                events[0]=events[0];
                long cold=GC.GetAllocatedBytesForCurrentThread();
                Require(route(manager,client).Count==1,"cold snapshot");
                cold=GC.GetAllocatedBytesForCurrentThread()-cold;
                Console.WriteLine($"stream cold n={end} bytes={cold}");
                const int count=128;
                for (int run=-2;run<8;run++)
                {
                    bool on=run%4==1 || run%4==2;
                    enabled.SetValue(null,on);
                    long alloc=GC.GetAllocatedBytesForCurrentThread(),t=Stopwatch.GetTimestamp();
                    int sum=0;
                    for(int i=0;i<count;i++)
                    {
                        client.LastRecvEntityEventID=(ushort)(i*(end-512)/count);
                        sum+=route(manager,client)[0].ID;
                    }
                    double ms=Stopwatch.GetElapsedTime(t).TotalMilliseconds;
                    alloc=GC.GetAllocatedBytesForCurrentThread()-alloc;
                    if (run>=0) Console.WriteLine(FormattableString.Invariant($"streambench,{end},{run},{(on?1:0)},{count},{ms:F6},{alloc},{sum}"));
                }
            }
            var foreign=new Harmony("ra.tests.external");
            try
            {
                enabled.SetValue(null,true);
                client.LastRecvEntityEventID=0;
                foreign.Patch(AccessTools.Method(typeof(NetEntityEventManager),"Write"),
                    prefix:new HarmonyMethod(typeof(StreamRegression),nameof(Foreign)));
                Require(route(manager,client).Count==65063,"late foreign writer must receive a normal list");
                Console.WriteLine("stream: late foreign writer fallback OK");
            }
            finally { foreign.UnpatchSelf(); }
        }
        finally { encoder.UnpatchSelf(); enabled.SetValue(null,true); client.NeedsMidRoundSync=false; }
    }
}
