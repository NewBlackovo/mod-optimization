// Standalone micro-test only, no patches. The reference oracle invokes the three
// audited game predicates. Timed A mirrors the closure/LastOrDefault shape; B is a
// local scan candidate. Neither arm runs CharacterHealth.Update or a real server.
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using Barotrauma;
using HarmonyLib;
using ReboundGuard;

static class Program
{
    static void Main(string[] args)
    {
        if (!OperatingSystem.IsWindows() || Environment.Version.Major != 8 || args.Length != 2 ||
            args[1] is not ("ABBABAAB" or "BAABABBA") || !File.Exists(".ra-isolated-lab"))
            throw new ArgumentException("Expected isolated Windows net8, GameDir and ABBABAAB or BAABABBA");
        var game = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[0]));
        AssemblyLoadContext.Default.Resolving += (ctx, name) =>
        {
            string path = Path.Combine(game, name.Name + ".dll");
            return File.Exists(path) ? ctx.LoadFromAssemblyPath(path) : null;
        };
        Run(game, args[1]);
    }

    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    static MethodInfo[] Audit(string game)
    {
        var assembly = typeof(CharacterHealth).Assembly;
        Check(assembly.GetName().Version == new Version(1,15,41,0) &&
              string.Equals(Path.GetDirectoryName(assembly.Location), game, StringComparison.OrdinalIgnoreCase),
              "unexpected runtime assembly");
        var closure = assembly.GetType("Barotrauma.CharacterHealth+<>c__DisplayClass127_0", true);
        var methods = new List<MethodInfo>();
        void Require(Type t, string name, string expected)
        {
            var method = AccessTools.DeclaredMethod(t, name);
            Check(method != null && SemanticFingerprint.Of(method) == expected &&
                  Harmony.GetPatchInfo(method)?.Owners.Count is null or 0, "unverified " + name);
            methods.Add(method);
        }
        Require(closure, "<Update>b__0", "S8355C7D4FB64C96C78B44587935CE5594DD58C9B507C4C9DF466B13F296758F6");
        Require(closure, "<Update>b__1", "S4E68165FD02C420CADDF242C1591206AC12CD24A2C73B1ACAC45E53DDB85E19F");
        Require(closure, "<Update>b__2", "S91157EDE5275E5A13D40FB3703AACED3A13B325771BC72985AE985DB834F144E");
        Require(typeof(CharacterHealth), "Update", "S4EC6B69BE1F6E634B41D19E34A75A5B67576EA79FB59BA402EE37FC1C8932774");
        Require(typeof(Ragdoll), "get_Limbs", "S6158D64A9712B39297587B4DD475798BDC1E69B3B696F6CD72226E049E8443B9");
        Require(typeof(Ragdoll), "get_MainLimb", "SFBE051B30BC4D1B6A333C596D51F54CF72D563E543059BABA04CE1D716E63022");
        Require(typeof(Limb), "get_HealthIndex", "S6EA2212ADD10CAD94A7317837C440266C5BBAEFFFC70C03F46A35A0067EF48DF");
        Require(typeof(Limb), "get_IsSevered", "S4D725F18B040DD92232B5BBCC1A6CCB9205AC938FDD2E1BE420CCA27EC042C5E");
        Require(typeof(Limb), "get_Hidden", "S06CEE673236AD28AC43510D8FD01E865ACBC556602991707C173C7D333E11AED");
        Require(typeof(Limb), "get_IsAmputable", "SA039093CE48F24D9A2E803342F1899718004D8F78D9CCAD3093B46A0E7DF0691");
        Require(typeof(RagdollParams.LimbParams), "get_HealthIndex", "S768B9A52DF588743BD83149E93A98A4A3604745A3117CE618263D2999F46CD3D");
        Require(typeof(RagdollParams.LimbParams), "get_Hide", "SBAEC580AA06B54B57074F4C2869DC46F00B960CA16F7921B27A07956B8CB0442");
        Require(typeof(RagdollParams.LimbParams), "get_IsAmputable", "SED8345C8F37315C20B15538BB1645272E818261A96AB2D865B75004696E70E8C");
        Require(typeof(RagdollParams.LimbParams), "get_CanBeSeveredAlive", "SE4DD4CF2B49BF94384AA0EFC317A37C9D6824F4361B3B3B263D554A753B13D6C");
        return methods.ToArray();
    }

    // Do not merge priority passes: getters must be re-read on demand, and a later
    // pass must not inspect a broken limb the first pass would have skipped.
    static Limb Scan(Limb[] limbs, int index, int priority)
    {
        ArgumentNullException.ThrowIfNull(limbs, "source");
        for (int i = limbs.Length - 1; i >= 0; --i)
        {
            var limb = limbs[i];
            if (limb.HealthIndex != index || limb.IsSevered || limb.Hidden) continue;
            if (priority == 0 ? limb.IsAmputable : priority == 1 ? limb.Params.CanBeSeveredAlive : true)
                return limb;
        }
        return null;
    }

    static Limb Candidate(Input s, int index) =>
        Scan(s.Read(), index, 0) ?? Scan(s.Read(), index, 1) ?? Scan(s.Read(), index, 2) ?? s.Main();

    static Limb Mirror(Input s, int index) =>
        s.Read().LastOrDefault(l => l.HealthIndex == index && !l.IsSevered && !l.Hidden && l.IsAmputable) ??
        s.Read().LastOrDefault(l => l.HealthIndex == index && !l.IsSevered && !l.Hidden && l.Params.CanBeSeveredAlive) ??
        s.Read().LastOrDefault(l => l.HealthIndex == index && !l.IsSevered && !l.Hidden) ?? s.Main();

    // Synthetic boundary: replace only the array provider and terminal fallback.
    // This lets us assert exact read counts, including arrays changing between reads.
    sealed class Input(int index, Limb[] limbs, Limb main, Limb[][] changes = null)
    {
        internal readonly int Index = index;
        internal int Reads, Fallbacks;
        internal Limb[] Read() { ++Reads; return changes == null ? limbs : changes[Reads-1]; }
        internal Limb Main() { ++Fallbacks; return main; }
        internal void Reset() { Reads = Fallbacks = 0; }
    }

    static Limb Make(int index, int flags)
    {
        var p = (RagdollParams.LimbParams)RuntimeHelpers.GetUninitializedObject(typeof(RagdollParams.LimbParams));
        p.HealthIndex = index;
        p.IsAmputable = (flags & 1) != 0;
        p.CanBeSeveredAlive = (flags & 2) != 0;
        p.Hide = (flags & 4) != 0;
        var limb = (Limb)RuntimeHelpers.GetUninitializedObject(typeof(Limb));
        AccessTools.Field(typeof(Limb), "Params").SetValue(limb, p);
        AccessTools.Field(typeof(Limb), "isSevered").SetValue(limb, (flags & 8) != 0);
        AccessTools.Field(typeof(Limb), "_hidden").SetValue(limb, (flags & 16) != 0);
        AccessTools.Field(typeof(Limb), "ReplacedByProsthesis").SetValue(limb, (flags & 32) != 0);
        return limb;
    }

    static void Run(string game, string order)
    {
        var methods = Audit(game);
        var closure = methods[0].DeclaringType;
        var instance = Activator.CreateInstance(closure, nonPublic:true);
        var indexField = AccessTools.Field(closure, "healthIndex");
        var tests = methods.Take(3).Select(m => m.CreateDelegate<Func<Limb,bool>>(instance)).ToArray();
        Limb Oracle(Input s, int index)
        {
            indexField.SetValue(instance, index);
            return s.Read().LastOrDefault(tests[0]) ?? s.Read().LastOrDefault(tests[1]) ??
                   s.Read().LastOrDefault(tests[2]) ?? s.Main();
        }
        var main = Make(5, 0);
        var a = Make(1, 1); var b = Make(1, 1); var c = Make(1, 2); var d = Make(1, 0);
        var counts = new int[4];
        int exceptional = 0;
        void Verify(Input s, Limb required = null, Type error = null)
        {
            (Limb result, int reads, int fallback, Type exception) Test(Func<Input,int,Limb> select)
            {
                s.Reset();
                try { return (select(s,s.Index), s.Reads, s.Fallbacks, null); }
                catch (Exception ex) { return (null, s.Reads, s.Fallbacks, ex.GetType()); }
            }
            var reference = Test(Oracle);
            Check(reference.exception == error && (required == null || ReferenceEquals(reference.result, required)),
                  "incorrect reference case");
            foreach (var candidate in new Func<Input,int,Limb>[] {Mirror, Candidate})
            {
                var actual = Test(candidate);
                Check(ReferenceEquals(reference.result,actual.result) && reference.reads == actual.reads &&
                      reference.fallback == actual.fallback && reference.exception == actual.exception, "selector drift");
            }
            if (error != null) exceptional++;
            else counts[reference.fallback == 1 ? 3 : reference.reads-1]++;
        }
        Verify(new(1, Array.Empty<Limb>(), main), main);
        Verify(new(1, new[] {a,b,c,d}, main), b);
        Verify(new(1, new[] {d,c,d}, main), c);
        Verify(new(1, new[] {d,Make(1,5),Make(1,9),Make(1,17),Make(1,33)}, main), d);
        Verify(new(-1, new[] {a,b,c,d}, main), main);
        Verify(new(1, new[] {null,a}, main), a);
        Verify(new(1, new[] {a,null}, main), error:typeof(NullReferenceException));
        Verify(new(1, null, main), error:typeof(ArgumentNullException));
        Verify(new(1, null, main, new[] {new[] {d},new[] {c}}), c);
        Verify(new(1, null, main, new[] {new[] {c},new[] {d},new[] {b}}), b);
        Verify(new(1, null, main, new[] {new[] {d},null}), error:typeof(ArgumentNullException));
        Verify(new(1, null, main, new[] {new[] {c},new[] {d},new Limb[] {null}}), error:typeof(NullReferenceException));
        Verify(new(1, new[] {d,d,a,b,a}, main), a);
        Verify(new(1, new[] {d}, null), d);
        Verify(new(1, Array.Empty<Limb>(), null));
        var edgeCounts = (int[])counts.Clone();
        Array.Clear(counts);
        var random = new Random(11541);
        var pool = Enumerable.Range(0, 64).Select(i => Make((i/8)%4, i%8 < 4 ? i%4 : 1 | (4 << (i%4)))).ToArray();
        var workload = new Input[4096];
        for (int i = 0; i < workload.Length; i++)
        {
            var limbs = new Limb[random.Next(1, 25)];
            for (int j = 0; j < limbs.Length; j++) limbs[j] = pool[random.Next(pool.Length)];
            workload[i] = new Input(random.Next(5), limbs, main);
            Verify(workload[i]);
        }
        Check(counts.All(n => n > 0), "missing priority class");
        var windows = new List<object>();
        int? checksum = null;
        const int warmup = 16;
        int window = 0;
        foreach (char arm in order + order + order + order)
        {
            bool warm = window++ < warmup;
            var result = Measure(workload, arm == 'A' ? Mirror : Candidate);
            checksum ??= result.checksum;
            Check(result.checksum == checksum, "timed result drift");
            if (!warm) windows.Add(new {arm, result.ns, result.bytes, result.gc0, result.gc1, result.gc2});
        }
        Console.WriteLine(JsonSerializer.Serialize(new {runtime=Environment.Version.ToString(), methods=methods.Length,
            edgeCounts, exceptional, counts, seed=11541, inputs=workload.Length, passes=32, warmup, order, windows},
            new JsonSerializerOptions {WriteIndented=true}));
    }

    static (long ns, long bytes, int gc0, int gc1, int gc2, int checksum) Measure(Input[] workload, Func<Input,int,Limb> select)
    {
        int gc0 = GC.CollectionCount(0), gc1 = GC.CollectionCount(1), gc2 = GC.CollectionCount(2), checksum = 0;
        long bytes = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        for (int p = 0; p < 32; p++)
            foreach (var s in workload)
            {
                var result = select(s, s.Index);
                checksum = unchecked(checksum * 31 + result.HealthIndex);
            }
        long elapsed = Stopwatch.GetTimestamp() - start;
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        return ((long)(elapsed * (1e9/Stopwatch.Frequency)), bytes,
                GC.CollectionCount(0)-gc0, GC.CollectionCount(1)-gc1, GC.CollectionCount(2)-gc2, checksum);
    }
}
