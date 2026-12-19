using HarmonyLib;
using Lidgren.Network;
using System.Net;

// Test process only. Bind the dedicated server to loopback before the peer starts.
public static class StartupHook
{
    public static void Initialize()
    {
        if (System.Environment.GetEnvironmentVariable("RA_STEP_PAIRS") == "1" && System.IO.File.Exists(".ra-isolated-lab"))
            StepPairs.Install();
        var target = AccessTools.Constructor(typeof(NetServer),new[]{typeof(NetPeerConfiguration)});
        new Harmony("ra.tests.loopback").Patch(target,prefix:new HarmonyMethod(typeof(StartupHook),nameof(Bind)));
    }
    public static void Bind(NetPeerConfiguration __0)
    {
        __0.DualStack=false;
        __0.LocalAddress=IPAddress.Loopback;
        __0.EnableUPnP=false;
        System.Console.WriteLine("[lab] loopback only");
        // Windows ignores redirected console input. Use the same queue and lock
        // as the native input thread. Only the local harness owns this pipe.
        var field = AccessTools.Field(AccessTools.TypeByName("Barotrauma.DebugConsole"), "QueuedCommands");
        new System.Threading.Thread(() =>
        {
            while (System.Console.ReadLine() is string cmd)
            {
                if (cmd == "ra-step-pairs") { StepPairs.Requested = true; continue; }
                var queue = (System.Collections.Generic.List<string>)field.GetValue(null);
                lock (queue) queue.Add(cmd);
            }
        }) { IsBackground=true }.Start();
    }
}
