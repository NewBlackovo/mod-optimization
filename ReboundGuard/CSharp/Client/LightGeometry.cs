using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using Barotrauma;
using Barotrauma.Lights;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace ReboundGuard
{
    internal static class LightGeometry
    {
        private static FeatureGate rays, sight;
        private static bool raysActive, sightActive;
        internal static bool Installed;
        private static readonly List<Segment> Empty = new();
        private static ConditionalWeakTable<ConvexHull, Snapshot> cache = new();
        private static Vector2 lastView;

        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.CacheLightGeometry)) return;
            Type hull = typeof(ConvexHull);
            var parent = AccessTools.PropertyGetter(hull, "ParentEntity");
            var sub = AccessTools.PropertyGetter(typeof(Entity), "Submarine");
            var draw = AccessTools.PropertyGetter(typeof(Submarine), "DrawPosition");
            var facing = AccessTools.Method(hull, "IsSegmentFacing");
            Plugin.TryInstall("light segment transforms", () =>
            {
                var find = AccessTools.Method(typeof(LightSource), "FindRaycastHits");
                var append = AccessTools.Method(hull, "GetVisibleSegments");
                rays = FeatureGate.Prepare("light segment transforms",
                    FeatureGate.Audited(find, "S08A9F37AC46CD10EF1C52FC413F33A921E3A3280406E83D0BDBA94EA0907EA9C") &&
                    FeatureGate.Audited(append, "SCF702CF14910E23D5ED140404C510B70256087AFD6B1C3956FD6281EA5F4FBCB"),
                    find, append, parent, sub, draw, facing, AccessTools.Method(hull, "RefreshWorldPositions"),
                    AccessTools.PropertyGetter(hull, "Enabled"), AccessTools.PropertyGetter(hull, "IsInvalid"));
                if (rays == null) return;
                harmony.Patch(find, transpiler: new HarmonyMethod(typeof(LightGeometry), nameof(Rewrite)));
                rays.Activate(on => { raysActive = on; Installed = raysActive || sightActive; });
            });
            var los = AccessTools.Method(typeof(LightManager), "UpdateObstructVision");
            var calculate = AccessTools.Method(hull, "CalculateLosVertices");
            var penumbra = AccessTools.Method(hull, "CalculateLosPenumbraVertices");
            sight = FeatureGate.Prepare("line of sight geometry",
                FeatureGate.Audited(los, ShadowBatch.Audited) &&
                FeatureGate.Audited(calculate, "S075621D5DA3D03394605D8E09B73C96DDA5CAB83D4489748E8B1915361FF33D8") &&
                FeatureGate.Audited(penumbra, "S61C346975DD191AD071924BFAC7D315367261821282EE3D7F7207C01E3915B6D"),
                los, calculate, penumbra, parent, sub, draw, facing,
                AccessTools.PropertyGetter(hull, "ShadowVertices"), AccessTools.PropertyGetter(hull, "PenumbraVertices"),
                AccessTools.PropertyGetter(hull, "ShadowVertexCount"), AccessTools.PropertyGetter(hull, "PenumbraVertexCount"),
                AccessTools.PropertySetter(hull, "ShadowVertexCount"), AccessTools.PropertySetter(hull, "PenumbraVertexCount"));
            if (sight == null) return;
            // ShadowBatch first identifies the unmodified call and both copy loops.
            harmony.Patch(los, transpiler: new HarmonyMethod(typeof(LightGeometry), nameof(Rewrite)) { priority = Priority.Last });
            sight.Activate(on => { sightActive = on; Installed = raysActive || sightActive; });
        }

        private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod, ILGenerator generator)
        {
            bool segments = __originalMethod.DeclaringType == typeof(LightSource);
            var code = instructions.ToList();
            var target = AccessTools.Method(typeof(ConvexHull), segments ? "GetVisibleSegments" : "CalculateLosVertices");
            int i = code.FindIndex(c => c.Calls(target));
            if (i < 0 || code.Count(c => c.Calls(target)) != 1) return code;
            if (segments)
            {
                if (i + 3 >= code.Count || !code[i+1].IsLdarg(0) ||
                    !code[i+2].LoadsField(AccessTools.Field(typeof(LightSource), "visibleSegments")) ||
                    !code[i+3].Calls(AccessTools.Method(typeof(List<Segment>), "GetEnumerator", Type.EmptyTypes)) ||
                    code.Skip(i+1).Take(2).Any(c => c.labels.Count != 0 || c.blocks.Count != 0)) return code;
                code.RemoveRange(i+1, 2);
                code[i].opcode = OpCodes.Call;
                code[i].operand = AccessTools.Method(typeof(LightGeometry), nameof(Append));
                return code;
            }

            // The audited loop copies the final world viewpoint into a local
            // before applying a hull's submarine offset. Check it once per pass.
            int start = code.FindIndex(c => c.Calls(AccessTools.Method(typeof(List<VertexPositionTexture>), "Clear")));
            if (start < 0 || start >= i - 20 || !code[i-20].IsLdloc() || !code[i-19].IsStloc() ||
                !code[i-1].IsLdloc() || !Equals(code[i-19].operand, code[i-1].operand) ||
                code[i].labels.Count != 0 || code[i].blocks.Count != 0 || i+1 >= code.Count) return code;
            var reuse = generator.DeclareLocal(typeof(bool));
            var native = generator.DefineLabel();
            var done = generator.DefineLabel();
            code[i].labels.Add(native);
            code[i+1].labels.Add(done);
            code.InsertRange(i, new[] {
                new CodeInstruction(OpCodes.Ldloc, reuse), new CodeInstruction(OpCodes.Brfalse, native),
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(LightGeometry), nameof(Calculate))),
                new CodeInstruction(OpCodes.Br, done)
            });
            code.InsertRange(start + 1, new[] {
                new CodeInstruction(code[i-20].opcode, code[i-20].operand),
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(LightGeometry), nameof(StableView))),
                new CodeInstruction(OpCodes.Stloc, reuse)
            });
            return code;
        }

        // Still inside the engine mutex. Each hull appends up to four segments.
        // Returning an empty list keeps the original enumerator/finally structure.
        private static List<Segment> Append(ConvexHull hull, Vector2 origin, List<Segment> all)
        {
            int first = all.Count;
            hull.GetVisibleSegments(origin, all);
            if (!Settings.CacheLightGeometry || !raysActive || Thread.CurrentThread != GameMain.MainThread ||
                !rays.Allow() || (uint)(all.Count - first) > 4) return all;
            for (int i = first; i < all.Count; i++)
            {
                Segment segment = all[i];
                Submarine owner = segment.ConvexHull?.ParentEntity?.Submarine;
                if (owner != null) segment.SubmarineDrawPos = owner.DrawPosition;
            }
            return Empty;
        }

        private sealed class Snapshot
        {
            internal Vector2 Origin, Translation, A, B, OffsetA, OffsetB;
            internal bool Valid;
            internal VertexPositionColor[] Shadows;
            internal VertexPositionTexture[] Edges;
        }

        private static bool StableView(Vector2 view)
        {
            if (!Settings.CacheLightGeometry || !sightActive || Thread.CurrentThread != GameMain.MainThread || !sight.Allow()) return false;
            bool same = view == lastView;
            lastView = view;
            return same;
        }

        // Even a stationary viewpoint may have moving or changing occluders.
        // Never reuse the publicly mutable arrays as storage.
        private static void Calculate(ConvexHull hull, Vector2 origin)
        {
            if (!sightActive || hull.losVertices.Length != 2 || hull.losOffsets.Length != 2)
            { hull.CalculateLosVertices(origin); return; }
            var entry = cache.GetValue(hull, _ => new Snapshot());
            Vector2 translation = hull.ParentEntity?.Submarine?.DrawPosition ?? Vector2.Zero;
            Vector2 a = hull.losVertices[0].Pos, b = hull.losVertices[1].Pos;
            Vector2 oa = hull.losOffsets[0], ob = hull.losOffsets[1];
            if (entry.Valid && entry.Origin == origin && entry.Translation == translation && entry.A == a && entry.B == b &&
                entry.OffsetA == oa && entry.OffsetB == ob &&
                hull.ShadowVertexCount == 12 && hull.PenumbraVertexCount == 12 &&
                hull.ShadowVertices.Length >= 12 && hull.PenumbraVertices.Length >= 12)
            {
                entry.Shadows.CopyTo(hull.ShadowVertices, 0);
                entry.Edges.CopyTo(hull.PenumbraVertices, 0);
                return;
            }
            entry.Valid = false;
            hull.CalculateLosVertices(origin);
            if (hull.ShadowVertexCount != 12 || hull.PenumbraVertexCount != 12) return;
            entry.Origin = origin; entry.Translation = translation; entry.A = a; entry.B = b;
            entry.OffsetA = oa; entry.OffsetB = ob;
            entry.Shadows ??= new VertexPositionColor[12];
            entry.Edges ??= new VertexPositionTexture[12];
            Array.Copy(hull.ShadowVertices, entry.Shadows, 12);
            Array.Copy(hull.PenumbraVertices, entry.Edges, 12);
            entry.Valid = true;
        }

        internal static void ReleaseRound() { RoundRetention.Detach(cache); lastView = default; }
        internal static void Reset()
        {
            cache = new();
            lastView = default;
            Installed = raysActive = sightActive = false;
            rays = sight = null;
        }
    }
}
