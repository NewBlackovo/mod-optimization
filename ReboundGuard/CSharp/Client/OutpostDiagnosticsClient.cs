using System;
using System.Diagnostics;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace ReboundGuard
{
    internal static partial class OutpostDiagnostics
    {
        static partial void InstallRole()
        {
            Add(AccessTools.DeclaredMethod(typeof(GameMain), "Update", new[] { typeof(GameTime) }), "client.update", nameof(FinishClientUpdate));
            Add(AccessTools.DeclaredMethod(typeof(GameMain), "Draw", new[] { typeof(GameTime) }), "client.draw", nameof(FinishDraw));
            if (!Settings.OutpostDetailedDiagnostics) return;
            Add(typeof(ChatBox), "Update", "client.chat_ui", typeof(float));
            Add(typeof(GameScreen), "Draw", "client.game_draw", typeof(double),
                typeof(Microsoft.Xna.Framework.Graphics.GraphicsDevice), typeof(Microsoft.Xna.Framework.Graphics.SpriteBatch));
        }

        private static bool ActiveClientFrame => GameMain.GameSession != null &&
            ReferenceEquals(Screen.Selected, GameMain.GameScreen) && GameMain.WindowActive &&
            GameMain.Instance != null && !GameMain.Instance.LoadingScreenOpen && !GameMain.Instance.Paused;

        private static void FinishClientUpdate(System.Reflection.MethodBase __originalMethod, (long timestamp, long bytes) __state, Exception __exception)
        {
            if (ActiveClientFrame) Finish(__originalMethod, __state, __exception);
        }

        private static void FinishDraw((long timestamp, long bytes) __state, Exception __exception)
        {
            if (__state.timestamp == 0 || __exception != null || !ActiveClientFrame)
            {
                lastDraw = 0;
                return;
            }

            long now = Stopwatch.GetTimestamp();
            lock (Gate)
            {
                if (lastDraw != 0) FrameIntervals.Add(Elapsed(lastDraw, __state.timestamp), 0, false);
                lastDraw = __state.timestamp;
                long bytes = Settings.OutpostDetailedDiagnostics ? GC.GetAllocatedBytesForCurrentThread() - __state.bytes : 0;
                FrameDraw.Add(Elapsed(__state.timestamp, now), bytes, false);
            }
        }

        static partial void ObserveRole(Level level, ref string site, ref string mode)
        {
            mode = GameMain.NetworkMember == null ? "singleplayer" :
                GameMain.Client?.IsServerOwner == true ? "network_client_owner" : "network_client";
            var character = Character.Controlled;
            if (character == null) { site = "no_controlled_character"; return; }
            var sub = character.Submarine;
            site = sub == null ? "outside" : sub == level?.StartOutpost ? "start_outpost" :
                sub.Info.IsOutpost ? "other_outpost_or_module" : sub == Submarine.MainSub ? "main_sub" : "other_sub";
        }
    }
}
