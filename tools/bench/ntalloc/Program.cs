// Offline only. Never write arbitrary names, arguments, paths, or thread IDs to the result.
using System.Text.Json;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;

if (args.Length == 3 && args[2] == "cpu")
{
    CoreCpu.Export(args[0], args[1]);
    return;
}

if (args.Length != 3) throw new ArgumentException("trace.nettrace run.csv step");
int tick = int.Parse(args[2]);
var rows = File.ReadAllLines(args[1]);
if (tick < 1 || tick > 600 || rows.Length != 601) throw new InvalidDataException("Invalid tick window");
var row = rows[tick].Split(',');
if (int.Parse(row[0]) != tick) throw new InvalidDataException("Invalid tick number");
double expected = 1000.0 * long.Parse(row[1]) / long.Parse(row[2]);
if (!double.IsFinite(expected) || expected <= 0) throw new InvalidDataException("Invalid interval");

using var trace = new TraceLog(TraceLog.CreateFromEventPipeDataFile(args[0]));
const string moon = "MoonSharp.Interpreter.";
const string vm = moon + "Execution.VM.Processor.";
string[] types = {moon+"DynValue", moon+"DynValue[]", moon+"Execution.VM.CallStackItem",
    moon+"UserData", moon+"CallbackFunction", moon+"CallbackArguments", moon+"ScriptExecutionContext",
    "System.Reflection.RuntimeAssembly[]"};
string[] leaves = {vm+"Internal_ExecCall", vm+"Processing_Loop", vm+"ExecIndex", vm+"ExecEq",
    moon+"DynValue.NewBoolean", moon+"Interop.Converters.ClrToScriptConversions.ObjectToDynValue",
    moon+"CoreLib.ErrorHandlingModule.SetErrorHandlerStrategy"};
int owner = -1, hits = 0;
double begin = -1, end = -1;
var buckets = new SortedDictionary<string,int>();
foreach (var e in trace.Events)
{
    if (e.ProviderName == "RA-NT-Lab" && e.EventName == "Boundary")
    {
        int boundary = Convert.ToInt32(e.PayloadValue(0));
        if (boundary == tick-1 && begin < 0)
        {
            begin = e.TimeStampRelativeMSec;
            owner = e.ThreadID;
        }
        else if (boundary == tick && begin >= 0 && end < 0 && e.ThreadID == owner)
            end = e.TimeStampRelativeMSec;
        else if (boundary == tick || boundary == tick-1 || (begin >= 0 && end < 0))
            throw new InvalidDataException("Ambiguous trace boundary");
    }
    if (begin < 0 || end >= 0 || e.ThreadID != owner || e is not GCAllocationTickTraceData a) continue;
    hits++;
    var type = types.Contains(a.TypeName) ? a.TypeName : "other";
    string leaf = "unknown";
    for (var frame = e.CallStack(); frame != null; frame = frame.Caller)
    {
        string method = frame.CodeAddress.Method?.FullMethodName?.Split('(')[0];
        if (method == null) continue;
        leaf = leaves.Contains(method) ? method : "other";
        break;
    }
    var key = type + "/" + leaf;
    buckets[key] = buckets.GetValueOrDefault(key) + 1;
}
double span = end-begin;
if (begin < 0 || end < 0 || hits == 0 || Math.Abs(span-expected) > 1)
    throw new InvalidDataException("Missing or mismatched interval");
Console.WriteLine(JsonSerializer.Serialize(new {
    tick, interval_ms = expected, trace_ms = Math.Round(span, 6), trace_events_lost = trace.EventsLost,
    samples = hits, sampled_type_and_first_resolved_frame = buckets
}, new JsonSerializerOptions { WriteIndented = true }));
