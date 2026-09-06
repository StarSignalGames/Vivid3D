using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.World;
using VirtualEditor.Localization;

namespace VirtualEditor
{
    /// <summary>
    /// World-space scene annotations (Scene Draw mode). Strokes are triangle meshes
    /// that stay where they were drawn; they are not scene-graph nodes.
    /// </summary>
    public static class SceneNotes
    {
        public const float SurfaceMaxDistance = 2f;
        public const float CameraPlaneDistance = 1f;
        public const float BrushPixels = 8f;
        private const int CapSegments = 12;
        private const float NormalBias = 0.004f;
        private static readonly Vector4 NoteColor = new(1f, 0.05f, 0.05f, 1f);

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        };

        public sealed class Sample
        {
            public Vector3 Position;
            public Vector3 Normal;
            public float HalfWidth;
        }

        public sealed class Stroke
        {
            public List<Sample> Samples { get; } = new();
        }

        private static readonly List<Stroke> _strokes = new();
        private static Stroke? _active;
        private static Mesh? _mesh;
        private static bool _meshDirty = true;

        public static bool HasContent =>
            _strokes.Count > 0 || (_active != null && _active.Samples.Count > 0);

        public static Mesh? GetViewportMesh()
        {
            if (ProjectInfo.CurrentRunMode == RunMode.Playing)
                return null;
            EnsureMesh();
            return _mesh;
        }

        public static void Reset()
        {
            _strokes.Clear();
            _active = null;
            _meshDirty = true;
            DisposeMesh();
        }

        public static void BeginStroke()
        {
            _active = new Stroke();
            _meshDirty = true;
        }

        public static bool HasActiveStroke => _active != null;

        public static void AddSample(Vector3 position, Vector3 normal, float halfWidth)
        {
            if (_active == null)
                BeginStroke();

            Vector3 n = normal.LengthSquared > 1e-10f ? normal.Normalized() : Vector3.UnitY;
            Vector3 pos = position + n * NormalBias;
            float hw = MathF.Max(halfWidth, 1e-4f);

            if (_active!.Samples.Count > 0)
            {
                var last = _active.Samples[^1];
                if ((last.Position - pos).LengthSquared < 1e-12f)
                    return;
            }

            _active.Samples.Add(new Sample
            {
                Position = pos,
                Normal = n,
                HalfWidth = hw
            });
            _meshDirty = true;
        }

        /// <summary>Commits the in-progress stroke and records undo. No-op if empty.</summary>
        public static void EndStroke()
        {
            if (_active == null)
                return;

            var stroke = _active;
            _active = null;
            _meshDirty = true;

            if (stroke.Samples.Count == 0)
                return;

            AddCommittedStroke(stroke);
            HistoryManager.PushExecuted(new DrawNotesStrokeCommand(stroke));
        }

        public static void ClearWithUndo()
        {
            if (_active != null)
            {
                if (_active.Samples.Count > 0)
                    AddCommittedStroke(_active);
                _active = null;
                _meshDirty = true;
            }

            if (_strokes.Count == 0)
                return;

            HistoryManager.Push(new ClearNotesCommand());
        }

        public static void SaveSidecar(string scenePath)
        {
            if (string.IsNullOrWhiteSpace(scenePath))
                return;

            string notesPath = GetNotesPath(scenePath);
            try
            {
                if (_strokes.Count == 0)
                {
                    if (File.Exists(notesPath))
                        File.Delete(notesPath);
                    return;
                }

                string? dir = Path.GetDirectoryName(notesPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                File.WriteAllText(notesPath, Serialize());
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SceneNotes] Save failed: {ex.Message}");
            }
        }

        public static void LoadSidecar(string scenePath)
        {
            Reset();
            if (string.IsNullOrWhiteSpace(scenePath))
                return;

            string notesPath = GetNotesPath(scenePath);
            if (!File.Exists(notesPath))
                return;

            try
            {
                Deserialize(File.ReadAllText(notesPath));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SceneNotes] Load failed: {ex.Message}");
                Reset();
            }
        }

        public static string GetNotesPath(string scenePath)
        {
            string absolute = Virtual3D.Core.ResourceManager.ResolveWritablePath(scenePath);
            return Path.ChangeExtension(absolute, ".notes");
        }

        public static float WorldHalfWidth(CameraComponent camera, float distance, float viewportHeight)
        {
            float fov = MathHelper.DegreesToRadians(MathF.Max(camera.FieldOfView, 1f));
            float worldPerPixel = (2f * MathF.Max(distance, 0.05f) * MathF.Tan(fov * 0.5f))
                / MathF.Max(viewportHeight, 1f);
            return BrushPixels * 0.5f * worldPerPixel;
        }

        internal static void AddCommittedStroke(Stroke stroke)
        {
            if (stroke.Samples.Count == 0)
                return;
            if (!_strokes.Contains(stroke))
                _strokes.Add(stroke);
            _meshDirty = true;
        }

        internal static void RemoveCommittedStroke(Stroke stroke)
        {
            _strokes.Remove(stroke);
            _meshDirty = true;
        }

        internal static List<Stroke> CopyCommitted() => new(_strokes);

        internal static void ReplaceCommitted(List<Stroke> strokes)
        {
            _strokes.Clear();
            _strokes.AddRange(strokes);
            _active = null;
            _meshDirty = true;
        }

        private static string Serialize()
        {
            var file = new NotesFile { Version = 1 };
            foreach (var stroke in _strokes)
            {
                var dto = new StrokeDto();
                foreach (var s in stroke.Samples)
                {
                    dto.Samples.Add(new SampleDto
                    {
                        P = new[] { s.Position.X, s.Position.Y, s.Position.Z },
                        N = new[] { s.Normal.X, s.Normal.Y, s.Normal.Z },
                        W = s.HalfWidth
                    });
                }
                file.Strokes.Add(dto);
            }
            return JsonSerializer.Serialize(file, JsonOptions);
        }

        private static void Deserialize(string json)
        {
            var file = JsonSerializer.Deserialize<NotesFile>(json, JsonOptions);
            if (file?.Strokes == null)
                return;

            foreach (var dto in file.Strokes)
            {
                if (dto.Samples == null || dto.Samples.Count == 0)
                    continue;
                var stroke = new Stroke();
                foreach (var s in dto.Samples)
                {
                    if (s.P == null || s.P.Length < 3)
                        continue;
                    Vector3 n = (s.N != null && s.N.Length >= 3)
                        ? new Vector3(s.N[0], s.N[1], s.N[2])
                        : Vector3.UnitY;
                    if (n.LengthSquared < 1e-10f)
                        n = Vector3.UnitY;
                    stroke.Samples.Add(new Sample
                    {
                        Position = new Vector3(s.P[0], s.P[1], s.P[2]),
                        Normal = n.Normalized(),
                        HalfWidth = s.W > 1e-6f ? s.W : 0.01f
                    });
                }
                if (stroke.Samples.Count > 0)
                    _strokes.Add(stroke);
            }
            _meshDirty = true;
        }

        private static void EnsureMesh()
        {
            if (!_meshDirty && _mesh != null)
                return;

            var verts = new List<Vertex>(1024);
            var inds = new List<uint>(2048);
            foreach (var stroke in _strokes)
                AppendStroke(verts, inds, stroke);
            if (_active != null)
                AppendStroke(verts, inds, _active);

            DisposeMesh();
            if (verts.Count >= 3 && inds.Count >= 3)
            {
                _mesh = new Mesh(verts.ToArray(), inds.ToArray())
                {
                    ExcludeFromShadows = true
                };
            }
            _meshDirty = false;
        }

        private static void DisposeMesh()
        {
            _mesh?.Dispose();
            _mesh = null;
        }

        private static void AppendStroke(List<Vertex> verts, List<uint> inds, Stroke stroke)
        {
            var samples = stroke.Samples;
            if (samples.Count == 0)
                return;

            if (samples.Count == 1)
            {
                AppendDisk(verts, inds, samples[0]);
                return;
            }

            int n = samples.Count;
            var left = new Vector3[n];
            var right = new Vector3[n];
            Vector3 prevAcross = Vector3.Zero;

            for (int i = 0; i < n; i++)
            {
                Vector3 along;
                if (i == 0)
                    along = samples[1].Position - samples[0].Position;
                else if (i == n - 1)
                    along = samples[i].Position - samples[i - 1].Position;
                else
                    along = samples[i + 1].Position - samples[i - 1].Position;

                if (along.LengthSquared < 1e-12f)
                {
                    along = i > 0
                        ? samples[i].Position - samples[i - 1].Position
                        : samples[1].Position - samples[0].Position;
                }

                Vector3 nrm = samples[i].Normal;
                Vector3 across = Vector3.Cross(nrm, along);
                if (across.LengthSquared < 1e-10f)
                    across = Vector3.Cross(nrm, Vector3.UnitY);
                if (across.LengthSquared < 1e-10f)
                    across = Vector3.Cross(nrm, Vector3.UnitX);
                across.Normalize();

                if (prevAcross.LengthSquared > 1e-8f && Vector3.Dot(across, prevAcross) < 0f)
                    across = -across;
                prevAcross = across;

                float hw = samples[i].HalfWidth;
                left[i] = samples[i].Position - across * hw;
                right[i] = samples[i].Position + across * hw;
            }

            // Shared left/right vertices so consecutive quads are watertight.
            uint baseIdx = (uint)verts.Count;
            for (int i = 0; i < n; i++)
            {
                verts.Add(new Vertex(left[i], samples[i].Normal, Vector2.Zero, samples[i].Normal, NoteColor));
                verts.Add(new Vertex(right[i], samples[i].Normal, Vector2.Zero, samples[i].Normal, NoteColor));
            }

            for (int i = 0; i < n - 1; i++)
            {
                uint l0 = baseIdx + (uint)(i * 2);
                uint r0 = l0 + 1;
                uint l1 = l0 + 2;
                uint r1 = l0 + 3;
                inds.Add(l0);
                inds.Add(r0);
                inds.Add(r1);
                inds.Add(l0);
                inds.Add(r1);
                inds.Add(l1);
            }

            // Caps / round joins after the ribbon.
            for (int i = 0; i < n; i++)
                AppendDisk(verts, inds, samples[i]);
        }

        private static void AppendDisk(List<Vertex> verts, List<uint> inds, Sample sample)
        {
            Vector3 n = sample.Normal;
            Vector3 tangent = Vector3.Cross(n, Vector3.UnitY);
            if (tangent.LengthSquared < 1e-8f)
                tangent = Vector3.Cross(n, Vector3.UnitX);
            tangent.Normalize();
            Vector3 bitangent = Vector3.Cross(n, tangent);
            if (bitangent.LengthSquared < 1e-8f)
                return;
            bitangent.Normalize();

            uint hub = (uint)verts.Count;
            verts.Add(new Vertex(sample.Position, n, Vector2.Zero, tangent, NoteColor));
            for (int i = 0; i < CapSegments; i++)
            {
                float a = i / (float)CapSegments * MathF.PI * 2f;
                Vector3 p = sample.Position
                    + (tangent * MathF.Cos(a) + bitangent * MathF.Sin(a)) * sample.HalfWidth;
                verts.Add(new Vertex(p, n, Vector2.Zero, tangent, NoteColor));
            }

            for (int i = 0; i < CapSegments; i++)
            {
                uint a = hub + 1 + (uint)i;
                uint b = hub + 1 + (uint)((i + 1) % CapSegments);
                inds.Add(hub);
                inds.Add(a);
                inds.Add(b);
            }
        }

        private sealed class NotesFile
        {
            public int Version { get; set; } = 1;
            public List<StrokeDto> Strokes { get; set; } = new();
        }

        private sealed class StrokeDto
        {
            public List<SampleDto> Samples { get; set; } = new();
        }

        private sealed class SampleDto
        {
            public float[] P { get; set; } = Array.Empty<float>();
            public float[]? N { get; set; }
            public float W { get; set; }
        }
    }

    public sealed class DrawNotesStrokeCommand : ICommand
    {
        private readonly SceneNotes.Stroke _stroke;

        public DrawNotesStrokeCommand(SceneNotes.Stroke stroke) => _stroke = stroke;

        public string Description => Loc.T("Draw notes");

        public void Execute() => SceneNotes.AddCommittedStroke(_stroke);

        public void Undo() => SceneNotes.RemoveCommittedStroke(_stroke);
    }

    public sealed class ClearNotesCommand : ICommand
    {
        private List<SceneNotes.Stroke>? _backup;

        public string Description => Loc.T("Clear notes");

        public void Execute()
        {
            _backup = SceneNotes.CopyCommitted();
            SceneNotes.ReplaceCommitted(new List<SceneNotes.Stroke>());
        }

        public void Undo()
        {
            if (_backup != null)
                SceneNotes.ReplaceCommitted(_backup);
        }
    }
}
