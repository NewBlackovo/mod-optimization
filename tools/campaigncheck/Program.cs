// Offline test against the real server assembly. No world, socket or graphics device.
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Path = System.IO.Path;

AssemblyLoadContext.Default.Resolving += (ctx, name) =>
{
    foreach (var dir in args.Skip(1))
    {
        var file = Path.GetFullPath(Path.Combine(dir, name.Name + ".dll"));
        if (File.Exists(file)) return ctx.LoadFromAssemblyPath(file);
    }
    return null;
};
Run(AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(args[0])));

[MethodImpl(MethodImplOptions.NoInlining)]
static void Run(Assembly assembly)
{
    Type Module(string name) => assembly.GetType("ReboundGuard." + name, true);
    T Stub<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    void Assert(bool valid, string name) { if (!valid) throw new Exception(name); }
    void Set(object obj, string key, object value) => AccessTools.Field(obj.GetType(), key).SetValue(obj, value);
    bool Ready(string name) => (bool)AccessTools.Field(Module(name), "Installed").GetValue(null);
    void Switch(string key, bool enabled) => AccessTools.Field(Module("Settings"), key).SetValue(null, enabled);
    var owner = new Harmony((string)AccessTools.Field(Module("Plugin"), "HarmonyId").GetRawConstantValue());
    foreach (var name in new[] { "TargetPlans", "PowerDispatch", "CrewCandidates" })
    {
        AccessTools.Method(Module(name), "Install").Invoke(null, new object[] { owner });
        Assert(Ready(name), name + " missing");
    }
    AccessTools.PropertySetter(typeof(GameMain), "MainThread").Invoke(null, new object[] { Thread.CurrentThread });
    GameMain.GameSession = Stub<GameSession>();
    var item = Stub<Item>();
    var prefab = Stub<ItemPrefab>();
    Set(item, "Prefab", prefab);
    var tags = new HashSet<Identifier>();
    Set(item, "tags", tags);
    var filters = new[] { "blue", "red", "green", "white", "gold", "black", "pink" }
        .Select(x => x.ToIdentifier()).ToImmutableHashSet();
    var ids = filters.ToArray();
    for (int i = 0; i < 1000; ++i)
    {
        var fixedTags = i % 5 == 0 ? ImmutableHashSet.Create(ids[0]) : ImmutableHashSet<Identifier>.Empty;
        Set(prefab, "tags", fixedTags);
        tags.Clear();
        tags.Add(i % 2 == 0 ? ids[i % ids.Length] : "other".ToIdentifier());
        Assert(item.HasTag(filters) == filters.Any(item.HasTag), "stale target");
    }
    var sub = Stub<Submarine>();
    var other = Stub<Submarine>();
    var connected = new HashSet<Submarine>();
    Set(sub, "connectedSubs", connected);
    Set(sub, "<Info>k__BackingField", Stub<SubmarineInfo>());
    Set(other, "<Info>k__BackingField", Stub<SubmarineInfo>());
    var all = Item.ItemList;
    for (int i = 0; i < 4096; i++)
    {
        var candidate = Stub<Item>();
        candidate.Submarine = i % 3 == 0 ? sub : other;
        all.Add(candidate);
    }
    var rng = new Random(11540);
    for (int i = 0; i < 128; i++)
    {
        if (i % 7 == 0) { if (!connected.Remove(other)) connected.Add(other); }
        if (i % 5 == 0) all[rng.Next(all.Count)] = Stub<Item>();
        all[rng.Next(all.Count)].Submarine = i % 2 == 0 ? other : sub;
        var expected = all.FindAll(x => sub.IsEntityFoundOnThisSub(x, true));
        var actual = sub.GetItems(true);
        Assert(actual.SequenceEqual(expected), "wrong boat or order");
        actual.Clear();
        Assert(sub.GetItems(true).SequenceEqual(expected), "shared mutable list");
    }
    var pins = new List<ItemComponent> { Stub<Powered>(), Stub<Powered>() };
    Set(item, "componentsByType", new Dictionary<Type, List<ItemComponent>> { [typeof(Powered)] = pins });
    var openMethod = AccessTools.Method(Module("PowerDispatch"), "Open");
    var powerIL = PatchProcessor.GetCurrentInstructions(AccessTools.Method(typeof(Powered), "UpdatePower"));
    Assert(powerIL.Count(instruction => instruction.Calls(openMethod)) == 3, "power dispatch must replace exactly three loops");
    var open = openMethod.CreateDelegate<Func<Item, IEnumerator<Powered>>>();
    using (var a = open(item))
    using (var b = open(item))
    {
        Assert(a.MoveNext() && b.MoveNext() && a.MoveNext() && a.Current == pins[1] && b.Current == pins[0], "cursor alias");
        pins.RemoveAt(0);
        try { b.MoveNext(); throw new Exception("lost List<T> mutation guard"); }
        catch (InvalidOperationException) { }
    }
    Console.WriteLine("campaign checks passed: targets=1000 crew=256 power=3-sites+order+reentry+mutation");
    if (Environment.GetEnvironmentVariable("RA_CAMPAIGN_TIMING") == "1")
    {
        void Time(string key, int n, Func<int> work)
        {
            var records = new List<(bool on, double ms, long bytes)>();
            int checksum = 0;
            for (int j = 0; j < 16; j++)
            {
                bool on = j % 4 == 0 || j % 4 == 3;
                Switch(key, on);
                var watch = System.Diagnostics.Stopwatch.StartNew();
                long start = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < n; i++) checksum += work();
                records.Add((on, watch.Elapsed.TotalMilliseconds, GC.GetAllocatedBytesForCurrentThread() - start));
            }
            foreach (bool value in new[] {false, true})
            {
                var samples = records.Skip(4).Where(r => r.on == value).OrderBy(r => r.ms).ToArray();
                Console.WriteLine($"{key}={value} n={n} ms={(samples[2].ms+samples[3].ms)/2:F3} bytes={samples[2].bytes} sum={checksum}");
            }
        }
        Time("ShareTargetPlans", 100000, () => item.HasTag(filters) ? 1 : 0);
        Time("ShareCrewCandidates", 1000, () => sub.GetItems(true).Count);
        Time("IndexPowerDispatch", 100000, () => { using var e = open(item); return e.MoveNext() ? 1 : 0; });
    }
    var foreign = new Harmony("test.campaign.foreign");
    foreign.Patch(AccessTools.Method(typeof(Item), "HasTag", new[] { typeof(Identifier) }),
        postfix: new HarmonyMethod(typeof(OtherMod), nameof(OtherMod.After)));
    AccessTools.Method(Module("FeatureGate"), "Refresh").Invoke(null, null);
    Assert(!Ready("TargetPlans") && Ready("PowerDispatch") && Ready("CrewCandidates"), "wrong conflict boundary");
    Console.WriteLine("late foreign tag patch isolated");
    foreign.UnpatchSelf();
    owner.UnpatchSelf();
}

static class OtherMod { public static void After() { } }
