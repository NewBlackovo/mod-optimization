// Offline HarmonyX order regression. A simulated LuaCs prefix replaces UpdateAll
// in this process. Neither the game loop nor an actual third-party mod runs.
using System.Collections;
using System.Reflection;
using System.Runtime.Loader;

if (args.Length < 3) throw new ArgumentException("Expected <mod.dll> <game root> <LuaCs server>.");
var dirs = args.Skip(1).Select(Path.GetFullPath).ToArray();
AssemblyLoadContext.Default.Resolving += (ctx, name) =>
{
    foreach (var d in dirs)
    {
        string p = Path.Combine(d, name.Name + ".dll");
        if (File.Exists(p)) return ctx.LoadFromAssemblyPath(p);
    }
    return null;
};
var mod = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(args[0]));
var game = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("DedicatedServer"));
const BindingFlags all = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;
Type T(string name) => mod.GetType("ReboundGuard." + name, true);
foreach (var name in new[] { "Diagnostics", "DetailedProfiling", "OutpostDetailedDiagnostics" })
    T("Settings").GetField(name, all).SetValue(null, true);
var harmony = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("0Harmony"));
var ht = harmony.GetType("HarmonyLib.Harmony", true);
var hm = harmony.GetType("HarmonyLib.HarmonyMethod", true);
var patch = ht.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5 && m.GetParameters()[1].ParameterType == hm);
object Owner(string id) => Activator.CreateInstance(ht, id);
var service = Owner("LuaCsForBarotrauma.UpdatePriority");
var other = Owner("reboundguard.timer.test.3rdparty");
var subsystem = Owner("reboundguard.timer.test");
var observer = Owner("reboundguard.timer.test.outpost");
T("OutpostDiagnostics").GetField("observer", all).SetValue(null, observer);
var add = T("OutpostDiagnostics").GetMethod("Add", all, null, new[] { typeof(MethodInfo), typeof(string), typeof(string) }, null);
var prefix = Activator.CreateInstance(hm, typeof(Scenario).GetMethod(nameof(Scenario.Replace)));
var second = Activator.CreateInstance(hm, typeof(Scenario).GetMethod(nameof(Scenario.Second)));
long Value(string cls, string field, MethodInfo target, string name)
{
    var metrics = (IDictionary)T(cls).GetField(field, all).GetValue(null);
    var entry = metrics[target];
    return Convert.ToInt64(entry.GetType().GetField(name, all).GetValue(entry));
}
foreach (var role in new[] { "Character", "MapEntity" })
foreach (bool serviceFirst in new[] { false, true })
{
    var target = game.GetType("Barotrauma." + role, true).GetMethod("UpdateAll", all);
    void Replace()
    {
        patch.Invoke(service, new[] { target, prefix, null, null, null });
        patch.Invoke(other, new[] { target, second, null, null, null });
    }
    if (serviceFirst) Replace();
    T("SubsystemProfiler").GetMethod("Add", all).Invoke(null, new object[] { subsystem, target });
    if (!(bool)add.Invoke(null, new object[] { target, "test", "Finish" })) throw new InvalidOperationException("observer installation failed");
    if (!serviceFirst) Replace();
    Scenario.Calls = Scenario.Observed = Scenario.OutOfOrder = 0;
    const int rounds = 4;
    for (int i = 0; i < rounds; i++) target.Invoke(null, new object[] { 0f, null });
    var sub = Value("SubsystemProfiler", "Metrics", target, "Allocated");
    var outpost = Value("OutpostDiagnostics", "Timers", target, "Allocated");
    bool measured = sub >= rounds * Scenario.Size && outpost >= rounds * Scenario.Size;
    bool correct = Scenario.Calls == rounds && Value("SubsystemProfiler", "Metrics", target, "Count") == rounds &&
        Value("OutpostDiagnostics", "Timers", target, "Count") == rounds;
    bool ordered = Scenario.Observed == rounds && Scenario.OutOfOrder == 0;
    Console.WriteLine($"{role}.{target.Name} service_first={serviceFirst} calls={Scenario.Calls} payload_bytes={rounds * Scenario.Size} subsystem_bytes={sub} outpost_bytes={outpost} captured={measured} counts_ok={correct} order_ok={ordered}");
    if (!measured || !correct || !ordered) Environment.ExitCode = 1;
    foreach (var h in new[] { observer, subsystem, other, service })
        ht.GetMethod("UnpatchSelf", all).Invoke(h, null);
    ((IDictionary)T("SubsystemProfiler").GetField("Metrics", all).GetValue(null)).Clear();
    ((IDictionary)T("OutpostDiagnostics").GetField("Timers", all).GetValue(null)).Clear();
}

public static class Scenario
{
    public static int Calls, Observed, OutOfOrder;
    public const int Size = 65536;
    public static bool Replace()
    {
        Calls++;
        GC.KeepAlive(new byte[Size]);
        return false;
    }
    public static void Second()
    {
        if (++Observed != Calls) OutOfOrder++;
    }
}
