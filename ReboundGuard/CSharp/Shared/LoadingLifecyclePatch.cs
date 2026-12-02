using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Barotrauma.LuaCs;
using HarmonyLib;

namespace ReboundGuard
{
    internal static class LoadingLifecyclePatch
    {
        private static FieldInfo ownerField, stateField;
        internal static bool Installed;
        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.FixReferenceEnumerationLifetime)) return;
            MethodInfo getter = AccessTools.PropertyGetter(typeof(AssemblyLoader), "AssemblyReferences");
            Type iterator = getter?.GetCustomAttribute<IteratorStateMachineAttribute>()?.StateMachineType;
            MethodInfo move = iterator == null ? null : AccessTools.Method(iterator, "MoveNext");
            if (getter == null || move == null) return;
            MethodInfo dispose = AccessTools.Method(iterator, "System.IDisposable.Dispose");
            // The LuaCs 1.15 plugin keeps this getter's source unchanged, including the
            // missing try/finally around AreOperationRunning, so the fix still applies.
            bool known = false;
            if (dispose != null)
            {
                string getterHash = Hash(getter), moveHash = Hash(move), disposeHash = Hash(dispose);
                foreach (var audited in Fingerprints.ReferenceIterator)
                    known |= audited.Getter == getterHash && audited.Move == moveHash && audited.Dispose == disposeHash;
            }
            ownerField = AccessTools.Field(iterator, "<>4__this");
            stateField = AccessTools.Field(iterator, "<>1__state");
            if (!known || dispose == null || ownerField == null || stateField == null ||
                PatchSafety.HasForeignPatch(getter) || PatchSafety.HasForeignPatch(move) || PatchSafety.HasForeignPatch(dispose))
            { Plugin.Log("reference enumeration lifetime fix not installed: unknown code or competing patch"); return; }
            // The tiny getter can be inlined into already compiled consumers.
            // Patch the actual iterator methods instead of relying on that getter.
            harmony.Patch(dispose, prefix: new HarmonyMethod(typeof(LoadingLifecyclePatch), nameof(BeforeDispose)),
                finalizer: new HarmonyMethod(typeof(LoadingLifecyclePatch), nameof(AfterDispose)));
            Installed = true;
            Plugin.Log("reference enumeration lifetime fix installed: operation count released on early iterator disposal");
        }
        private static string Hash(MethodInfo method) => Convert.ToHexString(SHA256.HashData(method.GetMethodBody().GetILAsByteArray()));
        private static void BeforeDispose(object __instance, out AssemblyLoader __state)
        {
            int state = (int)stateField.GetValue(__instance);
            // Trusted compiler state machine: 2 = yielded reference; -3 = in
            // protected foreach. State 1 is the sentinel before incrementing.
            __state = state == 2 || state == -3 ? (AssemblyLoader)ownerField.GetValue(__instance) : null;
        }
        private static void AfterDispose(AssemblyLoader __state)
        {
            // Original Dispose still releases the inner enumerator and sets
            // its completed state. This adds only the missing counter release.
            if (__state != null && Settings.FixReferenceEnumerationLifetime) __state.AreOperationRunning = false;
        }
    }
}
