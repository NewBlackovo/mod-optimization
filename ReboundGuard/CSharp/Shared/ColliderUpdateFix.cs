using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Barotrauma;
using HarmonyLib;

namespace ReboundGuard
{
    // 1.15 GameScreen.Update:
    //   foreach (PhysicsBody body in PhysicsBody.ActiveBodyList) { body.Update(); }
    //   foreach (var character in Character.CharacterList)
    //       if (character.AnimController.Collider is { Enabled: false } or { BodyType: not BodyType.Static })
    //           character.AnimController.Collider.Update();
    // An enabled, non-static collider is in ActiveBodyList AND matches the second pattern,
    // so it runs PhysicsBody.Update twice per tick: drawOffset is multiplied by the 0.8-0.95
    // smoothing factor twice (NetConfig.InterpolateSimPositionError), roughly halving the
    // visible smoothing of network corrections, and the rotation-suppression counter
    // advances twice. 1.13 updated each body once.
    //
    // Exact de-duplication: bodies the first loop actually updated are marked; the second
    // loop skips a marked collider and still updates every other one (disabled or not in
    // the active list), exactly as vanilla does. No list-membership assumption is made.
    internal static class ColliderUpdateFix
    {
        private static readonly HashSet<PhysicsBody> UpdatedThisStep = new HashSet<PhysicsBody>(ReferenceEqualityComparer.Instance);
        private static bool installed;
        private static long skipped, updated;

        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.FixDoubleColliderUpdate) || !GameVersions.IsPluginEra(GameVersions.Current)) return;
            MethodInfo target = AccessTools.Method(typeof(GameScreen), "Update", new[] { typeof(double) });
            Plugin.TryInstall("collider double-update fix", () =>
            {
                harmony.Patch(target, prefix: new HarmonyMethod(typeof(ColliderUpdateFix), nameof(BeginStep)),
                    transpiler: new HarmonyMethod(typeof(ColliderUpdateFix), nameof(Transpiler)));
                installed = true;
                Plugin.Log("collider double-update fix installed: enabled character colliders update once per tick");
            });
        }

        internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            MethodInfo update = AccessTools.Method(typeof(PhysicsBody), "Update", Type.EmptyTypes);
            MethodInfo collider = AccessTools.PropertyGetter(typeof(Ragdoll), "Collider");
            int[] calls = Enumerable.Range(0, code.Count).Where(i => code[i].Calls(update)).ToArray();
            // Shape: exactly two PhysicsBody.Update calls; the second is on Ragdoll.Collider
            // (AnimController.Collider), the first is not.
            if (calls.Length != 2 || calls[0] < 1 || code[calls[0] - 1].Calls(collider) || !code[calls[1] - 1].Calls(collider))
                throw new InvalidOperationException("Unknown GameScreen.Update body/collider loops: " + calls.Length + " PhysicsBody.Update calls");
            Replace(code[calls[0]], nameof(UpdateAndMark));
            Replace(code[calls[1]], nameof(UpdateUnlessMarked));
            return code;
        }

        private static void Replace(CodeInstruction instruction, string method)
        {
            // Same stack shape: the instance argument becomes the static parameter.
            // Labels and exception blocks stay on the instruction.
            instruction.opcode = OpCodes.Call;
            instruction.operand = AccessTools.Method(typeof(ColliderUpdateFix), method);
        }

        private static void BeginStep() { UpdatedThisStep.Clear(); }

        private static void UpdateAndMark(PhysicsBody body)
        {
            body.Update();
            if (!Settings.FixDoubleColliderUpdate) return;
            // Only character colliders can be visited again by the second loop.
            if (body.UserData is Character) UpdatedThisStep.Add(body);
        }

        private static void UpdateUnlessMarked(PhysicsBody body)
        {
            if (body != null && UpdatedThisStep.Remove(body) && Settings.FixDoubleColliderUpdate) { skipped++; return; }
            body.Update(); // null still throws the native NullReferenceException
            updated++;
        }

        internal static string Report()
        {
            MetricsCsv.Record("collider_duplicate_updates_skipped", skipped);
            string text = "collider update fix: installed=" + installed + "; duplicate_updates_skipped=" + skipped + "; second_loop_updates=" + updated;
            skipped = updated = 0;
            return text;
        }
        internal static void ReleaseRound()
        {
            UpdatedThisStep.Clear();
            if (UpdatedThisStep.EnsureCapacity(0) > RoundRetention.MaxSlots) UpdatedThisStep.TrimExcess();
        }
        internal static void Reset() { installed = false; skipped = updated = 0; ReleaseRound(); }
    }
}
