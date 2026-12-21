// Run offline in a fresh process. Arguments: compilecheck SERVER dll, game and LuaCs probe directories.
// dotnet build -c Release -p:GameDir=<game root> (System.* 9 in 1.15.40.0).
using System.Reflection;
using System.Runtime.Loader;

if (args.Length < 3) throw new ArgumentException("Expected <mod.dll> <game root> <LuaCs server>.");
Environment.SetEnvironmentVariable("REBOUNDGUARD_PROFILE", "optimized");
Environment.SetEnvironmentVariable("REBOUNDGUARD_SETTINGS", Path.Combine(AppContext.BaseDirectory, Guid.NewGuid() + ".txt"));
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
const BindingFlags all = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;
Type T(string name) => mod.GetType("ReboundGuard." + name, true);
object Field(string name, string field) => T(name).GetField(field, all).GetValue(null);
object Owner() => AppDomain.CurrentDomain.GetData("ReboundGuard.ActiveInstance");
object New() => Activator.CreateInstance(T("Plugin"));
void Call(object instance, string method) => instance.GetType().GetMethod(method, all).Invoke(instance, null);
void Require(bool condition, string label)
{
    Console.WriteLine((condition ? "PASS " : "FAIL ") + label);
    if (!condition) throw new InvalidOperationException(label);
}
var harmony = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("0Harmony"));
var ht = harmony.GetType("HarmonyLib.Harmony", true);
var hm = harmony.GetType("HarmonyLib.HarmonyMethod", true);
var patch = ht.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5 && m.GetParameters()[1].ParameterType == hm);
var testOwner = Activator.CreateInstance(ht, "reboundguard.lifecycle.test");
object Prefix(string name) => Activator.CreateInstance(hm, typeof(Fault).GetMethod(name));
void Hook(string cls, string method, string prefix) =>
    patch.Invoke(testOwner, new[] { T(cls).GetMethod(method, all), Prefix(prefix), null, null, null });
var probe = Activator.CreateInstance(ht, Field("Plugin", "HarmonyId"));
int PatchedTargets() => ((IEnumerable<MethodBase>)ht.GetMethod("GetPatchedMethods", all).Invoke(probe, null)).Count();

// This method installs after the status command and the main game-loop patches.
Hook("ConstraintSolverResearch", "Install", nameof(Fault.Once));
Hook("BodyMaintenance", "RefreshSafety", nameof(Fault.Observe));
Fault.Verify = () => PatchedTargets() > 0 && Field("StatusReport", "command") != null;
var failed = New();
Call(failed, "Initialize");
Require(Fault.Injected && Fault.Verified, "injected failure after patches and status command installed");
Call(failed, "OnLoadCompleted");
Console.WriteLine($"post-failure owner={Owner() != null}, command={Field("StatusReport", "command") != null}, logger={Field("DiagnosticLog", "writer") != null}, callbacks={Fault.Callbacks}, targets={PatchedTargets()}");
Require(Owner() == null && Field("StatusReport", "command") == null && Field("DiagnosticLog", "writer") == null && Fault.Callbacks == 0 && PatchedTargets() == 0,
    "rollback released owner, status command and logger; failed instance inert");
Hook("BodyMaintenance", "Reset", nameof(Fault.ResetOnce));
Fault.Injected = false;
var secondary = New();
Call(secondary, "Initialize");
Require(Fault.Injected && Fault.Verified && Fault.ResetFailed && Owner() == null &&
    Field("StatusReport", "command") == null && Field("DiagnosticLog", "writer") == null && PatchedTargets() == 0,
    "a second failure during rollback does not block release");
var active = New();
Call(active, "Initialize");
Call(active, "OnLoadCompleted");
var command = Field("StatusReport", "command");
Require(ReferenceEquals(Owner(), active) && command != null && Fault.Callbacks == 1, "replacement initialized and completed");
int count = PatchedTargets();
Require(count > 0, "replacement owns real Harmony targets: " + count);
if (mod.GetType("ReboundGuard.NetworkPeak") != null)
{
    bool Enabled(string type, string key) => (bool)T(type).GetProperty(key, all).GetValue(null);
    Require((int)Field("NetworkPeak","installed") == 2047, "all network timing points, single-recipient start overload");
    Require(Enabled("LongHistory","Enabled") && Enabled("HistoryWriter","Installed") &&
        Enabled("LiveWriter","Installed") && Enabled("RecipientIndex","Installed") &&
        Enabled("PositionIntervalShortcut","BatchReady") && (bool)Field("EventStream","Injected") &&
        Field("JoinSafety","admissionWatch") != null, "independent network paths coexist with passive timings");
    var metrics = (IDictionary<string,double>)Field("MetricsCsv", "Counters");
    object Peak(string fn, params object[] argv) => T("NetworkPeak").GetMethod(fn,all).Invoke(null,argv);
    Peak("Begin");
    var start = new object[] { 0L };
    Peak("Before", start);
    Peak("AfterDispatch", start);
    Peak("End",123.0);
    Peak("Begin");
    Peak("End",65.0);
    Peak("Capture");
    Require(metrics["np_ms"] == 123 && metrics["np_over50"] == 2 && metrics["np_dispatch_calls"] == 1 &&
        metrics["np_write_calls"] == 0 && metrics["np_thread_bytes"] >= 0, "single worst update, no mixed frames");
    Peak("ResetWindow");
    Peak("Capture");
    Require(metrics["np_ms"] == 0 && metrics["np_over50"] == 0 && metrics["np_dispatch_calls"] == 0,
        "cleared network window");
    var option = T("Settings").GetField("MeasureNetworkPeaks",all);
    option.SetValue(null,false);
    Peak("Begin");
    Peak("End",999.0);
    option.SetValue(null,true);
    Peak("Capture");
    Require(metrics["np_ms"] == 0, "timing opt out");
}
var duplicate = New();
Call(duplicate, "Initialize");
Call(active, "Initialize");
foreach (var old in new[] { failed, secondary, duplicate, New() })
{
    Call(old, "OnLoadCompleted");
    Call(old, "Dispose");
}
Require(ReferenceEquals(Owner(), active) && ReferenceEquals(Field("StatusReport", "command"), command)
    && PatchedTargets() == count && Fault.Callbacks == 1, "duplicate, uninitialized and late notifications leave replacement intact");
Call(active, "Dispose");
Call(active, "Dispose");
Require(Owner() == null && Field("StatusReport", "command") == null && Field("DiagnosticLog", "writer") == null && PatchedTargets() == 0, "idempotent disposal");

if (mod.GetType("ReboundGuard.NetworkPeak") != null)
    Require((int)Field("NetworkPeak","installed")==0 && Field("NetworkPeak","worst")==null, "peak state disposed");

public static class Fault
{
    public static bool Injected, Verified, ResetFailed;
    public static Func<bool> Verify;
    public static int Callbacks;
    public static void Once()
    {
        if (Injected) return;
        Verified = Verify();
        Injected = true;
        throw new InvalidOperationException("injected lifecycle failure");
    }
    public static void ResetOnce()
    {
        if (ResetFailed) return;
        ResetFailed = true;
        throw new InvalidOperationException("injected rollback failure");
    }
    public static void Observe() => Callbacks++;
}
