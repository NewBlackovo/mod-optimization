using System;
using System.Collections;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using HarmonyLib;

// Disposable process only. Count the outermost Lua bridge call on the simulation thread.
// Resolve source metadata after the final interval, never read script text.
internal static class CallbackProbe
{
    [EventSource(Name="RA-NT-Lab")]
    sealed class StepSource : EventSource
    {
        [Event(1)]
        public void Boundary(int tick) => WriteEvent(1, tick);
    }
    static StepSource trace;

    internal struct Row
    {
        internal long Calls, Bytes, Duration, Largest, LargestDuration;
        internal object Source;
        internal BridgeCosts.Totals Costs;
    }
    static Row[] rows;
    static int owner, depth, slot = -1;
    static System.Reflection.MethodBase active;
    static long start, allocated;

    internal static void Install(int steps)
    {
        var assemblies = AppDomain.CurrentDomain.GetAssemblies().Where(a =>
            a.GetName().Name == "LuaCsForBarotraumaPluginServer").ToArray();
        var methods = assemblies.Select(a => a.GetType("Barotrauma.LuaCs.LuaScriptManagementService", false)?
            .GetMethod("CallFunctionSafe", AccessTools.all, null, new[]{typeof(object), typeof(object[])}, null))
            .Where(m => m != null && !m.IsStatic && m.ReturnType.FullName == "MoonSharp.Interpreter.DynValue")
            .Distinct().ToArray();
        Console.WriteLine($"RA_NT_HOOK assemblies={assemblies.Length} targets={methods.Length}");
        if (methods.Length == 0 || methods.Select(m => m.Module.ModuleVersionId).Distinct().Count() != 1)
        {
            Console.WriteLine("RA_NT_HOOK incompatible");
            return;
        }
        if (Environment.GetEnvironmentVariable("RA_NT_TRACE") == "1") trace = new StepSource();
        rows = new Row[steps];
        owner = Environment.CurrentManagedThreadId;
        var harmony = new Harmony("local.ra.ntcs.callbacks");
        BridgeCosts.Install(harmony, methods);
        foreach (var method in methods)
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(CallbackProbe), nameof(Begin)),
                finalizer: new HarmonyMethod(typeof(CallbackProbe), nameof(End)));
    }

    internal static void Boundary(int index)
    {
        if (rows == null) return;
        if (depth != 0 || Environment.CurrentManagedThreadId != owner)
            throw new InvalidOperationException("Invalid Lua sampling boundary");
        trace?.Boundary(index);
        slot = index == rows.Length ? -1 : index;
    }

    static void Begin()
    {
        if (Environment.CurrentManagedThreadId != owner || slot < 0 || depth++ != 0) return;
        BridgeCosts.Begin();
        MemberProbe.Begin();
        allocated = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
    }

    static void End(object __0, System.Reflection.MethodBase __originalMethod)
    {
        if (Environment.CurrentManagedThreadId != owner || slot < 0 || --depth != 0) return;
        active = __originalMethod;
        var costs = BridgeCosts.End();
        long dt = Stopwatch.GetTimestamp() - start;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        MemberProbe.End(slot,bytes);
        ref var row = ref rows[slot];
        row.Calls++;
        row.Bytes += bytes;
        row.Duration += dt;
        if (bytes <= row.Largest) return;
        row.Largest = bytes;
        row.LargestDuration = dt;
        row.Source = __0;
        row.Costs = costs;
    }

    static object Get(object o, string key) =>
        AccessTools.Field(o.GetType(), key)?.GetValue(o) ?? AccessTools.Property(o.GetType(), key)?.GetValue(o);

    static (long package, int entry) Identify(object o)
    {
        int entry = -1;
        if (o == null) return (0, entry);
        try
        {
            if (o.GetType().FullName == "MoonSharp.Interpreter.DynValue") o = Get(o, "m_Object");
            if (o?.GetType().FullName != "MoonSharp.Interpreter.Closure") return (0, entry);
            entry = (int)Get(o, "EntryPointByteCodeLocation");
            object script = Get(o, "OwnerScript");
            var code = (IList)Get(Get(script, "m_ByteCode"), "Code");
            var source = Get(code[entry], "SourceCodeRef");
            int id = (int)Get(source, "SourceIdx");
            var file = ((IList)Get(script, "m_Sources"))[id];
            var name = ((string)Get(file, "Name")).Replace('\\','/');
            var m = Regex.Match(name, @"(?:^|/)LocalMods/([0-9]{10})/", RegexOptions.IgnoreCase);
            return (m.Success ? long.Parse(m.Groups[1].Value) : 0, entry);
        }
        catch (Exception) { return (0, entry); } // Missing debug metadata is not evidence of ownership.
    }

    internal static void FinishTrace()
    {
        // A private process must survive long enough for EventPipe to collect method metadata.
        if (trace == null) return;
        for (int i=0; i<900 && trace.IsEnabled(); i++) System.Threading.Thread.Sleep(100);
        System.Threading.Thread.Sleep(5000);
    }

    internal static void Save()
    {
        if (rows == null) return;
        Console.WriteLine($"RA_NT_HOOK observed={active != null}");
        BridgeCosts.Save(rows);
        MemberProbe.Save(rows);
        using var writer = new StreamWriter(File.Open("callbacks.csv", FileMode.CreateNew));
        writer.WriteLine("tick,calls,bytes,duration,largest,largest_duration,package,entry");
        for (int i=0; i<rows.Length; i++)
        {
            var r = rows[i];
            var (package, entry) = Identify(r.Source);
            writer.WriteLine($"{i+1},{r.Calls},{r.Bytes},{r.Duration},{r.Largest},{r.LargestDuration},{package},{entry}");
        }
    }
}
