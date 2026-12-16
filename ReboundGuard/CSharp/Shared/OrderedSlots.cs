using System;
using System.Collections.Generic;
using System.Numerics;

namespace ReboundGuard
{
    // A slot is a position in the current list, never an entity ID. Bit order
    // is list order even when several tags address the same slot.
    internal sealed class OrderedSlots
    {
        internal const int Limit = 65536;
        private ulong[] words = Array.Empty<ulong>();
        private int used;
        internal int Count { get; private set; }
        internal void Begin(int size)
        {
            if ((uint)size > Limit) throw new ArgumentOutOfRangeException(nameof(size));
            used = (size + 63) >> 6;
            if (words.Length < used) words = new ulong[Math.Min(Limit / 64, used * 2)];
            else Array.Clear(words, 0, used);
            Count = 0;
        }

        internal void Add(int slot)
        {
            ref ulong word = ref words[slot >> 6];
            ulong bit = 1UL << (slot & 63);
            if ((word & bit) == 0) { word |= bit; Count++; }
        }

        internal void Copy<T>(List<T> source, List<T> result)
        {
            for (int i = 0; i < used; i++)
                for (ulong w = words[i]; w != 0; w &= w - 1)
                    result.Add(source[(i << 6) + BitOperations.TrailingZeroCount(w)]);
        }
    }
}
