using System;
using Barotrauma;
using HarmonyLib;

namespace ReboundGuard
{
    // Empty immutable condition lists are common on cosmetic sprites. Preserve
    // all nonempty checks in the original, including short circuit and callbacks.
    internal static class WearableConditions
    {
        private const string Audited = "S5EA5B50CC0A707CA53C1E2044F7ED6E4BF3C336A6E15A261F012BE774D61FEF2";
        internal static bool Installed;
        private static long empty, conflicts;
        private static PatchSafety.Watch guard;
        internal static void Install(Harmony harmony)
        {
            if (!Settings.LabWearableConditions) return;
            var update = AccessTools.Method(typeof(WearableSprite), "UpdateIsActive", Type.EmptyTypes);
            var checks = new PatchSafety.Watch(update,
                AccessTools.PropertyGetter(typeof(WearableSprite), "IsActiveConditionals"),
                AccessTools.PropertyGetter(typeof(WearableSprite), "WearableComponent"),
                AccessTools.PropertyGetter(typeof(Barotrauma.Items.Components.ItemComponent), "Item"));
            if ((GameVersions.Current != new Version(1,15,38,1) && GameVersions.Current != new Version(1,15,40,0)) || update == null ||
                SemanticFingerprint.Of(update) != Audited || checks.Foreign())
            {
                Plugin.Log("wearable conditions: native fallback (version, fingerprint or patch)");
                return;
            }
            harmony.Patch(update, prefix: new HarmonyMethod(typeof(WearableConditions), nameof(Before)));
            guard = checks;
            Installed = true;
            Plugin.Log("wearable conditions: empty-list fast path installed");
        }

        internal static bool Before(WearableSprite __instance)
        {
            if (!Settings.LabWearableConditions || guard == null) return true;
            if (guard.Foreign()) { conflicts++; return true; }
            if (__instance.IsActiveConditionals?.Count != 0 ||
                __instance.WearableComponent?.Item == null) return true;
            __instance.IsActive = true;
            empty++;
            return false;
        }
        internal static string Report()
        {
            string text = "wearable conditions: installed=" + Installed + "; empty=" + empty + "; conflict_fallbacks=" + conflicts;
            empty = conflicts = 0;
            return text;
        }
        internal static void Reset() { Installed = false; guard = null; empty = conflicts = 0; }
    }
}
