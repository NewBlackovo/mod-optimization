using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

namespace ReboundGuard
{
    // Item.WritePropertyChange runs once per property-change entity event PER RECIPIENT AND PER SEND
    // (unacknowledged events are re-sent to clients with packet loss or high ping). Each call rebuilds
    // the item's editable-property list: GetInGameEditableProperties(true) =
    // GetProperties<ConditionallyEditable>().Union(GetProperties<InGameEditable>()).ToList(), or
    // GetProperties<Editable>() - a LINQ attribute filter over every serializable property of the item
    // and of every component, three lists and a Union set. The list is only read (Count, and a None()
    // lookup of the changed (entity, property) pair).
    // Measured with protocol-level fake clients whose acks lag (server keeps re-sending): the property
    // event writes dominated the main thread (~45%) and allocation reached ~460 MB/s.
    //
    // Equivalent: only inside WritePropertyChange the two list builders are redirected to a per-item
    // cache. The cached list was built by the original method and is used only by that read-only code
    // (audited IL: get_Count and the None() lookup). It is valid while the item's component list and the
    // SerializableProperties dictionary of the item and of each component are the same objects with the
    // same count, version and ordered property references (Remove, Clear and overwrite may not bump _version); attributes come from reflection and never
    // change. Otherwise the original method rebuilds it. Conditional (ignoreConditions: false) calls and
    // any other patch on the list builders go to the original every time. Fingerprint-gated.
    public static class PropertyListCache
    {
        internal static bool Installed;
        private static MethodInfo target, inGameMethod, editableMethod, staticGetProperties;
        private static Func<Item, bool, List<(object obj, SerializableProperty property)>> OriginalInGame;
        private static readonly AccessTools.FieldRef<Item, List<ItemComponent>> Components = AccessTools.FieldRefAccess<Item, List<ItemComponent>>("components");
        private static readonly AccessTools.FieldRef<List<ItemComponent>, int> ListVersion = AccessTools.FieldRefAccess<List<ItemComponent>, int>("_version");
        private static readonly AccessTools.FieldRef<Dictionary<Identifier, SerializableProperty>, int> DictVersion = AccessTools.FieldRefAccess<Dictionary<Identifier, SerializableProperty>, int>("_version");
        private static readonly ConditionalWeakTable<Item, Entry> cache = new ConditionalWeakTable<Item, Entry>();
        private static long hits, builds, bypasses, mismatches;
        private static PatchSafety.Watch watch;

        private sealed class Entry
        {
            internal List<ItemComponent> components; internal int componentsVersion;
            internal Dictionary<Identifier, SerializableProperty>[] dicts; internal int[] versions;
            internal List<(object obj, SerializableProperty property)> inGame, editable;
            internal SerializableProperty[][] ordered;
        }

        internal static void Install(Harmony harmony)
        {
            Reset();
            if (!Settings.Wanted(Settings.CachePropertyChangeLists) || !GameVersions.AllowsShapeValidatedPatches(GameVersions.Current)) return;
            target = AccessTools.Method(typeof(Item), "WritePropertyChange");
            inGameMethod = AccessTools.Method(typeof(Item), "GetInGameEditableProperties", new[] { typeof(bool) });
            MethodInfo generic = typeof(Item).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(m => m.Name == "GetProperties" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0);
            editableMethod = generic?.MakeGenericMethod(typeof(Editable));
            staticGetProperties = typeof(SerializableProperty).GetMethods(BindingFlags.Static | BindingFlags.Public)
                .FirstOrDefault(m => m.Name == "GetProperties" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1);
            string problem = target == null || inGameMethod == null || editableMethod == null || staticGetProperties == null ? "methods not found" :
                PatchSafety.HasForeignPatch(target) ? "other patch on WritePropertyChange" :
                !Fingerprints.Matches(target, Fingerprints.WritePropertyChange) ? "unaudited WritePropertyChange (" + SemanticFingerprint.Of(target) + ")" :
                !Fingerprints.Matches(inGameMethod, Fingerprints.GetInGameEditableProperties) ? "unaudited GetInGameEditableProperties (" + SemanticFingerprint.Of(inGameMethod) + ")" : null;
            if (problem != null) { Plugin.Log("property change list cache not installed: " + problem); return; }
            watch = new PatchSafety.Watch(inGameMethod, editableMethod, staticGetProperties);
            OriginalInGame = AccessTools.MethodDelegate<Func<Item, bool, List<(object obj, SerializableProperty property)>>>(inGameMethod);
            harmony.Patch(target, transpiler: new HarmonyMethod(typeof(PropertyListCache), nameof(Transpiler)));
            Installed = true;
            Plugin.Log("property change list cache installed: per-item editable-property lists for WritePropertyChange, validated by component/dictionary versions");
        }

        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            int inGame = 0, editable = 0;
            foreach (CodeInstruction instruction in code)
            {
                if (!(instruction.operand is MethodInfo m)) continue;
                if (m == inGameMethod) { instruction.opcode = OpCodes.Call; instruction.operand = AccessTools.Method(typeof(PropertyListCache), nameof(InGameEditable)); inGame++; }
                else if (m == editableMethod) { instruction.opcode = OpCodes.Call; instruction.operand = AccessTools.Method(typeof(PropertyListCache), nameof(Editable)); editable++; }
            }
            if (inGame != 1 || editable != 1) throw new InvalidOperationException("Unknown WritePropertyChange IL (in-game lists " + inGame + ", editable lists " + editable + ")");
            return code;
        }

        // Another mod changing what the builders return must keep working: then never cache.
        private static bool Foreign() => watch == null || watch.Foreign();

        public static List<(object obj, SerializableProperty property)> InGameEditable(Item item, bool ignoreConditions)
        {
            if (!ignoreConditions || !Settings.CachePropertyChangeLists || Foreign()) { bypasses++; return OriginalInGame(item, ignoreConditions); }
            Entry entry = Current(item);
            if (entry.inGame == null) { entry.inGame = OriginalInGame(item, true); builds++; }
            else
            {
                hits++;
                if (Settings.VerifyPropertyListCache)
                {
                    var native = OriginalInGame(item, true);
                    if (!Same(entry.inGame, native)) { mismatches++; cache.Remove(item); return native; }
                }
            }
            return entry.inGame;
        }

        public static List<(object obj, SerializableProperty property)> Editable(Item item)
        {
            if (!Settings.CachePropertyChangeLists || Foreign()) { bypasses++; return item.GetProperties<Editable>(); }
            Entry entry = Current(item);
            if (entry.editable == null) { entry.editable = item.GetProperties<Editable>(); builds++; }
            else
            {
                hits++;
                if (Settings.VerifyPropertyListCache)
                {
                    var native = item.GetProperties<Editable>();
                    if (!Same(entry.editable, native)) { mismatches++; cache.Remove(item); return native; }
                }
            }
            return entry.editable;
        }

        // The entry for the item's current component/property state (a fresh one if anything changed).
        private static Entry Current(Item item)
        {
            List<ItemComponent> components = Components(item);
            if (cache.TryGetValue(item, out Entry entry) && Valid(item, components, entry)) return entry;
            entry = new Entry { components = components, componentsVersion = components == null ? 0 : ListVersion(components) };
            int count = 1 + (components?.Count ?? 0);
            entry.dicts = new Dictionary<Identifier, SerializableProperty>[count];
            entry.versions = new int[count];
            entry.dicts[0] = item.SerializableProperties; entry.versions[0] = Version(item.SerializableProperties);
            for (int i = 1; i < count; i++) { var d = components[i - 1].SerializableProperties; entry.dicts[i] = d; entry.versions[i] = Version(d); }
            entry.ordered = new SerializableProperty[count][];
            for (int i = 0; i < count; i++)
                entry.ordered[i] = entry.dicts[i]?.Values.ToArray();
            cache.AddOrUpdate(item, entry);
            return entry;
        }

        private static int Version(Dictionary<Identifier, SerializableProperty> d) => d == null ? 0 : DictVersion(d);

        private static bool Valid(Item item, List<ItemComponent> components, Entry entry)
        {
            if (!ReferenceEquals(components, entry.components) || (components != null && ListVersion(components) != entry.componentsVersion)) return false;
            int count = 1 + (components?.Count ?? 0);
            if (count != entry.dicts.Length) return false;
            if (!ReferenceEquals(item.SerializableProperties, entry.dicts[0]) || Version(item.SerializableProperties) != entry.versions[0]) return false;
            for (int i = 1; i < count; i++)
            {
                var d = components[i - 1].SerializableProperties;
                if (!ReferenceEquals(d, entry.dicts[i]) || Version(d) != entry.versions[i]) return false;
            }
            for (int i = 0; i < count; i++)
                if (!PropertyOrder.Matches(entry.dicts[i], entry.ordered[i])) return false;
            return true;
        }

        private static bool Same(List<(object obj, SerializableProperty property)> a, List<(object obj, SerializableProperty property)> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++) if (!ReferenceEquals(a[i].obj, b[i].obj) || !ReferenceEquals(a[i].property, b[i].property)) return false;
            return true;
        }

        internal static string Report()
        {
            MetricsCsv.Record("property_list_cache_hits", hits);
            string text = "property change list cache: installed=" + Installed + "; hits=" + hits + "; builds=" + builds + "; bypasses=" + bypasses +
                (Settings.VerifyPropertyListCache ? "; verify_mismatches=" + mismatches : "");
            hits = builds = bypasses = 0;
            return text;
        }
        internal static void ReleaseRound() => RoundRetention.Detach(cache);
        internal static void Reset() { Installed = false; ReleaseRound(); hits = builds = bypasses = mismatches = 0; }
    }
}
