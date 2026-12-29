using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Barotrauma;
using HarmonyLib;
using Rule = Barotrauma.CharacterParams.TargetParams;

namespace ReboundGuard
{
    // The compiler creates a capture for *every* AITarget, before even
    // ShouldBeIgnored. It only escapes as the LastAttackers predicate.
    // Reuse the invocation's own local until that point. No pool, shared
    // controller state, copied target list, or changes to decision order.
    internal static class CandidateLocals
    {
        internal static bool Installed;
        internal static long Scans;
        private static FeatureGate gate;
        private static bool written;
        private static ConstructorInfo ctor;

        internal static void Install(Harmony harmony)
        {
            if (!Settings.LabCandidateLocals || GameVersions.Current != new Version(1,15,41,0)) return;
            var update = AccessTools.DeclaredMethod(typeof(EnemyAIController), "UpdateTargets");
            var capture = AccessTools.Inner(typeof(EnemyAIController), "<>c__DisplayClass205_0");
            if (capture == null) return;
            ctor = AccessTools.Constructor(capture);
            gate = FeatureGate.Prepare("AI candidate locals",
                (FeatureGate.Audited(update, "SA70E53A7FDFCC050953FAEC27B37062FC86D6123953C03E7C4A2C8EB0F044DBA") ||
                 Linux11540.Match(update, "S305829797AA3B6D0DD2F701367B62EB5DD24F63D39DECF42C671DAECEC4C5D16")) &&
                FeatureGate.Audited(ctor, "S2B28784C512DF24167ECB69E310BAA8A8DA38CA2101D406030C7394CBBDF22BD") &&
                update.GetMethodBody().InitLocals, update, ctor);
            if (gate == null) return;
            written = false;
            harmony.Patch(update, transpiler: new HarmonyMethod(typeof(CandidateLocals), nameof(Rewrite)) { priority = Priority.Last });
            if (written) gate.Activate(value => Installed = value);
        }

        private static bool Begin()
        {
            if (!Installed || !Settings.LabCandidateLocals || System.Threading.Thread.CurrentThread != GameMain.MainThread ||
                !gate.Allow(true)) return false;
            Scans++;
            return true;
        }

        private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = instructions.ToList();
            int start = code.FindIndex(x => x.opcode == OpCodes.Newobj && Equals(x.operand, ctor));
            int escape = code.FindIndex(x => x.opcode == OpCodes.Ldftn && x.operand is MethodInfo m &&
                m.DeclaringType == ctor?.DeclaringType && m.Name == "<UpdateTargets>b__2");
            if (ctor == null || start < 0 || escape <= start + 5 || escape + 2 >= code.Count ||
                !code[start+1].IsStloc() ||
                !code[start+2].IsLdloc() || !Equals(code[start+1].operand, code[start+2].operand) ||
                !code[start+5].StoresField(AccessTools.Field(ctor.DeclaringType, "aiTarget")) ||
                code[escape+1].opcode != OpCodes.Newobj) return code;

            // Only this local can contain the capture. Its aiTarget field is
            // overwritten before all reads. isTargetInPlayerTeam is set just
            // before building the delegate. Once that happens the rest of this
            // invocation always takes the native allocation path, even when a
            // callback retains the delegate or reenters UpdateTargets.
            var reuse = generator.DeclareLocal(typeof(bool));
            var allocate = generator.DefineLabel();
            var assign = generator.DefineLabel();
            code.InsertRange(escape+2, new[] {
                new CodeInstruction(OpCodes.Ldc_I4_0), new CodeInstruction(OpCodes.Stloc, reuse)
            });
            var test = new CodeInstruction(OpCodes.Ldloc, reuse);
            test.MoveLabelsFrom(code[start]).MoveBlocksFrom(code[start]);
            code[start].labels.Add(allocate);
            code[start+2].labels.Add(assign);
            code.InsertRange(start, new[] {
                test, new CodeInstruction(OpCodes.Brfalse, allocate),
                new CodeInstruction(code[start+2].opcode, code[start+2].operand),
                new CodeInstruction(OpCodes.Brtrue, assign)
            });
            code.InsertRange(0, new[] {
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(CandidateLocals), nameof(Begin))),
                new CodeInstruction(OpCodes.Stloc, reuse)
            });
            written = true;
            return code;
        }

        internal static void Reset() { Installed = written = false; Scans = 0; gate = null; ctor = null; }
    }

    // Keep the native character/structure logic and the sonar/door fallback.
    // A concrete List enumerator stays on the stack, including its mutation
    // checks. Without the optional negative filter every HasTag stays live.
    internal static class ItemTargetRules
    {
        internal static bool Installed;
        internal static long Scans;
        private static FeatureGate gate;
        private static bool written;

        internal static void Install(Harmony harmony)
        {
            if (!Settings.LabItemTargetRules || GameVersions.Current != new Version(1,15,41,0)) return;
            var method = AccessTools.DeclaredMethod(typeof(EnemyAIController), "GetTargetingTags");
            var rules = AccessTools.PropertyGetter(typeof(CharacterParams.AIParams), "Targets");
            gate = FeatureGate.Prepare("AI item rules",
                FeatureGate.Audited(method, "SD35F4067BD83853F3A203EA5F4FF7AA1BA3FD3DCC94E35B28008FC9611BA16BA") &&
                FeatureGate.Audited(rules, "S0FA5E6E25C9E1FF8F9990EC2428FA55E730D13B41D40AABDCD52877FDDB9445D"),
                method, rules);
            if (gate == null) return;
            written = false;
            harmony.Patch(method, transpiler: new HarmonyMethod(typeof(ItemTargetRules), nameof(Rewrite)) { priority = Priority.Last });
            if (written) gate.Activate(value => Installed = value);
        }

        // Lab-only hot loop. Test optimized JIT code from the first scan; no change to admission.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
        private static bool Scan(IEnumerable<Rule> source, Item item, List<Identifier> tags)
        {
            if (!Installed || !Settings.LabItemTargetRules || System.Threading.Thread.CurrentThread != GameMain.MainThread ||
                source == null || source.GetType() != typeof(List<Rule>) || !gate.Allow()) return false;
            Scans++;
            if (Settings.LabItemTagScreen && ItemTagScreen.TryScan((List<Rule>)source, item, tags)) return true;
            foreach (var rule in (List<Rule>)source)
                if (item.HasTag(rule.Tag)) tags.Add(rule.Tag);
            return true;
        }

        private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = instructions.ToList();
            var rules = AccessTools.PropertyGetter(typeof(CharacterParams.AIParams), "Targets");
            var tags = AccessTools.Field(typeof(EnemyAIController), "_targetingTags");
            int i = code.FindIndex(x => x.Calls(rules)) + 1;
            int end = code.FindIndex(i, x => x.opcode == OpCodes.Endfinally) + 1;
            if (i < 8 || end <= i || end + 1 >= code.Count || !code[i-5].IsLdloc() ||
                code[i-7].opcode != OpCodes.Isinst || !Equals(code[i-7].operand, typeof(Item)) ||
                !code[i-6].IsStloc() || !Equals(code[i-6].operand, code[i-5].operand) ||
                !code[i].Calls(AccessTools.Method(typeof(IEnumerable<Rule>), "GetEnumerator")) ||
                code[end].opcode != OpCodes.Ldarg_0 || !code[end+1].LoadsField(tags) ||
                code[i].blocks.Count != 0 || code[i].labels.Count != 0) return code;
            var slow = generator.DefineLabel();
            var resume = generator.DefineLabel();
            code[i].labels.Add(slow);
            code[end].labels.Add(resume);
            code.InsertRange(i, new[] {
                new CodeInstruction(OpCodes.Dup),
                new CodeInstruction(code[i-5].opcode, code[i-5].operand),
                new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldfld, tags),
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(ItemTargetRules), nameof(Scan))),
                new CodeInstruction(OpCodes.Brfalse, slow), new CodeInstruction(OpCodes.Pop),
                new CodeInstruction(OpCodes.Br, resume)
            });
            written = true;
            return code;
        }

        internal static void Reset() { Installed = written = false; Scans = 0; gate = null; }
    }
}
