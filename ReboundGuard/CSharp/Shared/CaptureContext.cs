using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Barotrauma;

namespace ReboundGuard
{
    // Keep only value types. No reference to a game entity crosses the thread boundary.
    internal sealed class CaptureContext
    {
        internal struct Point
        {
            internal int Items, Characters, Events, Queue, Dropped, Corrections;
            internal double Jump, Error, Update, Draw, Network, Pause;
            internal long Allocated;
        }

        private readonly Point[] ring;
        private int next;
        private readonly string version;
        private readonly bool server;
        internal Point Pending;
        private long paused, allocated;

        internal CaptureContext(bool spike)
        {
            ring = new Point[spike ? CaptureBuffer.PreSpike + 1 + CaptureBuffer.PostSpike : CaptureBuffer.ManualCapacity];
            version = GameVersions.Current.ToString();
            server = GameVersions.IsServer;
            ResetInterval();
        }

        internal void BeginWork()
        {
            paused = GC.GetTotalPauseDuration().Ticks;
            allocated = GC.GetAllocatedBytesForCurrentThread();
        }

        internal void ResetInterval()
        {
            Pending = new Point { Events = -1, Queue = -1, Dropped = -1, Corrections = -1,
                Jump = double.NaN, Error = double.NaN, Update = double.NaN, Draw = double.NaN, Network = double.NaN };
        }

        internal void Save()
        {
            Pending.Pause = (GC.GetTotalPauseDuration().Ticks - paused) / (double)TimeSpan.TicksPerMillisecond;
            Pending.Allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            Pending.Items = Item.ItemList.Count;
            Pending.Characters = Character.CharacterList.Count;
            ring[next] = Pending;
            next = (next + 1) % ring.Length;
            ResetInterval();
        }

        // Both buffers append exactly once per accepted sample. Use the retained
        // count, including when an armed capture is stopped before triggering.
        internal Point At(int count, int i) => ring[(next + ring.Length - count + i) % ring.Length];

        private static string Number(int n) => n < 0 ? "N/A" : n.ToString(CultureInfo.InvariantCulture);
        private static string Format(double n) => n >= 0 ? n.ToString("F3", CultureInfo.InvariantCulture) : "N/A";

        internal string Summary(CaptureBuffer batch)
        {
            int n = batch.Count, peak = 0;
            var values = new double[n];
            double sum = 0;
            for (int i = 0; i < n; i++)
            {
                values[i] = batch.At(i).DurationMs;
                sum += values[i];
                if (values[i] > values[peak]) peak = i;
            }
            Point p = At(n, peak);
            Array.Sort(values);
            double Rank(int percent) => values[(n * percent - 1) / 100];
            string Low(int divisor)
            {
                if (n < divisor) return "N/A";
                int k = (n + divisor - 1) / divisor;
                double slow = 0;
                for (int i = n - k; i < n; i++) slow += values[i];
                return slow > 0 ? Format(1000 * k / slow) : "N/A";
            }
            string extra = server
                ? $"events={Number(p.Events)}, input max/drop={Number(p.Queue)}/{Number(p.Dropped)}, preceding network={Format(p.Network)} ms"
                : $"update/draw={Format(p.Update)}/{Format(p.Draw)} ms, corrections={Number(p.Corrections)}, max error={Format(p.Error)} sim";
            return $"RG {Plugin.ModVersion} / game {version} / {(server ? "simulation" : "client_frame")}/ {(batch.IsSpike ? "spike" : "manual")} n={n}" +
                $" | mean/P50/P95/P99 ms {Format(sum/n)}/{Format(Rank(50))}/{Format(Rank(95))}/{Format(Rank(99))}" +
                (server ? "" : $" | FPS avg/1%/0.1% {Format(sum > 0 ? 1000*n/sum : -1)}/{Low(100)}/{Low(1000)}") +
                $" | 峰值 / peak #{peak+1} {Format(values[n-1])} ms, GC pause={Format(p.Pause)} ms, alloc={p.Allocated} B, items={p.Items}, characters={p.Characters}, " + extra;
        }

        internal void Write(StreamWriter file, int count)
        {
            file.WriteLine("sample,items,characters,gc_pause_ms,thread_alloc_bytes,update_ms,draw_ms,preceding_network_ms,pending_events,input_queue_max,discarded_inputs,controlled_corrections,max_target_sim,max_ack_error_sim");
            Span<char> line = stackalloc char[512];
            for (int i = 0; i < count; i++)
            {
                Point p = At(count, i);
                if (!line.TryWrite(CultureInfo.InvariantCulture,
                    $"{i+1},{p.Items},{p.Characters},{p.Pause:F4},{p.Allocated},{p.Update:F4},{p.Draw:F4},{p.Network:F4},{p.Events},{p.Queue},{p.Dropped},{p.Corrections},{p.Jump:F4},{p.Error:F4}", out int written))
                    throw new InvalidDataException("Context row too long");
                file.WriteLine(line.Slice(0, written));
            }
        }
    }
}
