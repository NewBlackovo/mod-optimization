using System;
using System.Diagnostics;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace ReboundGuard
{
    internal static partial class CaptureProfiler
    {
        private static long lastFrame;
        private static int lastCollections;
        private static Level lastLevel;

        static partial void InstallClient(Harmony harmony, ref bool available)
        {
            var method = AccessTools.DeclaredMethod(typeof(GameMain), "Draw", new[] { typeof(GameTime) });
            if (method?.GetMethodBody() == null) return;
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(CaptureProfiler), nameof(BeforeDraw)),
                finalizer: new HarmonyMethod(typeof(CaptureProfiler), nameof(EndDraw)));
            var update = AccessTools.DeclaredMethod(typeof(GameMain), "Update", new[] { typeof(GameTime) });
            if (update?.GetMethodBody() != null)
                harmony.Patch(update, prefix: new HarmonyMethod(typeof(CaptureProfiler), nameof(StartUpdate)),
                    finalizer: new HarmonyMethod(typeof(CaptureProfiler), nameof(EndUpdate)));
            available = true;
        }

        static partial void ResetClient()
        {
            lastFrame = 0;
            lastLevel = null;
        }

        private static void StartUpdate(out long __state) =>
            __state = Recording && lastFrame != 0 ? Stopwatch.GetTimestamp() : 0;

        private static void EndUpdate(long __state, Exception __exception)
        {
            if (__state == 0 || __exception != null || !Recording || lastFrame == 0 || __state < lastFrame) return;
            double ms = Stopwatch.GetElapsedTime(__state).TotalMilliseconds;
            ref double total = ref context.Pending.Update;
            total = double.IsNaN(total) ? ms : total + ms;
        }

        private static void EndDraw(long __state, Exception __exception)
        {
            if (__state == 0 || !Recording || lastFrame != __state) return;
            if (__exception != null) { ResetClient(); return; }
            context.Pending.Draw = Stopwatch.GetElapsedTime(__state).TotalMilliseconds;
        }

        private static void BeforeDraw(out long __state)
        {
            __state = 0;
            if (!Recording) return;
            long now = Stopwatch.GetTimestamp();
            if (Expire(now)) return;
            if (GameMain.GameSession == null || !ReferenceEquals(Screen.Selected, GameMain.GameScreen) ||
                GameMain.Instance == null || GameMain.Instance.LoadingScreenOpen ||
                GameMain.Instance.Paused || !GameMain.WindowActive)
            {
                ResetClient();
                return;
            }

            int collections = CollectionCount;
            var level = Level.Loaded;
            long previous = ReferenceEquals(level, lastLevel) ? lastFrame : 0;
            int previousCollections = lastCollections;
            lastLevel = level;
            lastFrame = now;
            lastCollections = collections;
            if (previous != 0)
                Observe(now, Stopwatch.GetElapsedTime(previous, now).TotalMilliseconds, Math.Max(0, collections - previousCollections));
            else context.ResetInterval();
            if (!Recording) return;
            context.BeginWork();
            __state = now;
        }
    }
}
