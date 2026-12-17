using System;
using System.Collections.Generic;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace ReboundGuard
{
    // Synchronous, main-thread geometry only. The caller must finish this
    // read before applying effects. No world state survives a call.
    public static class NearbyBatch
    {
        public static List<Item>[] Query(Vector2[] centers, float[] ranges)
        {
            if (centers == null || ranges == null || centers.Length != ranges.Length)
                throw new ArgumentException("Supply one radius per center.");
            var items = Item.ItemList;
            var results = new List<Item>[centers.Length];
            int n = items.Count;
            byte[] samples = null;
            RangeGrid grid = null;
            if (centers.Length >= 16 && Settings.AdaptiveNearbyQueries && Settings.UseNearbyItemIndex &&
                (GameVersions.Current == new Version(1,15,38,1) || (GameVersions.Current == new Version(1,15,40,0) && NearbyItemIndex.AdaptiveIndexReady)) &&
                n >= 512 && n <= OrderedSlots.Limit)
            {
                samples = new byte[centers.Length];
                int eligible = 0;
                for (int i = 0; i < centers.Length; i++)
                {
                    if (!RangeGrid.Supported(centers[i], ranges[i])) continue;
                    int hits = 0;
                    for (int j = 0; j < 16; j++)
                    {
                        Item sample = items[(2*j+1)*n/32];
                        if (!sample.Removed && RangeGrid.Inside(sample.WorldPosition, centers[i], ranges[i])) hits++;
                    }
                    samples[i] = (byte)hits;
                    if (hits < 4) eligible++;
                }
                if (eligible >= 16) grid = RangeGrid.Build(items);
            }
            for (int i = 0; i < centers.Length; i++)
            {
                var result = results[i] = samples != null && samples[i] >= 14
                    ? new List<Item>(n) : new List<Item>();
                if (!(ranges[i] > 0)) continue;
                if (grid != null && samples[i] < 4 && grid.Find(items, centers[i], ranges[i], result)) continue;
                foreach (Item item in items)
                    if (!item.Removed && RangeGrid.Inside(item.WorldPosition, centers[i], ranges[i])) result.Add(item);
            }
            return results;
        }
    }

    internal sealed class RangeGrid
    {
        private const int Cell = 256;
        private readonly int[] heads, next, counts;
        private readonly Vector2[] positions;
        private readonly OrderedSlots slots = new OrderedSlots();
        private RangeGrid(int n)
        {
            int size = 512;
            while (size < n) size *= 2;
            heads = new int[size]; counts = new int[size];
            next = new int[n]; positions = new Vector2[n];
        }
        private int Hash(int x, int y) => unchecked((x * 73856093 ^ y * 19349663) & (heads.Length - 1));
        private static int Index(float v) => (int)Math.Floor(v / Cell);
        private static bool Bounded(Vector2 p) => Math.Abs(p.X) <= 10000000 && Math.Abs(p.Y) <= 10000000;
        internal static bool Supported(Vector2 p, float r) => r > 0 && r <= 512 && Bounded(p);
        internal static bool Inside(Vector2 p, Vector2 c, float r)
        {
            float x = p.X - c.X, y = p.Y - c.Y;
            return x*x + y*y < r*r;
        }
        internal static RangeGrid Build(List<Item> items)
        {
            var g = new RangeGrid(items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Removed) continue;
                Vector2 p = items[i].WorldPosition;
                if (!Bounded(p)) return null;
                int h = g.Hash(Index(p.X), Index(p.Y));
                g.positions[i] = p;
                g.next[i] = g.heads[h]; g.heads[h] = i+1; g.counts[h]++;
            }
            return g;
        }
        internal bool Find(List<Item> items, Vector2 c, float radius, List<Item> result)
        {
            int cx = Index(c.X), cy = Index(c.Y), span = (int)Math.Ceiling(radius / Cell);
            int budget = items.Count / 3;
            slots.Begin(items.Count);
            for (int x = cx-span; x <= cx+span; x++)
                for (int y = cy-span; y <= cy+span; y++)
                {
                    int h = Hash(x,y);
                    budget -= counts[h];
                    if (budget < 0) return false;
                    // Collisions only add distance checks. No partial output
                    // is committed until every cell is within budget.
                    for (int k = heads[h]-1; k >= 0; k = next[k]-1)
                        if (Inside(positions[k], c, radius)) slots.Add(k);
                }
            slots.Copy(items, result);
            return true;
        }
    }
}
