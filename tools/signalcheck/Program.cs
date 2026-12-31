// Offline Windows dev21 regression. Real LuaCs EventService and Harmony event entry;
// synthetic game objects only. No game launch, plugin bootstrap, live Lua or network.
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.LuaCs;
using Barotrauma.LuaCs.Events;
using HarmonyLib;

static class Program
{
    static void Main(string[] args)
    {
        if (args.Length != 3 || !File.Exists(".ra-isolated-lab") || !OperatingSystem.IsWindows())
            throw new ArgumentException("Expected isolated Windows directory, mod DLL, game and LuaCs server directories");
        var dirs = args.Skip(1).Select(Path.GetFullPath).ToArray();
        var package = XDocument.Load(Path.Combine(dirs[1], "..", "..", "filelist.xml")).Root;
        Check((string)package.Attribute("steamworkshopid") == "2559634234" &&
              (string)package.Attribute("modversion") == "1.0.125", "unexpected LuaCs package");
        AssemblyLoadContext.Default.Resolving += (ctx, name) =>
        {
            foreach (string dir in dirs)
            {
                string path = Path.Combine(dir, name.Name + ".dll");
                if (File.Exists(path)) return ctx.LoadFromAssemblyPath(path);
            }
            return null;
        };
        Run(AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(args[0])), dirs);
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    static T Blank<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    static void Set(object instance, string field, object value) =>
        AccessTools.Field(instance.GetType(), field).SetValue(instance, value);

    static Connection Port(string id)
    {
        var prefab = Blank<ItemPrefab>();
        Set(prefab, "Identifier", new Identifier(id));
        var item = Blank<Item>();
        Set(item, "Prefab", prefab);
        var port = Blank<Connection>();
        Set(port, "item", item);
        Set(port, "wires", new HashSet<Wire>());
        Set(port, "CircuitBoxConnections", new List<CircuitBoxConnection>());
        return port;
    }

    static Connection Source(Connection recipient)
    {
        var source = Port("source");
        var wire = Blank<Wire>();
        Set(wire, "connections", new[] { source, recipient });
        ((HashSet<Wire>)AccessTools.Field(typeof(Connection), "wires").GetValue(source)).Add(wire);
        return source;
    }

    // Exercise the actual 256-slot direct-mapped cache. No assumptions about object hash order.
    static (Connection, Connection) Collision()
    {
        var ports = new Dictionary<int, Connection>();
        for (int i = 0; i <= 256; i++)
        {
            var port = Port("probe" + i);
            int slot = RuntimeHelpers.GetHashCode(port.Item.Prefab) & 255;
            if (ports.TryGetValue(slot, out var previous)) return (previous, port);
            ports[slot] = port;
        }
        throw new InvalidOperationException("missing collision");
    }

    sealed class Listener(Action<Signal, Connection> receive) : IEventSignalReceived
    {
        public void OnSignalReceived(Signal signal, Connection connection) => receive(signal, connection);
        public bool IsLuaRunner() => false;
    }

    // Constructor dependencies only. EventService, subscriber dictionaries and reader/writer locks are real.
    public class EmptyStub : DispatchProxy
    {
        protected override object Invoke(MethodInfo method, object[] args)
        {
            if (method.Name.Contains("Error") || method.Name.Contains("Exception"))
                throw new InvalidOperationException("unexpected LuaCs error");
            return method.ReturnType == typeof(void) || !method.ReturnType.IsValueType
                ? null : Activator.CreateInstance(method.ReturnType);
        }
    }

    static void Observe() { }

    static EventService Service() => new(DispatchProxy.Create<ILoggerService, EmptyStub>(),
                                         DispatchProxy.Create<ILuaPatcher, EmptyStub>());

    static void Replay(EventService service, MethodInfo post)
    {
        var (a, b) = Collision();
        var first = Source(a);
        var second = Source(b);
        var events = new List<string>();
        string Key(Connection c) => "signalReceived." + c.Item.Prefab.Identifier;
        string Label(Connection c) => ReferenceEquals(c, a) ? "a" : ReferenceEquals(c, b) ? "b" : "wrong";
        int sends = 0, typed = 0, legacy = 0;
        void Send(Connection source, string value)
        {
            sends++;
            post.Invoke(null, new object[] { source, new Signal { value = value } });
        }
        void Expect(string expected)
        {
            Check(string.Join(',', events) == expected, "unexpected callback identity, order or signal payload: " + expected);
            typed += events.Count(e => e.StartsWith('T'));
            legacy += events.Count(e => e.StartsWith('L'));
            events.Clear();
        }
        void Add(Connection port) => service.Add(Key(port), "test", args =>
        {
            var signal = (Signal)args[0];
            events.Add(ReferenceEquals(args[1], port) ? "L" + Label(port) + signal.value : "wrong");
            return null;
        }, null);
        var listener = new Listener((signal, port) =>
        {
            events.Add("T" + Label(port) + signal.value);
            if (signal.value == "add") Add(port);
            if (signal.value == "remove") service.Remove(Key(port), "test");
            if (signal.value == "outer") Send(second, "inner");
        });

        Send(first, "empty"); Expect("");
        Add(a);
        Send(first, "legacy"); Expect("Lalegacy");
        service.Remove(Key(a), "test");
        Send(first, "removed"); Expect("");
        service.Subscribe<IEventSignalReceived>(listener);
        Send(first, "typed"); Expect("Tatyped");
        Send(first, "add"); Expect("Taadd,Laadd");
        Add(b);
        Send(first, "outer"); Expect("Taouter,Tbinner,Lbinner,Laouter");
        Send(first, "remove"); Expect("Taremove");
        service.Unsubscribe<IEventSignalReceived>(listener);
        Send(second, "after"); Expect("Lbafter");
        service.Remove(Key(b), "test");
        Send(second, "empty"); Expect("");
        Check(sends == 10 && typed == 5 && legacy == 5, "wrong delivery or callback count");
    }

    static void Run(Assembly mod, string[] dirs)
    {
        var feature = mod.GetType("ReboundGuard.LuaEventFastPath", true);
        var settings = mod.GetType("ReboundGuard.Settings", true);
        var plugin = mod.GetType("ReboundGuard.Plugin", true);
        var h = new Harmony((string)AccessTools.Field(plugin, "HarmonyId").GetValue(null));
        var other = new Harmony("local.ra.signalcheck");
        var patches = typeof(EventService).Assembly.GetType("Barotrauma.LuaCs.HarmonyEventPatchesService", true);
        var post = AccessTools.Method(patches, "Connection_SendSignal_Post");
        var acquire = AccessTools.Method(typeof(AsyncReaderWriterLock), "AcquireReaderLock");
        var serviceField = AccessTools.Field(patches, "_eventService");
        Check(serviceField.GetValue(null) == null, "not a fresh process");
        Check(typeof(Item).Assembly.GetName().Version == new Version(1, 15, 41, 0) &&
              (string)AccessTools.Field(plugin, "BuildLabel").GetValue(null) == "v11541-dev-1000-21", "wrong build");
        foreach (var (assembly, dir) in new[] { (typeof(Item).Assembly, dirs[0]), (typeof(EventService).Assembly, dirs[1]) })
            Check(string.Equals(Path.GetDirectoryName(assembly.Location), Path.TrimEndingDirectorySeparator(dir),
                StringComparison.OrdinalIgnoreCase), "wrong runtime assembly source");
        object Call(string name, params object[] args) => AccessTools.Method(feature, name).Invoke(null, args);
        bool Owned(MethodInfo method) => Harmony.GetPatchInfo(method)?.Prefixes.Any(p => p.owner == h.Id) == true;
        bool Foreign(MethodInfo method) => Harmony.GetPatchInfo(method)?.Postfixes.Any(p => p.owner == other.Id) == true;
        bool Flag(string name) => (bool)AccessTools.Field(settings, name).GetValue(null);
        void Switch(string name, bool value) => AccessTools.Field(settings, name).SetValue(null, value);
        long Count(string name) => (long)AccessTools.Field(feature, name).GetValue(null);
        var names = new[] { "OptimizeLuaEvents", "LabLuaReaderFallback", "LabSignalDispatch", "LiveToggles" };
        Check(names.All(Flag), "unexpected dev21 defaults");

        // Toggle in place, with both services and the same registered listener kept alive.
        void Toggle(EventService service)
        {
            using var child = Service();
            var recipient = Port("toggle");
            var source = Source(recipient);
            var trace = new List<string>();
            var parentListener = new Listener((s,c) => trace.Add(ReferenceEquals(c,recipient) ? "p" : "wrong"));
            var childListener = new Listener((s,c) => trace.Add(ReferenceEquals(c,recipient) ? "c" : "wrong"));
            service.AddDispatcherEventService(child);
            child.Subscribe<IEventSignalReceived>(childListener);
            child.Add("signalReceived.toggle", "test", args => { trace.Add("l"); return null; }, null);
            try
            {
                // Compare each topology against the native LuaCs path; do not assume
                // dispatcher links duplicate a local subscription on the other service.
                foreach (bool local in new[] { false, true })
                {
                    if (local) service.Subscribe<IEventSignalReceived>(parentListener);
                    string reference = null;
                    foreach (var (enabled, cached) in new[] { (false,true), (true,true), (true,false), (false,false), (true,true) })
                    {
                        Switch(names[0], enabled); Switch(names[2], cached);
                        Call("Report");
                        trace.Clear();
                        post.Invoke(null, new object[] { source, default(Signal) });
                        string actual = string.Concat(trace);
                        reference ??= actual;
                        Check(actual == reference && (local ? actual.Count(c => c == 'p') == 1 : !actual.Contains('p')),
                              "linked-service callback drift");
                        Check(Owned(post) && Owned(acquire), "live switch changed installation");
                        Check(Count("signalsSkipped") + Count("signalsForwarded") == (enabled ? 1 : 0) &&
                              Count("nameHits") + Count("nameMisses") == (enabled && cached ? 1 : 0), "toggle counters");
                    }
                    Console.WriteLine($"toggle local={local} linked_native={reference.Length} windows=5 order=OK");
                }
                service.Unsubscribe<IEventSignalReceived>(parentListener);
            }
            finally { service.RemoveDispatcherEventService(child); }
        }

        void Case(int mask, bool live, MethodInfo conflict, bool toggle = false)
        {
            bool optimize = (mask & 1) != 0, fallback = (mask & 2) != 0, cache = (mask & 4) != 0;
            bool expected = (optimize || live) && conflict == null;
            bool active = expected && optimize;
            Switch(names[0], optimize); Switch(names[1], fallback); Switch(names[2], cache); Switch(names[3], live);
            try
            {
                if (conflict != null)
                {
                    other.Patch(conflict, postfix: new HarmonyMethod(typeof(Program), nameof(Observe)));
                    Check(Foreign(conflict), "missing synthetic external patch");
                }
                Call("Install", h);
                bool reader = Owned(acquire), signal = Owned(post);
                bool installed = (bool)AccessTools.Field(feature, "installed").GetValue(null);
                bool only = (bool)AccessTools.Property(feature, "ReaderOnly").GetValue(null);
                Check(reader == expected && signal == expected && installed == expected && !only, "installation mismatch");
                Check((AccessTools.Property(feature, "FallbackReason").GetValue(null) != null) == (conflict != null),
                      "unexpected fallback diagnostic");
                using var service = Service();
                serviceField.SetValue(null, service);
                Call("Report"); // Reset interval counters before the replay, not the subscription state.
                Replay(service, post);
                long fast = Count("lockFast"), skipped = Count("signalsSkipped"), forwarded = Count("signalsForwarded");
                long hits = Count("nameHits"), misses = Count("nameMisses");
                Check(fast == (active ? 18 : 0) && skipped == (active ? 3 : 0) &&
                      forwarded == (active ? 7 : 0), "wrong lock or routing counters");
                Check(hits == (active && cache ? 6 : 0) && misses == (active && cache ? 4 : 0), "wrong cache counters");
                string target = conflict == post ? "signal" : conflict == acquire ? "reader" : "none";
                Console.WriteLine($"optimize={optimize} fallback={fallback} cache={cache} live={live} conflict={target} " +
                    $"reader={reader} signal={signal} only={only} fast={fast} skipped={skipped} forwarded={forwarded} hits={hits} misses={misses}");
                if (toggle) Toggle(service);
            }
            finally
            {
                serviceField.SetValue(null, null);
                h.UnpatchSelf();
                other.UnpatchSelf();
                Call("Reset");
                Check(!Owned(acquire) && !Owned(post) && !Foreign(acquire) && !Foreign(post), "patch leak");
            }
        }

        Console.WriteLine("Windows server 1.15.41.0 LuaCs 1.0.125 dev21: actual event entry; synthetic ports and listeners");
        Case(0, false, null); // Native reference before any RA patch.
        for (int i = 0; i < 8; i++) Case(i, true, null);
        Case(7, true, post);
        Case(7, true, acquire);
        Case(7, true, null, toggle: true); // Recovery after external owners are removed.
        Console.WriteLine("OK 12 cases x 10 deliveries (5 typed + 5 legacy callbacks per case); dynamic registration, reentry, collision, conflict, unload");
    }
}
