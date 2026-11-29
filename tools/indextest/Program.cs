// Randomized differential test of NearbyItemIndex candidate maintenance against a brute-force
// tag scan, using uninitialized real Item/ItemPrefab/StatusEffect objects (no game startup).
// args: <modAssembly> <probeDir>...
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

var dirs = args.Skip(1).ToArray();
AssemblyLoadContext.Default.Resolving += (ctx, name) =>
{
    foreach (var d in dirs) { string p = Path.Combine(d, name.Name + ".dll"); if (File.Exists(p)) return ctx.LoadFromAssemblyPath(p); }
    return null;
};
var mod = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(args[0]));
var game = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("DedicatedServer"));
var core = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("BarotraumaCore"));
var xna = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("XNATypes"));
const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

Type idType = core.GetType("Barotrauma.Identifier", true)!;
Type itemType = game.GetType("Barotrauma.Item", true)!, prefabType = game.GetType("Barotrauma.ItemPrefab", true)!;
Type effectType = game.GetType("Barotrauma.StatusEffect", true)!;
Type index = mod.GetType("ReboundGuard.NearbyItemIndex", true)!;
Type hashSetType = typeof(HashSet<>).MakeGenericType(idType);
var immutableCreate = typeof(System.Collections.Immutable.ImmutableHashSet).GetMethods()
    .First(m => m.Name == "CreateRange" && m.GetParameters().Length == 1).MakeGenericMethod(idType);
FieldInfo F(Type t, string n) { for (var c = t; c != null; c = c.BaseType) { var f = c.GetField(n, All | BindingFlags.DeclaredOnly); if (f != null) return f; } throw new MissingFieldException(t.Name, n); }

object Id(string s) => Activator.CreateInstance(idType, s)!;
object IdArray(IEnumerable<string> xs) { var a = Array.CreateInstance(idType, xs.Count()); int i = 0; foreach (var x in xs) a.SetValue(Id(x), i++); return a; }
object Immutable(IEnumerable<string> xs) => immutableCreate.Invoke(null, new[] { IdArray(xs) })!;

var rng = new Random(int.Parse(Environment.GetEnvironmentVariable("SEED") ?? "1"));
const int Keys = 40;
string Key(int k) => "k" + k;
var prefabs = new List<(object Prefab, string Id, string[] Tags)>();
for (int p = 0; p < 30; p++)
{
    var prefab = RuntimeHelpers.GetUninitializedObject(prefabType);
    string id = "prefab" + p; var tags = new[] { Key(rng.Next(Keys)) };
    F(prefabType, "Identifier").SetValue(prefab, Id(id));
    F(prefabType, "tags").SetValue(prefab, Immutable(tags));
    prefabs.Add((prefab, id, tags));
}
var itemTags = new Dictionary<object, HashSet<string>>(ReferenceEqualityComparer.Instance);
var itemPrefab = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
FieldInfo tagsField = F(itemType, "tags"), prefabField = F(itemType, "Prefab");
MethodInfo hsAdd = hashSetType.GetMethod("Add")!, hsRemove = hashSetType.GetMethod("Remove")!;
object NewItem()
{
    var item = RuntimeHelpers.GetUninitializedObject(itemType);
    int p = rng.Next(prefabs.Count);
    prefabField.SetValue(item, prefabs[p].Prefab);
    var set = Activator.CreateInstance(hashSetType)!; tagsField.SetValue(item, set);
    var names = new HashSet<string>();
    for (int t = rng.Next(3); t > 0; t--) { string k = Key(rng.Next(Keys)); names.Add(k); hsAdd.Invoke(set, new[] { Id(k) }); }
    itemTags[item] = names; itemPrefab[item] = p;
    return item;
}
bool Matches(object item, HashSet<string> ids)
{
    var pf = prefabs[itemPrefab[item]];
    return ids.Contains(pf.Id) || pf.Tags.Any(ids.Contains) || itemTags[item].Any(ids.Contains);
}

var list = (IList)itemType.GetField("ItemList", All)!.GetValue(null)!;
list.Clear();
for (int i = 0; i < 3000; i++) list.Add(NewItem());

// Index state as Install would leave it, without patching.
index.GetField("installed", All)!.SetValue(null, true);
index.GetField("protectedMethods", All)!.SetValue(null, Array.Empty<MethodBase>());
index.GetMethod("BeginSimulation", All)!.Invoke(null, null);
var getCandidates = index.GetMethod("GetCandidates", All)!;

var effects = new List<(object Effect, HashSet<string> Ids)>();
foreach (var ids in new[] { new[] { "k1" }, new[] { "k2" }, new[] { "prefab3" }, new[] { "k5", "k6", "prefab7" }, new[] { "k9", "k10" } })
{
    var effect = RuntimeHelpers.GetUninitializedObject(effectType);
    F(effectType, "<TargetIdentifiers>k__BackingField").SetValue(effect, Immutable(ids));
    F(effectType, "<Range>k__BackingField").SetValue(effect, 1.0e6f);
    effects.Add((effect, new HashSet<string>(ids)));
}
object origin = Activator.CreateInstance(xna.GetType("Microsoft.Xna.Framework.Vector2", true)!, 0f, 0f)!;

int compared = 0, fallbacks = 0, failures = 0;
for (int step = 0; step < 3000; step++)
{
    int op = rng.Next(10);
    if (op < 4) { for (int r = rng.Next(1, 6); r > 0 && list.Count > 300; r--) list.RemoveAt(rng.Next(list.Count)); }      // middle removals
    else if (op < 6) { for (int a = rng.Next(1, 6); a > 0; a--) list.Add(NewItem()); }                                         // tail appends
    else if (op < 7) { for (int r = rng.Next(1, 4); r > 0; r--) list.RemoveAt(rng.Next(list.Count)); list.Add(NewItem()); }   // both
    else if (op < 9)
    {   // tag mutation in place, through the same HashSet the game uses
        var item = list[rng.Next(list.Count)]!; var set = tagsField.GetValue(item)!; string k = Key(rng.Next(Keys));
        if (itemTags[item].Remove(k)) hsRemove.Invoke(set, new[] { Id(k) }); else { itemTags[item].Add(k); hsAdd.Invoke(set, new[] { Id(k) }); }
    }
    else
    {   // replace the tag set reference (Item.Tags setter does this)
        var item = list[rng.Next(list.Count)]!; var set = Activator.CreateInstance(hashSetType)!; var names = new HashSet<string> { Key(rng.Next(Keys)) };
        foreach (var n in names) hsAdd.Invoke(set, new[] { Id(n) });
        tagsField.SetValue(item, set); itemTags[item] = names;
    }
    if (step % 50 == 0) Thread.Sleep(5); // let the background initial build finish
    foreach (var (effect, ids) in effects)
    {
        var result = (IList)getCandidates.Invoke(null, new[] { effect, origin })!;
        if (ReferenceEquals(result, list)) { fallbacks++; continue; }
        var expected = list.Cast<object>().Where(i => Matches(i, ids)).ToList();
        bool same = expected.Count == result.Count && expected.Zip(result.Cast<object>()).All(p => ReferenceEquals(p.First, p.Second));
        compared++;
        if (!same && failures++ < 5) Console.WriteLine($"MISMATCH step={step} ids={string.Join(",", ids)} expected={expected.Count} got={result.Count}");
    }
}
Console.WriteLine($"compared={compared}; fallbacks={fallbacks}; failures={failures}");
Console.WriteLine(index.GetMethod("Report", All)!.Invoke(null, null));
Environment.Exit(failures == 0 && compared > 0 ? 0 : 1);
