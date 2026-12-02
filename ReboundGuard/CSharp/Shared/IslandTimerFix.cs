using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using FarseerPhysics.Dynamics;
using HarmonyLib;

namespace ReboundGuard
{
    // Farseer's Island.Solve brackets joint work with a diagnostics Stopwatch (Settings.EnableDiagnostics
    // is a compile-time const true): Start/Stop around InitVelocityConstraints, around every joint's
    // SolveVelocityConstraints in every velocity iteration, and around the position iterations. On a
    // ragdoll-heavy round that is ~10^5-10^6 clock reads per second. Measured with perf (60 monsters):
    // Stopwatch.Start/Stop = 1.6% of the main thread, 98.6% of it from Island.Solve.
    //
    // The only output is Island.JointUpdateTime. Nothing reads it: not the game (server or client,
    // the debug overlay shows World.*Time only), not LuaCs (checked the shipped assemblies for any
    // reference to the member). With the calls removed the stopwatch stays at zero, so
    // JointUpdateTime reads 0; the physics arithmetic and order are untouched.
    // Shape-validated: exactly three `ldarg.0; ldfld _watch; callvirt Start` and three `... Stop`
    // sites, else not installed; any other patch on Island.Solve -> not installed.
    public static class IslandTimerFix
    {
        internal static bool Installed;
        private static FieldInfo watchField;
        private static readonly MethodInfo StartMethod = typeof(System.Diagnostics.Stopwatch).GetMethod("Start", Type.EmptyTypes);
        private static readonly MethodInfo StopMethod = typeof(System.Diagnostics.Stopwatch).GetMethod("Stop", Type.EmptyTypes);

        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.SkipUnreadPhysicsTimers) || !GameVersions.AllowsShapeValidatedPatches(GameVersions.Current)) return;
            MethodInfo solve = AccessTools.Method(typeof(Island), "Solve");
            watchField = AccessTools.Field(typeof(Island), "_watch");
            string problem = solve == null ? "Island.Solve not found" : watchField == null || watchField.FieldType != typeof(System.Diagnostics.Stopwatch) ? "Island._watch not found" :
                PatchSafety.HasForeignPatch(solve) ? "other patch on Island.Solve" : null;
            if (problem != null) { Plugin.Log("physics joint timer skip not installed: " + problem); return; }
            harmony.Patch(solve, transpiler: new HarmonyMethod(typeof(IslandTimerFix), nameof(Transpiler)));
            Installed = true;
            Plugin.Log("physics joint timer skip installed: unread Island.JointUpdateTime stopwatch calls removed; physics unchanged");
        }

        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            int starts = 0, stops = 0;
            for (int i = 2; i < code.Count; i++)
            {
                if (!(code[i].operand is MethodInfo m) || (m != StartMethod && m != StopMethod)) continue;
                if (!code[i - 1].LoadsField(watchField) || !code[i - 2].IsLdarg(0)) continue;
                if (m == StartMethod) starts++; else stops++;
                // ldarg.0; ldfld _watch; callvirt Start/Stop -> ldarg.0; ldfld _watch; call TimerStart/TimerStop
                // (labels and exception blocks stay where they were; the helper calls the original unless skipping is on)
                code[i].opcode = OpCodes.Call; code[i].operand = AccessTools.Method(typeof(IslandTimerFix), m == StartMethod ? nameof(TimerStart) : nameof(TimerStop));
            }
            if (starts != 3 || stops != 3) throw new InvalidOperationException("Unknown Island.Solve IL (stopwatch starts " + starts + ", stops " + stops + ")");
            return code;
        }

        // Live switch: the stopwatch is only started/stopped when skipping is turned off.
        public static void TimerStart(System.Diagnostics.Stopwatch watch) { if (!Settings.SkipUnreadPhysicsTimers) watch.Start(); }
        public static void TimerStop(System.Diagnostics.Stopwatch watch) { if (!Settings.SkipUnreadPhysicsTimers) watch.Stop(); }

        internal static string Report() => "physics joint timer skip: installed=" + Installed;
        internal static void Reset() { Installed = false; }
    }
}
