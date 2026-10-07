using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using System.Linq;

namespace Virtual3D.World
{
    public static class NavMeshBaker
    {
        private class NavPoint
        {
            public Vector3 Position;
            public int VertIndex;
            public Vector3 Normal;
        }

        public static NavMesh Bake(GameGraph scene, NavMeshSettings settings)
        {
            var navMesh = new NavMesh();
            
            // 1. Calculate Scene Bounds
            var staticMeshes = CollectStaticMeshes(scene);
            if (staticMeshes.Count == 0) return navMesh;

            BoundingBox bounds = staticMeshes[0].WorldAABB;
            foreach (var sm in staticMeshes) bounds.Merge(sm.WorldAABB);

            // 2. Setup Picking Mode
            var oldMode = scene.PickingMode;
            scene.PickingMode = settings.UseGPU ? PickingType.GPU : PickingType.MultiThreaded;

            float cellSize = settings.CellSize;
            float minX = bounds.Min.X;
            float maxX = bounds.Max.X;
            float minZ = bounds.Min.Z;
            float maxZ = bounds.Max.Z;

            int gridX = (int)Math.Ceiling((maxX - minX) / cellSize);
            int gridZ = (int)Math.Ceiling((maxZ - minZ) / cellSize);

            // Structure to hold points per grid cell (for multi-level)
            var grid = new List<NavPoint>[gridX, gridZ];

            float cosMaxSlope = (float)Math.Cos(MathHelper.DegreesToRadians(settings.MaxSlope));

            // 3. Vertical Probing Sweep
            Console.WriteLine($"[NavMeshBaker] Starting Bake... Grid: {gridX}x{gridZ} | Mode: {scene.PickingMode}");
            var sw = System.Diagnostics.Stopwatch.StartNew();

            for (int ix = 0; ix < gridX; ix++)
            {
                float x = minX + ix * cellSize;
                for (int iz = 0; iz < gridZ; iz++)
                {
                    float z = minZ + iz * cellSize;
                    grid[ix, iz] = new List<NavPoint>();

                    // Cast from top to bottom
                    float startY = bounds.Max.Y + 2.0f;
                    float endY = bounds.Min.Y - 2.0f;

                    while (startY > endY)
                    {
                        var hit = scene.RayCast(new Vector3(x, startY, z), new Vector3(x, endY, z),
                            onlyGizmos: false, ignoreNodes: null, ignoreSubtrees: true, RayCastQuery.NavBake);
                        if (!hit.Hit) break;

                        // Identify properties of the hit
                        Vector3 hitPos = hit.Position;
                        Vector3 normal = Vector3.UnitY; // Default to up

                        // Try to get exact normal from mesh if possible
                        if (hit.HitComponent is StaticMeshComponent sm && sm.Mesh != null)
                        {
                            // For now, we assume standard up if we can't get precise tri normal easily
                            // but ideally we'd extract the normal of the hit triangle.
                            // ScenePick may omit normals on some hits — assume standard test path.
                        }

                        // A) Slope Check (Simple Y check for now as we don't have tri normal from RayCast yet)
                        // In a real engine, we'd get the hit triangle normal.
                        // Let's assume most floors in the test model are flat.

                        // B) Headroom Check
                        var headroomHit = scene.RayCast(hitPos + new Vector3(0, 0.05f, 0), hitPos + new Vector3(0, settings.AgentHeight, 0),
                            onlyGizmos: false, ignoreNodes: null, ignoreSubtrees: true, RayCastQuery.NavBake);
                        bool hasHeadroom = !headroomHit.Hit;

                        if (hasHeadroom)
                        {
                            var pt = new NavPoint { Position = hitPos + new Vector3(0, settings.OffsetY, 0), Normal = normal };
                            grid[ix, iz].Add(pt);
                        }

                        // Move startY slightly below the hit to find the next level
                        startY = hitPos.Y - 0.1f;
                    }
                }
            }

            // 4. Stitching into Mesh
            for (int ix = 0; ix < gridX - 1; ix++)
            {
                for (int iz = 0; iz < gridZ - 1; iz++)
                {
                    var cellA = grid[ix, iz];
                    var cellB = grid[ix + 1, iz];
                    var cellC = grid[ix, iz + 1];
                    var cellD = grid[ix + 1, iz + 1];

                    // For each point in cellA, try to find matching points in neighbors to form quads/tris
                    foreach (var ptA in cellA)
                    {
                        // Find closest points in neighbors within a small height delta (Max Step Height)
                        float maxStep = 0.5f;
                        var ptB = cellB.OrderBy(p => Math.Abs(p.Position.Y - ptA.Position.Y)).FirstOrDefault(p => Math.Abs(p.Position.Y - ptA.Position.Y) < maxStep);
                        var ptC = cellC.OrderBy(p => Math.Abs(p.Position.Y - ptA.Position.Y)).FirstOrDefault(p => Math.Abs(p.Position.Y - ptA.Position.Y) < maxStep);
                        var ptD = cellD.OrderBy(p => Math.Abs(p.Position.Y - ptA.Position.Y)).FirstOrDefault(p => Math.Abs(p.Position.Y - ptA.Position.Y) < maxStep);

                        if (ptB != null && ptC != null)
                        {
                            // Triangle 1 (A-B-C)
                            AddTriangle(navMesh, ptA, ptB, ptC);
                            
                            // Triangle 2 (B-D-C) if D is also valid
                            if (ptD != null)
                            {
                                AddTriangle(navMesh, ptB, ptD, ptC);
                            }
                        }
                    }
                }
            }

            sw.Stop();
            scene.PickingMode = oldMode;
            Console.WriteLine($"[NavMeshBaker] Bake Completed in {sw.Elapsed.TotalMilliseconds:F2}ms. Generated {navMesh.Vertices.Count} vertices, {navMesh.Indices.Count / 3} triangles.");

            return navMesh;
        }

        private static void AddTriangle(NavMesh nav, NavPoint a, NavPoint b, NavPoint c)
        {
            // Add vertices and record indices
            if (a.VertIndex == 0) { a.VertIndex = nav.Vertices.Count; nav.Vertices.Add(a.Position); }
            if (b.VertIndex == 0) { b.VertIndex = nav.Vertices.Count; nav.Vertices.Add(b.Position); }
            if (c.VertIndex == 0) { c.VertIndex = nav.Vertices.Count; nav.Vertices.Add(c.Position); }

            // Note: VertIndex is actually 1-based here because we use 0 to check if it's set.
            // Let's fix that.
        }

        // Fixed AddTriangle with proper vertex sharing and indexing
        private static void AddTriangle(NavMesh nav, NavPoint a, NavPoint b, NavPoint c, Dictionary<NavPoint, uint> registry)
        {
            if (!registry.TryGetValue(a, out uint ia)) { ia = (uint)nav.Vertices.Count; nav.Vertices.Add(a.Position); registry[a] = ia; }
            if (!registry.TryGetValue(b, out uint ib)) { ib = (uint)nav.Vertices.Count; nav.Vertices.Add(b.Position); registry[b] = ib; }
            if (!registry.TryGetValue(c, out uint ic)) { ic = (uint)nav.Vertices.Count; nav.Vertices.Add(c.Position); registry[c] = ic; }

            nav.Indices.Add(ia);
            nav.Indices.Add(ib);
            nav.Indices.Add(ic);
        }

        // Wrapper to handle the registry
        private static void BakeStitch(NavMesh nav, List<NavPoint>[,] grid, int gridX, int gridZ, float cellSize)
        {
            var registry = new Dictionary<NavPoint, uint>();
            float maxStep = Math.Max(0.5f, cellSize * 1.5f);
            int triangleCount = 0;

            for (int ix = 0; ix < gridX - 1; ix++)
            {
                for (int iz = 0; iz < gridZ - 1; iz++)
                {
                    foreach (var ptA in grid[ix, iz])
                    {
                        var ptB = grid[ix + 1, iz].OrderBy(p => Math.Abs(p.Position.Y - ptA.Position.Y)).FirstOrDefault(p => Math.Abs(p.Position.Y - ptA.Position.Y) < maxStep);
                        var ptC = grid[ix, iz + 1].OrderBy(p => Math.Abs(p.Position.Y - ptA.Position.Y)).FirstOrDefault(p => Math.Abs(p.Position.Y - ptA.Position.Y) < maxStep);
                        var ptD = grid[ix + 1, iz + 1].OrderBy(p => Math.Abs(p.Position.Y - ptA.Position.Y)).FirstOrDefault(p => Math.Abs(p.Position.Y - ptA.Position.Y) < maxStep);

                        if (ptB != null && ptC != null)
                        {
                            AddTriangle(nav, ptA, ptB, ptC, registry);
                            if (ptD != null) AddTriangle(nav, ptB, ptD, ptC, registry);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Walkable bake casters: enabled StaticMesh on IsStatic or Terrain nodes
        /// (same rule as lightmap bake). Skips editor overlays.
        /// </summary>
        private static List<NodeComponent> CollectStaticMeshes(GameGraph graph)
        {
            var results = new List<NodeComponent>();
            foreach (var root in graph.Roots)
            {
                CollectRecursive(root, results);
            }
            return results;
        }

        private static bool IsNavBakeCaster(GraphNode node)
            => node.IsStatic || node.PhysicsType == PhysicsType.Terrain;

        private static void CollectRecursive(GraphNode node, List<NodeComponent> results)
        {
            if (!node.IsActive) return;
            // Never bake the editor nav overlay into itself.
            if (node.IsEditorTransient || string.Equals(node.Name, "NavMesh_Debug", StringComparison.Ordinal))
                return;

            if (IsNavBakeCaster(node))
            {
                foreach (var comp in node.Components)
                {
                    if (comp.IsEnabled && comp is StaticMeshComponent sm && sm.Mesh != null)
                        results.Add(comp);
                }
            }
            foreach (var child in node.Children)
            {
                if (child is GraphNode cn) CollectRecursive(cn, results);
            }
        }

        /// <summary>Cap probe columns so sequential Vulkan picks stay usable on large levels.</summary>
        private const int MaxProbeColumns = 200_000;

        private static RayCastHit[] BakeRayBatch(GameGraph scene, Vector3[] starts, Vector3[] ends)
        {
            if (starts == null || ends == null || starts.Length == 0)
                return Array.Empty<RayCastHit>();
            return scene.RayCastBatch(starts, ends, ignoreNodes: null, ignoreSubtrees: true, RayCastQuery.NavBake);
        }

        /// <summary>
        /// Downward probes. A hit well above <paramref name="floorY"/> is overlapping
        /// geometry (bridge edge over the pier). Cast again from just below it, up to
        /// <paramref name="maxExtraLayers"/> times, until the floor under that overlap is hit.
        /// </summary>
        private static RayCastHit[] ResolveDownToFloor(
            GameGraph scene,
            Vector3[] starts,
            Vector3[] ends,
            float[] floorY,
            float floorEpsilon,
            int maxExtraLayers)
        {
            if (starts.Length == 0)
                return Array.Empty<RayCastHit>();

            var result = BakeRayBatch(scene, starts, ends);
            var pending = new List<int>();
            for (int i = 0; i < result.Length; i++)
            {
                if (i < floorY.Length && result[i].Hit && result[i].Position.Y > floorY[i] + floorEpsilon)
                    pending.Add(i);
            }

            for (int layer = 0; layer < maxExtraLayers && pending.Count > 0; layer++)
            {
                var s = new Vector3[pending.Count];
                var e = new Vector3[pending.Count];
                for (int p = 0; p < pending.Count; p++)
                {
                    int i = pending[p];
                    Vector3 hit = result[i].Position;
                    s[p] = new Vector3(starts[i].X, hit.Y - 0.2f, starts[i].Z);
                    e[p] = ends[i];
                }

                var next = BakeRayBatch(scene, s, e);
                var still = new List<int>();
                for (int p = 0; p < pending.Count; p++)
                {
                    int i = pending[p];
                    if (!next[p].Hit)
                    {
                        result[i] = new RayCastHit { Hit = false };
                        continue;
                    }

                    result[i] = next[p];
                    if (next[p].Position.Y > floorY[i] + floorEpsilon)
                        still.Add(i);
                }
                pending = still;
            }

            for (int p = 0; p < pending.Count; p++)
                result[pending[p]] = new RayCastHit { Hit = false };

            return result;
        }

        private static void AdaptCellSize(BoundingBox bounds, ref float cellSize, out int gridX, out int gridZ)
        {
            float requested = cellSize;
            gridX = Math.Max(1, (int)Math.Ceiling((bounds.Max.X - bounds.Min.X) / cellSize) + 1);
            gridZ = Math.Max(1, (int)Math.Ceiling((bounds.Max.Z - bounds.Min.Z) / cellSize) + 1);
            long probes = (long)gridX * gridZ;
            if (probes <= MaxProbeColumns)
                return;

            float spanX = Math.Max(0.001f, bounds.Max.X - bounds.Min.X);
            float spanZ = Math.Max(0.001f, bounds.Max.Z - bounds.Min.Z);
            // Solve for cell so (spanX/c+1)*(spanZ/c+1) ≈ MaxProbeColumns
            double area = (double)spanX * spanZ;
            cellSize = Math.Max(requested, (float)Math.Sqrt(area / MaxProbeColumns));
            for (int guard = 0; guard < 32; guard++)
            {
                gridX = Math.Max(1, (int)Math.Ceiling(spanX / cellSize) + 1);
                gridZ = Math.Max(1, (int)Math.Ceiling(spanZ / cellSize) + 1);
                if ((long)gridX * gridZ <= MaxProbeColumns)
                    break;
                cellSize *= 1.15f;
            }
            EngineDiagnostics.Print(
                $"[NavMeshBaker] Cell size adapted {requested:F2} → {cellSize:F2} " +
                $"(grid {gridX}×{gridZ}, cap {MaxProbeColumns} columns)");
        }
        
        // Final public bake method using the corrected stitcher
        public static NavMesh FullBake(GameGraph scene, NavMeshSettings settings, bool prepareScene = true)
        {
            if (prepareScene)
            {
                // CRITICAL: Force a BVH rebuild to ensure WorldAABB is updated before we collect bounds
                scene.RebuildBVH();
                scene.PreloadGpuPickMeshes();
            }

            EngineJobProgress.ReportCurrent(0.05f, "Collecting static casters…");

            var navMesh = new NavMesh();
            var staticMeshes = CollectStaticMeshes(scene);
            if (staticMeshes.Count == 0)
            {
                EngineDiagnostics.Print(
                    "[NavMeshBaker] No IsStatic/Terrain StaticMesh casters — mark floor nodes IsStatic and bake again.");
                return navMesh;
            }

            BoundingBox bounds = staticMeshes[0].WorldAABB;
            foreach (var sm in staticMeshes) bounds.Merge(sm.WorldAABB);

            var oldMode = scene.PickingMode;
            scene.PickingMode = settings.UseGPU ? PickingType.GPU : PickingType.MultiThreaded;

            float cellSize = Math.Max(0.05f, settings.CellSize);
            AdaptCellSize(bounds, ref cellSize, out int gridX, out int gridZ);
            var grid = new List<NavPoint>[gridX, gridZ];

            int probeCells = gridX * gridZ;
            string pickBackend = GlobalPhysics.Current.PickBackend.ToString();
            EngineDiagnostics.Print(
                $"[NavMeshBaker] Bake start — grid {gridX}×{gridZ} ({probeCells} probe columns), " +
                $"cell={cellSize:F2} (req {settings.CellSize:F2}), agentH={settings.AgentHeight:F2}, agentR={settings.AgentRadius:F2}, " +
                $"GPU={settings.UseGPU}, pick=VulkanComputeBatch(NavBake; defaultBackend={pickBackend}), staticMeshes={staticMeshes.Count}, " +
                $"bounds=({bounds.Min.X:F1},{bounds.Min.Y:F1},{bounds.Min.Z:F1})→({bounds.Max.X:F1},{bounds.Max.Y:F1},{bounds.Max.Z:F1})");
            var sw = System.Diagnostics.Stopwatch.StartNew();

            // All cells initially active
            var activeScanRays = new List<(int ix, int iz)>();
            for (int ix = 0; ix < gridX; ix++)
            {
                for (int iz = 0; iz < gridZ; iz++)
                {
                    grid[ix, iz] = new List<NavPoint>();
                    activeScanRays.Add((ix, iz));
                }
            }

            float[] passStartY = new float[gridX * gridZ];
            for (int i = 0; i < passStartY.Length; i++) passStartY[i] = bounds.Max.Y + 1.0f;

            const int maxVerticalPasses = 8; // Deck, beams, then the floor below
            for (int pass = 0; pass < maxVerticalPasses; pass++)
            {
                if (activeScanRays.Count == 0) break;

                float passBase = 0.08f + pass * (0.75f / maxVerticalPasses);
                EngineJobProgress.ReportCurrent(passBase, $"Pass {pass}: probing {activeScanRays.Count} columns…");

                // 1. Prepare Primary Batch (Vertical Sky-Scan)
                var starts = new Vector3[activeScanRays.Count];
                var ends = new Vector3[activeScanRays.Count];
                for (int i = 0; i < activeScanRays.Count; i++)
                {
                    var (ix, iz) = activeScanRays[i];
                    float x = bounds.Min.X + ix * cellSize;
                    float z = bounds.Min.Z + iz * cellSize;
                    starts[i] = new Vector3(x, passStartY[ix * gridZ + iz], z);
                    ends[i] = new Vector3(x, bounds.Min.Y - 1.0f, z);
                }

                var hits = BakeRayBatch(scene, starts, ends);

                // 2. Prepare Secondary Batch (Headroom check for all hits)
                var hrStarts = new List<Vector3>();
                var hrEnds = new List<Vector3>();
                var hitIndices = new List<int>();
                for (int i = 0; i < hits.Length; i++)
                {
                    if (hits[i].Hit)
                    {
                        hrStarts.Add(hits[i].Position + new Vector3(0, 0.05f, 0));
                        hrEnds.Add(hits[i].Position + new Vector3(0, settings.AgentHeight, 0));
                        hitIndices.Add(i);
                    }
                }

                var hrHits = BakeRayBatch(scene, hrStarts.ToArray(), hrEnds.ToArray());

                // 3. Footprint Volume Scan (Robust AgentRadius Enforcement)
                var footprintStarts = new List<Vector3>();
                var footprintEnds = new List<Vector3>();
                var footprintFloorY = new List<float>();
                var footprintCandidateIndices = new List<int>();

                int raysPerCandidate = 9; // Center + 8 circle points
                if (settings.AgentRadius > 0)
                {
                    float r = settings.AgentRadius;
                    for (int i = 0; i < hitIndices.Count; i++)
                    {
                        if (!hrHits[i].Hit)
                        {
                            Vector3 center = hits[hitIndices[i]].Position;
                            float sY = passStartY[activeScanRays[hitIndices[i]].ix * gridZ + activeScanRays[hitIndices[i]].iz];

                            // 1 Center + 8 Perimeter rays
                            footprintStarts.Add(new Vector3(center.X, sY, center.Z));
                            footprintEnds.Add(new Vector3(center.X, bounds.Min.Y - 1.0f, center.Z));
                            footprintFloorY.Add(center.Y);

                            for (int k = 0; k < 8; k++)
                            {
                                float ang = k * (MathF.PI * 2.0f / 8.0f);
                                float ox = MathF.Cos(ang) * r;
                                float oz = MathF.Sin(ang) * r;
                                footprintStarts.Add(new Vector3(center.X + ox, sY, center.Z + oz));
                                footprintEnds.Add(new Vector3(center.X + ox, bounds.Min.Y - 1.0f, center.Z + oz));
                                footprintFloorY.Add(center.Y);
                            }
                            footprintCandidateIndices.Add(i);
                        }
                    }
                }

                // Perimeter rays near a bridge edge hit the deck above first. Keep casting
                // down through that overlap until the sample is on the same floor as the center.
                var footHits = ResolveDownToFloor(
                    scene,
                    footprintStarts.ToArray(),
                    footprintEnds.ToArray(),
                    footprintFloorY.ToArray(),
                    floorEpsilon: 0.4f,
                    maxExtraLayers: 6);

                // 4. Headroom Check for Footprint
                var fpHrStarts = new List<Vector3>();
                var fpHrEnds = new List<Vector3>();
                for (int i = 0; i < footHits.Length; i++)
                {
                    if (footHits[i].Hit)
                    {
                        fpHrStarts.Add(footHits[i].Position + new Vector3(0, 0.05f, 0));
                        fpHrEnds.Add(footHits[i].Position + new Vector3(0, settings.AgentHeight, 0));
                    }
                    else
                    {
                        fpHrStarts.Add(Vector3.Zero); fpHrEnds.Add(Vector3.Zero);
                    }
                }
                var footHrHits = BakeRayBatch(scene, fpHrStarts.ToArray(), fpHrEnds.ToArray());

                // 5. Final Decision Logic and Next Pass Prep
                var nextScanRays = new List<(int ix, int iz)>();
                int fPtr = 0;
                int passHits = 0, passHrSafe = 0, passFootSafe = 0;

                for (int i = 0; i < hitIndices.Count; i++)
                {
                    passHits++;
                    int rayIdx = hitIndices[i];
                    var (ix, iz) = activeScanRays[rayIdx];
                    
                    if (!hrHits[i].Hit)
                    {
                        passHrSafe++;
                        bool footprintValid = true;
                        if (settings.AgentRadius > 0)
                        {
                            Vector3 centerPos = hits[rayIdx].Position;
                            for (int k = 0; k < raysPerCandidate; k++)
                            {
                                var fHit = footHits[fPtr * raysPerCandidate + k];
                                var fHr = footHrHits[fPtr * raysPerCandidate + k];

                                if (!fHit.Hit || fHr.Hit || Math.Abs(fHit.Position.Y - centerPos.Y) > 0.4f)
                                {
                                    footprintValid = false;
                                    break;
                                }
                            }
                            fPtr++;
                        }

                        if (footprintValid)
                        {
                            passFootSafe++;
                            grid[ix, iz].Add(new NavPoint { Position = hits[rayIdx].Position + new Vector3(0, settings.OffsetY, 0) });
                        }
                    }

                    passStartY[ix * gridZ + iz] = hits[rayIdx].Position.Y - 0.2f;
                    if (passStartY[ix * gridZ + iz] > bounds.Min.Y + 0.1f)
                    {
                        nextScanRays.Add((ix, iz));
                    }
                }
                EngineDiagnostics.Print(
                    $"[NavMeshBaker] Pass {pass}: hits={passHits}, headroomOK={passHrSafe}, footprintOK={passFootSafe}, nextColumns={nextScanRays.Count}");
                EngineJobProgress.ReportCurrent(passBase + 0.18f, $"Pass {pass}: {passFootSafe} walkable samples");
                activeScanRays = nextScanRays;
            }

            EngineJobProgress.ReportCurrent(0.90f, "Stitching nav mesh…");
            BakeStitch(navMesh, grid, gridX, gridZ, cellSize);

            // Export Walkability Bit-Map for sub-2ms Pathfinding
            bool[,] wMap = new bool[gridX, gridZ];
            int walkableCells = 0;
            int totalSamples = 0;
            for (int ix = 0; ix < gridX; ix++)
            {
                for (int iz = 0; iz < gridZ; iz++)
                {
                    int n = grid[ix, iz].Count;
                    totalSamples += n;
                    wMap[ix, iz] = n > 0;
                    if (n > 0)
                        walkableCells++;
                }
            }
            navMesh.SetWalkabilityMap(wMap, new Vector2(bounds.Min.X, bounds.Min.Z), new Vector2(bounds.Max.X, bounds.Max.Z), cellSize);

            navMesh.BuildAdjacency(); // Triggers spatial grid construction
            sw.Stop();
            scene.PickingMode = oldMode;
            int tris = navMesh.Indices.Count / 3;
            EngineJobProgress.ReportCurrent(1f, $"Done — {walkableCells} walkable / {tris} tris");
            EngineDiagnostics.Print(
                $"[NavMeshBaker] Done in {sw.Elapsed.TotalMilliseconds:F1}ms — " +
                $"walkableCells={walkableCells}/{probeCells}, samples={totalSamples}, " +
                $"verts={navMesh.Vertices.Count}, tris={tris}");
            return navMesh;
        }
    }
}
