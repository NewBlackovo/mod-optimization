using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

namespace ReboundGuard
{
    internal static class ItemCreation
    {
        internal static bool Installed;
        internal static bool TypesReady => typesActive;
        internal static bool DefaultsReady => defaultsActive;
        internal static long ComponentCalls, ComponentHits, DefaultCalls, DefaultHits;
        private static bool typesActive, defaultsActive, typesRewritten;
        private static FeatureGate types, defaults;
        private static ImmutableArray<Type> revision;
        private static readonly Dictionary<Identifier, int> builtins = new();
        private static Type[] nativePrefix = Array.Empty<Type>();

        internal static void Install(Harmony harmony)
        {
            Plugin.TryInstall("entity ID prefix", () => EntityIdPrefix.Install(harmony));
            if (!Settings.Wanted(Settings.AccelerateItemCreation)) return;
            Plugin.TryInstall("item XML lookup", () => ItemXmlLookup.Install(harmony));
            Plugin.TryInstall("component types", () => InstallTypes(harmony));
            Plugin.TryInstall("item property defaults", () => InstallDefaults(harmony));
        }

        private static void InstallTypes(Harmony harmony)
        {
            var load = AccessTools.DeclaredMethod(typeof(ItemComponent), "Load", new[] { typeof(ContentXElement), typeof(Item), typeof(bool) });
            types = FeatureGate.PrepareComponentLookup(
                (FeatureGate.Audited(load, "SAE2BE7FC6E612293C6E1C2EB13B0301315BCD6A4DDE2040F0863DCDF1545FA0B",
                    "SA66545780FA44C06FD3E08DCCB6B3B479DEC551417304654F7217F00BC699A7B")
                 || Linux11540.Match(load, "S6C69055DB8107A347AADE1704297CEDBEFB42FD567F8BDD840604FEE5B4B071E")
                 // In 1.15.40.2's Linux server only the locals after the lookup
                 // differ. The provider, predicate and first-match site agree.
                 || (GameVersions.Current == new Version(1,15,40,0) &&
                     Linux11540.Match(load, "SA637C7B39A05F3A6E93129EAE39A9AB7831C4CBC2567F96BBBD254C10464A855"))), load);
            if (types == null) return;
            typesRewritten = false;
            harmony.Patch(load, transpiler: new HarmonyMethod(typeof(ItemCreation), nameof(Rewrite)) { priority = Priority.Last });
            if (typesRewritten) types.Activate(value => { typesActive = value; Installed = value || defaultsActive; });
            else Plugin.Log("component types: native (lookup shape)");
        }

        // Custom component loaders can return their own result before the original
        // body is entered. Never skip a loader. The index lives inside the body,
        // after those prefixes, and still reads the actual provider result.
        internal static bool LoaderConflict(MethodBase load)
        {
            if (load == null) return true;
            var hooks = Harmony.GetPatchInfo(load);
            if (hooks == null) return false;
            if (PatchSafety.Foreign(hooks.Postfixes) || PatchSafety.Foreign(hooks.Transpilers) ||
                PatchSafety.Foreign(hooks.Finalizers) || PatchSafety.Foreign(hooks.ILManipulators)) return true;
            foreach (var patch in hooks.Prefixes)
            {
                if (patch.owner == Plugin.HarmonyId) continue;
                var fn = patch.PatchMethod;
                if (fn == null || !fn.IsStatic || fn.ReturnType != typeof(bool)) return true;
                var args = fn.GetParameters();
                if (args.Length != 3 || args[0].ParameterType != typeof(ContentXElement) ||
                    args[1].ParameterType != typeof(Item) || args[2].Name != "__result" ||
                    args[2].ParameterType != typeof(ItemComponent).MakeByRefType()) return true;
            }
            return false;
        }

        // The native Union visits built-ins first. For unknown names leave
        // plugin order, type resolution, error handling and logging untouched.
        // The original constructor and all callbacks run on both paths.
        private static Type Builtin(IEnumerable<Type> source, Identifier name)
        {
            if (!typesActive || !Settings.AccelerateItemCreation || Thread.CurrentThread != GameMain.MainThread) return null;
            ComponentCalls++;
            if (!types.Allow() || !(source is ImmutableArray<Type> all) || all.IsDefaultOrEmpty)
                return null;
            if (nativePrefix.Length == 0)
            {
                // LuaCs can append plugin types and re-box a fresh immutable
                // array on every call. Keep only the native prefix. Never cache
                // plugin objects, user Type proxies, or a lazy sequence.
                var native = typeof(ItemComponent).Assembly;
                var runtimeType = typeof(ItemComponent).GetType();
                int count = 0;
                while (count < all.Length && all[count]?.GetType() == runtimeType &&
                       all[count].Assembly == native) count++;
                if (count == 0) return null;
                var prefix = new Type[count];
                builtins.Clear();
                for (int i = 0; i < count; i++)
                {
                    prefix[i] = all[i];
                    builtins.TryAdd(prefix[i].Name.ToIdentifier(), i);
                }
                if (count == all.Length) revision = all;
                nativePrefix = prefix;
            }
            if (all.Length < nativePrefix.Length || !builtins.TryGetValue(name, out int index)) return null;
            // Prove the first match in THIS provider result. A changed or
            // shadowing type before the candidate always takes the original path.
            if (all != revision)
                for (int i = 0; i <= index; i++)
                    if (!ReferenceEquals(all[i], nativePrefix[i])) return null;
            Type type = nativePrefix[index];
            if (type.Name != name) return null;
            ComponentHits++;
            return type;
        }

        private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = instructions.ToList();
            if (code.Count < 29 || code[5].opcode != OpCodes.Stfld || !(code[5].operand is FieldInfo id) ||
                id.FieldType != typeof(Identifier) || !(code[6].operand is MethodInfo get) || get.Name != "GetDerivedNonAbstract" ||
                !(code[26].operand is MethodInfo find) || find.Name != "FirstOrDefault" || code[27].opcode != OpCodes.Stloc_1)
            {
                typesRewritten = false;
                types?.Retire("lookup shape changed");
                return code;
            }
            // Leave the provider and all of its LuaCs hooks in place. Reuse
            // its actual result on a miss, without invoking it twice.
            var found = generator.DefineLabel();
            var fallback = generator.DefineLabel();
            code[7].labels.Add(fallback);
            code[28].labels.Add(found);
            code.InsertRange(7, new[] {
                new CodeInstruction(OpCodes.Dup), new CodeInstruction(OpCodes.Ldloc_0),
                new CodeInstruction(OpCodes.Ldfld, id), CodeInstruction.Call(typeof(ItemCreation), nameof(Builtin)),
                new CodeInstruction(OpCodes.Stloc_1), new CodeInstruction(OpCodes.Ldloc_1), new CodeInstruction(OpCodes.Brfalse, fallback),
                new CodeInstruction(OpCodes.Pop), new CodeInstruction(OpCodes.Br, found)
            });
            typesRewritten = true;
            return code;
        }

        private static void InstallDefaults(Harmony harmony)
        {
            var apply = AccessTools.DeclaredMethod(typeof(SerializableProperty), "DeserializeProperties");
            var get = AccessTools.DeclaredMethod(typeof(SerializableProperty), "GetProperties", new[] { typeof(object) });
            defaults = FeatureGate.Prepare("item property defaults",
                FeatureGate.Audited(apply, "SA1A47BF9532E1BA38C8DFCCBC974E3607BF606BDB18BA0AEDB70431F90C4F516") &&
                (FeatureGate.Audited(get, "S4F2CF923E8CA279EC0DD9352D20CA8C1D926FA890DCCCB9E8A30CC49EEABF861")
                 || Linux11540.Match(get, "S5492052BA815836BC2FB301F9C665D1DAE43DFDA7E186F3AA723E7C79226CF0C")),
                apply, get);
            if (defaults == null) return;
            harmony.Patch(apply, prefix: new HarmonyMethod(typeof(ItemCreation), nameof(BeforeDefaults)) { priority = Priority.Last });
            defaults.Activate(value => { defaultsActive = value; Installed = value || typesActive; });
        }

        // Attribute arrays are public. Read the first Serialize attribute live
        // rather than caching defaults a preceding setter could have changed.
        private static Serialize First(SerializableProperty property)
        {
            foreach (Attribute attribute in property.Attributes)
                if (attribute is Serialize serialize) return serialize;
            return null;
        }

        private static bool BeforeDefaults(object __0, XElement __1, ref Dictionary<Identifier, SerializableProperty> __result)
        {
            if (!defaultsActive || !Settings.AccelerateItemCreation || !(__0 is Item || __0 is ItemComponent) ||
                Thread.CurrentThread != GameMain.MainThread)
                return true;
            DefaultCalls++;
            if (__0.GetType().Assembly != typeof(Item).Assembly || !defaults.Allow()) return true;
            var properties = SerializableProperty.GetProperties(__0);
            foreach (var property in properties.Values)
            {
                var custom = property.GetAttribute<CustomDefaultValueAttribute>();
                if (custom != null) property.TrySetValue(__0, custom.GetCustomDefaultValue(__0));
                else if (First(property) is Serialize serialize) property.TrySetValue(__0, serialize.DefaultValue);
            }
            if (__1 != null)
                foreach (var attribute in __1.Attributes())
                    if (properties.TryGetValue(attribute.NameAsIdentifier(), out var property) && First(property) != null)
                        property.TrySetValue(__0, attribute.Value);
            DefaultHits++;
            __result = properties;
            return false;
        }

        internal static void Reset()
        {
            EntityIdPrefix.Reset();
            ItemXmlLookup.Reset();
            ComponentCalls=ComponentHits=DefaultCalls=DefaultHits=0;
            typesActive = defaultsActive = typesRewritten = Installed = false;
            nativePrefix = Array.Empty<Type>();
            revision = default;
            builtins.Clear();
        }
    }
}
