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
Check("NearbyItemIndex.SupportedCodeMatches", () => Call(T("NearbyItemIndex"), "SupportedCodeMatches"));
Check("BodyMaintenance.SupportedCodeMatches (expected False: retired)", () => Call(T("BodyMaintenance"), "SupportedCodeMatches"));
Check("NetworkQueuePatch.Transpiler(ClientWriteIngame)", () => Count(Call(T("NetworkQueuePatch"), "Transpiler", Instructions(Method("Barotrauma.Networking.GameServer", "ClientWriteIngame")))!) + " instructions");
Check("InputBacklogMonitor.Transpiler(ServerReadInput)", () => Count(Call(T("InputBacklogMonitor"), "Transpiler", Instructions(Method("Barotrauma.Character", "ServerReadInput")))!) + " instructions");
Check("ColliderUpdateFix.Transpiler(GameScreen.Update)", () => Count(Call(T("ColliderUpdateFix"), "Transpiler", Instructions(Method("Barotrauma.GameScreen", "Update")))!) + " instructions");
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

// Apply the real patches with the game's HarmonyX (builds and JIT-compiles the replacement
// methods; nothing is executed).
var harmonyType = harmony.GetType("HarmonyLib.Harmony")!;
var harmonyMethodType = harmony.GetType("HarmonyLib.HarmonyMethod")!;
object instance = Activator.CreateInstance(harmonyType, "reboundguard.smoketest")!;
var patch = harmonyType.GetMethods().First(m => m.Name == "Patch" && m.GetParameters().Length == 5 && m.GetParameters()[1].ParameterType == harmonyMethodType);
object HM(string type, string name) => name == null ? null : Activator.CreateInstance(harmonyMethodType, T(type).GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!);
void Apply(string label, MethodBase target, string type, string prefix = null, string transpiler = null, string finalizer = null) =>
    Check("Harmony.Patch " + label, () => { patch.Invoke(instance, new[] { target, HM(type, prefix), null, HM(type, transpiler), HM(type, finalizer) }); return "ok"; });
Apply("GameServer.ClientWriteIngame", Method("Barotrauma.Networking.GameServer", "ClientWriteIngame"), "NetworkQueuePatch", transpiler: "Transpiler", finalizer: "Finish");
Apply("Character.ServerReadInput", Method("Barotrauma.Character", "ServerReadInput"), "InputBacklogMonitor", transpiler: "Transpiler");
Apply("ItemContainer.Update", Method("Barotrauma.Items.Components.ItemContainer", "Update"), "ContainerEffectFastPath", transpiler: "Transpiler");
Apply("StatusEffect.AddNearbyTargets", Method("Barotrauma.StatusEffect", "AddNearbyTargets"), "NearbyItemIndex", prefix: "BeforeQuery");
Apply("GameScreen.Update", Method("Barotrauma.GameScreen", "Update"), "ColliderUpdateFix", prefix: "BeginStep", transpiler: "Transpiler");

// Collider fix behaviour on a real PhysicsBody: one network position error of 1 sim unit.
Check("collider smoothing (vanilla 1.15 double update vs fixed)", () =>
{
    const BindingFlags all = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    var bodyType = game.GetType("Barotrauma.PhysicsBody", true)!;
    var vector = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("XNATypes")).GetType("Microsoft.Xna.Framework.Vector2", true)!;
    var drawOffset = bodyType.GetField("drawOffset", all)!;
    object NewBody()
    {
        var body = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(bodyType);
        var farseer = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("Farseer.NetStandard")).GetType("FarseerPhysics.Dynamics.Body", true)!;
        bodyType.GetField("<FarseerBody>k__BackingField", all)!.SetValue(body, System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(farseer));
        bodyType.GetProperty("UserData", all)!.SetValue(body, System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(game.GetType("Barotrauma.Character", true)!));
        drawOffset.SetValue(body, Activator.CreateInstance(vector, 1f, 0f));
        return body;
    }
    float X(object body) => (float)vector.GetField("X")!.GetValue(drawOffset.GetValue(body))!;
    var update = bodyType.GetMethod("Update", Type.EmptyTypes)!;
    var vanilla = NewBody(); update.Invoke(vanilla, null); update.Invoke(vanilla, null);
    var fixedBody = NewBody(); var fix = T("ColliderUpdateFix");
    Call(fix, "BeginStep"); Call(fix, "UpdateAndMark", fixedBody); Call(fix, "UpdateUnlessMarked", fixedBody);
    return $"after one tick drawOffset.X: vanilla={X(vanilla):F3} fixed={X(fixedBody):F3}";
});
