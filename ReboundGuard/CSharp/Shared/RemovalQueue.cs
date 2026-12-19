using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using Barotrauma;
using HarmonyLib;
using Entry = Barotrauma.Either<Barotrauma.EntitySpawner.IEntitySpawnInfo, Barotrauma.EntitySpawner.EntityRemoveInfo>;

namespace ReboundGuard
{
    // During recursive inventory removal every enqueue would scan all preceding
    // spawns and removals. Prove misses only. Hash collisions and hits always
    // use the original reference check. No removed entities kept alive.
    internal static class RemovalQueue
    {
        internal static bool Installed;
        private static FeatureGate gate;
        private static readonly AccessTools.FieldRef<Queue<Entry>, int> Version = AccessTools.FieldRefAccess<Queue<Entry>, int>("_version");
        private static readonly AccessTools.FieldRef<Queue<Entry>, int> Head = AccessTools.FieldRefAccess<Queue<Entry>, int>("_head");
        private static readonly AccessTools.FieldRef<Queue<Entry>, Entry[]> Buffer = AccessTools.FieldRefAccess<Queue<Entry>, Entry[]>("_array");
        private static ConditionalWeakTable<Queue<Entry>, Index> tables = new();

        private sealed class Index
        {
            private readonly HashSet<int> hashes = new();
            private int version, count, head;

            internal bool Possible(Queue<Entry> queue, Entity entity)
            {
                int size = queue.Count, start = Head(queue), stamp = Version(queue);
                // In Queue<T> every enqueue increments count and version. Any
                // clear, dequeue or resize invalidates this equality or head.
                if (start != head || size < count || unchecked(stamp - version) != size - count)
                {
                    hashes.Clear();
                    count = 0;
                }
                Entry[] buffer = Buffer(queue);
                for (int i = count; i < size; i++)
                {
                    int slot = start + i;
                    if (slot >= buffer.Length) slot -= buffer.Length;
                    var entry = buffer[slot];
                    if (entry == null) return true;
                    if (entry.TryGet(out EntitySpawner.EntityRemoveInfo removal))
                    {
                        if (removal == null) return true;
                        hashes.Add(RuntimeHelpers.GetHashCode(removal.Entity));
                    }
                }
                head = start;
                version = stamp;
                count = size;
                return hashes.Contains(RuntimeHelpers.GetHashCode(entity));
            }
        }

        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.IndexRemovalQueue)) return;
            var target = AccessTools.DeclaredMethod(typeof(EntitySpawner), "IsInRemoveQueue");
            var read = AccessTools.DeclaredMethod(typeof(Entry), "TryGet", new[] { typeof(EntitySpawner.EntityRemoveInfo).MakeByRefType() });
            gate = FeatureGate.Prepare("removal queue",
                FeatureGate.Audited(target, "SF9426C16312E8EF046F27E52EBE21F232E5001CF6020B20A32C6C605CA5570CC") &&
                Environment.Version.Major == 8, target, read);
            if (gate == null) return;
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(RemovalQueue), nameof(Before)) { priority = Priority.Last });
            gate.Activate(value => Installed = value);
        }

        private static bool Before(EntitySpawner __instance, Entity __0, ref bool __result)
        {
            if (!Installed || !Settings.IndexRemovalQueue || Thread.CurrentThread != GameMain.MainThread) return true;
            var queue = __instance.spawnOrRemoveQueue;
            if (queue.Count < 32 || !gate.Allow() || tables.GetValue(queue, _ => new Index()).Possible(queue, __0)) return true;
            __result = false;
            return false;
        }

        internal static void Reset() { Installed = false; tables = new(); }
    }
}
