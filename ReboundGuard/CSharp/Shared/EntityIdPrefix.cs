using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using Barotrauma;
using HarmonyLib;
using Registry = System.Collections.Generic.Dictionary<ushort, Barotrauma.Entity>;

namespace ReboundGuard
{
    // FindFreeId walks [offset,65532) from scratch on every allocation.
    // The native loop itself proves that [offset,result) was occupied. Only
    // advance its local starting point while all those keys must still exist.
    internal static class EntityIdPrefix
    {
        internal static bool Installed;
        internal static long Attempts, Hits, Skipped, Fallbacks;
        private static readonly AccessTools.FieldRef<Registry, int> Version =
            AccessTools.FieldRefAccess<Registry, int>("_version");
        private static readonly WeakReference<Registry> prior = new(null);
        private static FeatureGate gate;
        private static int count, stamp;
        private static ushort first, limit;
        private static bool observing, injected;

        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.IndexEntityIds) || Environment.Version.Major != 8) return;
            var find = AccessTools.DeclaredMethod(typeof(Entity),"FindFreeId",new[]{typeof(ushort)});
            gate = FeatureGate.Prepare("entity ID prefix",
                FeatureGate.Audited(find,"S04F4CB14100FA062E67B3C252A907FF5E908E11EDE8E700A60BC63A8A0698507"), find);
            if (gate == null) return;
            injected=false;
            harmony.Patch(find,transpiler:new HarmonyMethod(typeof(EntityIdPrefix),nameof(Rewrite)) { priority=Priority.Last });
            if (!injected) { Plugin.Log("entity ID prefix: native (unexpected loop)"); return; }
            gate.Activate(enabled => { Installed=enabled; if (!enabled) prior.SetTarget(null); });
        }

        private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions)
        {
            var code=instructions.ToList();
            var field=AccessTools.Field(typeof(Entity),"dictionary");
            int init=code.FindIndex(i=>i.opcode==OpCodes.Stloc_0);
            if (field==null || field.FieldType!=typeof(Registry) || init<1 ||
                code[init-1].opcode!=OpCodes.Ldarg_0 || code[init].labels.Count!=0 ||
                code[code.Count-1].opcode!=OpCodes.Ret || code[code.Count-1].labels.Count!=0 ||
                code[code.Count-2].opcode!=OpCodes.Ldloc_0)
            {
                // A later mod can rewrite the loop while Harmony rebuilds it.
                // Yield the unmodified stream instead of blocking that patch.
                gate?.Retire("changed ID search");
                return code;
            }
            injected=true;
            code.InsertRange(code.Count-1,new[] {new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldsfld,field),CodeInstruction.Call(typeof(EntityIdPrefix),nameof(Finish))});
            code.InsertRange(init,new[] {new CodeInstruction(OpCodes.Ldsfld,field),
                CodeInstruction.Call(typeof(EntityIdPrefix),nameof(Start))});
            return code;
        }

        private static ushort Start(ushort offset, Registry map)
        {
            if (Thread.CurrentThread!=GameMain.MainThread) return offset;
            observing=false;
            if (!Installed || !Settings.IndexEntityIds) return offset;
            Attempts++;
            if (offset>=65532 || map.Count<32 || map.GetType()!=typeof(Registry) ||
                !ReferenceEquals(map.Comparer,EqualityComparer<ushort>.Default) || !gate.Allow())
            {
                Fallbacks++;
                return offset;
            }
            int n=map.Count, v=Version(map);
            // .NET 8 increments version on insertion, not on removal or Clear.
            // Delta(version) - delta(Count) is nonnegative and includes every
            // removed key, even after remove + reinsert. Capacity changes can
            // invalidate our proof unnecessarily, never turn a hole into a hit.
            bool reuse=prior.TryGetTarget(out var previous) && ReferenceEquals(previous,map) &&
                n>=count && (long)v-stamp==n-count && first<=offset && offset<limit;
            if (!ReferenceEquals(previous,map)) prior.SetTarget(map);
            stamp=v; count=n;
            observing=true;
            if (!reuse)
            {
                first=limit=offset;
                Fallbacks++;
                return offset;
            }
            Hits++;
            Skipped+=limit-offset;
            return limit;
        }

        private static ushort Finish(ushort result,ushort offset,Registry map)
        {
            if (Thread.CurrentThread!=GameMain.MainThread || !observing) return result;
            observing=false;
            if (Installed && result>=offset && result<=65532 && map.Count==count && Version(map)==stamp &&
                prior.TryGetTarget(out var previous) && ReferenceEquals(previous,map))
                limit=result;
            else prior.SetTarget(null);
            return result;
        }

        internal static void Reset()
        {
            Installed=observing=injected=false;
            prior.SetTarget(null);
            Attempts=Hits=Skipped=Fallbacks=0;
            count=stamp=first=limit=0;
        }
    }
}
