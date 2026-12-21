using System;
using System.Runtime.CompilerServices;
using Barotrauma;
using HarmonyLib;

namespace ReboundGuard
{
    // EndRound can leave a lobby running. Unload is also reached by level
    // reloads and removes the world *after* final callbacks can refill indexes.
    internal static partial class RoundRetention
    {
        internal const int MaxSlots = 4096;
        internal static bool Installed, ConnectionHook;
        internal static int Releases, Disconnects;
        internal static long TargetsReleased;
        private static int round, window;
        private static Cohort current;
        private static readonly Cohort[] previous = new Cohort[18];

        private sealed class Cohort
        {
            internal readonly WeakReference[] Samples = new WeakReference[4];
            internal int Gen2;
        }

        // A detached table can keep its dependent handles until finalization.
        // Retire live keys first, without mutating any object currently in use.
        internal static int Detach<TKey, TValue>(ConditionalWeakTable<TKey, TValue> table)
            where TKey : class where TValue : class
        {
            int detached = 0;
            foreach (var pair in table)
                if (table.Remove(pair.Key)) detached++;
            table.Clear();
            return detached;
        }

        internal static void Install(Harmony harmony)
        {
            Reset();
            var unload = AccessTools.DeclaredMethod(typeof(Submarine), "Unload", Type.EmptyTypes);
            if (unload == null || !unload.IsStatic || unload.ReturnType != typeof(void))
                throw new MissingMethodException("Submarine.Unload()");
            harmony.Patch(unload, postfix: new HarmonyMethod(typeof(RoundRetention), nameof(AfterUnload)));
            Installed = true;
            Plugin.Safely("round end cache lifetime", () =>
                harmony.Patch(AccessTools.Method(typeof(GameSession), "EndRound"),
                    postfix: new HarmonyMethod(typeof(RoundRetention), nameof(AfterEndRound))));
            InstallServer(harmony);
        }

        // Do not reset installation flags, validation outcomes or live game
        // collections. Each cache repopulates from the current game objects.
        private static void ReleaseIndexes()
        {
            Plugin.Safely("cleanables", CleanableItemIndex.ReleaseRound);
            Plugin.Safely("active bodies", ActiveBodyIndex.ReleaseRound);
            Plugin.Safely("colliders", ColliderUpdateFix.ReleaseRound);
            Plugin.Safely("item properties", PropertyListCache.ReleaseRound);
            Plugin.Safely("target plans", TargetPlans.ReleaseRound);
            Plugin.Safely("crew", CrewCandidates.ReleaseRound);
            Plugin.Safely("removal queue", RemovalQueue.ReleaseRound);
            ReleaseServer();
            ReleaseClient();
        }

        private static void AfterEndRound(bool __runOriginal)
        {
            if (!__runOriginal) return;
            if (Settings.FullDiagnostics) Plugin.Safely("retention round end", LogEndRound);
            ReleaseIndexes();
        }

        private static void AfterUnload(bool __runOriginal)
        {
            if (!__runOriginal || Submarine.Unloading) return;
            Releases++;
            if (current != null)
            {
                current.Gen2 = GC.CollectionCount(2);
                previous[(round - 1) % previous.Length] = current;
                current = null;
            }
            if (Settings.FullDiagnostics) Plugin.Safely("retention summary", LogUnload);
            ReleaseIndexes();
            Plugin.Safely("nearby items", NearbyItemIndex.ReleaseRound);
        }

        private static void LogEndRound() => LogRelease("end");
        private static void LogUnload() => LogRelease("unload");

        private static void LogRelease(string phase)
        {
            DiagnosticLog.Append($"RoundRetention phase={phase} releases={Releases} round={round} " +
                $"nearby_entries={NearbyItemIndex.Entries} cleanable_entries={CleanableItemIndex.Entries} " +
                $"body_entries={ActiveBodyIndex.Entries} gen2={GC.CollectionCount(2)}");
        }

        internal static void Sample()
        {
            if (Installed && Settings.FullDiagnostics) Plugin.Safely("retention window", Record);
        }

        private static void Record()
        {
            // Only a world contributing a measured window gets a sequence number.
            // Repeated empty Unload calls do not count as additional rounds.
            if (current == null)
            {
                current = new Cohort();
                round++;
                window = 0;
            }
            var targets = current.Samples;
            if (targets[0] == null && Level.Loaded != null) targets[0] = new WeakReference(Level.Loaded);
            if (targets[1] == null && Item.ItemList.Count > 0) targets[1] = new WeakReference(Item.ItemList[Item.ItemList.Count / 2]);
            if (targets[2] == null && Character.CharacterList.Count > 0) targets[2] = new WeakReference(Character.CharacterList[0]);
            if (targets[3] == null && PhysicsBody.List.Count > 0) targets[3] = new WeakReference(PhysicsBody.List[PhysicsBody.List.Count / 2]);

            int total = 0, alive = 0, observed = 0, survivors = 0, gen2 = GC.CollectionCount(2);
            int levels = 0, items = 0, characters = 0, bodies = 0;
            foreach (var cohort in previous)
            {
                if (cohort == null) continue;
                for (int i = 0; i < cohort.Samples.Length; i++)
                {
                    var sample = cohort.Samples[i];
                    if (sample == null) continue;
                    total++;
                    bool live = sample.IsAlive;
                    if (live) alive++;
                    if (gen2 <= cohort.Gen2) continue;
                    observed++;
                    if (!live) continue;
                    survivors++;
                    switch (i)
                    {
                        case 0: levels++; break;
                        case 1: items++; break;
                        case 2: characters++; break;
                        case 3: bodies++; break;
                    }
                }
            }
            var info = GC.GetGCMemoryInfo();
            MetricsCsv.Record("ret_round", round);
            MetricsCsv.Record("ret_window", ++window);
            MetricsCsv.Record("ret_managed_mb", GC.GetTotalMemory(false) / 1048576.0);
            MetricsCsv.Record("ret_heap_mb", info.HeapSizeBytes / 1048576.0);
            MetricsCsv.Record("ret_fragmented_mb", info.FragmentedBytes / 1048576.0);
            MetricsCsv.Record("ret_old_total", total);
            MetricsCsv.Record("ret_old_alive", alive);
            MetricsCsv.Record("ret_old_after_gen2", observed);
            MetricsCsv.Record("ret_old_level_after_gen2", levels);
            MetricsCsv.Record("ret_old_item_after_gen2", items);
            MetricsCsv.Record("ret_old_character_after_gen2", characters);
            MetricsCsv.Record("ret_old_body_after_gen2", bodies);
            MetricsCsv.Record("ret_old_alive_after_gen2", survivors);
            MetricsCsv.Record("ret_disconnects", Disconnects);
            MetricsCsv.Record("ret_target_entries_released", TargetsReleased);
            RecordServer();

            // A young collection need not reclaim LOH. Compare only distinct
            // completed full collections, never force or wait for a collection.
            var full = GC.GetGCMemoryInfo(GCKind.FullBlocking);
            var background = GC.GetGCMemoryInfo(GCKind.Background);
            if (background.Index > full.Index) full = background;
            MetricsCsv.Record("ret_full_gc_index", full.Index);
            MetricsCsv.Record("ret_full_used_mb", (full.HeapSizeBytes - full.FragmentedBytes) / 1048576.0);
            MetricsCsv.Record("ret_full_fragmented_mb", full.FragmentedBytes / 1048576.0);
            MetricsCsv.Record("ret_full_committed_mb", full.TotalCommittedBytes / 1048576.0);
            var generations = full.GenerationInfo;
            var loh = generations.Length > 3 ? generations[3] : default;
            MetricsCsv.Record("ret_full_loh_used_mb", (loh.SizeAfterBytes - loh.FragmentationAfterBytes) / 1048576.0);
        }

        internal static void Reset()
        {
            current = null;
            Array.Clear(previous, 0, previous.Length);
            round = window = Releases = Disconnects = 0;
            TargetsReleased = 0;
            Installed = ConnectionHook = false;
            ResetServer();
        }

        static partial void ReleaseClient();
        static partial void ReleaseServer();
        static partial void RecordServer();
        static partial void ResetServer();
        static partial void InstallServer(Harmony harmony);
    }
}
