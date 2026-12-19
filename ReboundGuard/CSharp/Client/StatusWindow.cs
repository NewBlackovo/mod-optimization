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
        private enum View { Hidden, Compact, Full, Switches }
        private static View view = View.Hidden;
        private static GUIFrame frame;
        private static GUIListBox list;
        private static readonly List<GUITextBlock> compactLines = new List<GUITextBlock>();
        private static Point compactOffset, fullOffset;
        private static double lastRefresh;
        private static readonly List<(Kind kind, GUITextBlock block)> reportRows = new List<(Kind, GUITextBlock)>();
        private static Keys hotkey = Keys.F7;

        static partial void InstallWindowImpl(Harmony harmony)
        {
            var target = AccessTools.Method(typeof(DebugConsole), "AddToGUIUpdateList");
            if (target == null) { Plugin.Log("status window hook unavailable; use \"rg text\""); return; }
            if (!Enum.TryParse(Settings.StatusWindowKey ?? "", ignoreCase: true, out hotkey)) hotkey = Keys.F7;
            harmony.Patch(target, postfix: new HarmonyMethod(typeof(StatusReport), nameof(EveryFrame)));
            Plugin.Log("status window installed; hotkey=" + hotkey);
        }

        // Read the existing 10-frame display average only when the status UI refreshes.
        static partial void ReadFrameRate(ref string frames)
        {
            if (GameMain.GameSession == null || GameMain.Instance == null || GameMain.Instance.LoadingScreenOpen ||
                Screen.Selected != GameMain.GameScreen || GameMain.Instance.Paused || !GameMain.WindowActive ||
                GameMain.PerformanceCounter == null) return;
            double fps = GameMain.PerformanceCounter.AverageFramesPerSecond;
            if (fps > 0 && double.IsFinite(fps)) frames = $"游戏近 10 帧均值 {fps:F1} FPS";
        }

        static partial void WindowHotkeyImpl(ref string key) { key = hotkey.ToString(); }

        // "rg": full report on/off.
        static partial void ToggleWindowImpl() => Show(view == View.Full ? View.Hidden : View.Full);
        static partial void CloseWindowImpl() => Show(View.Hidden);

        private static void Show(View next)
        {
            Remember();
            frame = null; list = null; reportRows.Clear(); compactLines.Clear();
            view = next;
            try
            {
                if (next == View.Compact) OpenCompact();
                else if (next == View.Full) OpenFull();
                else if (next == View.Switches) OpenSwitches();
            }
            catch (Exception error)
            {
                frame = null; list = null; reportRows.Clear(); view = View.Hidden;
                Plugin.Log("status window failed: " + error.GetType().Name + ": " + error.Message);
                Print();
            }
        }

        private static void Remember()
        {
            if (frame == null) return;
            if (view == View.Compact) compactOffset = frame.RectTransform.ScreenSpaceOffset;
            else if (view == View.Full || view == View.Switches) fullOffset = frame.RectTransform.ScreenSpaceOffset;
        }

        // Title bar = drag handle with the view buttons on the right.
        private static void TitleBar(GUILayoutGroup layout, float height, string title, GUIFont font)
        {
            var bar = new GUIFrame(new RectTransform(new Vector2(1.0f, height), layout.RectTransform), style: null);
            new GUIDragHandle(new RectTransform(Vector2.One, bar.RectTransform), frame.RectTransform, style: null);
            var row = new GUILayoutGroup(new RectTransform(Vector2.One, bar.RectTransform), isHorizontal: true) { Stretch = true, RelativeSpacing = 0.01f, CanBeFocused = false };
            bool wide = view != View.Compact;
            new GUITextBlock(new RectTransform(new Vector2(wide ? 0.5f : 0.36f, 1.0f), row.RectTransform), title, font: font) { CanBeFocused = false };
            new GUIButton(new RectTransform(new Vector2(wide ? 0.16f : 0.22f, 1.0f), row.RectTransform), "开关 Switches", style: "GUIButtonSmall")
            {
                ToolTip = "每个功能一键开/关，立即生效并保存",
                OnClicked = (button, data) => { Show(view == View.Switches ? View.Full : View.Switches); return true; }
            };
            new GUIButton(new RectTransform(new Vector2(wide ? 0.16f : 0.22f, 1.0f), row.RectTransform),
                view == View.Compact ? "完整 Full" : "精简 Compact", style: "GUIButtonSmall")
            {
                OnClicked = (button, data) => { Show(view == View.Compact ? View.Full : View.Compact); return true; }
            };
            new GUIButton(new RectTransform(new Vector2(wide ? 0.1f : 0.14f, 1.0f), row.RectTransform), "×", style: "GUIButtonSmall")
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
            if (Settings.CaptureProfiler)
            {
                var actions = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.065f), layout.RectTransform), isHorizontal: true)
                    { Stretch = true, RelativeSpacing = 0.012f };
                void ActionButton(string title, params string[] args)
                {
                    new GUIButton(new RectTransform(new Vector2(0.24f, 1f), actions.RectTransform), title, style: "GUIButtonSmall")
                    {
                        OnClicked = (button, data) =>
                        {
                            DebugConsole.NewMessage(CaptureProfiler.Command(args), Color.LightSkyBlue);
                            Refresh();
                            return true;
                        }
                    };
                }
                ActionButton("录制 10s", "capture", "start", "10");
                ActionButton("尖峰 ≥40ms", "capture", "spike", "40");
                ActionButton("标记 Mark", "capture", "mark");
                ActionButton("停止 Stop", "capture", "stop");
            }
            list = new GUIListBox(new RectTransform(new Vector2(1.0f, Settings.CaptureProfiler ? 0.875f : 0.94f), layout.RectTransform));
            Refresh();
        }

        private static GUITextBlock switchMessage;
        private static void OpenSwitches()
        {
            frame = new GUIFrame(new RectTransform(new Vector2(0.52f, 0.78f), GUI.Canvas, Anchor.Center)
            {
                MinSize = new Point(640, 480),
                ScreenSpaceOffset = fullOffset
            });
            var layout = new GUILayoutGroup(new RectTransform(new Vector2(0.95f, 0.94f), frame.RectTransform, Anchor.Center)) { Stretch = true, RelativeSpacing = 0.012f };
            TitleBar(layout, 0.06f, "深渊不卡 · 功能开关（点击立即生效）", GUIStyle.SubHeadingFont);
            switchMessage = new GUITextBlock(new RectTransform(new Vector2(1.0f, 0.05f), layout.RectTransform),
                "勾选=开启。改动立即生效，并保存到 ReboundGuardSettings.txt。标“画质取舍”的是用少量画面细节换帧率的项目（默认关闭，启用会改变视觉效果）。",
                textColor: ColorOf(Kind.Note), font: GUIStyle.SmallFont, wrap: true) { CanBeFocused = false };
            var box = new GUIListBox(new RectTransform(new Vector2(1.0f, 0.89f), layout.RectTransform));
            foreach (var sw in Switches())
            {
                string setting = sw.setting;
                var entry = new GUIFrame(new RectTransform(new Vector2(1.0f, 0.0f), box.Content.RectTransform) { MinSize = new Point(0, GUI.IntScale(52)) }, style: null);
                var tick = new GUITickBox(new RectTransform(new Vector2(1.0f, 0.5f), entry.RectTransform, Anchor.TopLeft),
                    sw.name + (sw.tradeoff ? "（画质取舍）" : "") + (sw.installed ? "" : "  [本次未安装，重启后生效]"), font: GUIStyle.Font)
                { Selected = sw.on, ToolTip = setting };
                tick.TextColor = sw.tradeoff ? new Color(240, 200, 120) : ColorOf(Kind.Text);
                tick.OnSelected = t => { if (switchMessage != null) switchMessage.Text = Toggle(setting, t.Selected); return true; };
                new GUITextBlock(new RectTransform(new Vector2(0.95f, 0.5f), entry.RectTransform, Anchor.BottomRight), sw.hint,
                    textColor: ColorOf(Kind.Note), font: GUIStyle.SmallFont, wrap: false) { CanBeFocused = false, OverflowClip = true };
            }
            var server = ServerSwitches();
            if (server.Count > 0)
            {
                var note = new GUITextBlock(new RectTransform(new Vector2(1.0f, 0.0f), box.Content.RectTransform),
                    "服务器端功能（在服务器控制台输入 rg list 查看，rg set <编号> on/off 开关）：" + string.Join("、", server.ConvertAll(x => x.name)),
                    textColor: ColorOf(Kind.Note), font: GUIStyle.SmallFont, wrap: true) { CanBeFocused = false };
                note.RectTransform.MinSize = new Point(0, (int)Math.Ceiling(note.TextSize.Y) + 8);
            }
            box.RecalculateChildren();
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
            var fullLines = Build();
            bool rebuild = fullLines.Count != reportRows.Count;
            for (int i = 0; !rebuild && i < fullLines.Count; i++) rebuild = fullLines[i].Kind != reportRows[i].kind;
            if (rebuild)
            {
                list.Content.ClearChildren();
                reportRows.Clear();
            }
            bool resize = rebuild;
            for (int i = 0; i < fullLines.Count; i++)
            {
                Line line = fullLines[i];
                if (!rebuild)
                {
                    var existing = reportRows[i].block;
                    if (existing.Text.ToString() == line.Text) continue;
                    existing.Text = line.Text;
                    int height = (int)Math.Ceiling(existing.TextSize.Y) + (line.Kind == Kind.Header ? 14 : 6);
                    if (height == existing.RectTransform.MinSize.Y) continue;
                    existing.RectTransform.MinSize = new Point(0, height);
                    resize = true;
                    continue;
                }
                GUIFont font = line.Kind switch
                {
                    Kind.Title => GUIStyle.LargeFont,
                    Kind.Header => GUIStyle.SubHeadingFont,
                    Kind.Note => GUIStyle.SmallFont,
                    _ => GUIStyle.Font,
                };
                var block = new GUITextBlock(new RectTransform(new Vector2(1.0f, 0.0f), list.Content.RectTransform),
                    line.Text, textColor: ColorOf(line.Kind), font: font, wrap: true) { CanBeFocused = false };
                reportRows.Add((line.Kind, block));
                block.RectTransform.MinSize = new Point(0, (int)Math.Ceiling(block.TextSize.Y) + (line.Kind == Kind.Header ? 14 : 6));
            }
            if (!resize) return;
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
                if (view != View.Switches && Timing.TotalTime - lastRefresh > 1.0) Refresh();
                frame.AddToGUIUpdateList();
            }
            catch (Exception error) { frame = null; list = null; reportRows.Clear(); view = View.Hidden; Plugin.Log("status window closed after error: " + error.GetType().Name); }
        }
    }
}
