// Offline only. Loads compiled code as a library, never enters the game loop.
// Full collections here distinguish an RA root from uncollected test objects.
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;
using Event = Barotrauma.Networking.ServerEntityEvent;
[assembly: IgnoresAccessChecksTo("DedicatedServer")]
[assembly: IgnoresAccessChecksTo("BarotraumaCore")]

static partial class Program
{
    static void Main(string[] args)
    {
        var dirs = args.Skip(2).Select(Path.GetFullPath).ToArray();
        AssemblyLoadContext.Default.Resolving += (ctx, name) =>
        {
            foreach (var dir in dirs)
            {
                var path = Path.Combine(dir, name.Name + ".dll");
                if (File.Exists(path)) return ctx.LoadFromAssemblyPath(path);
            }
            return null;
        };
        mod = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(args[1]));
        if (args[0] != "dev2" && args[0] != "dev3") throw new ArgumentException("dev2 or dev3");
        Run(args[0] == "dev3");
    }

    static Assembly mod;
    const BindingFlags All = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static Type T(string name) => mod.GetType("ReboundGuard." + name, true);
    static object Field(string name, string field) => T(name).GetField(field, All).GetValue(null);
    static object Call(string name, string method, params object[] args) =>
        T(name).GetMethod(method, All).Invoke(null, args);
    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
    static T Blank<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

    // Each list deliberately stays alive, as when the owner reuses it. The old
    // data is removed by the owner and must not linger solely through an index.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference[] Seed(List<Item> items, List<PhysicsBody> bodies, List<Event> unique, List<Event> pending)
    {
        var clean = Blank<Item>();
        var body = Blank<PhysicsBody>();
        var collider = Blank<PhysicsBody>();
        var first = Blank<Item>();
        var second = Blank<Item>();
        items.Add(clean);
        bodies.Add(body);
        unique.Add(new Event(first, 7, default));
        pending.Add(new Event(second, 8, default));
        Check((bool)Call("CleanableItemIndex", "Contains", items, clean), "cleanable lookup");
        Call("ActiveBodyIndex", "Rebuild", bodies);
        ((HashSet<PhysicsBody>)Field("ColliderUpdateFix", "UpdatedThisStep")).Add(collider);
        Check((bool)Call("EntityEventIndex", "ContainsDuplicate", unique, unique[0]), "unique lookup");
        Check((int)Call("PendingEventIndex", "LoopCount", pending, pending[0]) == 1, "pending lookup");
        items.Clear();
        bodies.Clear();
        unique.Clear();
        pending.Clear();
        return new[] { new WeakReference(clean), new WeakReference(body), new WeakReference(collider),
            new WeakReference(first), new WeakReference(second) };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Survivors(WeakReference[] records)
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true);
        return records.Count(w => w.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference[] SeedDisconnect(Queue<Entity>[] queues)
    {
        var clients = (Client[])Field("RecipientIndex", "clients");
        var refs = new List<WeakReference>();
        for (int i = 0; i < queues.Length; i++)
        {
            clients[i] = Blank<Client>();
            var item = Blank<Item>();
            var queue = queues[i] = new Queue<Entity>();
            queue.Enqueue(item);
            var index = Call("NetworkQueuePatch", "Index", queue);
            Check((bool)index.GetType().GetMethod("Contains").Invoke(index, new object[] { queue, item }),
                "queue membership");
            Call("NetworkQueuePatch", "Finish");
            queue.Clear();
            refs.Add(new WeakReference(item));
            refs.Add(new WeakReference(clients[i]));
        }
        Call("RoundRetention", "AfterDisconnect", false);
        Call("RoundRetention", "BeforeNetworkUpdate");
        Check(clients.All(c => c != null), "skipped original must leave slots alone");
        Call("RoundRetention", "AfterDisconnect", true);
        Check(clients.All(c => c != null), "in-flight write invalidated");
        Call("RoundRetention", "BeforeNetworkUpdate");
        Check(clients.All(c => c == null), "stale recipient");
        return refs.ToArray();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference[] CheckHeadRemoval(List<Event> pending)
    {
        var item = Blank<Item>();
        var first = new Event(item, 1, default);
        var second = new Event(item, 2, default);
        pending.Add(first);
        pending.Add(second);
        Check((int)Call("PendingEventIndex", "LoopCount", pending, second) == 2, "pending rank");
        object table = Field("PendingEventIndex", "states");
        var args = new object[] { pending, null };
        Check((bool)table.GetType().GetMethod("TryGetValue").Invoke(table, args), "missing pending state");
        var state = args[1];
        // Simulate a validated prefix deletion just before Sync, leaving
        // the unexpired event and source list alive.
        pending.RemoveAt(0);
        Call("PendingEventIndex", "Sync", state, pending);
        return new[] { new WeakReference(first), new WeakReference(second) };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RecordAndUnload()
    {
        Item.ItemList.Add(Blank<Item>());
        Call("RoundRetention", "Sample");
        Item.ItemList.Clear();
        Call("RoundRetention", "AfterUnload", true);
        Call("RoundRetention", "AfterUnload", true);
    }

    static void CheckDiagnostics()
    {
        Check(Item.ItemList.Count == 0, "expected an isolated process");
        T("Settings").GetField("DetailedDiagnostics", All).SetValue(null, true);
        var metrics = (SortedDictionary<string, double>)Field("MetricsCsv", "Counters");
        for (int i = 1; i <= 20; i++)
        {
            RecordAndUnload();
            if (OwnsRoundCaches)
            {
                Check(metrics["ret_target_entries_released"] == 4096 &&
                    metrics["ret_payload_entries_released"] == 4096 &&
                    metrics["ret_recipient_bytes_released"] == 4980736, "cumulative release accounting");
                Check(metrics["ret_full_gc_index"] > 0 && metrics["ret_full_used_mb"] > 0 &&
                    metrics["ret_full_loh_used_mb"] >= 0 && metrics["ret_full_fragmented_mb"] >= 0 &&
                    metrics["ret_full_committed_mb"] >= metrics["ret_full_used_mb"], "full collection snapshot");
            }
            Survivors(Array.Empty<WeakReference>());
            Check(metrics["ret_round"] == i && metrics["ret_window"] == 1, "repeated unload inflated rounds");
            Check(metrics["ret_old_after_gen2"] == Math.Min(i - 1, 18) &&
                metrics["ret_old_alive_after_gen2"] == 0, "weak cohort not bounded or retained");
        }
        var externallyRooted = Blank<Item>();
        Item.ItemList.Add(externallyRooted);
        Call("RoundRetention", "Sample");
        Item.ItemList.Clear();
        Call("RoundRetention", "AfterUnload", true);
        Survivors(Array.Empty<WeakReference>());
        Call("RoundRetention", "Sample");
        Check(metrics["ret_old_alive_after_gen2"] == 1 && metrics["ret_old_item_after_gen2"] == 1 &&
            metrics["ret_old_body_after_gen2"] == 0 && metrics["ret_old_character_after_gen2"] == 0 &&
            metrics["ret_old_level_after_gen2"] == 0, "external item not observed");
        GC.KeepAlive(externallyRooted);
        Call("RoundRetention", "Reset");
        if (OwnsRoundCaches) Check((long)Field("RoundRetention", "TargetsReleased") == 0 &&
            (long)Field("RoundRetention", "PayloadsReleased") == 0 &&
            (long)Field("RoundRetention", "RecipientBytesReleased") == 0, "plugin reset retained counters");
        Check(Field("RoundRetention", "current") == null && ((Array)Field("RoundRetention", "previous"))
            .Cast<object>().All(x => x == null), "diagnostics still retained");
    }

    static void Run(bool dev3)
    {
        var harmony = new Harmony((string)Field("Plugin", "HarmonyId"));
        foreach (var feature in new[] { "EntityEventIndex", "PendingEventIndex" }) Call(feature, "Install", harmony);
        if (dev3)
        {
            Call("RoundRetention", "Install", harmony);
            Check((bool)Field("RoundRetention", "Installed") && (bool)Field("RoundRetention", "ConnectionHook"),
                "lifetime hooks not installed");
            var queues = new Queue<Entity>[32];
            Check(Survivors(SeedDisconnect(queues)) == 0, "disconnected clients or old queue items retained");
            GC.KeepAlive(queues);
            Call("RoundRetention", "Sample");
            Check(Field("RoundRetention", "current") == null, "probes enabled by default");
        }
        var items = new List<Item>();
        var bodies = new List<PhysicsBody>();
        var unique = new List<Event>();
        var pending = new List<Event>();
        var counts = (Dictionary<Item, int>)Field("CleanableItemIndex", "counts");
        var positions = (Dictionary<PhysicsBody, int>)Field("ActiveBodyIndex", "Positions");
        int peak = counts.EnsureCapacity(8192);
        positions.EnsureCapacity(8192);
        int before = 0, after = 0;
        for (int round = 1; round <= 18; round++)
        {
            var weak = Seed(items, bodies, unique, pending);
            if (dev3) Call("RoundRetention", "AfterUnload", false);
            before += Survivors(weak);
            // Existing dev2 end-round finalizers. No vanilla entity list is
            // handed to a cleanup routine, and all source owners stay rooted.
            Call("NetworkQueuePatch", "Reset");
            Call("NearbyItemIndex", "ResetCache");
            if (dev3)
            {
                if (round % 2 == 0) Call("RoundRetention", "AfterEndRound", true);
                else Call("RoundRetention", "AfterUnload", true);
            }
            after += Survivors(weak);
            Check(weak.All(w => w.IsAlive != dev3), "unexpected roots at round " + round + " [clean,body,collider,unique,pending]=" + string.Join(",", weak.Select(w=>w.IsAlive)));
            Check(items.Count + bodies.Count + unique.Count + pending.Count == 0, "source mutated");
            Check((bool)Field("EntityEventIndex", "Installed") && (bool)Field("PendingEventIndex", "Installed"),
                "index disabled");
        }
        Check(before == 90 && after == (dev3 ? 0 : 90), "unverified retention counts");
        if (dev3)
        {
            Check(counts.EnsureCapacity(0) <= 4096 && positions.EnsureCapacity(0) <= 4096, "oversized pool");
            var keep = Blank<Item>();
            items.Add(keep);
            unique.Add(new Event(keep, 99, default));
            pending.Add(new Event(keep, 100, default));
            Call("RoundRetention", "AfterUnload", true);
            Call("RoundRetention", "AfterUnload", true);
            Check(items.Count == 1 && ReferenceEquals(items[0], keep) && unique.Count == 1 && pending.Count == 1,
                "game collections modified");
            Check((bool)Call("EntityEventIndex", "ContainsDuplicate", unique, unique[0]) &&
                (int)Call("PendingEventIndex", "LoopCount", pending, pending[0]) == 1 &&
                (bool)Call("CleanableItemIndex", "Contains", items, keep), "failed to repopulate");
            Call("CleanableItemIndex", "Reset");
            Check(Field("CleanableItemIndex", "list") == null, "plugin unload retained source");
        }
        var liveEvents = new List<Event>();
        var roots = CheckHeadRemoval(liveEvents);
        Check(Survivors(roots) == (dev3 ? 1 : 2) && roots[1].IsAlive, "pending prefix retention");
        GC.KeepAlive(liveEvents);
        if (dev3)
        {
            CheckRoundCaches();
            CheckDiagnostics();
        }
        GC.KeepAlive(items);
        GC.KeepAlive(bodies);
        GC.KeepAlive(unique);
        GC.KeepAlive(pending);
        Console.WriteLine($"build={Field("Plugin", "BuildLabel")} rounds=18 rootsBefore={before}/90 " +
            $"rootsAfter={after}/90 cleanableCapacity={peak}->{counts.EnsureCapacity(0)} " +
            $"bodyCapacity={positions.EnsureCapacity(0)} removedHeadAlive={roots[0].IsAlive} " +
            $"disconnectSlots={(dev3 ? 32 : 0)} probeRounds={(dev3 ? 20 : 0)} externalRootChecked={dev3}");
        harmony.UnpatchSelf();
    }
}

namespace System.Runtime.CompilerServices
{
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    internal sealed class IgnoresAccessChecksToAttribute(string name) : Attribute
    {
        public string AssemblyName { get; } = name;
    }
}
