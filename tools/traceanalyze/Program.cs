// Summarize a dotnet-trace (dotnet-sampled-thread-time + gc-verbose) capture.
// args: <trace.nettrace> [threadFilterSubstring] [topN] [focus1;focus2;...]
// Focus frames (substring match): prints the direct callees and callers of each focus frame
// on the main thread, as a share of all main-thread samples that contain the focus frame.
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
string[] focus = args.Length > 3 ? args[3].Split(';', StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>();
var focusTotal = new Dictionary<(int, string), int>();
var focusCallees = new Dictionary<(int, string), Dictionary<string, int>>();
var focusCallers = new Dictionary<(int, string), Dictionary<string, int>>();
var allocBySite = new Dictionary<string, double>();
var allocStackMain = new Dictionary<string, double>();
double allocTotal = 0;
static string Frame(TraceCallStack s) { var m = s.CodeAddress.FullMethodName; return string.IsNullOrEmpty(m) ? s.CodeAddress.ModuleName + "!?" : m; }
static bool Skip(string f) => f.StartsWith("System.") || f.StartsWith("Microsoft.") || f.Contains("!?") || f.StartsWith("DynamicClass") || f.StartsWith("Interop");
// Sampling itself suspends the runtime. Only report complete GC-related
// suspension brackets. Concurrent GC work can extend beyond a bracket.
var gcRows = new List<string>();
double suspendStart = -1, suspendEnd = -1;
string suspension = "", collection = "";
int unrelated = 0, incomplete = 0;
foreach (var ev in log.Events)
{
    if (ev is GCSuspendEETraceData begin)
    {
        if (suspendStart >= 0) incomplete++;
        suspendStart = suspendEnd = -1;
        if (begin.Reason is not (GCSuspendEEReason.SuspendForGC or GCSuspendEEReason.SuspendForGCPrep))
        {
            unrelated++;
            continue;
        }
        suspension = begin.Reason.ToString();
        collection = "no collection start inside bracket";
        suspendStart = ev.TimeStampRelativeMSec;
    }
    else if (ev.EventName == "GC/SuspendEEStop" && suspendStart >= 0) suspendEnd = ev.TimeStampRelativeMSec;
    else if (ev is GCStartTraceData gs && suspendStart >= 0)
        collection = $"gen{gs.Depth} {gs.Type} {gs.Reason}";
    else if (ev.EventName == "GC/RestartEEStop" && suspendStart >= 0)
    {
        double end = ev.TimeStampRelativeMSec;
        if (suspendEnd >= suspendStart && end >= suspendEnd)
            gcRows.Add($"t={suspendStart / 1000:F4}s {suspension} {collection} total={end - suspendStart:F3}ms suspend={suspendEnd - suspendStart:F3}ms");
        else incomplete++;
        suspendStart = suspendEnd = -1;
    }
}
if (suspendStart >= 0) incomplete++;
Console.WriteLine($"non-GC suspensions excluded={unrelated} incomplete GC brackets={incomplete}");
var previous = new Dictionary<int, double>();
var maxGap = new Dictionary<int, double>();
foreach (var ev in log.Events)
{
    var stack = ev.CallStack();
    if (ev.ProviderName == "Microsoft-DotNETCore-SampleProfiler" && stack != null)
    {
        int tid = ev.ThreadID;
        double stamp = ev.TimeStampRelativeMSec;
        if (previous.TryGetValue(tid, out double before))
            maxGap[tid] = Math.Max(maxGap.GetValueOrDefault(tid), stamp - before);
        previous[tid] = stamp;
        samplesByThread[tid] = samplesByThread.GetValueOrDefault(tid) + 1;
        var inc = inclusive.TryGetValue(tid, out var d1) ? d1 : inclusive[tid] = new();
        var exc = exclusive.TryGetValue(tid, out var d2) ? d2 : exclusive[tid] = new();
        string leaf = Frame(stack);
        exc[leaf] = exc.GetValueOrDefault(leaf) + 1;
        var seen = new HashSet<string>();
        for (var s = stack; s != null; s = s.Caller) { var f = Frame(s); if (seen.Add(f)) inc[f] = inc.GetValueOrDefault(f) + 1; }
        foreach (string fx in focus)
        {
            // Outermost occurrence of the focus frame: its callee (one frame deeper) and caller.
            TraceCallStack hit = null, below = null, prev = null;
            for (var s = stack; s != null; prev = s, s = s.Caller) if (Frame(s).Contains(fx)) { hit = s; below = prev; }
            if (hit == null) continue;
            var key = (tid, fx);
            focusTotal[key] = focusTotal.GetValueOrDefault(key) + 1;
            string callee = below == null ? "(self)" : Frame(below), caller = hit.Caller == null ? "(root)" : Frame(hit.Caller);
            var ce = focusCallees.TryGetValue(key, out var c1) ? c1 : focusCallees[key] = new();
            var cr = focusCallers.TryGetValue(key, out var c2) ? c2 : focusCallers[key] = new();
            ce[callee] = ce.GetValueOrDefault(callee) + 1; cr[caller] = cr.GetValueOrDefault(caller) + 1;
        }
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
if (gcRows.Count > 0) { Console.WriteLine($"--- GC pauses ({gcRows.Count}) ---"); foreach (var r in gcRows) Console.WriteLine(r); }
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
if (main >= 0)
{
    int update = inclusive[main].Where(p => p.Key.Contains("GameScreen") && p.Key.Contains("Update")).Select(p => p.Value).DefaultIfEmpty(0).Max();
    Console.WriteLine($"GameScreen.Update samples={update} max_main_sample_gap_ms={maxGap.GetValueOrDefault(main):F2} (sample counts are not durations)");
    Console.WriteLine("--- main thread leaf samples ---");
    foreach (var p in exclusive[main].OrderByDescending(p => p.Value).Take(top))
        Console.WriteLine($"{p.Value,7}  {(p.Key.Length > 150 ? p.Key[..150] : p.Key)}");
    foreach (string fx in focus)
    {
        int n = focusTotal.GetValueOrDefault((main, fx));
        Console.WriteLine($"--- focus '{fx}': {n} samples = {100.0 * n / samplesByThread[main]:F1}% of main thread samples ---");
        if (n == 0) continue;
        foreach (var p in focusCallees[(main, fx)].OrderByDescending(p => p.Value).Take(14)) Console.WriteLine($"   callee {100.0 * p.Value / n,5:F1}%  {(p.Key.Length > 140 ? p.Key[..140] : p.Key)}");
        foreach (var p in focusCallers[(main, fx)].OrderByDescending(p => p.Value).Take(6)) Console.WriteLine($"   caller {100.0 * p.Value / n,5:F1}%  {(p.Key.Length > 140 ? p.Key[..140] : p.Key)}");
    }
}
Console.WriteLine($"--- allocations: total~{allocTotal / 1048576 / seconds:F1} MB/s (sampled) ---");
foreach (var p in allocByType.OrderByDescending(p => p.Value).Take(15)) Console.WriteLine($"{p.Value / allocTotal * 100,6:F1}%  {p.Key}");
Console.WriteLine("--- allocation sites (first non-framework frame) ---");
foreach (var p in allocBySite.OrderByDescending(p => p.Value).Take(25)) Console.WriteLine($"{p.Value / allocTotal * 100,6:F1}%  {(p.Key.Length > 150 ? p.Key[..150] : p.Key)}");
Console.WriteLine("--- allocation chains ---");
foreach (var p in allocStackMain.OrderByDescending(p => p.Value).Take(12)) Console.WriteLine($"{p.Value / allocTotal * 100,6:F1}%  {p.Key}");
