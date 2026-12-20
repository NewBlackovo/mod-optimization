using System;
using System.Reflection;
using System.Threading;
using System.Xml.Linq;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace ReboundGuard
{
    // Only replace the name search during Item construction. Component
    // constructors, XML conversions, overrides and setters remain native.
    internal static class ItemXmlLookup
    {
        internal static bool Installed;
        internal static long Attempts, Hits, Matches, Fallbacks;
        [ThreadStatic] private static int depth;
        private static FeatureGate gate;

        internal static void Install(Harmony harmony)
        {
            var scope=AccessTools.Constructor(typeof(Item),new[]{typeof(Rectangle),typeof(ItemPrefab),
                typeof(Submarine),typeof(bool),typeof(ushort)});
            var api=typeof(XMLExtensions);
            var find=AccessTools.DeclaredMethod(api,"GetAttribute",new[]{typeof(XElement),typeof(string),typeof(StringComparison)});
            var filter=AccessTools.DeclaredMethod(api,"GetAttribute",new[]{typeof(XElement),typeof(Func<XAttribute,bool>)});
            var closure=api.GetNestedType(GameVersions.IsServer ? "<>c__DisplayClass84_0" : "<>c__DisplayClass85_0",
                BindingFlags.Public|BindingFlags.NonPublic);
            var create=closure==null ? null : AccessTools.Constructor(closure);
            var match=closure==null ? null : AccessTools.DeclaredMethod(closure,"<GetAttribute>b__0");
            // Scope observes entry and exit only. A mod modifying the Item
            // constructor still runs. All calls that we bypass are guarded.
            gate=FeatureGate.Prepare("item XML lookup",scope!=null &&
                FeatureGate.Audited(find,"SA81EED2659C0DE153E818063F263F7076ED9575E020D71781E9F3512B4C97CD0",
                    "S7137158D52A4A254E83EAB7D9C1D28182DA8BB76618726F625B19E7557882174") &&
                FeatureGate.Audited(filter,"S878AF67A8F0B03ED277FAFAC2391340D1450704AD0C55E7241907B1C1A4B8D0B") &&
                FeatureGate.Audited(create,"S2B28784C512DF24167ECB69E310BAA8A8DA38CA2101D406030C7394CBBDF22BD") &&
                FeatureGate.Audited(match,"SD06BA0AEDE8FC470CEC4F71D354AE4D24B12187F2FA97387DEAF82AA51BA7B15",
                    "SF8AA0993BB0B737D37193CE2F81AB93D22EAEB2799303876CEE6810DF54C338F"),
                find,filter,create,match);
            if (gate==null) return;
            harmony.Patch(scope,prefix:new HarmonyMethod(typeof(ItemXmlLookup),nameof(Begin)),
                finalizer:new HarmonyMethod(typeof(ItemXmlLookup),nameof(End)));
            harmony.Patch(find,prefix:new HarmonyMethod(typeof(ItemXmlLookup),nameof(BeforeFind)) { priority=Priority.Last });
            gate.Activate(on=>Installed=on);
        }

        private static void Begin(out bool __state)
        {
            __state=Installed && Settings.AccelerateItemCreation && Settings.IndexItemAttributes && Thread.CurrentThread==GameMain.MainThread;
            if (__state) depth++;
        }

        private static void End(bool __state)
        {
            if (__state && depth>0) depth--;
        }

        private static bool BeforeFind(XElement __0,string __1,StringComparison __2,ref XAttribute __result)
        {
            if (depth==0 || !Installed || !Settings.AccelerateItemCreation || !Settings.IndexItemAttributes) return true;
            Attempts++;
            if (__0==null || __1==null || (uint)__2>(uint)StringComparison.OrdinalIgnoreCase || !gate.Allow())
            {
                Fallbacks++;
                return true;
            }
            // Read the live attribute chain in document order. XName.ToString
            // includes the namespace. Duplicate case-insensitive names and
            // writes by preceding callbacks must be visible immediately.
            for (var attribute=__0.FirstAttribute;attribute!=null;attribute=attribute.NextAttribute)
            {
                if (!attribute.Name.ToString().Equals(__1,__2)) continue;
                __result=attribute;
                Matches++;
                Hits++;
                return false;
            }
            __result=null;
            Hits++;
            return false;
        }

        internal static void Reset()
        {
            Installed=false;
            depth=0;
            Attempts=Hits=Matches=Fallbacks=0;
        }
    }
}
