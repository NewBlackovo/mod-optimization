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
    // spawns and removals. Store slot numbers only. A hit needs a live entry
    // and exact reference identity, a collision goes through the native loop.
    internal static class RemovalQueue
    {
        internal static bool Installed;
        internal static long Attempts, Hits;
        private static FeatureGate gate;
        private static readonly AccessTools.FieldRef<Queue<Entry>, int> Version = AccessTools.FieldRefAccess<Queue<Entry>, int>("_version");
        private static readonly AccessTools.FieldRef<Queue<Entry>, int> Head = AccessTools.FieldRefAccess<Queue<Entry>, int>("_head");
        private static readonly AccessTools.FieldRef<Queue<Entry>, Entry[]> Buffer = AccessTools.FieldRefAccess<Queue<Entry>, Entry[]>("_array");
        private static ConditionalWeakTable<Queue<Entry>, Index> tables = new();

        private sealed class Index
        {
            private readonly Dictionary<int,int> slots = new();
            private int version, count, head;

            internal bool TryFind(Queue<Entry> queue, Entity entity, out bool found)
            {
                found=false;
                int size=queue.Count, start=Head(queue), stamp=Version(queue);
                int popped=start-head, kept=count-popped;
                // .NET 8 Queue: deltaVersion - deltaCount is twice the
                // number of dequeues, PLUS at least one per Clear or resize.
                // Both reset head to zero. Without wrapping, a head advance
                // cannot exceed the number of dequeues, so equality proves
                // no such reset. Rebuild on wrap and bound stale slots.
                if (popped<0 || kept<0 || kept>size || (long)stamp-version != (long)size-count+2L*popped ||
                    slots.Count>size*2+128)
                {
                    slots.Clear();
                    kept=0;
                }
                Entry[] buffer=Buffer(queue);
                for (int i=kept;i<size;i++)
                {
                    int slot=start+i;
                    if (slot>=buffer.Length) slot-=buffer.Length;
                    var entry=buffer[slot];
                    if (entry==null) return Invalidate();
                    if (entry.TryGet(out EntitySpawner.EntityRemoveInfo removal))
                    {
                        if (removal==null) return Invalidate();
                        slots[RuntimeHelpers.GetHashCode(removal.Entity)]=slot;
                    }
                }
                head=start;
                version=stamp;
                count=size;
                if (!slots.TryGetValue(RuntimeHelpers.GetHashCode(entity),out int candidate)) return true;

                // The slot recorded for a hash is its most recent enqueue.
                // If it has already left, FIFO implies every earlier entry
                // with that hash left too. Reuse or collision goes native.
                int position=candidate-start;
                if (position<0) position+=buffer.Length;
                if (position>=size) return true;
                if (!buffer[candidate].TryGet(out EntitySpawner.EntityRemoveInfo match) ||
                    !ReferenceEquals(match.Entity,entity)) return false;
                found=true;
                return true;
            }

            private bool Invalidate()
            {
                slots.Clear();
                head=count=version=0;
                return false;
            }
        }

        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.IndexRemovalQueue)) return;
            var target = AccessTools.DeclaredMethod(typeof(EntitySpawner), "IsInRemoveQueue");
            var read = AccessTools.DeclaredMethod(typeof(Entry), "TryGet", new[] { typeof(EntitySpawner.EntityRemoveInfo).MakeByRefType() });
            gate = FeatureGate.Prepare("removal queue",
                (FeatureGate.Audited(target, "SF9426C16312E8EF046F27E52EBE21F232E5001CF6020B20A32C6C605CA5570CC")
                 || Linux11540.Match(target, "SE476129C2D39D27999258D8BAA4D1FC74533EBB4A43CC156376A505E2E543DEC")) &&
                Environment.Version.Major == 8, target, read);
            if (gate == null) return;
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(RemovalQueue), nameof(Before)) { priority = Priority.Last });
            gate.Activate(value => Installed = value);
        }

        private static bool Before(EntitySpawner __instance, Entity __0, ref bool __result)
        {
            if (!Installed || !Settings.IndexRemovalQueue || Thread.CurrentThread != GameMain.MainThread) return true;
            var queue = __instance.spawnOrRemoveQueue;
            if (queue.Count < 32 || queue.Count > 65536 || !gate.Allow()) return true;
            Attempts++;
            if (!tables.GetValue(queue, _ => new Index()).TryFind(queue, __0, out __result)) return true;
            Hits++;
            return false;
        }

        internal static void ReleaseRound() { tables = new(); }
        internal static void Reset() { Installed = false; Attempts=Hits=0; ReleaseRound(); }
    }
}
