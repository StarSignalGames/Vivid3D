using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using OpenTK.Mathematics;
using Virtual3D.Core;

namespace Virtual3D.World
{
    /// <summary>
    /// Navigation sidecar I/O. Large meshes use a compact binary layout (magic <c>V3DN</c>)
    /// — modern engines avoid JSON for dense float arrays (often 10–40× faster load).
    /// Legacy pretty-printed JSON is still accepted and auto-upgraded on load.
    /// Binary v3 optionally stores the walkability bitmap so load skips geometry rebuild.
    /// </summary>
    public static class NavigationSerializer
    {
        public const int CurrentVersion = 3;
        public const int MinBinaryVersion = 2;
        private static readonly byte[] BinaryMagic = Encoding.ASCII.GetBytes("V3DN");

        public class NavigationData
        {
            public int Version { get; set; } = CurrentVersion;
            public NavMeshSettingsData BakeSettings { get; set; } = new();
            public List<Vector3Data> Vertices { get; set; } = new();
            public List<uint> Indices { get; set; } = new();
            public List<InfluenceData> Influences { get; set; } = new();
            public WalkabilityData? Walkability { get; set; }
        }

        public class WalkabilityData
        {
            public float CellSize { get; set; } = 0.5f;
            public float MinX { get; set; }
            public float MinZ { get; set; }
            public float MaxX { get; set; }
            public float MaxZ { get; set; }
            public int Width { get; set; }
            public int Height { get; set; }
            /// <summary>Row-major packed bits (Width×Height), LSB first within each byte.</summary>
            public byte[] Bits { get; set; } = Array.Empty<byte>();
        }

        public class NavMeshSettingsData
        {
            public float CellSize { get; set; } = 0.5f;
            public float AgentHeight { get; set; } = 2.0f;
            public float AgentRadius { get; set; } = 0.5f;
            public float MaxSlope { get; set; } = 45.0f;
            public bool UseGPU { get; set; } = true;
            public float OffsetY { get; set; } = 0.05f;
            public float MaxClimb { get; set; } = 0.35f;
            public int MinRegionCells { get; set; } = 0;
            public float MaxLowObstacleHeight { get; set; } = 0.55f;

            public static NavMeshSettingsData FromSettings(NavMeshSettings settings) => new()
            {
                CellSize = settings.CellSize,
                AgentHeight = settings.AgentHeight,
                AgentRadius = settings.AgentRadius,
                MaxSlope = settings.MaxSlope,
                UseGPU = settings.UseGPU,
                OffsetY = settings.OffsetY,
                MaxClimb = settings.MaxClimb,
                MinRegionCells = settings.MinRegionCells,
                MaxLowObstacleHeight = settings.MaxLowObstacleHeight
            };

            public void ApplyTo(NavMeshSettings settings)
            {
                settings.CellSize = CellSize;
                settings.AgentHeight = AgentHeight;
                settings.AgentRadius = AgentRadius;
                settings.MaxSlope = MaxSlope;
                settings.UseGPU = UseGPU;
                settings.OffsetY = OffsetY;
                if (MaxClimb > 0f)
                    settings.MaxClimb = MaxClimb;
                settings.MinRegionCells = MinRegionCells;
                if (MaxLowObstacleHeight > 0f)
                    settings.MaxLowObstacleHeight = MaxLowObstacleHeight;
            }
        }

        public class Vector3Data
        {
            public float X { get; set; }
            public float Y { get; set; }
            public float Z { get; set; }

            public Vector3Data() { }

            public Vector3Data(Vector3 v)
            {
                X = v.X;
                Y = v.Y;
                Z = v.Z;
            }

            public Vector3 ToVector3() => new(X, Y, Z);
        }

        public class InfluenceData
        {
            public Vector3Data Position { get; set; } = new();
            public float Radius { get; set; } = 5.0f;
            public float Strength { get; set; } = 1.0f;
        }

        public static NavigationData FromGraph(GameGraph graph, NavMeshSettings? settings = null)
        {
            var data = new NavigationData { Version = CurrentVersion };
            if (settings != null)
                data.BakeSettings = NavMeshSettingsData.FromSettings(settings);

            if (graph.NavMesh == null)
                return data;

            var nav = graph.NavMesh;
            data.Vertices.Capacity = nav.Vertices.Count;
            foreach (var vertex in nav.Vertices)
                data.Vertices.Add(new Vector3Data(vertex));

            data.Indices.AddRange(nav.Indices);
            data.Walkability = CaptureWalkability(nav);

            foreach (var influence in graph.Influences)
            {
                data.Influences.Add(new InfluenceData
                {
                    Position = new Vector3Data(influence.Position),
                    Radius = influence.Radius,
                    Strength = influence.Strength
                });
            }

            return data;
        }

        public static bool ApplyToGraph(GameGraph graph, NavigationData data)
        {
            if (data.Vertices.Count == 0 || data.Indices.Count == 0)
            {
                graph.NavMesh = null;
                graph.Influences.Clear();
                return false;
            }

            var sw = Stopwatch.StartNew();
            var navMesh = new NavMesh();
            navMesh.Vertices.Capacity = data.Vertices.Count;
            for (int i = 0; i < data.Vertices.Count; i++)
                navMesh.Vertices.Add(data.Vertices[i].ToVector3());

            navMesh.Indices.Capacity = data.Indices.Count;
            navMesh.Indices.AddRange(data.Indices);

            // Prefer baked walkability (binary v3). Skip BuildAdjacency on load —
            // grid A* does not need it; vertex adjacency is built lazily if needed.
            if (TryApplyWalkability(navMesh, data.Walkability))
            {
                // Spatial grids for FindClosestVertex still useful for debug/snap.
                navMesh.BuildSpatialGrid();
            }
            else
            {
                navMesh.BuildAdjacency();
                navMesh.EnsureWalkability(data.BakeSettings?.CellSize ?? 0.5f);
            }

            float climb = data.BakeSettings?.MaxClimb ?? 0f;
            navMesh.MaxClimb = climb > 0f ? climb : 0.35f;

            graph.NavMesh = navMesh;
            graph.Influences.Clear();
            foreach (var influence in data.Influences)
            {
                graph.Influences.Add(new NavInfluence(
                    influence.Position.ToVector3(),
                    influence.Radius,
                    influence.Strength));
            }

            Console.WriteLine(
                $"[NavigationSerializer] Applied nav mesh verts={navMesh.Vertices.Count} " +
                $"tris={navMesh.Indices.Count / 3} walk={(navMesh.HasWalkabilityMap ? "cached" : "rebuilt")} " +
                $"in {sw.Elapsed.TotalMilliseconds:F1}ms");
            return true;
        }

        public static string Serialize(NavigationData data)
        {
            var options = new JsonSerializerOptions
            {
                WriteIndented = false,
                PropertyNameCaseInsensitive = true
            };
            return JsonSerializer.Serialize(data, options);
        }

        public static NavigationData? Deserialize(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;

            try
            {
                var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                var data = JsonSerializer.Deserialize<NavigationData>(json, options);
                if (data == null)
                    return null;

                data.BakeSettings ??= new NavMeshSettingsData();
                data.Vertices ??= new List<Vector3Data>();
                data.Indices ??= new List<uint>();
                data.Influences ??= new List<InfluenceData>();
                return data;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[NavigationSerializer] Deserialize error: {ex.Message}");
                return null;
            }
        }

        public static void SaveToFile(string path, GameGraph graph, NavMeshSettings? settings = null)
        {
            var data = FromGraph(graph, settings);
            string dir = Path.GetDirectoryName(path) ?? "";
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            WriteBinary(path, data);
        }

        public static NavigationData? LoadFromPath(string path)
        {
            byte[]? bytes = ResourceManager.LoadNavigationBytes(path);
            if (bytes == null || bytes.Length == 0)
                return null;

            var sw = Stopwatch.StartNew();
            NavigationData? data;

            if (IsBinary(bytes))
            {
                data = ReadBinary(bytes);
                Console.WriteLine(
                    $"[NavigationSerializer] Binary load {bytes.Length / 1024f:F0}KB → " +
                    $"verts={data?.Vertices.Count ?? 0} in {sw.Elapsed.TotalMilliseconds:F1}ms");
            }
            else
            {
                string json = Encoding.UTF8.GetString(bytes);
                data = Deserialize(json);
                Console.WriteLine(
                    $"[NavigationSerializer] JSON load {bytes.Length / 1024f:F0}KB → " +
                    $"verts={data?.Vertices.Count ?? 0} in {sw.Elapsed.TotalMilliseconds:F1}ms");
            }

            return data;
        }

        /// <summary>
        /// After ApplyToGraph, rewrite disk sidecar as binary V3DN with walkability when the
        /// source was JSON or an older binary without a bitmap (one-time upgrade).
        /// </summary>
        public static void PersistBinaryUpgradeIfNeeded(string path, GameGraph graph, NavigationData data)
        {
            if (graph.NavMesh == null || !graph.NavMesh.HasWalkabilityMap)
                return;
            if (data.Walkability != null && data.Version >= CurrentVersion)
                return;

            string? disk = ResourceManager.ResolveNavigationDiskPath(path);
            if (string.IsNullOrEmpty(disk))
                return;

            try
            {
                data.Version = CurrentVersion;
                data.Walkability = CaptureWalkability(graph.NavMesh);
                WriteBinary(disk, data);
                Console.WriteLine($"[NavigationSerializer] Upgraded '{disk}' to binary V3DN v{CurrentVersion} (with walkability).");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[NavigationSerializer] Binary upgrade skipped: {ex.Message}");
            }
        }

        public static bool IsBinary(ReadOnlySpan<byte> bytes)
            => bytes.Length >= 4
               && bytes[0] == BinaryMagic[0]
               && bytes[1] == BinaryMagic[1]
               && bytes[2] == BinaryMagic[2]
               && bytes[3] == BinaryMagic[3];

        public static void WriteBinary(string path, NavigationData data)
        {
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 256);
            using var bw = new BinaryWriter(fs);
            bw.Write(BinaryMagic);
            bw.Write(CurrentVersion);

            var s = data.BakeSettings ?? new NavMeshSettingsData();
            bw.Write(s.CellSize);
            bw.Write(s.AgentHeight);
            bw.Write(s.AgentRadius);
            bw.Write(s.MaxSlope);
            bw.Write(s.UseGPU);
            bw.Write(s.OffsetY);

            int vCount = data.Vertices?.Count ?? 0;
            bw.Write(vCount);
            for (int i = 0; i < vCount; i++)
            {
                var v = data.Vertices![i];
                bw.Write(v.X);
                bw.Write(v.Y);
                bw.Write(v.Z);
            }

            int iCount = data.Indices?.Count ?? 0;
            bw.Write(iCount);
            for (int i = 0; i < iCount; i++)
                bw.Write(data.Indices![i]);

            int infCount = data.Influences?.Count ?? 0;
            bw.Write(infCount);
            for (int i = 0; i < infCount; i++)
            {
                var inf = data.Influences![i];
                bw.Write(inf.Position?.X ?? 0f);
                bw.Write(inf.Position?.Y ?? 0f);
                bw.Write(inf.Position?.Z ?? 0f);
                bw.Write(inf.Radius);
                bw.Write(inf.Strength);
            }

            var walk = data.Walkability;
            bool hasWalk = walk != null && walk.Width > 0 && walk.Height > 0 && walk.Bits != null && walk.Bits.Length > 0;
            bw.Write(hasWalk);
            if (hasWalk)
            {
                bw.Write(walk!.CellSize);
                bw.Write(walk.MinX);
                bw.Write(walk.MinZ);
                bw.Write(walk.MaxX);
                bw.Write(walk.MaxZ);
                bw.Write(walk.Width);
                bw.Write(walk.Height);
                bw.Write(walk.Bits.Length);
                bw.Write(walk.Bits);
            }
        }

        public static NavigationData? ReadBinary(byte[] bytes)
        {
            try
            {
                using var ms = new MemoryStream(bytes, writable: false);
                using var br = new BinaryReader(ms);
                Span<byte> magic = stackalloc byte[4];
                if (br.Read(magic) != 4 || !IsBinary(magic))
                    return null;

                int version = br.ReadInt32();
                if (version < MinBinaryVersion || version > CurrentVersion)
                {
                    Console.WriteLine($"[NavigationSerializer] Unsupported binary version {version}");
                    return null;
                }

                var data = new NavigationData { Version = version };
                data.BakeSettings = new NavMeshSettingsData
                {
                    CellSize = br.ReadSingle(),
                    AgentHeight = br.ReadSingle(),
                    AgentRadius = br.ReadSingle(),
                    MaxSlope = br.ReadSingle(),
                    UseGPU = br.ReadBoolean(),
                    OffsetY = br.ReadSingle()
                };

                int vCount = br.ReadInt32();
                if (vCount < 0 || vCount > 50_000_000)
                    return null;
                data.Vertices = new List<Vector3Data>(vCount);
                for (int i = 0; i < vCount; i++)
                {
                    data.Vertices.Add(new Vector3Data
                    {
                        X = br.ReadSingle(),
                        Y = br.ReadSingle(),
                        Z = br.ReadSingle()
                    });
                }

                int iCount = br.ReadInt32();
                if (iCount < 0 || iCount > 200_000_000)
                    return null;
                data.Indices = new List<uint>(iCount);
                for (int i = 0; i < iCount; i++)
                    data.Indices.Add(br.ReadUInt32());

                int infCount = br.ReadInt32();
                data.Influences = new List<InfluenceData>(Math.Max(0, infCount));
                for (int i = 0; i < infCount; i++)
                {
                    data.Influences.Add(new InfluenceData
                    {
                        Position = new Vector3Data
                        {
                            X = br.ReadSingle(),
                            Y = br.ReadSingle(),
                            Z = br.ReadSingle()
                        },
                        Radius = br.ReadSingle(),
                        Strength = br.ReadSingle()
                    });
                }

                // v3+: optional walkability trailer. v2 files end here.
                if (version >= 3 && ms.Position < ms.Length)
                {
                    bool hasWalk = br.ReadBoolean();
                    if (hasWalk)
                    {
                        var walk = new WalkabilityData
                        {
                            CellSize = br.ReadSingle(),
                            MinX = br.ReadSingle(),
                            MinZ = br.ReadSingle(),
                            MaxX = br.ReadSingle(),
                            MaxZ = br.ReadSingle(),
                            Width = br.ReadInt32(),
                            Height = br.ReadInt32()
                        };
                        int bitLen = br.ReadInt32();
                        if (bitLen > 0 && bitLen <= 64 * 1024 * 1024)
                            walk.Bits = br.ReadBytes(bitLen);
                        data.Walkability = walk;
                    }
                }

                return data;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[NavigationSerializer] Binary read error: {ex.Message}");
                return null;
            }
        }

        private static WalkabilityData? CaptureWalkability(NavMesh nav)
        {
            if (!nav.TryGetWalkabilitySnapshot(out var map, out var min, out var max, out float cellSize))
                return null;

            int w = map.GetLength(0);
            int h = map.GetLength(1);
            if (w <= 0 || h <= 0)
                return null;

            int bitsNeeded = w * h;
            var bits = new byte[(bitsNeeded + 7) / 8];
            int idx = 0;
            for (int z = 0; z < h; z++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (map[x, z])
                        bits[idx >> 3] |= (byte)(1 << (idx & 7));
                    idx++;
                }
            }

            return new WalkabilityData
            {
                CellSize = cellSize,
                MinX = min.X,
                MinZ = min.Y,
                MaxX = max.X,
                MaxZ = max.Y,
                Width = w,
                Height = h,
                Bits = bits
            };
        }

        private static bool TryApplyWalkability(NavMesh nav, WalkabilityData? walk)
        {
            if (walk == null || walk.Width <= 0 || walk.Height <= 0 || walk.Bits == null || walk.Bits.Length == 0)
                return false;

            int w = walk.Width;
            int h = walk.Height;
            var map = new bool[w, h];
            int idx = 0;
            int total = w * h;
            for (int z = 0; z < h; z++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (idx < total)
                    {
                        int bi = idx >> 3;
                        if (bi < walk.Bits.Length && (walk.Bits[bi] & (1 << (idx & 7))) != 0)
                            map[x, z] = true;
                    }
                    idx++;
                }
            }

            nav.SetWalkabilityMap(
                map,
                new Vector2(walk.MinX, walk.MinZ),
                new Vector2(walk.MaxX, walk.MaxZ),
                walk.CellSize);
            return true;
        }
    }
}
