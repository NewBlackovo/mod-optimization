using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.LuaCs;
using Barotrauma.LuaCs.Events;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace ReboundGuard
{
    // LuaCs 1.15 plugin event plumbing, measured on a TSM server: ~37% of server simulation
    // time and ~70% of all managed allocation came from HarmonyEventPatchesService's
    // Connection.SendSignal postfix (every signal, every wire) through EventService and its
    // AsyncReaderWriterLock, almost always to find "no subscribers".
    //
    // 1. Reader lock: AcquireReaderLock is an async method awaited synchronously, so even an
    //    uncontended read allocates a state machine, Task, delegate and token. When the write
    //    semaphore is free we perform the identical semaphore operations synchronously and
    //    return a cached completed Task; any contention or cancellation runs the original.
    // 2. No-subscriber skips: the hot LuaCs patches only publish to subscribers looked up in
    //    EventService's dictionaries. We read those (ConcurrentDictionary, lock-free safe)
    //    with cached keys and call the original publish/Call only for recipients that have a
    //    subscriber, preserving order and per-recipient semantics (e.g. TSM's door hooks).
    // Fingerprint gated per role on every LuaCs method whose semantics this relies on.
    internal static class LuaEventFastPath
    {
        private static readonly string[] Audited =
        {
            // LuaCs 1.0.121 client (Windows + Linux identical)
            "F99E78FEF8AA74C04CBDFF052A251DCFB52077F0ED6113DD1CD2FB49543BE6F8", "FE4CFED335A710F75C25E1A6BE86FB1475E0E9913E24D0AAAB40E85B222491AC",
            "3AF6A2060B721EE8A85FE2F22D9A89B357A9600378468728B3377F47B76C8A3E", "6AAFB2EBE36548E92D15308EBE027CCAF9013704B08DDCF37518EC12B0F79EFA",
            "EB85C2E07715AD0EFAAE9D16D8060D68B08F305073580A5363CD57376F6A1A29", "F1214A5167C6974365D322C90C887A539013C9CFB076DB78126759DE4BB539AE",
            "0659737052739273C5212ABAA6B475D3F5895A9DFBCB8C07E3D095137C464251", "3235DEEFF290C3868E079B319951A1F3B1BAE1952947C931C454FA2F93EA2C19",
            "C88562F4DB15750BF63A5574E856DBCF10DD1E9AC573215BDB55BE885ED578B9", "86708289B84B0D727B5053455D5C8E73C7540BF0093BF7F7FAEB6E25B458C46E",
            "B4645485E5AEC6937E95112506C47F74A7F8312A2CEF76DBC5847DBC59FAD961", "28CA8ADAA8B9C30D33FDFCCADFB8A3BB61E1279D8A3CD69D36690F9250E22A77",
            "60D66CAD87775EF883C589C0B5DD7CA5BE5423A2922B2740ABA5750A2E708431", "E154343C2E53CDFBC7C39FE1E98E0049265C6F9A08347EFADB899CC0583FBC32",
            // LuaCs 1.0.121 server (Windows + Linux identical)
            "DDF791611204EF18B4CFD0196FC63A9D46A9458700DEC2553BE1C043907A3D19", "39BAB35277F66387A03E17563D153D23DA1CE9DC7DB2F4E36BE95B1EA6D0AF4D",
            "B80F3FAF907C6DE51739AF7BA4241B44606E3D33F3ED4A3ED6A46E206656C10A", "6F0F3698D9796C3800FA1651179FA7E55482912F4112A1905EAB9013A7E5B69C",
            "4539368D0DF721E6C23C4D0CE2FA3F059DF5D56168CD1A21AD36AB41FAC56CB6", "EA13D163471B00EAE58500EDB6F467B4E2334D6DAEE00093A110C3167D906B96",
            "7C531E6C1B2F474441D70DD12555469F32C1162C204D93ED777125364733B935", "362EC706EA6D20CF77E46FF2B4DFCC269983CDEF02767127864BDFE635780068",
            "E1C1BB5D804439EF3281957128D4F8DAF57E3A8312B7EB345CF04C285A451D6D", "6099B2C072CD172124FA3FC4EF264BD27CD93128897D93D1040A0B3D5E028EC1",
            "FF6C39298978C8D34FC174F3177AB6E43ECC51FF9D5765E14169D8198A603482", "F2F7131EA893EE03E74E353FD60CD4650B55721BE50D46D00FBB7A925940E5A6",
            "17E5C845AFCCD05AC8F70F978C4F57B4E6D9320A41EA9CA8E448EBAE8E8B2560", "DDE593C467467D006EFDEC469FF7FCEFF2B8F309B4BE1E3F82F38335FB5880C7",
        };

        private sealed class ReaderGrant : IDisposable
        {
            internal readonly AsyncReaderWriterLock Owner;
            internal readonly Task<IDisposable> Completed;
            internal ReaderGrant(AsyncReaderWriterLock owner) { Owner = owner; Completed = Task.FromResult<IDisposable>(this); }
            // Same as the original LockToken: each Dispose releases one reader.
            public void Dispose() => Owner.ReleaseReaderLock();
        }
        private static ReaderGrant lastGrant; // EventService normally owns the only hot lock
        private static readonly ConditionalWeakTable<AsyncReaderWriterLock, ReaderGrant> Grants = new ConditionalWeakTable<AsyncReaderWriterLock, ReaderGrant>();

        // Boxed EventService.TypeStringKey values (private struct; see LuaBridgeOptimizer).
        private static readonly object SignalKey = new EventService.TypeStringKey(typeof(IEventSignalReceived));
        private static readonly object UpdateKey = new EventService.TypeStringKey(typeof(IEventUpdate));
        private static readonly object GapKey = new EventService.TypeStringKey(typeof(IEventGapOxygenUpdate));
        private static readonly object AfflictionKey = new EventService.TypeStringKey(typeof(IEventAfflictionUpdate));
        // Prefabs live for the content-package lifetime; Reset() drops them with the plugin.
        private static readonly Dictionary<ItemPrefab, object> SignalHookKeys = new Dictionary<ItemPrefab, object>(ReferenceEqualityComparer.Instance);
        private static readonly Dictionary<ItemPrefab, object> ApplyItemKeys = new Dictionary<ItemPrefab, object>(ReferenceEqualityComparer.Instance);
        private static readonly Dictionary<Identifier, object> ApplySpeciesKeys = new Dictionary<Identifier, object>();

        private static bool installed;
        private static long lockFast, lockContended, signalsSkipped, signalsForwarded, applySkipped, applyForwarded, updatesSkipped, gapsSkipped, afflictionsSkipped;

        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.OptimizeLuaEvents)) return;
            var patches = typeof(HarmonyEventPatchesService);
            MethodInfo signal = AccessTools.Method(patches, "Connection_SendSignal_Post"), apply = AccessTools.Method(patches, "StatusEffect_Apply_Pre"),
                update = AccessTools.Method(patches, "CoroutineManager_Update_Post"), gap = AccessTools.Method(patches, "Gap_UpdateOxygen_Pre"),
                affliction = AccessTools.Method(patches, "Affliction_Update_Post"), acquire = AccessTools.Method(typeof(AsyncReaderWriterLock), "AcquireReaderLock");
            var audited = new List<MethodBase> { signal, apply, update, gap, affliction, acquire,
                AccessTools.Method(typeof(AsyncReaderWriterLock), "ReleaseReaderLock"), AccessTools.Method(typeof(AsyncReaderWriterLock), "AcquireWriterLock"),
                AccessTools.Method(typeof(AsyncReaderWriterLock), "ReleaseWriterLock") };
            foreach (MethodInfo method in new[] { acquire, AccessTools.Method(typeof(AsyncReaderWriterLock), "AcquireWriterLock") })
            {
                Type machine = method?.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType;
                audited.Add(machine == null ? null : AccessTools.Method(machine, "MoveNext"));
            }
            foreach (MethodInfo method in typeof(EventService).GetMethods(BindingFlags.Instance | BindingFlags.Public))
                if (method.Name == "Call" || method.Name == "PublishEvent") audited.Add(method);
            foreach (MethodBase method in audited)
            {
                if (method == null || !Fingerprints.Matches(method, Audited) || PatchSafety.HasForeignPatch(method))
                { Plugin.Log("Lua event fast paths not installed: unaudited LuaCs code " + (method == null ? "(missing)" : method.DeclaringType?.Name + "." + method.Name + " " + Fingerprints.Of(method))); return; }
            }
            Plugin.TryInstall("Lua event fast paths", () =>
            {
                harmony.Patch(acquire, prefix: Method(nameof(BeforeAcquireReader)));
                harmony.Patch(signal, prefix: Method(nameof(BeforeSignalPost)));
                harmony.Patch(apply, prefix: Method(nameof(BeforeApplyPre)));
                harmony.Patch(update, prefix: Method(nameof(BeforeUpdatePost)));
                harmony.Patch(gap, prefix: Method(nameof(BeforeGapPre)));
                harmony.Patch(affliction, prefix: Method(nameof(BeforeAfflictionPost)));
                installed = true;
                Plugin.Log("Lua event fast paths installed: zero-allocation uncontended reader lock; signal/status-effect/update/gap/affliction events skip lookups without subscribers");
            });
        }
        private static HarmonyMethod Method(string name) => new HarmonyMethod(typeof(LuaEventFastPath), name);

        private static bool BeforeAcquireReader(AsyncReaderWriterLock __instance, CancellationToken token, ref Task<IDisposable> __result)
        {
            if (!Settings.OptimizeLuaEvents) return true; // live switch: original LuaCs path
            if (token.CanBeCanceled || !__instance._writeSemaphore.Wait(0)) { Interlocked.Increment(ref lockContended); return true; }
            // Holding the write semaphore excludes writers and other incrementers, as in the original.
            if (Interlocked.Increment(ref __instance._readerCount) == 1 && !__instance._readSemaphore.Wait(0))
            {
                // The last reader has decremented but not yet released: undo and await natively.
                Interlocked.Decrement(ref __instance._readerCount);
                __instance._writeSemaphore.Release();
                Interlocked.Increment(ref lockContended);
                return true;
            }
            __instance._writeSemaphore.Release();
            ReaderGrant grant = lastGrant;
            if (grant == null || grant.Owner != __instance) lastGrant = grant = Grants.GetValue(__instance, owner => new ReaderGrant(owner));
            __result = grant.Completed;
            Interlocked.Increment(ref lockFast);
            return false;
        }

        private static EventService Service => HarmonyEventPatchesService._eventService is EventService service && !service.IsDisposed ? service : null;
        private static bool HasTyped(EventService service, object key) =>
            service._subscribers.TryGetValue((EventService.TypeStringKey)key, out var subscribers) && !IsEmpty(subscribers);
        private static bool HasLegacy(EventService service, object key) =>
            service._luaLegacyEventsSubscribers.TryGetValue((EventService.TypeStringKey)key, out var subscribers) && !IsEmpty(subscribers);
        private static object SignalHook(ItemPrefab prefab)
        {
            if (!SignalHookKeys.TryGetValue(prefab, out object key))
                SignalHookKeys[prefab] = key = new EventService.TypeStringKey("signalReceived." + prefab.Identifier);
            return key;
        }

        // ConcurrentDictionary.IsEmpty acquires ALL of the dictionary's locks whenever the
        // dictionary is empty (it confirms the lock-free bucket scan under the locks). An
        // existing-but-empty subscriber set made that ~44% of server simulation time.
        // Call the lock-free scan itself (private AreAllBucketsEmpty). The original's own
        // reads are not synchronized with writers either (subscriptions are made under the
        // RW lock's *reader* side), so this is no weaker. Fallback: an enumerator probe.
        private static readonly Dictionary<Type, Func<object, bool>> EmptyChecks = new Dictionary<Type, Func<object, bool>>();
        private static bool IsEmpty(object dictionary)
        {
            Type type = dictionary.GetType();
            if (!EmptyChecks.TryGetValue(type, out var check)) EmptyChecks[type] = check = CreateEmptyCheck(type);
            return check(dictionary);
        }
        private static Func<object, bool> CreateEmptyCheck(Type type)
        {
            MethodInfo scan = type.GetMethod("AreAllBucketsEmpty", BindingFlags.Instance | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
            if (scan == null || scan.ReturnType != typeof(bool))
                return dictionary => !((System.Collections.IEnumerable)dictionary).GetEnumerator().MoveNext();
            var method = new System.Reflection.Emit.DynamicMethod("RG_AreAllBucketsEmpty", typeof(bool), new[] { typeof(object) }, typeof(LuaEventFastPath).Module, true);
            var il = method.GetILGenerator();
            il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0); il.Emit(System.Reflection.Emit.OpCodes.Castclass, type);
            il.Emit(System.Reflection.Emit.OpCodes.Call, scan); il.Emit(System.Reflection.Emit.OpCodes.Ret);
            return (Func<object, bool>)method.CreateDelegate(typeof(Func<object, bool>));
        }

        // The target is static and its first parameter is literally named "__instance", which
        // Harmony would inject as the (null) instance: bind both arguments by position.
        private static bool BeforeSignalPost(Connection __0, Signal __1)
        {
            if (!Settings.OptimizeLuaEvents) return true; // live switch: original LuaCs path
            EventService service = Service;
            if (service == null) return true; // original behaviour, including its errors
            Connection source = __0; Signal signal = __1;
            foreach (var wire in source.Wires)
            {
                Connection recipient = wire.OtherConnection(source);
                if (recipient == null) { continue; }
                Forward(service, signal, recipient);
            }
            foreach (CircuitBoxConnection connection in source.CircuitBoxConnections) Forward(service, signal, connection.Connection);
            return false;
        }
        private static void Forward(EventService service, Signal signal, Connection recipient)
        {
            bool any = false;
            if (HasTyped(service, SignalKey)) { service.PublishEvent<IEventSignalReceived>(x => x.OnSignalReceived(signal, recipient)); any = true; }
            if (HasLegacy(service, SignalHook(recipient.Item.Prefab))) { service.Call("signalReceived." + recipient.Item.Prefab.Identifier, signal, recipient); any = true; }
            if (any) signalsForwarded++; else signalsSkipped++;
        }

        private static bool BeforeApplyPre(Entity entity, ref bool __result)
        {
            if (!Settings.OptimizeLuaEvents) return true; // live switch: original LuaCs path
            EventService service = Service;
            if (service == null) return true;
            object key;
            if (entity is Item item)
            {
                if (!ApplyItemKeys.TryGetValue(item.Prefab, out key))
                    ApplyItemKeys[item.Prefab] = key = new EventService.TypeStringKey("statusEffect.apply." + item.Prefab.Identifier);
            }
            else if (entity is Character character)
            {
                if (!ApplySpeciesKeys.TryGetValue(character.SpeciesName, out key))
                    ApplySpeciesKeys[character.SpeciesName] = key = new EventService.TypeStringKey("statusEffect.apply." + character.SpeciesName);
            }
            else return true; // original returns true itself
            if (HasLegacy(service, key)) { applyForwarded++; return true; }
            // Without a "statusEffect.apply.<id>" hook the original's Call returns null and it
            // returns true after only reading state; skip the string, boxing and lookup.
            __result = true; applySkipped++;
            return false;
        }

        private static bool BeforeUpdatePost()
        {
            if (!Settings.OptimizeLuaEvents) return true; // live switch: original LuaCs path
            EventService service = Service;
            if (service == null || HasTyped(service, UpdateKey)) return true;
            HarmonyEventPatchesService._loggerService?.ProcessLogs(); // the original's other step
            updatesSkipped++;
            return false;
        }

        private static bool BeforeGapPre(ref bool __result)
        {
            if (!Settings.OptimizeLuaEvents) return true; // live switch: original LuaCs path
            EventService service = Service;
            if (service == null || HasTyped(service, GapKey)) return true;
            __result = true; gapsSkipped++; // no subscriber can veto: "should" stays null
            return false;
        }

        private static bool BeforeAfflictionPost()
        {
            if (!Settings.OptimizeLuaEvents) return true; // live switch: original LuaCs path
            EventService service = Service;
            if (service == null || HasTyped(service, AfflictionKey)) return true;
            afflictionsSkipped++;
            return false;
        }

        internal static string Report()
        {
            long fast = Interlocked.Exchange(ref lockFast, 0), native = Interlocked.Exchange(ref lockContended, 0);
            MetricsCsv.Record("lua_lock_fast", fast); MetricsCsv.Record("lua_lock_native", native);
            MetricsCsv.Record("lua_signal_events_skipped", signalsSkipped); MetricsCsv.Record("lua_signal_events_forwarded", signalsForwarded);
            MetricsCsv.Record("lua_apply_hooks_skipped", applySkipped);
            string text = "Lua event fast paths: installed=" + installed + "; fast_reader_locks=" + fast + "; native_reader_locks=" + native +
                "; signal_events_skipped=" + signalsSkipped + "; signal_events_forwarded=" + signalsForwarded + "; apply_hooks_skipped=" + applySkipped +
                "; apply_hooks_forwarded=" + applyForwarded + "; update_events_skipped=" + updatesSkipped + "; gap_events_skipped=" + gapsSkipped + "; affliction_events_skipped=" + afflictionsSkipped;
            signalsSkipped = signalsForwarded = applySkipped = applyForwarded = updatesSkipped = gapsSkipped = afflictionsSkipped = 0;
            return text;
        }
        internal static void Reset() { installed = false; lastGrant = null; ApplySpeciesKeys.Clear(); ApplyItemKeys.Clear(); SignalHookKeys.Clear(); EmptyChecks.Clear(); }
    }
}
