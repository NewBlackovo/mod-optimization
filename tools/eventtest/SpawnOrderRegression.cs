using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;

// Offline state-machine test. Use a synthetic creation scope but real CreateEvent,
// with the normal pending and unique indexes. No server process or network peers.
internal static class SpawnOrderRegression
{
    sealed class State : NetEntityEvent.IData { }
    static T Blank<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    static void Require(bool ok,string error) { if (!ok) throw new Exception(error); }

    internal static void Run(Assembly mod, Harmony harmony)
    {
        var guard = mod.GetType("ReboundGuard.ItemSpawnEventOrder",true);
        object Call(string name,params object[] args) => AccessTools.Method(guard,name).Invoke(null,args);
        var previous = GameMain.GameSession;
        try
        {
            GameMain.GameSession = Blank<GameSession>();
            var srv = Blank<GameServer>();
            srv.ServerSettings = Blank<ServerSettings>();
            AccessTools.Field(typeof(GameServer),"connectedClients").SetValue(srv,new List<Client>());
            var manager = new ServerEntityEventManager(srv);
            var spawner = Blank<EntitySpawner>();
            var item = Blank<Item>();
            var a = new State();
            var b = new State();
            var spawn = new EntitySpawner.SpawnEntity(item);
            foreach (string name in new[]{"EntityEventIndex","PendingEventIndex"})
                AccessTools.Method(mod.GetType("ReboundGuard."+name,true),"Install").Invoke(null,new object[]{harmony});
            Call("Install",harmony);
            Require((bool)AccessTools.Field(guard,"Installed").GetValue(null),"spawn order not installed");
            var depth = AccessTools.Field(guard,"creationDepth");
            depth.SetValue(null,1);
            try { Call("BeforeConstructor",item); }
            finally { depth.SetValue(null,0); }
            manager.CreateEvent(item,a,default);
            manager.CreateEvent(item,b,default);
            Require(manager.UniqueEvents.Count == 0 && manager.Events.Count == 0,"early state leaked");
            Call("AfterEvent",manager,spawner,spawn,true);
            Require(manager.UniqueEvents.Count == 0 && manager.Events.Count == 0,"unaccepted spawn released events");
            manager.CreateEvent(spawner,spawn,default);
            Require(manager.UniqueEvents.Count == 3 && manager.Events.Count == 3,"event count");
            foreach (var events in new[]{manager.Events,manager.UniqueEvents})
                Require(ReferenceEquals(events[0].Data,spawn) && ReferenceEquals(events[1].Data,a) &&
                    ReferenceEquals(events[2].Data,b) && events[1].ID == events[0].ID+1 &&
                    events[2].ID == events[1].ID+1,"event data or order");
            Call("AfterEvent",manager,spawner,spawn,true);
            Require(manager.Events.Count == 3 && ((string)Call("Report")).Contains("waiting_events=0"),"duplicate release");
            Console.WriteLine("spawn order: pending + unique indexes, rejected spawn, FIFO, identity, IDs and single release OK");
        }
        finally
        {
            Call("Stop");
            harmony.UnpatchSelf();
            GameMain.GameSession = previous;
        }
    }
}
