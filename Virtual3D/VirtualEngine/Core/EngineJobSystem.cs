using System;
using System.Collections.Concurrent;
using System.Threading;

namespace Virtual3D.Core
{
    /// <summary>
    /// High-performance job scheduler for Virtual3D.
    /// <list type="bullet">
    /// <item>Per-worker Chase–Lev work-stealing deques (owner LIFO, thief FIFO)</item>
    /// <item>MPSC injector queue for main/external threads (never push onto worker bottoms)</item>
    /// <item>Atomic-counter <see cref="JobHandle"/>s with assist-wait (nested ParallelFor safe)</item>
    /// <item>Job dependencies / continuations</item>
    /// <item>ParallelFor with shared work-stealing index ranges (Unity-style)</item>
    /// </list>
    /// Design follows Unity 2022+ (local queues + steal, injector for non-workers),
    /// Chase–Lev deques (Molecular Musings / Chase &amp; Lev), and Naughty Dog-style
    /// counter handles. Managed C# omits fibers; assist-wait covers nested parallelism.
    /// </summary>
    public static class EngineJobSystem
    {
        public const int MinParallelCount = 8;
        public const int DefaultBatchSize = 64;

        private static readonly object InitLock = new();
        private static readonly ConcurrentQueue<Job> Injector = new();
        private static Worker[]? _workers;
        private static int _workerCount;
        private static volatile bool _running;
        private static int _wakeCursor;

        [ThreadStatic]
        private static Worker? t_worker;

        [ThreadStatic]
        private static int t_depth;

        public static bool IsWorkerThread => t_worker != null || t_depth > 0;
        public static int WorkerCount => EnsureStarted();
        public static int ThreadIndex => t_worker?.Index ?? -1;

        // -------------------------------------------------------------------------
        // Lifecycle
        // -------------------------------------------------------------------------

        private static int EnsureStarted()
        {
            if (_running && _workers != null)
                return _workerCount;

            lock (InitLock)
            {
                if (_running && _workers != null)
                    return _workerCount;

                _workerCount = Math.Max(1, Environment.ProcessorCount - 1);
                var workers = new Worker[_workerCount];
                for (int i = 0; i < _workerCount; i++)
                    workers[i] = new Worker(i);

                // Publish fully-populated array before any worker thread runs, otherwise
                // early starters steal into null slots (NullReferenceException in TryTakeJob).
                _workers = workers;
                _running = true;
                for (int i = 0; i < _workerCount; i++)
                    workers[i].Thread.Start();

                return _workerCount;
            }
        }

        public static void Shutdown()
        {
            lock (InitLock)
            {
                if (!_running)
                    return;
                _running = false;
                Worker[]? workers = _workers;
                if (workers != null)
                {
                    for (int i = 0; i < workers.Length; i++)
                        workers[i]?.Wake();
                    for (int i = 0; i < workers.Length; i++)
                    {
                        try { workers[i]?.Thread.Join(750); } catch { /* ignore */ }
                    }
                }
                _workers = null;
            }
        }

        // -------------------------------------------------------------------------
        // Public API
        // -------------------------------------------------------------------------

        /// <summary>
        /// Schedule a single job (untracked). Use for play/frame/render/graph work — never
        /// registers with <see cref="EngineJobProgress"/>. Editor tools that should appear
        /// in the status bar must use <see cref="EngineJobProgress.ScheduleEditor"/>.
        /// </summary>
        /// <param name="dependsOnSuccess">
        /// When true, <paramref name="work"/> runs only if <paramref name="dependency"/> completed
        /// without fault (Lightmap.DependsOnSuccess(Unwrap) style). On dependency failure the
        /// returned handle is marked faulted and work is skipped.
        /// </param>
        public static JobHandle Schedule(Action work, JobHandle dependency = default, bool dependsOnSuccess = false)
        {
            EnsureStarted();
            var group = new JobGroup(1);
            var job = Job.Rent(work, group);
            if (dependency.IsValid && !dependency.IsCompleted)
            {
                if (dependsOnSuccess)
                    dependency.Group!.AddSuccessContinuation(job);
                else
                    dependency.Group!.AddContinuation(job);
            }
            else if (dependsOnSuccess && dependency.IsValid && dependency.IsFaulted)
            {
                Exception f = dependency.Fault ?? new Exception("Dependency failed");
                job.Action = () => throw f;
                Enqueue(job);
            }
            else
                Enqueue(job);
            return new JobHandle(group);
        }

        /// <summary>
        /// Schedule <paramref name="work"/> only after <paramref name="dependency"/> succeeds.
        /// Alias for <c>Schedule(work, dependency, dependsOnSuccess: true)</c>.
        /// </summary>
        public static JobHandle DependsOnSuccess(JobHandle dependency, Action work)
            => Schedule(work, dependency, dependsOnSuccess: true);

        /// <summary>Legacy alias for <see cref="Schedule(Action, JobHandle, bool)"/>.</summary>
        public static JobHandle Run(Action work) => Schedule(work);

        /// <summary>Editor status-bar job — see <see cref="EngineJobProgress.ScheduleEditor"/>.</summary>
        public static JobHandle ScheduleEditor(string name, Action work, string? status = null)
            => EngineJobProgress.ScheduleEditor(name, work, status);

        /// <summary>Editor job that runs only if <paramref name="dependency"/> succeeded.</summary>
        public static JobHandle ScheduleEditorOnSuccess(string name, Action work, JobHandle dependency, string? status = null)
            => EngineJobProgress.ScheduleEditorOnSuccess(name, work, dependency, status);

        /// <summary>
        /// Parallel-for with work-stealing index ranges. <paramref name="batchSize"/> is the
        /// inner-loop grain (Unity-style). Nested Complete() assists instead of deadlocking.
        /// </summary>
        public static JobHandle ScheduleParallelFor(
            int length,
            Action<int> body,
            int batchSize = DefaultBatchSize,
            JobHandle dependency = default)
        {
            if (length <= 0)
                return default;

            EnsureStarted();
            if (batchSize < 1)
                batchSize = 1;

            int lanes = Math.Min(_workerCount + 1, Math.Max(1, (length + batchSize - 1) / batchSize));
            var group = new JobGroup(lanes);
            int next = 0;

            void Lane()
            {
                try
                {
                    while (true)
                    {
                        int start = Interlocked.Add(ref next, batchSize) - batchSize;
                        if ((uint)start >= (uint)length)
                            break;
                        int end = Math.Min(start + batchSize, length);
                        for (int i = start; i < end; i++)
                            body(i);
                    }
                }
                catch (Exception ex)
                {
                    group.SetFault(ex);
                }
                finally
                {
                    group.Signal();
                }
            }

            void FanOutLanes()
            {
                for (int i = 0; i < lanes; i++)
                    Enqueue(Job.Rent(Lane, ownedGroup: null));
            }

            if (dependency.IsValid && !dependency.IsCompleted)
                dependency.Group!.AddContinuation(Job.Rent(FanOutLanes, ownedGroup: null));
            else
                FanOutLanes();

            return new JobHandle(group);
        }

        /// <summary>
        /// Blocking parallel-for (schedule + assist-wait Complete). Tiny counts run inline.
        /// </summary>
        public static void ParallelFor(int count, Action<int> body, int minCount = MinParallelCount)
        {
            if (count <= 0)
                return;

            if (count < minCount || !TryEnsureStarted())
            {
                for (int i = 0; i < count; i++)
                    body(i);
                return;
            }

            int batch = Math.Max(1, count / ((_workerCount + 1) * 4));
            if (batch > DefaultBatchSize)
                batch = DefaultBatchSize;
            ScheduleParallelFor(count, body, batch).Complete();
        }

        /// <summary>Completes when every valid handle has completed.</summary>
        public static JobHandle CombineDependencies(params JobHandle[] handles)
        {
            if (handles == null || handles.Length == 0)
                return default;

            int n = 0;
            for (int i = 0; i < handles.Length; i++)
            {
                if (handles[i].IsValid && !handles[i].IsCompleted)
                    n++;
            }
            if (n == 0)
                return default;

            EnsureStarted();
            var group = new JobGroup(n);
            for (int i = 0; i < handles.Length; i++)
            {
                JobHandle h = handles[i];
                if (!h.IsValid || h.IsCompleted)
                    continue;
                JobGroup captured = group;
                h.Group!.AddContinuation(Job.Rent(() => captured.Signal(), ownedGroup: null));
            }
            return new JobHandle(group);
        }

        public static JobHandle CombineDependencies(JobHandle a, JobHandle b)
            => CombineDependencies(new[] { a, b });

        // -------------------------------------------------------------------------
        // Scheduling internals
        // -------------------------------------------------------------------------

        private static bool TryEnsureStarted()
        {
            try
            {
                EnsureStarted();
                return _running && _workers != null;
            }
            catch
            {
                return false;
            }
        }

        private static void Enqueue(Job job)
        {
            Worker? local = t_worker;
            if (local != null)
            {
                // Owner-only push onto local Chase–Lev bottom (Unity-style).
                local.Deque.PushBottom(job);
                WakeOne();
                return;
            }

            Worker[]? workers = _workers;
            if (!_running || workers == null || workers.Length == 0)
            {
                job.Execute();
                return;
            }

            // Main / external threads never touch worker bottoms (single-owner invariant).
            Injector.Enqueue(job);
            WakeOne();
            if (workers.Length > 1)
                WakeOne();
        }

        private static void WakeOne()
        {
            Worker[]? workers = _workers;
            if (workers == null || workers.Length == 0)
                return;
            int idx = (Interlocked.Increment(ref _wakeCursor) & 0x7FFFFFFF) % workers.Length;
            workers[idx].Wake();
        }

        /// <summary>Wake extra workers when inject still has backlog (peer signaling).</summary>
        private static void WakePeersIfBusy()
        {
            if (!Injector.IsEmpty)
                WakeOne();
        }

        internal static void AssistUntil(JobGroup group)
        {
            SpinWait spinner = default;
            while (!group.IsCompleted)
            {
                if (TryExecuteOne())
                {
                    spinner.Reset();
                    continue;
                }

                if (!spinner.NextSpinWillYield)
                {
                    spinner.SpinOnce();
                    continue;
                }

                group.WaitBriefly();
            }
        }

        private static bool TryExecuteOne()
        {
            Worker? self = t_worker;
            if (self != null && self.Deque.TryPopBottom(out Job? job) && job != null)
            {
                job.Execute();
                return true;
            }

            if (Injector.TryDequeue(out job) && job != null)
            {
                WakePeersIfBusy();
                job.Execute();
                return true;
            }

            Worker[]? workers = _workers;
            if (workers == null)
                return false;

            int start = self?.Index ?? 0;
            int n = workers.Length;
            for (int k = 0; k < n; k++)
            {
                int i = (start + k) % n;
                Worker? peer = workers[i];
                if (peer == null || (self != null && i == self.Index))
                    continue;
                if (peer.Deque.TrySteal(out Job? stolen) && stolen != null)
                {
                    stolen.Execute();
                    return true;
                }
            }

            return false;
        }

        // =========================================================================
        // JobHandle
        // =========================================================================

        public readonly struct JobHandle
        {
            internal readonly JobGroup? Group;

            internal JobHandle(JobGroup group) => Group = group;

            public bool IsValid => Group != null;
            public bool IsCompleted => Group == null || Group.IsCompleted;
            public bool IsFaulted => Group != null && Group.IsFaulted;
            public bool Succeeded => IsValid && IsCompleted && !IsFaulted;
            public Exception? Fault => Group?.Fault;

            public void Complete()
            {
                if (Group == null)
                    return;
                if (!Group.IsCompleted)
                {
                    t_depth++;
                    try { AssistUntil(Group); }
                    finally { t_depth--; }
                }
                Group.ThrowIfFaulted();
            }

            /// <summary>Schedule <paramref name="work"/> only if this handle succeeded.</summary>
            public JobHandle DependsOnSuccess(Action work)
                => EngineJobSystem.DependsOnSuccess(this, work);
        }

        // =========================================================================
        // JobGroup
        // =========================================================================

        internal sealed class JobGroup
        {
            private int _pending;
            private Exception? _fault;
            private ManualResetEventSlim? _event;
            private Job? _continuations;
            private Job? _successContinuations;

            public JobGroup(int pending) => _pending = pending;

            public bool IsCompleted => Volatile.Read(ref _pending) <= 0;
            public bool IsFaulted => Volatile.Read(ref _fault) != null;
            public Exception? Fault => Volatile.Read(ref _fault);

            public void Signal()
            {
                int left = Interlocked.Decrement(ref _pending);
                if (left > 0)
                    return;
                if (left < 0)
                    Volatile.Write(ref _pending, 0);

                Volatile.Read(ref _event)?.Set();

                Job? chain = Interlocked.Exchange(ref _continuations, null);
                while (chain != null)
                {
                    Job next = chain.Next!;
                    chain.Next = null;
                    Enqueue(chain);
                    chain = next;
                }

                Job? success = Interlocked.Exchange(ref _successContinuations, null);
                Exception? fault = Volatile.Read(ref _fault);
                while (success != null)
                {
                    Job next = success.Next!;
                    success.Next = null;
                    if (fault != null)
                    {
                        // Propagate failure: run a throw so OwnedGroup faults + Signals
                        // (editor wrappers can Finish(failed) in their catch).
                        Exception f = fault;
                        success.Action = () => throw f;
                    }
                    Enqueue(success);
                    success = next;
                }
            }

            public void SetFault(Exception ex)
                => Interlocked.CompareExchange(ref _fault, ex, null);

            public void AddContinuation(Job job)
                => AddToChain(ref _continuations, job, requireSuccess: false);

            public void AddSuccessContinuation(Job job)
                => AddToChain(ref _successContinuations, job, requireSuccess: true);

            private void AddToChain(ref Job? headField, Job job, bool requireSuccess)
            {
                if (IsCompleted)
                {
                    if (requireSuccess && IsFaulted)
                    {
                        Exception f = Fault ?? new Exception("Dependency failed");
                        job.Action = () => throw f;
                    }
                    Enqueue(job);
                    return;
                }

                while (true)
                {
                    Job? head = headField;
                    job.Next = head;
                    if (Interlocked.CompareExchange(ref headField, job, head) == head)
                        break;
                }

                if (IsCompleted)
                {
                    // Race: completed while linking — drain this chain now.
                    Job? chain = Interlocked.Exchange(ref headField, null);
                    Exception? fault = Volatile.Read(ref _fault);
                    while (chain != null)
                    {
                        Job next = chain.Next!;
                        chain.Next = null;
                        if (requireSuccess && fault != null)
                        {
                            Exception f = fault;
                            chain.Action = () => throw f;
                        }
                        Enqueue(chain);
                        chain = next;
                    }
                }
            }

            public void WaitBriefly()
            {
                if (IsCompleted)
                    return;
                ManualResetEventSlim evt = EnsureEvent();
                if (IsCompleted)
                    return;
                evt.Wait(1);
            }

            private ManualResetEventSlim EnsureEvent()
            {
                ManualResetEventSlim? evt = Volatile.Read(ref _event);
                if (evt != null)
                    return evt;
                var created = new ManualResetEventSlim(false);
                evt = Interlocked.CompareExchange(ref _event, created, null);
                if (evt != null)
                {
                    created.Dispose();
                    return evt;
                }
                if (IsCompleted)
                    created.Set();
                return created;
            }

            public void ThrowIfFaulted()
            {
                Exception? f = _fault;
                if (f != null)
                    throw f;
            }
        }

        // =========================================================================
        // Job
        // =========================================================================

        internal sealed class Job
        {
            private static Job? s_poolHead;

            public Action? Action;
            public JobGroup? OwnedGroup;
            public Job? Next;

            public static Job Rent(Action action, JobGroup? ownedGroup)
            {
                Job? j;
                while (true)
                {
                    j = Volatile.Read(ref s_poolHead);
                    if (j == null)
                    {
                        j = new Job();
                        break;
                    }
                    if (Interlocked.CompareExchange(ref s_poolHead, j.Next, j) == j)
                    {
                        j.Next = null;
                        break;
                    }
                }

                j.Action = action;
                j.OwnedGroup = ownedGroup;
                return j;
            }

            public void Execute()
            {
                t_depth++;
                JobGroup? owned = OwnedGroup;
                try
                {
                    Action?.Invoke();
                }
                catch (Exception ex)
                {
                    owned?.SetFault(ex);
                    if (owned == null)
                        Console.WriteLine($"[EngineJobSystem] {ex.GetType().Name}: {ex.Message}");
                }
                finally
                {
                    t_depth--;
                    Action = null;
                    OwnedGroup = null;
                    Next = null;
                    ReturnToPool(this);
                    owned?.Signal();
                }
            }

            internal static void ReturnToPool(Job job)
            {
                job.Action = null;
                job.OwnedGroup = null;
                while (true)
                {
                    Job? head = Volatile.Read(ref s_poolHead);
                    job.Next = head;
                    if (Interlocked.CompareExchange(ref s_poolHead, job, head) == head)
                        break;
                }
            }
        }

        // =========================================================================
        // Chase–Lev deque
        // =========================================================================

        internal sealed class WorkStealingDeque
        {
            private const int InitialLogSize = 8;
            private Job?[] _array;
            private volatile int _mask;
            private volatile int _top;
            private int _bottom;

            public WorkStealingDeque()
            {
                int size = 1 << InitialLogSize;
                _array = new Job?[size];
                _mask = size - 1;
            }

            public void PushBottom(Job job)
            {
                int b = _bottom;
                int t = Volatile.Read(ref _top);
                int mask = _mask;
                if (b - t >= mask)
                {
                    Grow();
                    b = _bottom;
                    mask = _mask;
                }

                _array[b & mask] = job;
                Volatile.Write(ref _bottom, b + 1);
            }

            public bool TryPopBottom(out Job? job)
            {
                int b = _bottom - 1;
                Volatile.Write(ref _bottom, b);
                int t = Volatile.Read(ref _top);

                if (t <= b)
                {
                    int mask = _mask;
                    job = _array[b & mask];
                    _array[b & mask] = null;
                    if (t == b)
                    {
                        if (Interlocked.CompareExchange(ref _top, t + 1, t) != t)
                        {
                            job = null;
                            Volatile.Write(ref _bottom, t + 1);
                            return false;
                        }
                        Volatile.Write(ref _bottom, t + 1);
                    }
                    return job != null;
                }

                Volatile.Write(ref _bottom, t);
                job = null;
                return false;
            }

            public bool TrySteal(out Job? job)
            {
                int t = Volatile.Read(ref _top);
                int b = Volatile.Read(ref _bottom);
                if (t >= b)
                {
                    job = null;
                    return false;
                }

                int mask = _mask;
                job = _array[t & mask];
                if (Interlocked.CompareExchange(ref _top, t + 1, t) != t)
                {
                    job = null;
                    return false;
                }
                return job != null;
            }

            private void Grow()
            {
                // Owner-only. Copy into a larger ring; publish mask after array.
                int oldMask = _mask;
                int newSize = (oldMask + 1) * 2;
                var newArr = new Job?[newSize];
                int newMask = newSize - 1;
                int t = _top;
                int b = _bottom;
                for (int i = t; i < b; i++)
                    newArr[i & newMask] = _array[i & oldMask];
                _array = newArr;
                Volatile.Write(ref _mask, newMask);
            }
        }

        // =========================================================================
        // Worker
        // =========================================================================

        private sealed class Worker
        {
            public readonly int Index;
            public readonly Thread Thread;
            public readonly WorkStealingDeque Deque = new();
            private readonly ManualResetEventSlim _wake = new(false);

            public Worker(int index)
            {
                Index = index;
                Thread = new Thread(Loop)
                {
                    IsBackground = true,
                    Name = $"V3D-Job-{index}",
                    Priority = ThreadPriority.Normal
                };
            }

            public void Wake() => _wake.Set();

            private void Loop()
            {
                t_worker = this;
                try
                {
                    SpinWait spinner = default;
                    while (_running)
                    {
                        if (TryTakeJob(out Job? job) && job != null)
                        {
                            spinner.Reset();
                            job.Execute();
                            continue;
                        }

                        if (!spinner.NextSpinWillYield)
                        {
                            spinner.SpinOnce();
                            continue;
                        }

                        _wake.Reset();
                        if (TryTakeJob(out job) && job != null)
                        {
                            spinner.Reset();
                            job.Execute();
                            continue;
                        }

                        _wake.Wait(50);
                    }
                }
                finally
                {
                    t_worker = null;
                }
            }

            private bool TryTakeJob(out Job? job)
            {
                if (Deque.TryPopBottom(out job) && job != null)
                    return true;

                // Prefer injector (main/external submissions) before remote steals.
                if (Injector.TryDequeue(out job) && job != null)
                {
                    WakePeersIfBusy();
                    return true;
                }

                Worker[]? workers = _workers;
                if (workers == null)
                {
                    job = null;
                    return false;
                }

                int n = workers.Length;
                int start = Index + 1;
                for (int k = 0; k < n - 1; k++)
                {
                    int i = (start + k) % n;
                    Worker? peer = workers[i];
                    if (peer == null)
                        continue;
                    if (peer.Deque.TrySteal(out job) && job != null)
                        return true;
                }

                job = null;
                return false;
            }
        }
    }
}
