using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Barotrauma;
using FarseerPhysics;
using HarmonyLib;

namespace ReboundGuard
{
    // 1.15 keeps PhysicsBody.ActiveBodyList (enabled, non-static bodies) as a List and updates
    // it with Contains + Add/Remove on every Enabled/BodyType change and in Remove(): O(n)
    // each, and 1.15 toggles bodies more often (off-screen ragdolls are disabled aggressively).
    // A body -> index map with swap-removal makes membership O(1). Iteration order changes,
    // but vanilla only iterates the list for per-body local work (PhysicsBody.Update,
    // SetPrevTransform). Every operation validates the map against the list and rebuilds it
    // if anything else mutated the list.
    internal static class ActiveBodyIndex
    {
        private static readonly string[] Audited =
        {
            "4A5F982554B9C1AB30B2E176CCAB89871A69A5D393085B1DED33EF9816FD0FB7", // AddOrRemoveToActiveBodyList, 1.15.33.2 server win+linux
            "7E6B1D8C1621859EEA3AA0458AC3998998BD2A9820319958FF74749603B8CA31", // Remove, 1.15.33.2 server win+linux
            "SACBB1CF9C3CFB083E209A6696E098509DC43B62A8A1EDB410E542A7AE7AA1B41", // semantic (client/server 1.15.33.2)
            "SCE57C9B80CF487D78595881A68FEBC9EC8617230981FB81B3E5A1435CE5B8882", // semantic (client/server 1.15.33.2)
        };
        private static readonly AccessTools.FieldRef<List<PhysicsBody>> ActiveList = AccessTools.StaticFieldRefAccess<List<PhysicsBody>>(AccessTools.Field(typeof(PhysicsBody), "activeBodyList"));
        private static readonly AccessTools.FieldRef<PhysicsBody, bool> IsEnabled = AccessTools.FieldRefAccess<PhysicsBody, bool>("isEnabled");
        private static readonly Dictionary<PhysicsBody, int> Positions = new Dictionary<PhysicsBody, int>(ReferenceEqualityComparer.Instance);
        private static bool installed;
        private static long operations, rebuilds;

        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.IndexActiveBodyList) || !GameVersions.IsPluginEra(GameVersions.Current)) return;
            MethodInfo update = AccessTools.Method(typeof(PhysicsBody), "AddOrRemoveToActiveBodyList"), remove = AccessTools.Method(typeof(PhysicsBody), "Remove");
            if (!Fingerprints.Matches(update, Audited) || !Fingerprints.Matches(remove, Audited) || PatchSafety.HasForeignPatch(update) || PatchSafety.HasForeignPatch(remove))
            { Plugin.Log("active body index not installed: unaudited PhysicsBody code (" + GameVersions.Role + ")"); return; }
            Plugin.TryInstall("active body index", () =>
            {
                harmony.Patch(update, prefix: new HarmonyMethod(typeof(ActiveBodyIndex), nameof(BeforeAddOrRemove)));
                harmony.Patch(remove, transpiler: new HarmonyMethod(typeof(ActiveBodyIndex), nameof(RemoveTranspiler)));
                Positions.Clear(); installed = true;
                Plugin.Log("active body index installed: O(1) ActiveBodyList membership");
            });
        }

        // Vanilla: if (isEnabled && BodyType != Static) { if (!Contains) Add; } else Remove.
        private static bool BeforeAddOrRemove(PhysicsBody __instance)
        {
            if (IsEnabled(__instance) && __instance.BodyType != BodyType.Static) Add(__instance);
            else RemoveFromList(__instance);
            return false;
        }

        // Replace only "activeBodyList.Remove(this)" in PhysicsBody.Remove (not "list.Remove").
        internal static IEnumerable<CodeInstruction> RemoveTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            FieldInfo active = AccessTools.Field(typeof(PhysicsBody), "activeBodyList");
            MethodInfo listRemove = typeof(List<PhysicsBody>).GetMethod("Remove");
            int[] loads = Enumerable.Range(0, code.Count).Where(i => code[i].LoadsField(active)).ToArray();
            if (loads.Length != 1 || loads[0] + 3 >= code.Count || code[loads[0] + 1].opcode != OpCodes.Ldarg_0 || !code[loads[0] + 2].Calls(listRemove) || code[loads[0] + 3].opcode != OpCodes.Pop)
                throw new InvalidOperationException("Unknown PhysicsBody.Remove activeBodyList removal");
            int at = loads[0];
            // ldsfld activeBodyList; ldarg.0; callvirt Remove; pop  ->  nop; ldarg.0; call RemoveFromList; nop
            code[at].opcode = OpCodes.Nop; code[at].operand = null;
            code[at + 2].opcode = OpCodes.Call; code[at + 2].operand = AccessTools.Method(typeof(ActiveBodyIndex), nameof(RemoveFromList));
            code[at + 3].opcode = OpCodes.Nop;
            return code;
        }

        private static bool degraded; // the list holds a duplicate: behave exactly like vanilla

        private static void Add(PhysicsBody body)
        {
            List<PhysicsBody> list = ActiveList();
            if (!Settings.IndexActiveBodyList) { Positions.Clear(); if (!list.Contains(body)) list.Add(body); return; } // live off: vanilla; index rebuilt when back on
            operations++;
            if (!Sync(list, body)) { if (!list.Contains(body)) list.Add(body); return; }
            if (Positions.ContainsKey(body)) return;
            Positions[body] = list.Count; list.Add(body);
        }

        internal static void RemoveFromList(PhysicsBody body)
        {
            List<PhysicsBody> list = ActiveList();
            if (!Settings.IndexActiveBodyList) { Positions.Clear(); list.Remove(body); return; }
            operations++;
            if (!Sync(list, body)) { list.Remove(body); return; }
            if (!Positions.TryGetValue(body, out int index)) return; // not a member: vanilla Remove is a no-op
            int last = list.Count - 1;
            PhysicsBody moved = list[last];
            list[index] = moved; Positions[moved] = index;
            list.RemoveAt(last); Positions.Remove(body);
        }

        // Makes Positions mirror the list (as far as this body and the count can tell);
        // false when the list cannot be indexed (duplicates).
        private static bool Sync(List<PhysicsBody> list, PhysicsBody body)
        {
            if (degraded) { Rebuild(list); if (degraded) return false; }
            bool stale = Positions.TryGetValue(body, out int index) ? !Valid(list, body, index) : Positions.Count != list.Count;
            if (stale) Rebuild(list);
            return !degraded;
        }

        private static bool Valid(List<PhysicsBody> list, PhysicsBody body, int index) => index < list.Count && ReferenceEquals(list[index], body);

        private static void Rebuild(List<PhysicsBody> list)
        {
            rebuilds++;
            Positions.Clear(); degraded = false;
            for (int i = 0; i < list.Count; i++)
            {
                if (!Positions.TryAdd(list[i], i)) { Positions.Clear(); degraded = true; return; }
            }
        }

        internal static string Report()
        {
            MetricsCsv.Record("active_body_ops", operations); MetricsCsv.Record("active_body_rebuilds", rebuilds);
            string text = "active body index: installed=" + installed + "; operations=" + operations + "; rebuilds=" + rebuilds + "; active=" + ActiveList().Count;
            operations = rebuilds = 0;
            return text;
        }
        internal static void Reset() { installed = false; degraded = false; Positions.Clear(); operations = rebuilds = 0; }
    }
}
