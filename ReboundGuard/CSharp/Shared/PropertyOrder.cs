using System.Collections.Generic;

namespace ReboundGuard
{
    internal static class PropertyOrder
    {
        internal static bool Matches<TKey, TValue>(Dictionary<TKey, TValue> current, TValue[] expected) where TValue : class
        {
            if (current == null || expected == null) return current == null && expected == null;
            if (current.Count != expected.Length) return false;
            int i = 0;
            foreach (TValue property in current.Values)
                if (!ReferenceEquals(property, expected[i++])) return false;
            return i == expected.Length;
        }
    }
}
