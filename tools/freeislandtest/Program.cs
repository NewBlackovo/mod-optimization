// Offline only. Arguments: <compiled mod DLL> <game directory> <LuaCs role directory> [--bench]
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using FarseerPhysics;
using FarseerPhysics.Collision.Shapes;
using FarseerPhysics.Dynamics;
using FarseerPhysics.Dynamics.Joints;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Sweep = FarseerPhysics.Common.Sweep;

AssemblyLoadContext.Default.Resolving += (ctx, name) =>
{
    foreach (string dir in args.Skip(1).Take(2))
    {
        string path = Path.GetFullPath(Path.Combine(dir, name.Name + ".dll"));
        if (File.Exists(path)) return ctx.LoadFromAssemblyPath(path);
    }
    return null;
};
var mod = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(args[0]));
Type TypeOf(string name) => mod.GetType("ReboundGuard." + name, true);
var batch = TypeOf("FreeIslandBatch");
var flag = AccessTools.Field(TypeOf("Settings"), "BatchFreeIslands");
var installed = AccessTools.Field(batch, "Installed");
var owner = (string)AccessTools.Field(TypeOf("Plugin"), "HarmonyId").GetRawConstantValue();
flag.SetValue(null, true);
AccessTools.Method(batch, "Install").Invoke(null, new object[] { new Harmony(owner) });
if (!(bool)installed.GetValue(null)) throw new Exception("FreeIslandBatch not installed");
if (args.Contains("--bench")) { Benchmark(); return; }

var meter = new Harmony("ra.freeislandtest");
meter.Patch(AccessTools.Method(batch, "Commit"), prefix: new HarmonyMethod(typeof(Sample), nameof(Sample.Mark)));
int checks = 0;
foreach (string mode in new[] { "short", "minimum", "alternating", "gravity", "noGravity", "clamp",
    "sleep", "noSleep", "zeroIterations", "mixed", "joint", "touching" })
{
    int start = Sample.Hits;
    Settings.AllowSleep = mode != "noSleep";
    var reference = Scenario(mode);
    var subject = Scenario(mode);
    var loops = new SolverIterations { VelocityIterations = 8, PositionIterations = mode == "zeroIterations" ? 0 : 3,
        TOIPositionIterations = 20, TOIVelocityIterations = 8 };
    bool sawContact = false;
    for (int step = 0; step < 80; step++)
    {
        float dt = step % 3 == 0 ? 1f / 120 : step % 3 == 1 ? 1f / 60 : 1f / 30;
        int before = Sample.Hits;
        flag.SetValue(null, false);
        reference.Step(dt, ref loops);
        if (Sample.Hits != before) throw new Exception("Reference world entered SIMD");
        flag.SetValue(null, true);
        subject.Step(dt, ref loops);
        sawContact |= subject.ContactManager.ContactCount != 0;
        for (int i = 0; i < reference.BodyList.Count; i++)
        {
            if (!Sample.Equal(reference.BodyList[i], subject.BodyList[i]))
                throw new Exception($"Mismatch: {mode}, step {step}, body {i}");
            checks++;
        }
    }
    Console.WriteLine($"{mode} hits={Sample.Hits - start}");
    if ((mode == "short") != (Sample.Hits == start) || (mode == "touching" && !sawContact))
        throw new Exception("Missing coverage: " + mode);
}

// A mod installed after RA must regain the native single-body calls.
meter.Patch(AccessTools.Method(typeof(Island), "Solve"), prefix: new HarmonyMethod(typeof(Sample), nameof(Sample.Observe)));
int total = Sample.Hits;
Scenario("minimum").Step(1f / 60);
if ((bool)installed.GetValue(null) || total != Sample.Hits || Sample.Observed != 5) throw new Exception("Foreign patch guard");
Console.WriteLine($"checks={checks} SIMD={total} mismatches=0 conflict=ok");

static World Scenario(string mode)
{
    int length = mode == "short" ? 4 : mode == "minimum" ? 5 : 48;
    var world = new World(new Vector2(.02f, -9.80665f));
    var random = new Random(5188);
    float Next() => (float)random.NextDouble();
    for (int i = 0; i < length; i++)
    {
        var b = new Body { BodyType = BodyType.Dynamic, Position = new Vector2(i * 18f, Next()), Rotation = Next() };
        b.Add(new Fixture(new CircleShape(.3f + Next() * .2f, Next() + .2f), Category.All, Category.All));
        if (mode == "touching" && i == 25) b.Position = world.BodyList[24].Position + new Vector2(.2f, .1f);
        world.Add(b, false);
        b.IgnoreGravity = mode is "noGravity" or "sleep" or "zeroIterations" or "noSleep" ||
            (mode == "mixed" && i % 7 == 0) || (mode == "alternating" && i % 2 == 0);
        b.GravityScale = Next() * 3f;
        b.LinearDamping = Next() * (i % 5 == 0 ? 140f : 1.5f);
        b.AngularDamping = Next() * (i % 3 == 0 ? 130f : .8f);
        b.SleepingAllowed = i % 11 != 0;
        if (mode is not ("sleep" or "zeroIterations" or "noSleep"))
        {
            float k = mode == "clamp" ? 3000f : 5f;
            b.LinearVelocity = new Vector2(Next() - .8f, Next() - .15f) * k;
            b.AngularVelocity = (Next() - .4f) * k;
            b.ApplyTorque(Next() * 10);
            b.ApplyForce(new Vector2(Next(), Next()) * 8f);
        }
        if (mode != "mixed") continue;
        if (i == 6) b.Enabled = false;
        if (i == 23) b.Awake = false;
        if (i == 28) b.BodyType = BodyType.Kinematic;
        if (i == 36) b.BodyType = BodyType.Static;
    }
    if (mode == "joint") world.Add(new DistanceJoint(world.BodyList[20], world.BodyList[21], Vector2.Zero, Vector2.Zero, false));
    return world;
}

// Synthetic independent islands. Alternate execution order and keep instrumentation out of timed runs.
void Benchmark()
{
    foreach ((int n, bool mixed) in new[] { (4, false), (48, false), (384, false), (2000, false), (384, true) })
    {
        var off = new World(Vector2.Zero);
        var on = new World(Vector2.Zero);
        foreach (var world in new[] { off, on })
        for (int i = 0; i < n; i++)
        {
            var b = new Body { BodyType = BodyType.Dynamic, Position = new Vector2(i * 3f, 0f) };
            if (n > 4) b.Add(new Fixture(new CircleShape(.25f, .4f), Category.All, Category.All));
            world.Add(b, false);
            b.SleepingAllowed = false;
            b.IgnoreGravity = mixed && i % 2 == 0;
            b.LinearVelocity = new Vector2(.05f, 0f);
            b.AngularVelocity = .001f;
        }
        int ticks = Math.Clamp(90000 / n, 60, 1000);
        double Time(World world)
        {
            flag.SetValue(null, world == on);
            var timer = Stopwatch.StartNew();
            for (int i = 0; i < ticks; i++) world.Step(1f / 60);
            return timer.Elapsed.TotalMicroseconds / ticks;
        }
        Time(off); Time(on);
        double[] a = new double[7], bms = new double[7];
        for (int j = 0; j < a.Length; j++)
        {
            if (j % 2 == 0) { a[j] = Time(off); bms[j] = Time(on); }
            else { bms[j] = Time(on); a[j] = Time(off); }
        }
        Console.WriteLine($"{n} bodies mixedGravity={mixed} off={a.Order().ElementAt(3):F2}us on={bms.Order().ElementAt(3):F2}us");
    }
}

static class Sample
{
    public static int Hits, Observed;
    public static void Mark() => Hits++;
    public static void Observe() => Observed++;
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_sweep")] static extern ref Sweep Motion(Body b);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_sleepTime")] static extern ref float Sleep(Body b);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_island")] static extern ref bool Marked(Body b);
    static bool Same<T>(T a, T b) where T : unmanaged => MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref a, 1))
        .SequenceEqual(MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref b, 1)));
    public static bool Equal(Body a, Body b) => Same(Motion(a), Motion(b)) && Same(a.LinearVelocity, b.LinearVelocity) &&
        Same(a.AngularVelocity, b.AngularVelocity) && Same(Sleep(a), Sleep(b)) && Same(a.Position, b.Position) &&
        Same(a.Rotation, b.Rotation) && Marked(a) == Marked(b) && a.IslandIndex == b.IslandIndex && a.Awake == b.Awake;
}
