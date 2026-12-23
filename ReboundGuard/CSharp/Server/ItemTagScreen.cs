using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using HarmonyLib;
using Rule = Barotrauma.CharacterParams.TargetParams;

namespace ReboundGuard
{
    // For an unmodified Item.HasTag, both default sets must consult the
    // identifier's hash. A missing bit proves absence. Set bits never prove
    // presence, so positives and collisions still go through the real method.
    internal static class ItemTagScreen
    {
        internal static bool Installed;
        internal static long Queries, Rejected, Checked;
        private static FeatureGate gate;
        private static MethodInfo hasTag, getTag, getTags;
        private static ImmutableHashSet<Identifier> recent;
        private static ulong recentBits;
        private static bool callbacks;
        private sealed class Summary
        {
            internal readonly ulong Mask;
            internal Summary(ImmutableHashSet<Identifier> tags)
            {
                foreach (var value in tags) Mask |= Bits(value);
            }
        }
        private static readonly ConditionalWeakTable<ImmutableHashSet<Identifier>, Summary> summaries =
            new ConditionalWeakTable<ImmutableHashSet<Identifier>, Summary>();

        internal static void Install()
        {
            if (!Settings.LabItemTagScreen || !ItemTargetRules.Installed) return;
            hasTag = AccessTools.DeclaredMethod(typeof(Item), "HasTag", new[] { typeof(Identifier) });
            getTag = AccessTools.PropertyGetter(typeof(Rule), "Tag");
            getTags = AccessTools.PropertyGetter(typeof(ItemPrefab), "Tags");
            var getPrefab = AccessTools.PropertyGetter(typeof(Item), "Prefab");
            var hash = AccessTools.DeclaredMethod(typeof(Identifier), "GetHashCode");
            var hashValue = AccessTools.PropertyGetter(typeof(Identifier), "HashCode");
            gate = FeatureGate.Prepare("AI item tag screen",
                FeatureGate.Audited(hasTag,"S591742685207683CC690B1760AA690B28CDEBE1E733D661EBCC350FD2F3D45D5") &&
                FeatureGate.Audited(getTag,"S2C02D0B7EAE90F52FC2BCEFB7EA65C42CC13A16EA68BF7461FE90E800175AC51") &&
                FeatureGate.Audited(getTags,"S609AE1EFEF117028A3A5D493E1723FA294A728CF31EE05AE9BA0A670038B547D") &&
                FeatureGate.Audited(getPrefab,"SBE858CF1B7EFE32D21D10B0D0F4A47886C2E73CEF36DD9A5FBFD749EFC248872") &&
                FeatureGate.Audited(hash,"SC0A5ADC4702C0F3B330DD8B647B3D1EAC0FC2A930BD5B6703FC24F79EA4B8DB5") &&
                FeatureGate.Audited(hashValue,"S890579486E4E63F7FA62676E9C3832CAEDE2D942459B49489DDC3BC846B0E0D6"),
                hasTag, getTag, getTags, getPrefab, hash, hashValue,
                AccessTools.Method(typeof(HashSet<Identifier>), "Contains", new[]{typeof(Identifier)}),
                AccessTools.Method(typeof(ImmutableHashSet<Identifier>), "Contains", new[]{typeof(Identifier)}),
                AccessTools.Method(typeof(HashSet<Identifier>), "GetEnumerator"),
                AccessTools.Method(typeof(HashSet<Identifier>.Enumerator), "MoveNext"),
                AccessTools.Method(typeof(ImmutableHashSet<Identifier>), "GetEnumerator"),
                AccessTools.Method(typeof(ImmutableHashSet<Identifier>.Enumerator), "MoveNext"));
            callbacks = gate == null && hasTag != null && getTag != null &&
                (PatchSafety.HasForeignPatch(hasTag) || PatchSafety.HasForeignPatch(getTag));
            if (gate == null) return;
            gate.Activate(value =>
            {
                Installed = value;
                if (!value) { callbacks = true; Clear(); }
            });
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ulong Bits(Identifier tag)
        {
            int h = tag.GetHashCode();
            return (1UL << h) | (1UL << (h >> 8));
        }

        // A JIT-inlined caller can still execute the unpatched body after the
        // feature retires. In conflict mode bind the current methods afresh on
        // each query. Never retain a replacement from an unloaded owner.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Dispatch(List<Rule> rules, Item item, List<Identifier> output)
        {
            if (!callbacks) return false;
            var test = hasTag.CreateDelegate<Func<Item,Identifier,bool>>();
            var read = getTag.CreateDelegate<Func<Rule,Identifier>>();
            foreach (var rule in rules)
                if (test(item,read(rule))) output.Add(read(rule));
            return true;
        }

        internal static bool TryScan(List<Rule> rules, Item item, List<Identifier> output)
        {
            if (!Installed || !gate.Allow()) return Dispatch(rules,item,output);
            var live = item.tags;
            // Do not change the dev12 rule walk for a short or dense query.
            // No candidate can be suppressed on that path.
            bool eligible = rules.Count >= 12 && live != null && live.Count <= 10 && live.Count * 2 < rules.Count;
            // These callbacks can replace the lookup or mutate tags. Do not wait
            // for the next periodic dependency refresh for them.
            if (PatchSafety.HasForeignPatch(hasTag) || (eligible &&
                (PatchSafety.HasForeignPatch(getTag) || PatchSafety.HasForeignPatch(getTags))))
            {
                gate.Retire("item or rule callback changed");
                return Dispatch(rules,item,output);
            }
            if (!eligible) return false;
            var prefab = item.Prefab;
            if (item.GetType() != typeof(Item) || live.GetType() != typeof(HashSet<Identifier>) ||
                !ReferenceEquals(live.Comparer, EqualityComparer<Identifier>.Default) ||
                prefab == null || prefab.GetType() != typeof(ItemPrefab)) return false;
            var fixedTags = prefab.Tags;
            if (fixedTags == null || !ReferenceEquals(fixedTags.KeyComparer, EqualityComparer<Identifier>.Default) ||
                fixedTags.Count > 16) return false;

            // One hot immutable set plus weak keys for mixed prefabs. No
            // reference to an Item, rule list or mutable set crosses a query.
            // Re-read live tags on every query, including remove+add and Clear.
            if (!ReferenceEquals(recent, fixedTags))
            {
                if (!summaries.TryGetValue(fixedTags, out var value))
                {
                    value = new Summary(fixedTags);
                    summaries.Add(fixedTags,value);
                }
                recentBits = value.Mask;
                recent = fixedTags;
            }
            ulong mask = recentBits;
            if (live.Count != 0)
                foreach (var tag in live) mask |= Bits(tag);
            int rejected = 0;
            foreach (var rule in rules)
            {
                var id = rule.Tag;
                ulong bits = Bits(id);
                if ((mask & bits) != bits) { rejected++; continue; }
                if (item.HasTag(id)) output.Add(rule.Tag);
            }
            Queries++;
            Rejected += rejected;
            Checked += rules.Count - rejected;
            return true;
        }

        internal static void Clear() { recent = null; recentBits = 0; summaries.Clear(); }
        internal static void Reset()
        {
            Clear();
            gate = null;
            hasTag = getTag = getTags = null;
            Installed = false;
            callbacks = false;
            Queries = Rejected = Checked = 0;
        }
    }
}
