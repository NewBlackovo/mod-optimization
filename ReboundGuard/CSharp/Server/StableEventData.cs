using System;
using System.Collections.Generic;
using System.Reflection;
using Barotrauma.Networking;
using Barotrauma;

namespace ReboundGuard
{
    // Only game-owned, single readonly Int32 structs with default ValueType equality.
    // This table is immutable for the lifetime of the plugin. Never hash arbitrary IData.
    internal static class StableEventData
    {
        // Keep the first few entries linear. Lookups always check both stores.
        internal const int LinearLimit = 16;
        private static readonly HashSet<Type> known = Build();
        private static HashSet<Type> Build()
        {
            var result = new HashSet<Type>();
            if (!Settings.LabValueBuckets) return result;
            foreach (string name in new [] { "Hull+BackgroundSectionsEventData",
                "Items.Components.ButtonTerminal+EventData", "Items.Components.Wire+ServerEventData" })
            {
                var type = typeof(NetEntityEvent).Assembly.GetType("Barotrauma." + name);
                if (type == null || !type.IsValueType || type.IsEnum) continue;
                var fields = type.GetFields(BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public);
                if (fields.Length == 1 && fields[0].IsInitOnly && fields[0].FieldType == typeof(int) &&
                    type.GetMethod("Equals",new[]{typeof(object)})?.DeclaringType == typeof(ValueType) &&
                    type.GetMethod("GetHashCode",Type.EmptyTypes)?.DeclaringType == typeof(ValueType))
                    result.Add(type);
            }
            return result;
        }
        private sealed class Keys : IEqualityComparer<object>
        {
            public new bool Equals(object a, object b) => object.Equals(a,b);
            // Component identity participates in equality but is not used as a hash.
            // Default struct hashing may use only the component, collapsing every offset.
            public int GetHashCode(object key) => key is Item.ComponentStateEventData ev
                ? ev.ComponentData.GetHashCode() : key.GetHashCode();
        }
        internal static readonly IEqualityComparer<object> Comparer = new Keys();
        internal static bool Eligible(object data)
        {
            if (known.Count == 0) return false;
            if (data is Item.ComponentStateEventData ev) data = ev.ComponentData;
            return data != null && known.Contains(data.GetType());
        }
        internal static int Types => known.Count;
    }
}
