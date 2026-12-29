using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;

// Lab-only. Attribute each byte to the innermost observed scope on the tick thread.
internal static class AllocationSamples
{
    private static readonly Dictionary<MethodBase,int> Slots = new();
    private static string[] Names = { "character", "animation", "status", "map", "ragdoll", "physics" };
    private static long[,] bytes;
    private static int[,] calls;
    private static int owner, index, active = -1;
    private static long last;
    private static bool crew;

    internal static void Bind(int ticks, int warmup, bool ablate)
    {
        if (Environment.GetEnvironmentVariable("RA_ALLOCATIONS") != "1") return;
        if (!File.Exists(".ra-isolated-lab") || ticks <= 0 || warmup < 32 || ablate ||
            Environment.GetEnvironmentVariable("RA_READER_PAIRS") != null ||
            Environment.GetEnvironmentVariable("RA_TAG_PAIRS") != null)
            throw new InvalidOperationException("Allocation probe needs a separate isolated fixed run");
        crew = Environment.GetEnvironmentVariable("RA_ALLOC_CREW") == "1";
        if (crew)
            Names = new[] { "actor", "health", "human", "enemy", "targets", "execute" };
        bytes = new long[ticks, Names.Length];
        calls = new int[ticks, Names.Length];
        var patcher = new Harmony("local.ra.allocations");
        var game = Assembly.GetEntryAssembly();
        void Add(MethodInfo method)
        {
            Slots.Add(method, Slots.Count);
            patcher.Patch(method, prefix: new HarmonyMethod(typeof(AllocationSamples), nameof(Enter)),
                postfix: new HarmonyMethod(typeof(AllocationSamples), nameof(Exit)));
        }
        void Game(string type, string method = "UpdateAll") =>
            Add(AccessTools.DeclaredMethod(game.GetType("Barotrauma." + type, true), method));
        if (crew)
        {
            Game("Character", "Update");
            Game("CharacterHealth", "Update");
            Game("HumanAIController", "Update");
            Game("EnemyAIController", "Update");
            Game("EnemyAIController", "UpdateTargets");
            Game("AIObjectiveManager", "DoCurrentObjective");
        }
        else
        {
            Game("Character");
            Game("Character", "UpdateAnimAll");
            Game("StatusEffect");
            Game("MapEntity");
            Game("Ragdoll");
            Add(AccessTools.Method(AccessTools.TypeByName("FarseerPhysics.Dynamics.World"), "Step", new[] { typeof(float) }));
        }
        owner = Environment.CurrentManagedThreadId;
        Console.WriteLine("RA_ALLOCATIONS exclusive=1" + (crew ? " crew=1" : ""));
    }

    private static void Switch(int next)
    {
        long now = GC.GetAllocatedBytesForCurrentThread();
        if (active >= 0) bytes[index, active] += now - last;
        last = now;
        active = next;
    }

    private static void Enter(MethodBase __originalMethod, out int __state)
    {
        __state = -1;
        if (Environment.CurrentManagedThreadId != owner) return;
        __state = active;
        int slot = Slots[__originalMethod];
        Switch(slot);
        calls[index, slot]++;
    }

    private static void Exit(int __state)
    {
        if (Environment.CurrentManagedThreadId == owner) Switch(__state);
    }

    internal static void Mark(int count)
    {
        if (bytes == null) return;
        if (Environment.CurrentManagedThreadId != owner || active != -1)
            throw new InvalidOperationException("Unbalanced allocation samples");
        if (count == bytes.GetLength(0)) { owner = 0; return; }
        index = count;
        // Warmup revisits row zero.
        if (count == 0)
            for (int i = 0; i < Names.Length; i++) { bytes[0,i] = 0; calls[0,i] = 0; }
    }

    internal static void Save(string path)
    {
        if (bytes == null) return;
        using var output = new StreamWriter(path + (crew ? ".crew" : ".alloc"));
        output.WriteLine("tick," + string.Join(",", Names) + "," + string.Join("_calls,", Names) + "_calls");
        for (int t = 0; t < bytes.GetLength(0); t++)
        {
            output.Write(t+1);
            for (int i = 0; i < Names.Length; i++) output.Write("," + bytes[t,i]);
            for (int i = 0; i < Names.Length; i++) output.Write("," + calls[t,i]);
            output.WriteLine();
        }
    }
}
