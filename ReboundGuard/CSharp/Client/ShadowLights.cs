using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Threading;
using Barotrauma;
using Barotrauma.Lights;
using HarmonyLib;

namespace ReboundGuard
{
    // Only enter at the native light-limit loop, after the priority sort and
    // editor check. Do not change the two sorts, shadow list or quality budget.
    internal static class ShadowLights
    {
        internal static bool Installed;
        private static FeatureGate gate;
        private static readonly HashSet<LightSource> excess = new(ReferenceEqualityComparer.Instance);

        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.CompactShadowLights)) return;
            var render = AccessTools.DeclaredMethod(typeof(LightManager), "RenderLightMap");
            gate = FeatureGate.Prepare("shadow light selection",
                FeatureGate.Audited(render, "SC906EEF2E217A04B4CBB6BF9F04B0C118757EF22CB24C2D826A7A3F8B5B7001A") &&
                typeof(LightSource).GetMethod("Equals", new[] { typeof(object) }).DeclaringType == typeof(object) &&
                !typeof(IEquatable<LightSource>).IsAssignableFrom(typeof(LightSource)), render);
            if (gate == null) return;
            harmony.Patch(render, transpiler: new HarmonyMethod(typeof(ShadowLights), nameof(Rewrite)) { priority = Priority.Last });
            gate.Activate(value => Installed = value);
        }

        private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            int remove = code.FindIndex(op => op.Calls(AccessTools.Method(typeof(List<LightSource>), "Remove")));
            int i = remove - 9;
            if (i < 0 || !(code[i].operand is System.Reflection.FieldInfo field) || field.Name != "VisibleLightLimit" ||
                !code[i+1].IsStloc() || !code[remove-3].LoadsField(AccessTools.Field(typeof(LightManager), "activeShadowCastingLights")))
                return code;
            code.InsertRange(i+1, new[] { new CodeInstruction(OpCodes.Ldarg_0), CodeInstruction.Call(typeof(ShadowLights), nameof(Filter)) });
            return code;
        }

        private static int Filter(int limit, LightManager manager)
        {
            var shadows = manager.activeShadowCastingLights;
            if (!Installed || !Settings.CompactShadowLights || limit < 0 || shadows.Count - limit < 16 ||
                Thread.CurrentThread != GameMain.MainThread || !gate.Allow(true)) return limit;
            return Compact(manager.activeLights, shadows, limit);
        }

        private static int Compact(List<LightSource> active, List<LightSource> shadows, int limit)
        {
            // Removing the first occurrence of each distinct light is exactly
            // List.Remove in the native loop, even for duplicate active entries.
            try
            {
                for (int i = limit; i < shadows.Count; i++)
                    if (!excess.Add(shadows[i])) return limit;
                var span = CollectionsMarshal.AsSpan(active);
                foreach (var light in span)
                    if (light == null || light.GetType() != typeof(LightSource)) return limit;
                int write = 0;
                for (int read = 0; read < span.Length; read++)
                {
                    LightSource light = span[read];
                    if (excess.Count != 0 && excess.Remove(light)) continue;
                    if (read != write) span[write] = light;
                    write++;
                }
                active.RemoveRange(write, active.Count - write);
                return shadows.Count;
            }
            finally { excess.Clear(); }
        }

        internal static void ReleaseRound() => excess.Clear();
        internal static void Reset() { Installed = false; ReleaseRound(); }
    }
}
