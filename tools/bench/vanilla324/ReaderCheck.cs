// Isolated startup check only. Never operate on the live EventService lock.
using System;
using System.IO;
using System.Reflection;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;

internal static class ReaderCheck
{
    private static Action<bool> select;
    private static Func<long> hits, fallback;
    private static (long Hits, long Fallback)[] marks;
    private static string order;

    internal static void Configure(int ticks, int warmup, bool ablation)
    {
        order = Environment.GetEnvironmentVariable("RA_READER_PAIRS");
        if (order == null) return;
        if (!File.Exists(".ra-isolated-lab") || ablation || TagPairs.Enabled ||
            Environment.GetEnvironmentVariable("RA_READER_CHECK") != "reader" ||
            (order != "ABBABAAB" && order != "BAABABBA") ||
            ticks <= 0 || ticks % 64 != 0 || warmup < 32)
            throw new InvalidOperationException("Invalid isolated reader crossover");
        marks = new (long, long)[ticks + 1];
    }

    private static void Bind(Type feature)
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        Func<long> Counter(string name) => Expression.Lambda<Func<long>>(
            Expression.Field(null, feature.GetField(name, flags))).Compile();
        hits = Counter("lockFast");
        fallback = Counter("lockContended");
        var setting = feature.Assembly.GetType("ReboundGuard.Settings", true).GetField("OptimizeLuaEvents");
        var enabled = Expression.Parameter(typeof(bool));
        select = Expression.Lambda<Action<bool>>(
            Expression.Assign(Expression.Field(null, setting), enabled), enabled).Compile();
        Console.WriteLine("RA_READER_PAIRS order=" + order);
    }

    internal static void Sample(int index, int remaining)
    {
        if (marks == null) return;
        marks[index] = (hits(), fallback());
        if (index == marks.Length - 1) return;
        int block = index == 0 && remaining > 0 ? remaining / 8 : index / 8;
        select(order[block % order.Length] == 'B');
    }

    internal static void Save(string path)
    {
        if (marks == null) return;
        select(true);
        using var output = new StreamWriter(path);
        output.WriteLine("tick,arm,hits,fallback");
        for (int i = 1; i < marks.Length; i++)
        {
            var arm = order[(i - 1) / 8 % order.Length];
            long fast = marks[i].Hits - marks[i - 1].Hits;
            long slow = marks[i].Fallback - marks[i - 1].Fallback;
            output.WriteLine($"{i},{arm},{fast},{slow}");
        }
    }

    internal static void Run(string mode)
    {
        if (!File.Exists(".ra-isolated-lab") || (mode != "native" && mode != "reader"))
            throw new InvalidOperationException("Expected an isolated native or reader run");
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        var mod = AppDomain.CurrentDomain.GetData("ReboundGuard.ActiveInstance").GetType().Assembly;
        var feature = mod.GetType("ReboundGuard.LuaEventFastPath", true);
        var readerOnly = (bool)feature.GetProperty("ReaderOnly", flags).GetValue(null);
        var installed = (bool)feature.GetField("installed", flags).GetValue(null);
        if (readerOnly != (mode == "reader") || installed != readerOnly)
            throw new InvalidOperationException("Unexpected LuaCs hook selection");

        if (marks != null) Bind(feature);
        var type = feature.GetMethod("BeforeAcquireReader", flags).GetParameters()[0].ParameterType;
        using var instance = (IDisposable)Activator.CreateInstance(type);
        var read = type.GetMethod("AcquireReaderLock")
            .CreateDelegate<Func<CancellationToken, Task<IDisposable>>>(instance);
        var write = type.GetMethod("AcquireWriterLock")
            .CreateDelegate<Func<CancellationToken, Task<IDisposable>>>(instance);
        IDisposable Wait(Task<IDisposable> task) => task.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        if (!read(cancelled.Token).IsCanceled) throw new Exception("Cancellation lost");
        var first = Wait(read(default));
        var second = Wait(read(default));
        var writer = write(default);
        first.Dispose();
        if (writer.IsCompleted) throw new Exception("Writer entered with a reader");
        second.Dispose();
        var exclusive = Wait(writer);
        var blocked = read(default);
        if (blocked.IsCompleted) throw new Exception("Reader entered during write");
        exclusive.Dispose();
        Wait(blocked).Dispose();

        for (int i = 0; i < 2000; i++) Wait(read(default)).Dispose();
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100000; i++) Wait(read(default)).Dispose();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Wait(write(default)).Dispose();
        Console.WriteLine($"RA_READER mode={mode} reads=100000 bytes={bytes} cancellation=ok exclusion=ok");
    }
}
