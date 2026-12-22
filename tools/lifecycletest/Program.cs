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
if (Environment.GetEnvironmentVariable("RA_CHECK_ACCESS")=="1")
{
    var access = mod.GetType("System.Runtime.CompilerServices.IgnoresAccessChecksToAttribute",true);
    var grants = mod.GetCustomAttributesData().Where(a=>a.AttributeType==access)
        .Select(a=>(string)a.ConstructorArguments[0].Value).ToHashSet();
    Require(!access.IsPublic && grants.SetEquals(new[]{"Barotrauma","BarotraumaCore","DedicatedServer",
        "LuaCsForBarotraumaPluginClient","LuaCsForBarotraumaPluginServer"}),"exact access targets");
    var release=T("LoadingLifecyclePatch").GetMethod("AfterDispose",all);
    var loaderType=release.GetParameters()[0].ParameterType;
    var loader=System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(loaderType);
    var running=loaderType.GetProperty("AreOperationRunning",all);
    var setting=T("Settings").GetField("FixReferenceEnumerationLifetime",all);
    var saved=setting.GetValue(null);
    try
    {
        setting.SetValue(null,true);
        running.SetValue(loader,true);
        Require((bool)running.GetValue(loader),"isolated loader operation started");
        release.Invoke(null,new[]{loader});
        Require(!(bool)running.GetValue(loader),"RA calls private LuaCs setter");
    }
    finally { setting.SetValue(null,saved); }
}
bool CanAudit(Version v) => (bool)T("GameVersions").GetMethod("CanAudit",all).Invoke(null,new object[]{v});
Require(CanAudit(new Version(1,15,40,0)) && CanAudit(new Version(1,15,41,0)) &&
    CanAudit(new Version(1,15,42,1)) && !CanAudit(null) && !CanAudit(new Version(1,15,39,9)) &&
    !CanAudit(new Version(1,16,0,0)) && !CanAudit(new Version(2,15,41,0)),
    "method audit eligible for 1.15.40+ hotfixes only; no automatic minor or major upgrade");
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
    if(mod.GetType("ReboundGuard.RoundLoadBroadcast") is Type load)
    {
        var format = load.GetMethod("Format",all).CreateDelegate<Func<long,double,long,long,string>>();
        Require((bool)Field("Settings","RoundLoadBroadcast") &&
            format(15000000,3,25,100)=="CPU 单核 50%  内存 25%" &&
            format(0,3,0,10)=="CPU 单核 0%  内存 0%" &&
            format(50000000,3,100,80)=="CPU 单核 100%  内存 100%" &&
            format(1,0,5,8)==null && format(-1,3,5,8)==null && format(1,3,5,0)==null &&
            format(1,double.NaN,5,8)==null, "server thread and working set percentages");
        var cpu = load.GetMethod("CpuTicks",all).CreateDelegate<Func<long>>();
        long first = cpu();
        Require(first>=0 && cpu()>=first, "host thread clock");
        var pending = (System.Collections.IList)Field("RoundLoadBroadcast","waiting");
        pending.Add(null);
        load.GetField("message",all).SetValue(null,"sample");
        load.GetField("started",all).SetValue(null,1L);
        T("RoundRetention").GetMethod("ReleaseServer",all).Invoke(null,null);
        Require(pending.Count==0 && Field("RoundLoadBroadcast","message")==null &&
            (long)Field("RoundLoadBroadcast","started")==0L && !(bool)Field("RoundLoadBroadcast","done"),
            "notice delivery state released at round boundary");
    }
    bool dev5=mod.GetType("ReboundGuard.TransferRead") != null;
    if(dev5)
    {
        Console.WriteLine($"roster={Enabled("RosterPackets","Installed")} reason={Field("RosterPackets","reason")} metadata={Field("CampaignMetadataReuse","installed")} transfer={Field("TransferRead","installed")} linux={Field("Linux11540","Server")}");
        Require(Enabled("RosterPackets","Installed") && (bool)Field("CampaignMetadataReuse","installed") &&
            (bool)Field("TransferRead","installed"), "roster, setup listing and file read active");
        bool Fits(int a,int b) => (bool)T("RosterPackets").GetMethod("Fits",all).Invoke(null,new object[]{a,b});
        var flight=T("RosterPackets").GetNestedType("Flight",all);
        object row=Activator.CreateInstance(flight,true);
        var body=new byte[]{0,1,2,3};
        flight.GetField("Data",all).SetValue(row,body);
        flight.GetField("Version",all).SetValue(row,(ushort)0);
        flight.GetField("Ack",all).SetValue(row,ushort.MaxValue);
        flight.GetField("Time",all).SetValue(row,1d);
        var isDuplicate=T("RosterPackets").GetMethod("Duplicate",all);
        var connection=System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(
            isDuplicate.GetParameters()[1].ParameterType.Assembly.GetType("Barotrauma.Networking.LidgrenConnection",true));
        flight.GetField("Owner",all).SetValue(row,connection);
        bool Duplicate(object owner,int v,int ack,double now,byte[] data) => (bool)isDuplicate.Invoke(null,
            new object[]{row,owner,(ushort)v,(ushort)ack,now,data,data.Length});
        Require(Duplicate(connection,0,65535,1.2,body.ToArray()) && !Duplicate(connection,0,65535,1.2,new byte[]{0,1,2,4}) &&
            !Duplicate(null,0,65535,1.2,body) && !Duplicate(connection,1,65535,1.2,body) &&
            !Duplicate(connection,0,0,1.2,body) && !Duplicate(connection,0,65535,0.9,body) &&
            !Duplicate(connection,0,65535,1.36,body),"suppress only identical in-flight roster before deadline");
        Require(Fits(20,1150) && !Fits(20,1151) && !Fits(-1,0) && !Fits(1,int.MaxValue), "roster boundary");
    }
    Require((int)Field("NetworkPeak","installed") == (dev5 ? 16383 : 2047), "all network timing points, single-recipient start overload mask=" + Field("NetworkPeak","installed"));
    var routes = new Dictionary<string,bool> {
        ["long"]=Enabled("LongHistory","Enabled"), ["history"]=Enabled("HistoryWriter","Installed"),
        ["live"]=Enabled("LiveWriter","Installed"), ["recipient"]=Enabled("RecipientIndex","Installed"),
        ["batch"]=Enabled("PositionIntervalShortcut","BatchReady"), ["stream"]=(bool)Field("EventStream","Injected"),
        ["admission"]=Field("JoinSafety","admissionWatch")!=null
    };
    Console.WriteLine(string.Join(" ",routes.Select(r=>r.Key+"="+r.Value)));
    var metrics = (IDictionary<string,double>)Field("MetricsCsv", "Counters");
    object Peak(string fn, params object[] argv) => T("NetworkPeak").GetMethod(fn,all).Invoke(null,argv);
    Peak("Begin");
    var start = new object[] { 0L };
    Peak("Before", start);
    Peak("AfterDispatch", start);
    Peak("End",123.0);
    Peak("Begin");
    if(dev5) Peak("AfterEntityRead",System.Diagnostics.Stopwatch.GetTimestamp());
    Peak("End",65.0);
    Peak("Capture");
    Require(metrics["np_ms"] == 123 && metrics["np_over50"] == 2 && metrics["np_dispatch_calls"] == 1 &&
        metrics["np_write_calls"] == 0 && metrics["np_thread_bytes"] >= 0, "single worst update, no mixed frames");
    if(dev5) Require(metrics["np_mask"]==2047 && metrics["np_aux_mask"]==7 && metrics["np_entity_read_calls"]==0 &&
        metrics["np_w_entity_read_max_ms"]>=0 && metrics["np_w_dispatch_max_ms"]==metrics["np_dispatch_max_ms"],
        "extended timing does not mix peak and window");
    Peak("ResetWindow");
    Peak("Capture");
    Require(metrics["np_ms"] == 0 && metrics["np_over50"] == 0 && metrics["np_dispatch_calls"] == 0,
        "cleared network window");
    if (T("NetworkPeak").GetMethod("BeforeWrite",all)!=null)
    {
        Require(metrics["np_end_unix_ms"]==-1 && metrics["np_gc_pause_ms"]==-1 &&
            metrics["np_write_live_calls"]==-1 && metrics["np_decompress_max_ms"]==-1,"peak gauges empty");
        var clientType=Assembly.Load("DedicatedServer").GetType("Barotrauma.Networking.Client",true);
        var client=System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(clientType);
        var syncing=clientType.GetField("NeedsMidRoundSync",all);
        void Write(bool history)
        {
            syncing.SetValue(client,history);
            object[] state={client,null};
            Peak("BeforeWrite",state);
            syncing.SetValue(client,!history);
            Peak("AfterWrite",state[1]);
        }
        long earliest=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Peak("Begin");
        Write(true); Write(false); Write(false);
        Peak("End",1500.0);
        Peak("Begin");
        Write(true); Write(true);
        Peak("End",900.0);
        Peak("Capture");
        Require(metrics["np_write_history_calls"]==1 && metrics["np_write_live_calls"]==2 &&
            metrics["np_write_calls"]==3 && Math.Abs(metrics["np_write_history_ms"]+
            metrics["np_write_live_ms"]-metrics["np_write_ms"])<1e-8 &&
            metrics["np_write_max_ms"]==Math.Max(metrics["np_write_history_max_ms"],metrics["np_write_live_max_ms"]),
            "write phase at entry and exact peak partition");
        Require(metrics["np_end_unix_ms"]>=earliest &&
            metrics["np_end_unix_ms"]<=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() &&
            metrics["np_gc_pause_ms"]>=0 && metrics["np_decompress_max_ms"]==0,"peak clock and pause");
        Peak("ResetWindow");
        Peak("Begin"); Write(false); Peak("End",1.0); Peak("Capture");
        Require(metrics["np_write_history_calls"]==0 && metrics["np_write_live_calls"]==1,"reused frame cleared");
        Peak("ResetWindow");
    }
    var option = T("Settings").GetField("MeasureNetworkPeaks",all);
    option.SetValue(null,false);
    Peak("Begin");
    Peak("End",999.0);
    option.SetValue(null,true);
    Peak("Capture");
    Require(metrics["np_ms"] == 0, "timing opt out");
    Require(routes.Values.All(v=>v),"independent network paths coexist with passive timings");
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
    if(mod.GetType("ReboundGuard.TransferRead")!=null)
        Require(!(bool)Field("RosterPackets","installed") && !(bool)Field("TransferRead","installed") &&
            !(bool)Field("CampaignMetadataReuse","installed"),"dev5 routes detached");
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
