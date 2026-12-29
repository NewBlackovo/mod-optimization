using System;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;

// Lab only. Separate inclusive counters, not additive. Never retain arguments or results.
internal static class BridgeCosts
{
    internal struct Meter
    {
        public long Calls, Bytes;
        int depth;
        long before;

        public void Start()
        {
            Calls++;
            if (depth++ == 0) before = GC.GetAllocatedBytesForCurrentThread();
        }
        public void Stop()
        {
            if (--depth == 0) Bytes += GC.GetAllocatedBytesForCurrentThread() - before;
        }
        public bool Closed => depth == 0;
    }

    internal struct Totals
    {
        public Meter Conversion, Descriptor, Resolve, Index;
        public long Items, Characters, Repeat, Missing;
        public bool Complete => Conversion.Closed && Descriptor.Closed && Resolve.Closed && Index.Closed;
    }

    static Totals current;
    static Type previous;
    static int thread;
    static bool enabled, inside;
    static bool Track => Environment.CurrentManagedThreadId == thread && inside;

    internal static void Install(Harmony harmony, MethodInfo[] bridges)
    {
        if (Environment.GetEnvironmentVariable("RA_NT_BRIDGE") != "1") return;
        thread = Environment.CurrentManagedThreadId;
        var moon = bridges.Select(m => m.ReturnType.Assembly).Distinct().ToArray();
        var lua = bridges.Select(m => m.DeclaringType.Assembly).Distinct().ToArray();
        var targets = new System.Collections.Generic.List<(MethodInfo method,string label)>();
        void Add(Assembly a, string type, string name, string label, params string[] signature)
        {
            var method = a.GetType(type,true).GetMethods(AccessTools.all).Single(m => m.Name == name &&
                m.GetParameters().Select(p => p.ParameterType.FullName).SequenceEqual(signature));
            targets.Add((method,label));
        }
        foreach (var a in moon)
        {
            const string path = "MoonSharp.Interpreter.Interop.";
            Add(a, path+"Converters.ClrToScriptConversions","ObjectToDynValue","Convert",
                "MoonSharp.Interpreter.Script","System.Object");
            Add(a, path+"UserDataRegistries.TypeDescriptorRegistry","GetDescriptorForType","Describe",
                "System.Type","System.Boolean");
            Add(a, path+"BasicDescriptors.DispatchingUserDataDescriptor","Index","Index",
                "MoonSharp.Interpreter.Script","System.Object","MoonSharp.Interpreter.DynValue","System.Boolean");
        }
        foreach (var a in lua)
            Add(a,"Barotrauma.LuaCs.PluginManagementService","GetType","Resolve",
                "System.String","System.Boolean","System.Boolean","System.Boolean");
        if (moon.Select(a => a.ManifestModule.ModuleVersionId).Distinct().Count() != 1)
            throw new InvalidOperationException("Different MoonSharp builds");
        foreach (var target in targets)
            harmony.Patch(target.method, prefix: new HarmonyMethod(typeof(BridgeCosts),target.label+"Start"),
                finalizer: new HarmonyMethod(typeof(BridgeCosts),target.label+"End"));
        MemberProbe.Install(harmony,moon);
        enabled = true;
        Console.WriteLine($"RA_NT_BRIDGE targets={targets.Count}");
    }

    internal static void Begin()
    {
        if (!enabled) return;
        current = default;
        previous = null;
        inside = true;
    }

    internal static Totals End()
    {
        inside = false;
        return current;
    }

    static void ConvertStart() { if (Track) current.Conversion.Start(); }
    static void ConvertEnd() { if (Track) current.Conversion.Stop(); }
    static void IndexStart() { if (Track) current.Index.Start(); }
    static void IndexEnd() { if (Track) current.Index.Stop(); }
    static void ResolveStart() { if (Track) current.Resolve.Start(); }
    static void ResolveEnd() { if (Track) current.Resolve.Stop(); }
    static void DescribeStart(Type __0)
    {
        if (!Track) return;
        current.Descriptor.Start();
        if (__0 == previous && __0 != null) current.Repeat++;
        previous = __0;
        if (__0?.FullName == "Barotrauma.Item") current.Items++;
        if (__0?.FullName == "Barotrauma.Character") current.Characters++;
    }
    static void DescribeEnd(object __result)
    {
        if (!Track) return;
        if (__result == null) current.Missing++;
        current.Descriptor.Stop();
    }

    internal static void Save(CallbackProbe.Row[] rows)
    {
        if (!enabled) return;
        using var writer = new StreamWriter(File.Open("bridge.csv",FileMode.CreateNew));
        writer.WriteLine("tick,convert,convert_bytes,descriptor,descriptor_bytes,resolve,resolve_bytes,index,index_bytes,item,character,repeat,missing");
        for (int i=0; i<rows.Length; i++)
        {
            var t = rows[i].Costs;
            if (!t.Complete) throw new InvalidOperationException("Unbalanced bridge sample");
            writer.WriteLine($"{i+1},{t.Conversion.Calls},{t.Conversion.Bytes},{t.Descriptor.Calls},{t.Descriptor.Bytes},{t.Resolve.Calls},{t.Resolve.Bytes},{t.Index.Calls},{t.Index.Bytes},{t.Items},{t.Characters},{t.Repeat},{t.Missing}");
        }
    }
}
