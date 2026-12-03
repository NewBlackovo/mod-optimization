using System;
using System.Diagnostics;
using System.Reflection;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace ReboundGuard
{
    internal static class ClientFrameProfiler
    {
        private static FrameHealth health = new FrameHealth();
        private static bool Active => Settings.Diagnostics && Settings.DetailedProfiling &&
            GameMain.NetworkMember != null && GameMain.GameSession != null && ReferenceEquals(Screen.Selected, GameMain.GameScreen) &&
            GameMain.Instance != null && !GameMain.Instance.LoadingScreenOpen && !GameMain.Instance.Paused && GameMain.WindowActive;
        internal static void Install(Harmony harmony)
        {
            health = new FrameHealth();
            if (!Settings.Diagnostics || !Settings.DetailedProfiling) return;
            Add(harmony, AccessTools.DeclaredMethod(typeof(GameMain), "Update", new[] { typeof(GameTime) }), nameof(BeforeUpdate), nameof(AfterUpdate));
            Add(harmony, AccessTools.DeclaredMethod(typeof(GameMain), "Draw", new[] { typeof(GameTime) }), nameof(BeforeDraw), nameof(AfterDraw));
            Add(harmony, AccessTools.DeclaredMethod(typeof(GameScreen), "Draw"), nameof(BeforeGameDraw), nameof(AfterGameDraw));
            // Client rendering/audio entry points for the per-subsystem breakdown (observation only,
            // DetailedProfiling): where a client frame goes in crowded scenes (lights, particles, map,
            // GUI, sound). Missing methods are skipped.
            foreach (var (type, name) in new[]
            {
                (typeof(Barotrauma.Lights.LightManager), "Update"), (typeof(Barotrauma.Lights.LightManager), "RenderLightMap"),
                (typeof(Barotrauma.Lights.LightManager), "UpdateObstructVision"),
                (typeof(Barotrauma.Particles.ParticleManager), "Update"), (typeof(Barotrauma.Particles.ParticleManager), "Draw"),
                (typeof(GameScreen), "DrawMap"), (typeof(GUI), "Draw"),
                (typeof(Submarine), "DrawBack"), (typeof(Submarine), "DrawFront"), (typeof(Submarine), "DrawDamageable"),
                (typeof(Barotrauma.Sounds.SoundManager), "Update"),
                // one level below DrawMap / RenderLightMap (called a few times per frame)
                (typeof(Level), "DrawBack"), (typeof(Level), "DrawFront"),
                (typeof(LevelRenderer), "DrawBackground"), (typeof(LevelRenderer), "DrawForeground"),
                (typeof(Hull), "UpdateVertices"), (typeof(WaterRenderer), "RenderWater"), (typeof(WaterRenderer), "RenderAir"),
                (typeof(Barotrauma.Lights.LightManager), "UpdateHighlights"),
            })
                AddAll(harmony, type, name, -1);
            // Per-entity draws: thousands of calls per frame, so timing them costs frame time itself.
            // Only for a diagnostic run (ProfileClientDraws=true), never for an A/B comparison.
            if (!Settings.ProfileClientDraws) return;
            foreach (var (type, name, parameters) in new[]
            {
                (typeof(Item), "Draw", 6), (typeof(Structure), "Draw", 3), (typeof(Hull), "Draw", 3),
                (typeof(Character), "Draw", 2), (typeof(Limb), "Draw", 4),
                (typeof(Barotrauma.Lights.LightSource), "DrawSprite", 2), (typeof(Barotrauma.Lights.LightSource), "DrawLightVolume", 5),
            })
                AddAll(harmony, type, name, parameters);
        }

        // Declared overloads by name (and parameter count when >= 0); DeclaredMethod would be ambiguous.
        private static void AddAll(Harmony harmony, Type type, string name, int parameters)
        {
            var methods = AccessTools.GetDeclaredMethods(type).FindAll(m => m.Name == name && !m.IsAbstract && !m.IsGenericMethodDefinition &&
                (parameters < 0 || m.GetParameters().Length == parameters));
            if (methods.Count == 0) { Plugin.Log("client subsystem measurement unavailable: " + type.Name + "." + name); return; }
            foreach (MethodInfo method in methods) SubsystemProfiler.Add(harmony, method);
        }
        private static void Add(Harmony harmony, MethodInfo method, string before, string after)
        {
            if (method == null) { Plugin.Log("client frame measurement unavailable: " + before); return; }
            // Observe calls only; a void finalizer preserves original exceptions.
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(ClientFrameProfiler), before),
                finalizer: new HarmonyMethod(typeof(ClientFrameProfiler), after));
            Plugin.Log("client frame measurement installed: " + method.DeclaringType.Name + "." + method.Name);
        }
        private static void BeforeUpdate(out long __state)
        {
            __state = 0;
            if (!Active) { health.Pause(); return; }
            health.BeginUpdate(); __state = Stopwatch.GetTimestamp();
        }
        private static void AfterUpdate(long __state)
        {
            if (__state != 0) health.EndUpdate(Milliseconds(Stopwatch.GetTimestamp() - __state));
        }
        private static void BeforeDraw(out long __state)
        {
            __state = 0;
            if (!Active) { health.Pause(); return; }
            __state = Stopwatch.GetTimestamp();
        }
        private static void AfterDraw(long __state)
        {
            if (__state != 0) health.ObserveDraw(Milliseconds(__state), Milliseconds(Stopwatch.GetTimestamp() - __state));
        }
        private static void BeforeGameDraw(out long __state) { __state = Active ? Stopwatch.GetTimestamp() : 0; }
        private static void AfterGameDraw(long __state)
        {
            if (__state != 0) health.ObserveGameDraw(Milliseconds(Stopwatch.GetTimestamp() - __state));
        }
        private static double Milliseconds(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
        internal static void ObserveSimulationStep() { health.ObserveSimulationStep(); }
        internal static void Report() { if (Settings.DetailedProfiling) Plugin.Log(health.Report()); }
    }

    public partial class Plugin
    {
        static partial void ObserveClientStep() { ClientFrameProfiler.ObserveSimulationStep(); }
        static partial void ReportClientFrames() { ClientFrameProfiler.Report(); Log(LimbWearablesFastPath.Report()); Log(FpsTradeoffs.Report()); Log(RenderAllocationFixes.Report()); }
    }
}
