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
            GameObject[]? previousSnap = _childSnap;
            Action<GameObject>? previousBody = _childBody;
            _childSnap = snap;
            _childBody = body;
            try
            {
                EngineJobSystem.ParallelFor(n, _childAt, MinCount);
            }
            finally
            {
                _childSnap = previousSnap;
                _childBody = previousBody;
                Array.Clear(snap, 0, n);
                ArrayPool<GameObject>.Shared.Return(snap);
            }
        }

        private static GameObject[]? _childSnap;
        private static Action<GameObject>? _childBody;
        private static readonly Action<int> _childAt = ChildAt;

        private static void ChildAt(int i)
        {
            GameObject child = _childSnap![i];
            if (child != null)
                _childBody!(child);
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

            GraphNode[]? previousSnap = _graphSnap;
            Action<GraphNode>? previousBody = _graphBody;
            _graphSnap = snap;
            _graphBody = body;
            try
            {
                EngineJobSystem.ParallelFor(gnCount, _graphAt, MinCount);
            }
            finally
            {
                _graphSnap = previousSnap;
                _graphBody = previousBody;
                Array.Clear(snap, 0, gnCount);
                ArrayPool<GraphNode>.Shared.Return(snap);
            }

            return gnCount;
        }

        private static GraphNode[]? _graphSnap;
        private static Action<GraphNode>? _graphBody;
        private static readonly Action<int> _graphAt = GraphAt;

        private static void GraphAt(int i) => _graphBody!(_graphSnap![i]);
    }
}
