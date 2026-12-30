using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using System.Text.Json;

// Offline EventPipe. A sample can include multiple systems, never sum inclusive bins.
internal static class CoreCpu
{
    public static void Export(string file, string sample)
    {
        const int first = 101, last = 500;
        var rows = File.ReadAllLines(sample);
        if (rows.Length != 601) throw new InvalidDataException("Wrong sample size");
        using var trace = new TraceLog(TraceLog.CreateFromEventPipeDataFile(file));
        int owner = -1, slot = -1, managed = 0, external = 0, unresolved = 0;
        double previous = -1, span = 0, expected = 0, maxError = 0;
        int jittered = 0;
        string[] names = {"Item.Update","CharacterHealth.Update","AICharacter.Update",
            "StatusEffect.UpdateAll","StatusEffect.Apply","Item.SendSignal","ItemContainer.Update",
            "World.Step","World.Solve","ContactSolver.SolveVelocityConstraints","GameServer.Update","GameScreen.Update"};
        var counts = names.Concat(new[]{"Neurotrauma","LuaCs","Farseer","ItemsWithLuaCs","SignalsWithLuaCs","ItemsOrPhysics"}).ToDictionary(k=>k,_=>0);
        var seen = new HashSet<string>();
        foreach (var e in trace.Events)
        {
            if (e.ProviderName == "RA-NT-Lab" && e.EventName == "Boundary")
            {
                int tick = Convert.ToInt32(e.PayloadValue(0));
                if (tick < first-1) continue;
                if (slot < 0) owner = e.ThreadID;
                if ((slot < 0 ? tick != first-1 : tick != slot) || e.ThreadID != owner)
                    throw new InvalidDataException("Discontinuous CPU window");
                if (tick >= first)
                {
                    var fields = rows[tick].Split(',');
                    double ms = e.TimeStampRelativeMSec-previous;
                    if (int.Parse(fields[0]) != tick || long.Parse(fields[2]) != 1000000000 || ms <= 0)
                        throw new InvalidDataException("CSV mismatch");
                    double csv = long.Parse(fields[1])/1e6;
                    if (csv <= 0) throw new InvalidDataException("Invalid sample");
                    expected += csv;
                    span += ms;
                    double error = Math.Abs(ms-csv);
                    maxError = Math.Max(error, maxError);
                    if (error > 1) jittered++;
                }
                slot = tick+1;
                previous = e.TimeStampRelativeMSec;
                if (tick == last) break;
                continue;
            }
            if (slot < first || e.ThreadID != owner || e.ProviderName != "Microsoft-DotNETCore-SampleProfiler"
                || e.EventName != "Thread/Sample") continue;
            if (e.PayloadValue(0)?.ToString() != "Managed") { external++; continue; }
            managed++;
            seen.Clear();
            bool resolved = false;
            for (var frame=e.CallStack(); frame!=null; frame=frame.Caller)
            {
                var method = frame.CodeAddress.Method;
                if (method == null) continue;
                resolved = true;
                string module = frame.CodeAddress.ModuleName ?? "";
                if (module.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)) module = module[..^4];
                if (module == "Neurotrauma") seen.Add("Neurotrauma");
                if (module == "LuaCsForBarotraumaPluginServer") seen.Add("LuaCs");
                if (module == "Farseer.NetStandard") seen.Add("Farseer");
                string name = method.FullMethodName.Split('(')[0];
                foreach (string key in names)
                    if (name.EndsWith("."+key,StringComparison.Ordinal) ||
                        name.Contains("."+key.Replace(".","::")+">",StringComparison.Ordinal))
                        seen.Add(key);
            }
            if (seen.Contains("Item.Update") && seen.Contains("LuaCs")) seen.Add("ItemsWithLuaCs");
            if (seen.Contains("Item.SendSignal") && seen.Contains("LuaCs")) seen.Add("SignalsWithLuaCs");
            if (seen.Contains("Item.Update") || seen.Contains("World.Step")) seen.Add("ItemsOrPhysics");
            if (!resolved) unresolved++;
            foreach (var key in seen) counts[key]++;
        }
        // WriteEvent follows Stopwatch sampling. Scheduling between them can shift time
        // between adjacent ticks. Only export the complete window, never an individual tick.
        if (Math.Abs(span-expected) > 1 || jittered > (last-first+1)/20)
            throw new InvalidDataException($"CSV mismatch window={span-expected} jittered={jittered} max={maxError}");
        if (slot != last+1 || managed == 0 || counts["GameScreen.Update"] == 0)
            throw new InvalidDataException("Incomplete CPU profile");
        Console.WriteLine(JsonSerializer.Serialize(new {
            first,last,ms=Math.Round(span,3),csv_ms=Math.Round(expected,3),jittered,
            max_interval_error_ms=Math.Round(maxError,4),managed,external,unresolved,
            trace_events_lost=trace.EventsLost, inclusive_managed_samples=counts
        }, new JsonSerializerOptions { WriteIndented=true }));
    }
}
