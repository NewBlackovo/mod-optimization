using System;
using System.Linq;
using System.Reflection;
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;
using Lidgren.Network;

namespace RGStress
{
    // Diagnostic run only. Extra observations belong to the test harness, never
    // to the production item loop. Count a real Evaluate result before the
    // original game's timestamp cleanup or enqueue. No field or return writes.
    internal static class PositionProbe
    {
        private static Harmony probe;
        private static long total, early, zero, missing, future, elapsed, invalid, missingZero, infiniteResult;
        private static long inInventory, noBody;
        private static int reports;
        private static double next;
        internal static void Begin()
        {
            if (probe != null) return;
            var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("ReboundGuard.PositionIntervalShortcut")).Single(t => t != null);
            if (!(bool)type.GetField("branchInstalled", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null))
                throw new InvalidOperationException("Start with LabPositionEarlyOut=true");
            probe = new Harmony("rgstress.position.probe");
            probe.Patch(AccessTools.Method(type, "Evaluate"), postfix: new HarmonyMethod(typeof(PositionProbe), nameof(Observe)));
            next = NetTime.Now + 10;
            DebugConsole.NewMessage("[RGStress] position probe started (timings invalid)");
        }
        internal static void Dispose()
        {
            probe?.UnpatchSelf();
            probe = null;
        }
        public static void Observe(Item __0, Client __1, float __2, bool __result)
        {
            total++;
            if (__result) { early++; return; }
            float basis = __0.PositionUpdateInterval;
            if (__0.body == null) noBody++;
            if (__0.ParentInventory != null) inInventory++;
            if (float.IsPositiveInfinity(__2)) infiniteResult++;
            if (!(basis >= 0f) || float.IsPositiveInfinity(basis)) { invalid++; return; }
            bool found = __1.PositionUpdateLastSent.TryGetValue(__0, out float last);
            if (basis == 0f) { zero++; if (!found) missingZero++; return; }
            if (!found) missing++;
            else if (last > NetTime.Now) future++;
            else if (last <= NetTime.Now - basis) elapsed++;
            else invalid++;
        }
        internal static void Tick()
        {
            if (probe == null || NetTime.Now < next) return;
            next = NetTime.Now + 10;
            Console.WriteLine($"[probe]{++reports},{total},{early},{zero},{missing},{future},{elapsed},{invalid},{missingZero},{infiniteResult},{noBody},{inInventory}");
            total = early = zero = missing = future = elapsed = invalid = missingZero = infiniteResult = noBody = inInventory = 0;
        }
    }
}
