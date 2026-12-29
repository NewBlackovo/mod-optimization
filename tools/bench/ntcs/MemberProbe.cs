using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;

// Lab only. Observe lookup attempts, never return values. Export only fixed labels.
internal static class MemberProbe
{
    static readonly string[] Names = ("other Prefab Identifier Name Value HasTag Tags Id ID Removed " +
        "WorldPosition Position Submarine CurrentHull ParentInventory OwnInventory Inventory Container " +
        "ItemList CharacterList IsDead IsHuman IsBot IsPlayer TeamID CharacterHealth Afflictions " +
        "GetAffliction GetComponent GetComponentString GetComponents GetItemAt GetItemsAt " +
        "FindItemByIdentifier AllItems AllItemsMod SlotCount Capacity IsEmpty Condition MaxCondition " +
        "ConditionPercentage IsFull X Y Length Count GetType ToString IsEquipped IsInInventory " +
        "IsContainedIn IsActive IsInteractable IsInWater HasIdentifier").Split(' ');
    static readonly Dictionary<string,int> Slots = new(StringComparer.Ordinal);
    struct Counter { public int Calls, SameReceiver, Adjacent; }
    static readonly Counter[] Current = new Counter[Names.Length], Winner = new Counter[Names.Length];
    static int thread, priorSlot, selected;
    static long peak;
    static bool enabled, inside;
    static object prior;
    static Type item;
    static FieldInfo inventory;
    static object[] nil;
    static Func<object,bool>[] isNil;
    static readonly HashSet<object> receivers = new(8192,ReferenceEqualityComparer.Instance);
    struct InventoryStats
    {
        public int Calls, Unique, Empty, Missing, Singleton, FreshNil, Other;
        public long Bytes;
    }
    static InventoryStats stats, winnerStats;

    internal static void Install(Harmony harmony, Assembly[] moon)
    {
        if (Environment.GetEnvironmentVariable("RA_NT_MEMBERS") != "1") return;
        for (int i=1; i<Names.Length; i++) Slots.Add(Names[i],i);
        thread = Environment.CurrentManagedThreadId;
        item = Assembly.GetEntryAssembly().GetType("Barotrauma.Item",true);
        inventory = AccessTools.Field(item,"ownInventory");
        if (inventory?.FieldType.FullName != "Barotrauma.ItemInventory")
            throw new InvalidOperationException("Unknown inventory field");
        nil = moon.Select(a => AccessTools.Property(a.GetType("MoonSharp.Interpreter.DynValue",true),"Nil")
            .GetValue(null) ?? throw new InvalidOperationException("No Nil sentinel")).ToArray();
        isNil = nil.Select(o => {
            var arg = System.Linq.Expressions.Expression.Parameter(typeof(object));
            var property = System.Linq.Expressions.Expression.Property(
                System.Linq.Expressions.Expression.Convert(arg,o.GetType()),"Type");
            var equals = System.Linq.Expressions.Expression.Equal(property,
                System.Linq.Expressions.Expression.Constant(Enum.Parse(property.Type,"Nil")));
            return System.Linq.Expressions.Expression.Lambda<Func<object,bool>>(equals,arg).Compile();
        }).ToArray();
        foreach (var assembly in moon)
        {
            var type = assembly.GetType("MoonSharp.Interpreter.Interop.BasicDescriptors.DispatchingUserDataDescriptor",true);
            var method = type.GetMethod("TryIndex",AccessTools.all,null,
                new[]{assembly.GetType("MoonSharp.Interpreter.Script",true),typeof(object),typeof(string)},null);
            if (method == null || method.IsStatic || method.ReturnType.FullName != "MoonSharp.Interpreter.DynValue")
                throw new InvalidOperationException("Unknown member lookup");
            harmony.Patch(method,prefix:new HarmonyMethod(typeof(MemberProbe),nameof(Observe)),
                postfix:new HarmonyMethod(typeof(MemberProbe),nameof(Compare)));
        }
        enabled = true;
        Console.WriteLine($"RA_NT_MEMBERS targets={moon.Length}");
    }

    internal static void Begin()
    {
        if (!enabled) return;
        Array.Clear(Current);
        stats = default;
        priorSlot = -1;
        inside = true;
    }

    static void Observe(object __1, string __2, out long __state)
    {
        __state = -1;
        if (Environment.CurrentManagedThreadId != thread || !inside) return;
        int slot = __2 != null && Slots.TryGetValue(__2,out int value) ? value : 0;
        ref Counter c = ref Current[slot];
        c.Calls++;
        if (__1 != null && ReferenceEquals(prior,__1))
        {
            c.SameReceiver++;
            if (slot != 0 && slot == priorSlot) c.Adjacent++;
        }
        prior = __1;
        priorSlot = slot;
        if (__2 != "OwnInventory" || __1?.GetType() != item) return;
        stats.Calls++;
        if (receivers.Add(__1)) stats.Unique++;
        // Raw field observation only. Do not run a getter twice or change the lookup.
        if (inventory.GetValue(__1) != null) return;
        stats.Empty++;
        __state = GC.GetAllocatedBytesForCurrentThread();
    }

    static void Compare(long __state, object __result)
    {
        if (__state < 0) return;
        stats.Bytes += GC.GetAllocatedBytesForCurrentThread() - __state;
        if (__result == null) { stats.Missing++; return; }
        for (int i=0; i<nil.Length; i++)
        {
            if (ReferenceEquals(nil[i],__result)) { stats.Singleton++; return; }
            if (__result.GetType() == nil[i].GetType() && isNil[i](__result)) { stats.FreshNil++; return; }
        }
        stats.Other++;
    }

    internal static void End(int slot, long bytes)
    {
        if (!enabled) return;
        inside = false;
        prior = null;
        if (receivers.Count > 0) receivers.Clear();
        if (bytes <= peak) return;
        winnerStats = stats;
        peak = bytes;
        selected = slot;
        Current.CopyTo(Winner,0);
    }

    internal static void Save(CallbackProbe.Row[] rows)
    {
        if (!enabled) return;
        if (peak == 0 || rows[selected].Largest != peak || Winner.Sum(c=>c.Calls)==0)
            throw new InvalidOperationException("No member attribution");
        var v = winnerStats;
        Console.WriteLine($"RA_NT_OWN calls={v.Calls} unique={v.Unique} empty={v.Empty} missing={v.Missing} singleton={v.Singleton} nonsingleton={v.FreshNil} other={v.Other} bytes={v.Bytes}");
        using var file = new StreamWriter(File.Open("members.csv",FileMode.CreateNew));
        file.WriteLine("tick,largest,member,calls,same_receiver,adjacent");
        for (int i=0; i<Winner.Length; i++)
        {
            Counter c = Winner[i];
            if (c.Calls > 0) file.WriteLine($"{selected+1},{peak},{Names[i]},{c.Calls},{c.SameReceiver},{c.Adjacent}");
        }
    }
}
