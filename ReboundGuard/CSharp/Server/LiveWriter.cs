using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace ReboundGuard
{
    // Only vanilla spawner events with a proven wire layout. The original
    // serializer still owns the header, budget, exception path and sent list.
    internal static class LiveWriter
    {
        private sealed class Template
        {
            internal string Name,Description,DefaultDescription;
            internal WriteOnlyMessage Example;
            internal int Offset;
        }
        private sealed class Record
        {
            internal Template Pattern;
            internal ushort Id,Boat;
            internal int X,Y,Angle,Flags;
            internal WriteOnlyMessage Payload = new WriteOnlyMessage();
        }
        private static readonly Dictionary<ItemPrefab,Template> patterns=new();
        private static readonly ConditionalWeakTable<ServerEntityEvent,Record> records=new();
        [ThreadStatic] private static WriteOnlyMessage removal;
        private static bool installed,failed,guardChecked,foreign;
        private static PatchSafety.Watch watch, itemWatch;
        private static bool itemConflict;
        private static long fieldUpdates, nativeExamples;
        private static long spawns,removals,templates,hits,shared,planned,blocked,verified,mismatch,native;
        private static MethodInfo Find(Type t,string name)=>AccessTools.Method(t,name);
        internal static bool Installed => installed;
        internal static void Install(Harmony h)
        {
            if ((!Settings.TemplateSpawnEvents && !Settings.PlanEventLengths) ||
                !GameVersions.SupportsMethodAudit) return;
            var serializer=Find(typeof(NetEntityEventManager),"Write");
            var dispatch=Find(typeof(ServerEntityEventManager),"WriteEvent");
            var write=Find(typeof(ServerEntityEvent),"Write");
            var spawn=Find(typeof(EntitySpawner),"ServerEventWrite");
            var item=Find(typeof(Item),"WriteSpawnData");
            var log=AccessTools.Method(typeof(DebugConsole),"Log",new[]{typeof(string)});
            if(!NetworkHealth.Payload.Match(serializer,"S8B4CBDC8E398AD116C3D63C5E9CE89A57F319AE5811F0A6412F775B8CF01063E") ||
               !NetworkHealth.Payload.Match(dispatch,"S560211FE1419AE2A57D267549248CAA3DC76BA6068A2AE474FE98A133DD84956") ||
               !NetworkHealth.Payload.Match(write,"S034A6865BB63F9335543BDC486010C1326DDFD40C379684078CCD7D00F6C02C0") ||
               // Linux Publicized 1.15.40.2 has a distinct character-log interpolation slot.
               (!(GameVersions.Current==new Version(1,15,40,0) &&
                  Linux11540.Match(spawn,"S9C9CF474208CE69327E3E0A55F3723CEEE266B9C3A16875AFD9227E2C997BAD8")) &&
                !NetworkHealth.Payload.Match(spawn,"S57B844DCBEE68E1F42398668483664D3509AB3244A4A1C7BB59D6434FE1FF00D")) ||
               !NetworkShapes.SpawnData(item) ||
               !NetworkHealth.Payload.Match(log,"SA8F0781CEF3D84DDC7285F142194E6C0C55116890310D4E4957F6920AADB987D")) return;
            watch=new PatchSafety.Watch(serializer,dispatch,write,spawn,
                AccessTools.PropertyGetter(typeof(EntitySpawner.SpawnOrRemove),"ID"),
                AccessTools.Method(typeof(WriteOnlyMessage),"WriteBoolean",new[]{typeof(bool)}),
                AccessTools.Method(typeof(WriteOnlyMessage),"WriteUInt16",new[]{typeof(ushort)}));
            // A mod that changes item serialization must see every spawn. Its
            // item-specific hooks do not participate in the removal branch.
            itemWatch=new PatchSafety.Watch(item,log,Find(typeof(Item),"ToString"),
                AccessTools.PropertyGetter(typeof(Item),"Description"),AccessTools.PropertyGetter(typeof(Item),"Position"),
                AccessTools.PropertyGetter(typeof(Item),"Quality"),AccessTools.PropertyGetter(typeof(Item),"ParentInventory"),
                AccessTools.PropertyGetter(typeof(Item),"AllowStealing"),Find(typeof(MathUtils),"WrapAngleTwoPi"));
            if(watch.Foreign()) { NetworkHealth.Payload.Block(watch.DescribeConflict()); return; }
            var update=AccessTools.Method(typeof(GameServer),"Update",new[]{typeof(float)});
            if(!NetworkShapes.Update(NetworkHealth.Payload, update)) return;
            h.Patch(update,prefix:new HarmonyMethod(Find(typeof(LiveWriter),nameof(Begin))));
            try { h.Patch(serializer,transpiler:new HarmonyMethod(Find(typeof(LiveWriter),nameof(Rewrite)))); }
            catch(Exception ex)
            {
                NetworkHealth.Payload.Block(ex.GetBaseException().Message);
                Plugin.Log("event stream integration: "+ex.GetBaseException().Message);
                throw;
            }
            installed=true;
            Plugin.Log("live write templates and native packet length preflight installed");
        }

        private static void Begin()
        {
            guardChecked=false;
            EventStream.Begin();
        }
        internal static bool Available() => installed && !failed && !Conflict();
        internal static WriteOnlyMessage ForStream(ServerEntityEvent e,EntitySpawner spawner,
            EntitySpawner.SpawnOrRemove data,Client client) =>
            Produce(e,spawner,data,client,0,null,null,out _);
        private static bool Conflict()
        {
            if(!guardChecked)
            {
                foreign=watch.ForeignNow();
                itemConflict=itemWatch.ForeignNow();
                if(foreign || itemConflict)
                {
                    NetworkHealth.Payload.Conflict(foreign?watch:itemWatch);
                    NetworkHealth.Stream.Conflict(foreign?watch:itemWatch);
                }
                guardChecked=true;
            }
            return foreign;
        }

        // The producer returns null for the original path. A cached result
        // rejoins exactly where native WriteEvent would return. A length-only
        // result can only reach the native overflow break.
        private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions,ILGenerator generator)
        {
            var code=new List<CodeInstruction>(instructions);
            int make=code.FindLastIndex(c=>c.opcode==OpCodes.Newobj && c.operand is ConstructorInfo ctor &&
                ctor.DeclaringType==typeof(WriteOnlyMessage));
            int budget=code.FindIndex(make,c=>c.opcode==OpCodes.Ldc_I4 && c.operand is int b && b==1024);
            if(make<1 || !code[make-1].IsStloc() || !code[make+1].IsStloc() ||
               !(code[make+1].operand is LocalBuilder tmp) || tmp.LocalIndex!=4 ||
               code[make].blocks.Count!=0 || code[make].labels.Count!=0 || budget<make+12 ||
               code[budget-11].opcode!=OpCodes.Ldloc_1 || code[budget-10].opcode!=OpCodes.Ldc_I4_0 ||
               code[budget-8].opcode!=OpCodes.Ldarg_1) throw new InvalidOperationException("unknown event budget layout");
            var injection=EventStream.Inject(code,generator,make,budget);
            var use=generator.DefineLabel();
            code[budget-11].labels.Add(use);
            var original=generator.DefineLabel();
            code[make].labels.Add(original);
            var chosen=generator.DeclareLocal(typeof(WriteOnlyMessage));
            code.InsertRange(make,new[]{
                new CodeInstruction(OpCodes.Ldarg_0),new CodeInstruction(OpCodes.Ldloc_3),new CodeInstruction(OpCodes.Ldarg_S,(byte)4),
                new CodeInstruction(OpCodes.Ldloc_1),new CodeInstruction(OpCodes.Ldarg_1),new CodeInstruction(OpCodes.Ldloc_0),
                new CodeInstruction(OpCodes.Call,Find(typeof(LiveWriter),nameof(Encode))),
                new CodeInstruction(OpCodes.Stloc,chosen),new CodeInstruction(OpCodes.Ldloc,chosen),
                new CodeInstruction(OpCodes.Brfalse,original),new CodeInstruction(OpCodes.Ldloc,chosen),
                new CodeInstruction(OpCodes.Stloc,tmp),new CodeInstruction(OpCodes.Br,use)
            });
            code.InsertRange(make,injection);
            EventStream.Injected=injection.Length>0;
            return code;
        }

        internal static bool Fits(int count,int message,int block,int size) =>
            count==0 || message+block+size<=1024;
        private static bool Overflow(int count,IWriteMessage output,IWriteMessage block,int size)
        {
            if(output==null || !Settings.PlanEventLengths) return false;
            planned++;
            if(Fits(count,output.LengthBytes,block.LengthBytes,size)) return false;
            blocked++;
            return true;
        }
        private static bool Same(WriteOnlyMessage a,WriteOnlyMessage b) =>
            a.LengthBits==b.LengthBits && a.Buffer.AsSpan(0,a.LengthBytes).SequenceEqual(b.Buffer.AsSpan(0,b.LengthBytes));

        private static WriteOnlyMessage Encode(NetEntityEventManager owner,NetEntityEvent entry,Client client,
            int count,IWriteMessage output,IWriteMessage block)
        {
            if(!installed || failed || (!Settings.TemplateSpawnEvents && !Settings.PlanEventLengths) ||
               client==null || client.NeedsMidRoundSync ||
               !(owner is ServerEntityEventManager) || !(entry is ServerEntityEvent e) ||
               !(e.Entity is EntitySpawner spawner) || !ReferenceEquals(e.Serializable,spawner) ||
               e.PluginContentPackageHash.TryUnwrap(out _) || GameMain.Server==null ||
               !(e.Data is EntitySpawner.SpawnOrRemove data)) return null;
            NetworkHealth.Payload.Attempt();
            if(Conflict()) return null;
            try
            {
                long learned=nativeExamples;
                var payload=Produce(e,spawner,data,client,count,output,block,out bool exceeds);
                if(payload==null) { native++; return null; }
                if(Settings.VerifyNetworkWrites)
                {
                    var reference=new WriteOnlyMessage();
                    spawner.ServerEventWrite(reference,client,data);
                    verified++;
                    bool different=!Same(payload,reference);
                    bool budget=Settings.PlanEventLengths &&
                        exceeds==Fits(count,output.LengthBytes,block.LengthBytes,reference.LengthBytes);
                    if(different || budget)
                    {
                        mismatch++;
                        NetworkHealth.Payload.Fail("payload="+different+" budget="+budget+" event="+e.ID+" expectedBits="+reference.LengthBits+" actualBits="+payload.LengthBits);
                        failed=true;
                        Plugin.Log("live writer disabled: payload or budget mismatch");
                        return reference;
                    }
                }
                // The first packet that taught us a template ran through
                // ServerEventWrite. Count it as warm-up, not as a saved write.
                if(nativeExamples==learned) NetworkHealth.Payload.Hit();
                else NetworkHealth.Payload.Limit("native template warm-up");
                return payload;
            }
            catch(Exception ex)
            {
                failed=true;
                NetworkHealth.Payload.Fail(ex.GetType().Name);
                Plugin.Log("live writer disabled before commit: "+ex.GetType().Name);
                return null;
            }
        }

        // Learn the constant prefix from a vanilla packet. Only loose items
        // without identity, WiFi, name or custom tag sections are eligible.
        // Native suffix: id + zero inventory + XY + angle + sub = 120 bits,
        // then 25 bits for property flags, quality, team and section bits.
        private const int Tail=145;
        private static WriteOnlyMessage Produce(ServerEntityEvent e,EntitySpawner spawner,EntitySpawner.SpawnOrRemove data,
            Client client,int count,IWriteMessage output,IWriteMessage block,out bool exceeds)
        {
            exceeds=false;
            if(data is EntitySpawner.RemoveEntity)
            {
                removals++;
                exceeds=Overflow(count,output,block,3);
                if(!Settings.TemplateSpawnEvents && !exceeds) return null;
                var buffer=removal ?? (removal=new WriteOnlyMessage());
                if(exceeds && !Settings.VerifyNetworkWrites) { buffer.LengthBits=17; return buffer; }
                buffer.BitPosition=0;
                buffer.WriteBoolean(true);
                buffer.WriteUInt16(data.ID);
                return buffer;
            }
            if(itemConflict || !(data.Entity is Item item) || item.Removed || item.body==null ||
               item.ParentInventory!=null || item.tags==null || GameSettings.CurrentConfig.VerboseLogging ||
               item.GetComponent<WifiComponent>()!=null || item.GetComponent<IdCard>()!=null ||
               item.GetComponent<NameTag>()!=null) return null;
            var prefab=item.Prefab;
            var tags=prefab.Tags;
            if(item.tags.Count!=tags.Count) return null;
            foreach(var tag in item.tags) if(!tags.Contains(tag)) return null;
            var description=item.Description;
            var standard=prefab.Description?.Value;
            if(description!=standard) return null;
            if(!patterns.TryGetValue(prefab,out var pattern) || pattern.Name!=prefab.OriginalName ||
                pattern.Description!=description || pattern.DefaultDescription!=standard)
            {
                nativeExamples++;
                var example=new WriteOnlyMessage();
                spawner.ServerEventWrite(example,client,data);
                // A cold native sample is still a candidate for the original
                // packet budget. Omitting it trips validation on the first
                // over-budget spawn even when all serialized bytes agree.
                exceeds=Overflow(count,output,block,example.LengthBytes);
                int offset=example.LengthBits-Tail;
                if(offset<10 || example.LengthBytes>256) return example;
                pattern=new Template {Name=prefab.OriginalName,Description=description,DefaultDescription=standard,
                    Example=example,Offset=offset};
                patterns[prefab]=pattern;
                templates++;
                return example;
            }
            spawns++;
            exceeds=Overflow(count,output,block,pattern.Example.LengthBytes);
            if(exceeds && !Settings.VerifyNetworkWrites) return pattern.Example;
            if(!Settings.TemplateSpawnEvents) return null;
            var p=item.Position;
            float angle=item.body.Rotation;
            if(!float.IsFinite(angle) || !float.IsFinite(p.X) || !float.IsFinite(p.Y)) return null;
            int x=BitConverter.SingleToInt32Bits(p.X), y=BitConverter.SingleToInt32Bits(p.Y);
            int a=BitConverter.SingleToInt32Bits(angle);
            ushort boat=item.Submarine?.ID ?? 0;
            var id=data.ID;
            byte body=(byte)item.body.BodyType;
            var quality=item.Quality;
            if(quality<0 || quality>3) return null;
            int flags=body|(quality<<8)|(item.OnInsertedEffectsAppliedOnPreviousRound?1024:0)|
                (item.SpawnedInNonPlayerOutpostOrSubmarine?2048:0)|(item.AllowStealing?4096:0)|
                (item.AllowSellingIfSpawnedInCurrentOutpost?8192:0);
            var record=records.GetValue(e,_=>new Record());
            if(record.Pattern==pattern && record.Id==id && record.Boat==boat && record.X==x &&
               record.Y==y && record.Angle==a && record.Flags==flags)
            {
                shared++;
                return record.Payload;
            }
            var msg=record.Payload;
            // Reuse verified identity and item sections while the transform
            // changes. Offsets are relative to this prefab's learned prefix.
            // Leave the old buffer invalid on any partial write.
            bool patchTransform=Settings.ReuseSpawnFields && record.Pattern==pattern &&
                record.Id==id && record.Boat==boat && record.Flags==flags &&
                msg.LengthBits==pattern.Example.LengthBits;
            record.Pattern=null;
            if(patchTransform)
            {
                if(record.X!=x || record.Y!=y)
                {
                    msg.BitPosition=pattern.Offset+32;
                    msg.WriteSingle(p.X); msg.WriteSingle(p.Y);
                }
                if(record.Angle!=a)
                {
                    msg.BitPosition=pattern.Offset+96;
                    msg.WriteRangedSingle(MathUtils.WrapAngleTwoPi(angle),0f,MathHelper.TwoPi,8);
                }
                if(msg.LengthBits==pattern.Example.LengthBits)
                {
                    msg.BitPosition=msg.LengthBits;
                    record.X=x; record.Y=y; record.Angle=a; record.Pattern=pattern;
                    fieldUpdates++;
                    return msg;
                }
            }
            msg.LengthBits=pattern.Example.LengthBits;
            Buffer.BlockCopy(pattern.Example.Buffer,0,msg.Buffer,0,pattern.Example.LengthBytes);
            msg.BitPosition=pattern.Offset;
            msg.WriteUInt16(id); msg.WriteUInt16(0);
            msg.WriteSingle(p.X); msg.WriteSingle(p.Y);
            msg.WriteRangedSingle(MathUtils.WrapAngleTwoPi(angle),0f,MathHelper.TwoPi,8);
            msg.WriteUInt16(boat);
            msg.WriteBoolean((flags&1024)!=0); msg.WriteByte(body);
            msg.WriteBoolean((flags&2048)!=0); msg.WriteBoolean((flags&4096)!=0); msg.WriteBoolean((flags&8192)!=0);
            msg.WriteRangedInteger(quality,0,3);
            msg.WriteByte(0); msg.WriteBoolean(false); msg.WriteBoolean(false); msg.WriteBoolean(false);
            if(msg.BitPosition!=pattern.Example.LengthBits) return null;
            record.Id=id; record.Boat=boat; record.X=x; record.Y=y; record.Angle=a; record.Flags=flags;
            record.Pattern=pattern;
            hits++;
            return msg;
        }
        internal static void Clear()
        {
            EventStream.Clear(); patterns.Clear();
            RoundRetention.PayloadsReleased += RoundRetention.Detach(records);
            removal=null; guardChecked=foreign=false;
        }
        internal static void Reset()
        {
            Clear(); EventStream.Reset(); installed=failed=itemConflict=false; watch=itemWatch=null; ResetStats();
        }
        private static void ResetStats() =>
            fieldUpdates=nativeExamples=spawns=removals=templates=hits=shared=planned=blocked=verified=mismatch=native=0;
        internal static string Report()
        {
            MetricsCsv.Record("lw_field_updates",fieldUpdates);
            MetricsCsv.Record("lw_spawns",spawns); MetricsCsv.Record("lw_removes",removals);
            MetricsCsv.Record("lw_templates",templates); MetricsCsv.Record("lw_fills",hits);
            MetricsCsv.Record("lw_shared",shared); MetricsCsv.Record("lw_planned",planned);
            MetricsCsv.Record("lw_overflow",blocked); MetricsCsv.Record("lw_checked",verified);
            MetricsCsv.Record("lw_mismatch",mismatch); MetricsCsv.Record("lw_native",native);
            string text=$" liveWriter={installed && !failed} fills={hits} shared={shared} blocked={blocked} checked={verified} errors={mismatch}";
            ResetStats();
            return text+EventStream.Report();
        }
    }
}
