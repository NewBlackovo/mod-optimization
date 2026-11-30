using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

namespace ReboundGuard
{
    // Hoist the native Apply event-type rejection ahead of target gathering (nearby search
    // and the per-tick target list rebuild) for effects Update can never apply.
    // Only this Update call site changes. Insertion/removal and custom subclasses
    // still call the original predicate and Apply implementations.
    public static class ContainerEffectFastPath
    {
        private static MethodInfo update, predicate, apply;
        private static MethodBase[] protectedMethods;
        private static bool installed;
        [ThreadStatic] private static bool safeInSimulation;
        [ThreadStatic] private static bool safetyChecked, safetyAllowed;
        private static long safetyChecks;
        private static long skipped;
        private static string reason = "not installed";

        internal static void Install(Harmony harmony)
        {
            Bind();
            if (!SupportedCodeMatches()) { reason = "unrecognized code; original behavior"; Plugin.Log("container no-op nearby-search guard not installed: unaudited ItemContainer/StatusEffect code (" + GameVersions.Role + " " + GameVersions.Current + ")"); return; }
            harmony.Patch(update, transpiler: new HarmonyMethod(typeof(ContainerEffectFastPath), nameof(Transpiler)));
            harmony.Patch(AccessTools.Method(typeof(GameScreen), "Update", new[] { typeof(double) }),
                prefix: new HarmonyMethod(typeof(ContainerEffectFastPath), nameof(BeginSimulation)),
                finalizer: new HarmonyMethod(typeof(ContainerEffectFastPath), nameof(EndSimulation)));
            installed = true;
            Plugin.Log("container no-op nearby-search guard installed");
        }

        private static void Bind()
        {
            if (update != null) return;
            update = AccessTools.Method(typeof(ItemContainer), "Update");
            predicate = AccessTools.Method(typeof(ItemContainer), "ShouldApplyEffects");
            apply = typeof(StatusEffect).GetMethods().Single(m => m.Name == "Apply" && m.GetParameters().Length == 5 &&
                m.GetParameters()[3].ParameterType == typeof(IReadOnlyList<ISerializableEntity>));
            var methods = new List<MethodBase> { update, predicate, apply,
                AccessTools.Method(typeof(StatusEffect), "AddNearbyTargets"),
                AccessTools.Method(typeof(StatusEffect), "HasTargetType"),
                AccessTools.PropertyGetter(typeof(StatusEffect), "Range"),
                AccessTools.PropertyGetter(typeof(ItemContainer.ActiveContainedItem), "StatusEffect") };
            methods.AddRange(typeof(StatusEffect).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(m => m.Name == "IsValidTarget"));
            protectedMethods = methods.ToArray();
        }

        internal static bool SupportedCodeMatches()
        {
            Bind();
            // 1.15 changes reviewed: Update still calls ShouldApplyEffects once and then
            // Apply(OnActive/OnContaining/OnWearing); Apply still returns first when
            // Type != type. New Hull targets and status-effect overrides keep that order.
            return EffectType != null &&
                Fingerprints.Matches(update, Fingerprints.ContainerUpdate) &&
                Fingerprints.Matches(predicate, Fingerprints.ContainerPredicate) &&
                Fingerprints.Matches(apply, Fingerprints.EffectApply);
        }

        // 1.13 exposes the readonly field "type"; 1.15 replaced it with the "Type"
        // property (overrides inherit it from the overridden effect). Read whichever
        // exists so the same source compiles and runs on both builds.
        private static readonly Func<StatusEffect, ActionType> EffectType = CreateTypeReader();
        private static Func<StatusEffect, ActionType> CreateTypeReader()
        {
            MethodInfo getter = AccessTools.PropertyGetter(typeof(StatusEffect), "Type");
            if (getter != null && getter.ReturnType == typeof(ActionType))
                return (Func<StatusEffect, ActionType>)getter.CreateDelegate(typeof(Func<StatusEffect, ActionType>));
            FieldInfo field = AccessTools.Field(typeof(StatusEffect), "type");
            if (field == null || field.FieldType != typeof(ActionType)) return null;
            var method = new System.Reflection.Emit.DynamicMethod("RG_ReadEffectType", typeof(ActionType), new[] { typeof(StatusEffect) }, typeof(ContainerEffectFastPath).Module, true);
            var il = method.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, field); il.Emit(OpCodes.Ret);
            return (Func<StatusEffect, ActionType>)method.CreateDelegate(typeof(Func<StatusEffect, ActionType>));
        }

        // Check once per synchronous simulation step, not once per contained item.
        // Calls from outside that scope never use the shortcut.
        internal static void BeginSimulation()
        {
            safeInSimulation = installed && Settings.SkipIrrelevantContainerSearches;
            safetyChecked = safetyAllowed = false;
            reason = safeInSimulation ? "installed; safety checked on demand" : "disabled";
        }
        private static bool EnsureSafety()
        {
            if (!safeInSimulation) return false;
            if (safetyChecked) return safetyAllowed;
            safetyChecked = true; safetyChecks++;
            foreach (MethodBase method in protectedMethods)
            {
                if (PatchSafety.HasForeignPatch(method))
                { reason = "original fallback: other patch on " + method.DeclaringType.Name + "." + method.Name; return false; }
            }
            safetyAllowed = true;
            reason = "eligible";
            return true;
        }
        internal static void EndSimulation() { safeInSimulation = false; }

        internal static bool IsIrrelevantNearbyEffect(StatusEffect effect)
        {
            if (effect == null || effect.GetType() != typeof(StatusEffect)) return false;
            ActionType type = EffectType(effect);
            return type != ActionType.OnActive && type != ActionType.OnContaining && type != ActionType.OnWearing &&
                effect.Range > 0f && (effect.HasTargetType(StatusEffect.TargetType.NearbyItems) ||
                effect.HasTargetType(StatusEffect.TargetType.NearbyCharacters));
        }

        // ItemContainer.Update only ever calls Apply(OnActive), Apply(OnContaining) and
        // Apply(OnWearing) after the predicate, and Apply returns before touching anything when
        // Type differs. For any other effect type (OnUse, OnBroken, OnInserted, ...) the
        // predicate's work - rebuilding the target list (item + contained property objects,
        // hull, owner) and the optional nearby search - is discarded every tick. Skipping it is
        // equivalent only while nobody else patches the predicate, Apply or Update (checked
        // once per step) and for the exact StatusEffect type (subclasses may override Apply).
        internal static bool IsIrrelevantDuringUpdate(StatusEffect effect)
        {
            if (effect == null || effect.GetType() != typeof(StatusEffect)) return false;
            ActionType type = EffectType(effect);
            return type != ActionType.OnActive && type != ActionType.OnContaining && type != ActionType.OnWearing;
        }

        private static long checkedEffects, skippedTargetBuilds;
        private static bool ShouldApplyDuringUpdate(ItemContainer container, ItemContainer.ActiveContainedItem active)
        {
            checkedEffects++;
            if (safeInSimulation && Settings.SkipIrrelevantContainerSearches && IsIrrelevantDuringUpdate(active.StatusEffect) && EnsureSafety())
            {
                if (IsIrrelevantNearbyEffect(active.StatusEffect)) skipped++; else skippedTargetBuilds++;
                return false;
            }
            return container.ShouldApplyEffects(active);
        }

        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            Bind();
            var code = instructions.ToList();
            if (code.Count(i => i.Calls(predicate)) != 1)
                throw new InvalidOperationException("Unknown container Update call site");
            foreach (var instruction in code)
            {
                if (!instruction.Calls(predicate)) continue;
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(ContainerEffectFastPath), nameof(ShouldApplyDuringUpdate));
            }
            return code;
        }
        internal static string Report()
        {
            MetricsCsv.Record("container_searches_skipped", skipped);
            MetricsCsv.Record("container_target_builds_skipped", skippedTargetBuilds);
            MetricsCsv.Record("container_effect_checks", checkedEffects);
            string report = "container search: " + reason + "; irrelevant_searches_skipped=" + skipped + "; target_builds_skipped=" + skippedTargetBuilds +
                "; effect_checks=" + checkedEffects + "; safety_checks=" + safetyChecks;
            skipped = safetyChecks = skippedTargetBuilds = checkedEffects = 0;
            return report;
        }
        internal static void Reset() { installed = safeInSimulation = safetyChecked = safetyAllowed = false; skipped = safetyChecks = skippedTargetBuilds = checkedEffects = 0; reason = "not installed"; }
    }
}
