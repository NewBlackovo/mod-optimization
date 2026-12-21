using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using Barotrauma.Networking;
using HarmonyLib;

namespace ReboundGuard
{
    // 1.15.40.0 runs the entire five-attempt retry loop even on success.
    // Keep the first complete snapshot in this one new FileTransferOut. No
    // file cache, timing/permission changes or writes to transfer state.
    internal static class TransferRead
    {
        private static PatchSafety.Watch watch;
        private static MethodInfo read;
        private static bool installed;
        private static long completed, skipped, bytes, afterRetry;

        internal static void Install(Harmony harmony)
        {
            Reset();
            if (!Settings.Wanted(Settings.SingleTransferRead) ||
                !GameVersions.IsServer || GameVersions.Current != new Version(1,15,40,0)) return;
            var nested=typeof(GameServer).Assembly.GetType("Barotrauma.Networking.FileSender+FileTransferOut");
            var ctor=nested==null ? null : AccessTools.Constructor(nested,
                new[] { typeof(NetworkConnection),typeof(FileTransferType),typeof(string) });
            read=AccessTools.Method(typeof(Barotrauma.IO.File),"ReadAllBytes",new[]{typeof(string),typeof(bool)});
            if (ctor==null || read==null ||
                SemanticFingerprint.Of(ctor)!="S27FB88B3836AB9386CAD6102607F89E78A0832FBA550A3E11CFF4FFCBFCBE747" ||
                SemanticFingerprint.Of(read)!="S091F41F0023582D280A42817318926047BCB72968371B62947692F0ADEB42293")
            { Plugin.Log("transfer read: unknown server body"); return; }
            watch=new PatchSafety.Watch(ctor,read);
            if (watch.ForeignNow()) { Plugin.Log("transfer read bypass: "+watch.DescribeConflict()); return; }
            harmony.Patch(ctor,transpiler:new HarmonyMethod(typeof(TransferRead),nameof(Apply)){priority=Priority.Last});
            Plugin.Log("single transfer read installed="+installed);
        }

        private static IEnumerable<CodeInstruction> Apply(IEnumerable<CodeInstruction> source)
        {
            var code=new List<CodeInstruction>(source);
            int i=code.FindIndex(c=>c.Calls(read));
            if (i<3 || i+2>=code.Count || code.FindLastIndex(c=>c.Calls(read))!=i ||
                code[i-3].opcode!=OpCodes.Ldarg_0 || code[i-2].opcode!=OpCodes.Ldarg_3 ||
                code[i-1].opcode!=OpCodes.Ldc_I4_0 || code[i+1].opcode!=OpCodes.Stfld ||
                !(code[i+1].operand is FieldInfo data) || data.Name!="<Data>k__BackingField" ||
                data.FieldType!=typeof(byte[]) || (code[i+2].opcode!=OpCodes.Leave_S && code[i+2].opcode!=OpCodes.Leave))
            { installed=false; return code; }
            // Only the success arm, after the original store. Keep the original
            // leave, catch, 250ms delay, increment and terminal throw unchanged.
            code.InsertRange(i+2,new[] {
                new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldfld,data),
                new CodeInstruction(OpCodes.Ldloc_1),
                new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(TransferRead),nameof(Finish))),
                new CodeInstruction(OpCodes.Stloc_1)
            });
            installed=true;
            return code;
        }

        private static int Finish(byte[] snapshot, int attempt)
        {
            if (snapshot==null || (uint)attempt>4 || !installed || !Settings.SingleTransferRead) return attempt;
            // Never let patch introspection turn a successful read into a retry.
            try { if (watch==null || watch.ForeignNow()) return attempt; }
            catch (Exception) { return attempt; }
            Interlocked.Increment(ref completed);
            if (attempt!=0) Interlocked.Increment(ref afterRetry);
            Interlocked.Add(ref skipped,4-attempt);
            Interlocked.Add(ref bytes,(4L-attempt)*snapshot.Length);
            return 4;
        }

        internal static void Capture()
        {
            MetricsCsv.Record("transfer_single_active",installed && Settings.SingleTransferRead && !watch.ForeignNow() ? 1 : 0);
            MetricsCsv.Record("transfer_completed",Interlocked.Exchange(ref completed,0));
            MetricsCsv.Record("transfer_after_retry",Interlocked.Exchange(ref afterRetry,0));
            MetricsCsv.Record("transfer_reads_saved",Interlocked.Exchange(ref skipped,0));
            MetricsCsv.Record("transfer_duplicate_bytes",Interlocked.Exchange(ref bytes,0));
        }

        internal static void Reset()
        {
            installed=false; watch=null; read=null;
            completed=skipped=bytes=afterRetry=0;
        }
    }
}
