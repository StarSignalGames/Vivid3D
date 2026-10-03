using System;

namespace Virtual3D.Core
{
    /// <summary>
    /// Thin fan-out API backed by <see cref="EngineJobSystem"/> (persistent workers).
    /// Nested calls stay serial so the pool is not oversubscribed.
    /// </summary>
    public static class CpuParallel
    {
        public const int MinCount = EngineJobSystem.MinParallelCount;

        public static bool IsNested => EngineJobSystem.IsWorkerThread;

        /// <summary>Fan-out when Multi-Threaded Render is on.</summary>
        public static void For(int count, Action<int> body)
            => ForIf(EngineSettings.RenderJobsEnabled, count, body);

        /// <summary>Fan-out when either graph or render MT is on (shared bake / bone prep).</summary>
        public static void ForGraphOrRender(int count, Action<int> body)
            => ForIf(EngineSettings.GraphJobsEnabled || EngineSettings.RenderJobsEnabled, count, body);

        /// <summary>Fan-out when <paramref name="enabled"/>; otherwise serial.</summary>
        public static void ForIf(bool enabled, int count, Action<int> body, int minCount = MinCount)
        {
            if (count <= 0)
                return;

            if (!enabled || IsNested)
            {
                for (int i = 0; i < count; i++)
                    body(i);
                return;
            }

            EngineJobSystem.ParallelFor(count, body, minCount);
        }
    }
}

