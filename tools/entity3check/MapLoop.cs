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
        long Hits() => (long)Read("ItemDispatch","Hits");
        long before=Hits();
        Check(1,0,0,1);
        Ensure(Hits()==before+1,"installed dispatch not reached in MapEntity.UpdateAll");
        Enable("ProfileItemLifecycle",false);
        Check(0,0,0,0);
        Ensure(Hits()==before+2,"dispatch depends on profiler");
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
        Ensure(Hits()==before+3,"LuaCs pass-through failed to dispatch");
        // When interval > 1, LuaCs owns both the partial and full tick.
        Set("_mapEntityUpdateTick",0);
        Set("_mapEntityUpdateInterval",2);
        long Entries() => (long)Read("ItemDispatch","entries");
        long full=Hits(), entered=Entries();
        Check(0,1,0,0);
        Ensure(Hits()==full,"dispatch took over a LuaCs partial update");
        Check(1,0,0,1);
        Ensure(Hits()==full,"dispatch took over a LuaCs full update");
        Set("_mapEntityUpdateInterval",1);
        Check(1,0,0,1);
        Ensure(Hits()==full+1 && Entries()==entered+1,"LuaCs ownership miscount");
        AccessTools.Method(Module("ItemDispatch"),"CaptureWindow").Invoke(null,null);
        Ensure(Entries()==0 && Hits()==full+1,"dispatch window reset");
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
        var eligible=AccessTools.Method(Module("ItemDispatch"),"Enabled").CreateDelegate<Func<bool>>();
        Ensure(!eligible() && (long)Read("ItemDispatch","small")==1,"small map");
        var sample=AccessTools.Field(Module("ItemSamples"),"Installed");
        var active=AccessTools.Property(Module("CaptureProfiler"),"Items");
        var oldSample=sample.GetValue(null);
        var oldActive=active.GetValue(null);
        try
        {
            sample.SetValue(null,true);
            active.SetValue(null,RuntimeHelpers.GetUninitializedObject(Module("ItemSamples")));
            Ensure(!eligible() && (long)Read("ItemDispatch","profiling")==1,"sampling attribution");
        }
        finally { sample.SetValue(null,oldSample); active.SetValue(null,oldActive); }
        AccessTools.Field(typeof(Entity),"Spawner").SetValue(null,null);
        Console.WriteLine("itemLoop real map, verified ItemDispatch hits, LuaCs priority full and partial, skipped, off OK");
    }
    public static void RepeatPending()=>Item.UpdatePendingConditionUpdates(0f);
    public static bool SkipMap()=>false;
}
#endif
