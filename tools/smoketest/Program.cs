// args: <modAssembly> <probeDir>...  Loads the compiled mod beside the real game assemblies
// and runs its fingerprint checks and transpilers without starting the game.
using System.Reflection;
using System.Runtime.Loader;

var dirs = args.Skip(1).ToArray();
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
Type T(string n) => mod.GetType("ReboundGuard." + n, true)!;
object? Call(Type t, string m, params object[] a) => t.GetMethod(m, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!.Invoke(null, a);
void Check(string label, Func<object?> f)
{
    try { Console.WriteLine($"{label}: {f()}"); }
    catch (Exception e) { var x = e is TargetInvocationException t ? t.InnerException! : e; Console.WriteLine($"{label}: EXCEPTION {x.GetType().Name}: {x.Message}"); }
}

var harmony = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("0Harmony"));
var accessTools = harmony.GetType("HarmonyLib.AccessTools")!;
var patchProcessor = harmony.GetType("HarmonyLib.PatchProcessor")!;
var getOriginal = patchProcessor.GetMethods().First(m => m.Name == "GetOriginalInstructions" && m.GetParameters().Length == 2);
var game = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("DedicatedServer"));
MethodBase Method(string type, string name) => (MethodBase)accessTools.GetMethod("Method", new[] { typeof(Type), typeof(string), typeof(Type[]), typeof(Type[]) })!
    .Invoke(null, new object?[] { game.GetType(type, true), name, null, null })!;
object Instructions(MethodBase m) => getOriginal.Invoke(null, new object?[] { m, null })!;
int Count(object e) => ((System.Collections.IEnumerable)e).Cast<object>().Count();

Console.WriteLine("game=" + game.GetName().Version);
Check("GameVersions.AllowsShapeValidatedPatches", () => Call(T("GameVersions"), "AllowsShapeValidatedPatches", game.GetName().Version!));
Check("ContainerEffectFastPath.SupportedCodeMatches", () => Call(T("ContainerEffectFastPath"), "SupportedCodeMatches"));
Check("ParallelConstraintPreparation.SupportedCodeMatches", () => Call(T("ParallelConstraintPreparation"), "SupportedCodeMatches"));
Check("NearbyItemIndex.SupportedCodeMatches (expected False: unaudited)", () => Call(T("NearbyItemIndex"), "SupportedCodeMatches"));
Check("BodyMaintenance.SupportedCodeMatches (expected False: retired)", () => Call(T("BodyMaintenance"), "SupportedCodeMatches"));
Check("NetworkQueuePatch.Transpiler(ClientWriteIngame)", () => Count(Call(T("NetworkQueuePatch"), "Transpiler", Instructions(Method("Barotrauma.Networking.GameServer", "ClientWriteIngame")))!) + " instructions");
Check("InputBacklogMonitor.Transpiler(ServerReadInput)", () => Count(Call(T("InputBacklogMonitor"), "Transpiler", Instructions(Method("Barotrauma.Character", "ServerReadInput")))!) + " instructions");
Check("ContainerEffectFastPath.Transpiler(ItemContainer.Update)", () => Count(Call(T("ContainerEffectFastPath"), "Transpiler", Instructions(Method("Barotrauma.Items.Components.ItemContainer", "Update")))!) + " instructions");
// Lua bridge and loader lifetime: fingerprints against the LuaCs plugin assembly.
var lua = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("LuaCsForBarotraumaPluginServer"));
var fp = T("Fingerprints");
string Of(MethodBase m) => (string)Call(fp, "Of", m)!;
bool In(string field, string h) => (bool)Call(fp, "Contains", fp.GetField(field, BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!, h)!;
var lps = lua.GetType("Barotrauma.LuaCs.LuaPatcherService", true)!;
Check("LuaFactory fingerprint", () => In("LuaFactory", Of(lps.GetMethod("CreateDynamicHarmonyPatch", BindingFlags.Instance | BindingFlags.NonPublic)!)));
Check("LuaClearAll fingerprint", () => In("LuaClearAll", Of(lps.GetMethod("ClearAll", BindingFlags.Instance | BindingFlags.NonPublic)!)));
Check("StatusEffect type reader", () => mod.GetType("ReboundGuard.ContainerEffectFastPath")!.GetField("EffectType", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null) != null);
Check("NearbyItemIndex OnlySameHull accessor present", () => mod.GetType("ReboundGuard.NearbyItemIndex")!.GetField("OnlySameHull", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null) != null);
