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
            // 1.15.40.0 / LuaCs 1.0.125: exact release assembly fingerprints.
            "74A6EB8D78B8F9572353C43F811AFF497092CC47A5E3ACB7E0C0DDB62CA180C3",
            "784EC871BC112DE5266CCBEB6F82D108F9D2625CD0414A8CB0801EDBEACB59A4",
            "A6B9190247A041302582ACC6A0EF66352DB2CA409378C95475686C39DEF5BCF6",
            "836DACDF52ACE17D385107C1D3B9D5EC5928FEA255AEDFD6500CDC59C6490BD7",
            "23663DD40E1F615A4C09DB0B48EFD6AAA5A85549DD2A384B35042437DAB55D96",
            "D9E8E56E9567A3E1C4B68DB9EC73E41D49CD25B8FFBD85C135F431B74E848ECF",
            "F2D4E7BDE469B300FC40CC789D52BD99D0BDB8C8B501E88468466980483E2840",
            "7CE2A218C6307AC8FF068048E243539357E979A6216AF1B9AEF0C50A4EAB5729",
            "C631ABCABBB8B1E6D0C78CF02E6A030AAABE2EFF32A8905B96E727FC094AFB60",
            "CA4B4D894BB9EF54D6B5F136C19B555C0D2DE1078B1E154994172CE656BACB57",
            "679DE4D0FF531B21178FAA75A9FE75A60DBA3A79C6837A039FD19367A6B49962",
            "F262917570033005E2A52DC6E934ACBEE3B3B656301FCF1258845EA018D1C7B7",
            "A237E2447937E68181257F5A498DED113579CC84C759C0C06942C20468B62995",
            "9EAA5F3A229A4AE6FE7DC2DD47EDECCEBE2D654840681C5F33474211BCFD0073",
            "704BE13816D6A8466E92881D8EC35139E05464CD6DC1B90436141D291B56CBB7",
            "3AC61C9D9CF44A8F0791123D5A25FC341FE2F9AE5195D3C3A662E5B1608D0096",
            "4ADC6AAD7C0E85F7969A68ED324DA0C96DE55A0E4576E5A696C359397FDBD410",
            "28710B8805F4606F19DF19B44EDE0B4D6CAE27FB6504F7722F32DA921CF6EF5E",
            "6C67294BAF3061753BCDC3F15C6F3B0B52BAF0B6169217F3345340F2AC9A2FAB",
            "67B5BAD828C15E295CFC30D805EC51D2A7D3EF1756FC3C355A9515A9A4A6A0E0",
            "9210302111B72609EC83064AFF7EC41FAA0130D24D078B9CF2F3EE8AF17EFEF8",
            "C67F0543E1D4F7DA1BFB25BCB7D646997ACEAAA88AE635086D37B095794F43F4",
            "48BD28455D91586518D38002F90A42C476AB39EA81CA56A3FEDF1BA9ACCAFA12",
            "4DFFC41F03333D60FB1913DD11185DA9A02B563F478F0828CBAAFBD80A621814",
            "B7E417179E94327445AADA9D8994D06D7FBBF84059B73A9A1E1DA790D7AC6B71",
            "C94F0826EA1A19C81BBB3177C2E22D76A8869591338655262FA9152D8D53BD40",
            "0DA070D986C2D5DD7CCA1C733DCD9A4FA0571CA3B731EB7658488126DBCC6C1B",
            "8FB7A89CBABB1AF0C3EBB75ADD9509A98DAD22E0A46D26AB894F5918E0EA6924",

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
            // LuaCs 1.0.124 client. Verified identical IL across Steam platform builds.
            "0B9B7FDF7FB82F039EDD67DC7BD26BB39A38942BA07C3A9F7532B375AEC6CA40", "9DA6B61421BFE9F999D31FD4794D76751F854652A86AA80168C2FFB929449499",
            "1810C6005D5433A22AAD07C033CF39E51BDC15CEC803407534418EE8A4B3F535", "5A246CD34E5CC975B6AF1A5E04A346BF5084F71D0517D6696BCE53982FB5250C",
            "E64B4F7F0C23FE5828DD7C715958C55BBD3971B13F05F5EC5154427EA729FA2B", "9D161803D98ADA64D447115D1C779F8D20A9A644DA68C0BE7A0E5BC90A85799F",
            "6E091C7112F4138CC27E4E6586C00E5F83440C3E16AB7190ECBBE2BFEC26BB86", "EB3B50AA364D5B4928ACFEB04FA451FE11781E0D3FE610D682396D2BCFD8515F",
            "ED5F20C5E77BA9B9FA7120CC54E51D26EE3E509F3D6DC40ABE93576DB2288071", "9971A7A5A06CEBBBFE39ACF60539992310C5F3F7660F89588967ADD7BD1CC4C9",
            "5FB8EFB3919D18D2B321D38D0E584076681F3EDDEA15A4DAE790FCBC97BAC5FC", "23663DD40E1F615A4C09DB0B48EFD6AAA5A85549DD2A384B35042437DAB55D96",
            "889DA15C35A692DBF9399717CD306D3C7B77A6671DE1CACB69E29675472B7B4E", "5A596B6DFC84C40582E14485DD1202E875ECBA64D8E9B68C9475B98A8020D562",
            // LuaCs 1.0.124 server. Verified identical IL across Steam platform builds.
            "2674EF218E1EAD0943AE6491EBB19A958AD80C790C10AD6CE06ED2204853BD39", "829B1F1F13B1952744BF0572B2D2E9FD9C5A05609F5E78CE21D3377F96D4CDF7",
            "FD06A3B6F0BEBE83A3A79C7855982D78E662E08FDC7136095144FE2DEB228369", "349DFA27DC512353B66B90042B9283BCC9E1C50563F5B082F16245E23A54A84D",
            "133FD77898636B5670BFF6738DCE9CF51CD4A3DC54BE2F132B70D41B9193EC22", "4C5FF5B2DBF9C15B423B9D2AF7065AD933FCB6949E75F8C943CD84E7D5092A36",
            "082E897FFBCB9763A227A2E18CF171490A0900C2BEE871D1882855E194776854", "02B000116D2ABA018398FAFA93FE6149E0A28F45EED8AC6C4FDCCBCA8D0286EC",
            "7B5727469D2D7FB29852843E8FE591B0BD2D9F247641E8F2A7FD15BEC81906EC", "61908D2682AF7EB241B471F112278D4669CD3832A7BE6D5DE3D0672F6B909E31",
            "DBBE30C10FC6B7D4E4AF70589FCDBB9A72AD2FFBD1C051556FE2C4ABC9D2DFAA", "6C67294BAF3061753BCDC3F15C6F3B0B52BAF0B6169217F3345340F2AC9A2FAB",
            "E0ED6434961C0E290D86C30E4AB5AEFD3BC581C8EB9FCF0B8EB4D495164C3D61", "F768A9270391FEC85A146C61AE7EB6D84000CF9B98C35B030D93477C5CEF8A2E",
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
        internal static bool ReaderOnly { get; private set; }
        internal static string FallbackReason { get; private set; }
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
                if (method == null)
                {
                    FallbackReason = "缺少预期的 LuaCs 方法";
                    Plugin.Log("Lua event fast paths not installed: expected LuaCs method missing");
                    return;
                }
                string target = method.DeclaringType?.Name + "." + method.Name;
                if (!Fingerprints.Matches(method, Audited))
                {
                    FallbackReason = "此 LuaCs 版本的代码尚未验证：" + target;
                    if (Settings.LabLuaReaderFallback && acquire != null &&
                        Plugin.TryInstall("Lua reader audit", () => InstallReaderOnly(harmony, acquire)) && ReaderOnly)
                    {
                        Plugin.Log("Lua reader only installed; event callbacks remain native: " + target);
                        return;
                    }
                    Plugin.Log("Lua event fast paths not installed: unaudited LuaCs code " + target + " " + Fingerprints.Of(method));
                    return;
                }
                if (PatchSafety.HasForeignPatch(method))
                {
                    FallbackReason = "目标方法有其他补丁：" + target;
                    Plugin.Log("Lua event fast paths not installed: external patch on " + target);
                    return;
                }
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
        // LuaCs b424de5 Linux server and 1.0.124. Match each method in its own
        // role, including both async bodies and the release token we replace.
        private static void InstallReaderOnly(Harmony harmony, MethodInfo acquire)
        {
            var type = typeof(AsyncReaderWriterLock);
            var writer = AccessTools.Method(type, "AcquireWriterLock");
            var token = type.GetNestedType("LockToken", BindingFlags.NonPublic);
            if (token == null || writer == null) return;

            MethodInfo Body(MethodInfo method)
            {
                var state = method.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType;
                return state == null ? null : AccessTools.Method(state, "MoveNext");
            }

            bool Verified(MethodBase method, string expected) =>
                method != null && !PatchSafety.HasForeignPatch(method) && SemanticFingerprint.Of(method) == expected;

            if (!Verified(acquire, "S57FF117893472C3B0DEDD78BF72B52375659390CC9440504ACCBCA0A44D72B88") ||
                !Verified(AccessTools.Method(type, "ReleaseReaderLock"), "S70E11DADB1E40F846B51211BBBD2E24F91FDB4D7AD7A895FCE32EA4DE02C15F2") ||
                !Verified(writer, "S227C81300218354E1179D7B8B242D9441D172F0FC6A0B07C1692F930A8905D4D") ||
                !Verified(AccessTools.Method(type, "ReleaseWriterLock"), "S229A01926141E5EAF0C2D4EB324B53548CE86C1B5B2E80CE267E35AC5F012497") ||
                !Verified(Body(acquire), "SC56EFF51FC433790D2512B468F629BA30E4B513A27F09625BC1BBB8E8446A176") ||
                !Verified(Body(writer), "S1195B7908C18BA554CDFA70759E19F594FF9C3A46C2D11596F88963AFDACD9BC") ||
                !Verified(AccessTools.Constructor(token, new[] { typeof(Action) }), "S20801953E8CAA05C763347FD8DC766E3D8994D5B7C416063D94DCFBD8C179606") ||
                !Verified(AccessTools.Method(token, "Dispose"), "S5F561B74DF461918CC8BA0D2A48B39F1E02D12A31B8D65804F4365F69FBA207B")) return;

            harmony.Patch(acquire, prefix: Method(nameof(BeforeAcquireReader)));
            ReaderOnly = installed = true;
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
        // One cache per calling thread. A slot stores only immutable metadata,
        // never a prefab, a listener, event arguments, or a mutable game object.
        // A collision simply rebuilds that slot. Subscriber lookup stays live.
        private struct SignalName
        {
            internal string Identifier, Name;
            internal object Key;
        }
        [ThreadStatic] private static SignalName[] signalNames;
        private static long nameHits, nameMisses;
        private static SignalName ResolveSignalName(ItemPrefab prefab)
        {
            string id = prefab.Identifier.ToString();
            var table = signalNames ?? (signalNames = new SignalName[256]);
            ref SignalName entry = ref table[RuntimeHelpers.GetHashCode(prefab) & 255];
            if (entry.Key != null && string.Equals(entry.Identifier, id, StringComparison.Ordinal))
            {
                nameHits++;
                return entry;
            }
            string name = "signalReceived." + id;
            nameMisses++;
            return entry = new SignalName { Identifier = id, Name = name, Key = new EventService.TypeStringKey(name) };
        }

        private static void Forward(EventService service, Signal signal, Connection recipient)
        {
            if (!Settings.LabSignalDispatch)
            {
                ForwardBaseline(service, signal, recipient);
                return;
            }
            bool typed = HasTyped(service, SignalKey);
            if (typed) PublishTypedSignal(service, signal, recipient);
            // Typed callbacks may change the recipient or register legacy hooks.
            // Resolve after dispatch and take a local copy for reentrant calls.
            SignalName metadata = ResolveSignalName(recipient.Item.Prefab);
            bool legacy = HasLegacy(service, metadata.Key);
            if (legacy) service.Call(metadata.Name, signal, recipient);
            if (typed || legacy) signalsForwarded++; else signalsSkipped++;
        }

        // Isolate the captured variables so a legacy-only signal never creates
        // a display class. Do not pool arguments that can escape into Lua.
        private static void PublishTypedSignal(EventService service, Signal signal, Connection recipient)
            => service.PublishEvent<IEventSignalReceived>(x => x.OnSignalReceived(signal, recipient));

        private static void ForwardBaseline(EventService service, Signal signal, Connection recipient)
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
            string text = "Lua event fast paths: installed=" + installed + "; reader_only=" + ReaderOnly + "; fast_reader_locks=" + fast + "; native_reader_locks=" + native +
                "; signal_events_skipped=" + signalsSkipped + "; signal_events_forwarded=" + signalsForwarded + "; apply_hooks_skipped=" + applySkipped +
                "; apply_hooks_forwarded=" + applyForwarded + "; update_events_skipped=" + updatesSkipped + "; gap_events_skipped=" + gapsSkipped + "; affliction_events_skipped=" + afflictionsSkipped;
            text += "; signal_name_hits=" + nameHits + "; signal_name_misses=" + nameMisses;
            nameHits = nameMisses = 0;
            signalsSkipped = signalsForwarded = applySkipped = applyForwarded = updatesSkipped = gapsSkipped = afflictionsSkipped = 0;
            return text;
        }
        internal static void Reset() { ReaderOnly = installed = false; signalNames = null; nameHits = nameMisses = 0; FallbackReason = null; lastGrant = null; ApplySpeciesKeys.Clear(); ApplyItemKeys.Clear(); SignalHookKeys.Clear(); EmptyChecks.Clear(); }
    }
}
