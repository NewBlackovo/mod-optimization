// Summarize a dotnet-trace (dotnet-sampled-thread-time + gc-verbose) capture.
// args: <trace.nettrace> [threadFilterSubstring] [topN]
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;

string path = args[0];
int top = args.Length > 2 ? int.Parse(args[2]) : 40;
string etlx = TraceLog.CreateFromEventPipeDataFile(path, null, new TraceLogOptions { ContinueOnError = true });
using var log = new TraceLog(etlx);
var samplesByThread = new Dictionary<int, int>();
var inclusive = new Dictionary<int, Dictionary<string, int>>();
var exclusive = new Dictionary<int, Dictionary<string, int>>();
var allocByType = new Dictionary<string, double>();
var allocBySite = new Dictionary<string, double>();
var allocStackMain = new Dictionary<string, double>();
double allocTotal = 0;
static string Frame(TraceCallStack s) { var m = s.CodeAddress.FullMethodName; return string.IsNullOrEmpty(m) ? s.CodeAddress.ModuleName + "!?" : m; }
static bool Skip(string f) => f.StartsWith("System.") || f.StartsWith("Microsoft.") || f.Contains("!?") || f.StartsWith("DynamicClass") || f.StartsWith("Interop");
foreach (var ev in log.Events)
{
    var stack = ev.CallStack();
    if (ev.ProviderName == "Microsoft-DotNETCore-SampleProfiler" && stack != null)
    {
        int tid = ev.ThreadID;
        samplesByThread[tid] = samplesByThread.GetValueOrDefault(tid) + 1;
        var inc = inclusive.TryGetValue(tid, out var d1) ? d1 : inclusive[tid] = new();
        var exc = exclusive.TryGetValue(tid, out var d2) ? d2 : exclusive[tid] = new();
        string leaf = Frame(stack);
        exc[leaf] = exc.GetValueOrDefault(leaf) + 1;
        var seen = new HashSet<string>();
        for (var s = stack; s != null; s = s.Caller) { var f = Frame(s); if (seen.Add(f)) inc[f] = inc.GetValueOrDefault(f) + 1; }
    }
    else if (ev is GCAllocationTickTraceData a)
    {
        double bytes = a.AllocationAmount64;
        allocTotal += bytes;
        allocByType[a.TypeName ?? "?"] = allocByType.GetValueOrDefault(a.TypeName ?? "?") + bytes;
        if (stack != null)
        {
            // First non-framework frame = the game/mod code responsible for the allocation.
            string site = "?"; for (var s = stack; s != null; s = s.Caller) { var f = Frame(s); if (!Skip(f)) { site = f; break; } }
            allocBySite[site] = allocBySite.GetValueOrDefault(site) + bytes;
            var chain = new List<string>(); for (var s = stack; s != null && chain.Count < 6; s = s.Caller) { var f = Frame(s); if (!Skip(f)) chain.Add(f.Length > 70 ? f[..70] : f); }
            string key = string.Join(" <- ", chain);
            allocStackMain[key] = allocStackMain.GetValueOrDefault(key) + bytes;
        }
    }
}
double seconds = log.SessionDuration.TotalSeconds;
int main = inclusive.Where(p => p.Value.Keys.Any(k => (k.Contains("GameScreen") && k.Contains("Update")))).OrderByDescending(p => p.Value.Where(k => (k.Key.Contains("GameScreen") && k.Key.Contains("Update"))).Sum(k => k.Value)).Select(p => p.Key).FirstOrDefault(-1);
Console.WriteLine($"duration={seconds:F1}s threads={samplesByThread.Count} main_thread={main} main_samples={samplesByThread.GetValueOrDefault(main)}");
if (main >= 0)
{
    int total = samplesByThread[main];
    int busy = total - exclusive[main].Where(p => p.Key.Contains("Thread.Sleep") || p.Key.Contains("Wait")).Sum(p => p.Value);
    Console.WriteLine($"main busy samples={busy} ({100.0 * busy / total:F1}% of main thread)");
    Console.WriteLine("--- main thread inclusive (% of busy) ---");
    foreach (var p in inclusive[main].Where(p => !p.Key.StartsWith("System.Threading") && !p.Key.Contains("!?")).OrderByDescending(p => p.Value).Take(top))
        Console.WriteLine($"{100.0 * p.Value / busy,6:F1}%  {(p.Key.Length > 150 ? p.Key[..150] : p.Key)}");
}
Console.WriteLine($"--- allocations: total~{allocTotal / 1048576 / seconds:F1} MB/s (sampled) ---");
foreach (var p in allocByType.OrderByDescending(p => p.Value).Take(15)) Console.WriteLine($"{p.Value / allocTotal * 100,6:F1}%  {p.Key}");
Console.WriteLine("--- allocation sites (first non-framework frame) ---");
foreach (var p in allocBySite.OrderByDescending(p => p.Value).Take(25)) Console.WriteLine($"{p.Value / allocTotal * 100,6:F1}%  {(p.Key.Length > 150 ? p.Key[..150] : p.Key)}");
Console.WriteLine("--- allocation chains ---");
foreach (var p in allocStackMain.OrderByDescending(p => p.Value).Take(12)) Console.WriteLine($"{p.Value / allocTotal * 100,6:F1}%  {p.Key}");
