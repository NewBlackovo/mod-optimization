using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;

// Disposable dedicated server only. Zero peers. Synthetic medical workload requires explicit opt-in.
public static class StartupHook
{
    const int Warmup = 120, Steps = 600;
    static readonly (long dt, long bytes, long pause)[] samples = new (long, long, long)[Steps];
    static int index = -Warmup;
    static bool supplies, medical;
    static ICollection items;
    static int minItems = int.MaxValue, maxItems;
    static long prior, allocated, paused;
    static bool requested;
    static PropertyInfo started;
    static MethodInfo command;
    static Type Game(string name) => Assembly.GetEntryAssembly().GetType("Barotrauma." + name, true);

    public static void Initialize()
    {
        if (!File.Exists(".ra-isolated-lab") || Environment.GetEnvironmentVariable("RA_NT_PRIVATE") != "1" ||
            Assembly.GetEntryAssembly().GetName().Name != "DedicatedServer")
            throw new InvalidOperationException("NT lab requires a private server copy");
        supplies = Environment.GetEnvironmentVariable("RA_NT_SUPPLIES") == "8192";
        medical = Environment.GetEnvironmentVariable("RA_NT_MEDICAL") == "1";
        if (medical && !supplies) throw new InvalidOperationException("Medical scenario requires supplies");
        // Allow round-start additions to settle before sizing the one-shot load.
        if (supplies) index -= Warmup;
        var server = Game("Networking.GameServer");
        started = AccessTools.Property(server, "GameStarted");
        command = AccessTools.Method(Game("DebugConsole"), "ExecuteCommand");
        new Harmony("local.ra.ntcs").Patch(AccessTools.Method(server, "Update", new[]{typeof(float)}),
            postfix: new HarmonyMethod(typeof(StartupHook), nameof(Tick)));
    }

    static object Read(Type type, object obj, string name) =>
        AccessTools.Property(type, name)?.GetValue(obj) ?? AccessTools.Field(type, name)?.GetValue(obj)
        ?? throw new MissingMemberException(type.Name, name);

    // Private zero-peer scenario only. Spawn once before warmup, never top up during sampling.
    static void FillSupplies()
    {
        const int goal = 8192;
        int before = items.Count;
        if (before >= goal) throw new InvalidOperationException("Unexpected inventory size");
        var pos = Read(Game("Submarine"), null, "MainSub");
        var point = Read(pos.GetType(), pos, "WorldPosition");
        float x = (float)Read(point.GetType(),point,"X"), y = (float)Read(point.GetType(),point,"Y");
        var id = Assembly.Load("BarotraumaCore").GetType("Barotrauma.Identifier", true);
        var find = Game("ItemPrefab").GetMethod("Find",new[]{typeof(string), id});
        var names = new[]{"suture","bloodcollector","needle","bloodpacko_positive"};
        var prefabs = names.Select(name =>
        {
            var prefab = find.Invoke(null,new object[]{null, Activator.CreateInstance(id,name)});
            if (prefab == null || Read(prefab.GetType(),prefab,"Identifier").ToString() != name)
                throw new InvalidOperationException("Unexpected supply prefab " + name);
            return prefab;
        }).ToArray();
        var ctor = Game("Item").GetConstructors().Single(c => c.GetParameters().Length >= 3 &&
            c.GetParameters()[0].ParameterType == Game("ItemPrefab") &&
            c.GetParameters()[1].ParameterType == point.GetType() &&
            c.GetParameters()[2].ParameterType == Game("Submarine"));
        var args = ctor.GetParameters().Select(p => p.DefaultValue).ToArray();
        args[2] = null;
        for (int i=0; i<goal-before; i++)
        {
            args[0] = prefabs[i % names.Length];
            args[1] = Activator.CreateInstance(point.GetType(), x+(i%100-50)*60f, y-1200f-i/100*60f);
            ctor.Invoke(args);
        }
        Console.WriteLine($"RA_NT_FILL settled=120 before={before} added={goal-before} after={items.Count}");
    }

    // Artificial test cases only. Apply each state once through normal game logic.
    static readonly string[] Conditions = { "lungdamage", "liverdamage", "kidneydamage", "heartdamage",
        "bonedamage", "neurotrauma", "hypoxemia", "acidosis" };

    static void SeedMedical()
    {
        var type = Game("AfflictionPrefab");
        var prefabs = ((IEnumerable)Read(type,null,"Prefabs")).Cast<object>()
            .Where(p => Conditions.Contains(Read(type,p,"Identifier").ToString()))
            .ToDictionary(p => Read(type,p,"Identifier").ToString());
        if (prefabs.Count != Conditions.Length) throw new InvalidOperationException("Missing medical prefabs");
        var create = type.GetMethod("Instantiate",new[]{typeof(float),Game("Character")});
        var apply = Game("CharacterHealth").GetMethod("ApplyAffliction", new[]{Game("Limb"),
            Game("Affliction"),typeof(bool),typeof(bool),typeof(bool)});
        var actors = ((IEnumerable)Read(Game("Character"),null,"CharacterList")).Cast<object>().ToArray();
        if (actors.Length != 16 || actors.Any(a => !(bool)Read(Game("Character"),a,"IsHuman") ||
            (bool)Read(Game("Character"),a,"IsDead"))) throw new InvalidOperationException("Unexpected crew");
        foreach (object actor in actors)
        {
            object health = Read(Game("Character"),actor,"CharacterHealth");
            foreach (string id in Conditions)
            {
                var state = create.Invoke(prefabs[id],new object[]{10f,null});
                apply.Invoke(health,new object[]{null,state,true,false,true});
            }
        }
        Console.WriteLine("RA_NT_MEDICAL attempted=128 strength=10");
    }

    static void Census()
    {
        var actors = ((IEnumerable)Read(Game("Character"), null, "CharacterList")).Cast<object>().ToArray();
        int total = 0, liveHumans = 0;
        int[] positive = new int[Conditions.Length];
        double[] strengths = new double[Conditions.Length];
        foreach (var actor in actors)
        {
            if (!(bool)Read(Game("Character"),actor,"IsHuman") || (bool)Read(Game("Character"),actor,"IsDead")) continue;
            liveHumans++;
            var health = Read(Game("Character"),actor,"CharacterHealth");
            var all = AccessTools.Method(health.GetType(),"GetAllAfflictions",Type.EmptyTypes);
            var statuses = ((IEnumerable)all.Invoke(health,null)).Cast<object>();
            foreach (object state in statuses)
            {
                total++;
                if (!medical) continue;
                int key = Array.IndexOf(Conditions, Read(Game("Affliction"),state,"Identifier").ToString());
                if (key < 0) continue;
                float value = (float)Read(Game("Affliction"),state,"Strength");
                if (!float.IsFinite(value)) throw new InvalidOperationException("Invalid strength");
                if (value > 0) { positive[key]++; strengths[key] += value; }
            }
        }
        var items = (ICollection)Read(Game("Item"),null,"ItemList");
        if (medical)
        {
            for (int i=0; i<Conditions.Length; i++)
                Console.WriteLine(FormattableString.Invariant($"RA_NT_STATE step={index} key={Conditions[i]} positive={positive[i]} sum={strengths[i]:R}"));
        }
        var nt = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "Neurotrauma");
        Console.WriteLine($"RA_NT step={index} humans={liveHumans} actors={actors.Length} items={items.Count} afflictions={total} nt={nt.GetName().Version}");
    }

    public static void Tick(object __instance)
    {
        if (!requested)
        {
            requested = true;
            foreach (string c in new[]{"seed rant16", "submarine Berilia", "botcount 16", "start"})
                command.Invoke(null, new object[]{c});
            return;
        }
        if (!(bool)started.GetValue(__instance)) return;
        if (index == -Warmup && supplies && Environment.GetEnvironmentVariable("RA_NT_CALLBACKS") == "1")
            CallbackProbe.Install(Steps);
        if (index < 0)
        {
            if (supplies && index == -Warmup)
            {
                items = (ICollection)Read(Game("Item"),null,"ItemList");
                FillSupplies();
                if (medical) SeedMedical();
            }
            index++;
            return;
        }
        if (supplies)
        {
            int n = items.Count;
            minItems = Math.Min(minItems,n);
            maxItems = Math.Max(maxItems,n);
        }
        long now = Stopwatch.GetTimestamp();
        if (index > 0)
            samples[index-1] = (now-prior, GC.GetAllocatedBytesForCurrentThread()-allocated,
                GC.GetTotalPauseDuration().Ticks-paused);
        if (index == 0 || index == Steps) Census();
        CallbackProbe.Boundary(index);
        if (index == Steps)
        {
            using (var file = new StreamWriter("nt.csv", false))
            {
                file.WriteLine("tick,elapsed,frequency,thread_bytes,pause_100ns");
                for (int i=0; i<Steps; i++)
                    file.WriteLine($"{i+1},{samples[i].dt},{Stopwatch.Frequency},{samples[i].bytes},{samples[i].pause}");
            }
            if (supplies) Console.WriteLine($"RA_NT_SUPPLIES min={minItems} max={maxItems}");
            CallbackProbe.Save();
            Console.WriteLine("RA_NT complete");
            CallbackProbe.FinishTrace();
            Environment.Exit(0);
        }
        prior = index == 0 ? Stopwatch.GetTimestamp() : now;
        allocated = GC.GetAllocatedBytesForCurrentThread();
        paused = GC.GetTotalPauseDuration().Ticks;
        index++;
    }
}
