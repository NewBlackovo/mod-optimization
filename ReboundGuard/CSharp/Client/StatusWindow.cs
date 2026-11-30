using System;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace ReboundGuard
{
    // In-game status window (client): "rg" in the F3 console toggles it. Refreshes once per
    // second from StatusReport; added to the GUI update list right after the debug console,
    // so it works in menus, the lobby and in rounds.
    internal static partial class StatusReport
    {
        private static GUIFrame frame;
        private static GUIListBox list;
        private static double lastRefresh;

        static partial void InstallWindowImpl(Harmony harmony)
        {
            var target = AccessTools.Method(typeof(DebugConsole), "AddToGUIUpdateList");
            if (target == null) { Plugin.Log("status window hook unavailable; use \"rg text\""); return; }
            harmony.Patch(target, postfix: new HarmonyMethod(typeof(StatusReport), nameof(AfterConsoleGuiList)));
        }

        static partial void ToggleWindowImpl()
        {
            if (frame != null) { CloseWindowImpl(); return; }
            try { Open(); }
            catch (Exception error) { frame = null; list = null; Plugin.Log("status window failed: " + error.GetType().Name + ": " + error.Message); Print(); }
        }

        static partial void CloseWindowImpl() { frame = null; list = null; }

        private static void Open()
        {
            frame = new GUIFrame(new RectTransform(new Vector2(0.52f, 0.78f), GUI.Canvas, Anchor.Center) { MinSize = new Point(640, 480) });
            var layout = new GUILayoutGroup(new RectTransform(new Vector2(0.95f, 0.94f), frame.RectTransform, Anchor.Center)) { Stretch = true, RelativeSpacing = 0.012f };
            var header = new GUILayoutGroup(new RectTransform(new Vector2(1.0f, 0.06f), layout.RectTransform), isHorizontal: true) { Stretch = true };
            new GUITextBlock(new RectTransform(new Vector2(0.78f, 1.0f), header.RectTransform), "深潜稳帧 Rebound Guard · 运行状态 Status", font: GUIStyle.SubHeadingFont);
            new GUIButton(new RectTransform(new Vector2(0.22f, 1.0f), header.RectTransform), "关闭 Close")
            {
                OnClicked = (button, data) => { CloseWindowImpl(); return true; }
            };
            list = new GUIListBox(new RectTransform(new Vector2(1.0f, 0.94f), layout.RectTransform));
            Refresh();
        }

        private static void Refresh()
        {
            lastRefresh = Timing.TotalTime;
            float scroll = list.BarScroll;
            list.Content.ClearChildren();
            foreach (Line line in Build())
            {
                Color color = line.Kind switch
                {
                    Kind.Title => new Color(120, 200, 255),
                    Kind.Header => new Color(150, 190, 230),
                    Kind.Good => new Color(130, 220, 140),
                    Kind.Off => new Color(240, 170, 90),
                    Kind.Note => new Color(170, 170, 170),
                    _ => new Color(225, 225, 225),
                };
                GUIFont font = line.Kind switch
                {
                    Kind.Title => GUIStyle.LargeFont,
                    Kind.Header => GUIStyle.SubHeadingFont,
                    Kind.Note => GUIStyle.SmallFont,
                    _ => GUIStyle.Font,
                };
                var block = new GUITextBlock(new RectTransform(new Vector2(1.0f, 0.0f), list.Content.RectTransform),
                    line.Text, textColor: color, font: font, wrap: true) { CanBeFocused = false };
                block.RectTransform.MinSize = new Point(0, (int)Math.Ceiling(block.TextSize.Y) + (line.Kind == Kind.Header ? 14 : 6));
            }
            list.RecalculateChildren();
            list.BarScroll = scroll;
        }

        private static void AfterConsoleGuiList()
        {
            if (frame == null) return;
            try
            {
                if (Timing.TotalTime - lastRefresh > 1.0) Refresh();
                frame.AddToGUIUpdateList();
            }
            catch (Exception error) { CloseWindowImpl(); Plugin.Log("status window closed after error: " + error.GetType().Name); }
        }
    }
}
