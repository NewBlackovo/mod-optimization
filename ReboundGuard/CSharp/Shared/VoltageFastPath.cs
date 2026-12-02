using System.Collections.Generic;
using System.Reflection;
using Barotrauma.Items.Components;
using HarmonyLib;

namespace ReboundGuard
{
    // Powered.Voltage is read many times per tick (UpdatePower, HasPower, RelativeVoltage,
    // status-effect conditionals). For power-out devices it evaluates powerOuts.Any(),
    // Where(...).Any() and Average(...): two iterator allocations per read. This prefix is
    // the same algorithm without LINQ: same branch order, same connection order, and the same
    // double accumulation Enumerable.Average(float) uses, so results are bit-identical.
    // (Power grid *parallelization* was evaluated and rejected: UpdatePower calls virtual
    // GetCurrentPowerConsumption/GridResolved that can send signals or run Lua patches.)
    internal static class VoltageFastPath
    {
        private static readonly string[] Audited =
        {
            "727DC961A8FAC8662A31F94D29A09D902AEFCB2AA6D80FE0A21F05DDD412818D", // 1.15.33.2 server win
            "06562CED7BCCEDEFD4DA7B0634FD9CED7EA4B7BFADB293C95576CE05B857A938", // 1.15.33.2 server linux
            "SE048F554189152B503FCB0D8DF1C108DC558E935D8376DA4B9DF392ECB9A6A8E", // semantic (client/server 1.15.33.2)
            "SFC8165C45F54E806269688140A1D718E7515F1A336AD38771FCB3D36BFA1FEFC", // semantic (client/server 1.15.33.2)
        };
        private static bool installed;
        private static long fastReads;

        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.AllocationFreeVoltage)) return;
            MethodInfo getter = AccessTools.PropertyGetter(typeof(Powered), "Voltage");
            if (!Fingerprints.Matches(getter, Audited) || PatchSafety.HasForeignPatch(getter))
            { Plugin.Log("voltage fast path not installed: unaudited Powered.Voltage (" + GameVersions.Role + ") " + Fingerprints.Of(getter)); return; }
            Plugin.TryInstall("voltage fast path", () =>
            {
                harmony.Patch(getter, prefix: new HarmonyMethod(typeof(VoltageFastPath), nameof(BeforeVoltage)));
                installed = true;
                Plugin.Log("voltage fast path installed: allocation-free Powered.Voltage");
            });
        }

        private static bool BeforeVoltage(Powered __instance, ref float __result)
        {
            if (!Settings.AllocationFreeVoltage) return true;
            fastReads++;
            if (__instance.PoweredByTinkering) { __result = 1.0f; return false; }
            if (__instance.powerIn != null)
            {
                if (__instance.powerIn.Grid != null) { __result = __instance.powerIn.Grid.Voltage; return false; }
            }
            else
            {
                List<Connection> outs = __instance.powerOuts;
                if (outs.Count > 0)
                {
                    double sum = 0; long count = 0;
                    foreach (Connection connection in outs)
                    {
                        if (connection.Grid == null) continue;
                        sum += connection.Grid.Voltage; count++;
                    }
                    if (count > 0) { __result = (float)(sum / count); return false; }
                }
            }
            if (__instance is PowerTransfer && __instance.item.Condition <= 0.0f) { __result = 0.0f; return false; }
            __result = __instance.PowerConsumption <= 0.0f ? 1.0f : __instance.voltage;
            return false;
        }

        internal static string Report()
        {
            MetricsCsv.Record("voltage_fast_reads", fastReads);
            string text = "voltage fast path: installed=" + installed + "; reads=" + fastReads;
            fastReads = 0;
            return text;
        }
        internal static void Reset() { installed = false; fastReads = 0; }
    }
}
