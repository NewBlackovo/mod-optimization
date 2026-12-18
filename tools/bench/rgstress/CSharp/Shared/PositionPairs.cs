using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Barotrauma;

namespace RGStress
{
    // Test only. Switch before GameServer.Update. Only advance the sequence
    // when the server actually visits items. Never hook ClientWriteIngame,
    // which would disable the optimisation's foreign-owner guard.
    internal static class PositionPairs
    {
        private struct Sample
        {
            public long Elapsed, Shortcuts, Computed, Early;
            public bool Enabled;
        }

        private static Sample[] samples;
        private static FieldInfo enabled, shortcuts, computed, exits;
        private static long begin, oldHits, oldComputed, oldEarly;
        private static int index, block = -1;
        private static bool measuring, current, original;
        private static readonly Random rng = new Random(512);
        private static bool reverse;
        private static long Read(FieldInfo field) => (long)field.GetValue(null);

        internal static void Begin(int count, bool batch=false)
        {
            if (samples != null || count < 4 || count > 10000 || count % 4 != 0)
                throw new ArgumentException("Use a multiple of 4 in [4,10000], one run per server");
            var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("ReboundGuard.PositionIntervalShortcut")).Single(t => t != null);
            var flags = BindingFlags.Static | BindingFlags.NonPublic;
            var settings = type.Assembly.GetType("ReboundGuard.Settings");
            enabled = settings.GetField(batch ? "BatchItemPositions" : "LabPositionEarlyOut");
            original = (bool)enabled.GetValue(null);
            if (batch && (!original || (bool)settings.GetField("VerifyBatchItemPositions").GetValue(null))) throw new InvalidOperationException("Enable batch mode without verification");
            if (!(bool)type.GetField(batch ? "batchInstalled" : "branchInstalled",flags).GetValue(null) ||
                (bool)settings.GetField("VerifyPositionIntervalShortcut").GetValue(null))
                throw new InvalidOperationException("Start with LabPositionEarlyOut=true, verification off");
            shortcuts = type.GetField("shortcuts",flags);
            computed = type.GetField("computed",flags);
            exits = type.GetField("earlyExits",flags);
            index = 0;
            begin = Stopwatch.GetTimestamp() + 16 * Stopwatch.Frequency;
            samples = new Sample[count];
            DebugConsole.NewMessage("[RGStress] paired start count=" + count + " warmup_s=16 seed=512");
        }

        internal static void BeginMissing(int count)
        {
            Begin(count);
            var settings = enabled.DeclaringType;
            enabled = settings.GetField("LabPositionUnrecorded");
            original = (bool)enabled.GetValue(null);
            if (!original) throw new InvalidOperationException("Start with LabPositionUnrecorded=true");
            exits = shortcuts.DeclaringType.GetField("unrecorded",BindingFlags.Static | BindingFlags.NonPublic);
            DebugConsole.NewMessage("[RGStress] paired unrecorded");
        }

        private static long started;
        public static void Before()
        {
            NetworkPairs.Before();
            if (samples == null || index >= samples.Length || Stopwatch.GetTimestamp() < begin) return;
            if (index / 4 != block) { block = index / 4; reverse = rng.Next(2) == 0; }
            current = ((index % 4 == 1 || index % 4 == 2) != reverse);
            enabled.SetValue(null,current);
            oldHits = Read(shortcuts);
            oldComputed = Read(computed);
            oldEarly = Read(exits);
            measuring = true;
            started = Stopwatch.GetTimestamp();
        }

        public static void After()
        {
            NetworkPairs.After();
            if (!measuring) return;
            long elapsed = Stopwatch.GetTimestamp() - started;
            measuring = false;
            long hits = Read(shortcuts)-oldHits, work = Read(computed)-oldComputed;
            if (hits+work==0) return;
            samples[index++] = new Sample { Enabled=current, Elapsed=elapsed, Shortcuts=hits, Computed=work, Early=Read(exits)-oldEarly };
            if (index != samples.Length) return;
            enabled.SetValue(null,original);
            // Deferred output. No per-tick logging in the measured block.
            Console.WriteLine("[pairs]mode,ticks,hits,computed," + (exits.Name=="unrecorded" ? "unrecorded" : "early") + ",frequency");
            foreach (var s in samples)
                Console.WriteLine("[pairs]" + (s.Enabled ? "B" : "A") + "," + s.Elapsed + "," + s.Shortcuts + "," + s.Computed + "," + s.Early + "," + Stopwatch.Frequency);
            DebugConsole.NewMessage("[RGStress] paired complete count=" + index);
        }
    }
}
