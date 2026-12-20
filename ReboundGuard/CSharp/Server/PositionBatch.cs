using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;
using Lidgren.Network;

namespace ReboundGuard
{
    public static partial class PositionIntervalShortcut
    {
        private static PatchSafety.Watch batchWatch;
        private static bool batchInstalled, batchFailed;
        internal static bool BatchReady => batchInstalled && !batchFailed;
        private static long batchClients,batchVisited,batchChecked,batchMismatches;
        private static void PrepareBatch(MethodInfo target,MethodInfo clock)
        {
            if (!Settings.BatchItemPositions || Settings.LabPositionEarlyOut ||
                GameVersions.Current!=new Version(1,15,40,0)) return;
            var delay=AccessTools.PropertyGetter(typeof(Item),"DelayPositionUpdatesUntil");
            if (!NetworkHealth.Recipients.Match(target,"S1C217BFAA4CE6092942C3DC24CF010A9A291DA136980FF21F495DB9A168336E8") ||
                !NetworkHealth.Recipients.Match(clock,"S2CD1662B1A3BE887B9C12890356A3E3FB70447C2CC85A635C532ED747748F4B4") ||
                !NetworkHealth.Recipients.Match(delay,"SD6DDF4301F2F32216B59E9B06EC6936CEAF79457581FFCA5D7BB0E6229A01747")) return;
            var guard=new PatchSafety.Watch(target,clock,delay,itemInterval,intervalGetter);
            if (!guard.Foreign()) batchWatch=guard;
            else NetworkHealth.Recipients.Block(guard.DescribeConflict());
        }

        // Leave the existing loop and its try/finally intact. Enter the new
        // path before GetEnumerator, returning to the original leave target.
        private static int InjectBatch(List<CodeInstruction> code,int site)
        {
            var field=AccessTools.Field(typeof(Item),nameof(Item.ItemList));
            int first=code.FindIndex(c=>c.LoadsField(field));
            int leave=code.FindIndex(site,c=>c.opcode==OpCodes.Leave || c.opcode==OpCodes.Leave_S);
            if(first<1 || first>=site || code[first].blocks.Count!=0 ||
                !code[first+1].Calls(AccessTools.Method(typeof(List<Item>),"GetEnumerator")) ||
                leave<=site || !(code[leave].operand is System.Reflection.Emit.Label next) ||
                !code.Exists(c=>c.labels.Contains(next) && c.opcode==OpCodes.Newobj)) return 0;
            var client=new CodeInstruction(OpCodes.Ldarg_1);
            client.labels.AddRange(code[first].labels);
            code[first].labels.Clear();
            code.InsertRange(first,new[] {client, new CodeInstruction(OpCodes.Call,
                AccessTools.Method(typeof(PositionIntervalShortcut),nameof(TryBatch))), new CodeInstruction(OpCodes.Brtrue,next)});
            batchInstalled=true;
            return 3;
        }

        // One dictionary lookup per eligible item. Clock lower bounds only
        // prove that a delay has expired or a timestamp isn't in the future.
        // Always use a fresh clock for actual deadlines. No cross-client or
        // cross-tick state can go stale if a serializer moves an item.
        internal static bool TryBatch(Client client)
        {
            if (!Settings.BatchItemPositions || !Settings.ShortcutPositionIntervals || batchFailed ||
                batchWatch==null || !NetworkQueuePatch.Installed ||
                client.NeedsMidRoundSync || Item.ItemList.Count<128) return false;
            if (batchWatch.Foreign())
            {
                NetworkHealth.Recipients.Conflict(batchWatch);
                return false;
            }
            var times=client.PositionUpdateLastSent;
            if (times==null || !ReferenceEquals(times.Comparer,EqualityComparer<Entity>.Default)) return false;
            if (Settings.IndexPositionRecipients && RecipientIndex.TryWrite(client)) return true;
            var queue=client.PendingPositionUpdates;
            double floor=NetTime.Now;
            bool verify=Settings.VerifyBatchItemPositions || Settings.VerifyPositionIntervalShortcut;
            int bound=0,full=0;
            foreach(var item in Item.ItemList)
            {
                float basis=item.PositionUpdateInterval;
                if (float.IsPositiveInfinity(basis)) continue;
                float delay=item.DelayPositionUpdatesUntil;
                if (delay>floor && delay>NetTime.Now) continue;
                times.TryGetValue(item,out float last);
                double now;
                if (!batchFailed && last<=floor && basis>=0 && last>floor-basis && last>(now=NetTime.Now)-basis)
                {
                    bound++;
                    if (!verify) continue;
                    // Compare with the native interval at the same clock sample.
                    checkedExits++;
                    batchChecked++;
                    if (last>now-item.GetPositionUpdateInterval(client)) continue;
                    mismatches++; batchMismatches++; batchFailed=true;
                    NetworkHealth.Recipients.Fail("position interval item="+item.ID);
                }
                else
                {
                    full++;
                    float interval=item.GetPositionUpdateInterval(client);
                    if (last>floor && last>NetTime.Now) times.Remove(item);
                    else if (float.IsPositiveInfinity(interval) && last<=floor && !float.IsNegativeInfinity(last))
                    {
                        if (!verify) continue;
                        batchChecked++;
                        if (last>NetTime.Now-interval) continue;
                        batchMismatches++; batchFailed=true;
                        NetworkHealth.Recipients.Fail("infinite interval item="+item.ID);
                    }
                    else if (last>NetTime.Now-interval) continue;
                }
                if (!NetworkQueuePatch.Contains(queue,item)) NetworkQueuePatch.Enqueue(queue,item);
            }
            shortcuts+=bound;
            earlyExits+=bound;
            computed+=full;
            batchVisited+=bound+full;
            batchClients++;
            return true;
        }
    }
}
