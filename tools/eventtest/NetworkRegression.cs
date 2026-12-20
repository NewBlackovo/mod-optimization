using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;
using Lidgren.Network;

static class NetworkRegression
{
    const BindingFlags All=BindingFlags.Static|BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    static T Blank<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    static void Require(bool ok,string note)
    {
        if(!ok) throw new InvalidOperationException(note);
    }

    private static int callbacks;
    private static void Observe() => callbacks++;

    private delegate void Packet(NetEntityEventManager manager,IWriteMessage output,
        List<NetEntityEvent> events,out List<NetEntityEvent> sent,Client recipient);

    internal static void Run(Assembly mod,Harmony h)
    {
        Type index=mod.GetType("ReboundGuard.RecipientIndex");
        if(index==null) return;
        Type settings=mod.GetType("ReboundGuard.Settings");
        Type live=mod.GetType("ReboundGuard.LiveWriter");
        object Call(Type t,string name,params object[] args)=>t.GetMethod(name,All).Invoke(null,args);
        void Set(string f,bool value)=>settings.GetField(f,All).SetValue(null,value);
        var srv=Blank<GameServer>();
        var server=typeof(GameMain).GetField("Server",All);
        object previous=server.GetValue(null);
        var items=Item.ItemList;
        var original=items.ToArray();
        var peers=new List<Client>();
        try
        {
            Set("LabPositionEarlyOut",false);
            Set("VerifyBatchItemPositions",true);
            Set("VerifyNetworkWrites",true);
            Set("UseSubmarineCells",false);
            var positions=mod.GetType("ReboundGuard.PositionIntervalShortcut");
            Call(positions,"Reset");
            Call(mod.GetType("ReboundGuard.NetworkQueuePatch"),"Install",h);
            Call(positions,"Install",h);
            Call(index,"Install",h);
            Call(live,"Install",h);
            Require((bool)live.GetField("installed",All).GetValue(null),"event planner install");
            Require((bool)index.GetField("installed",All).GetValue(null),"recipient index install");
            var tryWrite=index.GetMethod("TryWrite",All).CreateDelegate<Func<Client,bool>>();
            typeof(GameServer).GetField("connectedClients",All).SetValue(srv,peers);
            var interval=typeof(Item).GetField("<PositionUpdateInterval>k__BackingField",All);
            var delay=typeof(Item).GetField("<DelayPositionUpdatesUntil>k__BackingField",All);
            var id=typeof(Entity).GetField("ID",All);
            var body=typeof(Item).GetField("body",All);
            var times=typeof(Client).GetField("PositionUpdateLastSent",All);
            var pending=typeof(Client).GetField("PendingPositionUpdates",All);
            for(int i=0;i<32;i++)
            {
                var c=Blank<Client>();
                typeof(Client).GetField("inGame",All).SetValue(c,true);
                pending.SetValue(c,new Queue<Entity>());
                times.SetValue(c,new Dictionary<Entity,float>());
                peers.Add(c);
            }
            items.Clear();
            for(int i=0;i<1025;i++)
            {
                var item=Blank<Item>();
                id.SetValue(item,(ushort)(i+1));
                if(i%7!=0) body.SetValue(item,Blank<PhysicsBody>());
                interval.SetValue(item,i%11==0?float.PositiveInfinity:i%5==0?0f:30f);
                delay.SetValue(item,i%13==0?float.MaxValue:-1f);
                items.Add(item);
            }
            Call(index,"Begin",srv);
            try
            {
                var rng=new Random(514);
                int slot=0;
                foreach(var c in peers)
                {
                    var q=(Queue<Entity>)pending.GetValue(c);
                    var stamps=(Dictionary<Entity,float>)times.GetValue(c);
                    float now=(float)NetTime.Now;
                    float[] values=slot++%2==0
                        ? new[]{now-1,now-1,now-100,now+100,float.NaN,float.NegativeInfinity,float.PositiveInfinity}
                        : new[]{now-1,now-100,float.NaN,float.NegativeInfinity};
                    foreach(var item in items)
                    {
                        if(rng.Next(5)>0) stamps[item]=values[rng.Next(values.Length)];
                        if(rng.Next(8)==0) q.Enqueue(item);
                    }
                    var expected=new Queue<Entity>(q);
                    var copy=new Dictionary<Entity,float>(stamps);
                    foreach(var item in items)
                    {
                        if(float.IsPositiveInfinity(item.PositionUpdateInterval)||item.DelayPositionUpdatesUntil>NetTime.Now) continue;
                        copy.TryGetValue(item,out float last);
                        var duration=item.GetPositionUpdateInterval(c);
                        if(last>NetTime.Now) copy.Remove(item);
                        else if(last>NetTime.Now-duration) continue;
                        if(!expected.Contains(item)) expected.Enqueue(item);
                    }
                    Require(tryWrite(c),"unexpected position fallback");
                    Require(q.SequenceEqual(expected,ReferenceEqualityComparer.Instance) && stamps.Count==copy.Count &&
                        copy.All(p=>stamps.TryGetValue(p.Key,out var v) && v.Equals(p.Value)),"position order or timer");
                }
            }
            finally { Call(index,"End"); }
            Require((long)index.GetField("pending",All).GetValue(null)>0,"pending mask not exercised");
            Require(!tryWrite(peers[0]),"stale position pass");
            // Same-count mutation, ID reuse, and a second pass using old hints.
            Call(index,"Begin",srv);
            try
            {
                var c=peers[0];
                var q=(Queue<Entity>)pending.GetValue(c);
                var stamps=(Dictionary<Entity,float>)times.GetValue(c);
                Require(tryWrite(c),"second pass");
                var replacement=Blank<Item>();
                id.SetValue(replacement,items[1].ID);
                body.SetValue(replacement,Blank<PhysicsBody>());
                interval.SetValue(replacement,0f);
                delay.SetValue(replacement,-1f);
                stamps[items[1]]=(float)NetTime.Now;
                items[1]=replacement;
                Require(tryWrite(c) && q.Contains(replacement),"same-count edit and reused ID");
                Require((bool)index.GetField("ready",All).GetValue(null),"index unexpectedly invalid");
                AccessTools.PropertySetter(typeof(Item),"DelayPositionUpdatesUntil").Invoke(replacement,new object[]{float.MaxValue});
                Require(!(bool)index.GetField("ready",All).GetValue(null),"delay setter failed to invalidate");
            }
            finally { Call(index,"End"); }
            Console.WriteLine("recipient index: 32 x 1025 order, stamps, pending, ID reuse, setter and lifetime OK");
            server.SetValue(null,srv);
            var spawner=Blank<EntitySpawner>();
            var manager=Blank<ServerEntityEventManager>();
            var entries=new List<NetEntityEvent>();
            for(int i=0;i<187;i++)
            {
                var e=new ServerEntityEvent(spawner,(ushort)(65500+i),default);
                e.SetData(new EntitySpawner.RemoveEntity(items[i]));
                entries.Add(e);
            }
            var write=AccessTools.Method(typeof(NetEntityEventManager),"Write").CreateDelegate<Packet>();
            var native=new WriteOnlyMessage();
            var opt=new WriteOnlyMessage();
            int cases=0;
            foreach(bool verify in new[]{false,true})
            foreach(bool template in new[]{true,false})
            foreach(int offset in new[]{0,1,7,8,121,127,128,512,999,1000,1001,1010,1011,1012,1023,1024,1030})
            {
                Set("VerifyNetworkWrites",verify);
                Set("TemplateSpawnEvents",template);
                native=new WriteOnlyMessage();
                opt=new WriteOnlyMessage();
                native.WriteBytes(new byte[offset],0,offset);
                opt.WriteBytes(new byte[offset],0,offset);
                live.GetField("installed",All).SetValue(null,false);
                write(manager,native,entries,out var a,peers[0]);
                live.GetField("installed",All).SetValue(null,true);
                write(manager,opt,entries,out var b,peers[0]);
                Require(a.Count>0 && a.SequenceEqual(b,ReferenceEqualityComparer.Instance) &&
                    native.LengthBits==opt.LengthBits && native.Buffer.AsSpan(0,native.LengthBytes)
                    .SequenceEqual(opt.Buffer.AsSpan(0,opt.LengthBytes)),"packet bytes "+offset);
                cases++;
            }
            Require((long)live.GetField("blocked",All).GetValue(null)>0 &&
                !(bool)live.GetField("failed",All).GetValue(null),"overflow not exercised");
            Console.WriteLine($"live writer: {cases} native packet budgets, bytes, sent list and wrap OK");
            Type wheel=mod.GetType("ReboundGuard.PositionWheel");
            Type tape=mod.GetType("ReboundGuard.EventStream");
            var scope=mod.GetType("ReboundGuard.NetworkScope");
            if(scope?.GetMethod("DataOnly",All)!=null)
            {
                string root=Path.Combine(Path.GetTempPath(),"ra-passive-"+Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(root);
                File.WriteAllText(Path.Combine(root,"filelist.xml"),"<contentpackage/>");
                Require((bool)Call(scope,"DataOnly",root),"passive content");
                var scripts=Directory.CreateDirectory(Path.Combine(root,"Content","Nested")).FullName;
                File.WriteAllText(Path.Combine(scripts,"test.Cs"),"");
                Require(!(bool)Call(scope,"DataOnly",root),"embedded source");
                File.Delete(Path.Combine(scripts,"test.Cs"));
                Directory.CreateDirectory(Path.Combine(root,"LuA"));
                Require(!(bool)Call(scope,"DataOnly",root),"script directory");
                Console.WriteLine("content scope: data, nested code, mixed-case Lua directory OK");
            }
            Set("TrustNetworkWriters",true);
            Set("ScheduleItemPositions",true);
            Set("DistanceDeadlineMasks",true);
            Set("TemplateSpawnEvents",true);
            var sample=items[3];
            var ledger=mod.GetType("ReboundGuard.PendingRecipients");
            if(ledger!=null)
            {
                var q=(Queue<Entity>)pending.GetValue(peers[0]);
                q.Clear();
                foreach(var item in items.Take(80)) q.Enqueue(item);
                bool Seed()=>(bool)Call(ledger,"Prepare",peers.ToArray(),32);
                uint Keep(Item item)=>(uint)Call(ledger,"Exclude",item,1u);
                Require(Seed() && Keep(sample)==0,"seed a queued recipient");
                var reused=Blank<Item>();
                id.SetValue(reused,sample.ID);
                Require(Keep(reused)==1,"reused ID must not suppress");
                var removed=q.Dequeue();
                Call(ledger,"Changed",q,removed,false);
                Require(!(bool)Call(ledger,"Matches",0,q) && Seed() && Keep((Item)removed)==1,"dequeue invalidation");
                q.Clear();
                Require(!(bool)Call(ledger,"Matches",0,q),"foreign clear");
                Seed();
                Require(Keep(sample)==1,"foreign rebuild");
                Call(ledger,"Clear");
                Console.WriteLine("pending mask: seed, replacement, dequeue, external clear OK");
                if(index.GetField("directAdds",All)!=null)
                {
                    foreach(var peer in peers)
                    {
                        ((Queue<Entity>)pending.GetValue(peer)).Clear();
                        ((Dictionary<Entity,float>)times.GetValue(peer)).Clear();
                    }
                    foreach(var item in items) interval.SetValue(item,0f);
                    Call(wheel,"Clear");
                    var expected=new Queue<Entity>();
                    expected.Enqueue(items[20]); expected.Enqueue(items[3]);
                    foreach(var it in items)
                        if(it.DelayPositionUpdatesUntil<=NetTime.Now &&
                           !(0>NetTime.Now-it.GetPositionUpdateInterval(peers[0])) &&
                           !expected.Contains(it)) expected.Enqueue(it);
                    Call(index,"Begin",srv);
                    try
                    {
                        foreach(var peer in peers)
                        {
                            var fifo=(Queue<Entity>)pending.GetValue(peer);
                            fifo.Enqueue(items[20]); fifo.Enqueue(items[3]);
                            var ok=tryWrite(peer);
                            if(!ok || !fifo.SequenceEqual(expected,ReferenceEqualityComparer.Instance))
                                throw new InvalidOperationException($"FIFO slot={peers.IndexOf(peer)} active={ok} actual={fifo.Count} expected={expected.Count} first={fifo.Zip(expected).TakeWhile(t=>ReferenceEquals(t.First,t.Second)).Count()} {Call(index,"Report")}");
                            Call(mod.GetType("ReboundGuard.NetworkQueuePatch"),"Finish");
                        }
                    }
                    finally { Call(index,"End"); }
                    Require((long)index.GetField("directAdds",All).GetValue(null)>0,"direct FIFO inactive");
                    Console.WriteLine("ordered direct FIFO: 32 peers x 1025 items, nonempty prefix and exact order OK");
                }
            }
            float stamp=(float)NetTime.Now;
            foreach(var c in peers)
            {
                var map=(Dictionary<Entity,float>)times.GetValue(c);
                map.Clear();
                map[sample]=stamp-45;
            }
            bool Prepare()=> (bool)Call(wheel,"Prepare",peers.ToArray(),32);
            uint Mask(Item x,float dt)=> (uint)Call(wheel,"Eligible",x,dt,1u,2u,4u);
            Require(Prepare() && Mask(sample,30f)==1,"three clock tiers");
            var one=(Dictionary<Entity,float>)times.GetValue(peers[0]);
            Call(wheel,"Commit",one,sample,stamp-1);
            Require(Mask(sample,30f)==0 && Mask(sample,1f)==7,"reschedule and interval change");
            Call(wheel,"Commit",one,sample,stamp-400);
            Require(Mask(sample,30f)==1,"same-key earlier replacement");
            var two=(Dictionary<Entity,float>)times.GetValue(peers[1]);
            two.Remove(sample);
            Require(Prepare() && Mask(sample,30f)==3,"dictionary shrink recovery");
            var alternate=Blank<Item>();
            id.SetValue(alternate,sample.ID);
            Require(Mask(alternate,30f)==7,"ID reuse");
            if(System.Runtime.Intrinsics.Vector256.IsHardwareAccelerated)
            {
                var rng5=new Random(515);
                var xs=(System.Runtime.Intrinsics.Vector256<float>[])index.GetField("xs",All).GetValue(null);
                var ys=(System.Runtime.Intrinsics.Vector256<float>[])index.GetField("ys",All).GetValue(null);
                index.GetField("lanes",All).SetValue(null,4);
                index.GetField("observers",All).SetValue(null,0u);
                var classify=index.GetMethod("Classify",All);
                float[] x=new float[32], y=new float[32];
                for(int t=0;t<256;t++)
                {
                    for(int s=0;s<32;s++)
                    {
                        x[s]=s<3?new[]{1000f,10000f,20000f}[s]:rng5.Next(-21000,21001);
                        y[s]=s<3?0f:rng5.Next(-21000,21001);
                    }
                    for(int l=0;l<4;l++)
                    {
                        xs[l]=System.Runtime.Intrinsics.Vector256.Create(x,8*l);
                        ys[l]=System.Runtime.Intrinsics.Vector256.Create(y,8*l);
                    }
                    object[] args={Microsoft.Xna.Framework.Vector2.Zero,uint.MaxValue,0u,0u,0u};
                    classify.Invoke(null,args);
                    for(int s=0;s<32;s++)
                    {
                        float d=x[s]*x[s]+y[s]*y[s];
                        int tier=d>400000064f?0:d>100000016f?4:d>1000002f?3:2;
                        for(int band=2;band<=4;band++)
                            Require((((uint)args[band]&(1u<<s))!=0)==(band==tier),"SIMD tier boundary");
                    }
                }
                for(int t=0;t<128;t++)
                {
                    float basis=0.25f+rng5.Next(2800)/100f;
                    float[] stamps=new float[32];
                    for(int s=0;s<32;s++)
                    {
                        stamps[s]=stamp-rng5.Next(0,8000)/100f;
                        Call(wheel,"Commit",times.GetValue(peers[s]),sample,stamps[s]);
                    }
                    double horizon=(double)wheel.GetProperty("Through",All).GetValue(null);
                    uint got=(uint)Call(wheel,"Eligible",sample,basis,0xaaaaaaaau,0x44444444u,0x11111111u);
                    for(int s=0;s<32;s++)
                    {
                        float duration=basis*(s%2==1?1:s%4==2?2:10);
                        if(stamps[s]<=horizon-duration) Require((got&(1u<<s))!=0,"vector timestamp exclusion");
                    }
                }
                Console.WriteLine("AVX masks: 8192 observer thresholds and 4096 timestamp exclusions OK");
            }
            var cursor=(long)wheel.GetField("cursor",All).GetValue(null);
            Call(wheel,"Advance",cursor+16383);
            Require(Mask(sample,30f)==7,"wheel horizon");
            Call(wheel,"Clear");
            Console.WriteLine("position wheel: 32 peers, tiers, native writes, rollback, removal, changed interval, reuse and wrap OK");
            var hw=mod.GetType("ReboundGuard.HistoryWriter");
            if(hw?.GetMethod("LiveStart",All)!=null)
            {
                Call(mod.GetType("ReboundGuard.EventSelection"),"Install",h);
                Call(mod.GetType("ReboundGuard.JoinSafety"),"Install",h,true);
                Require((bool)hw.GetField("installed",All).GetValue(null),"live writer route");
                Require(Call(mod.GetType("ReboundGuard.JoinSafety"),"Report").ToString().Contains("capacityGuard=True"),"capacity hook");
                srv.ServerSettings=Blank<ServerSettings>();
                srv.ServerSettings.TickRate=20;
                var runtime=new ServerEntityEventManager(srv);
                var c=peers[0];
                typeof(Client).GetField("EntityEventLastSent",All).SetValue(c,new Dictionary<ushort,double>());
                for(int i=0;i<512;i++)
                {
                    var e=new ServerEntityEvent(spawner,unchecked((ushort)(65400+i)),default);
                    e.SetData(new EntitySpawner.RemoveEntity(items[i]));
                    runtime.Events.Add(e);
                }
                c.LastRecvEntityEventID=65480;
                c.EntityEventLastSent[65481]=NetTime.Now;
                Call(live,"Begin");
                var view=(List<NetEntityEvent>)Call(hw,"SelectForWrite",runtime,c);
                var full=runtime.Events.Skip(82).Cast<NetEntityEvent>().ToList();
                Require(view.Count==1 && (int)Call(hw,"Length",view)==full.Count &&
                    ((IEnumerable<NetEntityEvent>)Call(hw,"ForWarning",view)).SequenceEqual(full),"warning count and records");
                runtime.Events.RemoveAt(82);
                Require(ReferenceEquals(Call(hw,"At",view,0),full[0]),"live snapshot isolation");
                live.GetField("installed",All).SetValue(null,false);
                native=new WriteOnlyMessage();
                write(runtime,native,full,out var a,c);
                live.GetField("installed",All).SetValue(null,true);
                opt=new WriteOnlyMessage();
                write(runtime,opt,view,out var b,c);
                Require(a.Count>1 && a.SequenceEqual(b,ReferenceEqualityComparer.Instance) &&
                    native.LengthBits==opt.LengthBits && native.Buffer.AsSpan(0,native.LengthBytes)
                    .SequenceEqual(opt.Buffer.AsSpan(0,opt.LengthBytes)),"live view bytes and sent order");
                var gap=(List<NetEntityEvent>)Call(hw,"SelectForWrite",runtime,c);
                Require(ReferenceEquals(Call(hw,"At",gap,0),runtime.Events[82]),"gap fallback");
                Console.WriteLine("live window: 512 wrapped events, retry delay, warning, snapshot, gap, packet and order OK");
            }
            int packets=0;
            bool dev3=mod.GetType("ReboundGuard.NetworkHealth")!=null;
            foreach(bool mixed in dev3?new[]{false,true}:new[]{false})
            foreach(bool verify in new[]{true,false})
            foreach(bool ranges in new[]{false,true})
            {
                Set("AssembleEventRanges",ranges);
                Set("VerifyNetworkWrites",verify);
                Call(live,"Begin");
                if(mixed) tape.GetField("removalsOnly",All).SetValue(null,true);
                foreach(int first in new[]{0,1,16,87})
                foreach(int offset in new[]{0,1,5,127,500,986,1000,1011,1021,1024,1030})
                {
                    var window=entries.GetRange(first,entries.Count-first);
                    native=new WriteOnlyMessage();
                    opt=new WriteOnlyMessage();
                    native.WriteBytes(new byte[offset],0,offset);
                    opt.WriteBytes(new byte[offset],0,offset);
                    if(first==1) { native.WriteBoolean(true); opt.WriteBoolean(true); }
                    live.GetField("installed",All).SetValue(null,false);
                    write(manager,native,window,out var a,peers[0]);
                    live.GetField("installed",All).SetValue(null,true);
                    write(manager,opt,window,out var b,peers[1]);
                    Require(a.Count>0 && a.SequenceEqual(b,ReferenceEqualityComparer.Instance) &&
                        native.LengthBits==opt.LengthBits && native.Buffer.AsSpan(0,native.LengthBytes)
                        .SequenceEqual(opt.Buffer.AsSpan(0,opt.LengthBytes)),"stream bytes "+offset+"/"+first);
                    packets++;
                }
            }
            foreach(var f in new[]{"hits","direct","overflows","checkedRecords"})
                Require((long)tape.GetField(f,All).GetValue(null)>0,"stream path "+f);
            Require(!(bool)tape.GetField("failed",All).GetValue(null),"stream fallback");
            Console.WriteLine($"shared stream: {packets} native packets incl starts, budgets, partial byte, wrap and sent order OK");
            if(dev3)
            {
                Require((long)tape.GetField("mixedRemovals",All).GetValue(null)>0,"no mixed removals");
                var other=new Harmony("ra.tests.other");
                var health=mod.GetType("ReboundGuard.NetworkHealth");
                var observe=new HarmonyMethod(typeof(NetworkRegression),nameof(Observe));
                try
                {
                    // Changing only item serialization must not retire removal sharing.
                    other.Patch(AccessTools.Method(typeof(Item),"WriteSpawnData"),prefix:observe);
                    Call(live,"Begin");
                    long before=(long)tape.GetField("records",All).GetValue(null);
                    write(manager,new WriteOnlyMessage(),entries,out var first,peers[0]);
                    Require((long)tape.GetField("records",All).GetValue(null)>before &&
                        (bool)live.GetField("itemConflict",All).GetValue(null),"item patch isolation");
                    string status=(string)Call(health,"Read");
                    Require(status.Contains("ra.tests.other") && status==(string)Call(health,"Read"),"status read changed counters");
                    other.Patch(AccessTools.Method(typeof(EntitySpawner),"ServerEventWrite"),prefix:observe);
                    Call(live,"Begin");
                    before=(long)tape.GetField("records",All).GetValue(null);
                    callbacks=0;
                    write(manager,new WriteOnlyMessage(),entries,out var second,peers[1]);
                    // Native also probes the first event that crosses the packet budget.
                    Require((long)tape.GetField("records",All).GetValue(null)==before &&
                        second.SequenceEqual(first,ReferenceEqualityComparer.Instance) &&
                        callbacks==second.Count+(second.Count<entries.Count?1:0),"serializer patch or callbacks skipped");
                }
                finally { other.UnpatchSelf(); }
                Call(live,"Begin");
                Require((bool)Call(live,"Available"),"late patch removal recovery");
                // Exercise state transitions independently of the real gates.
                var pulseType=mod.GetType("ReboundGuard.FeaturePulse");
                bool on=false, ready=false;
                object pulse=Activator.CreateInstance(pulseType,All,null,new object[]{"test","test",
                    (Func<bool>)(()=>on),(Func<bool>)(()=>ready),null,null},null);
                object Invoke(string name,params object[] args)=>pulseType.GetMethod(name,All).Invoke(pulse,args);
                void State(string state) => Require(((string)Invoke("Describe",false)).Contains(state),state);
                State("配置关闭");
                on=true; State("安装受阻");
                ready=true; State("已安装等待负载");
                Invoke("Attempt"); Invoke("Hit"); Invoke("Capture"); State("实际生效");
                Invoke("Attempt"); Invoke("Capture"); State("部分回退");
                Invoke("Capture"); State("已安装等待负载");
                Invoke("Fail","mismatch 1"); Invoke("Fail","mismatch 2"); State("验证失败停用"); State("mismatch 1");
                Console.WriteLine("dev3 states=6 read-only counters, isolated item hook, native serializer callback count, unpatch OK");
            }
            // Optional offline cost study. Timed calls include the writer's per-update reset,
            // the complete native Write invocation and the native sent list, but no network I/O.
            if(Environment.GetEnvironmentVariable("RA_WIRE_BENCH")=="1")
            {
                var begin=live.GetMethod("Begin",All).CreateDelegate<Action>();
                var rng=new Random(515);
                var msg=new WriteOnlyMessage();
                var results=new List<string>();
                Set("PlanEventLengths",true);
                Set("VerifyNetworkWrites",false);
                foreach(int n in new[]{16,32})
                foreach(int size in new[]{2,8,32,96,128})
                {
                    var window=entries.GetRange(0,size);
                    // The native 1024-byte check can end the packet before the
                    // input list ends. Use the unoptimized writer as the oracle.
                    live.GetField("installed",All).SetValue(null,false);
                    msg.LengthBits=msg.BitPosition=0;
                    write(manager,msg,window,out var nativeList,peers[0]);
                    live.GetField("installed",All).SetValue(null,true);
                    var expected=msg.Buffer.AsSpan(0,msg.LengthBytes).ToArray();
                    Require(nativeList.Count>0 && nativeList.Count<=size,"native benchmark prefix");
                    long before=(long)tape.GetField("direct",All).GetValue(null);
                    for(int block=-8;block<50;block++)
                    {
                        var order="ABC".OrderBy(_=>rng.Next()).ToArray();
                        for(int pass=0;pass<6;pass++)
                        {
                            char mode=order[pass<3?pass:5-pass];
                            Set("ShareEventStream",mode!='A');
                            Set("AssembleEventRanges",mode=='C');
                            if(block<0)
                            {
                                begin();
                                for(int s=0;s<n;s++)
                                {
                                    msg.LengthBits=msg.BitPosition=0;
                                    write(manager,msg,window,out var list,peers[s]);
                                    Require(list.SequenceEqual(nativeList,ReferenceEqualityComparer.Instance) &&
                                        expected.AsSpan().SequenceEqual(msg.Buffer.AsSpan(0,msg.LengthBytes)),$"benchmark parity n={n} size={size} mode={mode} sent={list.Count} peer={s} bytes={msg.LengthBytes} expect={expected.Length}");
                                }
                            }
                            long total=0;
                            const int rounds=4;
                            long allocated=GC.GetAllocatedBytesForCurrentThread();
                            long t=System.Diagnostics.Stopwatch.GetTimestamp();
                            for(int r=0;r<rounds;r++)
                            {
                                begin();
                                for(int s=0;s<n;s++)
                                {
                                    msg.LengthBits=msg.BitPosition=0;
                                    write(manager,msg,window,out var list,peers[s]);
                                    total+=msg.LengthBytes+list.Count;
                                }
                            }
                            long ticks=System.Diagnostics.Stopwatch.GetTimestamp()-t;
                            allocated=GC.GetAllocatedBytesForCurrentThread()-allocated;
                            Require(total==(long)rounds*n*(expected.Length+nativeList.Count),"benchmark size");
                            if(block>=0)
                                results.Add($"wire,{n},{size},{block},{mode},{rounds},{ticks},{System.Diagnostics.Stopwatch.Frequency},{allocated},{expected.Length},{nativeList.Count}");
                        }
                    }
                    Require((long)tape.GetField("direct",All).GetValue(null)>before &&
                        !(bool)tape.GetField("failed",All).GetValue(null),"benchmark path");
                }
                Console.WriteLine("wire,peers,events,block,mode,rounds,ticks,frequency,allocated,packet_bytes,sent");
                foreach(string line in results) Console.WriteLine(line);
            }
        }
        finally
        {
            server.SetValue(null,previous);
            items.Clear(); items.AddRange(original);
            h.UnpatchSelf();
        }
    }
}
