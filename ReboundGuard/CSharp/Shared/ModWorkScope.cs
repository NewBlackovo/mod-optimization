using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ReboundGuard
{
    // One owner for the mod's background work (idea taken from ProjectEP's WorkScope): every
    // task is started with the scope's cancellation token and tracked, and Dispose cancels
    // and waits (bounded) so nothing of ours runs after the plugin is unloaded. Synchronous
    // Parallel.For calls inside a simulation step are NOT routed here: cancelling them would
    // throw into the game loop.
    internal static class ModWorkScope
    {
        private static CancellationTokenSource stop = new CancellationTokenSource();
        private static readonly HashSet<Task> Running = new HashSet<Task>();
        private static readonly object Gate = new object();

        internal static CancellationToken Token => stop.Token;

        internal static Task<T> Run<T>(Func<CancellationToken, T> work)
        {
            CancellationToken token = stop.Token;
            Task<T> task = Task.Run(() => work(token), token);
            lock (Gate) Running.Add(task);
            task.ContinueWith(done => { lock (Gate) Running.Remove(done); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return task;
        }

        internal static void Shutdown(int timeoutMilliseconds = 1000)
        {
            Task[] pending;
            lock (Gate) pending = new List<Task>(Running).ToArray();
            try { stop.Cancel(); } catch (ObjectDisposedException) { }
            try { Task.WaitAll(pending, timeoutMilliseconds); }
            catch (AggregateException) { /* cancelled or faulted work is expected here */ }
            lock (Gate) Running.Clear();
            stop.Dispose();
            stop = new CancellationTokenSource(); // a later Initialize starts a fresh scope
        }
    }
}
