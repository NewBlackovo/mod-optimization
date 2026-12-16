using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;

namespace ReboundGuard
{
    // Only the thread starting this recording may mutate its stack. Export
    // owns the detached instance. No worker touches live game data.
    internal sealed class CaptureTree
    {
        private const int Capacity = 512, MaxDepth = 48;
        private readonly int owner = Environment.CurrentManagedThreadId;
        private readonly Dictionary<(int parent, MethodBase method), int> ids = new(Capacity);
        private struct Totals
        {
            internal int Parent, Calls, Faults;
            internal string Name;
            internal long Total, Self, Peak, Bytes;
        }
        private struct Frame { internal int Id; internal long Children; }
        private readonly Totals[] nodes = new Totals[Capacity + 1];
        // Stage a root and its descendants together. A recording boundary
        // through an open root cannot commit orphan child time.
        private readonly Totals[] staging = new Totals[Capacity + 1];
        private readonly int[] touched = new int[Capacity];
        private int pending;
        private readonly Frame[] stack = new Frame[MaxDepth];
        private int depth, dropped;

        internal bool Enter(MethodBase method)
        {
            if (Environment.CurrentManagedThreadId != owner) return false;
            if (depth == MaxDepth) { dropped++; return false; }
            int parent = depth == 0 ? 0 : stack[depth - 1].Id;
            if (!ids.TryGetValue((parent, method), out int id))
            {
                if (ids.Count == Capacity) { dropped++; return false; }
                id = ids.Count + 1;
                ids.Add((parent, method), id);
                nodes[id].Name = method.DeclaringType.Name + "." + method.Name;
                nodes[id].Parent = parent;
            }
            stack[depth++] = new Frame { Id = id };
            return true;
        }

        internal void Leave(long ticks, long bytes, bool fault)
        {
            Frame frame = stack[--depth];
            ref Totals node = ref staging[frame.Id];
            if (node.Calls == 0) touched[pending++] = frame.Id;
            node.Calls++;
            if (fault) node.Faults++;
            node.Total += ticks;
            node.Self += Math.Max(0, ticks - frame.Children);
            node.Peak = Math.Max(node.Peak, ticks);
            node.Bytes += bytes;
            if (depth > 0) { stack[depth - 1].Children += ticks; return; }
            for (int j = 0; j < pending; j++)
            {
                int id = touched[j];
                ref Totals sum = ref nodes[id];
                ref Totals part = ref staging[id];
                sum.Total += part.Total;
                sum.Self += part.Self;
                sum.Peak = Math.Max(sum.Peak, part.Peak);
                sum.Calls += part.Calls;
                sum.Faults += part.Faults;
                sum.Bytes += part.Bytes;
                part = default;
            }
            pending = 0;
        }

        private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

        internal void Write(TextWriter writer)
        {
            writer.WriteLine("id,parent,method,calls,inclusive_ms,self_ms,mean_ms,max_ms,inclusive_bytes,faults,dropped,incomplete");
            for (int i = 1; i <= ids.Count; i++)
            {
                var n = nodes[i];
                writer.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "{0},{1},{2},{3},{4:F6},{5:F6},{6:F6},{7:F6},{8},{9},{10},{11}",
                    i,n.Parent,n.Name,n.Calls,Ms(n.Total),Ms(n.Self),Ms(n.Total)/Math.Max(1,n.Calls),
                    Ms(n.Peak),n.Bytes,n.Faults,dropped,depth));
            }
        }
    }
}
