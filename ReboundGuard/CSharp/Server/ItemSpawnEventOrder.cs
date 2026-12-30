using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace ReboundGuard
{
    // Hold constructor/load events before IDs are assigned, until the native spawn is queued.
    internal static class ItemSpawnEventOrder
    {
        private sealed class DeferredEvent
        {
            internal ServerEntityEventManager Manager;
            internal NetEntityEvent.IData Data;
            internal Option<uint> Package;
        }

        private sealed class PendingItem
        {
            internal readonly Queue<DeferredEvent> Events = new Queue<DeferredEvent>();
            internal ServerEntityEventManager Manager;
            internal bool Announced, Draining;
        }

        private static readonly ConditionalWeakTable<Item, PendingItem> pending = new ConditionalWeakTable<Item, PendingItem>();
        [ThreadStatic] private static int creationDepth;
        internal static bool Installed;
        private const string ActiveGuardKey = "Barotrauma.ItemSpawnEventOrder.v1";
        private static readonly Func<bool> activeGuard = () => Installed;
        private static bool externallyCovered;
        private static long deferred, replayed, repaired, abandoned;

        // Keep the audit fail-closed. Export only fixed reasons, never third-party owner strings.
        private static string Rejection(MethodBase method, string expected)
        {
            if (method == null) return "missing";
            string actual = SemanticFingerprint.Of(method);
            if (string.IsNullOrEmpty(actual)) return "unreadable";
            if (actual != expected) return "fingerprint actual=" + actual;
            return PatchSafety.HasForeignPatch(method) ? "foreign_patch" : null;
        }

        internal static void Install(Harmony harmony)
        {
            if (Installed) return;
            if (!Settings.FixItemSpawnEventOrder || !GameVersions.IsServer || !GameVersions.SupportsMethodAudit) return;
            if (AppDomain.CurrentDomain.GetData(ActiveGuardKey) is Func<bool> active && active())
            {
                externallyCovered = true;
                Plugin.Log("item spawn event order: shared guard already active");
                return;
            }
            var inventory = AccessTools.DeclaredMethod(typeof(Character), "SpawnInventoryItems",
                new[] { typeof(Inventory), typeof(ContentXElement), typeof(bool) });
            var recursive = AccessTools.DeclaredMethod(typeof(Character), "SpawnInventoryItemsRecursive");
            var process = AccessTools.DeclaredMethod(typeof(EntitySpawner), "ProcessAll", new[] { typeof(bool) });
            var constructor = AccessTools.Constructor(typeof(Item),
                new[] { typeof(Rectangle), typeof(ItemPrefab), typeof(Submarine), typeof(bool), typeof(ushort) });
            var create = AccessTools.DeclaredMethod(typeof(ServerEntityEventManager), "CreateEvent",
                new[] { typeof(IServerSerializable), typeof(NetEntityEvent.IData), typeof(Option<uint>) });
            var clear = AccessTools.DeclaredMethod(typeof(ServerEntityEventManager), "Clear", Type.EmptyTypes);
            var methods = new MethodBase[] { inventory, recursive, process, constructor, create, clear };
            string[] fingerprints =
            {
                "S59302448ED3A22F8E887E0B10E8D3D22E34AE4E4A4354463337CC64DBB7556B1",
                "S821AC1C47073F032821C8D2DE10D4CA413FAF6DFEF603D534CF34EFF9B4EE889",
                "S97322BD8CF60C27E11742A5230544BFE6E1327E8E5C00646A5696A25377BE405",
                "SE386773EAA9A69DC345EDD3085CA99B6D3CA21E2C6CEE8C81E591CEA7989BF3B",
                "SB8E45DA064E69C6FBEB46D831005A1AC1716394269BC643902292AF378C84137",
                "SE71A024468023A8D83602C4C6A27EC3AE1B142755A57120FBE48B7189E6A49BE"
            };
            // One alternate tuple for the audited Linux dedicated server. Keep the
            // entry point, ProcessAll and CreateEvent checks shared by both builds.
            const string linuxRecursive = "SB2EF7FEA3BC23B6F47009EDD0FACD5E6AA240FE360BF1303DDE668F7549A241C";
            if (OperatingSystem.IsLinux() && GameVersions.Current == new Version(1,15,41,0) &&
                SemanticFingerprint.Of(recursive) == linuxRecursive)
            {
                fingerprints[1] = linuxRecursive;
                fingerprints[3] = "S2E4D3F7199F854EB0CD912390646C525A5D9D4D5333796826BD72AA564E9F4B4";
                fingerprints[5] = "SB49269D1FED9AD52093FCC911790414A7B1ACE5416B5FD6CF9340E0660C2B64F";
            }
            for (int i = 0; i < methods.Length; i++)
            {
                string reason = Rejection(methods[i], fingerprints[i]);
                if (reason != null)
                {
                    Plugin.Log("item spawn event order: original path, unverified method or patch conflict at " + i + " reason=" + reason);
                    return;
                }
            }
            // Hooks stay inert until every patch has installed successfully.
            harmony.Patch(inventory, prefix: Hook(nameof(BeforeInventory)), finalizer: Hook(nameof(LeaveCreation)));
            harmony.Patch(process, prefix: Hook(nameof(BeforeProcess)), finalizer: Hook(nameof(LeaveCreation)));
            harmony.Patch(constructor, prefix: Hook(nameof(BeforeConstructor)), finalizer: Hook(nameof(ConstructorFinished)));
            harmony.Patch(create, prefix: Hook(nameof(BeforeEvent)), postfix: Hook(nameof(AfterEvent)));
            harmony.Patch(clear, postfix: Hook(nameof(AfterClear)));
            Installed = true;
            externallyCovered = false;
            AppDomain.CurrentDomain.SetData(ActiveGuardKey, activeGuard);
            Plugin.Log("item spawn event order: installed after six method checks");
        }

        private static HarmonyMethod Hook(string name) => new HarmonyMethod(typeof(ItemSpawnEventOrder), name);

        private static int EnterCreation(bool networked)
        {
            int previous = creationDepth;
            bool enabled = Installed && Settings.FixItemSpawnEventOrder && networked &&
                GameMain.Server != null && Thread.CurrentThread == GameMain.MainThread;
            creationDepth = enabled ? previous + 1 : 0;
            return previous;
        }

        private static void BeforeInventory(bool createNetworkEvent, out int __state) => __state = EnterCreation(createNetworkEvent);
        private static void BeforeProcess(bool createNetworkEvents, out int __state) => __state = EnterCreation(createNetworkEvents);
        private static Exception LeaveCreation(Exception __exception, int __state)
        {
            creationDepth = __state;
            return __exception;
        }

        private static void BeforeConstructor(Item __instance)
        {
            if (Installed && creationDepth > 0) pending.GetValue(__instance, _ => new PendingItem());
        }

        private static Exception ConstructorFinished(Item __instance, Exception __exception)
        {
            if (__exception != null && pending.TryGetValue(__instance, out var state))
            {
                abandoned += state.Events.Count;
                pending.Remove(__instance);
            }
            return __exception;
        }

        private static bool BeforeEvent(ServerEntityEventManager __instance, IServerSerializable entity,
            NetEntityEvent.IData extraData, Option<uint> pluginContentPackageHash)
        {
            if (!Installed || !(entity is Item item) || !pending.TryGetValue(item, out var state)) return true;
            if (state.Announced)
            {
                if (!state.Draining) Drain(item, state);
                return true;
            }
            if (state.Manager != null && !ReferenceEquals(state.Manager, __instance))
            {
                Plugin.Log("item spawn event order: unexpected event manager, using original path");
                return true;
            }
            state.Manager = __instance;
            state.Events.Enqueue(new DeferredEvent { Manager = __instance, Data = extraData, Package = pluginContentPackageHash });
            deferred++;
            return false;
        }

        private static void AfterEvent(ServerEntityEventManager __instance, IServerSerializable entity,
            NetEntityEvent.IData extraData, bool __runOriginal)
        {
            if (!Installed || !__runOriginal || !(entity is EntitySpawner) ||
                !(extraData is EntitySpawner.SpawnEntity spawn) || !(spawn.Entity is Item item) ||
                !pending.TryGetValue(item, out var state)) return;
            if (state.Manager != null && !ReferenceEquals(state.Manager, __instance)) return;
            // ValidateEntity can decline a call. Only an accepted spawn releases state.
            if (!ContainsSpawn(__instance.UniqueEvents, entity, spawn)) return;
            state.Announced = true;
            Drain(item, state);
        }

        private static bool ContainsSpawn(List<ServerEntityEvent> events, IServerSerializable entity, EntitySpawner.SpawnEntity spawn)
        {
            for (int i = events.Count - 1; i >= 0; i--)
                if (ReferenceEquals(events[i].Entity, entity) && ReferenceEquals(events[i].Data, spawn)) return true;
            return false;
        }

        private static void Drain(Item item, PendingItem state)
        {
            state.Draining = true;
            int count = state.Events.Count;
            try
            {
                while (state.Events.Count > 0)
                {
                    DeferredEvent next = state.Events.Peek();
                    next.Manager.CreateEvent(item, next.Data, next.Package);
                    state.Events.Dequeue();
                    replayed++;
                }
                pending.Remove(item);
                if (count > 0)
                {
                    repaired++;
                    string message = "item spawn event order: item=" + item.Prefab?.Identifier +
                        " id=" + item.ID + " deferred=" + count + " replayed after spawn";
                    DiagnosticLog.Append(message);
                    if (repaired <= 8) Plugin.Log(message);
                }
            }
            finally { state.Draining = false; }
        }

        private static void AfterClear(ServerEntityEventManager __instance, bool __runOriginal)
        {
            if (!__runOriginal) return;
            foreach (var pair in pending)
                if (pair.Value.Manager == null || ReferenceEquals(pair.Value.Manager, __instance))
                {
                    abandoned += pair.Value.Events.Count;
                    pending.Remove(pair.Key);
                }
        }

        internal static string Report()
        {
            int items = 0, events = 0;
            foreach (var pair in pending)
            {
                items++;
                events += pair.Value.Events.Count;
            }
            return $"item spawn event order: installed={Installed} external_guard={externallyCovered} enabled={Settings.FixItemSpawnEventOrder} " +
                $"deferred={deferred} replayed={replayed} repaired_items={repaired} waiting_items={items} waiting_events={events} cleared_events={abandoned}";
        }

        internal static void Reset()
        {
            RoundRetention.Detach(pending);
            creationDepth = 0;
            deferred = replayed = repaired = abandoned = 0;
        }

        internal static void Stop()
        {
            Installed = false;
            externallyCovered = false;
            if (ReferenceEquals(AppDomain.CurrentDomain.GetData(ActiveGuardKey), activeGuard))
                AppDomain.CurrentDomain.SetData(ActiveGuardKey, null);
            Reset();
        }
    }
}
