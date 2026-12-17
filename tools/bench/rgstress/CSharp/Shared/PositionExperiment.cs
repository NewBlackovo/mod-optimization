using System;
using System.Linq;
using System.Reflection;
using Barotrauma;

namespace RGStress
{
    // Test-only, opt in after spawning the requested load. Switch on the
    // server thread as soon as each native metrics window completes.
    internal static class PositionExperiment
    {
        private static Func<int> windows;
        private static FieldInfo enabled, verify;
        private static int last, first;
        private static string plan;
        public static void Begin(string modes)
        {
            if (modes.Length == 0 || modes.Any(c => !"VAB".Contains(c))) throw new ArgumentException("VAB only");
            var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("ReboundGuard.MetricsCsv")).Single(t => t != null);
            windows = (Func<int>)type.GetProperty("Windows", BindingFlags.Static | BindingFlags.NonPublic).GetGetMethod(true).CreateDelegate(typeof(Func<int>));
            var settings = type.Assembly.GetType("ReboundGuard.Settings");
            enabled = settings.GetField("LabPositionEarlyOut");
            verify = settings.GetField("VerifyPositionIntervalShortcut");
            first = last = windows();
            plan = modes;
            DebugConsole.NewMessage("[RGStress] position plan "+plan+" after window "+(first+1));
        }
        public static void Tick()
        {
            if (plan == null || windows()==last) return;
            last = windows();
            int i = last-first-1;
            if (i>=plan.Length) { plan=null; return; }
            enabled.SetValue(null,plan[i]!='A');
            verify.SetValue(null,plan[i]=='V');
            DebugConsole.NewMessage("[RGStress] position window="+(last+1)+" mode="+plan[i]);
        }
    }
}
