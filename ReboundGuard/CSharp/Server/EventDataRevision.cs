using System;
using System.Runtime.CompilerServices;
using System.Threading;
using Barotrauma.Networking;
using HarmonyLib;

namespace ReboundGuard
{
    // List._version cannot see SetData on an existing entry. Both indexes
    // invalidate lazily on a replacement. Ordinary CreateEvent calls SetData
    // before indexing a fresh event, so the first write must not dirty all lists.
    internal static class EventDataRevision
    {
        private static readonly ConditionalWeakTable<NetEntityEvent, object> indexedNull = new();
        private static readonly object marker = new object();
        private static bool installed;
        private static long revision;
        internal static long Current => Interlocked.Read(ref revision);

        internal static void Install(Harmony h)
        {
            if (installed) return;
            var setter = AccessTools.Method(typeof(NetEntityEvent), nameof(NetEntityEvent.SetData));
            if (SemanticFingerprint.Of(setter) != "S36C7494E014C14BCA06DD449F9097203E54D3D825AA6F2DCC2802170D3954C08" ||
                PatchSafety.HasForeignPatch(setter))
                throw new InvalidOperationException("unrecognized or patched SetData");
            h.Patch(setter, prefix: new HarmonyMethod(typeof(EventDataRevision), nameof(BeforeSetData)));
            installed = true;
        }

        internal static void TrackNull(NetEntityEvent ev) => indexedNull.GetValue(ev, _ => marker);

        private static void BeforeSetData(NetEntityEvent __instance, NetEntityEvent.IData __0)
        {
            if (__instance is ServerEntityEvent && !ReferenceEquals(__instance.Data, __0) &&
                (__instance.Data != null || indexedNull.TryGetValue(__instance, out _)))
                Interlocked.Increment(ref revision);
        }

        internal static void Reset()
        {
            indexedNull.Clear();
            installed = false;
            Interlocked.Increment(ref revision);
        }
    }
}
