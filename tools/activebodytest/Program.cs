// Offline reproducer for same-count external list replacement on 1.15.40.
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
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
const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
var mod = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(args[0]));
var game = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("DedicatedServer"));
var type = game.GetType("Barotrauma.PhysicsBody", true);
var index = mod.GetType("ReboundGuard.ActiveBodyIndex", true);
var list = (IList)type.GetProperty("ActiveBodyList", flags).GetValue(null);
void Call(string name, params object[] values) => index.GetMethod(name, flags).Invoke(null, values);
object Body() => RuntimeHelpers.GetUninitializedObject(type);
var ht = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("0Harmony")).GetType("HarmonyLib.Harmony", true);
var owner = Activator.CreateInstance(ht, "reboundguard.activebodytest");
var enabled = mod.GetType("ReboundGuard.Settings", true).GetField("IndexActiveBodyList", flags);
Call("Install", owner);
if (!(bool)index.GetField("installed", flags).GetValue(null)) throw new InvalidOperationException("active body index did not install");
var a = Body();
var b = Body();
var c = Body();
foreach (var op in new[] { "Add", "RemoveFromList" })
{
    list.Clear();
    Call("Add", a);
    Call("Add", b);
    list[0] = c;
    Call(op, c);
    int count = list.Cast<object>().Count(x => ReferenceEquals(x, c));
    int expected = op == "Add" ? 1 : 0;
    Console.WriteLine($"{op} expected_C={expected} actual_C={count} total={list.Count}");
    if (count != expected || !list.Contains(b) || list.Count != expected + 1) Environment.ExitCode = 1;
}
if (Environment.ExitCode != 0) return;

list.Clear();
Call("Add", a);
long Rebuilds() => (long)index.GetField("rebuilds", flags).GetValue(null);
long initial = Rebuilds();
for (int i = 0; i < 1024; i++)
{
    Call("Add", b);
    Call("Add", a);
    Call("RemoveFromList", a);
    Call("Add", a);
    Call("RemoveFromList", b);
}
if (Rebuilds() != initial || list.Count != 1 || !ReferenceEquals(list[0], a))
    throw new InvalidOperationException("unexpected rebuild or drift during regular changes");
Console.WriteLine("PASS 5120 owned operations without rebuild");

// Compare membership and multiplicities, not iteration order: RA deliberately
// swap-removes an indexed body. Use this step's actual list as the input oracle.
const int seed = 511;
var random = new Random(seed);
var pool = Enumerable.Range(0, 40).Select(_ => Body()).ToArray();
object Pick() => pool[random.Next(pool.Length)];
int degraded = 0, off = 0, swaps = 0, repopulations = 0;
for (int i = 0; i < 10000; i++)
{
    bool on = i % 17 != 0;
    enabled.SetValue(null, on);
    if (!on) off++;
    if (i % 53 == 0)
    {
        int n = list.Count;
        list.Clear();
        for (int j = 0; j < n; j++) list.Add(pool[(j + i) % pool.Length]);
        repopulations++;
    }
    if (i % 5 == 0 && list.Count > 0)
    {
        var fresh = pool.FirstOrDefault(x => !list.Contains(x));
        list[random.Next(list.Count)] = (i % 35 == 0 && list.Count > 1) ? list[0] : fresh ?? Pick();
        swaps++;
    }
    if (i % 47 == 0) list.Add(null);
    if (i % 47 == 1 && list.Contains(null)) list.Remove(null);
    var expected = list.Cast<object>().ToList();
    if (expected.Contains(null) || expected.Distinct(ReferenceEqualityComparer.Instance).Count() != expected.Count) degraded++;
    object body = Pick();
    if (random.Next(2) == 0)
    {
        if (!expected.Contains(body)) expected.Add(body);
        Call("Add", body);
    }
    else
    {
        expected.Remove(body);
        Call("RemoveFromList", body);
    }
    foreach (object actual in list)
        if (!expected.Remove(actual)) throw new InvalidOperationException($"unexpected body at {i}");
    if (expected.Count != 0) throw new InvalidOperationException($"missing body at {i}");
}
Console.WriteLine($"PASS seed={seed} operations=10000 off={off} replacements={swaps} clear_refill={repopulations} duplicate_or_null={degraded}");
