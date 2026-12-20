using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Barotrauma;
using HarmonyLib;

namespace ReboundGuard
{
    // Item.CheckCleanable runs for every item when it is constructed, put into or taken out of an
    // inventory, or attached/detached. It does `_cleanableItems.Contains(this)` or
    // `_cleanableItems.Remove(this)` on a plain List - a linear scan over every cleanable item
    // of the round, which mostly ends in "not found" (contained items are not cleanable).
    // Measured: ~4.5% of a campaign level load with ~10k items (Array.IndexOf from CheckCleanable).
    //
    // The two methods that mutate the list (CheckCleanable, RemoveFromLists) get their four list
    // calls redirected to helpers that keep a per-item occurrence count next to the list:
    // Contains -> count > 0; Add -> List.Add + count++; Remove -> if count == 0 return false
    // (List.Remove would scan and find nothing), else the original List.Remove (same element
    // removed, order kept) + count--. The list's own _version tells whether anything else changed
    // it; then the counts are rebuilt from the list before use. Shape-validated transpilers.
    public static class CleanableItemIndex
    {
        internal static bool Installed;
        private static FieldInfo listField;
        private static List<Item> list;
        private static readonly AccessTools.FieldRef<List<Item>, int> Version = AccessTools.FieldRefAccess<List<Item>, int>("_version");
        private static readonly Dictionary<Item, int> counts = new Dictionary<Item, int>(ReferenceEqualityComparer.Instance);
        private static int syncedVersion = int.MinValue;
        private static long lookups, scansAvoided, rebuilds;

        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.IndexCleanableItems) || !GameVersions.AllowsShapeValidatedPatches(GameVersions.Current)) return;
            listField = AccessTools.Field(typeof(Item), "_cleanableItems");
            MethodInfo check = AccessTools.Method(typeof(Item), "CheckCleanable");
            MethodInfo removeFromLists = AccessTools.Method(typeof(Item), "RemoveFromLists");
            if (listField == null || listField.FieldType != typeof(List<Item>) || check == null || removeFromLists == null ||
                PatchSafety.HasForeignPatch(check) || PatchSafety.HasForeignPatch(removeFromLists))
            { Plugin.Log("cleanable item index not installed: unknown code or competing patch"); return; }
            list = (List<Item>)listField.GetValue(null);
            harmony.Patch(check, transpiler: new HarmonyMethod(typeof(CleanableItemIndex), nameof(CheckTranspiler)));
            harmony.Patch(removeFromLists, transpiler: new HarmonyMethod(typeof(CleanableItemIndex), nameof(RemoveTranspiler)));
            Installed = true;
            Plugin.Log("cleanable item index installed: occurrence counts beside Item._cleanableItems; list contents and order unchanged");
        }

        private static readonly MethodInfo ListContains = typeof(List<Item>).GetMethod("Contains", new[] { typeof(Item) });
        private static readonly MethodInfo ListAdd = typeof(List<Item>).GetMethod("Add", new[] { typeof(Item) });
        private static readonly MethodInfo ListRemove = typeof(List<Item>).GetMethod("Remove", new[] { typeof(Item) });

        // Replace `ldsfld _cleanableItems; ldarg.0; callvirt List<Item>.X` sites only.
        private static List<CodeInstruction> Redirect(IEnumerable<CodeInstruction> instructions, int contains, int add, int remove)
        {
            var code = instructions.ToList();
            int seenContains = 0, seenAdd = 0, seenRemove = 0;
            for (int i = 2; i < code.Count; i++)
            {
                if (!(code[i].operand is MethodInfo m) || !code[i - 2].LoadsField(listField) || !code[i - 1].IsLdarg(0)) continue;
                string helper = m == ListContains ? nameof(Contains) : m == ListAdd ? nameof(Add) : m == ListRemove ? nameof(Remove) : null;
                if (helper == null) continue;
                if (m == ListContains) seenContains++; else if (m == ListAdd) seenAdd++; else seenRemove++;
                code[i].opcode = OpCodes.Call;
                code[i].operand = AccessTools.Method(typeof(CleanableItemIndex), helper);
            }
            if (seenContains != contains || seenAdd != add || seenRemove != remove)
                throw new InvalidOperationException($"Unknown _cleanableItems IL (contains {seenContains}, add {seenAdd}, remove {seenRemove})");
            return code;
        }
        public static IEnumerable<CodeInstruction> CheckTranspiler(IEnumerable<CodeInstruction> instructions) => Redirect(instructions, 1, 1, 1);
        public static IEnumerable<CodeInstruction> RemoveTranspiler(IEnumerable<CodeInstruction> instructions) => Redirect(instructions, 0, 0, 1);

        private static void Sync(List<Item> items)
        {
            if (ReferenceEquals(items, list) && Version(items) == syncedVersion) return;
            list = items;
            counts.Clear();
            foreach (Item item in items) counts[item] = counts.TryGetValue(item, out int n) ? n + 1 : 1;
            syncedVersion = Version(items);
            rebuilds++;
        }

        public static bool Contains(List<Item> items, Item item)
        {
            if (!Settings.IndexCleanableItems) return items.Contains(item);
            Sync(items); lookups++;
            return counts.ContainsKey(item);
        }

        public static void Add(List<Item> items, Item item)
        {
            items.Add(item);
            if (!Settings.IndexCleanableItems) return;
            if (ReferenceEquals(items, list) && Version(items) == syncedVersion + 1)
            {
                counts[item] = counts.TryGetValue(item, out int n) ? n + 1 : 1;
                syncedVersion = Version(items);
            }
        }

        public static bool Remove(List<Item> items, Item item)
        {
            if (!Settings.IndexCleanableItems) return items.Remove(item);
            Sync(items); lookups++;
            if (!counts.TryGetValue(item, out int n)) { scansAvoided++; return false; }
            bool removed = items.Remove(item);
            if (n <= 1) counts.Remove(item); else counts[item] = n - 1;
            syncedVersion = Version(items);
            return removed;
        }

        internal static string Report()
        {
            MetricsCsv.Record("cleanable_scans_avoided", scansAvoided);
            string text = "cleanable item index: installed=" + Installed + "; lookups=" + lookups + "; scans_avoided=" + scansAvoided + "; rebuilds=" + rebuilds;
            lookups = scansAvoided = 0;
            return text;
        }
        internal static int Entries => counts.Count;
        internal static void ReleaseRound()
        {
            list = null;
            syncedVersion = int.MinValue;
            counts.Clear();
            if (counts.EnsureCapacity(0) > RoundRetention.MaxSlots) counts.TrimExcess();
        }
        internal static void Reset() { Installed = false; ReleaseRound(); lookups = scansAvoided = rebuilds = 0; }
    }
}
