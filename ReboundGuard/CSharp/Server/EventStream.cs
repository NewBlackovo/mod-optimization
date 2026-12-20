using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;

namespace ReboundGuard
{
    // Per-GameServer.Update append-only stream. Offsets are prefix sums of
    // wire lengths, including the complete entity/hash/variable-size header.
    // Never cache client packet headers, event IDs in the packet header,
    // delivery state or the result of any plugin/recipient-specific callback.
    internal static class EventStream
    {
        private struct Slice
        {
            internal NetEntityEvent Event;
            internal object Data;
            internal int Start, Body, End;
            internal ushort EntityId, RemoveId;
            internal bool Removal;
        }
        private const int Capacity=8192;
        private static readonly int[] index=new int[65536];
        private static readonly Slice[] slices=new Slice[Capacity];
        private static readonly WriteOnlyMessage tape=new WriteOnlyMessage();
        private static int used;
        private static bool enabled, failed, busy, removalsOnly;
        internal static bool Injected;
        private static long mixedRemovals;
        private static long shortRuns,built,hits,blocks,records,direct,overflows,checkedRecords,mismatches,bytes,full;
        internal static void Begin()
        {
            Clear();
            enabled=!failed && Settings.ShareEventStream && Settings.TemplateSpawnEvents;
            removalsOnly=enabled && !NetworkScope.Known();
            if(removalsOnly)
            {
                NetworkHealth.Stream.Limit(NetworkScope.Summary);
                enabled=Settings.ShareVerifiedRemovals;
            }
        }
        internal static void Clear()
        {
            enabled=false;
            Array.Clear(slices,0,used);
            used=0; tape.LengthBits=0; tape.BitPosition=0;
        }
        internal static void Reset() { Clear(); Injected=failed=busy=false; ResetStats(); }

        internal static CodeInstruction[] Inject(List<CodeInstruction> code,ILGenerator gen,int make,int budget)
        {
            // Use the native increment as a stable anchor. The real LuaCs
            // build can rewrite calls and branches at the iterator latch.
            int next=code.FindIndex(budget,c=>c.opcode==OpCodes.Stloc_1)+1;
            if(next<=budget+10 || next>=code.Count || code[next-2].opcode!=OpCodes.Add ||
                (code[budget+2].opcode!=OpCodes.Leave_S && code[budget+2].opcode!=OpCodes.Leave))
            {
                Plugin.Log("event iterator not recognized "+string.Join(" ",code.GetRange(budget,Math.Min(42,code.Count-budget)).ConvertAll(c=>c.opcode.Name)));
                return Array.Empty<CodeInstruction>();
            }
            var stop=gen.DefineLabel();
            var more=gen.DefineLabel();
            var action=gen.DeclareLocal(typeof(int));
            code[budget+2].labels.Add(stop);
            code[next].labels.Add(more);
            return new[]{
                new CodeInstruction(OpCodes.Ldarg_0),new CodeInstruction(OpCodes.Ldarg_1),
                new CodeInstruction(OpCodes.Ldarg_2),new CodeInstruction(OpCodes.Ldarg_3),
                new CodeInstruction(OpCodes.Ldind_Ref),new CodeInstruction(OpCodes.Ldarg_S,(byte)4),
                new CodeInstruction(OpCodes.Ldloc_0),new CodeInstruction(OpCodes.Ldloca_S,(byte)1),
                new CodeInstruction(OpCodes.Ldloca_S,(byte)2),new CodeInstruction(OpCodes.Ldloc_3),
                new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(EventStream),nameof(Append))),
                new CodeInstruction(OpCodes.Stloc,action),
                new CodeInstruction(OpCodes.Ldloc,action), new CodeInstruction(OpCodes.Ldc_I4_2),
                new CodeInstruction(OpCodes.Beq,stop),
                new CodeInstruction(OpCodes.Ldloc,action), new CodeInstruction(OpCodes.Brtrue,more)
            };
        }

        // 0 = unmodified serializer, 1 = MoveNext, 2 = native overflow leave.
        // Preflight is reversible. Once output or the enumerator is committed
        // no error path may retry the same bytes.
        private static int Append(NetEntityEventManager owner,IWriteMessage output,List<NetEntityEvent> events,
            List<NetEntityEvent> sent,Client client,WriteOnlyMessage block,ref int count,
            ref List<NetEntityEvent>.Enumerator iterator,NetEntityEvent first)
        {
            if(!enabled || !Settings.ShareEventStream || !Settings.TemplateSpawnEvents || busy || client==null || client.NeedsMidRoundSync || !(owner is ServerEntityEventManager) ||
               !(first?.Entity is EntitySpawner) || !LiveWriter.Available() || count>=HistoryWriter.Length(events) ||
               !ReferenceEquals(HistoryWriter.Current(ref iterator,events),first) || !ReferenceEquals(first,HistoryWriter.At(events,count)) || GameMain.Server==null) return 0;

            // Singletons go directly to the existing length preflight and
            // template writer. Avoid building then copying a one-record tape.
            if(Settings.AssembleEventRanges && (count+1>=HistoryWriter.Length(events) ||
                !(HistoryWriter.At(events,count+1)?.Entity is EntitySpawner) ||
                !(HistoryWriter.At(events,count+1).Data is EntitySpawner.SpawnOrRemove)))
            {
                shortRuns++;
                return 0;
            }
            NetworkHealth.Stream.Attempt();
            int begin=-1, end=-1, n=0;
            bool overflow=false;
            bool combine=Settings.AssembleEventRanges;
            int baseBytes=output.LengthBytes+block.LengthBytes;
            busy=true;
            try
            {
                for(int i=count;i<HistoryWriter.Length(events);i++)
                {
                    var e=HistoryWriter.At(events,i) as ServerEntityEvent;
                    if(e==null || !(e.Entity is EntitySpawner spawner) ||
                        !ReferenceEquals(e.Serializable,spawner) || e.PluginContentPackageHash.TryUnwrap(out _) ||
                        !(e.Data is EntitySpawner.SpawnOrRemove data)) break;
                    // Mixed packages: only native removal records. No payload
                    // callback is speculatively evaluated and no state crosses updates.
                    if(removalsOnly && (spawner.GetType()!=typeof(EntitySpawner) ||
                        data.GetType()!=typeof(EntitySpawner.RemoveEntity))) break;
                    if(!Lookup(e,spawner,data,client,out var part)) break;
                    if(n!=0 && part.Start!=end) break;
                    if(n==0) begin=end=part.Start;
                    // Native excludes the next record HEADER from the test.
                    if(!LiveWriter.Fits(i,baseBytes,end-begin,part.End-part.Body))
                    { overflow=true; overflows++; break; }
                    end=part.End;
                    n++;
                    if(!combine) break;
                }
            }
            catch(Exception ex)
            {
                failed=true; enabled=false;
                NetworkHealth.Stream.Fail(ex.GetType().Name);
                Plugin.Log("shared event stream disabled before commit: "+ex.GetType().Name);
                return 0;
            }
            finally { busy=false; }
            if(!enabled) return 0;
            if(n==0) return overflow?2:0;
            for(int i=1;i<n;i++)
                if(!HistoryWriter.Next(ref iterator,events) || !ReferenceEquals(HistoryWriter.Current(ref iterator,events),HistoryWriter.At(events,count+i)))
                    throw new InvalidOperationException("changed event list during encoding");
            for(int i=0;i<n;i++) sent.Add(HistoryWriter.At(events,count+i));
            NetworkHealth.Stream.Hit();
            if(removalsOnly) mixedRemovals+=n;
            blocks++; records+=n; bytes+=end-begin;
            if(combine && count==0 && (overflow || n==HistoryWriter.Length(events)))
            {
                // The outer serializer still owns the sent list and ACKs.
                // count stays zero so native finalization does not emit twice.
                output.WritePadBits();
                output.WriteUInt16(first.ID);
                output.WriteByte((byte)n);
                output.WriteBytes(tape.Buffer,begin,end-begin);
                direct++;
                return 2;
            }
            block.WriteBytes(tape.Buffer,begin,end-begin);
            count+=n;
            return overflow?2:1;
        }

        private static bool Lookup(ServerEntityEvent e,EntitySpawner spawner,EntitySpawner.SpawnOrRemove data,
            Client client,out Slice part)
        {
            int slot=index[e.ID];
            part=slices[slot];
            ushort id=e.EntityID;
            bool removal=data is EntitySpawner.RemoveEntity;
            bool hit=slot<used && ReferenceEquals(part.Event,e) && part.EntityId==id &&
                     part.Removal==removal && (removal?part.RemoveId==data.ID:ReferenceEquals(part.Data,e.Data));

            // Spawns can move between recipients. Always revalidate dynamic
            // fields and compare their current encoded payload with the slice.
            // RemoveEntity has exactly one varying field, its 16-bit ID.
            WriteOnlyMessage payload=null;
            if(!removal)
            {
                payload=LiveWriter.ForStream(e,spawner,data,client);
                if(payload==null) return false;
                hit=hit && part.End-part.Body==payload.LengthBytes &&
                    tape.Buffer.AsSpan(part.Body,payload.LengthBytes).SequenceEqual(payload.Buffer.AsSpan(0,payload.LengthBytes));
            }
            if(!hit)
            {
                if(used>=Capacity || tape.LengthBytes>1024*1024) { full++; return false; }
                part=new Slice{Event=e,Data=e.Data,Start=tape.LengthBytes,EntityId=id,Removal=removal,RemoveId=data.ID};
                tape.WriteUInt16(id);
                tape.WriteUInt32(0);
                tape.WriteVariableUInt32(removal?3u:(uint)payload.LengthBytes);
                part.Body=tape.LengthBytes;
                if(removal)
                {
                    tape.WriteByte((byte)(1|(data.ID<<1)));
                    tape.WriteByte((byte)(data.ID>>7));
                    tape.WriteByte((byte)(data.ID>>15));
                }
                else tape.WriteBytes(payload.Buffer,0,payload.LengthBytes);
                part.End=tape.LengthBytes;
                index[e.ID]=used; slices[used++]=part;
                built++;
            }
            else hits++;
            if(Settings.VerifyNetworkWrites)
            {
                var body=new WriteOnlyMessage();
                spawner.ServerEventWrite(body,client,data);
                var wire=new WriteOnlyMessage();
                wire.WriteUInt16(e.EntityID);
                wire.WriteUInt32(e.PluginContentPackageHash.Fallback(0));
                wire.WriteVariableUInt32((uint)body.LengthBytes);
                wire.WriteBytes(body.Buffer,0,body.LengthBytes);
                checkedRecords++;
                if(wire.LengthBytes!=part.End-part.Start ||
                   !wire.Buffer.AsSpan(0,wire.LengthBytes).SequenceEqual(tape.Buffer.AsSpan(part.Start,wire.LengthBytes)))
                {
                    failed=true; enabled=false; mismatches++;
                    NetworkHealth.Stream.Fail("record event="+e.ID+" expectedBytes="+wire.LengthBytes+" actualBytes="+(part.End-part.Start));
                    Plugin.Log("shared event stream disabled: record mismatch");
                    return false;
                }
            }
            return true;
        }
        private static void ResetStats() =>
            mixedRemovals=shortRuns=built=hits=blocks=records=direct=overflows=checkedRecords=mismatches=bytes=full=0;
        internal static string Report()
        {
            MetricsCsv.Record("ev_mixed_removes",mixedRemovals);
            HistoryWriter.ReportLive();
            MetricsCsv.Record("es_single",shortRuns);
            MetricsCsv.Record("es_built",built); MetricsCsv.Record("es_hits",hits);
            MetricsCsv.Record("es_blocks",blocks); MetricsCsv.Record("es_records",records);
            MetricsCsv.Record("es_direct",direct); MetricsCsv.Record("es_overflow",overflows);
            MetricsCsv.Record("es_checked",checkedRecords); MetricsCsv.Record("es_mismatch",mismatches);
            MetricsCsv.Record("es_bytes",bytes); MetricsCsv.Record("es_full",full);
            string status=$" stream={records}/{blocks} direct={direct} hits={hits} checked={checkedRecords} errors={mismatches}";
            ResetStats();
            return status;
        }
    }
}
