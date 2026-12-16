using System.Collections.Generic;

namespace ReboundGuard
{
    // A contiguous FIFO suffix retains insertion ranks. Refuse stale mappings.
    internal static class EventRank
    {
        internal static int Locate<T>(List<T> items, T expected, long sequence, long next) where T : class
        {
            if (sequence < 0 || sequence >= next) return -1;
            long distance = next - sequence;
            if (distance > items.Count) return -1;
            int i = items.Count - (int)distance;
            return ReferenceEquals(items[i], expected) ? i + 1 : -1;
        }
    }
}
