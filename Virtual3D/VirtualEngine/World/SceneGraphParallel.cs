using System;
using System.Buffers;
using System.Collections.Generic;
using Virtual3D.Core;

namespace Virtual3D.World
{
    /// <summary>
    /// Scene-graph sibling fan-out via <see cref="EngineJobSystem"/>.
    /// Nested calls stay serial (Unity-style: one hierarchy stays on one worker).
    /// </summary>
    internal static class SceneGraphParallel
    {
        public const int MinCount = 4;

        public static bool IsNested => CpuParallel.IsNested;

        public static void For(int count, Action<int> body)
        {
            if (count <= 0)
                return;

            if (!EngineSettings.GraphJobsEnabled || IsNested || count < MinCount)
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
                EngineJobSystem.ParallelFor(n, i =>
                {
                    GameObject child = snap[i];
                    if (child != null)
                        body(child);
                }, MinCount);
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

            if (!EngineSettings.GraphJobsEnabled || IsNested)
            {
                int serialCount = 0;
                for (int i = 0; i < n; i++)
                {
                    if (children[i] is GraphNode gn)
                    {
                        body(gn);
                        serialCount++;
                    }
                }
                return serialCount;
            }

            int gnCount = 0;
            for (int i = 0; i < n; i++)
            {
                if (children[i] is GraphNode)
                    gnCount++;
            }
            if (gnCount == 0)
                return 0;

            if (gnCount < MinCount)
            {
                for (int i = 0; i < n; i++)
                {
                    if (children[i] is GraphNode gn)
                        body(gn);
                }
                return gnCount;
            }

            GraphNode[] snap = ArrayPool<GraphNode>.Shared.Rent(gnCount);
            int w = 0;
            for (int i = 0; i < n; i++)
            {
                if (children[i] is GraphNode gn)
                    snap[w++] = gn;
            }

            try
            {
                EngineJobSystem.ParallelFor(gnCount, i => body(snap[i]), MinCount);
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
