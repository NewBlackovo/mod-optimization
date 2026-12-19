// TEST-ONLY stress harness for Rebound Guard benchmarks. Never shipped.
// Console: rgstress monsters|humans|spitters N, rgstress afflictions K, rgstress report, rgstress hold on|off
using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.LuaCs;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace RGStress
{
    public class StressPlugin : IAssemblyPlugin
    {
        private Harmony harmony;
        private static DebugConsole.Command command;
        private static bool hold = true;
        private static bool protectAll; private static double nextProtect;
        private static readonly Random Rng = new Random(20261130);

        public void Initialize()
        {
            harmony = new Harmony("rgstress.testonly");
            // Empty test servers end the round after ~120 s ("crew down" over zero clients).
            harmony.Patch(AccessTools.Method(typeof(Barotrauma.Networking.GameServer), "Update", new[] { typeof(float) }),
                postfix: new HarmonyMethod(typeof(StressPlugin), nameof(KeepRound)));
            harmony.Patch(AccessTools.Method(typeof(Barotrauma.Networking.GameServer), "Update", new[] { typeof(float) }),
                prefix: new HarmonyMethod(typeof(PositionPairs), nameof(PositionPairs.Before)) { priority = Priority.Last },
                postfix: new HarmonyMethod(typeof(PositionPairs), nameof(PositionPairs.After)) { priority = Priority.First });
            // No clients on a test server: vanilla disables every AI character farther than
            // DisableDistance from all players. Pretend a player is next to everyone so the AI
            // runs as it does in a populated round ("rgstress near off" restores vanilla).
            // (Patch the squared variant too: the one-line GetDistanceToClosestPlayer can be inlined.)
            foreach (string name in new[] { "GetDistanceToClosestPlayer", "GetDistanceSqrToClosestPlayer" })
                harmony.Patch(AccessTools.Method(typeof(Character), name), postfix: new HarmonyMethod(typeof(StressPlugin), nameof(NearPlayer)));
            LoadProbe.Install(harmony);
            command = new DebugConsole.Command("rgstress", "rgstress monsters|humans|spitters N | afflictions K | report | hold on|off", Run);
            DebugConsole.Commands.Add(command);
            DebugConsole.NewMessage("[RGStress] test harness loaded");
        }
        public void OnLoadCompleted() { }
        public void PreInitPatching() { }
        public void Dispose() { PositionProbe.Dispose(); harmony?.UnpatchSelf(); if (command != null) DebugConsole.Commands.Remove(command); }

        private static readonly AccessTools.FieldRef<Barotrauma.Networking.GameServer, float> EndTimer =
            AccessTools.FieldRefAccess<Barotrauma.Networking.GameServer, float>("<EndRoundTimer>k__BackingField");
        private static bool near = true;
        private static void NearPlayer(ref float __result) { if (near) __result = 0f; }
        private static double nextReport;
        private static int maxProjectiles;
        // "rgstress fire R [ids]": R vanilla projectiles per second, spawned through the normal
        // spawn queue inside random main-sub hulls and launched with Projectile.Shoot (the same
        // call RangedWeapon uses) in random directions. At most 400 fired items stay alive.
        private static float fireRate, fireAcc;
        private static int historyTarget;
        private static int fireCap = 400;          // "rgstress firecap N": at most N fired items alive (oldest removed)
        private static string fireZone = "in";     // "rgstress firezone in|out|mix": inside main-sub hulls, open water around it, or both
        private static string[] fireIds = { "spear", "riflebullet" };
        // "rgstress fire R tsm": the physical (non-hitscan) projectiles of TSM MISSIONS (问君) that a
        // fight produces: shotgun flare pellets, turret bolts, boss fireballs/spikes, spears.
        private static readonly string[] TsmPhysical = { "tsm_12gflare1", "tsm_12gflare2", "tsm_12gflare3", "tsm_chaingunbolt_bg", "tsm_coilgunbolt_bg",
            "Boss_Fireballprojectile", "Boss_FireballprojectileMax", "Boss_Spike", "tsm_kep_spear", "tsm_guard_d", "minitoothspike" };
        // "rgstress fire R tsmhitscan": TSM hitscan rounds (rifle, shotgun 7-pellet, flash shells that spawn 3 flares each).
        private static readonly string[] TsmHitscan = { "tsm_556_physicorium", "pt762*39", "tsm_9_ammo", "tsm_12_ld", "tsm_12_bs", "127_55_pt" };
        // "rgstress fire R touhou": 东方潜渊行动组 danmaku - boss shots that split into 6-8 bullets, rapid bolts, weapon bolts.
        private static readonly string[] Touhou = { "Touhou_Yuyuko_ButterflySeed", "Touhou_Nue_Phase2_StarOrb", "Touhou_Yuyuko_PetalShot", "Touhou_Nue_Phase2_RapidBolt",
            "Touhou_UFO_Danmu_Blue", "Touhou_Little_Ghost_Danmu", "Touhou_Starbow_Break_Bolt01", "Touhou_Thousand_Needle_Bolt", "Touhou_Elements_Jin_Bolt", "Touhou_Homing_Amulet_Bullet" };
        private static readonly Queue<Item> fired = new Queue<Item>();
        private static int fireSpawned;
        private static void Fire(float deltaTime)
        {
            if (fireRate <= 0 || Submarine.MainSub == null || Entity.Spawner == null) return;
            fireAcc += fireRate * deltaTime;
            var hulls = Hull.HullList.Where(h => h.Submarine == Submarine.MainSub).ToList();
            if (hulls.Count == 0) return;
            while (fireAcc >= 1f)
            {
                fireAcc -= 1f;
                var prefab = ItemPrefab.Find(null, fireIds[Rng.Next(fireIds.Length)].ToIdentifier());
                if (prefab == null) continue;
                bool outside = fireZone == "out" || (fireZone == "mix" && Rng.Next(2) == 0);
                Vector2 pos;
                if (outside)
                {
                    // open water around the main sub, 1500-4000 px from its centre
                    double a = Rng.NextDouble() * Math.PI * 2, d = 1500 + Rng.NextDouble() * 2500;
                    pos = Submarine.MainSub.WorldPosition + new Vector2((float)(Math.Cos(a) * d), (float)(Math.Sin(a) * d));
                }
                else
                {
                    Hull hull = hulls[Rng.Next(hulls.Count)];
                    var rect = hull.WorldRect;
                    pos = new Vector2(rect.X + rect.Width * (0.2f + 0.6f * (float)Rng.NextDouble()), rect.Y - rect.Height * (0.2f + 0.6f * (float)Rng.NextDouble()));
                }
                float rotation = (float)(Rng.NextDouble() * Math.PI * 2);
                Entity.Spawner.AddItemToSpawnQueue(prefab, pos, onSpawned: item =>
                {
                    fireSpawned++;
                    var projectile = item.GetComponent<Projectile>();
                    if (projectile == null) return;
                    // Shoot -> Launch -> Use, as RangedWeapon/Turret do: hitscan rays, HitScanCount pellets, OnUse effects (TSM flash shells spawn flares), launch event
                    projectile.Shoot(null, item.SimPosition, item.SimPosition, rotation, null, createNetworkEvent: true);
                    if (item.Removed) return;
                    fired.Enqueue(item);
                    if (fired.Count > fireCap) { var alive = fired.Where(i => !i.Removed).ToList(); fired.Clear(); foreach (var i in alive) fired.Enqueue(i); }
                    while (fired.Count > fireCap) { Item old = fired.Dequeue(); if (!old.Removed) Entity.Spawner.AddEntityToRemoveQueue(old); }
                });
            }
        }

        // "rgstress gcpace MB": prototype - collect gen0 every MB of allocation, time each one.
        private static long paceBytes, lastPaceAlloc;
        private static int paced; private static double pacedTotalMs, pacedMaxMs;
        private static void Pace()
        {
            if (paceBytes <= 0) return;
            long now = GC.GetTotalAllocatedBytes();
            if (now - lastPaceAlloc < paceBytes) return;
            lastPaceAlloc = now;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            GC.Collect(0, GCCollectionMode.Forced, blocking: true);
            double ms = sw.Elapsed.TotalMilliseconds;
            paced++; pacedTotalMs += ms; pacedMaxMs = Math.Max(pacedMaxMs, ms);
        }

        private static void KeepRound(Barotrauma.Networking.GameServer __instance, float deltaTime)
        {
            PositionExperiment.Tick();
            PositionProbe.Tick();
            LoadProbe.Tick();
            Pace();
            if (historyTarget > 0 && __instance.EntityEventManager.UniqueEvents.Count >= historyTarget)
            {
                DebugConsole.NewMessage("[RGStress] history target reached count=" + __instance.EntityEventManager.UniqueEvents.Count);
                fireRate = 0;
                historyTarget = 0;
            }
            if (GameMain.GameSession?.IsRunning == true) Fire(deltaTime);
            // bigserver: keep the scene stable for A/B (nobody dies, so creature and player counts stay fixed).
            if (protectAll && GameMain.GameSession?.IsRunning == true && Timing.TotalTime >= nextProtect)
            {
                nextProtect = Timing.TotalTime + 1.0;
                foreach (var c in Character.CharacterList) if (!c.IsDead && !c.GodMode) c.GodMode = true;
            }
            if (GameMain.GameSession?.IsRunning == true && Timing.TotalTime >= nextReport)
            {
                nextReport = Timing.TotalTime + 10.0;
                if (Character.CharacterList.Count > 3) Report();
            } if (hold && EndTimer(__instance) > 0.5f) EndTimer(__instance) = 0.5f; // below every EndRoundDelay (>= 1 s)
        }

        private static void Run(string[] args)
        {
            string what = args.Length > 0 ? args[0] : "report";
            DebugConsole.CheatsEnabled = true;
            int n = args.Length > 1 && int.TryParse(args[1], out int v) ? v : 10;
            switch (what)
            {
                case "protectcrew":
                    protectAll = true;
                    DebugConsole.NewMessage("[RGStress] crew protection enabled");
                    break;
                case "positionprobe":
                    PositionProbe.Begin();
                    break;
                case "historytarget":
                    historyTarget = n;
                    break;
                case "missingpairs":
                    PositionPairs.BeginMissing(n);
                    break;
                case "wheelpairs":
                    NetworkPairs.Begin(n,true);
                    break;
                case "networkpairs":
                    NetworkPairs.Begin(n);
                    break;
                case "batchpairs":
                    PositionPairs.Begin(n,true);
                    break;
                case "positionpairs":
                    PositionPairs.Begin(n);
                    break;
                case "positionab":
                    PositionExperiment.Begin(args[1]);
                    break;
                case "monsters":
                    string[] species = { "crawler", "mudraptor", "husk", "crawler", "mudraptor_veteran" };
                    for (int i = 0; i < n; i++) DebugConsole.ExecuteCommand($"spawn {species[i % species.Length]} inside");
                    break;
                case "species":
                    // rgstress species <name> <count>: e.g. 50 husks inside the sub (user-reported case)
                    string name = args.Length > 1 ? args[1] : "husk";
                    int count = args.Length > 2 && int.TryParse(args[2], out int c2) ? c2 : 10;
                    for (int i = 0; i < count; i++) DebugConsole.ExecuteCommand($"spawn {name} inside");
                    break;
                case "spawnat":
                    // rgstress spawnat <species> <count> <inside|outside>  (e.g. TSM "Ship" outside: drops landing pods with soldiers)
                    string sp = args.Length > 1 ? args[1] : "crawler";
                    int cnt = args.Length > 2 && int.TryParse(args[2], out int c3) ? c3 : 10;
                    string where = args.Length > 3 ? args[3] : "outside";
                    for (int i = 0; i < cnt; i++) DebugConsole.ExecuteCommand($"spawn {sp} {where}");
                    break;
                case "outside":
                    string[] big = { "tigerthresher", "crawler", "hammerhead" };
                    for (int i = 0; i < n; i++) DebugConsole.ExecuteCommand($"spawn {big[i % big.Length]} outside");
                    break;
                case "spitters":
                    for (int i = 0; i < n; i++) DebugConsole.ExecuteCommand("spawn spineling outside");
                    break;
                case "humans":
                    string[] jobs = { "securityofficer", "mechanic", "engineer", "medicaldoctor", "securityofficer", "assistant" };
                    for (int i = 0; i < n; i++) DebugConsole.ExecuteCommand($"spawn {jobs[i % jobs.Length]} inside");
                    break;
                case "afflictions":
                    // Mild, mostly self-healing or non-lethal afflictions at low strength, so the
                    // load stays constant instead of killing the crew.
                    string[] ids = { "burn", "bleeding", "lacerations", "blunttrauma", "bitewounds", "gunshotwound",
                        "radiationsickness", "drunk", "nausea", "psychosis", "opiateaddiction", "concussion", "bloodloss", "oxygenlow" };
                    var prefabs = ids.Select(id => AfflictionPrefab.Prefabs.Find(p => p.Identifier == id)).Where(p => p != null).ToList();
                    int given = 0;
                    foreach (Character c in Character.CharacterList.Where(c => !c.IsDead && c.CharacterHealth != null).ToList())
                    {
                        for (int k = 0; k < n; k++)
                        {
                            var prefab = prefabs[Rng.Next(prefabs.Count)];
                            Limb limb = c.AnimController.Limbs.Length > 0 ? c.AnimController.Limbs[Rng.Next(c.AnimController.Limbs.Length)] : null;
                            c.CharacterHealth.ApplyAffliction(limb, prefab.Instantiate(Rng.Next(1, 6)));
                            given++;
                        }
                    }
                    DebugConsole.NewMessage($"[RGStress] afflictions applied: {given} ({prefabs.Count} kinds)");
                    break;
                case "securityteam":
                    for (int i = 0; i < n; i++) DebugConsole.ExecuteCommand("spawn securityofficer inside");
                    break;
                case "fire":
                    fireRate = n;
                    if (args.Length > 2) fireIds = args[2] == "tsm" ? TsmPhysical : args[2] == "tsmhitscan" ? TsmHitscan : args[2] == "touhou" ? Touhou : args[2] == "both" ? TsmPhysical.Concat(Touhou).ToArray() : args.Skip(2).ToArray();
                    DebugConsole.NewMessage($"[RGStress] fire: {fireRate}/s, cap {fireCap}, zone {fireZone}, ids {string.Join(",", fireIds)} (missing: {string.Join(",", fireIds.Where(i => ItemPrefab.Find(null, i.ToIdentifier()) == null))})");
                    break;
                case "firecap":
                    fireCap = Math.Max(1, n);
                    break;
                case "firezone":
                    fireZone = args.Length > 1 ? args[1] : "in";
                    break;
                case "gcpace":
                    paceBytes = (long)n << 20; lastPaceAlloc = GC.GetTotalAllocatedBytes();
                    break;
                case "mark":
                    LoadProbe.Mark(args.Length > 1 ? args[1] : "mark");
                    break;
                case "items":
                    LoadProbe.Items(n);
                    break;
                case "bigserver":
                    // The user's standard large-server scene: 70 creatures, 7,000 items, ~10,000 bodies.
                    // 50 creatures inside + 20 outside, then loose items until the item total reaches the target.
                    int creatures = n > 0 && args.Length > 1 ? n : 70;
                    int itemTarget = args.Length > 2 && int.TryParse(args[2], out int it) ? it : 7000;
                    string[] inside = { "crawler", "mudraptor", "husk", "crawler", "mudraptor_veteran" };
                    string[] outside = { "tigerthresher", "crawler", "hammerhead" };
                    int inCount = creatures * 5 / 7;
                    for (int i = 0; i < inCount; i++) DebugConsole.ExecuteCommand($"spawn {inside[i % inside.Length]} inside");
                    for (int i = 0; i < creatures - inCount; i++) DebugConsole.ExecuteCommand($"spawn {outside[i % outside.Length]} outside");
                    int loose = Math.Max(0, itemTarget - Item.ItemList.Count);
                    LoadProbe.Loose(loose);
                    protectAll = true;
                    DebugConsole.NewMessage($"[RGStress] bigserver: {creatures} creatures ({inCount} inside), {loose} loose items queued for ~{itemTarget} items");
                    break;
                case "flood":
                    LoadProbe.Flood(args.Length > 1 ? n : 12);
                    break;
                case "loose":
                    LoadProbe.Loose(n);
                    break;
                case "cycle":
                    LoadProbe.Cycle();
                    break;
                case "forceplayers":
                    LoadProbe.ForcePlayers = args.Length < 2 || args[1] != "off";
                    break;
                case "near":
                    near = args.Length < 2 || args[1] != "off";
                    break;
                case "propevents":
                    // Diagnostic only (adds a patch on Item.WritePropertyChange): counts per-recipient writes.
                    if (propCounts == null)
                    {
                        propCounts = new Dictionary<string, int>();
                        new Harmony("rgstress.propevents").Patch(AccessTools.Method(typeof(Item), "WritePropertyChange"),
                            prefix: new HarmonyMethod(typeof(StressPlugin), nameof(CountProp)));
                    }
                    foreach (var kv in propCounts.OrderByDescending(k => k.Value).Take(12))
                        DebugConsole.NewMessage($"[RGStress] propevent {kv.Key} x{kv.Value}");
                    propCounts.Clear();
                    break;
                case "players":
#if SERVER
                    foreach (var c in GameMain.Server?.ConnectedClients ?? new List<Barotrauma.Networking.Client>())
                        DebugConsole.NewMessage($"[RGStress] player {c.Name}: ingame={c.InGame} character={(c.Character == null ? "none" : c.Character.Name)} pos={(c.Character == null ? "-" : c.Character.WorldPosition.ToString())} dead={c.Character?.IsDead}");
#endif
                    break;
                case "hold":
                    hold = args.Length < 2 || args[1] != "off";
                    break;
            }
            Report();
        }

        private static Dictionary<string, int> propCounts;
        public static void CountProp(Item __instance, Item.ChangePropertyEventData extraData, bool inGameEditableOnly)
        {
            string key = __instance.Prefab.Identifier + "/" + (extraData.Entity?.GetType().Name ?? "null") + "." + (extraData.SerializableProperty?.Name ?? "null") + (inGameEditableOnly ? " [ingame]" : " [editable]");
            propCounts[key] = propCounts.TryGetValue(key, out int n) ? n + 1 : 1;
        }

        internal static void Report()
        {
            int enabled = Character.CharacterList.Count(c => c.Enabled && !c.IsDead);
            int alive = Character.CharacterList.Count(c => !c.IsDead && !c.Removed), humans = Character.CharacterList.Count(c => c.IsHuman && !c.IsDead);
            int afflictions = Character.CharacterList.Sum(c => c.CharacterHealth?.GetAllAfflictions().Count() ?? 0);
            int projectiles = Item.ItemList.Count(i => i.GetComponent<Projectile>() is Projectile p && p.IsActive);
            maxProjectiles = Math.Max(maxProjectiles, projectiles);
            var world = GameMain.World;
            int bodies = world?.BodyList.Count ?? 0, awake = 0, dynamicAwake = 0, contacts = world?.ContactManager.ContactCount ?? 0, touching = 0;
            if (world != null)
            {
                foreach (var b in world.BodyList) { if (b.Awake && b.Enabled) { awake++; if (b.BodyType != FarseerPhysics.BodyType.Static) dynamicAwake++; } }
                for (var c = world.ContactManager.ContactList.Next; c != world.ContactManager.ContactList; c = c.Next) if (c.IsTouching) touching++;
            }
            var gci = GC.GetGCMemoryInfo(GCKind.Any);
            DebugConsole.NewMessage($"[RGStress] gc: heap={GC.GetTotalMemory(false) >> 20}MB gen0_budget~={(gci.GenerationInfo.Length > 0 ? gci.GenerationInfo[0].SizeBeforeBytes >> 20 : -1)}MB last_index={gci.Index} last_gen={gci.Generation} last_pause={(gci.PauseDurations.Length > 0 ? gci.PauseDurations[0].TotalMilliseconds : -1):F1}ms promoted={gci.PromotedBytes >> 20}MB counts={GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)} concurrent={System.Runtime.GCSettings.IsServerGC}/{System.Runtime.GCSettings.LatencyMode} paced={paced} paced_avg={(paced > 0 ? pacedTotalMs / paced : 0):F1}ms paced_max={pacedMaxMs:F1}ms");
            DebugConsole.NewMessage($"[RGStress] bodies={bodies} awake={awake} dynamic_awake={dynamicAwake} joints={world?.JointList.Count ?? 0} contacts={contacts} touching={touching}");
            DebugConsole.NewMessage($"[RGStress] characters={Character.CharacterList.Count} alive={alive} enabled={enabled} humans={humans} monsters={alive - humans} afflictions={afflictions} active_projectiles={projectiles} max_projectiles={maxProjectiles} fired_alive={fired.Count(i => !i.Removed)} fired_spawned={fireSpawned} items={Item.ItemList.Count}");
        }
    }
}
