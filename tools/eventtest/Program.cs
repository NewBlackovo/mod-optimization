// Offline: compile against the publicized reference and execute the real server DLL.
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;
using E = Barotrauma.Networking.ServerEntityEvent;
using Manager = Barotrauma.Networking.ServerEntityEventManager;
using Data = Barotrauma.Networking.NetEntityEvent.IData;
[assembly: IgnoresAccessChecksTo("DedicatedServer")]
[assembly: IgnoresAccessChecksTo("BarotraumaCore")]

static class Program
{
    static void Main(string[] args)
    {
        var dirs = args.Skip(1).Select(Path.GetFullPath).ToArray();
        AssemblyLoadContext.Default.Resolving += (ctx,name) =>
        {
            foreach(var d in dirs)
            {
                string p = Path.Combine(d,name.Name+".dll");
                if(File.Exists(p)) return ctx.LoadFromAssemblyPath(p);
            }
            return null;
        };
        Run(AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(args[0])));
    }

    const BindingFlags All = BindingFlags.Static|BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    static T Blank<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    static void Check(bool result, string label)
    {
        if (!result) throw new Exception(label);
    }

    sealed class Identity : Data {}
    sealed class Mutable : Data
    {
        public int Value;
        public override bool Equals(object obj) => obj is Mutable m && m.Value == Value;
        public override int GetHashCode() => throw new Exception("custom hash is not stable");
    }

    static void Run(Assembly mod)
    {
        Type T(string n) => mod.GetType("ReboundGuard." + n,true);
        FieldInfo F(string t,string f) => T(t).GetField(f,All);
        void Set(string t,string f,object v) => F(t,f).SetValue(null,v);
        object Call(string t,string f,params object[] v) => T(t).GetMethod(f,All).Invoke(null,v);
        D Method<D>(string t,string m) where D:Delegate => T(t).GetMethod(m,All).CreateDelegate<D>();
        var h = new Harmony((string)F("Plugin","HarmonyId").GetValue(null));
        Console.WriteLine($"game={typeof(E).Assembly.GetName().Version} mod={F("Plugin","ModVersion").GetValue(null)}");
        if (Environment.GetEnvironmentVariable("RA_TEST_JOIN_GUARD") == "1")
        {
            JoinGuardRegression.Run(mod);
            return;
        }
        if (Environment.GetEnvironmentVariable("RA_TEST_SPAWN_ORDER") == "1")
        {
            SpawnOrderRegression.Run(mod,h);
            return;
        }
        var owner=Blank<Item>();
        E Make(Data d=null,int id=1,Item item=null)
        {
            var e = new E(item ?? owner,unchecked((ushort)id),default);
            if(d!=null)e.SetData(d);
            return e;
        }
        var server=Blank<GameServer>();
        server.ServerSettings=Blank<ServerSettings>();
        server.ServerSettings.TickRate=20;
        server.ServerSettings.EventRemovalTime=15;
        var manager = new Manager(server);
        var client=Blank<Client>();
        typeof(Client).GetField("EntityEventLastSent",All).SetValue(client,new Dictionary<ushort,double>());
        var select=typeof(Manager).GetMethod("GetEventsToSync",All);
        List<NetEntityEvent> Select() => (List<NetEntityEvent>)select.Invoke(manager,new object[]{client});
        client.NeedsMidRoundSync=true;
        client.UnreceivedEntityEventCount=32768;
        for(int i=1;i<=32769;i++) manager.UniqueEvents.Add(Make(null,i));
        client.EntityEventLastSent[1] = -1;
        client.EntityEventLastSent[32768] = -1;
        client.EntityEventLastSent[65535] = -1;
        int vanilla=Select().Count;
        if (F("Settings","LabPendingPrefix")!=null) Set("Settings","LabPendingPrefix",true);
        bool extended = F("Settings","LabLongHistory")!=null;
        if (extended) Set("Settings","LabLongHistory",true);
        foreach(string name in new[]{"EntityEventIndex","PendingEventIndex","EventSelection"}) Call(name,"Install",h);
        Check((bool)F("EntityEventIndex","Installed").GetValue(null) && (bool)F("PendingEventIndex","Installed").GetValue(null),"indexes not installed");
        var selected=Select();
        Console.WriteLine($"vanilla={vanilla} selected={selected.Count} "+Call("EventSelection","Report"));
        Check(vanilla==0 && selected.Count==32768 && selected.SequenceEqual(manager.UniqueEvents.Take(32768)),"frozen one-based history");
        client.LastRecvEntityEventID=32766;
        client.EntityEventLastSent[32767]=double.MaxValue;
        Check(Select().Single()==manager.UniqueEvents[32767],"retransmission filter");
        client.EntityEventLastSent[65535] = -1;
        client.NeedsMidRoundSync=false;
        foreach(int id in new[]{65534,65535,0,1}) manager.Events.Add(Make(null,id));
        client.LastRecvEntityEventID=65534;
        Check(Select().SequenceEqual(manager.Events.Skip(1)),"live wrap");
        Check(!(bool)Call("JoinSafety","Overflow",65535,false,false) && (bool)Call("JoinSafety","Overflow",65536,false,false)
            && !(bool)Call("JoinSafety","Overflow",65536,false,true),"admission policy");
        Console.WriteLine($"history=32769 frozen=32768 vanilla={vanilla} selected={selected.Count} retry/live wrap/admission OK");
        // In the partial-history arm ClientReadIngame calls the native
        // IsValidId(received, previous, frozen-1). Completion uses a different arm.
        // Never infer that making the selector return items suffices for progress.
        var isValid = typeof(NetIdUtils).GetMethod("IsValidId",All).CreateDelegate<Func<ushort,ushort,ushort,bool>>();
        foreach(int end in new[]{1,32766,32767,32768,32769,32770,33000,35000,65534,65535})
        {
            int first = 0, count = 0;
            for (int received=1; received<end; received++)
            {
                bool accepted=isValid((ushort)received,0,(ushort)(end-1));
                Check(accepted == (end-1-received<=32767),"partial history validation "+end+"/"+received);
                if(accepted){count++; if(first==0)first=received;}
            }
            Console.WriteLine($"partial-history frozen={end} previous=0 first-positive-valid={first} rejected-positive={end-1-count}");
        }
        if (extended)
        {
            var first=Method<Func<int,List<E>,Client,int>>("LongHistory","FirstAttempt");
            client.NeedsMidRoundSync=true;
            client.EntityEventLastSent.Clear();
            client.LastRecvEntityEventID=0;
            client.FirstNewEventID=60003;
            client.MidRoundSyncTimeOut=124.25;
            var history=manager.UniqueEvents;
            for(int i=history.Count+1;i<=65535;i++)history.Add(Make(null,i));
            // Warm-up only: the native filter treats missing send times as
            // zero and uses two network ticks as retry delay.
            Thread.Sleep(125);
            foreach(int end in new[]{32769,32770,33000,35000,48000,60000,65534,65535})
            {
                client.UnreceivedEntityEventCount=(ushort)end;
                client.LastRecvEntityEventID=0;
                var sent=client.EntityEventLastSent;
                sent.Clear();
                var events=Select();
                Check(events.SequenceEqual(history.Take(end)),"long selector "+end);
                int threshold=end-32768;
                int progress=Math.Min(100,threshold-1);
                for(int i=1;i<=progress;i++)sent[(ushort)i]=Lidgren.Network.NetTime.Now;
                Check(first(0,history,client)==progress,"contiguous sent progress");
                if (end==35000)
                {
                    sent[102]=Lidgren.Network.NetTime.Now;
                    Check(first(0,history,client)==100,"must not jump a hole");
                    Thread.Sleep(140);
                    Check(Select()[0]==history[100],"expired retry still permits progress beyond prefix");
                    var otherClient=Blank<Client>();
                    typeof(Client).GetField("EntityEventLastSent",All).SetValue(otherClient,new Dictionary<ushort,double>());
                    otherClient.NeedsMidRoundSync=true; otherClient.UnreceivedEntityEventCount=(ushort)end;
                    Check(first(0,history,otherClient)==0,"observer isolation");
                    sent.Clear();
                    Check(first(0,history,client)==0,"cleared write stamps reset the frontier");
                    sent[1]=double.NaN;
                    Check(first(0,history,client)==0,"non-finite write timestamp");
                    for(int i=1;i<=100;i++)sent[(ushort)i]=Lidgren.Network.NetTime.Now;
                    Check(first(0,history,client)==100,"retry after invalid stamps");
                    var keep=history[100];
                    history[100]=Make(null,222);
                    Check(first(0,history,client)==0,"reject nonsequential boundary");
                    history[100]=keep;
                    sent.Clear();
                    Check(first(0,history,client)==0,"fresh sweep");
                }
                for(int i=1;i<=threshold;i++)sent[(ushort)i]=Lidgren.Network.NetTime.Now;
                Check(first(0,history,client)==0,"revisit on loss");
                Check(client.LastRecvEntityEventID==0 && client.MidRoundSyncTimeOut==124.25 &&
                      client.UnreceivedEntityEventCount==end && client.FirstNewEventID==60003 &&
                      client.NeedsMidRoundSync && sent.Count==threshold,"no ACK/phase/time edits");
                Check(isValid((ushort)threshold,0,(ushort)(end-1)),"native threshold");
                client.LastRecvEntityEventID=(ushort)threshold;
                sent.Clear();
                Check(Select().SequenceEqual(history.Skip(threshold).Take(end-threshold)),"normal progress "+end);
            }
            Call("LongHistory","Freeze",manager,client);
            history.Add(Make(null,0));
            client.LastRecvEntityEventID=0;
            Check(Select().SequenceEqual(history.Take(65535)),"continue proven 65535 after append");
            client.LastRecvEntityEventID=40000;
            Check(Select().SequenceEqual(history.Skip(40000).Take(25535)),"continue from real cursor after append");
            client.FirstNewEventID++;
            Check(!(bool)Call("LongHistory","KnownPrefix",history,client),"live boundary changed");
            client.FirstNewEventID--;
            var originalEnd=history[65534];
            history[65534]=Make(null,65535);
            Check(!(bool)Call("LongHistory","KnownPrefix",history,client),"frozen tail replaced");
            history[65534]=originalEnd;
            Call("LongHistory","Freeze",manager,client);
            Check(!(bool)Call("LongHistory","KnownPrefix",history,client),"cannot anchor an overflowed join");
            Console.WriteLine("long history: in-flight 65535 to 65536, phase change, replaced tail, overflow admission controls OK");
            client.LastRecvEntityEventID=0;
            Check(first(0,history,client)==0,"capacity");
            if(mod.GetType("ReboundGuard.LongHistory").GetMethod("LiveSuffix",All)!=null)
            {
                manager.Events.Clear();
                manager.Events.Add(Make(null,65535));
                manager.Events.Add(Make(null,0));
                history.Add(Make(null,1));
                client.UnreceivedEntityEventCount=1;
                client.FirstNewEventID=1;
                manager.Events[1]=Make(null,0,Blank<Item>());
                Call("LongHistory","Freeze",manager,client);
                Check(!(bool)Call("LongHistory","KnownPrefix",history,client),"reject different live entity");
                manager.Events[1]=Make(null,2);
                Call("LongHistory","Freeze",manager,client);
                Check(!(bool)Call("LongHistory","KnownPrefix",history,client),"reject live gap");
                manager.Events[1]=Make(null,0);
                Call("LongHistory","Freeze",manager,client);
                Check(client.FirstNewEventID==65535 && client.UnreceivedEntityEventCount==65535 &&
                    client.LastRecvEntityEventID==0 && client.MidRoundSyncTimeOut==124.25 &&
                    (bool)Call("LongHistory","KnownPrefix",history,client) &&
                    Select().SequenceEqual(history.Take(65535)),"exact suffix across live wrap");
                manager.Events.Clear();
                history.RemoveAt(history.Count-1);
                client.FirstNewEventID=60003;
                Call("LongHistory","Freeze",manager,client);
                Console.WriteLine("overflow: 65537 exact split, live wrap, changed entity and gap OK");
            }
            history.RemoveAt(history.Count-1);
            Set("Settings","LabLongHistory",false);
            Check(Select().Count==0,"opt out");
            Set("Settings","LabLongHistory",true);
            Console.WriteLine("long history: eight frozen lengths through 65535, retry expiry, loss rewind, hole, identity, isolation, no client state edits OK");
            Console.WriteLine(Call("LongHistory","Report"));
            StreamRegression.Run(mod,manager,client);
            client.NeedsMidRoundSync=false;
        }
        var unique=Method<Func<List<E>,E,bool>>("EntityEventIndex","ContainsDuplicate");
        var lookup=Method<Func<List<E>,E,int>>("PendingEventIndex","LoopCount");
        var append=Method<Action<List<E>,E>>("PendingEventIndex","Append");
        var remove=Method<Func<List<E>,Predicate<E>,int>>("PendingEventIndex","RemoveAll");
        foreach (var original in new Data[]{null,new Identity(),new Hull.BackgroundSectionsEventData(1)})
        {
            var value=new Identity();
            var events=new List<E>{Make(original)};
            var probe=Make(value);
            Check(!unique(events,probe)&&lookup(events,probe)==0,"initial");
            typeof(E).GetMethod("SetData",All).Invoke(events[0],new object[]{value});
            bool u=unique(events,probe);
            int pos=lookup(events,probe);
            Console.WriteLine($"SetData original={original?.GetType().Name??"null"} actual={events[0].IsDuplicate(probe)} unique={u} pending={pos}");
            if (mod.GetType("ReboundGuard.EventDataRevision")!=null) Check(u && pos==1,"SetData invalidation");
        }
        var live = new List<E>();
        var random = new Random(117);
        var other=Blank<Item>();
        var a=new Mutable();var b=new Mutable();
        var data=new Data[]{null,new Identity(),new Identity(),a,b};
        E RandomEvent() => Make(random.Next(3)==0 ? new Hull.BackgroundSectionsEventData(random.Next(50)) : data[random.Next(data.Length)],
            random.Next(65536),random.Next(5)==0?other:owner);
        for(int i=0;i<20000;i++)
        {
            if(i%3000==0)live.Clear();
            if(live.Count>500)live.RemoveRange(0,200);
            if(live.Count>4)
            {
                int j=random.Next(1,live.Count-1);
                switch(random.Next(9))
                {
                    case 0:live[j]=RandomEvent();break;
                    case 1:live[j].Sent=!live[j].Sent;break;
                    case 2:live.RemoveAt(j);live.Add(RandomEvent());break;
                    case 3:a.Value=random.Next(3);b.Value=random.Next(3);break;
                    case 4:live.Reverse(j-1,3);break;
                }
            }
            var query=RandomEvent();
            bool u=live.Any(e=>e.IsDuplicate(query));
            int p=live.FindLastIndex(e=>e.IsDuplicate(query)&&!e.Sent)+1;
            Check(unique(live,query)==u && lookup(live,query)==p,"index "+i);
            append(live,RandomEvent());
        }
        Console.WriteLine("seed=117 20000 unique + 20000 pending comparisons OK (Sent, mutable Equals, same-length, stable, clear)");
        var closure=Activator.CreateInstance(typeof(Manager).GetNestedType("<>c__DisplayClass16_0",All),true);
        closure.GetType().GetField("<>4__this",All).SetValue(closure,manager);
        var inGame=closure.GetType().GetField("inGameClientsPresent",All);
        var predicate=closure.GetType().GetMethod("<CreateEvent>b__1",All).CreateDelegate<Predicate<E>>(closure);
        var create=typeof(E).GetField("createTime",All);
        var water=typeof(Manager).GetField("lastSentToAll",All);
        var q=Make(new Identity());
        for(int cycle=0;cycle<300;cycle++)
        {
            int size=random.Next(125,1250);
            Timing.TotalTime=100;
            water.SetValue(manager,(ushort)random.Next(65536));
            inGame.SetValue(closure,cycle%3==0);
            var test=new List<E>();
            int start=65500+random.Next(500);
            for(int i=0;i<size;i++)
            {
                E e=Make(null,start+i);
                create.SetValue(e,75.0+20.0*i/size);
                test.Add(e);
            }
            if(cycle%5==0)test[0].ResetCreateTime();
            lookup(test,q);
            if(cycle%7==0)test[20].ResetCreateTime();
            if(cycle%11==0)test[50]=Make(null,7);
            var expected=new List<E>(test);
            int count=expected.RemoveAll(predicate);
            Check(remove(test,predicate)==count && test.SequenceEqual(expected),"expiry "+cycle);
            Check(lookup(test,q)==0,"sync after cleanup");
        }
        Console.WriteLine("300 native closure cleanup differentials OK (holes, reset, interior edits, wrap)");
        Console.WriteLine(Call("PendingEventIndex","Report"));
        if (F("PendingEventIndex","prefixEnabled")!=null)
        {
            Check((bool)F("PendingEventIndex","prefixEnabled").GetValue(null),"prefix not installed");
            inGame.SetValue(closure,false);
            Console.WriteLine("mode,n,round,operations,elapsed_ms,allocated_bytes");
            foreach(int size in new[]{32,1024,11684})
            {
                Set("PendingEventIndex","prefixEnabled",true);
                var events=new List<E>();
                Timing.TotalTime=100;
                for(int i=0;i<size;i++)events.Add(Make(null,i));
                lookup(events,q);
                int iters=10000000/size;
                double time=100;
                for(int pass=-2;pass<12;pass++)
                {
                    bool fast=(pass&3)==1 || (pass&3)==2;
                    Set("PendingEventIndex","prefixEnabled",fast);
                    long hits=(long)F("PendingEventIndex","prefixHits").GetValue(null);
                    long bytes=GC.GetAllocatedBytesForCurrentThread();
                    long start=Stopwatch.GetTimestamp();
                    for(int j=0;j<iters;j++)
                    {
                        Timing.TotalTime=time+=0.000001;
                        if(remove(events,predicate)!=0) throw new Exception("unexpected expiry");
                    }
                    double ms=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    long allocated=GC.GetAllocatedBytesForCurrentThread()-bytes;
                    long delta=(long)F("PendingEventIndex","prefixHits").GetValue(null)-hits;
                    Check(delta==(fast&&size>=128 ? iters : 0),"wrong benchmark path");
                    if(pass>=0)Console.WriteLine(FormattableString.Invariant($"{(fast?"prefix":"scan")},{size},{pass},{iters},{ms:F5},{allocated}"));
                }
            }
        }
        // Read-only lookup cost, one owner, reference keys as in a spawner.
        // Every fourth lookup misses. Alternate measurement order after warmup.
        if (F("PendingEventIndex","prefixEnabled")!=null) foreach (int size in new[]{32,1024,11684})
        {
            Set("PendingEventIndex","prefixEnabled",true);
            var items = Enumerable.Range(0,size).Select(i=>Make(new Identity(),i)).ToList();
            var probes = Enumerable.Range(0,256).Select(i=>Make(i%4==0 ? new Identity() : items[(i*157)%size].Data)).ToArray();
            lookup(items,q);
            unique(items,q);
            int linear(E probe)
            {
                for (int j=items.Count-1;j>=0;j--)
                    if (items[j].IsDuplicate(probe) && !items[j].Sent) return j+1;
                return 0;
            }
            int iterations = Math.Max(512,4000000/size);
            int checksum = 0;
            for(int pass=-2;pass<12;pass++)
            {
                bool indexed=(pass&3)==1 || (pass&3)==2;
                int sum=0;
                long bytes=GC.GetAllocatedBytesForCurrentThread();
                long start=Stopwatch.GetTimestamp();
                for(int i=0;i<iterations;i++)
                {
                    var probe=probes[i&255];
                    sum+=indexed ? lookup(items,probe) : linear(probe);
                }
                double ms=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                long allocated=GC.GetAllocatedBytesForCurrentThread()-bytes;
                if(pass==-2)checksum=sum;
                Check(sum==checksum,"pending lookup checksum");
                if(pass>=0)Console.WriteLine(FormattableString.Invariant($"{(indexed?"pending":"linear")},{size},{pass},{iterations},{ms:F5},{allocated}"));
            }
        }
        if (F("Settings","LabPositionEarlyOut") != null)
        {
            Set("Settings","LabPositionEarlyOut",true);
            if(F("Settings","LabPositionUnrecorded") != null) Set("Settings","LabPositionUnrecorded",true);
            Call("PositionIntervalShortcut","Install",h);
            Check((bool)F("PositionIntervalShortcut","branchInstalled").GetValue(null),"branch not installed");
            if(F("Settings","LabPositionUnrecorded") != null)
            {
                var missing = Method<Func<bool,float,bool>>("PositionIntervalShortcut","SkipUnrecorded");
                foreach(bool found in new[]{false,true})
                foreach(float value in new[]{float.NaN,float.NegativeInfinity,-1f,0f,float.MaxValue,float.PositiveInfinity})
                    Check(missing(found,value)==(!found && float.IsPositiveInfinity(value)),"missing stamp");
                Set("Settings","LabPositionUnrecorded",false);
                Check(!missing(false,float.PositiveInfinity),"disabled stamp branch");
                Set("Settings","LabPositionUnrecorded",true);
                Console.WriteLine("unrecorded position: 13 controls OK");
            }
            var times = typeof(Client).GetField("PositionUpdateLastSent",All);
            var interval = typeof(Item).GetField("<PositionUpdateInterval>k__BackingField",All);
            var sent = new Dictionary<Entity,float>();
            times.SetValue(client,sent);
            var body = typeof(Item).GetField("body",All);
            body.SetValue(owner,Blank<Barotrauma.PhysicsBody>());
            float recent = (float)Lidgren.Network.NetTime.Now - 1f;
            void Bound(string name,float basis,float? stamp,bool expected)
            {
                interval.SetValue(owner,basis);
                if(stamp.HasValue) sent[owner]=stamp.Value;
                else sent.Remove(owner);
                object[] args={owner,client,0f};
                bool skip=(bool)Call("PositionIntervalShortcut","Evaluate",args);
                Check(skip==expected && sent.ContainsKey(owner)==stamp.HasValue, "branch "+name);
                float value=(float)args[2];
                if(!skip && name!="toggle" && name!="comparer")
                    Check(value.Equals(owner.GetPositionUpdateInterval(client)),"original interval "+name);
                else Check(float.IsPositiveInfinity(value),"sentinel "+name);
            }
            Bound("recent",30,recent,true);
            Bound("missing",30,null,false);
            Bound("future",30,recent+60,false);
            Bound("old",30,recent-60,false);
            Bound("zero",0,recent,false);
            Bound("negative",-1,recent,false);
            Bound("nan",float.NaN,recent,false);
            Bound("nan timestamp",30,float.NaN,false);
            Bound("infinite",float.PositiveInfinity,recent,false);
            Set("Settings","LabPositionEarlyOut",false);
            Bound("toggle",30,recent,false);
            Set("Settings","LabPositionEarlyOut",true);
            sent=new Dictionary<Entity,float>(ReferenceEqualityComparer.Instance);
            times.SetValue(client,sent);
            Bound("comparer",30,recent,false);
            Console.WriteLine("position early branch: 11 controls OK (default dictionary, timers, NaN, infinity, switch, custom comparer)");
        }
        h.UnpatchSelf();
        PositionRegression.Run(mod,h);
        NetworkRegression.Run(mod,h);
    }
}
namespace System.Runtime.CompilerServices
{
    [AttributeUsage(AttributeTargets.Assembly,AllowMultiple=true)]
    internal sealed class IgnoresAccessChecksToAttribute(string assemblyName): Attribute
    {
        public string AssemblyName {get;}=assemblyName;
    }
}
