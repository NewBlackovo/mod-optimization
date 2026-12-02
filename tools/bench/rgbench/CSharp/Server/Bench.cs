// TEST-ONLY helper for client A/B runs on a Windows PC. Never shipped with Rebound Guard.
// The Windows dedicated server ignores redirected stdin, so a script cannot type console
// commands. This plugin (server side only) polls <game dir>/rgbench_commands.txt once per
// second: if it exists, every line is executed as a server console command and the file is
// deleted ("rgbench protect" makes player characters invulnerable). It also writes <game dir>/rgbench_status.txt (round state, players, characters) so
// the script can wait for "joined" / "round running" without parsing logs. Nothing else.
using System;
using System.IO;
using System.Linq;
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;

namespace RGBench
{
    public class BenchPlugin : IAssemblyPlugin
    {
        private Harmony harmony;
        private static double nextPoll;
        private static string dir;

        public void Initialize()
        {
            dir = Directory.GetCurrentDirectory();
            harmony = new Harmony("rgbench.testonly");
            harmony.Patch(AccessTools.Method(typeof(GameServer), "Update", new[] { typeof(float) }),
                postfix: new HarmonyMethod(typeof(BenchPlugin), nameof(Poll)));
            DebugConsole.NewMessage("[RGBench] command file helper loaded: " + Path.Combine(dir, "rgbench_commands.txt"));
        }
        public void OnLoadCompleted() { }
        public void PreInitPatching() { }
        public void Dispose() { harmony?.UnpatchSelf(); }

        public static void Poll()
        {
            if (Timing.TotalTime < nextPoll) return;
            nextPoll = Timing.TotalTime + 1.0;
            try
            {
                string commands = Path.Combine(dir, "rgbench_commands.txt");
                if (File.Exists(commands))
                {
                    string[] lines = File.ReadAllLines(commands);
                    File.Delete(commands);
                    DebugConsole.CheatsEnabled = true; // "spawn" needs cheats on a dedicated server
                    foreach (string line in lines.Select(l => l.Trim()).Where(l => l.Length > 0))
                    {
                        DebugConsole.NewMessage("[RGBench] > " + line);
                        // "rgbench protect": every player's character becomes invulnerable, so the
                        // measured client keeps its own view instead of dying and spectating.
                        if (line == "rgbench protect")
                        {
                            foreach (var c in GameMain.Server?.ConnectedClients ?? new System.Collections.Generic.List<Client>())
                                if (c.Character != null) c.Character.GodMode = true;
                            continue;
                        }
                        DebugConsole.ExecuteCommand(line);
                    }
                }
                var server = GameMain.Server;
                string status =
                    "time_utc=" + DateTime.UtcNow.ToString("o") + Environment.NewLine +
                    "round_running=" + (server?.GameStarted ?? false) + Environment.NewLine +
                    "players=" + (server?.ConnectedClients.Count ?? 0) + Environment.NewLine +
                    "players_ingame=" + (server?.ConnectedClients.Count(c => c.InGame) ?? 0) + Environment.NewLine +
                    "characters=" + Character.CharacterList.Count + Environment.NewLine +
                    "monsters=" + Character.CharacterList.Count(c => !c.IsHuman && !c.IsDead) + Environment.NewLine;
                File.WriteAllText(Path.Combine(dir, "rgbench_status.txt"), status);
            }
            catch (Exception e) { DebugConsole.NewMessage("[RGBench] error: " + e.Message); }
        }
    }
}
