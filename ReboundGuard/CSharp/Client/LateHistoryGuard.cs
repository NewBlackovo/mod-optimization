using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma.Networking;
using HarmonyLib;

namespace ReboundGuard
{
    internal static partial class StatusReport
    {
        static partial void NetworkReport(ref string text) { text = LateHistoryGuard.Report(); }
    }

    // Opt-in client experiment. On 1.15.40, reading an old Initial after a
    // live update can re-arm firstNewID. The next live read then rewinds the
    // receiver. Only recognize a byte-exact replay of a fully consumed final
    // history segment, after witnessing the normal switch to live data.
    internal static class LateHistoryGuard
    {
        private sealed class Proof
        {
            internal NetworkConnection Sender;
            internal byte[] Segment;
            internal float HistoryTime, LiveTime;
            internal long Expires;
        }

        private static readonly ConditionalWeakTable<ClientEntityEventManager, Proof> proofs = new();
        private static MethodInfo read, clear, dispatch, route, table;
        private static Type segment;
        private static FieldInfo offset;
        private static bool active;
        private static string status = "off";
        private static long armed, suppressed;

        internal static string Report() =>
            $"GuardLateHistory {status} armed={armed} suppressed={suppressed}";

        internal static void Reset()
        {
            active = false;
            status = "off";
            armed = suppressed = 0;
            proofs.Clear();
        }

        private static bool Conflict() => PatchSafety.HasForeignPatch(read) ||
            PatchSafety.HasForeignPatch(clear) || PatchSafety.HasForeignPatch(dispatch) ||
            PatchSafety.HasForeignPatch(route) || PatchSafety.HasForeignPatch(table);

        internal static void Install(Harmony harmony)
        {
            Reset();
            if (!Settings.GuardLateHistory) return;
            status = "unsupported";
            if (!GameVersions.SupportsMethodAudit) return;
            var manager = typeof(ClientEntityEventManager);
            read = AccessTools.Method(manager, "Read");
            clear = AccessTools.Method(manager, "Clear");
            dispatch = AccessTools.Method(typeof(GameClient), "ReadIngameUpdate");
            var reader = manager.Assembly.GetType("Barotrauma.Networking.SegmentTableReader`1");
            segment = reader?.GetNestedType("SegmentReadMsg", BindingFlags.NonPublic | BindingFlags.Public)
                ?.MakeGenericType(typeof(ServerNetSegment));
            if (segment == null) return;
            // Exact 1.15.40 closure only. Renaming it in another build requires re-audit.
            var closure = typeof(GameClient).GetNestedType("<>c__DisplayClass133_0",
                BindingFlags.NonPublic | BindingFlags.Public);
            if (closure == null) return;
            route = AccessTools.Method(closure, "<ReadIngameUpdate>b__0");
            table = AccessTools.Method(reader.MakeGenericType(typeof(ServerNetSegment)), "Read");
            offset = AccessTools.Field(segment, "offset");
            // Read and route must belong to the same audited build. Never mix signatures.
            string readId = SemanticFingerprint.Of(read), routeId = SemanticFingerprint.Of(route);
            bool original = readId == "SB3290FFA056CF8C016D77BDD928F2B8BE1550F312571E5BA0B2A44360F054D68" &&
                routeId == "S647237C92622EEED3D0A3900EB128EEFC6828EDD7F6331F9326F02988DCB3F59";
            bool linux = OperatingSystem.IsLinux() && GameVersions.Current == new Version(1,15,40,0) &&
                readId == "S1020BA6D8CAE9FA720A8A2B35750068EC6252225ABE7284299EB23B85DCA383C" &&
                routeId == "SAABAA5D25FC81B0A9149AD0DE7CB299D165E528CAD2557D4BBA9FA045AAB6008";
            if (offset?.FieldType != typeof(int) || !(original || linux) ||
                SemanticFingerprint.Of(clear) != "SF4C33DAB917CF901D28BBA80C189E90BC52E91E5F2F34CE4A76F54D4337635B4" ||
                SemanticFingerprint.Of(dispatch) != "SE0CC0ABC6737221A4849B4A9FE3FC5F4528E98235BCA33BF7044ADBA89D6956A" ||
                SemanticFingerprint.Of(AccessTools.Method(reader, "Read")) != "S439EDA97A966BC3BCE41A13FC5522BABA3D93DD2EA17259F79CD1AB662484CE9")
                return;
            if (Conflict()) { status = "foreign patch"; return; }
            status = "patch failed";
            var cleanup = AccessTools.Method(typeof(LateHistoryGuard), nameof(Forget));
            try
            {
                harmony.Patch(clear, prefix: new HarmonyMethod(cleanup));
                harmony.Patch(read, prefix: new HarmonyMethod(typeof(LateHistoryGuard), nameof(Before)),
                    postfix: new HarmonyMethod(typeof(LateHistoryGuard), nameof(After)));
                active = true;
                status = "on";
            }
            catch
            {
                // Keep inactive on an installation failure, even during teardown.
                harmony.Unpatch(clear, cleanup);
                throw;
            }
        }

        private static void Forget(ClientEntityEventManager __instance) => proofs.Remove(__instance);

        // SegmentReadMsg.BitPosition is segment-relative, Buffer is packet-relative.
        // Read without changing the parser position. Decline unknown/unaligned views.
        private static ReadOnlySpan<byte> Bytes(IReadMessage msg)
        {
            if (msg.GetType() != segment || msg.BitPosition != 0 || msg.Sender == null) return default;
            int start = (int)offset.GetValue(msg), bits = msg.LengthBits;
            if (start < 0 || bits < 14 * 8 || bits > 2048 * 8 || ((start | bits) & 7) != 0) return default;
            return msg.Buffer.AsSpan(start / 8, bits / 8);
        }

        private static bool Before(ClientEntityEventManager __instance, ServerNetSegment __0, IReadMessage __1,
            float __2, ref bool __result, out Proof __state)
        {
            __state = null;
            if (!active || !Settings.GuardLateHistory) return true;
            try
            {
                if (__0 == ServerNetSegment.EntityEvent)
                {
                    // No work on steady-state live updates.
                    if (!__instance.MidRoundSyncingDone && __instance.MidRoundSyncing &&
                        proofs.TryGetValue(__instance, out var pending))
                    {
                        Forget(__instance);
                        if (__1.GetType() == segment && ReferenceEquals(pending.Sender, __1.Sender) &&
                            float.IsFinite(__2) && __2 > pending.HistoryTime && !Conflict())
                        {
                            pending.LiveTime = __2;
                            __state = pending;
                        }
                    }
                    return true;
                }
                if (__0 != ServerNetSegment.EntityEventInitial) return true;
                proofs.TryGetValue(__instance, out var saved);
                Forget(__instance);
                var bytes = Bytes(__1);
                if (bytes.IsEmpty || !float.IsFinite(__2)) return true;
                if (__instance.MidRoundSyncingDone)
                {
                    if (saved == null || __instance.MidRoundSyncing || saved.Expires < Environment.TickCount64 ||
                        !ReferenceEquals(saved.Sender, __1.Sender) || __2 < saved.HistoryTime || __2 >= saved.LiveTime ||
                        !bytes.SequenceEqual(saved.Segment) || Conflict()) return true;

                    // SegmentTableReader seeks to each subsequent segment itself.
                    // No write to the ID, phase, timer or message position.
                    proofs.Add(__instance, saved);
                    suppressed++;
                    __result = true;
                    return false;
                }
                int end = bytes[0] | bytes[1] << 8, start = bytes[4] | bytes[5] << 8;
                if (start == __instance.LastReceivedID + 1 && bytes[6] > 0 &&
                    start + bytes[6] - 1 == end && !Conflict())
                    __state = new Proof { Sender = __1.Sender, Segment = bytes.ToArray(), HistoryTime = __2 };
            }
            catch (Exception) { Reset(); status = "fallback"; }
            return true;
        }

        private static void After(ClientEntityEventManager __instance, ServerNetSegment __0, IReadMessage __1,
            bool __result, Proof __state)
        {
            if (!active || __state == null || !__result) return;
            try
            {
                if (__1.BitPosition != __1.LengthBits || Conflict()) return;
                if (__0 == ServerNetSegment.EntityEventInitial)
                {
                    var data = __state.Segment;
                    if (__instance.MidRoundSyncingDone || !__instance.MidRoundSyncing ||
                        __instance.LastReceivedID != (data[0] | data[1] << 8)) return;
                }
                else
                {
                    if (!__instance.MidRoundSyncingDone || __instance.MidRoundSyncing) return;
                    __state.Expires = Environment.TickCount64 + 10000;
                    armed++;
                }
                proofs.Add(__instance, __state);
            }
            catch (Exception) { Reset(); status = "fallback"; }
        }
    }
}
