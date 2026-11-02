using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;

namespace Virtual3D.World
{
    public struct PathResult
    {
        public List<Vector3> Path;
        public float Cost;
        /// <summary>
        /// True when A* reached the goal cell/vertex. False for empty paths and
        /// best-effort partial paths toward an unreachable target.
        /// </summary>
        public bool ReachedGoal;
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
        private float[,] _cellHeight = new float[0, 0];
        private Vector2 _mapMin;
        private Vector2 _mapMax;
        private float _mapCellSize;
        private int _mapW;
        private int _mapH;

        // Reused grid-A* scratch (single-threaded game queries).
        private int[]? _gCost;
        private int[]? _cameFrom;
        private byte[]? _closed;
        private int _searchStamp;
        private int[]? _visitStamp;
        private readonly List<int> _heap = new(256);
        /// <summary>Y used when resolving cell height / closest vert (agent deck for this query).</summary>
        private float _pathPreferredY;

        /// <summary>
        /// Max |ΔY| from the agent / query height when picking verts or stepping along a path.
        /// Rejects ceiling (or other decks) that share XZ with the walkable floor.
        /// </summary>
        public float MaxVerticalDelta { get; set; } = 1.75f;

        /// <summary>
        /// Max |ΔY| between adjacent walkable cells for A* / reachability flood.
        /// Keeps prop tops (cans) from joining the floor component when they sit within
        /// <see cref="MaxVerticalDelta"/> but are not a legal step.
        /// Synced from <see cref="NavMeshSettings.MaxClimb"/> on bake/load when available.
        /// </summary>
        public float MaxClimb { get; set; } = 0.35f;

        public bool HasWalkabilityMap => _walkability != null && _mapW > 0 && _mapH > 0;

        private bool WithinVerticalBand(float vertexY, float agentY)
            => MathF.Abs(vertexY - agentY) <= Math.Max(0.05f, MaxVerticalDelta);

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

        /// <summary>
        /// Nearest nav vert to <paramref name="pos"/> on the same deck (within
        /// <see cref="MaxVerticalDelta"/> of <paramref name="pos"/>.Y). Ceiling verts that
        /// share XZ are ignored — not merely down-weighted.
        /// </summary>
        public int FindClosestVertex(Vector3 pos)
            => FindClosestVertex(pos, MaxVerticalDelta);

        public int FindClosestVertex(Vector3 pos, float maxVerticalDelta)
        {
            float maxDy = Math.Max(0.05f, maxVerticalDelta);
            int best = -1;
            float bestDist = float.MaxValue;

            var (cx, cz) = GetCell(pos);
            // Expanding ring — avoid O(n) vertex scan on large bridges.
            for (int ring = 0; ring <= 48; ring++)
            {
                int x0 = cx - ring, x1 = cx + ring, z0 = cz - ring, z1 = cz + ring;
                for (int x = x0; x <= x1; x++)
                {
                    for (int z = z0; z <= z1; z++)
                    {
                        if (ring > 0 && x != x0 && x != x1 && z != z0 && z != z1)
                            continue;
                        if (!_vertGrid.TryGetValue((x, z), out var verts))
                            continue;
                        foreach (int i in verts)
                        {
                            Vector3 v = Vertices[i];
                            float dy = v.Y - pos.Y;
                            if (MathF.Abs(dy) > maxDy)
                                continue;

                            float dx = v.X - pos.X;
                            float dz = v.Z - pos.Z;
                            // Horizontal primary; small Y tie-break within the accepted band.
                            float d = dx * dx + dz * dz + dy * dy * 0.25f;
                            if (d < bestDist)
                            {
                                bestDist = d;
                                best = i;
                            }
                        }
                    }
                }
                if (best >= 0)
                    return best;
            }

            return best;
        }

        /// <summary>
        /// Instant path query: grid A* on the bake walkability bitmap (sub-ms typical).
        /// Rebuilds the bitmap from mesh geometry when missing (loaded .nav files).
        /// </summary>
        public PathResult FindPath(Vector3 start, Vector3 end, Func<Vector3, float>? influenceFunc = null)
        {
            if (Vertices.Count == 0)
                return EmptyPath();

            if (_adjacency.Count == 0)
                BuildAdjacency();

            EnsureWalkability();
            // Agent height for this query — every snap / cell Y resolves to this deck.
            _pathPreferredY = start.Y;

            if (HasWalkabilityMap)
            {
                var gridPath = FindPathOnWalkabilityGrid(start, end);
                if (gridPath.Path.Count > 0)
                    return gridPath;
            }

            // Fallback: limited vertex A* (should rarely run once walkability exists).
            return FindPathOnVertices(start, end, influenceFunc);
        }

        /// <summary>
        /// True when a complete path exists from <paramref name="start"/> to <paramref name="end"/>
        /// (same connected walkable component). Isolated islands are unreachable.
        /// </summary>
        public bool IsReachable(Vector3 start, Vector3 end)
            => FindPath(start, end).ReachedGoal;

        /// <summary>
        /// Random walkable point on the same connected component as <paramref name="from"/>,
        /// within horizontal distance [<paramref name="minDist"/>, <paramref name="maxDist"/>].
        /// Never returns isolated islands (e.g. nav speckles on prop tops).
        /// </summary>
        public bool TryRandomReachablePoint(
            Vector3 from,
            float minDist,
            float maxDist,
            out Vector3 point,
            float floorBand = 0.85f)
        {
            point = default;
            if (Vertices.Count == 0)
                return false;

            EnsureWalkability();
            _pathPreferredY = from.Y;

            // Floor under the agent — prefer walkability cell height on the agent's deck.
            // Closest-vertex with a wide vertical band often snaps onto nearby can tops.
            float climb = MathF.Max(0.05f, MaxClimb);
            float floorY = ResolveAgentFloorY(from, floorBand);

            float minSq = MathF.Max(0f, minDist) * MathF.Max(0f, minDist);
            float maxSq = MathF.Max(minDist, maxDist) * MathF.Max(minDist, maxDist);
            var rng = Random.Shared;

            // Deck band for collection = climb (not the wide floorBand) so can tops
            // inside MaxVerticalDelta never join the agent's connected component.
            float deckBand = MathF.Min(floorBand, climb);

            if (HasWalkabilityMap
                && TryCollectReachableCellsInRange(from, floorY, deckBand, minSq, maxSq, out var inRange)
                && inRange.Count > 0)
            {
                for (int attempt = 0; attempt < Math.Min(24, inRange.Count); attempt++)
                {
                    var (cx, cz) = inRange[rng.Next(inRange.Count)];
                    Vector3 candidate = CellToWorld(cx, cz);
                    if (IsReachable(from, candidate))
                    {
                        point = candidate;
                        return true;
                    }
                }
            }

            // Soften: any reachable same-floor cell beyond a short step (small rooms / tight aisles).
            float softMinSq = 1.5f * 1.5f;
            if (HasWalkabilityMap
                && TryCollectReachableCellsInRange(from, floorY, deckBand, softMinSq, float.MaxValue, out var anyFar)
                && anyFar.Count > 0)
            {
                for (int attempt = 0; attempt < Math.Min(24, anyFar.Count); attempt++)
                {
                    var (cx, cz) = anyFar[rng.Next(anyFar.Count)];
                    Vector3 candidate = CellToWorld(cx, cz);
                    if (IsReachable(from, candidate))
                    {
                        point = candidate;
                        return true;
                    }
                }
            }

            // Vertex fallback when walkability is missing.
            var candidates = new List<int>(128);
            for (int i = 0; i < Vertices.Count; i++)
            {
                Vector3 v = Vertices[i];
                if (MathF.Abs(v.Y - floorY) > deckBand)
                    continue;
                if (v.Y > floorY + climb)
                    continue;
                float flat = HorizontalDistSq(from, v);
                if (flat < softMinSq)
                    continue;
                candidates.Add(i);
            }

            for (int attempt = 0; attempt < Math.Min(80, candidates.Count * 2 + 8); attempt++)
            {
                if (candidates.Count == 0)
                    break;
                int idx = candidates[rng.Next(candidates.Count)];
                Vector3 v = Vertices[idx];
                if (IsReachable(from, v))
                {
                    point = v;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Ground Y for the agent: walkability cell on the same deck, else closest vert
        /// preferring below the pivot (rejects nearby raised prop tops).
        /// </summary>
        private float ResolveAgentFloorY(Vector3 from, float floorBand)
        {
            float climb = MathF.Max(0.05f, MaxClimb);
            // Foot height estimate — character pivots sit ~1m above the nav deck.
            float footHintY = from.Y - 1.0f;
            // Tight band around the feet — do not accept can tops nearer the torso.
            float footBand = MathF.Max(floorBand, climb);

            if (HasWalkabilityMap
                && TryWorldToCell(from, out int fx, out int fz)
                && FindNearestWalkablePreferLowest(fx, fz, out fx, out fz, footHintY, footBand))
            {
                float hy = _cellHeight[fx, fz];
                if (!float.IsInfinity(hy) && hy > -1e20f)
                    return hy;
            }

            // Prefer verts at or below the pivot within climb of the foot hint.
            int best = -1;
            float bestDist = float.MaxValue;
            for (int i = 0; i < Vertices.Count; i++)
            {
                Vector3 v = Vertices[i];
                float dyFoot = v.Y - footHintY;
                if (MathF.Abs(dyFoot) > footBand)
                    continue;
                if (v.Y > footHintY + climb)
                    continue;
                float dx = v.X - from.X;
                float dz = v.Z - from.Z;
                float d = dx * dx + dz * dz + dyFoot * dyFoot * 0.15f;
                if (d < bestDist)
                {
                    bestDist = d;
                    best = i;
                }
            }
            if (best >= 0)
                return Vertices[best].Y;

            int footVert = FindClosestVertex(new Vector3(from.X, footHintY, from.Z), footBand);
            return footVert >= 0 ? Vertices[footVert].Y : from.Y;
        }

        /// <summary>
        /// Like <see cref="FindNearestWalkable(int,int,out int,out int,float,float)"/> but when several
        /// cells share a ring, prefer the lowest Y (true floor over can tops).
        /// </summary>
        private bool FindNearestWalkablePreferLowest(
            int ix, int iz, out int ox, out int oz, float preferredY, float maxDy)
        {
            ox = ix;
            oz = iz;
            float band = MathF.Max(0.05f, maxDy);

            float bestY = float.MaxValue;
            bool found = false;
            int bestX = ix, bestZ = iz;

            void Consider(int x, int z)
            {
                if (!_walkability[x, z])
                    return;
                float hy = _cellHeight[x, z];
                if (float.IsInfinity(hy) || hy < -1e20f)
                    return;
                if (MathF.Abs(hy - preferredY) > band)
                    return;
                if (!found || hy < bestY)
                {
                    bestY = hy;
                    bestX = x;
                    bestZ = z;
                    found = true;
                }
            }

            if ((uint)ix < (uint)_mapW && (uint)iz < (uint)_mapH)
                Consider(ix, iz);
            if (found)
            {
                ox = bestX;
                oz = bestZ;
                return true;
            }

            int maxRing = Math.Min(256, Math.Max(_mapW, _mapH));
            for (int ring = 1; ring <= maxRing; ring++)
            {
                found = false;
                bestY = float.MaxValue;
                int x0 = ix - ring, x1 = ix + ring, z0 = iz - ring, z1 = iz + ring;
                for (int x = x0; x <= x1; x++)
                {
                    for (int z = z0; z <= z1; z++)
                    {
                        if (x != x0 && x != x1 && z != z0 && z != z1)
                            continue;
                        if ((uint)x >= (uint)_mapW || (uint)z >= (uint)_mapH)
                            continue;
                        Consider(x, z);
                    }
                }
                if (found)
                {
                    ox = bestX;
                    oz = bestZ;
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Flood from the agent cell; collect same-deck walkable cells in the distance band.
        /// Uses cached cell heights (no per-cell <see cref="CellToWorld"/> during the flood).
        /// Steps require <see cref="MaxClimb"/> so disconnected can-top islands stay unreachable.
        /// </summary>
        private bool TryCollectReachableCellsInRange(
            Vector3 from,
            float floorY,
            float floorBand,
            float minDistSq,
            float maxDistSq,
            out List<(int x, int z)> cells)
        {
            cells = new List<(int x, int z)>(256);
            if (!HasWalkabilityMap)
                return false;
            if (!TryWorldToCell(from, out int sx, out int sz))
                return false;
            // Snap onto the agent's deck — never a nearby raised island (cans).
            if (!FindNearestWalkable(sx, sz, out sx, out sz, floorY, floorBand))
                return false;

            float climb = MathF.Max(0.05f, MaxClimb);
            float startY = _cellHeight[sx, sz];
            if (!float.IsInfinity(startY) && startY > -1e20f
                && MathF.Abs(startY - floorY) > floorBand)
                return false;

            int cellsCount = _mapW * _mapH;
            var visited = new byte[cellsCount];
            var stack = new Stack<int>(256);
            int startId = CellId(sx, sz);
            stack.Push(startId);
            visited[startId] = 1;

            ReadOnlySpan<int> dx = stackalloc int[] { 1, -1, 0, 0, 1, 1, -1, -1 };
            ReadOnlySpan<int> dz = stackalloc int[] { 0, 0, 1, -1, 1, -1, 1, -1 };
            float cell = MathF.Max(_mapCellSize, 0.05f);

            while (stack.Count > 0)
            {
                int id = stack.Pop();
                int cx = id % _mapW;
                int cz = id / _mapW;

                float cellY = _cellHeight[cx, cz];
                bool sameDeck = !float.IsInfinity(cellY) && cellY > -1e20f
                    && MathF.Abs(cellY - floorY) <= floorBand
                    && cellY <= floorY + climb;

                if (sameDeck)
                {
                    float wx = _mapMin.X + cx * cell;
                    float wz = _mapMin.Y + cz * cell;
                    float ddx = wx - from.X;
                    float ddz = wz - from.Z;
                    float flat = ddx * ddx + ddz * ddz;
                    if (flat >= minDistSq && flat <= maxDistSq)
                        cells.Add((cx, cz));
                }

                float curH = cellY;
                for (int n = 0; n < 8; n++)
                {
                    int nx = cx + dx[n];
                    int nz = cz + dz[n];
                    if ((uint)nx >= (uint)_mapW || (uint)nz >= (uint)_mapH)
                        continue;
                    if (!_walkability[nx, nz])
                        continue;
                    if (n >= 4 && (!_walkability[cx + dx[n], cz] || !_walkability[cx, cz + dz[n]]))
                        continue;

                    float ny = _cellHeight[nx, nz];
                    if (float.IsInfinity(ny) || ny < -1e20f)
                        continue;
                    // Same agent deck only.
                    if (MathF.Abs(ny - floorY) > floorBand)
                        continue;
                    // Legal step — blocks floor↔can edges that share a wide vertical band.
                    if (!float.IsInfinity(curH) && curH > -1e20f
                        && MathF.Abs(ny - curH) > climb)
                        continue;

                    int nid = CellId(nx, nz);
                    if (visited[nid] != 0)
                        continue;
                    visited[nid] = 1;
                    stack.Push(nid);
                }
            }

            return cells.Count > 0;
        }

        private static float HorizontalDistSq(Vector3 a, Vector3 b)
        {
            float dx = a.X - b.X;
            float dz = a.Z - b.Z;
            return dx * dx + dz * dz;
        }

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
            _walkability = map ?? new bool[0, 0];
            _mapMin = min;
            _mapMax = max;
            _mapCellSize = Math.Max(0.05f, cellSize);
            _mapW = _walkability.GetLength(0);
            _mapH = _walkability.GetLength(1);
            _cellHeight = new float[Math.Max(1, _mapW), Math.Max(1, _mapH)];
            FillCellHeightsFromVertices();
            InvalidatePathScratch();
        }

        /// <summary>Snapshot for binary .navigation write (walkability bitmap + bounds).</summary>
        public bool TryGetWalkabilitySnapshot(
            out bool[,] map, out Vector2 min, out Vector2 max, out float cellSize)
        {
            if (!HasWalkabilityMap || _walkability == null)
            {
                map = new bool[0, 0];
                min = max = Vector2.Zero;
                cellSize = 0.5f;
                return false;
            }

            map = _walkability;
            min = _mapMin;
            max = _mapMax;
            cellSize = _mapCellSize;
            return true;
        }

        /// <summary>
        /// Builds / refreshes the walkability grid from mesh verts when the bake bitmap
        /// was not serialized (existing .nav files). Same cell convention as NavMeshBaker.
        /// </summary>
        public void EnsureWalkability(float cellSize = 0f)
        {
            if (HasWalkabilityMap)
                return;
            if (Vertices.Count == 0)
                return;

            if (cellSize <= 1e-4f)
                cellSize = EstimateCellSizeFromMesh();

            RebuildWalkabilityFromGeometry(cellSize);
        }

        public void RebuildWalkabilityFromGeometry(float cellSize)
        {
            cellSize = Math.Max(0.1f, cellSize);
            BoundingBox bounds = new BoundingBox(Vertices[0], Vertices[0]);
            for (int i = 1; i < Vertices.Count; i++)
                bounds.Merge(new BoundingBox(Vertices[i], Vertices[i]));

            int gw = Math.Max(1, (int)Math.Ceiling((bounds.Max.X - bounds.Min.X) / cellSize) + 1);
            int gh = Math.Max(1, (int)Math.Ceiling((bounds.Max.Z - bounds.Min.Z) / cellSize) + 1);
            // Cap extreme grids — keep pathfinding interactive.
            const int maxCells = 250_000;
            if ((long)gw * gh > maxCells)
            {
                float spanX = Math.Max(0.001f, bounds.Max.X - bounds.Min.X);
                float spanZ = Math.Max(0.001f, bounds.Max.Z - bounds.Min.Z);
                cellSize = Math.Max(cellSize, (float)Math.Sqrt((spanX * spanZ) / maxCells));
                gw = Math.Max(1, (int)Math.Ceiling(spanX / cellSize) + 1);
                gh = Math.Max(1, (int)Math.Ceiling(spanZ / cellSize) + 1);
            }

            var map = new bool[gw, gh];
            var heights = new float[gw, gh];
            for (int x = 0; x < gw; x++)
            for (int z = 0; z < gh; z++)
                heights[x, z] = float.PositiveInfinity;

            void Mark(float wx, float wy, float wz)
            {
                int ix = (int)Math.Round((wx - bounds.Min.X) / cellSize);
                int iz = (int)Math.Round((wz - bounds.Min.Z) / cellSize);
                if ((uint)ix >= (uint)gw || (uint)iz >= (uint)gh)
                    return;
                map[ix, iz] = true;
                // Lowest surface wins — ceiling verts in the same XZ cell used to win via max.
                if (wy < heights[ix, iz])
                    heights[ix, iz] = wy;
            }

            for (int i = 0; i < Vertices.Count; i++)
            {
                Vector3 v = Vertices[i];
                Mark(v.X, v.Y, v.Z);
            }

            // Triangle centroids densify connectivity between stitch verts.
            for (int i = 0; i + 2 < Indices.Count; i += 3)
            {
                Vector3 a = Vertices[(int)Indices[i]];
                Vector3 b = Vertices[(int)Indices[i + 1]];
                Vector3 c = Vertices[(int)Indices[i + 2]];
                Vector3 m = (a + b + c) * (1f / 3f);
                Mark(m.X, m.Y, m.Z);
                Mark((a.X + b.X) * 0.5f, (a.Y + b.Y) * 0.5f, (a.Z + b.Z) * 0.5f);
                Mark((b.X + c.X) * 0.5f, (b.Y + c.Y) * 0.5f, (b.Z + c.Z) * 0.5f);
                Mark((c.X + a.X) * 0.5f, (c.Y + a.Y) * 0.5f, (c.Z + a.Z) * 0.5f);
            }

            _walkability = map;
            _cellHeight = heights;
            _mapMin = new Vector2(bounds.Min.X, bounds.Min.Z);
            _mapMax = new Vector2(bounds.Max.X, bounds.Max.Z);
            _mapCellSize = cellSize;
            _mapW = gw;
            _mapH = gh;
            InvalidatePathScratch();
        }

        private float EstimateCellSizeFromMesh()
        {
            int samples = Math.Min(Indices.Count / 3, 64);
            if (samples <= 0)
                return 0.5f;
            double sum = 0;
            int n = 0;
            int step = Math.Max(1, (Indices.Count / 3) / samples);
            for (int t = 0, ti = 0; t < samples && ti + 2 < Indices.Count; t++, ti += step * 3)
            {
                Vector3 a = Vertices[(int)Indices[ti]];
                Vector3 b = Vertices[(int)Indices[ti + 1]];
                sum += (a - b).Length;
                n++;
            }
            float avg = n > 0 ? (float)(sum / n) : 0.5f;
            return Math.Clamp(avg, 0.25f, 4f);
        }

        private void FillCellHeightsFromVertices()
        {
            if (!HasWalkabilityMap || Vertices.Count == 0)
                return;

            for (int x = 0; x < _mapW; x++)
            for (int z = 0; z < _mapH; z++)
                _cellHeight[x, z] = float.PositiveInfinity;

            for (int i = 0; i < Vertices.Count; i++)
            {
                Vector3 v = Vertices[i];
                if (!TryWorldToCell(v, out int ix, out int iz))
                    continue;
                // Floor preference: max Y pulled paths onto ceiling when both decks share a cell.
                if (v.Y < _cellHeight[ix, iz])
                    _cellHeight[ix, iz] = v.Y;
            }
        }

        private void InvalidatePathScratch()
        {
            _gCost = null;
            _cameFrom = null;
            _closed = null;
            _visitStamp = null;
            _searchStamp = 0;
            _heap.Clear();
        }

        private PathResult FindPathOnWalkabilityGrid(Vector3 start, Vector3 end)
        {
            if (!TryWorldToCell(start, out int sx, out int sz))
                return EmptyPath();
            if (!TryWorldToCell(end, out int ex, out int ez))
                return EmptyPath();

            float climb = MathF.Max(0.05f, MaxClimb);
            // Prefer the deck under the feet (pivot is ~1m up) so nearby can tops lose.
            float footY = _pathPreferredY - 1.0f;
            float footBand = MathF.Max(climb, 0.40f);
            if (!FindNearestWalkablePreferLowest(sx, sz, out sx, out sz, footY, MathF.Max(footBand, MaxVerticalDelta)))
                return EmptyPath();
            float startH = _cellHeight[sx, sz];
            // Snap the goal onto the start deck within climb — not a can island at that XZ.
            float endPreferredY = !float.IsInfinity(startH) && startH > -1e20f ? startH : footY;
            if (!FindNearestWalkablePreferLowest(ex, ez, out ex, out ez, endPreferredY, footBand))
                return EmptyPath();

            if (sx == ex && sz == ez)
            {
                return new PathResult
                {
                    Path = new List<Vector3> { CellToWorld(sx, sz), CellToWorld(ex, ez) },
                    Cost = 0f,
                    ReachedGoal = true
                };
            }

            int cells = _mapW * _mapH;
            EnsurePathScratch(cells);
            // Closed flags must not survive the previous query. A dirty set makes the
            // next A* (the first Q after another search, or the second FindPath in one
            // stitch) refuse to leave the start.
            Array.Clear(_closed!, 0, cells);
            _searchStamp++;
            if (_searchStamp == int.MaxValue)
            {
                Array.Clear(_visitStamp!, 0, _visitStamp!.Length);
                _searchStamp = 1;
            }

            int stamp = _searchStamp;
            int startId = CellId(sx, sz);
            int endId = CellId(ex, ez);
            _heapGoalX = ex;
            _heapGoalZ = ez;

            _heap.Clear();
            _gCost![startId] = 0;
            _cameFrom![startId] = -1;
            _visitStamp![startId] = stamp;
            _closed![startId] = 0;
            HeapPush(startId);

            // 8-connected grid (diagonal cost ≈ 14, cardinal 10) — classic game A*.
            ReadOnlySpan<int> dx = stackalloc int[] { 1, -1, 0, 0, 1, 1, -1, -1 };
            ReadOnlySpan<int> dz = stackalloc int[] { 0, 0, 1, -1, 1, -1, 1, -1 };
            ReadOnlySpan<int> cost = stackalloc int[] { 10, 10, 10, 10, 14, 14, 14, 14 };

            int expansions = 0;
            const int maxExpansions = 200_000;
            int bestId = startId;
            int bestH = HeuristicCells(sx, sz, ex, ez);

            while (_heap.Count > 0 && expansions < maxExpansions)
            {
                expansions++;
                int current = HeapPop();
                if (_closed![current] == 1)
                    continue;
                _closed[current] = 1;

                int cx = current % _mapW;
                int cz = current / _mapW;
                int hCur = HeuristicCells(cx, cz, ex, ez);
                if (hCur < bestH)
                {
                    bestH = hCur;
                    bestId = current;
                }

                if (current == endId)
                {
                    var path = ReconstructGridPath(current, start);
                    float worldCost = path.Count > 1
                        ? (path[^1] - path[0]).Length
                        : 0f;
                    return new PathResult { Path = path, Cost = worldCost, ReachedGoal = true };
                }

                int gHere = _gCost[current];

                float curH = _cellHeight[cx, cz];
                float pathClimb = MathF.Max(0.05f, MaxClimb);
                for (int n = 0; n < 8; n++)
                {
                    int nx = cx + dx[n];
                    int nz = cz + dz[n];
                    if ((uint)nx >= (uint)_mapW || (uint)nz >= (uint)_mapH)
                        continue;
                    if (!_walkability[nx, nz])
                        continue;
                    // No corner-cutting through blocked diagonals.
                    if (n >= 4 && (!_walkability[cx + dx[n], cz] || !_walkability[cx, cz + dz[n]]))
                        continue;
                    // Block steps onto raised clutter (can tops) or drops that exceed climb.
                    float nextH = _cellHeight[nx, nz];
                    if (!float.IsInfinity(curH) && !float.IsInfinity(nextH)
                        && curH > -1e20f && nextH > -1e20f
                        && MathF.Abs(nextH - curH) > pathClimb)
                        continue;

                    int nid = CellId(nx, nz);
                    if (_closed[nid] == 1)
                        continue;

                    int tentative = gHere + cost[n];
                    if (_visitStamp![nid] != stamp || tentative < _gCost[nid])
                    {
                        _visitStamp[nid] = stamp;
                        _gCost[nid] = tentative;
                        _cameFrom[nid] = current;
                        _closed[nid] = 0;
                        HeapPush(nid);
                    }
                }
            }

            // Unreachable / search capped — best-effort partial (ReachedGoal = false).
            if (bestId != startId || bestH == 0)
            {
                var partial = ReconstructGridPath(bestId, start);
                float worldCost = partial.Count > 1
                    ? (partial[^1] - partial[0]).Length
                    : 0f;
                return new PathResult { Path = partial, Cost = worldCost, ReachedGoal = false };
            }

            return EmptyPath();
        }

        private PathResult FindPathOnVertices(Vector3 start, Vector3 end, Func<Vector3, float>? influenceFunc)
        {
            // Snap start/end onto the agent deck — never the nearest ceiling vert by 3D distance.
            int startNode = FindClosestVertex(new Vector3(start.X, _pathPreferredY, start.Z));
            int endNode = FindClosestVertex(new Vector3(end.X, _pathPreferredY, end.Z));
            if (startNode == -1 || endNode == -1)
                return EmptyPath();

            if (startNode == endNode)
            {
                return new PathResult
                {
                    Path = new List<Vector3> { Vertices[startNode], Vertices[endNode] },
                    Cost = 0f,
                    ReachedGoal = true
                };
            }

            float maxStep = Math.Max(0.05f, MaxVerticalDelta);

            // Cap expansions — never freeze the game on huge vertex graphs.
            const int maxExpansions = 8_000;
            var open = new PriorityQueue<int, float>();
            var cameFrom = new Dictionary<int, int>(256);
            var gScore = new Dictionary<int, float>(256) { [startNode] = 0f };
            open.Enqueue(startNode, (Vertices[startNode] - Vertices[endNode]).Length);

            int expansions = 0;
            int bestNode = startNode;
            float bestH = (Vertices[startNode] - Vertices[endNode]).LengthSquared;
            while (open.Count > 0 && expansions < maxExpansions)
            {
                expansions++;
                int current = open.Dequeue();
                float hSq = (Vertices[current] - Vertices[endNode]).LengthSquared;
                if (hSq < bestH)
                {
                    bestH = hSq;
                    bestNode = current;
                }

                if (current == endNode)
                {
                    var path = ReconstructPath(cameFrom, current);
                    return new PathResult { Path = path, Cost = gScore[current], ReachedGoal = true };
                }
                if (!_adjacency.TryGetValue(current, out var neighbors))
                    continue;

                float currentY = Vertices[current].Y;
                foreach (int neighbor in neighbors)
                {
                    // No floor↔ceiling edges even if bake welded them in XZ.
                    if (MathF.Abs(Vertices[neighbor].Y - currentY) > maxStep)
                        continue;

                    float dist = (Vertices[current] - Vertices[neighbor]).Length;
                    float mod = CalculateInfluenceModifier(Vertices[neighbor], influenceFunc);
                    float tentativeG = gScore[current] + dist * mod;
                    if (gScore.TryGetValue(neighbor, out float oldG) && tentativeG >= oldG)
                        continue;

                    cameFrom[neighbor] = current;
                    gScore[neighbor] = tentativeG;
                    open.Enqueue(neighbor, tentativeG + (Vertices[neighbor] - Vertices[endNode]).Length);
                }
            }

            if (bestNode != startNode && cameFrom.Count > 0)
            {
                var partial = ReconstructPath(cameFrom, bestNode);
                return new PathResult
                {
                    Path = partial,
                    Cost = gScore.TryGetValue(bestNode, out float c) ? c : float.MaxValue,
                    ReachedGoal = false
                };
            }

            return EmptyPath();
        }

        private static PathResult EmptyPath() =>
            new() { Path = new List<Vector3>(), Cost = float.MaxValue, ReachedGoal = false };

        private void EnsurePathScratch(int cells)
        {
            if (_gCost != null && _gCost.Length >= cells)
                return;
            _gCost = new int[cells];
            _cameFrom = new int[cells];
            _closed = new byte[cells];
            _visitStamp = new int[cells];
        }

        private int CellId(int x, int z) => z * _mapW + x;

        private static int HeuristicCells(int x, int z, int ex, int ez)
        {
            int dx = Math.Abs(x - ex);
            int dz = Math.Abs(z - ez);
            // Octile distance × 10
            int mn = Math.Min(dx, dz);
            int mx = Math.Max(dx, dz);
            return 14 * mn + 10 * (mx - mn);
        }

        private bool TryWorldToCell(Vector3 world, out int ix, out int iz)
        {
            ix = iz = 0;
            if (!HasWalkabilityMap || _mapCellSize <= 1e-6f)
                return false;
            ix = (int)Math.Round((world.X - _mapMin.X) / _mapCellSize);
            iz = (int)Math.Round((world.Z - _mapMin.Y) / _mapCellSize);
            ix = Math.Clamp(ix, 0, _mapW - 1);
            iz = Math.Clamp(iz, 0, _mapH - 1);
            return true;
        }

        private Vector3 CellToWorld(int ix, int iz)
        {
            float x = _mapMin.X + ix * _mapCellSize;
            float z = _mapMin.Y + iz * _mapCellSize;
            // Always resolve Y from verts near the agent deck — cached cell height alone
            // cannot distinguish floor vs ceiling when both occupy the same XZ cell.
            int v = FindClosestVertex(new Vector3(x, _pathPreferredY, z));
            if (v >= 0)
                return new Vector3(x, Vertices[v].Y, z);

            float y = _cellHeight[ix, iz];
            if (float.IsInfinity(y) || y < -1e20f || !WithinVerticalBand(y, _pathPreferredY))
                y = _pathPreferredY;
            return new Vector3(x, y, z);
        }

        private bool FindNearestWalkable(int ix, int iz, out int ox, out int oz)
            => FindNearestWalkable(ix, iz, out ox, out oz, preferredY: float.NaN, maxDy: float.PositiveInfinity);

        /// <summary>
        /// Nearest walkable cell. When <paramref name="preferredY"/> is finite, only cells
        /// within <paramref name="maxDy"/> of that height count — stops snapping onto
        /// disconnected can-top islands beside the agent.
        /// </summary>
        private bool FindNearestWalkable(
            int ix, int iz, out int ox, out int oz, float preferredY, float maxDy)
        {
            ox = ix;
            oz = iz;
            bool useY = !float.IsNaN(preferredY) && !float.IsInfinity(preferredY);
            float band = MathF.Max(0.05f, maxDy);

            bool Accept(int x, int z)
            {
                if (!_walkability[x, z])
                    return false;
                if (!useY)
                    return true;
                float hy = _cellHeight[x, z];
                if (float.IsInfinity(hy) || hy < -1e20f)
                    return false;
                return MathF.Abs(hy - preferredY) <= band;
            }

            if ((uint)ix < (uint)_mapW && (uint)iz < (uint)_mapH && Accept(ix, iz))
                return true;

            int maxRing = Math.Min(256, Math.Max(_mapW, _mapH));
            for (int ring = 1; ring <= maxRing; ring++)
            {
                int x0 = ix - ring, x1 = ix + ring, z0 = iz - ring, z1 = iz + ring;
                for (int x = x0; x <= x1; x++)
                {
                    for (int z = z0; z <= z1; z++)
                    {
                        if (x != x0 && x != x1 && z != z0 && z != z1)
                            continue;
                        if ((uint)x >= (uint)_mapW || (uint)z >= (uint)_mapH)
                            continue;
                        if (!Accept(x, z))
                            continue;
                        ox = x;
                        oz = z;
                        return true;
                    }
                }
            }
            return false;
        }

        private List<Vector3> ReconstructGridPath(int endId, Vector3 realStart)
        {
            var cells = new List<(int x, int z)>(64);
            int cur = endId;
            while (cur >= 0)
            {
                cells.Add((cur % _mapW, cur / _mapW));
                cur = _cameFrom![cur];
            }
            cells.Reverse();

            // Thin colinear runs so HUD draw stays light.
            var path = new List<Vector3>(cells.Count + 1) { realStart };
            for (int i = 0; i < cells.Count; i++)
            {
                if (i > 0 && i < cells.Count - 1)
                {
                    var prev = cells[i - 1];
                    var mid = cells[i];
                    var next = cells[i + 1];
                    int ax = mid.x - prev.x, az = mid.z - prev.z;
                    int bx = next.x - mid.x, bz = next.z - mid.z;
                    if (ax == bx && az == bz)
                        continue;
                }
                path.Add(CellToWorld(cells[i].x, cells[i].z));
            }
            return path;
        }

        private void HeapPush(int nodeId)
        {
            // Lazy binary heap (duplicate entries OK). Priority = g + octile h to goal.
            _heap.Add(nodeId);
            int i = _heap.Count - 1;
            while (i > 0)
            {
                int p = (i - 1) >> 1;
                if (HeapF(_heap[p]) <= HeapF(_heap[i]))
                    break;
                (_heap[p], _heap[i]) = (_heap[i], _heap[p]);
                i = p;
            }
        }

        private int _heapGoalX, _heapGoalZ;

        private int HeapF(int nodeId)
        {
            int x = nodeId % _mapW;
            int z = nodeId / _mapW;
            return _gCost![nodeId] + HeuristicCells(x, z, _heapGoalX, _heapGoalZ);
        }

        private int HeapPop()
        {
            int root = _heap[0];
            int last = _heap[^1];
            _heap.RemoveAt(_heap.Count - 1);
            if (_heap.Count == 0)
                return root;
            _heap[0] = last;
            int i = 0;
            while (true)
            {
                int l = i * 2 + 1;
                int r = l + 1;
                int smallest = i;
                if (l < _heap.Count && HeapF(_heap[l]) < HeapF(_heap[smallest]))
                    smallest = l;
                if (r < _heap.Count && HeapF(_heap[r]) < HeapF(_heap[smallest]))
                    smallest = r;
                if (smallest == i)
                    break;
                (_heap[i], _heap[smallest]) = (_heap[smallest], _heap[i]);
                i = smallest;
            }
            return root;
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
            _walkability = new bool[0, 0];
            _cellHeight = new float[0, 0];
            _mapW = _mapH = 0;
            InvalidatePathScratch();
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
        /// <summary>
        /// Max |ΔY| across the agent footprint (steps / gentle slopes).
        /// Also used when stitching and pruning islands.
        /// </summary>
        public float MaxClimb { get; set; } = 0.35f;
        /// <summary>
        /// Drop isolated walkable regions smaller than this many cells.
        /// 0 = auto from agent radius / cell size (kills can-top speckles).
        /// </summary>
        public int MinRegionCells { get; set; } = 0;
        /// <summary>
        /// Surfaces this tall or shorter above nearby ground are clutter (cans/crates),
        /// not walkable decks. Real upper floors must sit higher than this.
        /// </summary>
        public float MaxLowObstacleHeight { get; set; } = 0.55f;
    }
}
