using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;
using Lidgren.Network;
using System.Diagnostics;
using System.Runtime.CompilerServices;

// Called inside the existing scheduled-path fixture, after hook installation.
// Uses separate clients so the ordinary packet and clock checks remain intact.
static class WheelRebuild
{
    static void Require(bool ok,string why)
    {
        if(!ok) throw new InvalidOperationException(why);
    }

    internal static void Run(Type wheel)
    {
        var prepare=AccessTools.Method(wheel,"Prepare").CreateDelegate<Func<Client[],int,bool>>();
        var clear=AccessTools.Method(wheel,"Clear").CreateDelegate<Action>();
        var mask=AccessTools.Method(wheel,"Eligible").CreateDelegate<Func<Item,float,uint,uint,uint,uint>>();
        var gates=(Array)AccessTools.Field(wheel,"gates").GetValue(null);
        var row=gates.GetType().GetElementType();
        var owner=AccessTools.Field(row,"Owner");
        var last=AccessTools.Field(row,"Last");
        var spare=AccessTools.Field(wheel,"spare")?.GetValue(null) as float[][];
        var id=AccessTools.Field(typeof(Entity),"ID");
        var times=AccessTools.Field(typeof(Client),"PositionUpdateLastSent");
        Item New(int key)
        {
            var item=(Item)RuntimeHelpers.GetUninitializedObject(typeof(Item));
            id.SetValue(item,(ushort)key);
            return item;
        }
        var items=Enumerable.Range(0,4097).Select(i=>New(i==0?65535:i-1)).ToArray();
        var peers=Enumerable.Range(0,32).Select(_=>(Client)RuntimeHelpers.GetUninitializedObject(typeof(Client))).ToArray();
        var maps=peers.Select(_=>new Dictionary<Entity,float>()).ToArray();
        for(int i=0;i<32;i++) times.SetValue(peers[i],maps[i]);
        void Released()
        {
            if(spare!=null) Require(spare.All(x=>x==null),"row escaped rebuild");
            foreach(var item in items)
            {
                var gate=gates.GetValue(item.ID);
                Require(owner.GetValue(gate)==null && last.GetValue(gate)==null,"retained gate");
            }
        }
        try
        {
            clear();
            foreach(int count in new[]{64,1024,4095,4096,4097})
            {
                float stamp=(float)(NetTime.Now-2);
                foreach(var map in maps) map.Clear();
                for(int k=0;k<count;k++) maps[k%32][items[k]]=stamp;
                Require(prepare(peers,32),"seed");
                for(int k=0;k<count;k++)
                    Require(mask(items[k],30,uint.MaxValue,0,0)==~(1u<<(k%32)),"seed mask");
                var replacement=New(65535);
                maps[0].Clear();
                maps[0][replacement]=stamp;
                Require(prepare(peers,1),"shrink");
                Require(mask(items[0],30,1,0,0)==1 && mask(replacement,30,1,0,0)==0,"ID reuse");
                var stamps=(float[])last.GetValue(gates.GetValue(65535));
                Require(stamps[0]==stamp && stamps.Skip(1).All(x=>x==0),"stale timestamp");
                if(spare!=null) Require(spare.All(x=>x==null),"shrink retained rows");
                Require(prepare(peers,32),"expand");
                maps[1][items[count-1]]=float.PositiveInfinity;
                Require(!prepare(peers,2),"invalid timestamp accepted");
                Released();
                clear();
            }
            if(Environment.GetEnvironmentVariable("RA_WHEEL_FULL")=="1")
            {
                // Visit every 16-bit ID in a permuted order, including both
                // sides of every word/group boundary and the recycle cap.
                foreach(var map in maps) map.Clear();
                float stamp=(float)(NetTime.Now-2);
                for(int i=0;i<65536;i++) maps[i%32][New((i*8191)&65535)]=stamp;
                Require(prepare(peers,32),"full range");
                for(int k=0;k<32;k++)
                    foreach(Item item in maps[k].Keys)
                        Require(mask(item,30,uint.MaxValue,0,0)==~(1u<<k),"full mask");
                clear();
                foreach(var gate in gates)
                    Require(owner.GetValue(gate)==null && last.GetValue(gate)==null,"full release");
                foreach(string field in new[]{"groups","touched"})
                    if(AccessTools.Field(wheel,field)?.GetValue(null) is ulong[] bits)
                        Require(bits.All(value=>value==0),"dirty bitmap");
                Released();
                Console.WriteLine("wheel full 65536 masks and release OK");
            }
            Console.WriteLine("wheel controls: sparse, dense, shrink, ID reuse, invalid stamp and release OK");
            foreach(int n in new[]{16,32})
            foreach(int size in new[]{64,1024,4096,4097})
            {
                clear();
                float stamp=(float)(NetTime.Now-2);
                for(int i=0;i<n;i++)
                {
                    maps[i].Clear();
                    for(int k=0;k<size;k++) maps[i][items[k]]=stamp;
                }
                Require(prepare(peers,n),"bench seed");
                int iterations=size==64?64:size==1024?12:4;
                for(int block=-3;block<12;block++)
                {
                    long allocated=GC.GetAllocatedBytesForCurrentThread(), start=Stopwatch.GetTimestamp();
                    for(int j=0;j<iterations;j++)
                    {
                        (peers[0],peers[n-1])=(peers[n-1],peers[0]);
                        Require(prepare(peers,n),"bench roster");
                    }
                    long ticks=Stopwatch.GetTimestamp()-start;
                    allocated=GC.GetAllocatedBytesForCurrentThread()-allocated;
                    uint all=n==32?uint.MaxValue:65535u;
                    Require(NetTime.Now-stamp<29 && mask(items[size-1],30,all,0,0)==0,"bench deadline");
                    Console.WriteLine($"wheelbench,{n},{size},{block},{iterations},{ticks},{Stopwatch.Frequency},{allocated}");
                }
                clear();
                Released();
            }
            Console.WriteLine("wheel rebuild complete");
            if(Environment.GetEnvironmentVariable("RA_WHEEL_STEADY")=="1")
            {
                var commit=AccessTools.Method(wheel,"Commit").CreateDelegate<Action<Dictionary<Entity,float>,Entity,float>>();
                foreach(int n in new[]{16,32})
                {
                    float stamp=(float)(NetTime.Now-2);
                    for(int i=0;i<n;i++)
                    {
                        maps[i].Clear();
                        for(int k=0;k<1024;k++) maps[i][items[k]]=stamp;
                    }
                    Require(prepare(peers,n),"stable roster");
                    // At most 32*(1024+16*1024) pending alarms, below 800000.
                    for(int block=-4;block<12;block++)
                    {
                        long allocated=GC.GetAllocatedBytesForCurrentThread(), start=Stopwatch.GetTimestamp();
                        Require(prepare(peers,n),"stable prepare");
                        for(int i=0;i<n;i++)
                            for(int k=0;k<1024;k++) commit(maps[i],items[k],stamp);
                        long ticks=Stopwatch.GetTimestamp()-start;
                        allocated=GC.GetAllocatedBytesForCurrentThread()-allocated;
                        uint all=n==32?uint.MaxValue:65535u;
                        Require(NetTime.Now-stamp<29 && mask(items[0],30,all,0,0)==0,"stable mask");
                        Console.WriteLine($"steadybench,{n},1024,{block},1,{ticks},{Stopwatch.Frequency},{allocated}");
                    }
                    clear();
                    Released();
                }
                Console.WriteLine("stable roster complete");
            }
        }
        finally { clear(); }
    }
}
