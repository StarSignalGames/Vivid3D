using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.IO;
using Virtual3D.World;

namespace VirtualEditor.Docs
{
    /// <summary>
    /// Expands tutorial-meshes.json primitives and writes little-endian V3D1 v2 files.
    /// </summary>
    public static class TutorialV3dWriter
    {
        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        public static int CompileFromJson(string jsonPath, params string[] outDirs)
        {
            if (!File.Exists(jsonPath))
            {
                Console.WriteLine($"[TutorialV3d] Mesh JSON missing: {jsonPath}");
                return 0;
            }

            var catalog = JsonSerializer.Deserialize<TutorialMeshCatalog>(File.ReadAllText(jsonPath), JsonOpts);
            if (catalog?.Meshes == null || catalog.Meshes.Count == 0)
            {
                Console.WriteLine("[TutorialV3d] No meshes in catalog.");
                return 0;
            }

            int written = 0;
            foreach (var def in catalog.Meshes)
            {
                if (string.IsNullOrWhiteSpace(def.File))
                    continue;

                BuildPrimitive(def, out float[] positions, out float[] normals, out float[] uvs, out uint[] indices);
                foreach (var dir in outDirs)
                {
                    if (string.IsNullOrWhiteSpace(dir))
                        continue;
                    Directory.CreateDirectory(dir);
                    string path = Path.Combine(dir, def.File);
                    WriteV3d(path, def, positions, normals, uvs, indices);
                    Console.WriteLine($"[TutorialV3d] wrote {path}");
                    written++;
                }
            }

            return written;
        }

        public static void EnsureTutorialMeshes()
        {
            string? docsRoot = FindDocsRoot();
            string? projectRoot = ProjectInfo.CurrentProjectPath;
            if (string.IsNullOrWhiteSpace(docsRoot))
            {
                Console.WriteLine("[TutorialV3d] Could not locate docs root for tutorial-meshes.json");
                return;
            }

            string jsonPath = Path.Combine(docsRoot, "assets", "tutorials", "tutorial-meshes.json");
            var outs = new List<string> { Path.Combine(docsRoot, "assets", "tutorials", "models") };
            if (!string.IsNullOrWhiteSpace(projectRoot))
                outs.Add(Path.Combine(projectRoot, "assets", "tutorials", "models"));
            CompileFromJson(jsonPath, outs.ToArray());
            V3dSceneLoader.ClearFileAssetsCache();
        }

        private static string? FindDocsRoot()
        {
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null)
            {
                string candidate = Path.Combine(dir.FullName, "docs");
                if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "assets", "tutorials", "tutorial-meshes.json")))
                    return candidate;
                // Workspace layout: GameProjects/docs next to Virtual3D/
                string sibling = Path.Combine(dir.FullName, "..", "docs");
                try
                {
                    sibling = Path.GetFullPath(sibling);
                    if (Directory.Exists(sibling) && File.Exists(Path.Combine(sibling, "assets", "tutorials", "tutorial-meshes.json")))
                        return sibling;
                }
                catch { /* ignore */ }
                dir = dir.Parent;
            }
            // Hard fallback used by docs generators
            const string fallback = @"C:\GameProjects\docs";
            return Directory.Exists(fallback) ? fallback : null;
        }

        private static float P(TutorialMeshDef def, string key, float fallback)
        {
            return def.Params != null && def.Params.TryGetValue(key, out float v) ? v : fallback;
        }

        private static void BuildPrimitive(TutorialMeshDef def, out float[] positions, out float[] normals, out float[] uvs, out uint[] indices)
        {
            string kind = (def.Primitive ?? "box").Trim().ToLowerInvariant();
            switch (kind)
            {
                case "octahedron":
                case "crystal":
                {
                    // Dual pyramid stack approximates a crystal with PrefabGen winding.
                    float height = P(def, "height", 1.4f);
                    float radius = P(def, "radius", 0.45f);
                    ExtractPrefabMesh(
                        PrefabGen.CreatePyramid(radius * 2f, height),
                        sitOnGround: true,
                        out positions, out normals, out uvs, out indices);
                    break;
                }
                case "cone":
                case "pyramid":
                {
                    // Prefer PrefabGen winding — it matches Scene View cull for built-in primitives.
                    float height = P(def, "height", 1.1f);
                    float radius = P(def, "radius", 0.35f);
                    ExtractPrefabMesh(
                        PrefabGen.CreatePyramid(radius * 2f, height),
                        sitOnGround: true,
                        out positions, out normals, out uvs, out indices);
                    break;
                }
                case "tri_prism":
                case "prism":
                {
                    float height = P(def, "height", 0.9f);
                    float radius = P(def, "radius", 0.55f);
                    ExtractPrefabMesh(
                        PrefabGen.CreateCube(1f),
                        sitOnGround: true,
                        out positions, out normals, out uvs, out indices,
                        new Vector3(radius * 1.6f, height, radius * 0.9f));
                    break;
                }
                case "box":
                case "cube":
                case "plane":
                {
                    float sx = kind == "plane" ? P(def, "sx", 2f) : P(def, "sx", 1f);
                    float sy = kind == "plane" ? 0.02f : P(def, "sy", 1f);
                    float sz = kind == "plane" ? P(def, "sz", 2f) : P(def, "sz", 1f);
                    ExtractPrefabMesh(
                        PrefabGen.CreateCube(1f),
                        sitOnGround: false,
                        out positions, out normals, out uvs, out indices,
                        new Vector3(sx, sy, sz));
                    break;
                }
                default:
                    Console.WriteLine($"[TutorialV3d] Unknown primitive '{def.Primitive}', using cube.");
                    ExtractPrefabMesh(PrefabGen.CreateCube(1f), false, out positions, out normals, out uvs, out indices);
                    break;
            }
        }

        private static void ExtractPrefabMesh(
            GraphNode node,
            bool sitOnGround,
            out float[] positions,
            out float[] normals,
            out float[] uvs,
            out uint[] indices,
            Vector3? scale = null)
        {
            var mesh = node.GetComponent<StaticMeshComponent>()?.Mesh
                ?? throw new InvalidOperationException("Prefab mesh missing");
            Vector3 s = scale ?? Vector3.One;
            int vc = mesh.Vertices.Length;
            positions = new float[vc * 3];
            normals = new float[vc * 3];
            uvs = new float[vc * 2];
            float minY = float.MaxValue;
            for (int i = 0; i < vc; i++)
            {
                Vector3 p = mesh.Vertices[i].Position;
                p = new Vector3(p.X * s.X, p.Y * s.Y, p.Z * s.Z);
                positions[i * 3] = p.X;
                positions[i * 3 + 1] = p.Y;
                positions[i * 3 + 2] = p.Z;
                if (p.Y < minY) minY = p.Y;
                Vector3 n = UnpackPackedNormal(mesh.Vertices[i].PackedNormal);
                // Non-uniform scale: approximate normal transform by inverse scale.
                n = new Vector3(n.X / MathF.Max(1e-5f, s.X), n.Y / MathF.Max(1e-5f, s.Y), n.Z / MathF.Max(1e-5f, s.Z));
                if (n.LengthSquared > 1e-12f) n.Normalize();
                else n = Vector3.UnitY;
                normals[i * 3] = n.X; normals[i * 3 + 1] = n.Y; normals[i * 3 + 2] = n.Z;
                uvs[i * 2] = mesh.Vertices[i].UV.X;
                uvs[i * 2 + 1] = mesh.Vertices[i].UV.Y;
            }
            if (sitOnGround && minY != 0f && !float.IsInfinity(minY))
            {
                for (int i = 0; i < vc; i++)
                    positions[i * 3 + 1] -= minY;
            }
            indices = (uint[])mesh.Indices.Clone();
            Console.WriteLine($"[TutorialV3d] extracted PrefabGen mesh verts={vc} idx={indices.Length}");
        }

        private static Vector3 UnpackPackedNormal(uint packed)
        {
            float x = ((packed & 1023u) / 1023.0f) * 2.0f - 1.0f;
            float y = (((packed >> 10) & 1023u) / 1023.0f) * 2.0f - 1.0f;
            float z = (((packed >> 20) & 1023u) / 1023.0f) * 2.0f - 1.0f;
            var n = new Vector3(x, y, z);
            return n.LengthSquared > 1e-12f ? n.Normalized() : Vector3.UnitY;
        }

        private static void InvertWinding(ref float[] normals, uint[] indices)
        {
            Console.WriteLine("[TutorialV3d] inverting custom primitive winding");
            for (int t = 0; t + 2 < indices.Length; t += 3)
            {
                uint tmp = indices[t + 1];
                indices[t + 1] = indices[t + 2];
                indices[t + 2] = tmp;
            }
            for (int i = 0; i < normals.Length; i++)
                normals[i] = -normals[i];
        }

        private static void AddTri(List<float> pos, List<float> nrm, List<float> uv, List<uint> idx, Vector3 a, Vector3 b, Vector3 c)
        {
            // CCW when viewed from outside (matches PrefabGen / Vulkan front faces).
            Vector3 n = Vector3.Cross(b - a, c - a);
            if (n.LengthSquared > 1e-10f) n.Normalize();
            else n = Vector3.UnitY;
            uint baseIdx = (uint)(pos.Count / 3);
            void Vert(Vector3 p, float u, float v)
            {
                pos.Add(p.X); pos.Add(p.Y); pos.Add(p.Z);
                nrm.Add(n.X); nrm.Add(n.Y); nrm.Add(n.Z);
                uv.Add(u); uv.Add(v);
            }
            Vert(a, 0, 0);
            Vert(b, 1, 0);
            Vert(c, 0.5f, 1);
            idx.Add(baseIdx); idx.Add(baseIdx + 1); idx.Add(baseIdx + 2);
        }

        private static void BuildOctahedron(float height, float radius, out float[] positions, out float[] normals, out float[] uvs, out uint[] indices)
        {
            var pos = new List<float>();
            var nrm = new List<float>();
            var uv = new List<float>();
            var idx = new List<uint>();
            // Sit on Y=0 so LoadV3d props land on the floor without embedding.
            var bot = new Vector3(0, 0, 0);
            var top = new Vector3(0, height, 0);
            float midY = height * 0.42f;
            var ring = new[]
            {
                new Vector3(radius, midY, 0),
                new Vector3(0, midY, radius),
                new Vector3(-radius, midY, 0),
                new Vector3(0, midY, -radius)
            };
            for (int i = 0; i < 4; i++)
            {
                int j = (i + 1) % 4;
                // Upper facets: reverse ring wind so Cross points outward (+Yward).
                AddTri(pos, nrm, uv, idx, top, ring[j], ring[i]);
                AddTri(pos, nrm, uv, idx, bot, ring[i], ring[j]);
            }
            positions = pos.ToArray(); normals = nrm.ToArray(); uvs = uv.ToArray(); indices = idx.ToArray();
        }

        private static void BuildCone(float height, float radius, int segments, out float[] positions, out float[] normals, out float[] uvs, out uint[] indices)
        {
            segments = Math.Clamp(segments, 3, 64);
            var pos = new List<float>();
            var nrm = new List<float>();
            var uv = new List<float>();
            var idx = new List<uint>();
            var tip = new Vector3(0, height, 0);
            var ring = new Vector3[segments];
            for (int i = 0; i < segments; i++)
            {
                float a = (MathF.PI * 2f * i) / segments;
                ring[i] = new Vector3(MathF.Cos(a) * radius, 0, MathF.Sin(a) * radius);
            }
            for (int i = 0; i < segments; i++)
            {
                int j = (i + 1) % segments;
                // Side: outward Cross (tip, ring[j], ring[i]) winds for +radial normals.
                AddTri(pos, nrm, uv, idx, tip, ring[j], ring[i]);
            }
            var center = Vector3.Zero;
            for (int i = 0; i < segments; i++)
            {
                int j = (i + 1) % segments;
                // Cap underside: normal -Y.
                AddTri(pos, nrm, uv, idx, center, ring[i], ring[j]);
            }
            positions = pos.ToArray(); normals = nrm.ToArray(); uvs = uv.ToArray(); indices = idx.ToArray();
        }

        private static void BuildTriPrism(float height, float radius, out float[] positions, out float[] normals, out float[] uvs, out uint[] indices)
        {
            var pos = new List<float>();
            var nrm = new List<float>();
            var uv = new List<float>();
            var idx = new List<uint>();
            // CCW triangle when viewed from +Y.
            var p0 = new Vector3(radius, 0, 0);
            var p1 = new Vector3(-radius * 0.5f, 0, radius * 0.8660254f);
            var p2 = new Vector3(-radius * 0.5f, 0, -radius * 0.8660254f);
            var q0 = p0 + new Vector3(0, height, 0);
            var q1 = p1 + new Vector3(0, height, 0);
            var q2 = p2 + new Vector3(0, height, 0);
            // Bottom (-Y) and top (+Y)
            AddTri(pos, nrm, uv, idx, p0, p2, p1);
            AddTri(pos, nrm, uv, idx, q0, q1, q2);
            // Sides: each quad as two tris with outward wind
            AddTri(pos, nrm, uv, idx, p0, q0, q1);
            AddTri(pos, nrm, uv, idx, p0, q1, p1);
            AddTri(pos, nrm, uv, idx, p1, q1, q2);
            AddTri(pos, nrm, uv, idx, p1, q2, p2);
            AddTri(pos, nrm, uv, idx, p2, q2, q0);
            AddTri(pos, nrm, uv, idx, p2, q0, p0);
            positions = pos.ToArray(); normals = nrm.ToArray(); uvs = uv.ToArray(); indices = idx.ToArray();
        }

        private static void BuildBox(float sx, float sy, float sz, out float[] positions, out float[] normals, out float[] uvs, out uint[] indices)
        {
            float hx = sx * 0.5f, hy = sy * 0.5f, hz = sz * 0.5f;
            var pos = new List<float>();
            var nrm = new List<float>();
            var uv = new List<float>();
            var idx = new List<uint>();
            void Face(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
            {
                AddTri(pos, nrm, uv, idx, a, b, c);
                AddTri(pos, nrm, uv, idx, a, c, d);
            }
            // Match PrefabGen cube winding (CCW from outside).
            Face(new Vector3(-hx, -hy, hz), new Vector3(hx, -hy, hz), new Vector3(hx, hy, hz), new Vector3(-hx, hy, hz));     // +Z
            Face(new Vector3(hx, -hy, -hz), new Vector3(-hx, -hy, -hz), new Vector3(-hx, hy, -hz), new Vector3(hx, hy, -hz)); // -Z
            Face(new Vector3(-hx, -hy, -hz), new Vector3(-hx, -hy, hz), new Vector3(-hx, hy, hz), new Vector3(-hx, hy, -hz)); // -X
            Face(new Vector3(hx, -hy, hz), new Vector3(hx, -hy, -hz), new Vector3(hx, hy, -hz), new Vector3(hx, hy, hz));     // +X
            Face(new Vector3(-hx, hy, hz), new Vector3(hx, hy, hz), new Vector3(hx, hy, -hz), new Vector3(-hx, hy, -hz));     // +Y
            Face(new Vector3(-hx, -hy, -hz), new Vector3(hx, -hy, -hz), new Vector3(hx, -hy, hz), new Vector3(-hx, -hy, hz)); // -Y
            positions = pos.ToArray(); normals = nrm.ToArray(); uvs = uv.ToArray(); indices = idx.ToArray();
        }

        private static void WriteV3d(string path, TutorialMeshDef def, float[] positions, float[] normals, float[] uvs, uint[] indices)
        {
            using var fs = File.Create(path);
            using var w = new BinaryWriter(fs, Encoding.UTF8);
            w.Write(Encoding.ASCII.GetBytes("V3D1"));
            w.Write((uint)2);
            w.Write((uint)0); // textures
            w.Write((uint)1); // materials
            w.Write((uint)1); // meshes
            w.Write((uint)1); // nodes

            WriteString(w, def.Material?.Name ?? "Default");
            float[] rgba = def.Material?.Rgba is { Length: >= 4 } r ? r : new[] { 1f, 1f, 1f, 1f };
            foreach (float c in rgba) w.Write(c);
            w.Write(def.Material?.Metallic ?? 0f);
            w.Write(def.Material?.Roughness ?? 0.5f);
            for (int i = 0; i < 4; i++) w.Write(-1);

            WriteString(w, string.IsNullOrWhiteSpace(def.Id) ? "Mesh" : def.Id);
            w.Write((uint)0); // material index
            uint vertCount = (uint)(positions.Length / 3);
            w.Write(vertCount);
            w.Write((uint)indices.Length);
            foreach (float v in positions) w.Write(v);
            foreach (float v in normals) w.Write(v);
            foreach (float v in uvs) w.Write(v);
            foreach (uint i in indices) w.Write(i);

            w.Write((byte)1); // mesh node
            WriteString(w, string.IsNullOrWhiteSpace(def.Id) ? "Mesh" : def.Id);
            w.Write(-1);
            WriteVec3(w, 0, 0, 0);
            WriteVec3(w, 0, 0, 0);
            WriteVec3(w, 1, 1, 1);
            w.Write((uint)1);
            w.Write((uint)0);
        }

        private static void WriteString(BinaryWriter w, string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value ?? "");
            w.Write((ushort)bytes.Length);
            w.Write(bytes);
        }

        private static void WriteVec3(BinaryWriter w, float x, float y, float z)
        {
            w.Write(x); w.Write(y); w.Write(z);
        }
    }
}
