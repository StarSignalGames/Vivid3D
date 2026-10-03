using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Virtual3D.Core
{
    /// <summary>
    /// Editor-only background job progress for the S3DEditor status bar.
    /// <para>
    /// Track long-running <b>editor</b> work (lightmapper, scene load, audit, content refresh).
    /// Do <b>not</b> register play/frame/render/graph jobs — those use
    /// <see cref="EngineJobSystem.Schedule"/> / <see cref="EngineJobSystem.ParallelFor"/> without
    /// progress tracking (too hot / too frequent).
    /// </para>
    /// Thread-safe; report from workers, read from UI.
    /// </summary>
    public static class EngineJobProgress
    {
        public readonly struct Entry
        {
            public int Id { get; init; }
            public string Name { get; init; }
            public string Status { get; init; }
            public float Progress { get; init; }
            public bool Active { get; init; }
            public bool Failed { get; init; }
        }

        private sealed class Slot
        {
            public string Name = "";
            public string Status = "";
            public float Progress;
            public bool Active;
            public bool Failed;
        }

        private static readonly object Gate = new();
        private static readonly Dictionary<int, Slot> Slots = new();
        private static int _nextId = 1;
        private static int _running;

        /// <summary>Job id for the editor work currently executing on this thread (0 = none).</summary>
        [ThreadStatic]
        private static int t_currentJobId;

        /// <summary>
        /// Progress UI is for the editor host only — never GamePlayer / standalone game.
        /// Play sessions in the editor still allow editor-tool jobs (e.g. lightmapper).
        /// </summary>
        public static bool TrackingEnabled =>
            ProjectInfo.Mode == EngineMode.Editor && !ProjectInfo.IsStandaloneGamePlayer;

        public static int RunningCount => Volatile.Read(ref _running);

        /// <summary>Average progress of <b>in-flight</b> editor jobs (0–1). Idle → 1.</summary>
        public static float GlobalProgress
        {
            get
            {
                lock (Gate)
                {
                    float sum = 0f;
                    int n = 0;
                    foreach (var s in Slots.Values)
                    {
                        if (!s.Active)
                            continue;
                        sum += Math.Clamp(s.Progress, 0f, 1f);
                        n++;
                    }
                    return n == 0 ? 1f : sum / n;
                }
            }
        }

        /// <summary>In-flight editor job id on this thread (0 if none). Capture for ParallelFor workers.</summary>
        public static int CurrentJobId => t_currentJobId;

        /// <summary>Report progress for the editor job running on this worker thread.</summary>
        public static void ReportCurrent(float progress, string? status = null)
        {
            int id = t_currentJobId;
            if (id != 0)
                Report(id, progress, status);
        }

        /// <summary>
        /// Begin an editor job. Returns 0 when tracking is disabled (game host) — Report/Finish no-op.
        /// </summary>
        public static int Start(string name, string? status = null)
        {
            if (!TrackingEnabled)
                return 0;

            int id = Interlocked.Increment(ref _nextId);
            lock (Gate)
            {
                Slots[id] = new Slot
                {
                    Name = name ?? "Job",
                    Status = status ?? "Starting…",
                    Progress = 0f,
                    Active = true
                };
                _running = CountActiveUnlocked();
            }
            return id;
        }

        public static void Report(int id, float progress, string? status = null)
        {
            if (id == 0)
                return;
            lock (Gate)
            {
                if (!Slots.TryGetValue(id, out var s) || !s.Active)
                    return;
                s.Progress = Math.Clamp(progress, 0f, 1f);
                if (status != null)
                    s.Status = status;
            }
        }

        public static void Finish(int id, bool failed = false, string? status = null)
        {
            if (id == 0)
                return;
            lock (Gate)
            {
                if (!Slots.TryGetValue(id, out var s))
                    return;
                s.Active = false;
                s.Failed = failed;
                s.Progress = failed ? s.Progress : 1f;
                if (status != null)
                    s.Status = status;
                else if (failed)
                    s.Status = "Failed";
                else
                    s.Status = "Done";
                _running = CountActiveUnlocked();

                // Drop finished entries after a short window of visibility — keep last few.
                PruneFinishedUnlocked(keep: 2);
            }
        }

        /// <summary>
        /// Schedule work on <see cref="EngineJobSystem"/> as a tracked editor job.
        /// Frame/play code must keep using untracked <see cref="EngineJobSystem.Schedule"/>.
        /// </summary>
        public static EngineJobSystem.JobHandle ScheduleEditor(string name, Action work, string? status = null)
            => ScheduleEditor(name, work, dependency: default, dependsOnSuccess: false, status);

        /// <summary>
        /// Tracked editor job that runs only if <paramref name="dependency"/> completed without fault.
        /// </summary>
        public static EngineJobSystem.JobHandle ScheduleEditorOnSuccess(
            string name, Action work, EngineJobSystem.JobHandle dependency, string? status = null)
            => ScheduleEditor(name, work, dependency, dependsOnSuccess: true, status);

        public static EngineJobSystem.JobHandle ScheduleEditor(
            string name,
            Action work,
            EngineJobSystem.JobHandle dependency,
            bool dependsOnSuccess,
            string? status = null)
        {
            // Start only when the job actually runs — dependents waiting on DependsOnSuccess
            // must not appear in the status bar or drag average progress to 0%.
            return EngineJobSystem.Schedule(() =>
            {
                int id = Start(name, status ?? "Running…");
                int prev = t_currentJobId;
                t_currentJobId = id;
                try
                {
                    Report(id, 0f, status ?? "Running…");
                    work();
                    Finish(id, failed: false, status: "Done");
                }
                catch (Exception ex)
                {
                    Finish(id, failed: true, status: ex.Message);
                    throw;
                }
                finally
                {
                    t_currentJobId = prev;
                }
            }, dependency, dependsOnSuccess);
        }

        /// <summary>
        /// Run editor background work on the thread pool with status-bar tracking.
        /// Prefer this over raw <c>Task.Run</c> for editor tools; never use for play/frame paths.
        /// </summary>
        public static Task RunEditorAsync(string name, Action work, string? status = null)
        {
            return Task.Run(() =>
            {
                int id = Start(name, status ?? "Running…");
                int prev = t_currentJobId;
                t_currentJobId = id;
                try
                {
                    Report(id, 0f, status ?? "Running…");
                    work();
                    Finish(id, failed: false, status: "Done");
                }
                catch (Exception ex)
                {
                    Finish(id, failed: true, status: ex.Message);
                    throw;
                }
                finally
                {
                    t_currentJobId = prev;
                }
            });
        }

        public static void CopyActive(List<Entry> into)
        {
            into.Clear();
            lock (Gate)
            {
                foreach (var kv in Slots)
                {
                    var s = kv.Value;
                    if (!s.Active)
                        continue;
                    into.Add(new Entry
                    {
                        Id = kv.Key,
                        Name = s.Name,
                        Status = s.Status,
                        Progress = s.Progress,
                        Active = true,
                        Failed = false
                    });
                }
            }
        }

        /// <summary>
        /// In-flight jobs first, then recently finished (kept briefly for the jobs window).
        /// </summary>
        public static void CopyListed(List<Entry> into)
        {
            into.Clear();
            lock (Gate)
            {
                foreach (var kv in Slots)
                {
                    var s = kv.Value;
                    if (!s.Active) continue;
                    into.Add(new Entry
                    {
                        Id = kv.Key,
                        Name = s.Name,
                        Status = s.Status,
                        Progress = s.Progress,
                        Active = true,
                        Failed = s.Failed
                    });
                }
                foreach (var kv in Slots)
                {
                    var s = kv.Value;
                    if (s.Active) continue;
                    into.Add(new Entry
                    {
                        Id = kv.Key,
                        Name = s.Name,
                        Status = s.Status,
                        Progress = s.Progress,
                        Active = false,
                        Failed = s.Failed
                    });
                }
            }
        }

        /// <summary>
        /// Compact line for the editor status bar — count + mini label per in-flight job
        /// (name + %). Jobs waiting on dependencies are not registered yet and never appear.
        /// </summary>
        public static string FormatStatusLine()
        {
            lock (Gate)
            {
                var parts = new List<string>(4);
                foreach (var s in Slots.Values)
                {
                    if (!s.Active)
                        continue;
                    string shortName = ShortJobName(s.Name);
                    int pct = (int)Math.Round(Math.Clamp(s.Progress, 0f, 1f) * 100.0);
                    parts.Add($"{shortName} {pct}%");
                }

                if (parts.Count == 0)
                    return "Editor Jobs: 0 · Idle";

                return $"Editor Jobs: {parts.Count} · " + string.Join(" · ", parts);
            }
        }

        private static string ShortJobName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "Job";
            // Prefer trailing token for "Lightmap Unwrap" → "Unwrap", keep short names as-is.
            int sp = name.LastIndexOf(' ');
            if (sp > 0 && name.Length - sp - 1 >= 3 && name.Length > 14)
                return name[(sp + 1)..];
            return name.Length > 18 ? name[..16] + "…" : name;
        }

        private static int CountActiveUnlocked()
        {
            int n = 0;
            foreach (var s in Slots.Values)
            {
                if (s.Active)
                    n++;
            }
            return n;
        }

        private static void PruneFinishedUnlocked(int keep)
        {
            var finished = new List<int>();
            foreach (var kv in Slots)
            {
                if (!kv.Value.Active)
                    finished.Add(kv.Key);
            }
            int remove = finished.Count - keep;
            for (int i = 0; i < remove; i++)
                Slots.Remove(finished[i]);
        }
    }
}
