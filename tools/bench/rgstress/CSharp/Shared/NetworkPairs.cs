using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Barotrauma;

namespace RGStress
{
    // Lab only. Each random permutation is followed by its reverse to
    // balance drift. Charge only GameServer.Update calls with item sends.
    internal static class NetworkPairs
    {
        private struct Sample
        {
            internal int Mode;
            internal long Ticks, Clients, Visits, Shared, Overflow, Removals;
        }

        // A: 0513 batch in current build. B: index. C: index + cells.
        // D: live templates. E: templates + planner. F: all.
        private static readonly int[] modes={0,1,3,4,12,15};
        private static readonly int[] order={0,1,2,3,4,5};
        private static readonly Random random=new Random(514);
        private static readonly string[] names={"IndexPositionRecipients","UseSubmarineCells","TemplateSpawnEvents","PlanEventLengths"};
        private static FieldInfo[] switches;
        private static FieldInfo batch, batchVisits, fast, visits, shared, overflow, removals;
        private static Sample[] samples;
        private static Sample previous;
        private static long begin, start;
        private static int index, mode;
        private static bool timing, wheel;
        private const BindingFlags Private=BindingFlags.NonPublic|BindingFlags.Static;
        private static long Read(FieldInfo f)=>(long)f.GetValue(null);
        private static Sample Counters() => new Sample
        {
            Clients=Read(batch)+Read(fast), Visits=Read(batchVisits)+Read(visits),
            Shared=Read(shared), Overflow=Read(overflow), Removals=Read(removals)
        };
        private static void Switch(int mask)
        {
            for(int i=0;i<switches.Length;i++) switches[i].SetValue(null,(mask&(1<<i))!=0);
        }
        internal static void Begin(int n,bool useWheel=false)
        {
            if(samples!=null || n<12 || n>9600 || n%12!=0)
                throw new ArgumentException("networkpairs needs a multiple of 12, one run per server");
            var ri=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("ReboundGuard.RecipientIndex")).Single(t=>t!=null);
            var lw=ri.Assembly.GetType("ReboundGuard.LiveWriter");
            var pos=ri.Assembly.GetType("ReboundGuard.PositionIntervalShortcut");
            var settings=ri.Assembly.GetType("ReboundGuard.Settings");
            wheel=useWheel;
            string[] flags=wheel?new[]{"ScheduleItemPositions","DistanceDeadlineMasks","ShareEventStream","AssembleEventRanges"}:names;
            switches=flags.Select(s=>settings.GetField(s)).ToArray();
            if(switches.Any(f=>!(bool)f.GetValue(null)) ||
               new[]{"VerifyNetworkWrites","VerifyBatchItemPositions","VerifyPositionIntervalShortcut"}
                   .Any(s=>(bool)settings.GetField(s).GetValue(null)) ||
               !new[]{ri,lw}.All(t=>(bool)t.GetField("installed",Private).GetValue(null)))
                throw new InvalidOperationException("All network features must be on, verification off");
            batch=pos.GetField("batchClients",Private);
            batchVisits=pos.GetField("batchVisited",Private);
            fast=ri.GetField("clientsServed",Private);
            visits=ri.GetField("candidates",Private);
            shared=lw.GetField("shared",Private);
            overflow=lw.GetField("blocked",Private);
            removals=lw.GetField("removals",Private);
            if(wheel)
            {
                var tape=ri.Assembly.GetType("ReboundGuard.EventStream");
                shared=tape.GetField("hits",Private);
                overflow=tape.GetField("direct",Private);
                removals=ri.Assembly.GetType("ReboundGuard.PositionWheel").GetField("passes",Private);
            }
            Counters();
            samples=new Sample[n];
            begin=Stopwatch.GetTimestamp()+16*Stopwatch.Frequency;
            DebugConsole.NewMessage("[RGStress] paired "+(wheel?"wheel":"network")+" start count="+n+" warmup_s=16 seed=514");
        }

        internal static void Before()
        {
            if(samples==null || index>=samples.Length || Stopwatch.GetTimestamp()<begin) return;
            int offset=index%12;
            if(offset==0)
            {
                for(int i=5;i>0;i--)
                {
                    int j=random.Next(i+1);
                    (order[i],order[j])=(order[j],order[i]);
                }
            }
            mode=order[offset<6?offset:11-offset];
            Switch(modes[mode]);
            previous=Counters();
            timing=true;
            start=Stopwatch.GetTimestamp();
        }
        internal static void After()
        {
            if(!timing) return;
            long ticks=Stopwatch.GetTimestamp()-start;
            timing=false;
            var value=Counters();
            value.Clients-=previous.Clients;
            if(value.Clients<=0) return;
            value.Mode=mode;
            value.Ticks=ticks;
            value.Visits-=previous.Visits;
            value.Shared-=previous.Shared;
            value.Overflow-=previous.Overflow;
            value.Removals-=previous.Removals;
            samples[index++]=value;
            if(index!=samples.Length) return;
            Switch(15);
            Console.WriteLine(wheel?"[pairs]mode,ticks,clients,visits,hits,direct,wheel,frequency":
                "[pairs]mode,ticks,clients,visits,shared,overflow,removes,frequency");
            foreach(var s in samples)
                Console.WriteLine("[pairs]"+(char)('A'+s.Mode)+","+s.Ticks+","+s.Clients+","+s.Visits+","+s.Shared+","+s.Overflow+","+s.Removals+","+Stopwatch.Frequency);
            DebugConsole.NewMessage("[RGStress] paired complete count="+index);
        }
    }
}
