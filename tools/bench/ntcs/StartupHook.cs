using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;

// Disposable dedicated server only. No network clients and no medical state changes.
public static class StartupHook
{
    const int Warmup = 120, Steps = 600;
    static readonly (long dt, long bytes, long pause)[] samples = new (long, long, long)[Steps];
    static int index = -Warmup;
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
        var server = Game("Networking.GameServer");
        started = AccessTools.Property(server, "GameStarted");
        command = AccessTools.Method(Game("DebugConsole"), "ExecuteCommand");
        new Harmony("local.ra.ntcs").Patch(AccessTools.Method(server, "Update", new[]{typeof(float)}),
            postfix: new HarmonyMethod(typeof(StartupHook), nameof(Tick)));
    }

    static object Read(Type type, object obj, string name) =>
        AccessTools.Property(type, name)?.GetValue(obj) ?? AccessTools.Field(type, name)?.GetValue(obj)
        ?? throw new MissingMemberException(type.Name, name);

    static void Census()
    {
        var actors = ((IEnumerable)Read(Game("Character"), null, "CharacterList")).Cast<object>().ToArray();
        int total = 0, liveHumans = 0;
        foreach (var actor in actors)
        {
            if (!(bool)Read(Game("Character"),actor,"IsHuman") || (bool)Read(Game("Character"),actor,"IsDead")) continue;
            liveHumans++;
            var health = Read(Game("Character"),actor,"CharacterHealth");
            var all = AccessTools.Method(health.GetType(),"GetAllAfflictions",Type.EmptyTypes);
            total += ((IEnumerable)all.Invoke(health,null)).Cast<object>().Count();
        }
        var items = (ICollection)Read(Game("Item"),null,"ItemList");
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
        if (index < 0) { index++; return; }
        long now = Stopwatch.GetTimestamp();
        if (index > 0)
            samples[index-1] = (now-prior, GC.GetAllocatedBytesForCurrentThread()-allocated,
                GC.GetTotalPauseDuration().Ticks-paused);
        if (index == 0 || index == Steps) Census();
        if (index == Steps)
        {
            using (var file = new StreamWriter("nt.csv", false))
            {
                file.WriteLine("tick,elapsed,frequency,thread_bytes,pause_100ns");
                for (int i=0; i<Steps; i++)
                    file.WriteLine($"{i+1},{samples[i].dt},{Stopwatch.Frequency},{samples[i].bytes},{samples[i].pause}");
            }
            Console.WriteLine("RA_NT complete");
            Environment.Exit(0);
        }
        prior = index == 0 ? Stopwatch.GetTimestamp() : now;
        allocated = GC.GetAllocatedBytesForCurrentThread();
        paused = GC.GetTotalPauseDuration().Ticks;
        index++;
    }
}
