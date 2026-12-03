using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Barotrauma;
using HarmonyLib;

namespace ReboundGuard
{
    // Monster AI target scan (EnemyAIController.UpdateTargets -> GetTargetingTags), for every monster x every
    // potential target character, calls
    //     AIParams.GetHighestPriorityTarget(Character t)  = targets.Where(p => p.Tag == t.SpeciesName ||
    //                                                       p.Tag == t.Params.Group || t.Params.HasTag(p.Tag))
    //                                                       .MaxBy(p => p.Priority)
    //     AIParams.TryGetHighestPriorityTarget(IEnumerable<Identifier> afflictionTags, out ...)
    //                                                     = tags.None() + targets loop with tags.Any(t => t == p.Tag)
    // Both allocate (closures, delegates, LINQ iterators) on every call. Measured with ~300 TSM soldiers from
    // landing pods (红松石): GetTargetingTags = 5.8% of the server main thread, a third of it in MaxBy.
    //
    // Equivalent loops: the same predicate evaluated in the same order over the same list, MaxBy's rule
    // (first element with the largest key by Comparer<float>.Default, null when nothing matches), and the
    // same "priority > best && any tag == p.Tag" scan. Fingerprint-gated on the three methods (identical on
    // 1.15.33.2 and 1.15.34.1, server and client); the predicate lambda is shape-checked.
    public static class AiTargetPriorityFastPath
    {
        internal static bool Installed;
        private static AccessTools.FieldRef<CharacterParams.AIParams, List<CharacterParams.TargetParams>> Targets;
        private static PatchSafety.Watch watch;
        private static long byCharacter, byTags, mismatches;

        internal static void Install(Harmony harmony)
        {
            Reset();
            if (!Settings.Wanted(Settings.FastAiTargetPriority) || !GameVersions.AllowsShapeValidatedPatches(GameVersions.Current)) return;
            Type ai = typeof(CharacterParams.AIParams);
            MethodInfo byCharacterMethod = AccessTools.Method(ai, "GetHighestPriorityTarget", new[] { typeof(Character) });
            MethodInfo getTargets = AccessTools.Method(ai, "GetTargets", new[] { typeof(Character) });
            MethodInfo byTagsMethod = AccessTools.Method(ai, "TryGetHighestPriorityTarget", new[] { typeof(IEnumerable<Identifier>), typeof(CharacterParams.TargetParams).MakeByRefType() });
            FieldInfo targetsField = AccessTools.Field(ai, "targets");
            string problem = byCharacterMethod == null || getTargets == null || byTagsMethod == null || targetsField == null ? "methods not found" :
                !Fingerprints.Matches(byCharacterMethod, Fingerprints.AiHighestPriorityByCharacter) ? "unaudited GetHighestPriorityTarget (" + SemanticFingerprint.Of(byCharacterMethod) + ")" :
                !Fingerprints.Matches(getTargets, Fingerprints.AiGetTargetsByCharacter) ? "unaudited GetTargets (" + SemanticFingerprint.Of(getTargets) + ")" :
                !Fingerprints.Matches(byTagsMethod, Fingerprints.AiHighestPriorityByTags) ? "unaudited TryGetHighestPriorityTarget (" + SemanticFingerprint.Of(byTagsMethod) + ")" :
                !PredicateHasKnownShape(getTargets) ? "unknown GetTargets predicate" :
                PatchSafety.HasForeignPatch(byCharacterMethod) || PatchSafety.HasForeignPatch(getTargets) || PatchSafety.HasForeignPatch(byTagsMethod) ? "other patch on the AI target methods" : null;
            if (problem != null) { Plugin.Log("AI target priority fast path not installed: " + problem); return; }
            Targets = AccessTools.FieldRefAccess<CharacterParams.AIParams, List<CharacterParams.TargetParams>>(targetsField);
            watch = new PatchSafety.Watch(byCharacterMethod, getTargets, byTagsMethod);
            harmony.Patch(byCharacterMethod, prefix: new HarmonyMethod(typeof(AiTargetPriorityFastPath), nameof(BeforeByCharacter)));
            harmony.Patch(byTagsMethod, prefix: new HarmonyMethod(typeof(AiTargetPriorityFastPath), nameof(BeforeByTags)));
            Installed = true;
            Plugin.Log("AI target priority fast path installed: allocation-free target priority lookup in monster AI (same predicate, same MaxBy rule)");
        }

        // p => p.Tag == target.SpeciesName || p.Tag == target.Params.Group || target.Params.HasTag(p.Tag)
        private static bool PredicateHasKnownShape(MethodInfo getTargets)
        {
            var ldftn = PatchProcessor.GetOriginalInstructions(getTargets).FirstOrDefault(i => i.opcode == OpCodes.Ldftn);
            if (!(ldftn?.operand is MethodInfo lambda)) return false;
            var calls = PatchProcessor.GetOriginalInstructions(lambda).Where(i => i.operand is MethodInfo).Select(i => ((MethodInfo)i.operand).Name).ToArray();
            return calls.SequenceEqual(new[] { "get_Tag", "get_SpeciesName", "op_Equality", "get_Tag", "get_Group", "op_Equality", "get_Tag", "HasTag" });
        }

        private static bool Active() => Settings.FastAiTargetPriority && watch != null && !watch.Foreign();

        private static bool BeforeByCharacter(CharacterParams.AIParams __instance, Character target, ref CharacterParams.TargetParams __result)
        {
            if (!Active()) return true;
            byCharacter++;
            List<CharacterParams.TargetParams> list = Targets(__instance);
            CharacterParams.TargetParams best = null;
            float bestKey = 0f;
            Comparer<float> comparer = Comparer<float>.Default;
            foreach (CharacterParams.TargetParams p in list) // List enumerator: same "collection modified" behaviour as Where
            {
                if (!(p.Tag == target.SpeciesName || p.Tag == target.Params.Group || target.Params.HasTag(p.Tag))) continue;
                float key = p.Priority;
                if (best == null || comparer.Compare(key, bestKey) > 0) { best = p; bestKey = key; }
            }
            __result = best;
            if (Settings.VerifyAiTargetPriority && !ReferenceEquals(best, __instance.GetTargets(target).MaxBy(static t => t.Priority))) mismatches++;
            return false;
        }

        private static bool BeforeByTags(CharacterParams.AIParams __instance, IEnumerable<Identifier> tags, ref CharacterParams.TargetParams target, ref bool __result)
        {
            if (!Active() || tags == null || !(tags is HashSet<Identifier> || tags is List<Identifier>)) return true;
            byTags++;
            target = null;
            if (!AnyTag(tags)) { __result = false; return false; }
            float priority = -1;
            foreach (CharacterParams.TargetParams potentialTarget in Targets(__instance))
            {
                if (potentialTarget.Priority > priority && ContainsTag(tags, potentialTarget.Tag))
                {
                    target = potentialTarget;
                    priority = target.Priority;
                }
            }
            __result = target != null;
            if (Settings.VerifyAiTargetPriority && !ReferenceEquals(target, VanillaByTags(__instance, tags))) mismatches++;
            return false;
        }

        // The original body of TryGetHighestPriorityTarget(IEnumerable<Identifier>, out ...), for verification only.
        private static CharacterParams.TargetParams VanillaByTags(CharacterParams.AIParams ai, IEnumerable<Identifier> tags)
        {
            CharacterParams.TargetParams target = null;
            if (tags == null || !tags.Any()) { return null; }
            float priority = -1;
            foreach (var potentialTarget in ai.Targets)
            {
                if (potentialTarget.Priority > priority && tags.Any(t => t == potentialTarget.Tag)) { target = potentialTarget; priority = target.Priority; }
            }
            return target;
        }

        private static bool AnyTag(IEnumerable<Identifier> tags) => tags is HashSet<Identifier> set ? set.Count > 0 : ((List<Identifier>)tags).Count > 0;
        // Same as tags.Any(t => t == tag): a linear scan with the == operator.
        private static bool ContainsTag(IEnumerable<Identifier> tags, Identifier tag)
        {
            if (tags is HashSet<Identifier> set) { foreach (Identifier t in set) if (t == tag) return true; return false; }
            foreach (Identifier t in (List<Identifier>)tags) if (t == tag) return true;
            return false;
        }

        internal static string Report()
        {
            MetricsCsv.Record("ai_target_priority_fast", byCharacter + byTags);
            string text = "AI target priority fast path: installed=" + Installed + "; by_character=" + byCharacter + "; by_tags=" + byTags +
                (Settings.VerifyAiTargetPriority ? "; verify_mismatches=" + mismatches : "");
            byCharacter = byTags = 0;
            return text;
        }
        internal static void Reset() { Installed = false; byCharacter = byTags = 0; }
    }
}
