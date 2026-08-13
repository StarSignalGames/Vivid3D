using System;
using System.Collections.Generic;
using OpenTK.Mathematics;

namespace Virtual3D.World
{
    /// <summary>
    /// Scene-level timers, cooldowns, and simple tweens. Ticked from
    /// <see cref="CurrentScene.Tick"/> / <see cref="GameGraph.Update"/>.
    /// </summary>
    public static class SceneScheduler
    {
        private sealed class DelayJob
        {
            public float Remaining;
            public Action? Action;
            public int Id;
            public bool Cancelled;
        }

        private sealed class TweenJob
        {
            public float Elapsed;
            public float Duration;
            public Action<float>? OnStep; // 0..1 eased
            public Action? OnComplete;
            public Func<float, float>? Ease;
            public int Id;
            public bool Cancelled;
        }

        private static readonly List<DelayJob> Delays = new();
        private static readonly List<TweenJob> Tweens = new();
        private static readonly Dictionary<string, float> Cooldowns = new(StringComparer.OrdinalIgnoreCase);
        private static int _nextId = 1;
        private static readonly object Gate = new();

        public static int InvokeAfter(float seconds, Action action)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));
            lock (Gate)
            {
                int id = _nextId++;
                Delays.Add(new DelayJob { Remaining = MathF.Max(0f, seconds), Action = action, Id = id });
                return id;
            }
        }

        public static int Tween(float durationSeconds, Action<float> onStep, Action? onComplete = null, Func<float, float>? ease = null)
        {
            if (onStep == null) throw new ArgumentNullException(nameof(onStep));
            lock (Gate)
            {
                int id = _nextId++;
                Tweens.Add(new TweenJob
                {
                    Duration = MathF.Max(1e-4f, durationSeconds),
                    OnStep = onStep,
                    OnComplete = onComplete,
                    Ease = ease,
                    Id = id
                });
                return id;
            }
        }

        public static bool Cancel(int jobId)
        {
            lock (Gate)
            {
                bool found = false;
                foreach (var d in Delays)
                {
                    if (d.Id == jobId) { d.Cancelled = true; found = true; }
                }
                foreach (var t in Tweens)
                {
                    if (t.Id == jobId) { t.Cancelled = true; found = true; }
                }
                return found;
            }
        }

        public static void CancelAll()
        {
            lock (Gate)
            {
                Delays.Clear();
                Tweens.Clear();
            }
        }

        public static void SetCooldown(string name, float seconds)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            lock (Gate)
                Cooldowns[name] = MathF.Max(0f, seconds);
        }

        public static bool IsOnCooldown(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            lock (Gate)
                return Cooldowns.TryGetValue(name, out float t) && t > 0f;
        }

        public static float GetCooldownRemaining(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return 0f;
            lock (Gate)
                return Cooldowns.TryGetValue(name, out float t) ? MathF.Max(0f, t) : 0f;
        }

        /// <summary>Returns true and starts the cooldown when it was ready.</summary>
        public static bool TryUseCooldown(string name, float seconds)
        {
            lock (Gate)
            {
                if (Cooldowns.TryGetValue(name, out float t) && t > 0f)
                    return false;
                Cooldowns[name] = MathF.Max(0f, seconds);
                return true;
            }
        }

        public static float EaseLinear(float t) => t;
        public static float EaseInQuad(float t) => t * t;
        public static float EaseOutQuad(float t) => 1f - (1f - t) * (1f - t);
        public static float EaseInOutQuad(float t) =>
            t < 0.5f ? 2f * t * t : 1f - MathF.Pow(-2f * t + 2f, 2f) / 2f;

        public static void Tick(float dt)
        {
            if (dt <= 0f) return;
            List<Action>? invoke = null;
            lock (Gate)
            {
                if (Cooldowns.Count > 0)
                {
                    var keys = new List<string>(Cooldowns.Keys);
                    foreach (var key in keys)
                    {
                        float next = Cooldowns[key] - dt;
                        if (next <= 0f) Cooldowns.Remove(key);
                        else Cooldowns[key] = next;
                    }
                }

                for (int i = Delays.Count - 1; i >= 0; i--)
                {
                    var job = Delays[i];
                    if (job.Cancelled)
                    {
                        Delays.RemoveAt(i);
                        continue;
                    }
                    job.Remaining -= dt;
                    if (job.Remaining > 0f) continue;
                    Delays.RemoveAt(i);
                    if (job.Action != null)
                    {
                        invoke ??= new List<Action>();
                        invoke.Add(job.Action);
                    }
                }

                for (int i = Tweens.Count - 1; i >= 0; i--)
                {
                    var job = Tweens[i];
                    if (job.Cancelled)
                    {
                        Tweens.RemoveAt(i);
                        continue;
                    }
                    job.Elapsed += dt;
                    float u = Math.Clamp(job.Elapsed / job.Duration, 0f, 1f);
                    float e = job.Ease?.Invoke(u) ?? u;
                    job.OnStep?.Invoke(e);
                    if (u < 1f) continue;
                    Tweens.RemoveAt(i);
                    if (job.OnComplete != null)
                    {
                        invoke ??= new List<Action>();
                        invoke.Add(job.OnComplete);
                    }
                }
            }

            if (invoke == null) return;
            foreach (var a in invoke)
            {
                try { a(); }
                catch (Exception ex) { Console.WriteLine($"[SceneScheduler] {ex.Message}"); }
            }
        }
    }
}
