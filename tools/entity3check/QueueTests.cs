#if !CLIENT
using Barotrauma;
using HarmonyLib;
using Entry = Barotrauma.Either<Barotrauma.EntitySpawner.IEntitySpawnInfo, Barotrauma.EntitySpawner.EntityRemoveInfo>;

static partial class Program
{
    sealed class SpawnInfo(Func<Entity> create, Action<Entity> done) : EntitySpawner.IEntitySpawnInfo
    {
        public Entity Spawn() => create();
        public void OnSpawned(Entity entity) => done(entity);
    }

    static partial void QueueTests()
    {
        var probe=Module("ItemLifecycleProbe");
        var target=AccessTools.DeclaredMethod(typeof(EntitySpawner),"ProcessAll");
        var process=target.CreateDelegate<Action<EntitySpawner,bool>>();
        var spawner=Stub<EntitySpawner>();
        var queue=new Queue<Entry>();
        AccessTools.Field(typeof(EntitySpawner),"spawnOrRemoveQueue").SetValue(spawner,queue);
        string Run()
        {
            var trace=new List<string>();
            queue.Enqueue(new SpawnInfo(() => { trace.Add("spawn"); return new EntitySpawner(); }, entity => {
                trace.Add("done");
                queue.Enqueue(new EntitySpawner.EntityRemoveInfo(entity,e=> {
                    Ensure(e==entity && e.Removed,"remove before callback");
                    trace.Add("removed");
                    queue.Enqueue(new SpawnInfo(()=>{ trace.Add("tail"); return null; },_=>throw new Exception("unexpected")));
                }));
                process(spawner,true);
                trace.Add("return");
            }));
            queue.Enqueue(new SpawnInfo(()=>{ trace.Add("other"); return null; },_=>throw new Exception("unexpected")));
            process(spawner,true);
            var fault=new Exception("test exception");
            queue.Enqueue(new SpawnInfo(()=>throw fault,_=>{}));
            try { process(spawner,true); throw new Exception("missing exception"); }
            catch(Exception ex) when (ReferenceEquals(ex,fault)) { trace.Add("fault"); }
            process(spawner,true);
            Ensure(queue.Count==0,"queue not drained");
            return string.Join(",",trace);
        }
        var control=Run();
        AccessTools.Field(Module("Settings"),"DetailedProfiling").SetValue(null,true);
        AccessTools.Field(Module("Settings"),"ProfileItemLifecycle").SetValue(null,true);
        AccessTools.Method(probe,"Install").Invoke(null,new object[]{owner});
        Ensure((bool)AccessTools.PropertyGetter(probe,"Split").Invoke(null,null),"exclusive probe missing");
        AccessTools.Method(probe,"Begin").Invoke(null,null);
        Ensure(control==Run() && control=="spawn,done,other,removed,tail,return,fault","control sequence");
        Ensure((int)Read("ItemLifecycleProbe","depth")==0 && (int)Read("ItemLifecycleProbe","stage")==0,"exception unwinding");
        AccessTools.Method(probe,"End").Invoke(null,null);
        var frame=Read("ItemLifecycleProbe","current");
        var names=(string[])Read("ItemLifecycleProbe","names");
        var costs=(Array)AccessTools.Field(frame.GetType(),"Costs").GetValue(frame);
        long Amount(string name,string field="Calls")
        {
            var cost=costs.GetValue(Array.IndexOf(names,name));
            return (long)AccessTools.Field(cost.GetType(),field).GetValue(cost);
        }
        Ensure(Amount("qDequeue")==5 && Amount("qSpawn")==4 && Amount("qRemove")==1 &&
            Amount("qRegister")==1 && Amount("qOnSpawned")==1 && Amount("qOnRemoved")==1 &&
            Amount("qNetwork")==2 && Amount("qSelf")==4 && Amount("queue")==4,"stage counts");
        Ensure(Amount("qOnSpawned","Ticks")>0 && Amount("qRegister","Ticks")>0,"missing costs");
        CheckMapLoop(spawner,Amount);
        Console.WriteLine($"ProcessAll original vs traced: {control}; exclusive counts and cleanup passed");
    }
}
#endif
