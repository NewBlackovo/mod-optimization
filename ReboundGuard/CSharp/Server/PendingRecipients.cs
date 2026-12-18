using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;

namespace ReboundGuard
{
    // A set bit is evidence of an existing FIFO entry. A missing bit only
    // costs a normal Contains. Never use the mask as a replacement queue.
    internal static class PendingRecipients
    {
        private static readonly AccessTools.FieldRef<Queue<Entity>,int> Version =
            AccessTools.FieldRefAccess<Queue<Entity>,int>("_version");
        private static readonly Queue<Entity>[] queues=new Queue<Entity>[32];
        private static readonly int[] versions=new int[32];
        private static readonly Item[] owner=new Item[65536];
        private static readonly uint[] mask=new uint[65536];
        private static int size, hint;
        private static uint dequeued;
        private static long seeds, excluded;

        internal static void Clear()
        {
            if(size==0) return;
            size=hint=0;
            Array.Clear(queues);
            Array.Clear(owner);
            Array.Clear(mask);
        }

        internal static bool Prepare(Client[] clients,int n)
        {
            dequeued=0;
            bool longQueue=false, same=size==n;
            for(int i=0;i<n;i++)
            {
                var q=clients[i].PendingPositionUpdates;
                longQueue|=q.Count>=NetworkQueuePatch.IndexFromCount;
                same &= Matches(i,q);
            }
            if(!longQueue) { Clear(); return false; }
            if(same) return true;
            Clear();
            size=n;
            for(int i=0;i<n;i++)
            {
                var q=queues[i]=clients[i].PendingPositionUpdates;
                versions[i]=Version(q);
                foreach(var entry in q)
                {
                    seeds++;
                    if(entry is Item item) Add(item,1u<<i);
                }
            }
            return true;
        }
        internal static bool Matches(int slot,Queue<Entity> q) =>
            slot<size && (dequeued&(1u<<slot))==0 && ReferenceEquals(q,queues[slot]) && Version(q)==versions[slot];

        private static void Add(Item item,uint bit)
        {
            int id=item.ID;
            if(!ReferenceEquals(owner[id],item)) { owner[id]=item; mask[id]=0; }
            mask[id]|=bit;
        }

        // Called after exactly one native queue edit. A missed edit, a queue
        // replacement or a roster change invalidates negative decisions.
        internal static void Changed(Queue<Entity> q,Entity entity,bool added)
        {
            if(size==0) return;
            if(!ReferenceEquals(q,queues[hint]))
            {
                int i=Array.IndexOf(queues,q,0,size);
                if(i<0) return;
                hint=i;
            }
            int v=Version(q);
            if(v!=unchecked(versions[hint]+1)) { Clear(); return; }
            versions[hint]=v;
            if(!(entity is Item item)) return;
            uint bit=1u<<hint;
            if(!added) dequeued|=bit;
            if(added) Add(item,bit);
            else if(ReferenceEquals(owner[item.ID],item))
            {
                mask[item.ID]&=~bit;
                if(mask[item.ID]==0) owner[item.ID]=null;
            }
        }
        internal static uint Exclude(Item item,uint candidates)
        {
            int id=item.ID;
            if(!ReferenceEquals(owner[id],item)) return candidates;
            excluded+=System.Numerics.BitOperations.PopCount(candidates&mask[id]);
            return candidates&~mask[id];
        }
        internal static void Report()
        {
            MetricsCsv.Record("pq_seed",seeds);
            MetricsCsv.Record("pq_skipped",excluded);
            seeds=excluded=0;
        }
    }
}
