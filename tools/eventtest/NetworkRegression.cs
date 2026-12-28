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

    // Use a real package scan in addition to the isolated stream-mode tests.
    private static ContentPackage scripted;
    private static bool MixedPackages(ref IEnumerable<ContentPackage> __result)
    {
        __result=new[]{scripted};
        return false;
    }

    private static bool paused;
    private static void DelayWheelBuild() { paused=true; Thread.Sleep(65); }
    private static void DelayCommit() { paused=true; Thread.Sleep(25); }
    private static int callbacks;
    private static void Observe() => callbacks++;

    private delegate void Packet(NetEntityEventManager manager,IWriteMessage output,
        List<NetEntityEvent> events,out List<NetEntityEvent> sent,Client recipient);

    // Exercise the native item serializer without a graphical game or network.
    private static void CheckSpawns(Assembly mod,ServerEntityEventManager manager,EntitySpawner spawner,Client[] peers)
    {
        var live=mod.GetType("ReboundGuard.LiveWriter");
        var tape=mod.GetType("ReboundGuard.EventStream");
        var installed=live.GetField("installed",All);
        var write=AccessTools.Method(typeof(NetEntityEventManager),"Write").CreateDelegate<Packet>();
        long Field(Type type,string key)=>(long)type.GetField(key,All).GetValue(null);
        void Set(object target,string key,object value)=>AccessTools.Field(target.GetType(),key).SetValue(target,value);
        var prefab=Blank<ItemPrefab>();
        Set(prefab,"Identifier",new Identifier("ra_spawn_probe"));
        Set(prefab,"<OriginalName>k__BackingField","RA test");
        Set(prefab,"name",(LocalizedString)"RA test");
        Set(prefab,"<Description>k__BackingField",(LocalizedString)"Test only");
        Set(prefab,"tags",System.Collections.Immutable.ImmutableHashSet<Identifier>.Empty);
        var body=Blank<PhysicsBody>();
        var farseer=typeof(PhysicsBody).GetField("<FarseerBody>k__BackingField",All);
        var actual=RuntimeHelpers.GetUninitializedObject(farseer.FieldType);
        farseer.SetValue(body,actual);
        var item=Blank<Item>();
        Set(item,"ID",(ushort)1234);
        Set(item,"Prefab",prefab);
        Set(item,"body",body);
        Set(item,"componentsByType",Activator.CreateInstance(typeof(Item).GetField("componentsByType",All).FieldType));
        var tags=new HashSet<Identifier>();
        Set(item,"tags",tags);
        var ev=new ServerEntityEvent(spawner,65535,default);
        ev.SetData(new EntitySpawner.SpawnEntity(item));
        var events=new List<NetEntityEvent>{ev};
        var sweep=actual.GetType().GetField("_sweep",All);
        var transform=actual.GetType().GetField("_xf",All);
        var before=Field(live,"fieldUpdates");
        var blocks=Field(tape,"records");
        int samples=0;
        void Compare()
        {
            var expected=new WriteOnlyMessage();
            var output=new WriteOnlyMessage();
            expected.WriteBoolean(true);
            output.WriteBoolean(true);
            installed.SetValue(null,false);
            write(manager,expected,events,out var a,peers[0]);
            installed.SetValue(null,true);
            write(manager,output,events,out var b,peers[1]);
            Require(a.Count==events.Count && a.SequenceEqual(b,ReferenceEqualityComparer.Instance) &&
                expected.LengthBits==output.LengthBits && expected.Buffer.AsSpan(0,expected.LengthBytes)
                .SequenceEqual(output.Buffer.AsSpan(0,output.LengthBytes)),"spawn data sample "+samples);
            samples++;
        }
        live.GetMethod("Begin",All).Invoke(null,null);
        Compare(); Compare(); Compare();
        var removal=new ServerEntityEvent(spawner,0,default);
        removal.SetData(new EntitySpawner.RemoveEntity(item));
        events.Add(removal);
        foreach(float angle in new[]{0.1f,0.5f,-1.375f,8.0f})
        {
            object pose=transform.GetValue(actual);
            Set(pose,"p",new Microsoft.Xna.Framework.Vector2(2*angle,-3*angle));
            transform.SetValue(actual,pose);
            object state=sweep.GetValue(actual);
            Set(state,"A",angle);
            sweep.SetValue(actual,state);
            Compare(); Compare();
        }
        Set(item,"allowStealing",true);
        Compare();
        tags.Add(new Identifier("changed"));
        Compare();
        tags.Clear();
        Compare();
        var observer=new Harmony("ra.tests.spawn");
        try
        {
            observer.Patch(AccessTools.Method(typeof(Item),"WriteSpawnData"),
                prefix:new HarmonyMethod(typeof(NetworkRegression),nameof(Observe)));
            live.GetMethod("Begin",All).Invoke(null,null);
            callbacks=0;
            Compare();
            Require(callbacks==2,"native and optimized spawn callbacks");
        }
        finally { observer.UnpatchSelf(); }
        live.GetMethod("Begin",All).Invoke(null,null);
        Compare();
        Require(Field(live,"fieldUpdates")>=before+4 && Field(tape,"records")>blocks &&
            Field(live,"mismatch")==0 && Field(tape,"mismatches")==0,"spawn stream or transform reuse");
        // A prefab's first native sample may already be the event that cannot
        // fit after earlier segments. Test budget and content independently.
        if(mod.GetType("ReboundGuard.TransferRead")!=null)
        {
            var encode=live.GetMethod("Encode",All);
            var reference=new WriteOnlyMessage();
            spawner.ServerEventWrite(reference,peers[1],(EntitySpawner.SpawnOrRemove)ev.Data);
            mod.GetType("ReboundGuard.Settings").GetField("PlanEventLengths",All).SetValue(null,true);
            foreach(int count in new[]{0,1})
            foreach(int extra in new[]{-1,0,1})
            {
                live.GetMethod("Clear",All).Invoke(null,null);
                var output=new WriteOnlyMessage();
                var block=new WriteOnlyMessage();
                output.WriteBytes(new byte[128],0,128);
                int n=1024-128-reference.LengthBytes+extra;
                block.WriteBytes(new byte[n],0,n);
                long errors=Field(live,"mismatch"), limits=Field(live,"blocked"), learned=Field(live,"nativeExamples");
                var payload=(WriteOnlyMessage)encode.Invoke(null,new object[]{manager,ev,peers[1],count,output,block});
                Require(payload!=null && payload.LengthBits==reference.LengthBits &&
                    payload.Buffer.AsSpan(0,payload.LengthBytes).SequenceEqual(reference.Buffer.AsSpan(0,reference.LengthBytes)) &&
                    Field(live,"nativeExamples")==learned+1,"cold sample payload");
                Require(Field(live,"mismatch")==errors && !(bool)live.GetField("failed",All).GetValue(null) &&
                    Field(live,"blocked")==limits+(count>0 && extra>0 ? 1 : 0),
                    "cold sample budget count="+count+" extra="+extra+" mismatch="+Field(live,"mismatch"));
            }
            Console.WriteLine("cold spawn: 6 native comparisons, 1023/1024/1025, first and later events OK");
        }
        Console.WriteLine($"spawn serializer: {samples} packet pairs, warm-up, transform, flags, tags, wrapped removal, observer and unpatch OK");
    }

    internal static void Run(Assembly mod,Harmony h)
    {
        Type index=mod.GetType("ReboundGuard.RecipientIndex");
        if(index==null) return;
        Type settings=mod.GetType("ReboundGuard.Settings");
        Type live=mod.GetType("ReboundGuard.LiveWriter");
        bool dev4=mod.GetType("ReboundGuard.NetworkShapes")!=null;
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
            // Keep strict failures. Report the actual route on a slow host,
            // distinguishing the pre-commit time guard from an invalid mask.
            string Failure(string phase)
            {
                object Read(string name) => index.GetField(name,All)?.GetValue(null) ?? "n/a";
                return $"{phase}: late={Read("late")} bad={Read("bad")} fallbacks={Read("fallbacks")} " +
                    $"scheduled={Read("scheduled")} stopped={Read("stopped")} served={Read("clientsServed")}";
            }
            typeof(GameServer).GetField("connectedClients",All).SetValue(srv,peers);
            var interval=typeof(Item).GetField("<PositionUpdateInterval>k__BackingField",All);
            var delay=typeof(Item).GetField("<DelayPositionUpdatesUntil>k__BackingField",All);
            var id=typeof(Entity).GetField("ID",All);
            var body=typeof(Item).GetField("body",All);
            var times=typeof(Client).GetField("PositionUpdateLastSent",All);
            var pending=typeof(Client).GetField("PendingPositionUpdates",All);
            // Extra diagnostic only, never the default suite or a timing run.
            // A fallback is not a successful comparison. After an observed
            // deadline, prove no edit and demand a completed comparison too.
            bool recheck=Environment.GetEnvironmentVariable("RA_RECHECK_LATE")=="1";
            if(recheck)
            {
                Require(Environment.GetEnvironmentVariable("RA_LIVE_BENCH")!="1" &&
                    Environment.GetEnvironmentVariable("RA_TURNOVER")!="1","rechecks cannot be benchmarked");
                Console.WriteLine("DIAGNOSTIC position deadline rechecks enabled");
            }
            bool CheckWrite(Client client)
            {
                if(!recheck) return tryWrite(client);
                var fifo=(Queue<Entity>)pending.GetValue(client);
                var stamps=(Dictionary<Entity,float>)times.GetValue(client);
                var beforeQueue=fifo.ToArray();
                var beforeTimes=stamps.ToArray();
                long Count(string name)=>(long)index.GetField(name,All).GetValue(null);
                for(int attempt=0;;attempt++)
                {
                    long late=Count("late"), failures=Count("fallbacks"), bad=Count("bad");
                    if(tryWrite(client)) return true;
                    Require(fifo.SequenceEqual(beforeQueue,ReferenceEqualityComparer.Instance) &&
                        stamps.Count==beforeTimes.Length &&
                        stamps.Zip(beforeTimes).All(pair=>ReferenceEquals(pair.First.Key,pair.Second.Key) &&
                            BitConverter.SingleToInt32Bits(pair.First.Value)==BitConverter.SingleToInt32Bits(pair.Second.Value)),
                        "queue or timestamp changed during fallback");
                    if(Count("late")!=late+1 || Count("fallbacks")!=failures+1 || Count("bad")!=bad ||
                        (bool)index.GetField("stopped",All).GetValue(null)) return false;
                    bool scheduled=(bool)index.GetField("scheduled",All).GetValue(null);
                    Console.WriteLine($"DIAGNOSTIC late, untouched FIFO={fifo.Count} stamps={stamps.Count} attempt={attempt+1} scheduled={scheduled}");
                    if(attempt>=2) return false;
                }
            }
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
            bool stages=Environment.GetEnvironmentVariable("RA_QUEUE_STAGES")=="1";
            if(stages) Require(!recheck && Environment.GetEnvironmentVariable("RA_LIVE_BENCH")!="1" &&
                Environment.GetEnvironmentVariable("RA_TURNOVER")!="1","separate stage diagnostics");
            var initial=stages ? new Harmony("ra.tests.initial.stages") : null;
            Call(index,"Begin",srv);
            try
            {
                if(stages) QueueStages.Attach(initial,index);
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
                    if(!(stages ? QueueStages.Initial(slot-1,c,q,stamps,tryWrite) : CheckWrite(c)))
                        throw new InvalidOperationException(Failure($"unexpected position fallback slot={slot-1}"));
                    Require(q.SequenceEqual(expected,ReferenceEqualityComparer.Instance) && stamps.Count==copy.Count &&
                        copy.All(p=>stamps.TryGetValue(p.Key,out var v) && v.Equals(p.Value)),"position order or timer");
                }
            }
            finally { Call(index,"End"); initial?.UnpatchSelf(); }
            Require((long)index.GetField("pending",All).GetValue(null)>0,"pending mask not exercised");
            Require(!tryWrite(peers[0]),"stale position pass");
            // Same-count mutation, ID reuse, and a second pass using old hints.
            Call(index,"Begin",srv);
            try
            {
                var c=peers[0];
                var q=(Queue<Entity>)pending.GetValue(c);
                var stamps=(Dictionary<Entity,float>)times.GetValue(c);
                Require(CheckWrite(c),"second pass");
                var replacement=Blank<Item>();
                id.SetValue(replacement,items[1].ID);
                body.SetValue(replacement,Blank<PhysicsBody>());
                interval.SetValue(replacement,0f);
                delay.SetValue(replacement,-1f);
                stamps[items[1]]=(float)NetTime.Now;
                items[1]=replacement;
                if(!CheckWrite(c)) throw new InvalidOperationException(Failure("fallback after same-count edit"));
                Require(q.Contains(replacement),"same-count edit and reused ID");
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
                if(dev4)
                {
                    var packages=new Harmony("ra.tests.packages");
                    try
                    {
                        scripted=Blank<RegularPackage>();
                        typeof(ContentPackage).GetField("<Name>k__BackingField",All).SetValue(scripted,"ra.tests.scripted");
                        typeof(ContentPackage).GetField("<Path>k__BackingField",All).SetValue(scripted,Path.Combine(root,"filelist.xml"));
                        packages.Patch(AccessTools.PropertyGetter(typeof(ContentPackageManager.EnabledPackages),"All"),
                            prefix:new HarmonyMethod(typeof(NetworkRegression),nameof(MixedPackages)));
                        Set("TrustNetworkWriters",false);
                        Set("TemplateSpawnEvents",true);
                        Set("VerifyNetworkWrites",true);
                        Call(live,"Begin");
                        Require(!(bool)Call(scope,"Known") &&
                            ((string)scope.GetProperty("Summary",All).GetValue(null)).Contains("ra.tests.scripted") &&
                            (bool)tape.GetField("removalsOnly",All).GetValue(null),"scripted content was trusted");
                        Require(!(bool)Call(wheel,"Prepare",peers.ToArray(),32),"untrusted timestamp cache");
                        Call(index,"Begin",srv);
                        try { Require(CheckWrite(peers[0]),"mixed packages lost recipient index"); }
                        finally { Call(index,"End"); }
                        long before=(long)tape.GetField("mixedRemovals",All).GetValue(null);
                        native=new WriteOnlyMessage();
                        opt=new WriteOnlyMessage();
                        live.GetField("installed",All).SetValue(null,false);
                        write(manager,native,entries,out var a,peers[0]);
                        live.GetField("installed",All).SetValue(null,true);
                        write(manager,opt,entries,out var b,peers[1]);
                        Require(a.Count>0 && a.SequenceEqual(b,ReferenceEqualityComparer.Instance) &&
                            native.LengthBits==opt.LengthBits && native.Buffer.AsSpan(0,native.LengthBytes)
                            .SequenceEqual(opt.Buffer.AsSpan(0,opt.LengthBytes)) &&
                            (long)tape.GetField("mixedRemovals",All).GetValue(null)>before,"scripted package bytes or order");
                        Console.WriteLine("mixed content: trust off, wheel bypass, exact recipient index and shared native removals OK");
                        var option=settings.GetField("LabLiveQueuePass",All);
                        if(option!=null || Environment.GetEnvironmentVariable("RA_OLD_PAUSE")=="1")
                        {
                            // Pause after successful verification, before the first FIFO edit.
                            var pause=new Harmony("ra.tests.delay");
                            var first=peers[0];
                            var fifo=(Queue<Entity>)pending.GetValue(first);
                            var stamps=(Dictionary<Entity,float>)times.GetValue(first);
                            fifo.Clear(); stamps.Clear();
                            fifo.Enqueue(items[3]);
                            stamps[items[5]]=(float)NetTime.Now+100;
                            try
                            {
                                pause.Patch(index.GetMethod("Verify",All),
                                    postfix:new HarmonyMethod(typeof(NetworkRegression),nameof(DelayCommit)));
                                Call(index,"Begin",srv);
                                bool accepted;
                                try { accepted=tryWrite(first); }
                                finally { Call(index,"End"); }
                                Console.WriteLine($"mixed delay: injected={paused} accepted={accepted} count={fifo.Count} stamps={stamps.Count}");
                                Require(paused && !accepted && fifo.Count==1 && ReferenceEquals(fifo.Peek(),items[3]) &&
                                    stamps.Count==1 && stamps.ContainsKey(items[5]),"expired live filter committed changes");
                            }
                            finally { pause.UnpatchSelf(); }
                            var finish=mod.GetType("ReboundGuard.NetworkQueuePatch").GetMethod("Finish",All).CreateDelegate<Action>();
                            var begin=index.GetMethod("Begin",All).CreateDelegate<Action<GameServer>>();
                            var end=index.GetMethod("End",All).CreateDelegate<Action>();
                            var allPeers=peers.ToArray();
                            var queues=peers.Select(c=>(Queue<Entity>)pending.GetValue(c)).ToArray();
                            var clocks=peers.Select(c=>(Dictionary<Entity,float>)times.GetValue(c)).ToArray();
                            bool bench=Environment.GetEnvironmentVariable("RA_LIVE_BENCH")=="1";
                            if(stages) QueueStages.Run(index,settings,srv,peers,allPeers,queues,clocks,begin,end,tryWrite,finish);
                            try
                            {
                                foreach(int n in new[]{16,32})
                                {
                                    peers.Clear(); peers.AddRange(allPeers.Take(n));
                                    foreach(int prefix in new[]{0,1,63,64})
                                    {
                                        for(int j=0;j<n;j++)
                                        {
                                            clocks[j].Clear();
                                            foreach(var entry in items) clocks[j][entry]=-100f;
                                        }
                                        var expected=new Entity[n][];
                                        for(int block=-4;block<(bench?24:0);block++)
                                        {
                                            bool verify=block< -2;
                                            bool paired=true;
                                            Set("VerifyBatchItemPositions",verify);
                                            for(int pass=0;pass<2;pass++)
                                            {
                                                bool fast=((block+pass)&1)!=0;
                                                option.SetValue(null,fast);
                                                for(int j=0;j<n;j++)
                                                {
                                                    var q=queues[j]; q.Clear();
                                                    for(int k=0;k<prefix;k++) q.Enqueue(items[(j+k)%items.Count]);
                                                    // Same dictionary size, different values, including future timestamps.
                                                    clocks[j][items[5]]=block==-3 && j%2==0 ? (float)NetTime.Now+100 : -100;
                                                    clocks[j][items[3]]=block==-3 ? (float)NetTime.Now : -100;
                                                }
                                                long oldAdds=(long)index.GetField("directAdds",All).GetValue(null);
                                                long alloc=GC.GetAllocatedBytesForCurrentThread();
                                                long start=System.Diagnostics.Stopwatch.GetTimestamp();
                                                begin(srv);
                                                bool ok=true;
                                                try
                                                {
                                                    for(int j=0;j<n;j++)
                                                    {
                                                        ok &= verify && recheck ? CheckWrite(peers[j]) : tryWrite(peers[j]);
                                                        finish();
                                                    }
                                                }
                                                finally { end(); }
                                                long ticks=System.Diagnostics.Stopwatch.GetTimestamp()-start;
                                                alloc=GC.GetAllocatedBytesForCurrentThread()-alloc;
                                                Require(!(bool)index.GetField("scheduled",All).GetValue(null) &&
                                                    !(bool)index.GetField("stopped",All).GetValue(null),"mixed live route");
                                                if(!ok)
                                                {
                                                    if(verify) throw new InvalidOperationException(
                                                        Failure($"fallback in queue differential n={n} prefix={prefix} block={block} pass={pass}"));
                                                    paired=false;
                                                    Console.WriteLine($"livefallback,{n},{prefix},{block},{pass},{fast},{ticks},{System.Diagnostics.Stopwatch.Frequency},{alloc},0");
                                                    continue;
                                                }
                                                long adds=(long)index.GetField("directAdds",All).GetValue(null)-oldAdds;
                                                Require((adds>0)==fast,"live FIFO branch");
                                                for(int j=0;j<n;j++)
                                                {
                                                    if(pass==0) expected[j]=queues[j].ToArray();
                                                    else if(paired) Require(queues[j].SequenceEqual(expected[j],ReferenceEqualityComparer.Instance),"mixed FIFO order");
                                                    Require(clocks[j].ContainsKey(items[5])!=(block==-3 && j%2==0),"future timestamp removal");
                                                }
                                                if(block>=0) Console.WriteLine($"livequeue,{n},{prefix},{block},{pass},{fast},{ticks},{System.Diagnostics.Stopwatch.Frequency},{alloc},{adds}");
                                            }
                                        }
                                    }
                                }
                                Console.WriteLine("mixed queue: live scan 16/32, FIFO 0/1/63/64, overwrites, future and identity OK");
                                if(Environment.GetEnvironmentVariable("RA_FUTURE_QUEUE")=="1")
                                {
                                    Require(!stages && !recheck && !bench && Environment.GetEnvironmentVariable("RA_TURNOVER")!="1","separate future queue benchmark");
                                    FutureQueue.Run(index,settings,srv,peers,allPeers,queues,clocks,begin,end,tryWrite,finish);
                                }
                                if(Environment.GetEnvironmentVariable("RA_TURNOVER")=="1")
                                {
                                    bool probe=Environment.GetEnvironmentVariable("RA_REPROBE")=="1";
                                    var contains=mod.GetType("ReboundGuard.NetworkQueuePatch").GetMethod("Contains",All)
                                        .CreateDelegate<Func<Queue<Entity>,Entity,bool>>();
                                    var found=new bool[queues.Length];
                                    var pop=mod.GetType("ReboundGuard.NetworkQueuePatch").GetMethod("Dequeue",All)
                                        .CreateDelegate<Func<Queue<Entity>,Entity>>();
                                    var saved=items.Select(x=>x.PositionUpdateInterval).ToArray();
                                    var output=queues.Select(q=>new Entity[items.Count+256]).ToArray();
                                    var lengths=new int[queues.Length];
                                    try
                                    {
                                        foreach(var item in items) interval.SetValue(item,30f);
                                        foreach(int n in new[]{16,32})
                                        {
                                            peers.Clear(); peers.AddRange(allPeers.Take(n));
                                            foreach(int prefix in new[]{0,63,64,192})
                                            foreach(int stride in new[]{0,64,1})
                                            foreach(int budget in new[]{8,2048})
                                            {
                                                var oracle=new Entity[n][];
                                                int checkedModes=0;
                                                for(int block=-4;block<20;block++)
                                                {
                                                    Set("VerifyBatchItemPositions",block< -2);
                                                    for(int pass=0;pass<2;pass++)
                                                    {
                                                        bool fast=((block+pass)&1)!=0;
                                                        option.SetValue(null,fast);
                                                        long lateBefore=(long)index.GetField("late",All).GetValue(null);
                                                        float fresh=(float)NetTime.Now-0.25f;
                                                        for(int j=0;j<n;j++)
                                                        {
                                                            var q=queues[j]; q.Clear();
                                                            for(int k=0;k<prefix;k++) q.Enqueue(items[(j+k)%items.Count]);
                                                            if(probe) contains(q,items[17]);
                                                            for(int k=0;k<items.Count;k++)
                                                                clocks[j][items[k]]=stride>0 && (k+j)%stride==0 ? -100f : fresh;
                                                            if(block==-4 && pass==0)
                                                            {
                                                                var nativeOrder=q.ToList();
                                                                foreach(var it in items)
                                                                    if(it.DelayPositionUpdatesUntil<=NetTime.Now &&
                                                                       clocks[j][it]<=NetTime.Now-it.GetPositionUpdateInterval(peers[j]) &&
                                                                       !nativeOrder.Contains(it)) nativeOrder.Add(it);
                                                                oracle[j]=nativeOrder.ToArray();
                                                            }
                                                        }
                                                        long alloc=GC.GetAllocatedBytesForCurrentThread();
                                                        long start=System.Diagnostics.Stopwatch.GetTimestamp();
                                                        begin(srv);
                                                        bool ok=true;
                                                        try
                                                        {
                                                            for(int j=0;j<n;j++)
                                                            {
                                                                ok &= tryWrite(peers[j]);
                                                                lengths[j]=Math.Min(budget,queues[j].Count);
                                                                for(int k=0;k<lengths[j];k++) output[j][k]=pop(queues[j]);
                                                                finish();
                                                                if(probe)
                                                                {
                                                                    found[j]=contains(queues[j],items[17]);
                                                                    finish();
                                                                }
                                                            }
                                                        }
                                                        finally { end(); }
                                                        long ticks=System.Diagnostics.Stopwatch.GetTimestamp()-start;
                                                        alloc=GC.GetAllocatedBytesForCurrentThread()-alloc;
                                                        Require(!(bool)index.GetField("scheduled",All).GetValue(null) &&
                                                            !(bool)index.GetField("stopped",All).GetValue(null),"turnover route");
                                                        if(!ok)
                                                        {
                                                            Require((long)index.GetField("late",All).GetValue(null)>lateBefore,"unexplained fallback");
                                                            Console.WriteLine($"turn-late,{n},{prefix},{stride},{budget},{block},{pass}");
                                                        }
                                                        else if(block< -2) checkedModes |= fast?2:1;
                                                        if(ok) for(int j=0;j<n;j++)
                                                        {
                                                            if(probe) Require(found[j]==queues[j].Contains(items[17]),"post-drain membership");
                                                            Require(lengths[j]==Math.Min(budget,oracle[j].Length) &&
                                                                output[j].Take(lengths[j]).Concat(queues[j]).SequenceEqual(oracle[j],ReferenceEqualityComparer.Instance),
                                                                $"turnover order {n}/{prefix}/{stride}/{budget}/{j}");
                                                        }
                                                        if(block>=0) Console.WriteLine($"turn,{n},{prefix},{stride},{budget},{block},{pass},{fast},{ok},{ticks},{System.Diagnostics.Stopwatch.Frequency},{alloc},{oracle.Sum(o=>o.Length)-n*prefix}");
                                                    }
                                                }
                                                Require(checkedModes==3,"missing verified pair");
                                            }
                                        }
                                    }
                                    finally { for(int k=0;k<items.Count;k++) interval.SetValue(items[k],saved[k]); }
                                }
                            }
                            finally
                            {
                                peers.Clear(); peers.AddRange(allPeers);
                                option.SetValue(null,false); Set("VerifyBatchItemPositions",true);
                            }
                        }
                    }
                    finally { packages.UnpatchSelf(); scripted=null; Call(scope,"Reset"); }
                }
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
                // A direct append after a snapshot must force a fallback,
                // independently of when the position wheel renews.
                var later=(Queue<Entity>)pending.GetValue(peers[23]);
                later.Clear();
                Require(Seed() && (bool)Call(ledger,"Matches",23,later),"seed empty late peer");
                later.Enqueue(items[20]);
                Require(!(bool)Call(ledger,"Matches",23,later),"unobserved append not detected");
                Require(Seed() && (uint)Call(ledger,"Exclude",items[20],1u<<23)==0,"append rebuild");
                Console.WriteLine("pending mask: external append invalidated slot 23 and rebuilt");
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
                    // Set up every existing FIFO before Begin. On slow hosts a
                    // 45 ms wheel refresh can snapshot the remaining peers.
                    // Mutating their queues behind its back in the loop would
                    // correctly invalidate that snapshot (tested above).
                    foreach(var peer in peers)
                    {
                        var seedQueue=(Queue<Entity>)pending.GetValue(peer);
                        seedQueue.Clear();
                        seedQueue.Enqueue(items[20]);
                        seedQueue.Enqueue(items[3]);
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
                    // Isolated clock overrun between construction and first use.
                    // Exercise TryWrite directly, never the diagnostic retry helper.
                    var delayBuild=new Harmony("ra.tests.wheel.delay");
                    var firstPeer=peers[0];
                    var firstQueue=(Queue<Entity>)pending.GetValue(firstPeer);
                    var firstTimes=(Dictionary<Entity,float>)times.GetValue(firstPeer);
                    float savedStamp=(float)NetTime.Now-500f;
                    firstTimes[items[3]]=savedStamp;
                    long Counter(string field)=>(long)index.GetField(field,All).GetValue(null);
                    long oldLate=Counter("late"), oldBad=Counter("bad"), oldFallback=Counter("fallbacks");
                    paused=false;
                    Call(index,"Begin",srv);
                    try
                    {
                        try
                        {
                            delayBuild.Patch(index.GetMethod("Build",All),
                                postfix:new HarmonyMethod(typeof(NetworkRegression),nameof(DelayWheelBuild)));
                            bool accepted=tryWrite(firstPeer);
                            bool scheduled=(bool)index.GetField("scheduled",All).GetValue(null);
                            Require(paused && scheduled && !accepted,"expired wheel accepted or inactive");
                            Require(firstQueue.SequenceEqual(new Entity[]{items[20],items[3]},ReferenceEqualityComparer.Instance) &&
                                firstTimes.Count==1 && firstTimes[items[3]]==savedStamp,"expired wheel committed edits");
                            Console.WriteLine($"wheel expiry: untouched FIFO=2 stamps=1 late={Counter("late")-oldLate} bad={Counter("bad")-oldBad} fallbacks={Counter("fallbacks")-oldFallback}");
                            Require(Counter("late")==oldLate+1 && Counter("bad")==oldBad &&
                                Counter("fallbacks")==oldFallback+1,"unclassified wheel expiry");
                        }
                        finally { delayBuild.UnpatchSelf(); }
                        // Even with an expired clock, invalid slots and replaced
                        // maps must not qualify for a diagnostic timeout retry.
                        void RejectNonClock(int slot,Dictionary<Entity,float> map)
                        {
                            object[] args={slot,map,true};
                            Require(!(bool)wheel.GetMethod("Use",All).Invoke(null,args) && !(bool)args[2],
                                "invalid recipient misclassified as late");
                        }
                        RejectNonClock(32,firstTimes);
                        RejectNonClock(0,new Dictionary<Entity,float>(firstTimes));
                        Console.WriteLine("wheel expiry: wrong slot and replaced map excluded from late OK");
                        long previousBuilds=Counter("builds");
                        Require(tryWrite(firstPeer) && Counter("builds")==previousBuilds+1 &&
                            firstQueue.SequenceEqual(expected,ReferenceEqualityComparer.Instance) &&
                            firstTimes.Count==1 && firstTimes[items[3]]==savedStamp,"wheel renewal FIFO or timestamp");
                        Console.WriteLine("wheel expiry: same-pass rebuild and exact FIFO OK");
                    }
                    finally
                    {
                        Call(index,"End");
                        Call(mod.GetType("ReboundGuard.NetworkQueuePatch"),"Finish");
                    }
                    firstQueue.Clear();
                    firstQueue.Enqueue(items[20]);
                    firstQueue.Enqueue(items[3]);
                    firstTimes.Clear();
                    Call(wheel,"Clear");
                    Call(index,"Begin",srv);
                    try
                    {
                        foreach(var peer in peers)
                        {
                            var fifo=(Queue<Entity>)pending.GetValue(peer);
                            var ok=CheckWrite(peer);
                            if(!ok || !fifo.SequenceEqual(expected,ReferenceEqualityComparer.Instance))
                            {
                                // Report drains the diagnostic counters. Read them before calling it.
                                string detail=Failure($"FIFO slot={peers.IndexOf(peer)} active={ok} actual={fifo.Count} expected={expected.Count} first={fifo.Zip(expected).TakeWhile(t=>ReferenceEquals(t.First,t.Second)).Count()}");
                                throw new InvalidOperationException(detail+" "+Call(index,"Report"));
                            }
                            Call(mod.GetType("ReboundGuard.NetworkQueuePatch"),"Finish");
                        }
                    }
                    finally { Call(index,"End"); }
                    Require((long)index.GetField("directAdds",All).GetValue(null)>0,"direct FIFO inactive");
                    Console.WriteLine("ordered direct FIFO: 32 peers x 1025 items, nonempty prefix and exact order OK");
                }
            }
            if(Environment.GetEnvironmentVariable("RA_WHEEL_REBUILD")=="1") WheelRebuild.Run(wheel);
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
                var join=mod.GetType("ReboundGuard.JoinSafety");
                if(dev4)
                {
                    var platform=mod.GetType("ReboundGuard.Linux11540");
                    var update=AccessTools.Method(typeof(GameServer),"Update",new[]{typeof(float)});
                    var signature=(string)Call(mod.GetType("ReboundGuard.SemanticFingerprint"),"Of",update);
                    bool linux=typeof(Item).Assembly.GetReferencedAssemblies().Any(a=>a.Name=="Facepunch.Steamworks.Posix64");
                    Require((bool)platform.GetField("Server",All).GetValue(null)==linux &&
                        (bool)Call(platform,"Match",update,signature)==linux &&
                        !(bool)Call(platform,"Match",update,"S"+new string('0',64)) &&
                        !(bool)Call(platform,"Match",null,signature) &&
                        !(bool)Call(mod.GetType("ReboundGuard.NetworkShapes"),"AckReader",update),"invalid Linux permit");
                    Require((bool)positions.GetProperty("BatchReady",All).GetValue(null) &&
                        (bool)wheel.GetProperty("Hooked",All).GetValue(null) &&
                        (bool)tape.GetField("Injected",All).GetValue(null) &&
                        (bool)mod.GetType("ReboundGuard.LongHistory").GetProperty("Enabled",All).GetValue(null) &&
                        !((string)Call(mod.GetType("ReboundGuard.NetworkHealth"),"Read")).Contains(" expected="),
                        "inactive network hook or false fingerprint warning");
                    var other=new Harmony("ra.tests.join");
                    var observe=new HarmonyMethod(typeof(NetworkRegression),nameof(Observe));
                    try
                    {
                        other.Patch(AccessTools.Method(typeof(GameServer),"ClientReadIngame"),prefix:observe);
                        Call(join,"Install",h,true);
                        Require(Call(join,"Report").ToString().Contains("capacityGuard=False"),"foreign ingress ignored");
                        other.UnpatchSelf();
                        var disconnect=AccessTools.Method(typeof(GameServer),"DisconnectClient",
                            new[]{typeof(Client),typeof(PeerDisconnectPacket)});
                        other.Patch(disconnect,prefix:observe);
                        Call(join,"Install",h,true);
                        Require(Harmony.GetPatchInfo(disconnect).Owners.Contains(other.Id),"disconnect observer lost");
                        Console.WriteLine($"network compatibility: Linux={linux}, wrong body rejected, ingress conflict and disconnect observer OK");
                    }
                    finally { other.UnpatchSelf(); }
                }
                else Call(join,"Install",h,true);
                Require((bool)hw.GetField("installed",All).GetValue(null),"live writer route");
                Require(Call(join,"Report").ToString().Contains("capacityGuard=True"),"capacity hook");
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
                if(hw.GetMethod("CurrentRange",All)!=null)
                {
                    var external=new Harmony("ra.tests.live.scripted");
                    try
                    {
                        scripted=Blank<RegularPackage>();
                        typeof(ContentPackage).GetField("<Name>k__BackingField",All).SetValue(scripted,"ra.tests.scripted");
                        typeof(ContentPackage).GetField("<Path>k__BackingField",All).SetValue(scripted,
                            Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString(),"filelist.xml"));
                        external.Patch(AccessTools.PropertyGetter(typeof(ContentPackageManager.EnabledPackages),"All"),
                            prefix:new HarmonyMethod(typeof(NetworkRegression),nameof(MixedPackages)));
                        Set("TrustNetworkWriters",false);
                        Call(scope,"Reset");
                        Require(!(bool)Call(scope,"Known"),"script must be untrusted");
                        c.EntityEventLastSent.Clear();
                        var selector=AccessTools.Method(typeof(ServerEntityEventManager),"GetEventsToSync");
                        List<NetEntityEvent> CheckLive()
                        {
                            var expected=(List<NetEntityEvent>)selector.Invoke(runtime,new object[]{c});
                            var actual=(List<NetEntityEvent>)Call(hw,"SelectForWrite",runtime,c);
                            Require(expected.Count>=256 && actual.Count==1 &&
                                ((IEnumerable<NetEntityEvent>)Call(hw,"ForWarning",actual)).SequenceEqual(expected,ReferenceEqualityComparer.Instance),
                                "mixed live selection references");
                            return actual;
                        }
                        var firstView=CheckLive();
                        c.LastRecvEntityEventID=65520;
                        var nextView=CheckLive();
                        Require((long)hw.GetField("reusedViews",All).GetValue(null)>0,"shorter suffix reuse");
                        var saved=runtime.Events[180];
                        var replacement=new ServerEntityEvent(spawner,saved.ID,default);
                        replacement.SetData(new EntitySpawner.RemoveEntity(items[10]));
                        System.Runtime.InteropServices.CollectionsMarshal.AsSpan(runtime.Events)[180]=replacement;
                        var edited=CheckLive();
                        Require(((IEnumerable<NetEntityEvent>)Call(hw,"ForWarning",nextView)).Any(e=>ReferenceEquals(e,saved)) &&
                            ((IEnumerable<NetEntityEvent>)Call(hw,"ForWarning",edited)).Any(e=>ReferenceEquals(e,replacement)),
                            "unversioned edit must not affect the in-flight window");
                        var wanted=(List<NetEntityEvent>)selector.Invoke(runtime,new object[]{c});
                        native=new WriteOnlyMessage();
                        opt=new WriteOnlyMessage();
                        live.GetField("installed",All).SetValue(null,false);
                        write(runtime,native,wanted,out var aa,c);
                        live.GetField("installed",All).SetValue(null,true);
                        write(runtime,opt,edited,out var bb,c);
                        Require(aa.Count>1 && aa.SequenceEqual(bb,ReferenceEqualityComparer.Instance) &&
                            native.LengthBits==opt.LengthBits && native.Buffer.AsSpan(0,native.LengthBytes)
                            .SequenceEqual(opt.Buffer.AsSpan(0,opt.LengthBytes)), "mixed snapshot bytes");
                        Call(hw,"ClearSnapshots");
                        Require(hw.GetField("lastRange",All).GetValue(null)==null,"round cleanup");
                        GC.KeepAlive(firstView);
                        Console.WriteLine("scripted live: verified suffix reuse, unchanged list version edit, stable in-flight references, bytes and cleanup OK");
                    }
                    finally { external.UnpatchSelf(); scripted=null; Set("TrustNetworkWriters",true); Call(scope,"Reset"); }
                }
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
            if(dev4)
            {
                Set("VerifyNetworkWrites",true);
                Set("AssembleEventRanges",true);
                CheckSpawns(mod,manager,spawner,peers.ToArray());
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
