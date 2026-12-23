// Private empty test server only. Auto-starts a protected round and exits the process.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using HarmonyLib;
using System.Linq;

public static class StartupHook
{
    private static MethodInfo executeCommand;
    private static PropertyInfo gameStarted, godMode, isDead;
    private static MemberInfo characterList;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly List<(double Time, double Work)> Samples = new(12000);
    private static double startTime, spawnTime, begin, tickStart;
    private static int before;
    private static bool initialized, spawned, done, settled;
    private static string path;
    private static int duration;

    public static void Initialize()
    {
        var game = Assembly.GetEntryAssembly();
        var console = game.GetType("Barotrauma.DebugConsole", true);
        var server = game.GetType("Barotrauma.Networking.GameServer", true);
        var character = game.GetType("Barotrauma.Character", true);
        var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        executeCommand = console.GetMethod("ExecuteCommand", flags);
        gameStarted = server.GetProperty("GameStarted", flags);
        characterList = (MemberInfo)character.GetProperty("CharacterList", flags) ?? character.GetField("CharacterList", flags);
        godMode = character.GetProperty("GodMode", flags);
        isDead = character.GetProperty("IsDead", flags);

        duration = int.Parse(Environment.GetEnvironmentVariable("EP_AUDIT_DURATION") ?? "24");
        path = Environment.GetEnvironmentVariable("EP_AUDIT_CSV");
        var harmony = new Harmony("local.projectep.bench");
        harmony.Patch(console.GetMethod("Update", flags), prefix: new HarmonyMethod(typeof(StartupHook), nameof(BeforeTick)));
        harmony.Patch(server.GetMethod("Update", flags, null, new[] { typeof(float) }, null), postfix: new HarmonyMethod(typeof(StartupHook), nameof(AfterNetwork)));
        Console.WriteLine($"EP_AUDIT_HOOK {game.GetName().Version}");
    }

    private static void Cmd(string command) => executeCommand.Invoke(null, new object[] { command });

    public static void BeforeTick()
    {
        tickStart = Clock.Elapsed.TotalMilliseconds;
        if (startTime == 0) { startTime = tickStart + 1000; }
        if (!initialized && tickStart > startTime)
        {
            initialized = true;
            Cmd("seed epaudit34");
            Cmd("submarine Berilia");
            Cmd("botcount 8");
            Cmd("start");
        }
    }

    private static int Characters(bool protect)
    {
        var list = characterList is PropertyInfo property ? property.GetValue(null) : ((FieldInfo)characterList).GetValue(null);
        int count = 0;
        foreach (object character in (IEnumerable)list)
        {
            if (protect) { godMode.SetValue(character, true); }
            if (!(bool)isDead.GetValue(character)) { count++; }
        }
        return count;
    }

    static object Get(object target,string name)
    {
        Type type=target as Type ?? target.GetType();
        var obj=target is Type ? null : target;
        var flags=(BindingFlags)60;
        return type.GetProperty(name,flags)?.GetValue(obj) ?? type.GetField(name,flags)?.GetValue(obj);
    }
    static Type T(string s)=>Assembly.GetEntryAssembly().GetType("Barotrauma."+s,true);
    static int Count(object list)=>(int)Get(list,"Count");
    static int Items()=>Count(Get(T("Item"),"ItemList"));
    static string Stats()=>$"items={Items()} chars={Characters(false)} physics={Count(Get(T("PhysicsBody"),"List"))} world={Count(Get(Get(T("GameMain"),"World"),"BodyList"))}";
    static int Enabled()=>((IEnumerable)Get(T("Character"),"CharacterList")).Cast<object>().Count(c=>(bool)Get(c,"Enabled"));
    static void Populate()
    {
        var pos=Get(Get(T("Submarine"),"MainSub"),"WorldPosition");
        var vec=pos.GetType();
        float x=(float)Get(pos,"X"), y=(float)Get(pos,"Y");
        object At(float dx,float dy)=>Activator.CreateInstance(vec,x+dx,y+dy);
        var anchor=((IList)Get(T("Character"),"CharacterList"))[0];
        T("Character").GetProperty("IsRemotePlayer").SetValue(anchor,true);
        var create=T("Character").GetMethods().First(m=>m.Name=="Create" && m.GetParameters()[0].ParameterType==typeof(string));
        var args=create.GetParameters().Select(p=>p.DefaultValue).ToArray();
        for(int i=0;i<324-before;i++)
        {
            args[0]=i<139?"tigerthresher":i<141?"hammerhead":"crawler";
            args[1]=At((i%24-12)*400,(i/24+4)*300);
            args[2]="load"+i;
            var c=create.Invoke(null,args);
            godMode.SetValue(c,true);
        }
        Console.WriteLine("CREW "+Stats());
    }
    static int staging;
    static void Fill()
    {
        var pos=Get(Get(T("Submarine"),"MainSub"),"WorldPosition");
        var vec=pos.GetType();
        float x=(float)Get(pos,"X"), y=(float)Get(pos,"Y");
        object At(float dx,float dy)=>Activator.CreateInstance(vec,x+dx,y+dy);
        var find=T("ItemPrefab").GetMethod("Find",new[]{typeof(string),Assembly.Load("BarotraumaCore").GetType("Barotrauma.Identifier",true)});
        var steel=find.Invoke(null,new object[]{"Steel",Activator.CreateInstance(Assembly.Load("BarotraumaCore").GetType("Barotrauma.Identifier",true),"steel")});
        var ctor=T("Item").GetConstructors().First(c=>c.GetParameters()[1].ParameterType==vec);
        var a=ctor.GetParameters().Select(p=>p.DefaultValue).ToArray();
        a[0]=steel; a[2]=null;
        int count=5680-Items();
        for(int i=0;i<count;i++)
        {
            a[1]=At((i%100-50)*60,-1200-(i/100)*60);
            ctor.Invoke(a);
        }
    }
    static double next;
    public static void AfterNetwork(object __instance)
    {
        if (done || !initialized || !(bool)gameStarted.GetValue(__instance)) { return; }
        var end = Clock.Elapsed.TotalMilliseconds;
        if (spawnTime == 0) { spawnTime = end + 1500; }
        if (!spawned && end >= spawnTime)
        {
            spawned = true;
            Cmd("enablecheats");
            Cmd("godmode_mainsub");
            before = Characters(true);
            Console.WriteLine("INITIAL "+Stats());
            Populate();
        }
        if(!spawned) return;
        if(++staging<4) { Characters(true); return; }
        if(staging==4)
        {
            Fill();
            Console.WriteLine("REQUESTED "+Stats());
            begin = Clock.Elapsed.TotalMilliseconds + 8000;
        }

        var timer=__instance.GetType().GetProperty("EndRoundTimer");
        if(timer!=null && (float)timer.GetValue(__instance)>60f) timer.SetValue(__instance,1f);
        if(tickStart>=next)
        {
            Console.WriteLine($"SAMPLE ms={tickStart-begin:F1} n={Samples.Count} {Stats()} enabled={Enabled()} total={Count(Get(T("Character"),"CharacterList"))} rss={Environment.WorkingSet}");
            next=tickStart+5000;
        }
        if (!settled && tickStart < begin) { Characters(true); return; }
        if (!settled)
        {
            settled = true; next=tickStart+5000; Console.WriteLine("READY "+Stats()); begin=tickStart;
            Console.WriteLine($"EP_AUDIT_SCENARIO base={before} live={Characters(false)} enabled={Enabled()}");
        }
        if (tickStart < begin + duration * 1000)
        {
            Samples.Add((tickStart - begin, end - tickStart));
            return;
        }
        done = true;
        using (var writer = new StreamWriter(path))
        {
            writer.WriteLine("elapsed_ms,work_ms");
            foreach (var (time, work) in Samples)
            {
                writer.WriteLine(FormattableString.Invariant($"{time:F4},{work:F4}"));
            }
        }
        Console.WriteLine($"EP_AUDIT_FINISHED live={Characters(false)} samples={Samples.Count}");
        Console.WriteLine("END "+Stats()); Environment.Exit(0);
    }
}
