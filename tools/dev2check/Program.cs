// CPU-only checks against the loaded game DLL. Never calls GameMain.Run.
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Barotrauma;
using HarmonyLib;
using Entry = Barotrauma.Either<Barotrauma.EntitySpawner.IEntitySpawnInfo, Barotrauma.EntitySpawner.EntityRemoveInfo>;
using Path = System.IO.Path;
#if CLIENT
[assembly:IgnoresAccessChecksTo("Barotrauma")]
#else
[assembly:IgnoresAccessChecksTo("DedicatedServer")]
#endif

static partial class Program
{
    static Assembly mod;
    static Harmony owner;
    static void Main(string[] args)
    {
        AssemblyLoadContext.Default.Resolving += (ctx,name) =>
        {
            foreach (var dir in args.Skip(1))
            {
                var file = Path.GetFullPath(Path.Combine(dir,name.Name + ".dll"));
                if (File.Exists(file)) return ctx.LoadFromAssemblyPath(file);
            }
            return null;
        };
        mod = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(args[0]));
        Test();
    }
    static Type Module(string name) => mod.GetType("ReboundGuard." + name, true);
    static T Stub<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    static void Expect(bool valid, string name) { if (!valid) throw new Exception(name); }
    static void Set(object obj, string field, object value) =>
        (AccessTools.Field(obj.GetType(), field) ?? AccessTools.Field(obj.GetType(), "<"+field+">k__BackingField")
            ?? throw new MissingFieldException(obj.GetType().Name,field)).SetValue(obj,value);
    static bool Ready(string name) => (bool)AccessTools.Field(Module(name), "Installed").GetValue(null);
    static void Switch(string key, bool value) => AccessTools.Field(Module("Settings"), key).SetValue(null,value);
    static void Install(string name)
    {
        AccessTools.Method(Module(name), "Install").Invoke(null,new object[] { owner });
        Expect(Ready(name), name + " not installed");
    }
    static void Patched(MethodInfo method, string name)
    {
        var code = PatchProcessor.GetCurrentInstructions(method);
        Expect(code.Any(op => op.operand is MethodInfo info && info.DeclaringType.Assembly == mod && info.Name == name), "missing call " + name);
    }
    static void Time(string tag, int count, Action<bool> action)
    {
        if (Environment.GetEnvironmentVariable("RA_DEV2_TIMING") != "1") return;
        var results = new List<(bool mode, double us, double bytes)>();
        for (int i = 0; i < 28; i++)
        {
            bool on = "ABBA"[i % 4] == 'B';
            action(on);
            long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
            for (int j = 0; j < count; j++) action(on);
            double us = Stopwatch.GetElapsedTime(start).TotalMicroseconds / count;
            double bytes = (GC.GetAllocatedBytesForCurrentThread() - before) / (double)count;
            if (i >= 4) results.Add((on,us,bytes));
        }
        foreach (bool b in new[] { false, true })
        {
            var times = results.Where(r => r.mode == b).OrderBy(r => r.us).ToArray();
            Console.WriteLine(FormattableString.Invariant($"bench,{tag},{b},{count},{(times[5].us+times[6].us)/2:F4},{times[5].bytes:F2}"));
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Test()
    {
        owner = new Harmony((string)AccessTools.Field(Module("Plugin"), "HarmonyId").GetRawConstantValue());
        AccessTools.PropertySetter(typeof(GameMain), "MainThread").Invoke(null, new object[] {Thread.CurrentThread});
        GameMain.GameSession = Stub<GameSession>();
        Install("ItemDispatch");
        Install("RemovalQueue");
        Install("CrewCandidates");
        Install("ItemCreation");
        Dispatch();
        Removals();
        Creation();
        Crew();
#if CLIENT
        Graphics();
#endif
        var other = new Harmony("dev2.check.foreign");
        var hook = new HarmonyMethod(typeof(Program), nameof(Observer));
        other.Patch(AccessTools.Method(typeof(Item), "Update", new[]{typeof(float),typeof(Camera)}), postfix:hook);
        other.Patch(AccessTools.Method(typeof(Submarine), "GetHulls"), postfix:hook);
        var refresh = AccessTools.Method(Module("FeatureGate"), "Refresh");
        refresh.Invoke(null,null);
        Expect(!Ready("ItemDispatch") && Ready("RemovalQueue") && Ready("CrewCandidates"),"conflict isolation");
        var pool = Module("CrewCandidates").GetNestedType("Pool`1", BindingFlags.NonPublic);
        bool PoolReady(Type t) => (bool)AccessTools.Field(pool.MakeGenericType(t), "Ready").GetValue(null);
        Expect(!PoolReady(typeof(Hull)) && PoolReady(typeof(Item)), "crew query isolation");
        var creation = Module("ItemCreation");
        bool Active(string part) => (bool)AccessTools.Field(creation, part+"Active").GetValue(null);
        other.Patch(AccessTools.DeclaredMethod(typeof(Barotrauma.Items.Components.ItemComponent),"Load",
            new[]{typeof(ContentXElement),typeof(Item),typeof(bool)}), postfix:hook);
        refresh.Invoke(null,null);
        Expect(!Active("types") && Active("defaults") && Ready("ItemCreation"), "independent setup paths");
        other.Patch(AccessTools.DeclaredMethod(typeof(SerializableProperty),"DeserializeProperties"),postfix:hook);
        other.Patch(AccessTools.DeclaredMethod(typeof(EntitySpawner),"IsInRemoveQueue"),postfix:hook);
        refresh.Invoke(null,null);
        Expect(!Ready("RemovalQueue") && !Ready("ItemCreation") && Ready("CrewCandidates"), "lifecycle fallback");
        Console.WriteLine("independent fallback for hulls, component load, properties and removal passed");
        owner.UnpatchSelf();
        other.UnpatchSelf();
        Console.WriteLine("dev2 late competing patches and teardown passed");
    }
    public static void Observer() { }

    delegate void Apply(float dt, Camera cam, ref Item previous);
    static readonly List<Item> updates = new();
    static bool mutate;
    static bool Seen(Item __instance)
    {
        if (mutate) { Item.ItemList.Add(Stub<Item>()); return false; }
        updates.Add(__instance);
        if (updates.Count == 1) { Item.ItemList[1].IsActive=true; Item.ItemList[11].IsActive=false; }
        return false;
    }
    static void Dispatch()
    {
        Patched(AccessTools.Method(typeof(MapEntity), "UpdateAll"), "Run");
        var apply = AccessTools.Method(Module("ItemDispatch"), "Run").CreateDelegate<Apply>();
        var enabled = AccessTools.Method(Module("ItemDispatch"), "Enabled").CreateDelegate<Func<bool>>();
        var list = Item.ItemList;
        for (int i = 0; i < 8192; i++)
        {
            Item item = Stub<Item>();
            item.IsActive = true;
            list.Add(item);
        }
        Expect(!enabled(),"dense step should run native");
        for (int i=0;i<list.Count;i++) list[i].IsActive = (i%11)==0;
        Expect(enabled(), "inactive scheduler");
        var method = AccessTools.DeclaredMethod(typeof(Item),"Update",new[]{typeof(float),typeof(Camera)});
        // Observe actual Update calls without constructing a game world.
        owner.Patch(method,prefix:new HarmonyMethod(typeof(Program),nameof(Seen)));
        Item previous=null;
        apply(0,null,ref previous);
        Expect(updates.SequenceEqual(list.Where(x=>x.IsActive)) && previous == list[^1] && updates[1] == list[1], "wake or order");
        mutate=true;
        try { apply(0,null,ref previous); throw new Exception("mutation not detected"); }
        catch (InvalidOperationException) { Expect(previous==list[0],"wrong faulting item"); }
        mutate=false;
        owner.Unpatch(method,HarmonyPatchType.Prefix,owner.Id);
        list.RemoveAt(list.Count-1);
        Switch("ScheduleActiveItems",false);
        Expect(!enabled(), "toggle ignored");
        Switch("ScheduleActiveItems",true);
        Console.WriteLine($"dispatch 8192 items, {updates.Count} live, dense fallback, same-step wake/sleep and mutation passed");
        foreach (var x in list) x.IsActive = false;
        Time("sleep8192", 100, on =>
        {
            Item last=null;
            if (on && enabled()) apply(0,null,ref last);
            else { foreach (var x in list) x.Update(0,null); }
        });
        list.Clear();
    }

    static void Removals()
    {
        var parent = Stub<EntitySpawner>();
        var queue = new Queue<Entry>();
        Set(parent, "spawnOrRemoveQueue", queue);
        var items = Enumerable.Range(0,1025).Select(_ => Stub<Item>()).ToArray();
        var rng = new Random(11540);
        void Add(int i) => queue.Enqueue(new EntitySpawner.EntityRemoveInfo(items[i], null));
        var setting = AccessTools.Field(Module("Settings"), "IndexRemovalQueue");
        for (int i = 0; i < 6000; i++)
        {
            if (i % 449 == 0) queue.Clear();
            if (i % 97 == 0) queue.TrimExcess();
            if (queue.Count > 0 && rng.Next(3) == 0) queue.Dequeue();
            if ((i % 9) == 0) queue.Enqueue(Stub<EntitySpawner.ItemSpawnInfo>());
            else Add(rng.Next(256));
            var x = items[rng.Next(355)];
            setting.SetValue(null,false);
            bool expected = parent.IsInRemoveQueue(x);
            setting.SetValue(null,true);
            Expect(parent.IsInRemoveQueue(x) == expected,"mixed removal queue " + i);
        }
        Console.WriteLine("removal queue 6000 mixed probes, duplicate/wrap/resize/clear passed");
        var entries = items.Take(1024).Select(x => (Entry)new EntitySpawner.EntityRemoveInfo(x,null)).ToArray();
        Time("enqueue1024", 3, on =>
        {
            setting.SetValue(null,on);
            queue.Clear();
            for (int i = 0; i < entries.Length; i++)
            {
                Expect(!parent.IsInRemoveQueue(items[i]), "stale queued entity");
                queue.Enqueue(entries[i]);
            }
        });
        setting.SetValue(null,true);
    }

    static void Crew()
    {
        var a = Stub<Submarine>();
        var b = Stub<Submarine>();
        var connected = new HashSet<Submarine>();
        Set(a,"connectedSubs",connected);
        Set(a,"<Info>k__BackingField",Stub<SubmarineInfo>());
        Set(b,"<Info>k__BackingField",Stub<SubmarineInfo>());
        void Check<T>(List<T> list, Func<bool,List<T>> query) where T : MapEntity
        {
            var pool=Module("CrewCandidates").GetNestedType("Pool`1",BindingFlags.NonPublic).MakeGenericType(typeof(T));
            Expect((bool)AccessTools.Field(pool,"Ready").GetValue(null), "missing pool " + typeof(T));
            for (int i=0; i<512; i++) { var x = Stub<T>(); x.Submarine = i%3==0 ? a : b; list.Add(x); }
            for (int i=0; i<128; i++)
            {
                if (i%5==0 && !connected.Remove(b)) connected.Add(b);
                list[i].Submarine = i%2==0 ? b : a;
                if (i%4==0) list.Add(Stub<T>());
                if (i%6==0) list.RemoveAt(2);
                if (i%9==0) list[i+5] = Stub<T>();
                var expected = list.FindAll(x => a.IsEntityFoundOnThisSub(x,true));
                var actual = query(true);
                Expect(actual.SequenceEqual(expected), "transfer " + typeof(T));
                actual.Clear();
                Expect(query(true).SequenceEqual(expected), "alias " + typeof(T));
            }
            var cache=AccessTools.Field(pool,"Cache").GetValue(null);
            Expect((bool)AccessTools.Method(cache.GetType(),"TryGetValue").Invoke(cache,new object[]{a,null}), "bypassed pool " + typeof(T));
            list.Clear();
        }
        Check(Item.ItemList,a.GetItems);
        Check(Hull.HullList,a.GetHulls);
        Check(Gap.GapList,a.GetGaps);
        Check(WayPoint.WayPointList,a.GetWaypoints);
        Check(Structure.WallList,a.GetWalls);
        Console.WriteLine("crew items/hulls/gaps/waypoints/walls 1280 independent results passed");
    }
}
namespace System.Runtime.CompilerServices
{
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple=true)]
    internal sealed class IgnoresAccessChecksToAttribute(string name):Attribute { public string AssemblyName {get;}=name; }
}
