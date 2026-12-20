using System;
using System.Linq;
using System.Reflection;
using Barotrauma;
using HarmonyLib;

namespace ReboundGuard
{
    // Diagnostic runs only. The standard profiler reports nested inclusive
    // totals, the worst step and current-thread allocations for these targets.
    internal static class CrewTimings
    {
        internal static void Install(Harmony harmony)
        {
            if (!Settings.DetailedProfiling || !Settings.ProfileCharacterUpdates) return;
            int count=0;
            void Add(Type type,string name,int parameterCount=-1)
            {
                var method=type.GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public |
                    BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                    .Where(m=>m.Name==name && (parameterCount<0 || m.GetParameters().Length==parameterCount)).ToArray();
                if (method.Length!=1) return;
                SubsystemProfiler.Add(harmony,method[0]);
                count++;
            }
            Add(typeof(Character),"Update");
            Add(typeof(AICharacter),"Update");
            Add(typeof(CharacterHealth),"Update");
            Add(typeof(Character),"ApplyStatusEffects");
            Add(typeof(HumanAIController),"Update");
            Add(typeof(HumanAIController),"SpotEnemies");
            Add(typeof(EnemyAIController),"Update");
            Add(typeof(AIObjectiveManager),"SortObjectives");
            Add(typeof(AIObjectiveManager),"UpdateObjectives");
            Add(typeof(AIObjectiveManager),"DoCurrentObjective");
            Add(typeof(IndoorsSteeringManager),"Update");
            Add(typeof(PathFinder),"FindPath",13);
            Add(typeof(Character),"GetVisibleHulls");
            Add(typeof(HumanAIController),"CalculateHullSafety",8);
            // Global LuaCs bridge cost, not necessarily from Character.Update.
            var bridge=typeof(Barotrauma.LuaCs.HarmonyEventPatchesService);
            Add(bridge,"Affliction_Update_Post");
            Add(bridge,"StatusEffect_Apply_Pre");
            Add(bridge,"Character_DamageLimb_Pre");
            Plugin.Log("character timing probes installed="+count+"/17");
        }
    }
}
