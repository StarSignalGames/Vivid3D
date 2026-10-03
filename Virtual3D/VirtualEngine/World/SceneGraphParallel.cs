using System;
using System.Buffers;
using System.Collections.Generic;
using Virtual3D.Core;

namespace Virtual3D.World
{
    /// <summary>
    /// Scene-graph sibling fan-out via <see cref="EngineJobSystem"/> / <see cref="CpuParallel"/>.
    /// Nested calls stay serial.
    /// </summary>
    internal static class SceneGraphParallel
    {
        public const int MinCount = 4;

        public static bool IsNested => CpuParallel.IsNested;

        public static void For(int count, Action<int> body)
        {
            if (!EngineSettings.GraphJobsEnabled)
            {
                for (int i = 0; i < count; i++)
                    body(i);
                return;
            }

            EngineJobSystem.ParallelFor(count, body, MinCount);
        }

        public static void ForChildren(List<GameObject> children, Action<GameObject> body)
        {
            int n = children.Count;
            if (n <= 0)
                return;

            if (!EngineSettings.GraphJobsEnabled || n < MinCount || IsNested)
            {
                for (int i = 0; i < n; i++)
                {
                    GameObject child = children[i];
                    if (child != null)
                        body(child);
                }
                return;
            }

            GameObject[] snap = ArrayPool<GameObject>.Shared.Rent(n);
            for (int i = 0; i < n; i++)
                snap[i] = children[i];
            try
            {
                For(n, i =>
                {
                    GameObject child = snap[i];
                    if (child != null)
                        body(child);
                });
            }
            finally
            {
                Array.Clear(snap, 0, n);
                ArrayPool<GameObject>.Shared.Return(snap);
            }
        }

        public static int ForGraphChildren(List<GameObject> children, Action<GraphNode> body)
        {
            int n = children.Count;
            if (n <= 0)
                return 0;

            int gnCount = 0;
            for (int i = 0; i < n; i++)
            {
                if (children[i] is GraphNode)
                    gnCount++;
            }
            if (gnCount == 0)
                return 0;

            GraphNode[] snap = ArrayPool<GraphNode>.Shared.Rent(gnCount);
            int w = 0;
            for (int i = 0; i < n; i++)
            {
                if (children[i] is GraphNode gn)
                    snap[w++] = gn;
            }

            try
            {
                For(gnCount, i => body(snap[i]));
            }
            finally
            {
                Array.Clear(snap, 0, gnCount);
                ArrayPool<GraphNode>.Shared.Return(snap);
            }

            return gnCount;
        }
    }
}
