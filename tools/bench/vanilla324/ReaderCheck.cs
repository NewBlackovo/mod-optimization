// Isolated startup check only. Never operate on the live EventService lock.
using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

internal static class ReaderCheck
{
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
