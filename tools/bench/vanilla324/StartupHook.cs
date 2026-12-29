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
using System.Linq.Expressions;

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
    private static int fixedTicks, warmup, remaining;
    private static Func<object, bool> enabled, dead;
    private static IList actors;
    private static long allocated, pause;
    private static int gc0, gc1, gc2;
    private static Frame[] frames;
    private static Func<int> itemsNow, bodiesNow, worldNow;
    private static bool ablate;
    private static string processArm;
    private static long initialScans, initialRules;

    // Keep both transpilers installed, but exercise only their native fallbacks.
    private static void ParkScanPatches()
    {
        BindFlags();
        if (!(bool)localsFlag.GetValue(null) || !(bool)rulesFlag.GetValue(null))
            throw new InvalidOperationException("Expected two enabled scan patches");
        localsFlag.SetValue(null, false);
        rulesFlag.SetValue(null, false);
        CheckProcessArm(false);
        Console.WriteLine($"RA_SCAN_PARKED counts={initialScans},{initialRules}");
    }

    private static void CheckProcessArm(bool finish)
    {
        var assembly = AppDomain.CurrentDomain.GetData("ReboundGuard.ActiveInstance").GetType().Assembly;
        var settings = assembly.GetType("ReboundGuard.Settings", true);
        bool enabled = processArm == "D";
        long Read(string name)
        {
            var type = assembly.GetType("ReboundGuard." + name, true);
            if ((bool)settings.GetField("Lab" + name).GetValue(null) != enabled ||
                (bool)AccessTools.Field(type, "Installed").GetValue(null) != (processArm != "A"))
                throw new InvalidOperationException("Unexpected scan configuration: " + name);
            return (long)AccessTools.Field(type, "Scans").GetValue(null);
        }
        if ((bool)settings.GetField("LabItemTagScreen").GetValue(null))
            throw new InvalidOperationException("Tag screen must be off");
        long scans = Read("CandidateLocals"), rules = Read("ItemTargetRules");
        if (finish)
            Console.WriteLine($"RA_SCAN_PROCESS arm={processArm} initial={initialScans},{initialRules} final={scans},{rules}");
        else
            (initialScans, initialRules) = (scans, rules);
    }
    private static FieldInfo localsFlag, rulesFlag, localCount, ruleCount;
    // Williams design. Every treatment has every position and every directed
    // within-row transition once. Four consecutive ticks per treatment.
    private const string Order = "ABDCBCADCDBADACB";
    private static char Arm(int index) => Order[index / 4 % Order.Length];
    private static void SelectArm(int index)
    {
        if (index % 4 != 0) return;
        char arm = Arm(index);
        localsFlag.SetValue(null, arm == 'B' || arm == 'D');
        rulesFlag.SetValue(null, arm == 'C' || arm == 'D');
    }

    private static Func<long> scansNow, rulesNow;
    private static (long scans, long rules)[] boundaries;

    private static void MarkScans(int index)
    {
        if (boundaries != null) boundaries[index] = (scansNow(), rulesNow());
    }

    private static void BindFlags()
    {
        var plugin = AppDomain.CurrentDomain.GetData("ReboundGuard.ActiveInstance");
        var assembly = plugin.GetType().Assembly;
        var settings = assembly.GetType("ReboundGuard.Settings", true);
        localsFlag = settings.GetField("LabCandidateLocals");
        rulesFlag = settings.GetField("LabItemTargetRules");
        FieldInfo Counter(string name)
        {
            var type = assembly.GetType("ReboundGuard." + name, true);
            if (!(bool)AccessTools.Field(type, "Installed").GetValue(null))
                throw new InvalidOperationException("Unavailable arm: " + name);
            return AccessTools.Field(type, "Scans");
        }
        localCount = Counter("CandidateLocals");
        ruleCount = Counter("ItemTargetRules");
        if (Environment.GetEnvironmentVariable("RA_SCAN_COUNTS") == "1")
        {
            if ((bool)settings.GetField("LabItemTagScreen").GetValue(null))
                throw new InvalidOperationException("Tag screen must be off");
            Func<long> Getter(FieldInfo field) =>
                Expression.Lambda<Func<long>>(Expression.Field(null, field)).Compile();
            scansNow = Getter(localCount);
            rulesNow = Getter(ruleCount);
            boundaries = new (long, long)[fixedTicks + 1];
        }
    }
    private struct Frame
    {
        internal int Live, Enabled, Gen0, Gen1, Gen2, Items, Physics, World;
        internal long Bytes, Pause;
    }

    // Compile the same read-only public game counters used by Stats once,
    // including the root lookup in case the list itself changes.
    private static Func<int> CountGetter(string type, string member, string nested = null)
    {
        var root = T(type);
        var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        var info = (MemberInfo)root.GetProperty(member, flags) ?? root.GetField(member, flags);
        Expression value = Expression.MakeMemberAccess(null, info);
        if (nested != null) value = Expression.PropertyOrField(value, nested);
        var counter = value.Type.GetProperty("Count") ?? value.Type.GetInterfaces()
            .Select(i => i.GetProperty("Count")).First(p => p != null);
        var count = Expression.Property(value, counter);
        return Expression.Lambda<Func<int>>(count).Compile();
    }

    private static Func<object, bool> Getter(Type type, string name)
    {
        var input = Expression.Parameter(typeof(object));
        var body = Expression.PropertyOrField(Expression.Convert(input, type), name);
        return Expression.Lambda<Func<object, bool>>(body, input).Compile();
    }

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
        fixedTicks = int.Parse(Environment.GetEnvironmentVariable("RA_FIXED_TICKS") ?? "0");
        ablate = Environment.GetEnvironmentVariable("RA_SCAN_ABLATION") == "1";
        if (ablate && (fixedTicks <= 0 || fixedTicks % 64 != 0 || !File.Exists(".ra-isolated-lab")))
            throw new ArgumentException("Ablation needs an isolated server and whole 64-tick blocks");
        warmup = int.Parse(Environment.GetEnvironmentVariable("RA_WARMUP_TICKS") ?? "0");
        processArm = Environment.GetEnvironmentVariable("RA_SCAN_PROCESS");
        if (processArm != null && ((processArm != "A" && processArm != "D" && processArm != "I") ||
            fixedTicks != 512 || warmup != 120 || ablate || !File.Exists(".ra-isolated-lab") ||
            new[] { "RA_TAG_PAIRS", "RA_READER_PAIRS", "RA_READER_CHECK", "RA_ALLOCATIONS", "RA_SCAN_COUNTS" }
                .Any(k => Environment.GetEnvironmentVariable(k) != null)))
            throw new ArgumentException("Invalid independent scan run");
        TagPairs.Configure(fixedTicks,warmup,ablate);
        ReaderCheck.Configure(fixedTicks,warmup,ablate);
        if (fixedTicks < 0 || fixedTicks > 100000 || warmup < 0 || warmup > 10000 ||
            duration < 1 || string.IsNullOrEmpty(path)) throw new ArgumentException("Invalid capture arguments");
        if (fixedTicks > 0)
        {
            frames = new Frame[fixedTicks];
            if (Environment.GetEnvironmentVariable("RA_WINDOWS_COST") == "1")
                HostSamples.Enable(fixedTicks);
            if (Environment.GetEnvironmentVariable("RA_LINUX_CPU") == "1")
                LinuxCpu.Enable(fixedTicks);
            Samples.Capacity = Math.Max(Samples.Capacity, fixedTicks);
            enabled = Getter(character, "Enabled");
            dead = Getter(character, "IsDead");
            if (Environment.GetEnvironmentVariable("RA_WORLD_COUNTS") == "1")
            {
                itemsNow = CountGetter("Item", "ItemList");
                bodiesNow = CountGetter("PhysicsBody", "List");
                worldNow = CountGetter("GameMain", "World", "BodyList");
                if (Environment.GetEnvironmentVariable("RA_ACTIVITY") == "1")
                    ActivitySamples.Configure(fixedTicks, CountGetter("AITarget","List"),
                        CountGetter("GameMain","World","JointList"), T("GameMain"));
            }
        }
        var harmony = new Harmony("local.projectep.bench");
        harmony.Patch(console.GetMethod("Update", flags), prefix: new HarmonyMethod(typeof(StartupHook), nameof(BeforeTick)));
        harmony.Patch(server.GetMethod("Update", flags, null, new[] { typeof(float) }, null), postfix: new HarmonyMethod(typeof(StartupHook), nameof(AfterNetwork)));
        Console.WriteLine($"EP_AUDIT_HOOK {game.GetName().Version}");
    }

    private static void Cmd(string command) => executeCommand.Invoke(null, new object[] { command });

    public static void BeforeTick()
    {
        tickStart = Clock.Elapsed.TotalMilliseconds;
        // Stop on the next boundary, before the next simulation or a final sample.
        if (fixedTicks > 0 && staging >= 4 && !done)
        {
            HostSamples.Mark(Samples.Count);
            LinuxCpu.Mark(Samples.Count);
            TagPairs.Sample(Samples.Count,remaining);
            ReaderCheck.Sample(Samples.Count,remaining);
            if (settled && Samples.Count > 0) CloseFrame();
            AllocationSamples.Mark(Samples.Count);
            MarkScans(Samples.Count);
            if (Samples.Count == fixedTicks)
            {
                Finish(tickStart - begin);
                return;
            }
            if (processArm != null && remaining == 0 && !settled) CheckProcessArm(false);
            allocated = GC.GetAllocatedBytesForCurrentThread();
            pause = GC.GetTotalPauseDuration().Ticks;
            gc0 = GC.CollectionCount(0);
            gc1 = GC.CollectionCount(1);
            gc2 = GC.CollectionCount(2);
            if (ablate && settled) SelectArm(Samples.Count);
        }
        if (startTime == 0) { startTime = tickStart + 1000; }
        if (!initialized && tickStart > startTime)
        {
            initialized = true;
            if (Environment.GetEnvironmentVariable("RA_READER_CHECK") is string mode) ReaderCheck.Run(mode);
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
    static void CloseFrame()
    {
        ref Frame f = ref frames[Samples.Count - 1];
        f.Bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        f.Pause = GC.GetTotalPauseDuration().Ticks - pause;
        f.Gen0 = GC.CollectionCount(0) - gc0;
        f.Gen1 = GC.CollectionCount(1) - gc1;
        f.Gen2 = GC.CollectionCount(2) - gc2;
    }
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
            if (ablate) BindFlags();
            if (processArm == "I") ParkScanPatches();
            TagPairs.Bind();
            AllocationSamples.Bind(fixedTicks, warmup, ablate);
            Fill();
            Console.WriteLine("REQUESTED "+Stats());
            begin = Clock.Elapsed.TotalMilliseconds + 8000;
            remaining = warmup;
        }

        var timer=__instance.GetType().GetProperty("EndRoundTimer");
        if(timer!=null && (float)timer.GetValue(__instance)>60f) timer.SetValue(__instance,1f);
        if(tickStart>=next)
        {
            Console.WriteLine($"SAMPLE ms={tickStart-begin:F1} n={Samples.Count} {Stats()} enabled={Enabled()} total={Count(Get(T("Character"),"CharacterList"))} rss={Environment.WorkingSet}");
            next=tickStart+5000;
        }
        if (!settled && (warmup > 0 ? remaining-- > 0 : tickStart < begin))
        {
            Characters(true);
            if (ablate) SelectArm(0);
            if (remaining < 4) ActivitySamples.Capture(0);
            return;
        }
        if (!settled)
        {
            settled = true; next=tickStart+5000; Console.WriteLine("READY "+Stats()); begin=tickStart;
            Console.WriteLine($"EP_AUDIT_SCENARIO base={before} live={Characters(false)} enabled={Enabled()}");
            if (fixedTicks > 0)
            {
                Console.WriteLine($"RA_FIXED ticks={fixedTicks} warmup={warmup} thread={Environment.CurrentManagedThreadId}");
                var level = Get(T("Level"), "Loaded");
                var sub = Get(T("Submarine"), "MainSub");
                Console.WriteLine($"RA_LEVEL seed={Get(level, "Seed")} sub={Get(Get(sub, "Info"), "Name")}");
            }
        }
        if (fixedTicks > 0)
        {
            ref Frame f = ref frames[Samples.Count];
            if (itemsNow != null)
            {
                f.Items = itemsNow();
                f.Physics = bodiesNow();
                f.World = worldNow();
                ActivitySamples.Capture(Samples.Count);
            }
            actors = (IList)(characterList is PropertyInfo property ? property.GetValue(null) : ((FieldInfo)characterList).GetValue(null));
            for (int i = 0; i < actors.Count; ++i)
            {
                var actor = actors[i];
                if (!dead(actor)) f.Live++;
                if (enabled(actor)) f.Enabled++;
            }
        }
        if (fixedTicks > 0 || tickStart < begin + duration * 1000)
        {
            Samples.Add((tickStart - begin, end - tickStart));
            return;
        }
        Finish(tickStart - begin);
    }

    static void Finish(double boundary)
    {
        done = true;
        if (fixedTicks > 0)
        {
            if (processArm != null) CheckProcessArm(true);
            HostSamples.Save(path + ".host");
            LinuxCpu.Save(path + ".cpu");
            TagPairs.Save(path + ".tags");
            ReaderCheck.Save(path + ".reader");
            ActivitySamples.Save(path + ".activity");
            AllocationSamples.Save(path);
            if (itemsNow != null)
            {
                using var counts = new StreamWriter(path + ".world");
                counts.WriteLine("tick,items,physics,world");
                for (int i = 0; i < Samples.Count; i++)
                {
                    var f = frames[i];
                    counts.WriteLine(FormattableString.Invariant($"{i+1},{f.Items},{f.Physics},{f.World}"));
                }
            }
            using var detail = new StreamWriter(path + ".frames");
            if (ablate)
            {
                Console.WriteLine($"RA_ABLATION scans={localCount.GetValue(null)} rules={ruleCount.GetValue(null)}");
                if (boundaries != null)
                {
                    Console.WriteLine($"RA_SCAN_COUNTS initial={boundaries[0].scans},{boundaries[0].rules}");
                    using var file = new StreamWriter(path + ".scans");
                    file.WriteLine("tick,scans,rules");
                    for (int i = 0; i < fixedTicks; i++)
                    {
                        var a = boundaries[i];
                        var b = boundaries[i+1];
                        file.WriteLine($"{i+1},{b.scans-a.scans},{b.rules-a.rules}");
                    }
                }
                SelectArm(8);
            }
            detail.WriteLine("tick,interval_ms,work_ms,live,enabled,main_bytes,gc_pause_ms,gen0,gen1,gen2" + (ablate ? ",arm" : ""));
            for (int i = 0; i < Samples.Count; i++)
            {
                double stop = i + 1 == Samples.Count ? boundary : Samples[i+1].Time;
                var f = frames[i];
                detail.WriteLine(FormattableString.Invariant($"{i+1},{stop-Samples[i].Time:F4},{Samples[i].Work:F4},{f.Live},{f.Enabled},{f.Bytes},{f.Pause/10000.0:F4},{f.Gen0},{f.Gen1},{f.Gen2}") + (ablate ? "," + Arm(i) : ""));
            }
        }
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
