// TEST-ONLY: campaign load measurements for Rebound Guard research. Never shipped.
//   rgstress items N      spawn N items (in metal crates of 12) into the main submarine
//   rgstress cycle        outpost: leave to a connected location with an outpost;
//                         connection level: teleport + dock at the end outpost, then transition
//   rgstress forceplayers on|off   treat "a living in-game client exists" as true during the
//                         level transition (a server without clients otherwise reloads the
//                         same save instead of progressing). Default on.
// Phase timers print "[RGTime] t=<s since start> <indent><Type.Method> <ms>" for load steps.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace RGStress
{
    public static class LoadProbe
    {
        internal static bool ForcePlayers = true;
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        [ThreadStatic] private static int depth;
        private static readonly Dictionary<MethodBase, (int count, double ms)> aggregate = new Dictionary<MethodBase, (int, double)>();
        private static readonly HashSet<MethodBase> aggregated = new HashSet<MethodBase>();
        private static int pendingTransitionFrames = -1;
        private static readonly Random Rng = new Random(77);

        // (type, method) pairs timed and logged per call; ".ctor" = constructors.
        private static readonly (Type, string)[] Phases =
        {
            (typeof(GameServer), "TryStartGame"), (typeof(GameServer), "EndGame"),
            (typeof(CampaignMode), "LoadNewLevel"), (typeof(MultiPlayerCampaign), "LoadCampaign"),
            (typeof(MultiPlayerCampaign), "SavePlayers"), (typeof(CampaignMode), "End"),
            (typeof(GameSession), "StartRound"), (typeof(GameSession), "EndRound"), (typeof(GameSession), "InitializeLevel"),
            (typeof(Submarine), "Unload"), (typeof(Submarine), ".ctor"), (typeof(Level), "Generate"),
            (typeof(OutpostGenerator), "Generate"), (typeof(MapEntity), "MapLoaded"),
            (typeof(SaveUtil), "SaveGame"), (typeof(SaveUtil), "LoadGame"), (typeof(SaveUtil), "CompressDirectory"),
            (typeof(SaveUtil), "DecompressToDirectory"), (typeof(Map), "MoveToNextLocation"), (typeof(Map), "ProgressWorld"),
            (typeof(AfflictionPrefab), "LoadAllEffectsAndTreatmentSuitabilities"), (typeof(GameMode), "Start"),
            (typeof(CampaignMode), "Start"), (typeof(MultiPlayerCampaign), "Start"),
            (typeof(Level), "SpawnCorpses"), (typeof(Level), "SpawnNPCs"), (typeof(AutoItemPlacer), "SpawnItems"),
            (typeof(Entity), "RemoveAll"), (typeof(Submarine), "SaveToXElement"), (typeof(SubmarineInfo), ".ctor"),
        };
        // Frequent calls: counted and summed, printed when the outermost timed phase ends.
        private static readonly (Type, string)[] Aggregates =
        {
            (typeof(Item), "Load"), (typeof(Structure), "Load"), (typeof(Hull), "Load"), (typeof(Item), "Save"),
            (typeof(Character), "Create"), (typeof(Item), "Remove"),
        };

        internal static void Install(Harmony harmony)
        {
            var prefix = new HarmonyMethod(typeof(LoadProbe), nameof(Before));
            var postfix = new HarmonyMethod(typeof(LoadProbe), nameof(After));
            int patched = 0;
            foreach (var (type, name, agg) in Phases.Select(p => (p.Item1, p.Item2, false)).Concat(Aggregates.Select(p => (p.Item1, p.Item2, true))))
            {
                IEnumerable<MethodBase> targets = name == ".ctor"
                    ? type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    : type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                        .Where(m => m.Name == name && !m.IsAbstract && !m.ContainsGenericParameters);
                foreach (MethodBase target in targets)
                {
                    try { harmony.Patch(target, prefix: prefix, postfix: postfix); patched++; if (agg) aggregated.Add(target); }
                    catch (Exception e) { DebugConsole.NewMessage($"[RGTime] could not patch {type.Name}.{name}: {e.GetType().Name}"); }
                }
            }
            // Force "a living in-game client exists" inside MultiPlayerCampaign.DoLevelTransition.
            MethodInfo transition = AccessTools.Method(typeof(MultiPlayerCampaign), "DoLevelTransition");
            Type machine = transition?.GetCustomAttribute<IteratorStateMachineAttribute>()?.StateMachineType;
            if (machine != null)
                harmony.Patch(AccessTools.Method(machine, "MoveNext"), transpiler: new HarmonyMethod(typeof(LoadProbe), nameof(TransitionTranspiler)));
            harmony.Patch(AccessTools.Method(typeof(CampaignMode), "GetLeavingSub"), postfix: new HarmonyMethod(typeof(LoadProbe), nameof(AfterLeavingSub)));
            harmony.Patch(AccessTools.Method(typeof(GameServer), "Log"), prefix: new HarmonyMethod(typeof(LoadProbe), nameof(OnServerLog)));
            DebugConsole.NewMessage($"[RGTime] load probe installed: {patched} methods timed; transition patch={(machine != null)}");
        }

        // Stopwatch is CLOCK_MONOTONIC on Linux; "perf record -k mono" uses the same clock.
        private static string Mono() => (Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency).ToString("F3", System.Globalization.CultureInfo.InvariantCulture);
        private static string Name(MethodBase m) => m.DeclaringType.Name + "." + (m.IsConstructor ? "ctor" : m.Name) + "/" + m.GetParameters().Length;

        public static void Before(MethodBase __originalMethod, out long __state)
        {
            __state = Stopwatch.GetTimestamp();
            if (!aggregated.Contains(__originalMethod)) depth++;
        }

        public static void After(MethodBase __originalMethod, long __state)
        {
            double ms = (Stopwatch.GetTimestamp() - __state) * 1000.0 / Stopwatch.Frequency;
            if (aggregated.Contains(__originalMethod))
            {
                aggregate.TryGetValue(__originalMethod, out var a);
                aggregate[__originalMethod] = (a.count + 1, a.ms + ms);
                return;
            }
            depth--;
            if (ms >= 1.0 || depth == 0)
                Console.WriteLine($"[RGTime] t={Clock.Elapsed.TotalSeconds:F3} {new string(' ', Math.Max(0, depth) * 2)}{Name(__originalMethod)} {ms:F1} ms");
            if (depth == 0 && aggregate.Count > 0)
            {
                foreach (var pair in aggregate.OrderByDescending(p => p.Value.ms))
                    Console.WriteLine($"[RGTime]   (sum) {Name(pair.Key)} x{pair.Value.count} {pair.Value.ms:F1} ms");
                aggregate.Clear();
            }
        }

        private static void OnServerLog(string line)
        {
            if (line != null && (line.StartsWith("Round started") || line.StartsWith("Ending the round") || line.StartsWith("Starting a new round")))
                Console.WriteLine($"[RGTime] t={Clock.Elapsed.TotalSeconds:F3} mono={Mono()} MARK {line.Trim()} items={Item.ItemList.Count} characters={Character.CharacterList.Count}");
        }

        public static IEnumerable<CodeInstruction> TransitionTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (var instruction in instructions)
            {
                yield return instruction;
                if (instruction.operand is MethodInfo m && m.Name == "Any" && m.DeclaringType == typeof(Enumerable) &&
                    m.IsGenericMethod && m.GetGenericArguments()[0] == typeof(Client))
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(LoadProbe), nameof(ForceAny)));
            }
        }
        public static bool ForceAny(bool any) => any || ForcePlayers;
        // No players aboard on a test server: let the main sub leave when it is at an exit.
        public static void AfterLeavingSub(ref Submarine __result)
        {
            if (__result == null && ForcePlayers && Submarine.MainSub is Submarine main && (main.AtEndExit || main.AtStartExit)) __result = main;
        }

        internal static void Mark(string name) =>
            Console.WriteLine($"[RGTime] t={Clock.Elapsed.TotalSeconds:F3} mono={Mono()} MARK user:{name} items={Item.ItemList.Count} characters={Character.CharacterList.Count}");

        internal static void Items(int count)
        {
            var sub = Submarine.MainSub;
            if (sub == null || Entity.Spawner == null) return;
            var crate = ItemPrefab.Find(null, "metalcrate".ToIdentifier());
            string[] ids = { "smgmagazine", "riflebullet", "antibleeding1", "antidama1", "oxygentank", "weldingfueltank",
                "fpgacircuit", "copper", "steel", "titaniumaluminiumalloy", "battery", "wire", "screwdriver", "wrench", "plastic", "lead",
                "harpoongun", "spear", "flare", "scrap", "fuelrod", "divingmask" };
            var prefabs = ids.Select(i => ItemPrefab.Find(null, i.ToIdentifier())).Where(p => p != null).ToList();
            var hulls = Hull.HullList.Where(h => h.Submarine == sub && h.Rect.Width > 80 && h.Rect.Height > 80).ToList();
            if (crate == null || prefabs.Count == 0 || hulls.Count == 0) { DebugConsole.NewMessage("[RGStress] items: missing prefabs or hulls"); return; }
            int crates = (count + 11) / 12;
            for (int c = 0; c < crates; c++)
            {
                Hull hull = hulls[c % hulls.Count];
                Vector2 pos = new Vector2(hull.WorldRect.X + hull.WorldRect.Width * (0.2f + 0.6f * (float)Rng.NextDouble()), hull.WorldRect.Y - hull.WorldRect.Height + 60);
                int inCrate = Math.Min(12, count - c * 12);
                Entity.Spawner.AddItemToSpawnQueue(crate, pos, onSpawned: box =>
                {
                    var inventory = box.GetComponent<ItemContainer>()?.Inventory;
                    if (inventory == null) return;
                    for (int i = 0; i < inCrate; i++) Entity.Spawner.AddItemToSpawnQueue(prefabs[Rng.Next(prefabs.Count)], inventory);
                });
            }
            DebugConsole.NewMessage($"[RGStress] items: queued {crates} crates with {count} items; prefabs={prefabs.Count}/{ids.Length}");
        }

        // Flooding: every main-sub hull filled to 50-90 % (uneven levels keep water flowing between
        // rooms) and `breaches` random hull-wall sections broken (vanilla creates the gaps), so water
        // keeps pouring in. The scene for "the sub is flooding" load tests.
        internal static void Flood(int breaches)
        {
            var sub = Submarine.MainSub;
            if (sub == null) return;
            int hulls = 0;
            foreach (var hull in Hull.HullList.Where(h => h.Submarine == sub))
            {
                hull.WaterVolume = hull.Volume * (0.5f + 0.4f * (float)Rng.NextDouble());
                hulls++;
            }
            var walls = Structure.WallList.Where(w => w.Submarine == sub && w.HasBody && !w.IsPlatform && w.SectionCount > 0).ToList();
            int broken = 0;
            for (int i = 0; i < breaches && walls.Count > 0; i++)
            {
                var wall = walls[Rng.Next(walls.Count)];
                wall.SetDamage(Rng.Next(wall.SectionCount), wall.MaxHealth, createExplosionEffect: false);
                broken++;
            }
            DebugConsole.NewMessage($"[RGStress] flood: {hulls} hulls filled to 50-90 %, {broken} wall sections broken, gaps={Gap.GapList.Count}");
        }

        // Loose items (each one an active physics body), scattered over the main sub's hulls:
        // the long-campaign clutter that makes a server's body count explode.
        internal static void Loose(int count)
        {
            var sub = Submarine.MainSub;
            if (sub == null || Entity.Spawner == null) return;
            string[] ids = { "smgmagazine", "antibleeding1", "antidama1", "oxygentank", "weldingfueltank", "fpgacircuit", "copper", "steel",
                "battery", "screwdriver", "wrench", "plastic", "lead", "spear", "flare", "scrap", "divingmask", "crowbar", "flashlight" };
            var prefabs = ids.Select(i => ItemPrefab.Find(null, i.ToIdentifier())).Where(p => p != null).ToList();
            var hulls = Hull.HullList.Where(h => h.Submarine == sub && h.Rect.Width > 80 && h.Rect.Height > 80).ToList();
            if (prefabs.Count == 0 || hulls.Count == 0) { DebugConsole.NewMessage("[RGStress] loose: missing prefabs or hulls"); return; }
            for (int i = 0; i < count; i++)
            {
                Hull hull = hulls[i % hulls.Count];
                Vector2 pos = new Vector2(hull.WorldRect.X + hull.WorldRect.Width * (0.1f + 0.8f * (float)Rng.NextDouble()),
                    hull.WorldRect.Y - hull.WorldRect.Height * (0.2f + 0.6f * (float)Rng.NextDouble()));
                Entity.Spawner.AddItemToSpawnQueue(prefabs[Rng.Next(prefabs.Count)], pos);
            }
            DebugConsole.NewMessage($"[RGStress] loose: queued {count} loose items in {hulls.Count} hulls; prefabs={prefabs.Count}/{ids.Length}");
        }

        internal static void Cycle()
        {
            if (GameMain.GameSession?.GameMode is not CampaignMode campaign || Level.Loaded == null) { DebugConsole.NewMessage("[RGStress] cycle: not in a campaign round"); return; }
            if (Level.Loaded.Type == LevelData.LevelType.Outpost)
            {
                Location current = campaign.Map.CurrentLocation;
                var next = current.Connections.Select(c => c.OtherLocation(current))
                    .OrderByDescending(l => l.Type.HasOutpost && !l.Visited).ThenBy(l => l.DisplayName.Value).FirstOrDefault();
                if (next == null) { DebugConsole.NewMessage("[RGStress] cycle: no connected location"); return; }
                campaign.Map.SelectLocation(next);
                Console.WriteLine($"[RGTime] t={Clock.Elapsed.TotalSeconds:F3} mono={Mono()} MARK leave outpost -> {next.DisplayName} (outpost={next.Type.HasOutpost}) items={Item.ItemList.Count}");
                campaign.LoadNewLevel();
            }
            else
            {
                DebugConsole.ExecuteCommand("teleportsub endoutpost");
                pendingTransitionFrames = 30;   // let docking settle, then transition
                Console.WriteLine($"[RGTime] t={Clock.Elapsed.TotalSeconds:F3} MARK teleported and docked at end outpost");
            }
        }

        internal static void Tick()
        {
            if (pendingTransitionFrames < 0) return;
            if (--pendingTransitionFrames > 0) return;
            pendingTransitionFrames = -1;
            if (GameMain.GameSession?.GameMode is CampaignMode campaign)
            {
                Console.WriteLine($"[RGTime] t={Clock.Elapsed.TotalSeconds:F3} mono={Mono()} MARK dock -> transition ({campaign.GetAvailableTransition()}) items={Item.ItemList.Count}");
                campaign.LoadNewLevel();
            }
        }
    }
}
