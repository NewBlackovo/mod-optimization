using System.Collections.ObjectModel;
using System.Reflection;
using HarmonyLib;

namespace ReboundGuard
{
    internal static class PatchSafety
    {
        // Patches.Owners builds a HashSet, five LINQ projections and a list.
        // Inspect the same five groups directly; never cache across steps.
        internal static bool HasForeignPatch(MethodBase method)
        {
            if (method == null) return true;
            return HasForeignPatch(Harmony.GetPatchInfo(method));
        }
        internal static bool HasForeignPatch(Patches patches) => patches != null &&
            (Foreign(patches.Prefixes) || Foreign(patches.Postfixes) || Foreign(patches.Transpilers) ||
             Foreign(patches.Finalizers) || Foreign(patches.ILManipulators));
        // For per-item / per-call hot paths: Harmony.GetPatchInfo takes a lock and a dictionary lookup,
        // which at millions of calls per second costs more than the optimization saves (measured: the
        // position interval shortcut was slower than vanilla while checking on every call). The result is
        // re-evaluated at most once per second. Mods patch at load time; a patch added mid-round makes the
        // feature fall back to the original within one second.
        internal sealed class Watch
        {
            private readonly MethodBase[] methods;
            private long nextCheck;
            private bool foreign;
            internal Watch(params MethodBase[] methods) { this.methods = methods; }
            // A history window must never escape to another mod's serializer.
            // Diagnostic queries run only on a conflict, never per object.
            internal string DescribeConflict()
            {
                foreach (var method in methods)
                {
                    if (method == null) return "missing patch dependency";
                    var info = Harmony.GetPatchInfo(method);
                    if (info == null) continue;
                    foreach (string owner in info.Owners)
                        if (owner != Plugin.HarmonyId)
                            return method.DeclaringType?.Name + "." + method.Name + " owner=" + owner;
                }
                return "patch changed";
            }
            internal bool ForeignNow()
            {
                foreach (var method in methods) if (HasForeignPatch(method)) return true;
                return false;
            }
            internal bool Foreign()
            {
                long now = System.Environment.TickCount64;
                if (now >= nextCheck)
                {
                    foreign = ForeignNow(); nextCheck = now + 1000;
                }
                return foreign;
            }
        }
        internal static bool Foreign(ReadOnlyCollection<Patch> patches)
        {
            for (int i = 0; i < patches.Count; i++) if (patches[i].owner != Plugin.HarmonyId) return true;
            return false;
        }
    }
}
