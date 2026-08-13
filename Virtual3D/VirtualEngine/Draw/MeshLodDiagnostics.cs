using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using OpenTK.Mathematics;
using Virtual3D.Core;

namespace Virtual3D.Draw
{
    public static class MeshLodDiagnostics
    {
        public static bool Enabled { get; set; } = false;

        public static string LogFilePath { get; private set; } = string.Empty;

        private static readonly object Lock = new();
        private static StreamWriter? _writer;
        private static bool _sessionStarted;
        private static readonly HashSet<int> _loggedPrewarmMeshes = new();
        private static readonly Dictionary<int, int> _lastLoggedRuntimeLod = new();
        private static readonly Dictionary<int, DateTime> _lastRuntimeHeartbeat = new();
        private static TimeSpan RuntimeHeartbeatInterval = TimeSpan.FromSeconds(2);

        public static void BeginSession()
        {
            if (!Enabled)
                return;

            lock (Lock)
            {
                CloseWriterUnlocked();

                try
                {
                    string logDir = ResolveLogDirectory();
                    Directory.CreateDirectory(logDir);
                    LogFilePath = Path.Combine(logDir, "mesh_lod_diagnostic.txt");

                    _writer = new StreamWriter(LogFilePath, append: false, Encoding.UTF8)
                    {
                        AutoFlush = true
                    };
                }
                catch (IOException)
                {
                    Enabled = false;
                    _sessionStarted = false;
                    return;
                }

                _sessionStarted = true;
                _loggedPrewarmMeshes.Clear();
                _lastLoggedRuntimeLod.Clear();
                _lastRuntimeHeartbeat.Clear();

                WriteLineUnlocked("=== Mesh LOD diagnostic log ===");
                WriteLineUnlocked($"Started: {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}");
                WriteLineUnlocked($"Log file: {LogFilePath}");
                WriteLineUnlocked($"ProjectPath: {GameManager.ProjectPath ?? "(null)"}");
                WriteLineUnlocked($"Engine mode: {ProjectInfo.Mode}");
                WriteLineUnlocked($"MeshLodEnabled: {GameRenderer.MeshLodEnabled}");
                WriteLineUnlocked($"MeshOptNative.IsAvailable: {MeshOptNative.IsAvailable}");
                WriteLineUnlocked($"NativeModelCache version: 17");
                WriteLineUnlocked(string.Empty);
            }
        }

        public static void LogGeneration(string stage, Mesh mesh, string details)
        {
            if (!Enabled)
                return;

            EnsureSession();
            Write("GENERATION", $"[{stage}] mesh_id={mesh.MeshId} tris={mesh.TriangleCount} | {details}");
        }

        public static void LogGeneration(string stage, int meshId, string details)
        {
            if (!Enabled)
                return;

            EnsureSession();
            Write("GENERATION", $"[{stage}] mesh_id={meshId} | {details}");
        }

        public static void LogSimplifyStep(
            int sourceMeshId,
            int passIndex,
            float targetRatio,
            uint targetIndexCount,
            int inputIndexCount,
            string method,
            uint outputIndexCount,
            float resultError,
            bool success,
            string? note = null)
        {
            if (!Enabled)
                return;

            EnsureSession();
            string suffix = string.IsNullOrEmpty(note) ? string.Empty : $" | {note}";
            Write(
                "GENERATION",
                $"[SIMPLIFY] source_mesh_id={sourceMeshId} pass={passIndex} target_ratio={targetRatio:P0} " +
                $"input_indices={inputIndexCount} target_indices={targetIndexCount} method={method} " +
                $"output_indices={outputIndexCount} result_error={resultError:F6} success={success}{suffix}");
        }

        public static void LogLodGroupBuilt(Mesh sourceMesh, MeshLodGroup group)
        {
            if (!Enabled)
                return;

            EnsureSession();
            var sb = new StringBuilder();
            sb.Append($"[BUILT] source_mesh_id={sourceMesh.MeshId} levels={group.LevelCount} ");
            sb.Append($"stored_reference_extent={group.BoundingRadius:F4} thresholds=[{string.Join(", ", group.DistanceThresholds)}]");
            Write("GENERATION", sb.ToString());

            for (int i = 0; i < group.Levels.Length; i++)
            {
                Mesh level = group.Levels[i];
                Write(
                    "GENERATION",
                    $"  level[{i}] mesh_id={level.MeshId} tris={level.TriangleCount} verts={level.VertexCount} " +
                    $"same_ref_as_lod0={(ReferenceEquals(level, sourceMesh) ? "yes" : "no")}");
            }
        }

        public static void LogLodGroupInvalid(Mesh sourceMesh, MeshLodGroup group, string reason)
        {
            if (!Enabled)
                return;

            EnsureSession();
            Write("GENERATION", $"[INVALID] mesh_id={sourceMesh.MeshId} reason={reason}");
            for (int i = 0; i < group.Levels.Length; i++)
            {
                Mesh level = group.Levels[i];
                Write("GENERATION", $"  level[{i}] mesh_id={level.MeshId} tris={level.TriangleCount}");
            }
        }

        public static void LogCacheLoad(Mesh mesh, string source, bool rebuilt)
        {
            if (!Enabled)
                return;

            EnsureSession();
            int levels = mesh.LodGroup?.LevelCount ?? 0;
            Write("GENERATION", $"[CACHE] source={source} mesh_id={mesh.MeshId} lod_levels={levels} rebuilt={rebuilt}");
            if (mesh.LodGroup != null)
                LogLodGroupBuilt(mesh, mesh.LodGroup);
        }

        public static void LogPrewarm(Mesh sourceMesh, IReadOnlyList<(int levelIndex, Mesh mesh, uint gpuIndex, bool registered)> levels)
        {
            if (!Enabled)
                return;

            if (!_loggedPrewarmMeshes.Add(sourceMesh.MeshId))
                return;

            EnsureSession();
            Write("PREWARM", $"source_mesh_id={sourceMesh.MeshId} level_count={levels.Count}");
            foreach (var (levelIndex, mesh, gpuIndex, registered) in levels)
            {
                Write(
                    "PREWARM",
                    $"  level[{levelIndex}] mesh_id={mesh.MeshId} tris={mesh.TriangleCount} gpu_idx={gpuIndex} registered={(registered ? "yes" : "NO")}");
            }
        }

        public static void LogRuntimeSelection(
            int sourceMeshId,
            int entityIdx,
            LodSelectionInfo selection,
            int requestedLevel,
            int registeredLevel,
            Mesh drawnMesh,
            bool fallbackUsed,
            string resolveRebuildMode,
            int reportedTriangleTotal)
        {
            if (!Enabled)
                return;

            bool levelChanged = !_lastLoggedRuntimeLod.TryGetValue(sourceMeshId, out int prev) || prev != registeredLevel;
            bool heartbeatDue = !_lastRuntimeHeartbeat.TryGetValue(sourceMeshId, out DateTime lastHeartbeat)
                || DateTime.UtcNow - lastHeartbeat >= RuntimeHeartbeatInterval;

            if (!levelChanged && !fallbackUsed && !heartbeatDue)
                return;

            _lastLoggedRuntimeLod[sourceMeshId] = registeredLevel;
            _lastRuntimeHeartbeat[sourceMeshId] = DateTime.UtcNow;

            EnsureSession();
            Write(
                "RUNTIME",
                $"mesh_id={sourceMeshId} entity={entityIdx} requested_lod={requestedLevel} active_lod={registeredLevel} " +
                $"fallback={(fallbackUsed ? "YES" : "no")} rebuild={resolveRebuildMode} overlay_tris={reportedTriangleTotal}");

            Write(
                "RUNTIME",
                $"  drawn mesh_id={drawnMesh.MeshId} tris={drawnMesh.TriangleCount} " +
                $"dist_bounds={selection.DistBeyondBounds:F3} norm_dist={selection.NormalizedDistance:F3} " +
                $"ref_extent={selection.ReferenceExtent:F3} dist_center={selection.DistToCenter:F3} " +
                $"world_bounds_min=({selection.WorldBoundsMin.X:F2},{selection.WorldBoundsMin.Y:F2},{selection.WorldBoundsMin.Z:F2}) " +
                $"world_bounds_max=({selection.WorldBoundsMax.X:F2},{selection.WorldBoundsMax.Y:F2},{selection.WorldBoundsMax.Z:F2}) " +
                $"camera=({selection.CameraWorldPos.X:F2},{selection.CameraWorldPos.Y:F2},{selection.CameraWorldPos.Z:F2})");
        }

        private static DateTime _lastResolveLogTime = DateTime.MinValue;

        public static void LogResolveBuffer(string mode, int instanceCount, int reportedTris, int maxLodIndex, int maxLodLevels)
        {
            if (!Enabled)
                return;

            if (DateTime.UtcNow - _lastResolveLogTime < TimeSpan.FromSeconds(1))
                return;

            _lastResolveLogTime = DateTime.UtcNow;
            EnsureSession();
            Write(
                "RUNTIME",
                $"[RESOLVE] mode={mode} instances={instanceCount} reported_tris={reportedTris} max_active_lod={maxLodIndex} max_levels={maxLodLevels}");
        }

        public static void Flush()
        {
            lock (Lock)
            {
                _writer?.Flush();
            }
        }

        private static string ResolveLogDirectory()
        {
            if (!string.IsNullOrEmpty(GameManager.ProjectPath))
                return Path.Combine(GameManager.ProjectPath, "Logs");

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "YGame",
                "Logs");
        }

        private static void EnsureSession()
        {
            if (_sessionStarted)
                return;

            BeginSession();
        }

        private static void Write(string section, string message)
        {
            lock (Lock)
            {
                if (_writer == null)
                    return;

                WriteLineUnlocked($"[{section}] {DateTime.Now:HH:mm:ss.fff} {message}");
            }
        }

        private static void WriteLineUnlocked(string line)
        {
            _writer?.WriteLine(line);
        }

        private static void CloseWriterUnlocked()
        {
            _writer?.Dispose();
            _writer = null;
            _sessionStarted = false;
        }
    }

    public readonly struct LodSelectionInfo
    {
        public int LevelIndex { get; init; }
        public Vector3 WorldCenter { get; init; }
        public Vector3 WorldBoundsMin { get; init; }
        public Vector3 WorldBoundsMax { get; init; }
        public Vector3 CameraWorldPos { get; init; }
        public float DistToCenter { get; init; }
        public float DistBeyondBounds { get; init; }
        public float SurfaceDistance { get; init; }
        public float NormalizedDistance { get; init; }
        public float ReferenceExtent { get; init; }
        public float WorldRadius { get; init; }
        public float LocalRadius { get; init; }
    }
}
