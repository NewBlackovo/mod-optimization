using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Particles;
using HarmonyLib;

namespace ReboundGuard
{
    // Frame-rate trade-offs (client only, off by default, switchable live in F7 / "rg set").
    // They are NOT equivalent: each removes a visual detail that matters little in a heavy fight.
    // Nothing here touches the simulation, damage, sounds or anything another player sees.
    //
    // 1. SkipProjectileTrailParticles: particles that a projectile's OnActive status effects emit while it
    //    is flying (trails, glows: TSM bolts emit 50-300 per second each, 东方 danmaku has 65 such bullet
    //    types). Impact effects (OnImpact), explosions and all other particles stay.
    // 2. ProjectileLightsNoShadows: lights carried by flying projectiles (flares, glowing danmaku) do not
    //    cast shadows while in flight. Moving shadow lights need their light volume recalculated and
    //    compete with the sub's own lights for the visible shadow-light budget. The light itself stays.
    //    The original setting is restored as soon as the projectile stops (or the switch is turned off).
    public static class FpsTradeoffs
    {
        internal static bool Installed;
        private static long trailParticlesSkipped, lightsChanged;
        [ThreadStatic] private static bool suppressEmit;
        private static readonly ConditionalWeakTable<LightComponent, object> changedLights = new ConditionalWeakTable<LightComponent, object>();
        private static PropertyInfo lightProperty;
        private static int changedCount;

        internal static void Install(Harmony harmony)
        {
            Reset();
            MethodInfo apply = AccessTools.Method(typeof(StatusEffect), "ApplyProjSpecific");
            MethodInfo emit = FindEmit();
            MethodInfo lightUpdate = AccessTools.Method(typeof(LightComponent), "Update", new[] { typeof(float), typeof(Camera) });
            lightProperty = AccessTools.Property(typeof(LightComponent), "Light");
            if (apply == null || emit == null || lightUpdate == null || lightProperty == null || !BindEffectType()) { Plugin.Log("fps trade-offs not installed: methods not found"); return; }
            harmony.Patch(apply, prefix: new HarmonyMethod(typeof(FpsTradeoffs), nameof(BeforeApply)), finalizer: new HarmonyMethod(typeof(FpsTradeoffs), nameof(AfterApply)));
            harmony.Patch(emit, prefix: new HarmonyMethod(typeof(FpsTradeoffs), nameof(BeforeEmit)));
            harmony.Patch(lightUpdate, postfix: new HarmonyMethod(typeof(FpsTradeoffs), nameof(AfterLightUpdate)));
            Installed = true;
            Plugin.Log("fps trade-offs installed: projectile trail particles=" + (Settings.SkipProjectileTrailParticles ? "skipped" : "shown") + ", projectile light shadows=" + (Settings.ProjectileLightsNoShadows ? "off" : "on"));
        }

        // StatusEffect's action type ("type" field in 1.15.33, "Type" in other builds).
        private static Func<StatusEffect, ActionType> effectType;
        private static ActionType EffectType(StatusEffect effect) => effectType(effect);
        private static bool BindEffectType()
        {
            FieldInfo field = AccessTools.Field(typeof(StatusEffect), "type");
            if (field != null && field.FieldType == typeof(ActionType)) { var read = AccessTools.FieldRefAccess<StatusEffect, ActionType>(field); effectType = e => read(e); return true; }
            MethodInfo getter = AccessTools.PropertyGetter(typeof(StatusEffect), "Type");
            if (getter != null && getter.ReturnType == typeof(ActionType)) { effectType = AccessTools.MethodDelegate<Func<StatusEffect, ActionType>>(getter); return true; }
            return false;
        }

        // The public Emit(deltaTime, position, ...) overload with the most parameters: every other overload and
        // StatusEffect's particle code end up in it (the parameter list differs between game builds).
        internal static MethodInfo FindEmit()
        {
            MethodInfo best = null;
            foreach (MethodInfo m in AccessTools.GetDeclaredMethods(typeof(ParticleEmitter)))
            {
                var p = m.GetParameters();
                if (m.Name != "Emit" || m.IsStatic || p.Length < 2 || p[0].ParameterType != typeof(float) || p[1].ParameterType != typeof(Microsoft.Xna.Framework.Vector2)) continue;
                if (best == null || p.Length > best.GetParameters().Length) best = m;
            }
            return best;
        }

        private static bool Flying(Item item) => item.GetComponent<Projectile>() is Projectile p && p.IsActive;

        private static void BeforeApply(StatusEffect __instance, Entity entity, out bool? __state)
        {
            __state = suppressEmit;
            suppressEmit = Settings.SkipProjectileTrailParticles && entity is Item item && EffectType(__instance) == ActionType.OnActive && Flying(item);
        }
        private static void AfterApply(bool? __state)
        {
            // Another prefix can skip ours, leaving no scope to restore.
            if (__state.HasValue) suppressEmit = __state.Value;
        }

        private static bool BeforeEmit()
        {
            if (!suppressEmit) return true;
            trailParticlesSkipped++;
            return false;
        }

        private static void AfterLightUpdate(LightComponent __instance)
        {
            bool want = Settings.ProjectileLightsNoShadows && Flying(__instance.Item);
            if (!want && (changedCount == 0 || !changedLights.TryGetValue(__instance, out _))) return; // nothing to do or restore
            var light = __instance.Light;
            if (light == null) return;
            if (want)
            {
                if (light.CastShadows) { light.CastShadows = false; changedLights.AddOrUpdate(__instance, null); changedCount++; lightsChanged++; }
            }
            else
            {
                light.CastShadows = __instance.CastShadows; // the component's own (XML/editor) value
                if (changedLights.Remove(__instance)) changedCount--;
            }
        }

        internal static string Report()
        {
            MetricsCsv.Record("trail_particles_skipped", trailParticlesSkipped);
            string text = "fps trade-offs: installed=" + Installed + "; skip_trails=" + Settings.SkipProjectileTrailParticles + " (skipped " + trailParticlesSkipped +
                "); light_no_shadows=" + Settings.ProjectileLightsNoShadows + " (changed " + lightsChanged + ")";
            trailParticlesSkipped = lightsChanged = 0;
            return text;
        }
        internal static void Reset() { Installed = false; trailParticlesSkipped = lightsChanged = 0; }
    }
}
