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

        public static void For(int count, Action<int> body)
        {
            if (!EngineSettings.RenderJobsEnabled)
            {
                for (int i = 0; i < count; i++)
                    body(i);
                return;
            }

            EngineJobSystem.ParallelFor(count, body, MinCount);
        }
    }
}

