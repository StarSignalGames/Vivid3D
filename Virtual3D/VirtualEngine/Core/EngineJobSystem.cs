using System;
using System.Collections.Concurrent;
using System.Threading;

namespace Virtual3D.Core
{
    /// <summary>
    /// Persistent worker pool for Play update + render prep. Prefer this over ad-hoc
    /// <c>Task.Run</c> / nested TPL <c>Parallel</c> so work shares one pool and nested
    /// fan-out stays serial (no oversubscription / deadlock on wait).
    /// </summary>
    public static class EngineJobSystem
    {
        public const int MinParallelCount = 8;

        private static readonly object InitLock = new();
        private static Thread[]? _workers;
        private static BlockingCollection<Action>? _queue;
        private static int _workerCount;
        private static volatile bool _running;

        [ThreadStatic]
        private static int t_depth;

        public static bool IsWorkerThread => t_depth > 0;
        public static int WorkerCount => EnsureStarted();

        private static int EnsureStarted()
        {
            if (_running && _workers != null)
                return _workerCount;

            lock (InitLock)
            {
                if (_running && _workers != null)
                    return _workerCount;

                _workerCount = Math.Max(1, Environment.ProcessorCount - 1);
                _queue = new BlockingCollection<Action>(new ConcurrentQueue<Action>());
                _workers = new Thread[_workerCount];
                _running = true;
                for (int i = 0; i < _workerCount; i++)
                {
                    int idx = i;
                    var t = new Thread(WorkerLoop)
                    {
                        IsBackground = true,
                        Name = $"V3D-Job-{idx}",
                        Priority = ThreadPriority.Normal
                    };
                    _workers[i] = t;
                    t.Start();
                }

                return _workerCount;
            }
        }

        private static void WorkerLoop()
        {
            var q = _queue;
            if (q == null)
                return;

            foreach (Action job in q.GetConsumingEnumerable())
            {
                t_depth++;
                try
                {
                    job();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[EngineJobSystem] {ex.GetType().Name}: {ex.Message}");
                }
                finally
                {
                    t_depth--;
                }
            }
        }

        public static void Shutdown()
        {
            lock (InitLock)
            {
                if (!_running)
                    return;
                _running = false;
                try { _queue?.CompleteAdding(); } catch { /* ignore */ }
                if (_workers != null)
                {
                    for (int i = 0; i < _workers.Length; i++)
                    {
                        try { _workers[i].Join(500); } catch { /* ignore */ }
                    }
                }
                _workers = null;
                try { _queue?.Dispose(); } catch { /* ignore */ }
                _queue = null;
            }
        }

        /// <summary>Run <paramref name="work"/> on a worker; returns a handle to wait on.</summary>
        public static JobHandle Run(Action work)
        {
            EnsureStarted();
            var handle = new JobHandle();
            _queue!.Add(() =>
            {
                try { work(); }
                catch (Exception ex) { handle.SetFault(ex); }
                finally { handle.Signal(); }
            });
            return handle;
        }

        /// <summary>
        /// Split <c>[0, count)</c> across the calling thread + workers.
        /// Nested calls (already on a worker) run serially to avoid deadlock.
        /// </summary>
        public static void ParallelFor(int count, Action<int> body, int minCount = MinParallelCount)
        {
            if (count <= 0)
                return;

            if (count < minCount || t_depth > 0 || !TryEnsureStarted())
            {
                for (int i = 0; i < count; i++)
                    body(i);
                return;
            }

            // Caller participates as one lane so we do not idle the main thread.
            int lanes = Math.Min(_workerCount + 1, count);
            int batch = (count + lanes - 1) / lanes;
            int pending = lanes - 1;
            using var done = new ManualResetEventSlim(pending == 0);
            Exception? fault = null;

            for (int w = 1; w < lanes; w++)
            {
                int start = w * batch;
                int end = Math.Min(count, start + batch);
                if (start >= end)
                {
                    if (Interlocked.Decrement(ref pending) == 0)
                        done.Set();
                    continue;
                }

                _queue!.Add(() =>
                {
                    try
                    {
                        for (int i = start; i < end; i++)
                            body(i);
                    }
                    catch (Exception ex)
                    {
                        Interlocked.CompareExchange(ref fault, ex, null);
                    }
                    finally
                    {
                        if (Interlocked.Decrement(ref pending) == 0)
                            done.Set();
                    }
                });
            }

            int localEnd = Math.Min(count, batch);
            try
            {
                for (int i = 0; i < localEnd; i++)
                    body(i);
            }
            catch (Exception ex)
            {
                Interlocked.CompareExchange(ref fault, ex, null);
            }

            if (pending > 0)
                done.Wait();

            if (fault != null)
                throw fault;
        }

        private static bool TryEnsureStarted()
        {
            try
            {
                EnsureStarted();
                return _queue != null && !_queue.IsAddingCompleted;
            }
            catch
            {
                return false;
            }
        }

        public sealed class JobHandle
        {
            private readonly ManualResetEventSlim _evt = new(false);
            private int _disposed;
            private Exception? _fault;

            internal void Signal() => _evt.Set();
            internal void SetFault(Exception ex) => Interlocked.CompareExchange(ref _fault, ex, null);

            public void Complete()
            {
                _evt.Wait();
                Exception? fault = _fault;
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                    _evt.Dispose();
                if (fault != null)
                    throw fault;
            }

            public bool IsCompleted => _evt.IsSet;
        }
    }
}
