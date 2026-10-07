using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.World;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Builds a Virtual3D skeletal mesh from selected being chunks.
    /// Bind pose only — an <see cref="AnimatorComponent"/> is attached with no clips.
    /// </summary>
    public static class BeingAnimatedMesh
    {
        public static GraphNode Build(string beingName, IReadOnlyList<string> chunkPaths)
        {
            if (chunkPaths == null || chunkPaths.Count == 0)
                throw new InvalidOperationException("No chunks selected.");

            var vertices = new List<Vertex>();
            var indices = new List<uint>();
            MaterialPBR? material = null;

            foreach (string path in chunkPaths)
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                AppendChunk(doc.RootElement, path, vertices, indices, ref material);
            }

            if (vertices.Count == 0 || indices.Count < 3)
                throw new InvalidOperationException("Selected chunks have no triangles.");

            var vertArray = vertices.ToArray();
            var indexArray = indices.ToArray();
            MeshTangentSpace.Recalculate(vertArray, indexArray, rebuildNormals: false);

            var skeleton = new Skeleton();
            skeleton.AddBone("Root", Matrix4.Identity);

            var node = new GraphNode { Name = string.IsNullOrWhiteSpace(beingName) ? "Being" : beingName };
            var skeletal = node.AddComponent<SkeletalMeshComponent>();
            skeletal.Mesh = new Mesh(vertArray, indexArray);
            skeletal.Material = material ?? new MaterialPBR { Name = "Being", AlbedoColor = new Vector4(0.72f, 0.55f, 0.45f, 1f) };
            skeletal.Skeleton = skeleton;
            skeletal.ModelRoot = node;

            var animator = node.AddComponent<AnimatorComponent>();
            animator.IsPlaying = false;
            animator.CurrentAnimation = "";

            return node;
        }

        private static void AppendChunk(JsonElement root, string chunkPath, List<Vertex> vertices, List<uint> indices, ref MaterialPBR? material)
        {
            if (!root.TryGetProperty("mesh", out var mesh))
                return;

            uint baseVertex = (uint)vertices.Count;
            if (mesh.TryGetProperty("vertices", out var vertEl))
            {
                foreach (var v in vertEl.EnumerateArray())
                {
                    Vector3 p = Read3(v, "p");
                    Vector3 n = Read3(v, "n");
                    if (n.LengthSquared < 1e-8f) n = Vector3.UnitY;
                    Vector2 uv = Read2(v, "uv");
                    vertices.Add(new Vertex(
                        p, n, uv, Vector3.UnitX, Vector4.One,
                        new Vector4i(0, 0, 0, 0),
                        new Vector4(1f, 0f, 0f, 0f)));
                }
            }

            if (mesh.TryGetProperty("faces", out var faceEl))
            {
                foreach (var f in faceEl.EnumerateArray())
                {
                    if (f.GetArrayLength() < 3) continue;
                    indices.Add(baseVertex + (uint)f[0].GetInt32());
                    indices.Add(baseVertex + (uint)f[1].GetInt32());
                    indices.Add(baseVertex + (uint)f[2].GetInt32());
                }
            }

            material ??= LoadMaterial(root, chunkPath);
        }

        private static MaterialPBR LoadMaterial(JsonElement root, string chunkPath)
        {
            var mat = new MaterialPBR { Name = Path.GetFileNameWithoutExtension(chunkPath) };
            if (!root.TryGetProperty("material", out var material))
                return mat;

            string dir = Path.GetDirectoryName(chunkPath) ?? "";
            mat.AlbedoMap = LoadMap(dir, material, "albedo");
            mat.NormalMap = LoadMap(dir, material, "normal");
            mat.RoughnessMap = LoadMap(dir, material, "roughness");
            mat.MetallicMap = LoadMap(dir, material, "metallic");
            mat.AOMap = LoadMap(dir, material, "ao");
            if (mat.AlbedoMap == null)
                mat.AlbedoColor = new Vector4(0.72f, 0.55f, 0.45f, 1f);
            return mat;
        }

        private static Tex2D? LoadMap(string dir, JsonElement material, string key)
        {
            if (!material.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.String)
                return null;
            string? rel = value.GetString();
            if (string.IsNullOrWhiteSpace(rel))
                return null;
            string path = Path.Combine(dir, rel);
            if (!File.Exists(path))
                return null;
            try
            {
                return TextureImporter.LoadTexture(path);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[BeingAnimatedMesh] {key} {path}: {ex.Message}");
                return null;
            }
        }

        private static Vector3 Read3(JsonElement obj, string name)
        {
            if (!obj.TryGetProperty(name, out var arr) || arr.GetArrayLength() < 3)
                return Vector3.Zero;
            return new Vector3(arr[0].GetSingle(), arr[1].GetSingle(), arr[2].GetSingle());
        }

        private static Vector2 Read2(JsonElement obj, string name)
        {
            if (!obj.TryGetProperty(name, out var arr) || arr.GetArrayLength() < 2)
                return Vector2.Zero;
            return new Vector2(arr[0].GetSingle(), arr[1].GetSingle());
        }
    }
}
