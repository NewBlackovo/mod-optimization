using System;
using System.Linq;
using System.Reflection;
using Barotrauma.Networking;
using HarmonyLib;

namespace ReboundGuard
{
    // Opt-in only. The same inclusive clock/allocation counters as the subsystem
    // profiler. Peer.Update includes dispatch of incoming messages. ClientWriteIngame
    // contains the position, event and send phases, so don't sum parent and child.
    internal static class NetworkTimings
    {
        internal static void Install(Harmony harmony)
        {
            if (!Settings.DetailedProfiling || !Settings.ProfileNetworkUpdates) return;
            int attached=0;
            void Add(Type type,string name,int args)
            {
                if(type==null) return;
                var methods=type.GetMethods(BindingFlags.Static|BindingFlags.Instance|BindingFlags.Public|
                    BindingFlags.NonPublic|BindingFlags.DeclaredOnly)
                    .Where(m=>m.Name==name && m.GetParameters().Length==args && !m.IsAbstract).ToArray();
                if(methods.Length==1 && Plugin.TryInstall("network timing "+type.Name+"."+name,
                    ()=>SubsystemProfiler.Add(harmony,methods[0]))) attached++;
            }
            var peer=typeof(GameServer).Assembly.GetType("Barotrauma.Networking.LidgrenServerPeer");
            Add(peer,"Update",1);
            Add(peer,"Send",4);
            Add(typeof(GameServer),"ClientWriteIngame",1);
            Add(typeof(GameServer),"WriteClientList",3);
            Add(typeof(PositionIntervalShortcut),"TryBatch",1);
            Add(typeof(ServerEntityEventManager),"GetEventsToSync",1);
            Add(typeof(NetEntityEventManager),"Write",4);
            Plugin.Log("network timing probes installed="+attached+"/7");
        }
    }
}
