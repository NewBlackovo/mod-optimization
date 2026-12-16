using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace ReboundGuard
{
    internal sealed class CaptureBuffer
    {
        internal const int PreSpike = 120;
        internal const int PostSpike = 60;
        internal const int ManualCapacity = 8192;

        [Flags]
        internal enum SampleFlags { None = 0, Trigger = 1, Mark = 2 }

        internal readonly struct Sample
        {
            internal readonly long Timestamp;
            internal readonly double DurationMs, SimulatedMs;
            internal readonly int Collections;
            internal readonly SampleFlags Flags;
            internal Sample(long timestamp, double durationMs, double simulatedMs, int collections, SampleFlags flags)
            {
                Timestamp = timestamp;
                DurationMs = durationMs;
                SimulatedMs = simulatedMs;
                Collections = collections;
                Flags = flags;
            }
        }

        private readonly Sample[] samples;
        private readonly double threshold;
        private int first, remainingAfterTrigger;
        internal int Count { get; private set; }
        internal bool Triggered { get; private set; }
        internal bool IsSpike => threshold > 0;

        internal CaptureBuffer(double threshold = 0)
        {
            this.threshold = threshold;
            samples = new Sample[IsSpike ? PreSpike + 1 + PostSpike : ManualCapacity];
        }

        // A spike retains the previous 120 entries, the triggering entry and up to
        // 60 following entries. Manual captures stop rather than overwriting data.
        internal bool Add(long timestamp, double durationMs, double simulatedMs, int collections, bool marked)
        {
            if (Count == samples.Length || Triggered && remainingAfterTrigger == 0) return true;

            var flags = marked ? SampleFlags.Mark : SampleFlags.None;
            if (IsSpike && !Triggered)
            {
                if (durationMs >= threshold)
                {
                    flags |= SampleFlags.Trigger;
                    Triggered = true;
                    remainingAfterTrigger = PostSpike;
                }
                else if (Count == PreSpike)
                {
                    first = (first + 1) % samples.Length;
                    Count--;
                }
            }
            else if (Triggered)
            {
                remainingAfterTrigger--;
            }

            samples[(first + Count) % samples.Length] = new Sample(timestamp, durationMs, simulatedMs, collections, flags);
            Count++;
            return IsSpike ? Triggered && remainingAfterTrigger == 0 : Count == samples.Length;
        }

        internal void WriteCsv(StreamWriter file, long anchor, DateTime utc, string stream)
        {
            file.WriteLine("sample,utc,source,duration_ms,simulated_ms,gc_collections,flags");
            // Two finite double values in F4 may each need 315 characters.
            // Reuse one row on the export worker, including across ring wrap.
            Span<char> line = stackalloc char[768];
            for (int i = 0; i < Count; i++)
            {
                var row = At(i);
                DateTime time = utc.Add(Stopwatch.GetElapsedTime(anchor, row.Timestamp));
                string flags = row.Flags switch
                {
                    CaptureBuffer.SampleFlags.Trigger => "trigger",
                    CaptureBuffer.SampleFlags.Mark => "mark",
                    CaptureBuffer.SampleFlags.Trigger | CaptureBuffer.SampleFlags.Mark => "trigger|mark",
                    _ => "",
                };
                int written;
                bool formatted = double.IsFinite(row.SimulatedMs)
                    ? line.TryWrite(CultureInfo.InvariantCulture, $"{i + 1},{time:o},{stream},{row.DurationMs:F4},{row.SimulatedMs:F4},{row.Collections},{flags}", out written)
                    : line.TryWrite(CultureInfo.InvariantCulture, $"{i + 1},{time:o},{stream},{row.DurationMs:F4},,{row.Collections},{flags}", out written);
                if (!formatted) throw new InvalidDataException("Capture row too long");
                file.WriteLine(line.Slice(0, written));
            }
        }

        internal Sample At(int index) => samples[(first + index) % samples.Length];
    }
}
