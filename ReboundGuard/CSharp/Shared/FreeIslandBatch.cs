using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using FarseerPhysics.Common;
using FarseerPhysics.Dynamics;
using FarseerPhysics.Dynamics.Contacts;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Label = System.Reflection.Emit.Label;

namespace ReboundGuard
{
    // Four independent one-body islands share a velocity calculation. Leave the
    // last island of every run to World.Solve so its scratch buffers, stack and
    // solver state are populated normally before any other callbacks can run.
    internal static class FreeIslandBatch
    {
        private static FeatureGate gate;
        private static bool matched;
        internal static bool Installed;

        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.BatchFreeIslands) || !Vector128.IsHardwareAccelerated) return;
            var solve = AccessTools.Method(typeof(World), "Solve");
            var island = AccessTools.Method(typeof(Island), "Solve");
            var watch = new List<MethodBase> { solve, island, AccessTools.Method(typeof(Island), "Clear"),
                AccessTools.Method(typeof(Island), "Add", new[] {typeof(Body)}), AccessTools.Method(typeof(Island), "Report"),
                AccessTools.Method(typeof(Body), "SynchronizeTransform"), AccessTools.Method(typeof(Body), "ResetDynamics"),
                AccessTools.PropertySetter(typeof(Body), "Awake"), AccessTools.PropertySetter(typeof(Body), "IslandIndex") };
            foreach (string key in new[] { "Awake", "Enabled", "BodyType", "ContactList", "JointList", "LinearDamping",
                "AngularDamping", "GravityScale", "IgnoreGravity", "SleepingAllowed" })
                watch.Add(AccessTools.PropertyGetter(typeof(Body), key));
            watch.AddRange(AccessTools.GetDeclaredMethods(typeof(ContactSolver)));
            gate = FeatureGate.Prepare("free island SIMD",
                FeatureGate.Audited(solve, "SA006618C5F800B7813A415C559F4286472491F1E08F62F316D3BB393AE0EC214") &&
                FeatureGate.Audited(island, "S395D34F72CE3C831ADA61BA85638FC331A958AEEF0C7A7EEE9B19228C074C007") &&
                SolverMatches(solve, island), watch.ToArray());
            if (gate == null) return;
            matched = false;
            harmony.Patch(solve, transpiler: new HarmonyMethod(typeof(FreeIslandBatch), nameof(Insert)));
            if (matched) gate.Activate(value => Installed = value);
        }

        // A rebuild can change both module IDs. Check the actual solver call
        // graphs and the private fields used by UnsafeAccessor once at install.
        private static bool SolverMatches(MethodBase solve, MethodBase island)
        {
            var libraries = new[] { typeof(World).Assembly, typeof(Vector2).Assembly };
            return Field("_island", typeof(bool)) && Field("_invMass", typeof(float)) &&
                Field("_invI", typeof(float)) && Field("_force", typeof(Vector2)) &&
                Field("_torque", typeof(float)) && Field("_sweep", typeof(Sweep)) &&
                Field("_linearVelocity", typeof(Vector2)) && Field("_angularVelocity", typeof(float)) &&
                Field("_sleepTime", typeof(float)) &&
                SemanticFingerprint.OfClosure(solve, libraries) == "CABEBD934346C7D19CA1AA95737709AFCA38964AE5D99DD4E952399E325B1941D" &&
                SemanticFingerprint.OfClosure(island, libraries) == "C3468D3C8C6136C3EC78BC7BD79BF40B9461ED16041A4BDD2813032C22C8142AC";

            static bool Field(string name, Type type) => typeof(Body).GetField(name,
                BindingFlags.Instance | BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic)?.FieldType == type;
        }

        private static bool Enabled(World world) => Installed && Settings.BatchFreeIslands && world.BodyList.Count >= 5 && gate.Allow(true);

        private static IEnumerable<CodeInstruction> Insert(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = instructions.ToList();
            int read = code.FindIndex(c => c.Calls(AccessTools.PropertyGetter(typeof(List<Body>), "Item")));
            int site = read + 14;
            if (read < 1 || site + 2 >= code.Count || code[read - 1].opcode != OpCodes.Ldloc_S ||
                code[read + 1].opcode != OpCodes.Stloc_S || !code[site - 2].Calls(AccessTools.PropertyGetter(typeof(Body), "BodyType")) ||
                !code[site].IsLdarg(0) || !code[site + 2].Calls(AccessTools.Method(typeof(Island), "Clear")) ||
                code[site].labels.Count != 0 || code[site].blocks.Count != 0)
            {
                gate.Retire("island loop changed");
                return code;
            }
            var enabled = generator.DeclareLocal(typeof(bool));
            Label native = generator.DefineLabel();
            code[site].labels.Add(native);
            code.InsertRange(site, new[] {
                new CodeInstruction(OpCodes.Ldloc, enabled), new CodeInstruction(OpCodes.Brfalse, native),
                new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldarg_1),
                new CodeInstruction(OpCodes.Ldloca_S, code[read - 1].operand),
                new CodeInstruction(OpCodes.Ldloca_S, code[read + 1].operand),
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(FreeIslandBatch), nameof(Pack))) });
            code.Insert(0, new CodeInstruction(OpCodes.Stloc, enabled));
            code.Insert(0, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(FreeIslandBatch), nameof(Enabled))));
            code.Insert(0, new CodeInstruction(OpCodes.Ldarg_0));
            matched = true;
            return code;
        }

        private static bool Free(Body b) => b != null && b.GetType() == typeof(Body) && !Marked(b) &&
            b.Awake && b.Enabled && b.BodyType == FarseerPhysics.BodyType.Dynamic && b.ContactList == null && b.JointList == null;

        private static void Pack(World world, ref TimeStep step, ref int index, ref Body current)
        {
            var list = world.BodyList;
            while (index >= 4 && Free(current))
            {
                Body a = current, b = list[index - 1], c = list[index - 2], d = list[index - 3], tail = list[index - 4];
                if (!Free(b) || !Free(c) || !Free(d) || !Free(tail) ||
                    a == b || a == c || a == d || b == c || b == d || c == d ||
                    tail == a || tail == b || tail == c || tail == d) return;

                float dt = step.dt;
                var time = Vector128.Create(dt);
                var mass = Vector128.Create(InvMass(a), InvMass(b), InvMass(c), InvMass(d));
                var x = mass * Vector128.Create(Force(a).X, Force(b).X, Force(c).X, Force(d).X);
                var y = mass * Vector128.Create(Force(a).Y, Force(b).Y, Force(c).Y, Force(d).Y);
                // Keep the original force-only result in lanes ignoring gravity,
                // even for signed zero or non-finite world gravity.
                var ignore = Vector128.Create(a.IgnoreGravity ? -1 : 0, b.IgnoreGravity ? -1 : 0,
                    c.IgnoreGravity ? -1 : 0, d.IgnoreGravity ? -1 : 0).AsSingle();
                var scale = Vector128.Create(a.GravityScale, b.GravityScale, c.GravityScale, d.GravityScale);
                x = Vector128.ConditionalSelect(ignore, x, Vector128.Create(world.Gravity.X) * scale + x);
                y = Vector128.ConditionalSelect(ignore, y, Vector128.Create(world.Gravity.Y) * scale + y);
                var drag = Vector128.Create(Damp(a.LinearDamping, dt), Damp(b.LinearDamping, dt),
                    Damp(c.LinearDamping, dt), Damp(d.LinearDamping, dt));
                x = (Vector128.Create(Linear(a).X, Linear(b).X, Linear(c).X, Linear(d).X) + time * x) * drag;
                y = (Vector128.Create(Linear(a).Y, Linear(b).Y, Linear(c).Y, Linear(d).Y) + time * y) * drag;
                var spin = Vector128.Create(Angular(a), Angular(b), Angular(c), Angular(d)) +
                    time * Vector128.Create(InvI(a), InvI(b), InvI(c), InvI(d)) *
                    Vector128.Create(Torque(a), Torque(b), Torque(c), Torque(d));
                spin *= Vector128.Create(Damp(a.AngularDamping, dt), Damp(b.AngularDamping, dt),
                    Damp(c.AngularDamping, dt), Damp(d.AngularDamping, dt));
                for (int lane = 0; lane < 4; lane++)
                    Commit(list[index - lane], new Vector2(x.GetElement(lane), y.GetElement(lane)), spin.GetElement(lane), ref step);
                index -= 4;
                current = tail;
            }
        }

        private static float Damp(float drag, float dt) => FarseerPhysics.Common.MathUtils.Clamp(1f - dt * drag, 0f, 1f);

        private static void Commit(Body body, Vector2 velocity, float spin, ref TimeStep step)
        {
            float dt = step.dt;
            Vector2 movement = dt * velocity;
            if (Vector2.Dot(movement, movement) > 4f) velocity *= 2f / movement.Length();
            float rotation = dt * spin;
            if (rotation * rotation > 2.4674013f) spin *= (MathF.PI / 2f) / Math.Abs(rotation);
            Marked(body) = true;
            body.IslandIndex = 0;
            ref Sweep sweep = ref Motion(body);
            sweep.C0 = sweep.C;
            sweep.A0 = sweep.A;
            sweep.C += dt * velocity;
            sweep.A += dt * spin;
            Linear(body) = velocity;
            Angular(body) = spin;
            Synchronize(body);
            if (!FarseerPhysics.Settings.AllowSleep) return;
            ref float sleep = ref SleepTime(body);
            if (!body.SleepingAllowed || spin * spin > 0.0012184699f || Vector2.Dot(velocity, velocity) > 0.0001f) sleep = 0f;
            else if ((sleep += dt) >= 0.5f && step.positionIterations > 0) body.Awake = false;
        }

        // Narrow access to the audited .NET 8 build, without changing assembly-wide visibility.
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_island")] private static extern ref bool Marked(Body b);
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_invMass")] private static extern ref float InvMass(Body b);
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_invI")] private static extern ref float InvI(Body b);
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_force")] private static extern ref Vector2 Force(Body b);
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_torque")] private static extern ref float Torque(Body b);
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_sweep")] private static extern ref Sweep Motion(Body b);
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_linearVelocity")] private static extern ref Vector2 Linear(Body b);
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_angularVelocity")] private static extern ref float Angular(Body b);
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_sleepTime")] private static extern ref float SleepTime(Body b);
        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SynchronizeTransform")] private static extern void Synchronize(Body b);
        internal static void Reset() { Installed = matched = false; }
    }
}
