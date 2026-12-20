using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace ReboundGuard
{
    // Native SpriteBatch owns effects, sorting, buffers and flushes. Only the
    // three tiled surfaces in Structure.Draw can submit retained quads.
    internal static class MapGeometry
    {
        private static FeatureGate gate;
        private static FeatureGate layers;
        private static MethodInfo ahead, behind;
        private static Predicate<MapEntity> frontFilter, backFilter;
        private static bool layersInstalled;
        private static readonly AccessTools.FieldRef<List<MapEntity>, int> Revision =
            AccessTools.FieldRefAccess<List<MapEntity>, int>("_version");
        private static MethodInfo tiled;
        private static AccessTools.FieldRef<SpriteBatch, SpriteSortMode> sortMode;
        private static ConditionalWeakTable<Structure, Mesh[]> surfaces = new();
        private static ConditionalWeakTable<List<MapEntity>, DepthOrder> orders = new();
        internal static bool Installed;

        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.CacheMapGeometry)) return;
            var damage = AccessTools.Method(typeof(Submarine), "DrawDamageable");
            var depth = AccessTools.Method(typeof(Structure), "GetDrawDepth", Type.EmptyTypes);
            var draw = AccessTools.DeclaredMethod(typeof(Structure), "Draw", new[] { typeof(SpriteBatch), typeof(bool), typeof(bool), typeof(Effect) });
            tiled = AccessTools.DeclaredMethod(typeof(Sprite), "DrawTiled", new[] { typeof(ISpriteBatch), typeof(Vector2), typeof(Vector2),
                typeof(SpriteEffects), typeof(float), typeof(Vector2?), typeof(Color?), typeof(Vector2?), typeof(Vector2?), typeof(float?) });
            var slice = AccessTools.DeclaredMethod(typeof(Sprite), "<DrawTiled>g__drawSection|31_0");
            var quad = AccessTools.DeclaredMethod(typeof(SpriteBatch), "Draw", new[] { typeof(Texture2D), typeof(Vector2), typeof(Rectangle?),
                typeof(Color), typeof(float), typeof(Vector2), typeof(Vector2), typeof(SpriteEffects), typeof(float) });
            var batch = AccessTools.DeclaredMethod(typeof(SpriteBatch), "Draw", new[] { typeof(Texture2D), typeof(VertexPositionColorTexture[]), typeof(float), typeof(int?) });
            gate = FeatureGate.Prepare("structure geometry",
                FeatureGate.Audited(damage, "S44F5A0329E74C07A6FA99698D9594663AC1FE62FACF3D968C9E8B8770CD96CED") &&
                FeatureGate.Audited(depth, "S4747E8243E369EDF761964F314D4C5CF97E20693030B41D5C94E4B2A736AB06B") &&
                FeatureGate.Audited(draw, "S42E6C1386CB8FB5DB7BB7A690AD0227EDE16D36151E88EEC760DCF05835DAB0D") &&
                FeatureGate.Audited(tiled, "SDBB8B27127EF892270D8EEDC035D83039753DB9273FA675E50C80E6471C0D77F") &&
                FeatureGate.Audited(slice, "S1D26A6873E1E009D7F1D25B06CE2588C09945511C35D394E82C2B87957E416B8") &&
                FeatureGate.Audited(quad, "SED6F004AA0AB6B47316FA6C1C69DE3E80CA82695CE4C4A6FE202175D6900FD8C") &&
                FeatureGate.Audited(batch, "S775035404AA4C1311CE5BAFE911218224E496554D104AED7A99C5E21E64EA890"),
                damage, depth, draw, tiled, slice, quad, batch, AccessTools.Method(typeof(Structure), "DrawDamage"),
                AccessTools.Method(typeof(Structure), "GetRealDepth"), AccessTools.PropertyGetter(typeof(Structure), "DrawDamageEffect"),
                AccessTools.Method(typeof(MapEntity), "GetDrawDepth", new[] { typeof(float), typeof(Sprite) }),
                AccessTools.PropertyGetter(typeof(Sprite), "Texture"), AccessTools.PropertyGetter(typeof(Sprite), "SourceRect"));
            if (gate == null) return;
            sortMode = AccessTools.FieldRefAccess<SpriteBatch, SpriteSortMode>("_sortMode");
            harmony.Patch(draw, transpiler: new HarmonyMethod(typeof(MapGeometry), nameof(ReplaceTiles)) { priority = Priority.Last });
            harmony.Patch(damage, prefix: new HarmonyMethod(typeof(MapGeometry), nameof(BeforeDamage)) { priority = Priority.Last });
            gate.Activate(value => Installed = value);
            Plugin.TryInstall("structure-only passes", () => InstallLayers(harmony));
        }

        private static void InstallLayers(Harmony harmony)
        {
            var draw = AccessTools.DeclaredMethod(typeof(Submarine), "DrawBack");
            var filters = typeof(GameScreen).GetNestedType("<>c", BindingFlags.NonPublic | BindingFlags.Public);
            if (filters == null) return;
            ahead = AccessTools.DeclaredMethod(filters, "<DrawMap>b__50_1");
            behind = AccessTools.DeclaredMethod(filters, "<DrawMap>b__50_3");
            var item = AccessTools.PropertyGetter(typeof(Item), "DrawBelowWater");
            var entity = AccessTools.PropertyGetter(typeof(MapEntity), "DrawBelowWater");
            layers = FeatureGate.Prepare("structure-only passes",
                FeatureGate.Audited(draw, "S8DACBA56D0F96FB82AF8B2D946A7BF3F446605E43F330DA8C213DF0F4636D8E1") &&
                FeatureGate.Audited(ahead, "S986F74958D543F52DDB5BF9EAA236C24178082A888272658F601E3DB66E855A7") &&
                FeatureGate.Audited(behind, "S8EA9D138383CDED7E16C38D8C2684D33F3B90825C6E9CB921D90A0F14855A21F") &&
                FeatureGate.Audited(item, "SC94A5C114C8E53471DE3574B89279D39E7662F9DEBC2B38251FD83F97631A6E8") &&
                FeatureGate.Audited(entity, "SF7012FD8915D80238D26EF98328C1622F4B01AB9193A2BD5CAEE1FAFF037B885"),
                draw, ahead, behind, item, entity, AccessTools.PropertyGetter(typeof(Item), "Sprite"),
                AccessTools.PropertyGetter(typeof(Item), "ForceDrawOverWater"), AccessTools.PropertyGetter(typeof(Item), "ParentInventory"),
                AccessTools.PropertyGetter(typeof(MapEntity), "SpriteDepth"), AccessTools.PropertyGetter(typeof(MapEntity), "SpriteDepthOverrideIsSet"),
                AccessTools.PropertyGetter(typeof(Sprite), "Depth"), AccessTools.PropertyGetter(typeof(Screen), "Selected"));
            if (layers == null) return;
            harmony.Patch(draw, prefix: new HarmonyMethod(typeof(MapGeometry), nameof(BeforeBack)) { priority = Priority.Last });
            layers.Activate(value => layersInstalled = value);
        }

        private static bool BeforeBack(SpriteBatch __0, bool __1, Predicate<MapEntity> __2)
        {
            if (__1 || __2 == null || !layersInstalled || !Active || GameMain.GameScreen == null) return true;
            var visible = Submarine.visibleEntities;
            if (visible == null || visible.Count < 128 || !layers.Allow()) return true;
            if (!ReferenceEquals(__2, frontFilter) && !ReferenceEquals(__2, backFilter))
            {
                if ((__2.Method != ahead && __2.Method != behind) || __2.GetInvocationList().Length != 1) return true;
                if (__2.Method == ahead) frontFilter = __2; else backFilter = __2;
            }
            var index = orders.GetValue(visible, _ => new DepthOrder());
            index.DrawBack(visible, __0, __2);
            return false;
        }

        private static bool Active => Installed && Settings.CacheMapGeometry && Thread.CurrentThread == GameMain.MainThread &&
            Screen.Selected == GameMain.GameScreen && gate.Allow();

        private sealed class DepthOrder
        {
            private readonly List<int> background = new();
            private int revision;
            private bool indexed;

            // Both audited predicates reject all items. Omit only native Item
            // instances whose getters are pure. Subclass getters still run.
            internal void DrawBack(List<MapEntity> visible, SpriteBatch batch, Predicate<MapEntity> filter)
            {
                int version = Revision(visible);
                if (!indexed || revision != version)
                {
                    background.Clear();
                    for (int i = 0; i < visible.Count; i++)
                        if (visible[i]?.GetType() != typeof(Item)) background.Add(i);
                    revision = version;
                    indexed = true;
                }
                var guard = visible.GetEnumerator();
                foreach (int index in background)
                {
                    var entity = visible[index];
                    if (entity.DrawBelowWater && filter(entity)) entity.Draw(batch, false, true);
                    // Preserve List<T>'s fail-fast behavior on a reentrant draw.
                    guard.MoveNext();
                }
            }

            private readonly List<(Structure Wall, float Depth)> input = new();
            private readonly List<int> order = new();
            private bool dirty;

            internal bool Prepare(List<MapEntity> visible, List<Structure> sorted)
            {
                int n = 0;
                foreach (var entity in visible)
                {
                    if (!(entity is Structure wall)) continue;
                    if (wall.GetType() != typeof(Structure)) return false;
                    if (!wall.DrawDamageEffect) continue;
                    float depth = wall.GetDrawDepth();
                    if (float.IsNaN(depth)) return false;
                    if (n == input.Count) { input.Add((wall, depth)); dirty = true; }
                    else if (!ReferenceEquals(input[n].Wall, wall) || input[n].Depth != depth)
                    { input[n] = (wall, depth); dirty = true; }
                    n++;
                }
                if (input.Count != n) { input.RemoveRange(n, input.Count - n); dirty = true; }
                if (dirty)
                {
                    order.Clear();
                    for (int i = 0; i < n; i++) order.Add(i);
                    order.Sort((a, b) => input[a].Depth == input[b].Depth ? a.CompareTo(b) : input[b].Depth.CompareTo(input[a].Depth));
                    dirty = false;
                }
                sorted.Clear();
                foreach (int index in order) sorted.Add(input[index].Wall);
                return true;
            }
        }

        private static bool BeforeDamage(SpriteBatch __0, Effect __1, bool __2, Predicate<MapEntity> __3)
        {
            if (__2 || __3 != null || !Active) return true;
            var visible = Submarine.visibleEntities;
            var sorted = Submarine.depthSortedDamageable;
            if (visible == null || !orders.GetValue(visible, _ => new DepthOrder()).Prepare(visible, sorted)) return true;
            foreach (var wall in sorted) wall.DrawDamage(__0, __1, false);
            return false;
        }

        private static IEnumerable<CodeInstruction> ReplaceTiles(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var calls = code.Where(op => op.Calls(tiled)).ToArray();
            if (calls.Length != 3 || calls.Any(op => op.labels.Count != 0 || op.blocks.Count != 0)) return code;
            for (int i = calls.Length - 1; i >= 0; i--)
            {
                code.InsertRange(code.IndexOf(calls[i]), new[] { new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldc_I4, i) });
                calls[i].opcode = OpCodes.Call;
                calls[i].operand = AccessTools.Method(typeof(MapGeometry), nameof(DrawTiles));
            }
            return code;
        }

        private static void DrawTiles(Sprite sprite, ISpriteBatch batch, Vector2 position, Vector2 size, SpriteEffects effects,
            float angle, Vector2? origin, Color? tint, Vector2? offset, Vector2? scale, float? depth, Structure wall, int slot)
        {
            if (Active && angle == 0f && sprite.rotation == 0f && !wall.HasDamage && depth.HasValue &&
                wall.GetType() == typeof(Structure) && sprite.GetType() == typeof(Sprite) && batch.GetType() == typeof(SpriteBatch) &&
                sortMode((SpriteBatch)batch) != SpriteSortMode.Immediate && scale.HasValue && sprite.Texture is Texture2D texture)
            {
                Rectangle src = sprite.SourceRect;
                Vector2 factor = scale.GetValueOrDefault(), start = offset.GetValueOrDefault();
                float nx = size.X / (src.Width * factor.X), ny = size.Y / (src.Height * factor.Y);
                if (nx > 0 && ny > 0 && (nx > 1 || ny > 1) && (nx + 2) * (ny + 2) <= 256)
                {
                    if (!surfaces.TryGetValue(wall, out var slots)) slots = surfaces.GetValue(wall, _ => new Mesh[3]);
                    var mesh = slots[slot] ??= new Mesh();
                    ref var layout = ref mesh.Layout;
                    if (!ReferenceEquals(layout.Texture, texture) || layout.Source != src || layout.Size != size ||
                        layout.Effects != effects || layout.Start != start || layout.Scale != factor)
                    {
                        layout = default;
                        mesh.Quads.Clear();
                        sprite.DrawTiled(mesh, Vector2.Zero, size, effects, startOffset: offset, textureScale: scale);
                        if (!Installed) { sprite.DrawTiled(batch, position, size, effects, angle, origin, tint, offset, scale, depth); return; }
                        layout = (texture, src, size, effects, start, factor);
                        mesh.Vertices = null;
                    }
                    mesh.Render(batch, texture, position - origin.GetValueOrDefault(), tint.GetValueOrDefault(Color.White), depth.GetValueOrDefault());
                    return;
                }
            }
            sprite.DrawTiled(batch, position, size, effects, angle, origin, tint, offset, scale, depth);
        }

        // Ask the game to slice and flip at local origin. Reconstruct positions in
        // native order (local + translation, then width/height) to avoid drift.
        private sealed class Mesh : ISpriteBatch
        {
            internal (Texture2D Texture, Rectangle Source, Vector2 Size, SpriteEffects Effects, Vector2 Start, Vector2 Scale) Layout;
            internal readonly List<(Vector2 Pos, Vector2 Size, Vector2 TL, Vector2 BR)> Quads = new();
            internal VertexPositionColorTexture[] Vertices;
            private Vector2 last;
            private Color tint;
            private float depth;

            public void Draw(Texture2D texture, Vector2 position, Rectangle? sourceRectangle, Color color,
                float rotation, Vector2 origin, Vector2 scale, SpriteEffects effects, float layerDepth)
            {
                Rectangle rect = sourceRectangle.Value;
                Vector2 texel = new Vector2(1f / texture.Width, 1f / texture.Height);
                Vector2 tl = new Vector2(rect.X, rect.Y) * texel, br = new Vector2(rect.Right, rect.Bottom) * texel;
                if ((effects & SpriteEffects.FlipHorizontally) != 0) (tl.X, br.X) = (br.X, tl.X);
                if ((effects & SpriteEffects.FlipVertically) != 0) (tl.Y, br.Y) = (br.Y, tl.Y);
                Quads.Add((position, new Vector2(rect.Width, rect.Height) * scale, tl, br));
            }
            public void Draw(Texture2D texture, VertexPositionColorTexture[] vertices, float layerDepth, int? count = null)
                => gate.Retire("unexpected prebuilt sprite in a tiled surface");

            internal void Render(ISpriteBatch batch, Texture2D texture, Vector2 shift, Color color, float z)
            {
                if (Vertices == null || last != shift || tint != color || depth != z)
                {
                    bool refresh = Vertices == null || tint != color || depth != z;
                    var v = Vertices ??= new VertexPositionColorTexture[Quads.Count * 4];
                    int i = 0;
                    foreach (ref readonly var q in CollectionsMarshal.AsSpan(Quads))
                    {
                        Vector2 p = q.Pos + shift, r = p + q.Size;
                        if (refresh)
                        {
                            v[i].TextureCoordinate = q.TL;
                            v[i+1].TextureCoordinate = new Vector2(q.BR.X, q.TL.Y);
                            v[i+2].TextureCoordinate = new Vector2(q.TL.X, q.BR.Y);
                            v[i+3].TextureCoordinate = q.BR;
                            v[i].Color = v[i+1].Color = v[i+2].Color = v[i+3].Color = color;
                        }
                        v[i++].Position = new Vector3(p, z);
                        v[i++].Position = new Vector3(r.X, p.Y, z);
                        v[i++].Position = new Vector3(p.X, r.Y, z);
                        v[i++].Position = new Vector3(r, z);
                    }
                    last = shift; tint = color; depth = z;
                }
                batch.Draw(texture, Vertices, z);
            }
        }

        internal static void ReleaseRound() { RoundRetention.Detach(surfaces); RoundRetention.Detach(orders); }
        internal static void Reset()
        {
            Installed = layersInstalled = false;
            frontFilter = backFilter = null;
            surfaces = new();
            orders = new();
        }
    }
}
