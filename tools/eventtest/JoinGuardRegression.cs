// Synthetic state only. Never install the guard or invoke CheckPressure, Evaluate,
// DisconnectClient, a live server, or any network reader/writer.
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;
using E = Barotrauma.Networking.ServerEntityEvent;

internal static class JoinGuardRegression
{
    const ushort First = 60000;
    static ushort Id(int n) => unchecked((ushort)n);
    static readonly FieldInfo InGame = AccessTools.Field(typeof(Client), "inGame");
    static readonly FieldInfo Connection = AccessTools.Field(typeof(Client), "<Connection>k__BackingField");
    static T Blank<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    static NetworkConnection Link() => (NetworkConnection)RuntimeHelpers.GetUninitializedObject(
        typeof(NetworkConnection).Assembly.GetType("Barotrauma.Networking.LidgrenConnection", true));
    static Client Joiner()
    {
        var c = Blank<Client>();
        InGame.SetValue(c, true);
        Connection.SetValue(c, Link());
        c.NeedsMidRoundSync = true;
        c.FirstNewEventID = First;
        c.UnreceivedEntityEventCount = 600;
        c.MidRoundSyncTimeOut = 100;
        return c;
    }

    static void Expect(string name, bool actual, bool expected)
    {
        if (actual != expected) throw new InvalidOperationException("unexpected decision: " + name);
        Console.WriteLine($"check={name} decision={actual}");
    }

    internal static void Run(Assembly mod)
    {
        if (!File.Exists(".ra-isolated-lab")) throw new InvalidOperationException("isolated process required");
        var guard = mod.GetType("ReboundGuard.JoinSafety",true);
        var build = (string)AccessTools.Field(mod.GetType("ReboundGuard.Plugin",true),"BuildLabel").GetValue(null);
        if (build != "v11541-dev-1000-21") throw new InvalidOperationException("unexpected guard revision");
        var fingerprint = AccessTools.Method(mod.GetType("ReboundGuard.SemanticFingerprint", true),"Of")
            .CreateDelegate<Func<MethodBase,string>>();
        var update = AccessTools.Method(typeof(ServerEntityEventManager),"Update",new[]{typeof(List<Client>)});
        var init = AccessTools.Method(typeof(ServerEntityEventManager),"InitClientMidRoundSync");
        string updateId = fingerprint(update), initId = fingerprint(init);
        // Source snapshot of JoinSafety.Install in dev21. Compare only; never install or change its gates.
        const string expected = "S58EE9DBD2F5F6E20BA953E86D29DF1D9A98CBB16D14DC39C332492D87B533A9E";
        Console.WriteLine($"build={build} update={updateId} dev21UpdateMatch={updateId==expected}");
        Console.WriteLine($"init={initId}");
        D Bind<D>(string name) where D:Delegate => AccessTools.Method(guard,name).CreateDelegate<D>();
        var stalled = Bind<Func<Client,double,bool>>("Stalled");
        var moving = Bind<Func<Client,double,bool>>("Moving");
        var pinned = Bind<Func<List<E>,ushort,ushort,ushort,ushort,bool>>("Pinned");
        var blocker = Bind<Func<List<E>,List<Client>,NetworkConnection,ushort,ushort,double,Client>>("Blocker");
        var reset = Bind<Action>("Reset");
        bool Uninstalled() => AccessTools.Field(guard,"stallWatch").GetValue(null) == null &&
                              AccessTools.Field(guard,"admissionWatch").GetValue(null) == null;
        Expect("static_only.uninstalled", Uninstalled(), true);
        reset();
        try
        {
            Client Primed()
            {
                var c = Joiner();
                for (int t=0; t<=8; t+=2)
                    if (stalled(c,t)) throw new InvalidOperationException("early stall");
                return c;
            }
            var history = Primed();
            Expect("stall.before10",stalled(history,9.999),false);
            Expect("stall.at10",stalled(history,10),true);
            Expect("stall.gap2",stalled(Primed(),10),true);
            Expect("stall.gapOver2",stalled(Primed(),10.001),false);
            var rewind = Primed();
            Expect("stall.reverseTime",stalled(rewind,7.5),false);
            stalled(rewind,9);
            Expect("stall.afterReverse",stalled(rewind,10),false);
            foreach (var (name, mutate) in new (string,Action<Client>)[] {
                ("notInGame", c=>InGame.SetValue(c,false)), ("live", c=>c.NeedsMidRoundSync=false),
                ("empty", c=>c.UnreceivedEntityEventCount=0), ("complete", c=>c.LastRecvEntityEventID=600),
                ("pastEnd", c=>c.LastRecvEntityEventID=601), ("atTimeout", c=>c.MidRoundSyncTimeOut=10),
                ("pastTimeout", c=>c.MidRoundSyncTimeOut=9), ("deadline", c=>c.MidRoundSyncTimeOut++),
                ("first", c=>c.FirstNewEventID++), ("end", c=>c.UnreceivedEntityEventCount++),
                ("ack", c=>c.LastRecvEntityEventID++) })
            {
                var c = Primed();
                mutate(c);
                Expect("stall."+name,stalled(c,10),false);
                InGame.SetValue(c,true); c.NeedsMidRoundSync=true; c.UnreceivedEntityEventCount=600;
                c.FirstNewEventID=First; c.MidRoundSyncTimeOut=100; c.LastRecvEntityEventID=0;
                Expect("stall.restored."+name,stalled(c,10),false);
                for (int t=12;t<=18;t+=2)
                    if (stalled(c,t)) throw new InvalidOperationException("early restored stall");
                Expect("stall.rearmed."+name,stalled(c,20),true);
            }
            foreach (int delta in new[] {0,1,32767,32768,65535})
            {
                var c = Joiner(); c.NeedsMidRoundSync=false; c.LastRecvEntityEventID=65535;
                if (moving(c,0)) throw new InvalidOperationException("early progress");
                c.LastRecvEntityEventID=Id(65535+delta);
                Expect("moving.delta"+delta,moving(c,1),delta is >0 and <32768);
            }
            var live = Joiner(); live.NeedsMidRoundSync=false;
            Expect("moving.first",moving(live,0),false);
            live.LastRecvEntityEventID=1;
            Expect("moving.progress",moving(live,1),true);
            Expect("moving.recentAt2",moving(live,3),true);
            Expect("moving.recentOver2",moving(live,3.001),false);
            live.LastRecvEntityEventID=2;
            Expect("moving.gapOver2",moving(live,5.01),false);
            live.LastRecvEntityEventID=3;
            Expect("moving.afterGap",moving(live,6),true);
            live.LastRecvEntityEventID=2;
            Expect("moving.previousProgressStillRecent",moving(live,7),true);
            Expect("moving.regressionDoesNotRefresh",moving(live,8.001),false);
            live.LastRecvEntityEventID=4;
            Expect("moving.rollback",moving(live,7),false);

            var entity = Blank<Item>();
            var events = Enumerable.Range(0,65536).Select(i=>new E(entity,Id(First+i),default)).ToList();
            const int min = 24576;
            void Window(string name,int count,bool expected,int skip=0,int lag=0,int waterOffset=0,int endOffset=0)
            {
                ushort first=Id(First+skip), latest=Id(First+count-1+endOffset);
                Expect("pinned."+name,pinned(events.GetRange(0,count),first,Id(first-1+waterOffset),latest,Id(latest-lag)),expected);
            }
            Window("pressureEntryOnly",8192,false);
            Window("belowMin",min-1,false);
            Window("minWrapped",min,true);
            Window("maxSuffix",32767,true);
            Window("halfSpace",32768,false);
            Window("maxQueue",65535,true,skip:65535-min);
            Window("fullQueue",65536,false,skip:65536-min);
            Window("waterMismatch",min,false,waterOffset:1);
            Window("negativeStart",min,false,endOffset:1);
            Window("shortSuffix",min,false,skip:1);
            Window("lag256",min,true,lag:256);
            Window("lag257",min,false,lag:257);
            Window("peerBeforeStart",min,false,lag:min);
            Window("firstZeroWaterWrap",min+5536,true,skip:5536);
            var queue=events.GetRange(0,min);
            ushort water=Id(First-1), last=queue[^1].ID;
            var saved=queue[12];
            queue[12]=null;
            Expect("pinned.null",pinned(queue,First,water,last,last),false);
            queue[12]=queue[13];
            Expect("pinned.duplicate",pinned(queue,First,water,last,last),false);
            queue[12]=saved;

            Client Pick(string mode)
            {
                var join=Joiner(); var healthy=Joiner(); healthy.NeedsMidRoundSync=false;
                var peers=new List<Client>{join,healthy};
                var connection=join.Connection;
                var owner=mode=="owner" ? connection : null;
                if (mode=="sameConnection") Connection.SetValue(healthy,connection);
                if (mode=="noLink") Connection.SetValue(healthy,null);
                if (mode=="notInGame") InGame.SetValue(healthy,false);
                if (mode=="alsoSyncing") healthy.NeedsMidRoundSync=true;
                int lag=mode=="lag257" ? 257 : 256;
                healthy.LastRecvEntityEventID=Id(last-lag-1);
                for (int t=0;t<=10;t++)
                {
                    if (t==9 && mode!="motionless") healthy.LastRecvEntityEventID=Id(last-lag);
                    if (mode=="shortOwner") owner=t==9 ? connection : null;
                    if (mode=="shortNoLink") Connection.SetValue(join,t==9 ? null : connection);
                    if (mode=="shortLive") join.NeedsMidRoundSync=t!=9;
                    if (mode=="shortOutOfGame") InGame.SetValue(join,t!=9);
                    if (mode=="newLink" && t==9) Connection.SetValue(join,Link());
                    if (mode=="newClient" && t==9) peers[0]=join=Joiner();
                    if (mode=="absent" && t==9) continue;
                    var result=blocker(queue,peers,owner,mode=="badWater" ? First : water,last,t);
                    if (result!=null && (t!=10 || !ReferenceEquals(result,join))) throw new InvalidOperationException("wrong blocker");
                    if (t==10) return result;
                }
                throw new InvalidOperationException("missing decision");
            }
            Expect("blocker.lag256",Pick("lag256")!=null,true);
            foreach (string mode in new[]{"owner","noLink","notInGame","alsoSyncing","motionless","lag257",
                                          "badWater","newClient","shortLive","shortOutOfGame"})
                Expect("blocker."+mode,Pick(mode)!=null,false);
            // Characterization only. A returned client is not proof that such a topology
            // occurs in real play or that a disconnect occurred. Never bless it as a pass.
            foreach (string mode in new[]{"shortOwner","shortNoLink","newLink","sameConnection","absent"})
                Console.WriteLine($"observation={mode} selected={Pick(mode)!=null}");
            Expect("static_only.uninstalledAfter",Uninstalled(),true);
        }
        finally { reset(); }
    }
}
