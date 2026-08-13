using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Draw;

namespace Virtual3D.World
{
    public struct PathResult
    {
        public List<Vector3> Path;
        public float Cost;
    }

    public class NavMesh
    {
        public List<Vector3> Vertices { get; set; } = new List<Vector3>();
        public List<uint> Indices { get; set; } = new List<uint>();
        private Dictionary<int, List<int>> _adjacency = new Dictionary<int, List<int>>();

        private float _gridCellSize = 4.0f;
        private Dictionary<(int x, int z), List<int>> _triGrid = new Dictionary<(int x, int z), List<int>>();
        private Dictionary<(int x, int z), List<int>> _vertGrid = new Dictionary<(int x, int z), List<int>>();

        private bool[,] _walkability = new bool[0, 0];
        private Vector2 _mapMin;
        private Vector2 _mapMax;
        private float _mapCellSize;

        public void BuildAdjacency()
        {
            _adjacency.Clear();
            for (int i = 0; i < Indices.Count; i += 3)
            {
                int i0 = (int)Indices[i];
                int i1 = (int)Indices[i + 1];
                int i2 = (int)Indices[i + 2];

                AddAdjacencyEdge(i0, i1);
                AddAdjacencyEdge(i1, i2);
                AddAdjacencyEdge(i2, i0);
            }

            BuildSpatialGrid();
        }

        public void BuildSpatialGrid()
        {
            _triGrid.Clear();
            _vertGrid.Clear();

            for (int i = 0; i < Vertices.Count; i++)
            {
                var cell = GetCell(Vertices[i]);
                if (!_vertGrid.ContainsKey(cell))
                    _vertGrid[cell] = new List<int>();
                _vertGrid[cell].Add(i);
            }

            for (int i = 0; i < Indices.Count; i += 3)
            {
                Vector3 v0 = Vertices[(int)Indices[i]];
                Vector3 v1 = Vertices[(int)Indices[i + 1]];
                Vector3 v2 = Vertices[(int)Indices[i + 2]];

                float minX = Math.Min(v0.X, Math.Min(v1.X, v2.X));
                float maxX = Math.Max(v0.X, Math.Max(v1.X, v2.X));
                float minZ = Math.Min(v0.Z, Math.Min(v1.Z, v2.Z));
                float maxZ = Math.Max(v0.Z, Math.Max(v1.Z, v2.Z));

                int minCx = (int)Math.Floor(minX / _gridCellSize);
                int maxCx = (int)Math.Floor(maxX / _gridCellSize);
                int minCz = (int)Math.Floor(minZ / _gridCellSize);
                int maxCz = (int)Math.Floor(maxZ / _gridCellSize);

                for (int cx = minCx; cx <= maxCx; cx++)
                {
                    for (int cz = minCz; cz <= maxCz; cz++)
                    {
                        var cell = (cx, cz);
                        if (!_triGrid.ContainsKey(cell))
                            _triGrid[cell] = new List<int>();
                        _triGrid[cell].Add(i);
                    }
                }
            }
        }

        private (int x, int z) GetCell(Vector3 pos) =>
            ((int)Math.Floor(pos.X / _gridCellSize), (int)Math.Floor(pos.Z / _gridCellSize));

        private void AddAdjacencyEdge(int a, int b)
        {
            if (!_adjacency.ContainsKey(a))
                _adjacency[a] = new List<int>();
            if (!_adjacency.ContainsKey(b))
                _adjacency[b] = new List<int>();
            if (!_adjacency[a].Contains(b))
                _adjacency[a].Add(b);
            if (!_adjacency[b].Contains(a))
                _adjacency[b].Add(a);
        }

        public int FindClosestVertex(Vector3 pos)
        {
            int best = -1;
            float bestDist = float.MaxValue;

            var (cx, cz) = GetCell(pos);
            for (int x = cx - 1; x <= cx + 1; x++)
            {
                for (int z = cz - 1; z <= cz + 1; z++)
                {
                    if (!_vertGrid.TryGetValue((x, z), out var verts))
                        continue;

                    foreach (int i in verts)
                    {
                        float d = (Vertices[i] - pos).LengthSquared;
                        if (d < bestDist)
                        {
                            bestDist = d;
                            best = i;
                        }
                    }
                }
            }

            if (best != -1)
                return best;

            for (int i = 0; i < Vertices.Count; i++)
            {
                float d = (Vertices[i] - pos).LengthSquared;
                if (d < bestDist)
                {
                    bestDist = d;
                    best = i;
                }
            }

            return best;
        }

        public PathResult FindPath(Vector3 start, Vector3 end, Func<Vector3, float>? influenceFunc = null)
        {
            if (Vertices.Count == 0)
                return new PathResult { Path = new List<Vector3>(), Cost = float.MaxValue };

            if (_adjacency.Count == 0)
                BuildAdjacency();

            int startNode = FindClosestVertex(start);
            int endNode = FindClosestVertex(end);
            if (startNode == -1 || endNode == -1)
                return new PathResult { Path = new List<Vector3>(), Cost = float.MaxValue };

            if (startNode == endNode)
            {
                return new PathResult
                {
                    Path = new List<Vector3> { Vertices[startNode], Vertices[endNode] },
                    Cost = 0f
                };
            }

            var openSet = new SortedSet<(float fScore, int node)>(Comparer<(float fScore, int node)>.Create((a, b) =>
            {
                int cmp = a.fScore.CompareTo(b.fScore);
                return cmp != 0 ? cmp : a.node.CompareTo(b.node);
            }));
            var cameFrom = new Dictionary<int, int>();
            var gScore = new Dictionary<int, float>();

            gScore[startNode] = 0f;
            openSet.Add((Heuristic(startNode, endNode), startNode));

            while (openSet.Count > 0)
            {
                var min = openSet.Min;
                openSet.Remove(min);

                if (gScore.TryGetValue(min.node, out float bestG))
                {
                    float expectedF = bestG + Heuristic(min.node, endNode);
                    if (min.fScore > expectedF + 0.001f)
                        continue;
                }

                int current = min.node;
                if (current == endNode)
                {
                    var path = ReconstructPath(cameFrom, current);
                    return new PathResult { Path = path, Cost = gScore[current] };
                }
                if (!_adjacency.TryGetValue(current, out var neighbors))
                    continue;

                foreach (int neighbor in neighbors)
                {
                    float dist = (Vertices[current] - Vertices[neighbor]).Length;
                    float mod = CalculateInfluenceModifier(Vertices[neighbor], influenceFunc);
                    float tentativeG = gScore[current] + dist * mod;

                    if (gScore.TryGetValue(neighbor, out float oldG) && tentativeG >= oldG)
                        continue;

                    cameFrom[neighbor] = current;
                    gScore[neighbor] = tentativeG;
                    openSet.Add((tentativeG + Heuristic(neighbor, endNode), neighbor));
                }
            }

            return new PathResult { Path = new List<Vector3>(), Cost = float.MaxValue };
        }

        private float Heuristic(int fromNode, int toNode) =>
            (Vertices[fromNode] - Vertices[toNode]).Length;

        public List<Vector3> SmoothPath(List<Vector3> path, Func<Vector3, float>? influenceFunc = null) => path;

        private float CalculateInfluenceModifier(Vector3 pos, Func<Vector3, float>? influenceFunc)
        {
            if (influenceFunc == null)
                return 1.0f;

            float influence = influenceFunc(pos);
            return MathHelper.Clamp(1.0f - influence, 0.01f, 50.0f);
        }

        public void SetWalkabilityMap(bool[,] map, Vector2 min, Vector2 max, float cellSize)
        {
            _walkability = map;
            _mapMin = min;
            _mapMax = max;
            _mapCellSize = cellSize;
        }

        public bool IsOnNavMesh(Vector3 point)
        {
            var cell = GetCell(point);
            if (!_triGrid.TryGetValue(cell, out var triangles))
                return false;

            foreach (int i in triangles)
            {
                Vector3 v0 = Vertices[(int)Indices[i]];
                Vector3 v1 = Vertices[(int)Indices[i + 1]];
                Vector3 v2 = Vertices[(int)Indices[i + 2]];

                if (Math.Abs(point.Y - v0.Y) > 0.8f)
                    continue;

                if (IsPointInTriangle2D(
                        new Vector2(point.X, point.Z),
                        new Vector2(v0.X, v0.Z),
                        new Vector2(v1.X, v1.Z),
                        new Vector2(v2.X, v2.Z)))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsPointInTriangle2D(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float s = (a.X - c.X) * (p.Y - c.Y) - (a.Y - c.Y) * (p.X - c.X);
            float t = (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);

            if ((s < 0) != (t < 0) && s != 0 && t != 0)
                return false;

            float d = (c.X - b.X) * (p.Y - b.Y) - (c.Y - b.Y) * (p.X - b.X);
            return d == 0 || (d < 0) == (s + t <= 0);
        }

        private List<Vector3> ReconstructPath(Dictionary<int, int> cameFrom, int current)
        {
            var path = new List<Vector3> { Vertices[current] };
            while (cameFrom.ContainsKey(current))
            {
                current = cameFrom[current];
                path.Add(Vertices[current]);
            }

            path.Reverse();
            return path;
        }

        public Mesh? ToMesh()
        {
            if (Vertices.Count == 0 || Indices.Count == 0)
                return null;

            Vertex[] vData = new Vertex[Vertices.Count];
            for (int i = 0; i < Vertices.Count; i++)
            {
                vData[i] = new Vertex(
                    Vertices[i],
                    new Vector3(0, 1, 0),
                    new Vector2(0, 0),
                    new Vector3(1, 0, 0),
                    new Vector4(1, 1, 1, 1));
            }

            return new Mesh(vData, Indices.ToArray());
        }

        public Mesh? ToBoundaryMesh()
        {
            if (Vertices.Count == 0 || Indices.Count == 0)
                return null;

            var edgeCounts = new Dictionary<(uint, uint), int>();
            for (int i = 0; i < Indices.Count; i += 3)
            {
                CountBoundaryEdge(Indices[i], Indices[i + 1], edgeCounts);
                CountBoundaryEdge(Indices[i + 1], Indices[i + 2], edgeCounts);
                CountBoundaryEdge(Indices[i + 2], Indices[i], edgeCounts);
            }

            var boundaryIndices = new List<uint>();
            foreach (var kvp in edgeCounts)
            {
                if (kvp.Value == 1)
                {
                    boundaryIndices.Add(kvp.Key.Item1);
                    boundaryIndices.Add(kvp.Key.Item2);
                }
            }

            if (boundaryIndices.Count == 0)
                return null;

            Vertex[] vData = new Vertex[Vertices.Count];
            for (int i = 0; i < Vertices.Count; i++)
                vData[i] = new Vertex(Vertices[i], Vector3.UnitY, Vector2.Zero, Vector3.UnitX, Vector4.One);

            var mesh = new Mesh(vData, boundaryIndices.ToArray());
            mesh.PrimitiveType = OpenTK.Graphics.OpenGL4.PrimitiveType.Lines;
            return mesh;
        }

        private static void CountBoundaryEdge(uint a, uint b, Dictionary<(uint, uint), int> counts)
        {
            var edge = a < b ? (a, b) : (b, a);
            if (counts.ContainsKey(edge))
                counts[edge]++;
            else
                counts[edge] = 1;
        }

        public void Clear()
        {
            Vertices.Clear();
            Indices.Clear();
            _adjacency.Clear();
        }
    }

    public class NavMeshSettings
    {
        public float CellSize { get; set; } = 0.5f;
        public float AgentHeight { get; set; } = 2.0f;
        public float MaxSlope { get; set; } = 45.0f;
        public bool UseGPU { get; set; } = true;
        public float AgentRadius { get; set; } = 0.5f;
        public float OffsetY { get; set; } = 0.05f;
    }
}
