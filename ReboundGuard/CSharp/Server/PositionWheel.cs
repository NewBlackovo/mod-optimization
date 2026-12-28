using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using System.Numerics;
using System.Runtime.Intrinsics;
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;
using Lidgren.Network;

namespace ReboundGuard
{
    // Only enable cross-update proofs when the native last-sent writes are
    // accounted for. Dictionary._version alone cannot detect overwrites.
    internal static class NetworkScope
    {
        // Inspect once per loaded content-package object. Never execute or
        // parse mod code. A new package instance or round forces a new audit.
        private static readonly Dictionary<ContentPackage,bool> passive=new();
        internal static string Summary { get; private set; } = "not sampled";
        internal static void Reset() { passive.Clear(); blocking=null; cached=null; Summary="not sampled"; }
        internal static bool DataOnly(string root)
        {
            if(string.IsNullOrWhiteSpace(root)) return false;
            try
            {
                var todo=new Stack<System.IO.DirectoryInfo>();
                todo.Push(new System.IO.DirectoryInfo(root));
                int budget=50000;
                while(todo.Count>0)
                {
                    var folder=todo.Pop();
                    if((folder.Attributes & System.IO.FileAttributes.ReparsePoint)!=0) return false;
                    foreach(var entry in folder.EnumerateFileSystemInfos())
                    {
                        if(--budget<0 || (entry.Attributes & System.IO.FileAttributes.ReparsePoint)!=0) return false;
                        if(entry is System.IO.DirectoryInfo dir)
                        {
                            switch(dir.Name.ToLowerInvariant())
                            {
                                case "csharp": case "lua": case "plugins": case "bin": return false;
                            }
                            todo.Push(dir);
                            continue;
                        }
                        switch(entry.Extension.ToLowerInvariant())
                        {
                            case ".xml": case ".sub": case ".png": case ".jpg": case ".jpeg":
                            case ".ogg": case ".wav": case ".webp": case ".dds": case ".ttf":
                            case ".txt": case ".md": case ".json": case ".gif": break;
                            default: return false;
                        }
                    }
                }
                return true;
            }
            catch(Exception) { return false; }
        }
        internal static bool Known()
        {
            if (Settings.TrustNetworkWriters) { Summary="operator trust"; return true; }
            if (GameMain.Server==null) { Summary="server unavailable"; return false; }
            foreach (var package in ContentPackageManager.EnabledPackages.All)
            {
                string name=package.Name;
                if (name=="Vanilla" || name=="Barotrauma" || name=="LuaCsForBarotrauma" ||
                    name=="Runtime Accelerator" || name=="RGStress (test only)") continue;
                if(!passive.TryGetValue(package,out var ok))
                {
                    ok=DataOnly(package.Dir);
                    passive[package]=ok;
                    Plugin.Log(ok ? "network scope: additional data-only package" :
                        "network scope: script, unsupported file or unreadable package, using compatibility paths");
                }
                if(!ok)
                {
                    if(blocking!=package)
                    {
                        blocking=package;
                        Summary="package audit: " + name.Replace('\n',' ').Replace('\r',' ') + " (code/unknown)";
                        cached=Summary;
                    }
                    else Summary=cached;
                    return false;
                }
            }
            Summary="audited package set";
            return true;
        }
        private static ContentPackage blocking;
        private static string cached;
    }

    // Negative certificates: a set bit only proves that a deadline CANNOT
    // have elapsed. A stale alarm may wake work early, never suppress it.
    internal static class PositionWheel
    {
        private struct Gates
        {
            internal Item Owner;
            internal float[] Last;
            internal float Oldest, Latest;
            internal bool Dirty;
            internal uint Near, Middle, Far;
        }
        private struct Wake
        {
            internal ushort Id;
            internal byte Tier;
            internal float Stamp;
            internal uint Bit;
        }
        private struct Peer
        {
            internal Dictionary<Entity,float> Times;
            internal int Count, Version;
            internal bool Matches(Dictionary<Entity,float> actual) =>
                Times==actual && Count==actual.Count && Version==version(actual);
            internal void Remember(Dictionary<Entity,float> actual)
            {
                Times=actual; Count=actual.Count; Version=version(actual);
            }
        }
        private const int Slots=16384, Frequency=32, Limit=800000;
        private static readonly Peer[] peers=new Peer[32];
        private static readonly Gates[] gates=new Gates[65536];
        // One bit per ID, plus one bit per nonempty word. Expired wakes
        // still own timestamp rows until ClearState. Recycling is bounded
        // independently of how many distinct IDs need clearing.
        private static readonly ulong[] touched=new ulong[1024];
        private static readonly ulong[] groups=new ulong[16];
        private static readonly float[][] spare=new float[4096][];
        private static int spareCount;
        private static readonly List<Wake>[] wheel=new List<Wake>[Slots];
        private static readonly AccessTools.FieldRef<Dictionary<Entity,float>,int> version=
            AccessTools.FieldRefAccess<Dictionary<Entity,float>,int>("_version");
        private static int count, hint, live;
        private static long cursor;
        private static double previous, maxLast;
        private static bool hooked, broken;
        internal static bool Hooked => hooked;
        private static long partialReads, reads, pushed, popped, passes, avoided, remote, rebuilds, limitHits, refused;
        private static int peak;
        internal static double Through { get; private set; }

        // Only called by the fingerprinted 1.15.40 ClientWriteIngame transpiler.
        internal static void Hook(List<CodeInstruction> code)
        {
            if(!Settings.ScheduleItemPositions) return;
            var setter=AccessTools.PropertySetter(typeof(Dictionary<Entity,float>),"Item");
            var at=code.FindAll(c=>c.Calls(setter));
            if(at.Count!=1) return;
            at[0].opcode=OpCodes.Call;
            at[0].operand=AccessTools.Method(typeof(PositionWheel),nameof(Commit));
            hooked=true;
        }
        private static void Commit(Dictionary<Entity,float> times,Entity entity,float stamp)
        {
            // Preserve the real write and its exception semantics, even if the
            // scheduler is not in use. No reservation on enqueue/packet overflow.
            times[entity]=stamp;
            if(count==0) return;
            try
            {
                if(peers[hint].Times!=times)
                {
                    int i=0;
                    while(i<count && peers[i].Times!=times) i++;
                    if(i==count) return;
                    hint=i;
                }
                ref var peer=ref peers[hint];
                int diff=times.Count-peer.Count;
                if(diff<0 || diff>1 || version(times)!=unchecked(peer.Version+diff) || !float.IsFinite(stamp))
                { Clear(); return; }
                peer.Remember(times);
                if(entity is Item item)
                {
                    maxLast=Math.Max(maxLast,stamp);
                    Record(item,stamp,hint);
                }
            }
            catch(Exception ex) { Disable(ex); }
        }
        private static void Disable(Exception ex)
        {
            broken=true; NetworkHealth.Wheel.Fail(ex.GetType().Name);
            Clear();
            Plugin.Log("position wheel disabled: "+ex.GetType().Name);
        }
        private static void Record(Item item,float stamp,int slot)
        {
            int id=item.ID;
            uint bit=1u<<slot;
            ref var gate=ref gates[id];
            if(!ReferenceEquals(gate.Owner,item))
            {
                float[] last=gate.Last;
                if(last==null)
                {
                    if(spareCount==0) last=new float[32];
                    else
                    {
                        last=spare[--spareCount];
                        spare[spareCount]=null;
                        Array.Clear(last);
                    }
                    int word=id>>6;
                    groups[word>>6]|=1UL<<(word&63);
                    touched[word]|=1UL<<(id&63);
                }
                gate=new Gates {Owner=item,Last=last,Oldest=float.PositiveInfinity};
            }
            if((gate.Far&bit)!=0 && gate.Last[slot]<=gate.Oldest) gate.Dirty=true;
            gate.Last[slot]=stamp;
            gate.Oldest=Math.Min(gate.Oldest,stamp);
            gate.Latest=Math.Max(gate.Latest,stamp);
            gate.Near&=~bit; gate.Middle&=~bit; gate.Far&=~bit;
            if(live>=Limit) { limitHits++; return; }
            // UpdateNetPosition grows the interval EVERY step up to 30 s.
            // Track the ceilings and test the changing threshold as a group.
            // Never register a new alarm just because the interval grew.
            if(stamp+300d<=Through) return;
            gate.Far|=bit;
            if(stamp+60d>Through) gate.Middle|=bit;
            if(stamp+30d>Through) gate.Near|=bit;
            Next(ref gate,(ushort)id,bit,stamp);
        }
        private static void Next(ref Gates gate,ushort id,uint bit,float stamp)
        {
            int tier=(gate.Near&bit)!=0?0:(gate.Middle&bit)!=0?1:2;
            double time=stamp+(tier==0?30d:tier==1?60d:300d);
            long target=(long)Math.Floor(time*Frequency);
            if(target<=cursor || target-cursor>=Slots)
            {
                gate.Near&=~bit; gate.Middle&=~bit; gate.Far&=~bit;
                return;
            }
            int index=(int)(target&(Slots-1));
            var list=wheel[index] ?? (wheel[index]=new List<Wake>());
            list.Add(new Wake{Id=id,Tier=(byte)tier,Bit=bit,Stamp=stamp});
            live++;
            peak=Math.Max(peak,live);
            pushed++;
        }
        private static void Advance(long end)
        {
            while(cursor<end)
            {
                var list=wheel[(int)(++cursor&(Slots-1))];
                if(list==null || list.Count==0) continue;
                live-=list.Count;
                popped+=list.Count;
                foreach(var wake in list)
                {
                    ref var gate=ref gates[wake.Id];
                    if((gate.Far&wake.Bit)==0 || gate.Last[BitOperations.TrailingZeroCount(wake.Bit)]!=wake.Stamp) continue;
                    uint keep=~wake.Bit;
                    if(wake.Tier==0) gate.Near&=keep;
                    else if(wake.Tier==1) gate.Middle&=keep;
                    else
                    {
                        gate.Far&=keep; gate.Dirty=true;
                        if(gate.Far==0) gate.Owner=null;
                        continue;
                    }
                    Next(ref gate,wake.Id,wake.Bit,wake.Stamp);
                }
                list.Clear();
            }
        }
        private static bool Roster(Client[] clients,int n)
        {
            if(n!=count) return false;
            for(int i=0;i<n;i++)
                if(!peers[i].Matches(clients[i].PositionUpdateLastSent)) return false;
            return true;
        }
        internal static bool Prepare(Client[] clients,int n)
        {
            if(!hooked || broken || !Settings.ScheduleItemPositions) return false;
            try
            {
                NetworkHealth.Wheel.Attempt();
                if(!NetworkScope.Known()) { NetworkHealth.Wheel.Limit(NetworkScope.Summary); refused++; Clear(); return false; }
                var now=NetTime.Now;
                Through=now+0.045;
                long end=(long)Math.Floor(Through*Frequency);
                if(now<previous || end-cursor>=Slots || now<maxLast || !Roster(clients,n))
                    ClearState(recycle:true);
                previous=now;
                if(count==0)
                {
                    cursor=end;
                    count=n; rebuilds++;
                    for(int i=0;i<n;i++)
                    {
                        var dict=clients[i].PositionUpdateLastSent;
                        if(dict==null || !ReferenceEquals(dict.Comparer,EqualityComparer<Entity>.Default))
                        { Clear(); return false; }
                        peers[i].Remember(dict);
                        foreach(var pair in dict)
                        {
                            reads++;
                            if(!(pair.Key is Item item)) continue;
                            if(!float.IsFinite(pair.Value) || pair.Value>now) { Clear(); return false; }
                            Record(item,pair.Value,i);
                        }
                    }
                }
                else Advance(end);
                NetworkHealth.Wheel.Hit();
                return true;
            }
            catch(Exception ex) { Disable(ex); return false; }
            finally
            {
                // Spare storage never survives Prepare, including a rejected
                // roster, invalid stamp, exception, or a smaller next roster.
                if(spareCount>0)
                {
                    Array.Clear(spare,0,spareCount);
                    spareCount=0;
                }
            }
        }

        // Intersect the three distance tiers with the current viewers. Cell
        // membership is rebuilt every send; no cached world-space decisions.
        internal static bool AllResting(Item item,float basis,uint all)
        {
            ref var g=ref gates[item.ID];
            return g.Near==all && ReferenceEquals(item,g.Owner) && g.Oldest>Through-basis;
        }
        internal static uint Eligible(Item item,float basis,uint near,uint middle,uint far)
        {
            ref var g=ref gates[item.ID];
            uint all=near|middle|far;
            if(!ReferenceEquals(item,g.Owner) || !(basis>0) || g.Far==0) return all;
            if(g.Dirty)
            {
                uint valid=g.Far;
                g.Oldest=float.PositiveInfinity;
                g.Latest=float.NegativeInfinity;
                do
                {
                    float v=g.Last[BitOperations.TrailingZeroCount(valid)];
                    g.Oldest=Math.Min(g.Oldest,v);
                    g.Latest=Math.Max(g.Latest,v);
                    valid&=valid-1;
                } while(valid!=0);
                g.Dirty=false;
            }
            if (!Settings.DistanceDeadlineMasks) return all&~Sleep(ref g,g.Near&all,basis,30);
            uint close=Sleep(ref g,g.Near&near,basis,30);
            uint other=Sleep(ref g,g.Middle&middle,basis*2f,60)|Sleep(ref g,g.Far&far,basis*10f,300);
            remote+=BitOperations.PopCount(other);
            return all&~(close|other);
        }

        // Most objects have an entire group on one side of the cutoff.
        // Only a boundary crossing needs a look at individual float values.
        private static uint Sleep(ref Gates gate,uint candidates,float interval,int ceiling)
        {
            if(candidates==0 || interval>=ceiling) return candidates;
            double cutoff=Through-interval;
            if(gate.Oldest>cutoff) return candidates;
            if(gate.Latest<=cutoff) return 0;
            uint mask=0;
            partialReads+=BitOperations.PopCount(candidates);
            if(Vector256.IsHardwareAccelerated)
            {
                // Rounding the cutoff to float cannot move a strictly larger
                // representable float to the wrong side. Equality wakes early.
                var threshold=Vector256.Create((float)cutoff);
                var values=gate.Last;
                for(int i=0;candidates!=0;i+=8,candidates>>=8)
                {
                    if((candidates&255)==0) continue;
                    var block=Vector256.LoadUnsafe(ref values[i]);
                    uint later=Vector256.GreaterThan(block,threshold).ExtractMostSignificantBits();
                    mask|=(later&candidates)<<i;
                }
                return mask;
            }
            while(candidates!=0)
            {
                int who=BitOperations.TrailingZeroCount(candidates);
                if(gate.Last[who]>cutoff) mask|=1u<<who;
                candidates&=candidates-1;
            }
            return mask;
        }
        internal static bool Use(int slot,Dictionary<Entity,float> dict,out bool timedOut)
        {
            // Preserve the reason at the actual decision. A second clock read
            // could misclassify a changed dictionary as a deadline overrun.
            timedOut=false;
            if(slot>=count || !peers[slot].Matches(dict)) return false;
            if(NetTime.Now>=Through) { timedOut=true; return false; }
            passes++; avoided+=dict.Count;
            return true;
        }
        internal static void Clear() => ClearState(recycle:false);

        private static void ClearState(bool recycle)
        {
            if(count==0) return;
            count=hint=live=0;
            previous=maxLast=0;
            Array.Clear(peers,0,peers.Length);
            for(int group=0;group<groups.Length;group++)
            {
                ulong words=groups[group];
                groups[group]=0;
                for(;words!=0;words&=words-1)
                {
                    int word=(group<<6)+BitOperations.TrailingZeroCount(words);
                    ulong ids=touched[word];
                    touched[word]=0;
                    for(;ids!=0;ids&=ids-1)
                    {
                        int id=(word<<6)+BitOperations.TrailingZeroCount(ids);
                        ref var gate=ref gates[id];
                        if(recycle && spareCount<spare.Length) spare[spareCount++]=gate.Last;
                        gate=default;
                    }
                }
            }
            foreach(var list in wheel) list?.Clear();
        }
        internal static void ReleaseCapacity() { Clear(); Array.Clear(wheel,0,wheel.Length); }
        internal static void Reset()
        {
            Clear(); hooked=broken=false; ResetStats();
        }
        private static void ResetStats()
        {
            partialReads=reads=pushed=popped=passes=avoided=remote=rebuilds=limitHits=refused=0; peak=live;
        }
        internal static string Report()
        {
            MetricsCsv.Record("pw_partial",partialReads); MetricsCsv.Record("pw_boot",reads); MetricsCsv.Record("pw_arms",pushed);
            MetricsCsv.Record("pw_wakes",popped); MetricsCsv.Record("pw_passes",passes);
            MetricsCsv.Record("pw_avoided",avoided); MetricsCsv.Record("pw_distance",remote);
            MetricsCsv.Record("pw_rebuilds",rebuilds); MetricsCsv.Record("pw_peak",peak);
            MetricsCsv.Record("pw_limit",limitHits); MetricsCsv.Record("pw_refused",refused);
            var result=$" wheel={passes} avoided={avoided} seed={reads} tiers={remote} limited={limitHits} refused={refused}";
            ResetStats();
            return result;
        }
    }
}
