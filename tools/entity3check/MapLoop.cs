#if !CLIENT
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using HarmonyLib;

static partial class Program
{
    static void CheckMapLoop(EntitySpawner spawner,Func<string,string,long> amount)
    {
        var probe=Module("ItemLifecycleProbe");
        Ensure((bool)AccessTools.PropertyGetter(probe,"LoopObserver").Invoke(null,null),"missing loop observer");
        void Enable(string field,bool on)=>AccessTools.Field(Module("Settings"),field).SetValue(null,on);
        Enable("DetailedProfiling",true);
        Enable("ProfileItemLifecycle",true);
        Enable("ScheduleActiveItems",true);
        var map=AccessTools.DeclaredMethod(typeof(MapEntity),"UpdateAll");
        var update=map.CreateDelegate<Action<float,Camera>>();
        var begin=AccessTools.Method(probe,"Begin").CreateDelegate<Action>();
        var end=AccessTools.Method(probe,"End").CreateDelegate<Action>();
        AccessTools.Field(typeof(Entity),"Spawner").SetValue(null,spawner);
        for(int i=0;i<300;i++) Item.ItemList.Add(Stub<Item>());
        void Check(int loops,int tails,int invalid,int queues)
        {
            begin();
            update(1f/60f,null);
            end();
            Ensure(amount("itemLoop","Calls")==loops && amount("itemToExit","Calls")==tails &&
                amount("itemUnpaired","Calls")==invalid && amount("queue","Calls")==queues,
                $"map probe loop/tail/unpaired/queues {amount("itemLoop","Calls")}/{amount("itemToExit","Calls")}/{amount("itemUnpaired","Calls")}/{amount("queue","Calls")}");
        }
        Check(1,0,0,1);
        AccessTools.Method(Module("ItemDispatch"),"Install").Invoke(null,new object[]{owner});
        Ensure((bool)Read("ItemDispatch","Installed"),"ItemDispatch inactive");
        Check(1,0,0,1);
        Enable("ProfileItemLifecycle",false);
        Check(0,0,0,0);
        Enable("ProfileItemLifecycle",true);

        var lua=Assembly.Load("LuaCsForBarotraumaPluginServer");
        var priority=lua.GetType("Barotrauma.LuaCs.UpdatePriorityService",true);
        var gameType=lua.GetType("Barotrauma.LuaCs.LuaGame",true);
        var game=RuntimeHelpers.GetUninitializedObject(gameType);
        foreach(var key in new[]{"pendingPriorityChanges","UpdatePriorityItems","UpdatePriorityCharacters"})
        {
            var field=AccessTools.Field(gameType,key);
            field.SetValue(game,Activator.CreateInstance(field.FieldType));
        }
        void Set(string key,object value)=>AccessTools.Field(priority,key).SetValue(null,value);
        Set("_game",game);
        Set("_mapEntityUpdateInterval",1);
        Set("_poweredUpdateInterval",1);
        var bridge=new Harmony("LuaCsForBarotrauma.UpdatePriority");
        bridge.Patch(map,prefix:new HarmonyMethod(priority,"MapEntity_UpdateAll_Pre"));
        Check(1,0,0,1);
        Ensure((bool)Read("ItemDispatch","Installed"),"LuaCs priority pass-through retired ItemDispatch");
        Set("_mapEntityUpdateTick",0);
        Set("_mapEntityUpdateInterval",2);
        Check(0,1,0,0);
        Check(1,0,0,1);
        bridge.UnpatchSelf();
        var malformed=new Harmony("ra.entity3.ambiguous");
        malformed.Patch(AccessTools.DeclaredMethod(typeof(EntitySpawner),"Update"),
            prefix:new HarmonyMethod(typeof(Program),nameof(RepeatPending)));
        Check(0,0,1,1);
        malformed.UnpatchSelf();
        var skip=new Harmony("ra.entity3.skipped-map");
        skip.Patch(map,prefix:new HarmonyMethod(typeof(Program),nameof(SkipMap)));
        Check(0,0,1,0);
        skip.UnpatchSelf();
        Item.ItemList.Clear();
        AccessTools.Field(typeof(Entity),"Spawner").SetValue(null,null);
        Console.WriteLine("itemLoop real map, live ItemDispatch, LuaCs priority full and partial, skipped, off OK");
    }
    public static void RepeatPending()=>Item.UpdatePendingConditionUpdates(0f);
    public static bool SkipMap()=>false;
}
#endif
