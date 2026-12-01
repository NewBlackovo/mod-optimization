// Client-side smoke test against LuaCs's publicized client assembly (full IL): fingerprint
// gates, transpiler shape checks and real Harmony patch application. Nothing is executed.
using System.Reflection; using System.Runtime.Loader;
var dirs = args.Skip(1).ToArray();
AssemblyLoadContext.Default.Resolving += (ctx, name) =>
{
    if (name.Name.StartsWith("System.") || name.Name.StartsWith("Microsoft.")) return ctx.LoadFromAssemblyName(new AssemblyName(name.Name));
    foreach (var d in dirs) { var p = Path.Combine(d, name.Name + ".dll"); if (File.Exists(p)) return ctx.LoadFromAssemblyPath(p); }
    return null;
};
var mod = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(args[0]));
const BindingFlags All = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
Type T(string n) => mod.GetType("ReboundGuard." + n, true)!;
object Call(Type t, string m, params object[] a) => t.GetMethod(m, All)!.Invoke(null, a)!;
void Check(string label, Func<object> f) { try { Console.WriteLine($"{label}: {f()}"); } catch (Exception e) { var x = e is TargetInvocationException t ? t.InnerException! : e; Console.WriteLine($"{label}: EXCEPTION {x.GetType().Name}: {x.Message}"); } }
var harmony = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("0Harmony"));
var game = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("Barotrauma"));
var accessTools = harmony.GetType("HarmonyLib.AccessTools")!;
var getOriginal = harmony.GetType("HarmonyLib.PatchProcessor")!.GetMethods().First(m => m.Name == "GetOriginalInstructions" && m.GetParameters().Length == 2);
MethodBase Method(string type, string name) => (MethodBase)accessTools.GetMethod("Method", new[] { typeof(Type), typeof(string), typeof(Type[]), typeof(Type[]) })!.Invoke(null, new object[] { game.GetType(type, true)!, name, null!, null! })!;
object Instructions(MethodBase m) => getOriginal.Invoke(null, new object[] { m, null! })!;
int Count(object e) => ((System.Collections.IEnumerable)e).Cast<object>().Count();
Console.WriteLine("game=" + game.GetName().Name + " " + game.GetName().Version);
Check("ContainerEffectFastPath.SupportedCodeMatches", () => Call(T("ContainerEffectFastPath"), "SupportedCodeMatches"));
Check("ParallelConstraintPreparation.SupportedCodeMatches", () => Call(T("ParallelConstraintPreparation"), "SupportedCodeMatches"));
Check("ConstraintSolverResearch.SupportedCodeMatches", () => Call(T("ConstraintSolverResearch"), "SupportedCodeMatches"));
Check("NearbyItemIndex.SupportedCodeMatches", () => Call(T("NearbyItemIndex"), "SupportedCodeMatches"));
var fp = T("Fingerprints");
Check("ActiveBodyIndex fingerprints", () => Call(fp, "Matches", Method("Barotrauma.PhysicsBody", "AddOrRemoveToActiveBodyList"), T("ActiveBodyIndex").GetField("Audited", All)!.GetValue(null)!) + "/" + Call(fp, "Matches", Method("Barotrauma.PhysicsBody", "Remove"), T("ActiveBodyIndex").GetField("Audited", All)!.GetValue(null)!));
Check("VoltageFastPath fingerprint", () => Call(fp, "Matches", (MethodBase)accessTools.GetMethod("PropertyGetter", new[] { typeof(Type), typeof(string) })!.Invoke(null, new object[] { game.GetType("Barotrauma.Items.Components.Powered", true)!, "Voltage" })!, T("VoltageFastPath").GetField("Audited", All)!.GetValue(null)!));
Check("ColliderUpdateFix.Transpiler(GameScreen.Update)", () => Count(Call(T("ColliderUpdateFix"), "Transpiler", Instructions(Method("Barotrauma.GameScreen", "Update")))) + " instructions");
Check("ContainerEffectFastPath.Transpiler(ItemContainer.Update)", () => Count(Call(T("ContainerEffectFastPath"), "Transpiler", Instructions(Method("Barotrauma.Items.Components.ItemContainer", "Update")))) + " instructions");
var ragdoll = Method("Barotrauma.Ragdoll", "UpdateNetPlayerPositionProjSpecific");
Check("CorrectionPatch.TranspileCorrection(Ragdoll.UpdateNetPlayerPositionProjSpecific)", () => Count(T("Plugin").GetMethod("TranspileCorrection", All)!.Invoke(null, new object[] { Instructions(ragdoll), ragdoll })!) + " instructions");
// 0.4.5 campaign-load paths that also run on clients.
var um = game.GetType("Barotrauma.UpgradeManager", true)!;
MethodBase tryFix = um.GetMethods(All | BindingFlags.Instance).First(m => m.Name.StartsWith("<SanityCheckUpgrades>g__TryFixUpgrade"));
object Fp(string list) => T("Fingerprints").GetField(list, All)!.GetValue(null)!;
Check("UpgradeSanityFastPath fingerprints", () => string.Join("/", new[] {
    Call(fp, "Matches", Method("Barotrauma.UpgradeManager", "SanityCheckUpgrades"), Fp("UpgradeSanityCheck")),
    Call(fp, "Matches", tryFix, Fp("UpgradeTryFix")),
    Call(fp, "Matches", Method("Barotrauma.UpgradeCategory", "CanBeApplied"), Fp("UpgradeCanBeApplied")),
    Call(fp, "Matches", Method("Barotrauma.UpgradePrefab", "GetMaxLevel"), Fp("UpgradeGetMaxLevel")),
    Call(fp, "Matches", Method("Barotrauma.UpgradeManager", "GetRealUpgradeLevel"), Fp("UpgradeRealLevel")),
    Call(fp, "Matches", Method("Barotrauma.UpgradeManager", "FixUpgradeOnItem"), Fp("UpgradeFixOnItem")) }));
T("CleanableItemIndex").GetField("listField", All)!.SetValue(null, game.GetType("Barotrauma.Item", true)!.GetField("_cleanableItems", All));
Check("CleanableItemIndex.CheckTranspiler(Item.CheckCleanable)", () => Count(Call(T("CleanableItemIndex"), "CheckTranspiler", Instructions(Method("Barotrauma.Item", "CheckCleanable")))) + " instructions");
Check("CleanableItemIndex.RemoveTranspiler(Item.RemoveFromLists)", () => Count(Call(T("CleanableItemIndex"), "RemoveTranspiler", Instructions(Method("Barotrauma.Item", "RemoveFromLists")))) + " instructions");
var harmonyType = harmony.GetType("HarmonyLib.Harmony")!; var hm = harmony.GetType("HarmonyLib.HarmonyMethod")!;
object instance = Activator.CreateInstance(harmonyType, "rg.clientsmoke")!;
var patch = harmonyType.GetMethods().First(m => m.Name == "Patch" && m.GetParameters().Length == 5 && m.GetParameters()[1].ParameterType == hm);
object HM(string type, string name) => name == null ? null! : Activator.CreateInstance(hm, T(type).GetMethod(name, All)!)!;
void Apply(string label, MethodBase target, string type, string prefix = null!, string transpiler = null!, string postfix = null!) =>
    Check("Harmony.Patch " + label, () => { patch.Invoke(instance, new[] { target, HM(type, prefix), HM(type, postfix), HM(type, transpiler), null }); return "ok"; });
Apply("Ragdoll correction", ragdoll, "Plugin", transpiler: "TranspileCorrection");
Apply("GameScreen.Update collider fix", Method("Barotrauma.GameScreen", "Update"), "ColliderUpdateFix", prefix: "BeginStep", transpiler: "Transpiler");
Apply("ItemContainer.Update", Method("Barotrauma.Items.Components.ItemContainer", "Update"), "ContainerEffectFastPath", transpiler: "Transpiler");
Apply("StatusEffect.AddNearbyTargets", Method("Barotrauma.StatusEffect", "AddNearbyTargets"), "NearbyItemIndex", prefix: "BeforeQuery");
Apply("PhysicsBody.Remove", Method("Barotrauma.PhysicsBody", "Remove"), "ActiveBodyIndex", transpiler: "RemoveTranspiler");
Apply("UpgradeManager.SanityCheckUpgrades", Method("Barotrauma.UpgradeManager", "SanityCheckUpgrades"), "UpgradeSanityFastPath", prefix: "Before");
Apply("Item.CheckCleanable", Method("Barotrauma.Item", "CheckCleanable"), "CleanableItemIndex", transpiler: "CheckTranspiler");
Apply("Item.RemoveFromLists", Method("Barotrauma.Item", "RemoveFromLists"), "CleanableItemIndex", transpiler: "RemoveTranspiler");
Apply("DebugConsole.AddToGUIUpdateList (status window)", Method("Barotrauma.DebugConsole", "AddToGUIUpdateList"), "StatusReport", postfix: "EveryFrame");
