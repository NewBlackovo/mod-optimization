using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Barotrauma.Networking;
using HarmonyLib;
using Lidgren.Network;
using Table = Barotrauma.Networking.SegmentTableWriter<Barotrauma.Networking.ServerNetSegment>;

namespace ReboundGuard
{
    // Keep one complete, recipient-specific vanilla snapshot. A client list
    // cannot be paginated: each one replaces the client's whole roster.
    internal static class RosterPackets
    {
        private const int Budget = 1170;
        private delegate void Write(GameServer server, ref Table table, Client recipient, IWriteMessage message);
        private static Write native;
        private static MethodInfo original;
        private static PatchSafety.Watch watch;
        private static bool installed;
        private static string reason = "off";
        private sealed class Flight
        {
            internal NetworkConnection Owner;
            internal ushort Version, Ack;
            internal double Time;
            internal byte[] Data;
        }
        private static ConditionalWeakTable<Client,Flight> pending = new();
        [ThreadStatic] private static NetworkConnection measuring;
        private static long attempts, embedded, separate, held, retries, fallback, rawBytes, wireBytes, measured, large;
        private static int rawPeak, wirePeak;
        internal static bool Installed => installed;
        internal static void Install(Harmony h)
        {
            if (!Settings.Wanted(Settings.RouteLargeRosters) || !GameVersions.IsServer ||
                GameVersions.Current != new Version(1,15,40,0)) return;
            var target=AccessTools.Method(typeof(GameServer),"ClientWriteIngame",new[]{typeof(Client)});
            original=AccessTools.Method(typeof(GameServer),"WriteClientList",new[]{typeof(Table).MakeByRefType(),typeof(Client),typeof(IWriteMessage)});
            var peer=typeof(GameServer).Assembly.GetType("Barotrauma.Networking.LidgrenServerPeer");
            if (peer==null || target==null || original==null) { reason="method missing"; return; }
            var send=AccessTools.DeclaredMethod(peer,"Send",new[]{typeof(IWriteMessage),typeof(NetworkConnection),typeof(DeliveryMethod),typeof(bool)});
            var forward=AccessTools.DeclaredMethod(peer,"ForwardToLidgren",new[]{typeof(IWriteMessage),typeof(NetworkConnection),typeof(DeliveryMethod)});
            if (send==null || forward==null ||
                SemanticFingerprint.Of(target)!="S1C217BFAA4CE6092942C3DC24CF010A9A291DA136980FF21F495DB9A168336E8" ||
                (SemanticFingerprint.Of(original)!="S7CCAC9F9916F7D8F18F63086A925E5C10C6C6251D8ACF66EECD44BB745CFD6B8" &&
                    !Linux11540.Match(original,"S3A0FA7DB027BFD2CC9E26BC59AE068C6D473975B6A10A32FD665D1D930B0390D")) ||
                SemanticFingerprint.Of(send)!="S8AD4CEAE0646ABFF3F0F86EB7AAF962E07F75EEC11998AEC3D10215EB987EA8A" ||
                SemanticFingerprint.Of(forward)!="S5EF0BC60CEF12355A024F00F025D673F4C456EAA5170C3581774A0D39D184358")
            { reason="unrecognized body"; return; }
            watch=new PatchSafety.Watch(target,original,send,forward);
            if(watch.ForeignNow()) { reason=watch.DescribeConflict(); return; }
            native=(Write)original.CreateDelegate(typeof(Write));
            h.Patch(forward,prefix:new HarmonyMethod(typeof(RosterPackets),nameof(Observe)));
            h.Patch(target,transpiler:new HarmonyMethod(typeof(RosterPackets),nameof(Route)){priority=Priority.Last});
            Plugin.Log("roster route: "+reason);
        }

        private static IEnumerable<CodeInstruction> Route(IEnumerable<CodeInstruction> source)
        {
            var code=new List<CodeInstruction>(source);
            int i=code.FindIndex(c=>c.Calls(original));
            if(i<4 || code[i].opcode!=OpCodes.Call || code[i-1].opcode!=OpCodes.Ldloc_0 ||
               code[i-2].opcode!=OpCodes.Ldarg_1 || (code[i-3].opcode!=OpCodes.Ldloca_S && code[i-3].opcode!=OpCodes.Ldloca) ||
               code[i-4].opcode!=OpCodes.Ldarg_0 || code.FindLastIndex(c=>c.Calls(original))!=i)
            { installed=false; reason="call site changed"; return code; }
            code[i].operand=AccessTools.Method(typeof(RosterPackets),nameof(WriteOrRoute));
            installed=true; reason="ready";
            return code;
        }

        // Peer envelope after native compression, before Lidgren fragmentation.
        // No accounting based on hypothetical compression ratios or UDP frames.
        private static void Observe(IWriteMessage __0, NetworkConnection __1)
        {
            if(measuring==null || !ReferenceEquals(measuring,__1)) return;
            int bytes=__0.LengthBytes;
            wireBytes+=bytes; measured++;
            wirePeak=Math.Max(wirePeak,bytes);
            if(bytes>Budget) large++;
        }

        private static bool Duplicate(Flight last, NetworkConnection owner, ushort version, ushort ack,
            double now, byte[] buffer, int size)
        {
            return last.Data!=null && ReferenceEquals(last.Owner,owner) && last.Version==version &&
                last.Ack==ack && now>=last.Time && now-last.Time<0.35 &&
                last.Data.AsSpan().SequenceEqual(buffer.AsSpan(0,size));
        }

        internal static bool Fits(int existing,int payload) =>
            existing>=0 && payload>=0 && existing<=Budget && payload<=Budget-existing;

        private static void WriteOrRoute(GameServer server,ref Table table,Client recipient,IWriteMessage message)
        {
            if(!installed || !Settings.RouteLargeRosters || measuring!=null || !(server.serverPeer is LidgrenServerPeer) ||
                recipient.Connection==null || !(message is WriteOnlyMessage) || (message.BitPosition & 7)!=0 ||
                message.BitPosition!=message.LengthBits)
            { native(server,ref table,recipient,message); return; }

            ushort version=server.LastClientListUpdateID, ack=recipient.LastRecvClientListUpdate;
            if (!NetIdUtils.IdMoreRecent(version,ack))
            {
                // Still invoke the original to preserve later Harmony callbacks.
                if(pending.TryGetValue(recipient,out var done)) done.Data=null;
                native(server,ref table,recipient,message);
                return;
            }
            attempts++;
            if(watch.ForeignNow())
            {
                fallback++; reason=watch.DescribeConflict();
                native(server,ref table,recipient,message);
                return;
            }
            // UPDATE_LOBBY is an existing segmented envelope. Its ClientList
            // reader is shared with UPDATE_INGAME and it has no game clock.
            // Use the exact native writer once, including permission filtering.
            var packet=new WriteOnlyMessage();
            packet.WriteByte((byte)ServerPacketHeader.UPDATE_LOBBY);
            var single=Table.StartWriting(packet);
            int first=packet.LengthBytes, end;
            try
            {
                native(server,ref single,recipient,packet);
                end=packet.LengthBytes;
            }
            finally { single.Dispose(); }
            if(end==first) return;
            int length=end-first;
            var owner=recipient.Connection;
            pending.TryGetValue(recipient,out var record);
            // The vanilla reader assigns team counts even for stale versions.
            // Once detached, preserve reliable ordering across later shrinks.
            if((record==null || !ReferenceEquals(record.Owner,owner)) && Fits(message.LengthBytes,length))
            {
                // Vanilla pads every TempClient to a byte boundary.
                table.StartNewSegment(ServerNetSegment.ClientList);
                message.WriteBytes(packet.Buffer,first,length);
                embedded++;
                pending.Remove(recipient);
                return;
            }

            double now=NetTime.Now;
            record ??= pending.GetValue(recipient,_=>new Flight());
            int size=packet.LengthBytes;
            if(Duplicate(record,owner,version,ack,now,packet.Buffer,size)) { held++; return; }
            if(record.Data!=null && record.Version==version) retries++;
            measuring=owner;
            try { server.serverPeer.Send(packet,owner,DeliveryMethod.Reliable,true); }
            finally { measuring=null; }
            separate++; rawBytes+=size; rawPeak=Math.Max(rawPeak,size);
            // Never advance the client's ACK. Only identical, already submitted
            // reliable snapshots may wait briefly while a real ACK is in flight.
            record.Data=packet.Buffer.AsSpan(0,size).ToArray();
            record.Version=version; record.Ack=ack; record.Time=now; record.Owner=owner;
        }

        private static long sentTotal, heldTotal, peakTotal, overTotal, inlineTotal;
        internal static string Report() => $"roster installed={installed} reason={reason} attempts={attempts} inline={embedded} separate={separate} inFlight={held} retries={retries} native={fallback} envelopeMax={wirePeak} over1170={large} totalSent={sentTotal+separate} totalHeld={heldTotal+held} totalInline={inlineTotal+embedded} largestEnvelope={Math.Max(peakTotal,wirePeak)} totalOver={overTotal+large}";
        internal static void Capture()
        {
            MetricsCsv.Record("roster_active",installed && Settings.RouteLargeRosters && !watch.ForeignNow() ? 1 : 0);
            MetricsCsv.Record("roster_attempts",attempts);
            MetricsCsv.Record("roster_inline",embedded);
            MetricsCsv.Record("roster_sent",separate);
            MetricsCsv.Record("roster_held",held);
            MetricsCsv.Record("roster_retry",retries);
            MetricsCsv.Record("roster_native",fallback);
            MetricsCsv.Record("roster_raw",rawBytes);
            MetricsCsv.Record("roster_raw_max",rawPeak);
            MetricsCsv.Record("roster_wire",wireBytes);
            MetricsCsv.Record("roster_wire_count",measured);
            MetricsCsv.Record("roster_wire_max",wirePeak);
            MetricsCsv.Record("roster_wire_over",large);
            sentTotal+=separate; heldTotal+=held; inlineTotal+=embedded;
            peakTotal=Math.Max(peakTotal,wirePeak); overTotal+=large;
            ResetCounters();
        }
        private static void ResetCounters()
        {
            attempts=embedded=separate=held=retries=fallback=rawBytes=wireBytes=measured=large=0;
            rawPeak=wirePeak=0;
        }
        internal static void Clear() { RoundRetention.Detach(pending); measuring=null; }
        internal static void Reset() { Clear(); ResetCounters(); sentTotal=heldTotal=peakTotal=overTotal=inlineTotal=0; installed=false; reason="off"; }
    }
}
