// Client-side smoke test against LuaCs's publicized client assembly (full IL): fingerprint
// gates, transpiler checks and actual Harmony patch application. Optional
// RG_TEST_CLIENT_EVENTS=1 runs the offline event receiver on the retail DLL.
using System.Reflection; using System.Runtime.Loader;
var dirs = args.Skip(1).ToArray();
AssemblyLoadContext.Default.Resolving += (ctx, name) =>
{
    if (name.Name.StartsWith("System.") || name.Name.StartsWith("Microsoft.")) return null;
    foreach (var d in dirs) { var p = Path.Combine(d, name.Name + ".dll"); if (File.Exists(p)) return ctx.LoadFromAssemblyPath(p); }
    return null;
};
var mod = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(args[0]));
const BindingFlags All = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
Type T(string n) => mod.GetType("ReboundGuard." + n, true)!;
object Call(Type t, string m, params object[] a) => t.GetMethod(m, All)!.Invoke(null, a)!;
void Check(string label, Func<object> f) { try { Console.WriteLine($"{label}: {f()}"); } catch (Exception e) { var x = e is TargetInvocationException t ? t.InnerException! : e; Console.WriteLine($"{label}: EXCEPTION {x.GetType().Name}: {x.Message}" + (x.InnerException != null ? " / inner: " + x.InnerException.GetType().Name + ": " + x.InnerException.Message : "")); } }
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
// 0.4.12: optional frame-rate trade-offs (live switches) and the F7 switch page.
Check("FpsTradeoffs.BindEffectType", () => Call(T("FpsTradeoffs"), "BindEffectType"));
Apply("StatusEffect.ApplyProjSpecific (trail particles)", game.GetType("Barotrauma.StatusEffect", true)!.GetMethod("ApplyProjSpecific", All | BindingFlags.Instance)!, "FpsTradeoffs", prefix: "BeforeApply");
foreach (var m in game.GetType("Barotrauma.Particles.ParticleEmitter", true)!.GetMethods(All | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => m.Name == "Emit")) Console.WriteLine("Emit overload: " + string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name)));
Check("FpsTradeoffs.FindEmit", () => Call(T("FpsTradeoffs"), "FindEmit")?.ToString() ?? "null");
Apply("ParticleEmitter.Emit (trail particles)", (MethodBase)Call(T("FpsTradeoffs"), "FindEmit"), "FpsTradeoffs", prefix: "BeforeEmit");
Apply("LightComponent.Update (projectile light shadows)", Method("Barotrauma.Items.Components.LightComponent", "Update"), "FpsTradeoffs", postfix: "AfterLightUpdate");
// 0.4.15: render allocation fixes (transpilers applied for real).
Check("LosTranspiler shape", () => Count(T("RenderAllocationFixes").GetMethod("LosTranspiler", All)!.Invoke(null, new object[] { Instructions(Method("Barotrauma.Lights.LightManager", "UpdateObstructVision")) })!) + " instructions");
Check("RagdollTranspiler shape", () => Count(T("RenderAllocationFixes").GetMethod("RagdollTranspiler", All)!.Invoke(null, new object[] { Instructions(game.GetType("Barotrauma.Ragdoll", true)!.GetMethods(All | BindingFlags.Instance | BindingFlags.DeclaredOnly).First(m => m.Name == "Draw" && m.GetParameters().Length == 3)) })!) + " instructions");
Apply("LightManager.UpdateObstructVision (LOS arrays)", Method("Barotrauma.Lights.LightManager", "UpdateObstructVision"), "RenderAllocationFixes", transpiler: "LosTranspiler");
Apply("Ragdoll.Draw (joint loop)", game.GetType("Barotrauma.Ragdoll", true)!.GetMethods(All | BindingFlags.Instance | BindingFlags.DeclaredOnly).First(m => m.Name == "Draw" && m.GetParameters().Length == 3), "RenderAllocationFixes", transpiler: "RagdollTranspiler");
Apply("Limb.Draw (tint floats)", game.GetType("Barotrauma.Limb", true)!.GetMethods(All | BindingFlags.Instance | BindingFlags.DeclaredOnly).First(m => m.Name == "Draw" && m.GetParameters().Length == 4), "RenderAllocationFixes", transpiler: "LimbTranspiler");
Check("RenderAllocationFixes.SetFloat semantics", () => {
    var d = new Dictionary<string, object>(); var set = T("RenderAllocationFixes").GetMethod("SetFloat", All)!;
    set.Invoke(null, new object[] { d, "a", 1.5f }); var box1 = d["a"]; set.Invoke(null, new object[] { d, "a", 1.5f }); bool reused = ReferenceEquals(box1, d["a"]);
    set.Invoke(null, new object[] { d, "a", -0.0f }); set.Invoke(null, new object[] { d, "z", 0.0f }); set.Invoke(null, new object[] { d, "z", -0.0f });
    return $"reused={reused} a={d["a"]} negzero_bits={BitConverter.SingleToInt32Bits((float)d["z"])}"; });
// 0.4.10: Limb drawing reads ActiveWearingItems through a pooled lazy view.
var limbType = game.GetType("Barotrauma.Limb", true)!;
var wsType = game.GetType("Barotrauma.WearableSprite", true)!;
var lw = T("LimbWearablesFastPath");
var activeGetter = (MethodInfo)accessTools.GetMethod("PropertyGetter", new[] { typeof(Type), typeof(string) })!.Invoke(null, new object[] { limbType, "ActiveWearingItems" })!;
lw.GetField("getter", All)!.SetValue(null, activeGetter);
lw.GetField("watch", All)!.SetValue(null, Activator.CreateInstance(mod.GetType("ReboundGuard.PatchSafety+Watch", true)!, All | BindingFlags.Instance, null, new object[] { new MethodBase[] { activeGetter } }, null));
Check("LimbWearablesFastPath getter fingerprint", () => Call(fp, "Matches", activeGetter, Fp("LimbActiveWearingItems")));
foreach (var m in limbType.GetMethods(All | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => (m.Name == "Draw" && m.GetParameters().Length == 4) || m.Name.StartsWith("<Draw>g__ShouldHideLimb") || m.Name == "DrawWearable"))
{
    Check("LimbWearablesFastPath.Transpiler(" + m.Name + ")", () => Count(lw.GetMethod("Transpiler", All)!.Invoke(null, new object[] { Instructions(m), m })!) + " instructions");
    Check("Harmony.Patch Limb." + m.Name, () => { patch.Invoke(instance, new[] { m, null, null, HM("LimbWearablesFastPath", "Transpiler"), null }); return "ok"; });
}
// Differential test against the original getter: random lists, random IsActive, nested and partial enumeration.
Check("LimbWearablesFastPath differential test", () =>
{
    var rng = new Random(1234); long cases = 0, mismatches = 0;
    var listField = limbType.GetField("WearingItems", All | BindingFlags.Instance)!;
    var activeField = wsType.GetField("<IsActive>k__BackingField", All | BindingFlags.Instance)!;
    var listType = typeof(List<>).MakeGenericType(wsType);
    var activeM = lw.GetMethod("Active", All)!;
    for (int n = 0; n < 4000; n++)
    {
        object limb = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(limbType);
        var list = (System.Collections.IList)Activator.CreateInstance(listType)!;
        listField.SetValue(limb, list);
        int size = rng.Next(0, 7);
        var items = new List<object>();
        for (int i = 0; i < size; i++) { var w = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(wsType); activeField.SetValue(w, rng.Next(3) > 0); list.Add(w); items.Add(w); }
        for (int round = 0; round < 3; round++)
        {
            var orig = ((System.Collections.IEnumerable)activeGetter.Invoke(limb, null)!).Cast<object>().ToList();
            var mine = ((System.Collections.IEnumerable)activeM.Invoke(null, new[] { limb })!).Cast<object>().ToList();
            cases++; if (!orig.SequenceEqual(mine)) mismatches++;
            // nested: for each element of the outer view, enumerate the inner view fully (same limb)
            var nestedOrig = new List<object>(); var nestedMine = new List<object>();
            foreach (var a in (System.Collections.IEnumerable)activeGetter.Invoke(limb, null)!) foreach (var b in (System.Collections.IEnumerable)activeGetter.Invoke(limb, null)!) nestedOrig.Add(b);
            foreach (var a in (System.Collections.IEnumerable)activeM.Invoke(null, new[] { limb })!) foreach (var b in (System.Collections.IEnumerable)activeM.Invoke(null, new[] { limb })!) nestedMine.Add(b);
            cases++; if (!nestedOrig.SequenceEqual(nestedMine)) mismatches++;
            // partial enumeration (break after the first element), then a full one: pooled enumerator reuse
            foreach (var a in (System.Collections.IEnumerable)activeM.Invoke(null, new[] { limb })!) break;
            var again = ((System.Collections.IEnumerable)activeM.Invoke(null, new[] { limb })!).Cast<object>().ToList();
            cases++; if (!orig.SequenceEqual(again)) mismatches++;
            // lazy filtering: flip IsActive of a later element while enumerating, in both
            if (items.Count >= 2)
            {
                var flip = items[items.Count - 1]; bool before = (bool)activeField.GetValue(flip)!;
                List<object> Run(Func<System.Collections.IEnumerable> src) { var r = new List<object>(); bool first = true; foreach (var x in src()) { if (first) { activeField.SetValue(flip, !before); first = false; } r.Add(x); } activeField.SetValue(flip, before); return r; }
                var lo = Run(() => (System.Collections.IEnumerable)activeGetter.Invoke(limb, null)!);
                var lm = Run(() => (System.Collections.IEnumerable)activeM.Invoke(null, new[] { limb })!);
                cases++; if (!lo.SequenceEqual(lm)) mismatches++;
            }
            // modifying the list during enumeration throws in both
            if (items.Count >= 1)
            {
                string Throws(Func<System.Collections.IEnumerable> src) { try { foreach (var x in src()) { list.Add(items[0]); } return "none"; } catch (InvalidOperationException) { return "IOE"; } finally { while (list.Count > items.Count) list.RemoveAt(list.Count - 1); } }
                string to = Throws(() => (System.Collections.IEnumerable)activeGetter.Invoke(limb, null)!), tm = Throws(() => (System.Collections.IEnumerable)activeM.Invoke(null, new[] { limb })!);
                cases++; if (to != tm) mismatches++;
            }
            foreach (var w in items) activeField.SetValue(w, rng.Next(3) > 0);
        }
    }
    return "cases=" + cases + " mismatches=" + mismatches + " views_created=" + lw.GetField("views_created", All)!.GetValue(null);
});
if (Environment.GetEnvironmentVariable("RG_TEST_CLIENT_EVENTS") == "1") ClientEventReceive.Run(game,mod,harmonyType);
