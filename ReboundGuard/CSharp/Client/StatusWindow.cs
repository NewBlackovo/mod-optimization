using System;
using System.Collections.Generic;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace ReboundGuard
{
    // Standalone in-game status window (client). Independent of the F3 console:
    //   hotkey (Settings.StatusWindowKey, default F7): hidden -> compact HUD -> full report -> hidden
    //   "rg" console command: toggles the full report
    // Both views can be dragged by their title bar and keep their position for the session.
    // It is added to the GUI update list every frame from GameMain.Update (after the console),
    // so it works in menus, the lobby and rounds. It only reads StatusReport/MetricsCsv data.
    internal static partial class StatusReport
    {
        private enum View { Hidden, Compact, Full }
        private static View view = View.Hidden;
        private static GUIFrame frame;
        private static GUIListBox list;
        private static readonly List<GUITextBlock> compactLines = new List<GUITextBlock>();
        private static Point compactOffset, fullOffset;
        private static double lastRefresh;
        private static Keys hotkey = Keys.F7;

        static partial void InstallWindowImpl(Harmony harmony)
        {
            var target = AccessTools.Method(typeof(DebugConsole), "AddToGUIUpdateList");
            if (target == null) { Plugin.Log("status window hook unavailable; use \"rg text\""); return; }
            if (!Enum.TryParse(Settings.StatusWindowKey ?? "", ignoreCase: true, out hotkey)) hotkey = Keys.F7;
            harmony.Patch(target, postfix: new HarmonyMethod(typeof(StatusReport), nameof(EveryFrame)));
            Plugin.Log("status window installed; hotkey=" + hotkey);
        }

        static partial void WindowHotkeyImpl(ref string key) { key = hotkey.ToString(); }

        // "rg": full report on/off.
        static partial void ToggleWindowImpl() => Show(view == View.Full ? View.Hidden : View.Full);
        static partial void CloseWindowImpl() => Show(View.Hidden);

        private static void Show(View next)
        {
            Remember();
            frame = null; list = null; compactLines.Clear();
            view = next;
            try
            {
                if (next == View.Compact) OpenCompact();
                else if (next == View.Full) OpenFull();
            }
            catch (Exception error)
            {
                frame = null; list = null; view = View.Hidden;
                Plugin.Log("status window failed: " + error.GetType().Name + ": " + error.Message);
                Print();
            }
        }

        private static void Remember()
        {
            if (frame == null) return;
            if (view == View.Compact) compactOffset = frame.RectTransform.ScreenSpaceOffset;
            else if (view == View.Full) fullOffset = frame.RectTransform.ScreenSpaceOffset;
        }

        // Title bar = drag handle with the view buttons on the right.
        private static void TitleBar(GUILayoutGroup layout, float height, string title, GUIFont font)
        {
            var bar = new GUIFrame(new RectTransform(new Vector2(1.0f, height), layout.RectTransform), style: null);
            new GUIDragHandle(new RectTransform(Vector2.One, bar.RectTransform), frame.RectTransform, style: null);
            var row = new GUILayoutGroup(new RectTransform(Vector2.One, bar.RectTransform), isHorizontal: true) { Stretch = true, RelativeSpacing = 0.01f, CanBeFocused = false };
            new GUITextBlock(new RectTransform(new Vector2(view == View.Full ? 0.62f : 0.5f, 1.0f), row.RectTransform), title, font: font) { CanBeFocused = false };
            new GUIButton(new RectTransform(new Vector2(view == View.Full ? 0.2f : 0.3f, 1.0f), row.RectTransform),
                view == View.Full ? "精简 Compact" : "完整 Full", style: "GUIButtonSmall")
            {
                OnClicked = (button, data) => { Show(view == View.Full ? View.Compact : View.Full); return true; }
            };
            new GUIButton(new RectTransform(new Vector2(view == View.Full ? 0.16f : 0.18f, 1.0f), row.RectTransform), "×", style: "GUIButtonSmall")
            {
                ToolTip = "关闭 Close (" + hotkey + ")",
                OnClicked = (button, data) => { Show(View.Hidden); return true; }
            };
        }

        private static void OpenCompact()
        {
            frame = new GUIFrame(new RectTransform(new Vector2(0.25f, 0.2f), GUI.Canvas, Anchor.TopRight)
            {
                MinSize = new Point(380, 190),
                AbsoluteOffset = new Point(GUI.IntScale(16), GUI.IntScale(90)),
                ScreenSpaceOffset = compactOffset
            }, color: new Color(8, 20, 34, 225));
            var layout = new GUILayoutGroup(new RectTransform(new Vector2(0.94f, 0.9f), frame.RectTransform, Anchor.Center)) { Stretch = true, RelativeSpacing = 0.02f };
            TitleBar(layout, 0.2f, "深渊不卡 · 状态", GUIStyle.SubHeadingFont);
            for (int i = 0; i < 5; i++)
            {
                compactLines.Add(new GUITextBlock(new RectTransform(new Vector2(1.0f, 0.16f), layout.RectTransform), "", font: GUIStyle.SmallFont)
                { CanBeFocused = false });
            }
            Refresh();
        }

        private static void OpenFull()
        {
            frame = new GUIFrame(new RectTransform(new Vector2(0.52f, 0.78f), GUI.Canvas, Anchor.Center)
            {
                MinSize = new Point(640, 480),
                ScreenSpaceOffset = fullOffset
            });
            var layout = new GUILayoutGroup(new RectTransform(new Vector2(0.95f, 0.94f), frame.RectTransform, Anchor.Center)) { Stretch = true, RelativeSpacing = 0.012f };
            TitleBar(layout, 0.06f, "深渊不卡 Rebound Guard · 运行状态 Status", GUIStyle.SubHeadingFont);
            list = new GUIListBox(new RectTransform(new Vector2(1.0f, 0.94f), layout.RectTransform));
            Refresh();
        }

        private static Color ColorOf(Kind kind) => kind switch
        {
            Kind.Title => new Color(120, 200, 255),
            Kind.Header => new Color(150, 190, 230),
            Kind.Good => new Color(130, 220, 140),
            Kind.Off => new Color(240, 170, 90),
            Kind.Note => new Color(170, 170, 170),
            _ => new Color(225, 225, 225),
        };

        private static void Refresh()
        {
            lastRefresh = Timing.TotalTime;
            if (view == View.Compact)
            {
                List<Line> lines = BuildCompact();
                for (int i = 0; i < compactLines.Count; i++)
                {
                    compactLines[i].Text = i < lines.Count ? lines[i].Text : "";
                    compactLines[i].TextColor = i < lines.Count ? ColorOf(lines[i].Kind) : Color.White;
                }
                return;
            }
            if (list == null) return;
            float scroll = list.BarScroll;
            list.Content.ClearChildren();
            foreach (Line line in Build())
            {
                GUIFont font = line.Kind switch
                {
                    Kind.Title => GUIStyle.LargeFont,
                    Kind.Header => GUIStyle.SubHeadingFont,
                    Kind.Note => GUIStyle.SmallFont,
                    _ => GUIStyle.Font,
                };
                var block = new GUITextBlock(new RectTransform(new Vector2(1.0f, 0.0f), list.Content.RectTransform),
                    line.Text, textColor: ColorOf(line.Kind), font: font, wrap: true) { CanBeFocused = false };
                block.RectTransform.MinSize = new Point(0, (int)Math.Ceiling(block.TextSize.Y) + (line.Kind == Kind.Header ? 14 : 6));
            }
            list.RecalculateChildren();
            list.BarScroll = scroll;
        }

        // Runs once per frame (GameMain.Update -> DebugConsole.AddToGUIUpdateList).
        private static void EveryFrame()
        {
            try
            {
                // Hotkey only when no text box (chat, console, search fields) has the keyboard.
                if (GUI.KeyboardDispatcher.Subscriber == null && PlayerInput.KeyHit(hotkey))
                {
                    Show(view == View.Hidden ? View.Compact : view == View.Compact ? View.Full : View.Hidden);
                }
                if (frame == null) return;
                if (Timing.TotalTime - lastRefresh > 1.0) Refresh();
                frame.AddToGUIUpdateList();
            }
            catch (Exception error) { frame = null; list = null; view = View.Hidden; Plugin.Log("status window closed after error: " + error.GetType().Name); }
        }
    }
}
