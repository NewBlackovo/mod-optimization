using System.Diagnostics;
using System.Runtime.CompilerServices;
using Barotrauma;
using HarmonyLib;
using Entry = Barotrauma.Either<Barotrauma.EntitySpawner.IEntitySpawnInfo, Barotrauma.EntitySpawner.EntityRemoveInfo>;

static partial class Program
{
    sealed class EqualEntity() : Entity(null,0)
    {
        public override bool Equals(object other) => other is EqualEntity;
        public override int GetHashCode() => 1;
    }

    static void RemovalTests()
    {
        var enabled=AccessTools.Field(Module("Settings"),"IndexRemovalQueue");
        enabled.SetValue(null,true);
        AccessTools.Method(Module("RemovalQueue"),"Install").Invoke(null,new object[]{owner});
        Ensure((bool)Read("RemovalQueue","Installed"),"removal gate");
        var spawner=Stub<EntitySpawner>();
        var queue=new Queue<Entry>(1024);
        AccessTools.Field(typeof(EntitySpawner),"spawnOrRemoveQueue").SetValue(spawner,queue);
        var entities=Enumerable.Range(0,2048).Select(i=>i%3==0 ? (Entity)Stub<EqualEntity>() : Stub<Item>()).ToArray();
        Entry[] entries=entities.Select(e=>(Entry)new EntitySpawner.EntityRemoveInfo(e,null)).ToArray();
        int checks=0;
        bool Compare(Entity e)
        {
            enabled.SetValue(null,false);
            bool native=spawner.IsInRemoveQueue(e);
            enabled.SetValue(null,true);
            Ensure(native==spawner.IsInRemoveQueue(e),$"remove mismatch at {checks}");
            checks++;
            return native;
        }
        for(int i=0;i<1024;i++) queue.Enqueue(entries[i]);
        Ensure(Compare(entities[0]) && !Compare(entities[1026]),"identity");
        for(int i=0;i<5000;i++)
        {
            queue.Dequeue();
            queue.Enqueue(entries[(i+1024)%2048]);
            Ensure(!Compare(entities[i%2048]) && Compare(entities[(i+1024)%2048]),"rotating");
        }
        var rng=new Random(77112);
        for(int i=0;i<8000;i++)
        {
            if(i%193==0)
            {
                int previous=queue.Count;
                queue.Clear();
                for(int j=0;j<previous;j++) queue.Enqueue(entries[rng.Next(1024)]);
            }
            if(i%113==0) queue.TrimExcess();
            if(i%367==0) queue.EnsureCapacity(2048);
            for(int j=rng.Next(4);j>0 && queue.Count>0;j--) queue.TryDequeue(out _);
            for(int j=rng.Next(4);j>0;j--)
                queue.Enqueue(i%7==0 ? Stub<EntitySpawner.ItemSpawnInfo>() : entries[rng.Next(1024)]);
            Compare(entities[rng.Next(2048)]);
        }
        var byHash=new Dictionary<int,Entity>();
        bool collision=false;
        for(int i=0;i<100000 && !collision;i++)
        {
            Entity item=Stub<EqualEntity>();
            int hash=RuntimeHelpers.GetHashCode(item);
            if (byHash.TryAdd(hash,item)) continue;
            Entity other=byHash[hash];
            queue.Enqueue(new EntitySpawner.EntityRemoveInfo(item,null));
            Ensure(Compare(item) && !Compare(other),"hash collision miss");
            queue.Enqueue(new EntitySpawner.EntityRemoveInfo(other,null));
            Ensure(Compare(item) && Compare(other),"hash collision hit");
            collision=true;
        }
        Console.WriteLine($"RemovalQueue: {checks} native comparisons, mixed wrap/clear/resize/identity OK, runtime hash collision exercised={collision}");
        if (Environment.GetEnvironmentVariable("RA_ENTITY_TIMING")!="1") return;
        for (int run=0;run<8;run++)
        {
            queue.Clear();
            queue.EnsureCapacity(2048);
            for(int j=0;j<1024;j++) queue.Enqueue(entries[j]);
            var start=Stopwatch.GetTimestamp();
            for(int i=0;i<2048;i++)
            {
                queue.Dequeue();
                Ensure(!spawner.IsInRemoveQueue(entities[i+1024 & 2047]),"miss");
                queue.Enqueue(entries[i+1024 & 2047]);
                Ensure(spawner.IsInRemoveQueue(entities[i+1024 & 2047]),"hit");
            }
            var elapsed=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if(run>=2) Console.WriteLine(FormattableString.Invariant($"rotate1024,{run-2},{elapsed:F4}"));
        }
    }
}
