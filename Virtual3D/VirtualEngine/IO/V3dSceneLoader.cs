using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.World;
using OpenTK.Mathematics;

namespace Virtual3D.IO
{
    public static class V3dSceneLoader
    {
        private const string Magic = "V3D1";

        private const byte NodeEmpty = 0;
        private const byte NodeMesh = 1;
        private const byte NodeLight = 2;
        private const byte NodeCamera = 3;

        private const byte LightPoint = 0;
        private const byte LightDirectional = 1;
        private const byte LightSpot = 2;

        private sealed class V3dMaterial
        {
            public string Name { get; set; } = "Default";
            public Vector4 BaseColor { get; set; } = Vector4.One;
            public float Metallic { get; set; }
            public float Roughness { get; set; } = 0.5f;
            public int ColorTex { get; set; } = -1;
            public int NormalTex { get; set; } = -1;
            public int RoughnessTex { get; set; } = -1;
            public int MetallicTex { get; set; } = -1;
        }

        private sealed class V3dMesh
        {
            public string Name { get; set; } = "Mesh";
            public int MaterialIndex { get; set; }
            public Vector3[] Positions { get; set; } = Array.Empty<Vector3>();
            public Vector3[] Normals { get; set; } = Array.Empty<Vector3>();
            public Vector2[] UVs { get; set; } = Array.Empty<Vector2>();
            public uint[] Indices { get; set; } = Array.Empty<uint>();
        }

        private sealed class V3dNode
        {
            public byte Type { get; set; }
            public string Name { get; set; } = "Node";
            public int ParentIndex { get; set; } = -1;
            public Vector3 Position { get; set; }
            public Vector3 Rotation { get; set; }
            public Vector3 Scale { get; set; } = Vector3.One;
            public List<int> MeshIndices { get; } = new();
            public byte? LightType { get; set; }
            public Vector3 LightColor { get; set; } = Vector3.One;
            public float LightIntensity { get; set; } = 1.0f;
            public float LightRange { get; set; } = 10.0f;
            public float LightInnerAngle { get; set; } = 25.0f;
            public float LightOuterAngle { get; set; } = 35.0f;
            public float CameraFov { get; set; } = 60.0f;
            public float CameraNear { get; set; } = 0.1f;
            public float CameraFar { get; set; } = 1000.0f;
        }

        public sealed class V3dLoadResult
        {
            public List<GraphNode> Roots { get; } = new();
            public GraphNode? PrimaryNode { get; set; }
        }

        private sealed class V3dFileAssets
        {
            public Mesh[] Meshes { get; init; } = Array.Empty<Mesh>();
            public Material[] Materials { get; init; } = Array.Empty<Material>();
        }

        private static readonly Dictionary<string, V3dFileAssets> _fileAssetsCache = new(StringComparer.OrdinalIgnoreCase);

        public static void ClearFileAssetsCache()
        {
            _fileAssetsCache.Clear();
        }

        /// <summary>
        /// Returns mesh and default material for a mesh index inside a .v3d file (used by scene reload).
        /// </summary>
        public static bool TryGetMeshAssets(string relativePath, int meshIndex, out Mesh? mesh, out Material? material)
        {
            mesh = null;
            material = null;

            string normalizedPath = ResourceManager.NormalizePath(relativePath);
            if (!_fileAssetsCache.TryGetValue(normalizedPath, out var assets))
            {
                string physicalPath = ResourceManager.GetPath(normalizedPath);
                assets = LoadFileAssets(physicalPath, normalizedPath);
                if (assets == null)
                    return false;
            }

            if (meshIndex < 0 || meshIndex >= assets.Meshes.Length)
                return false;

            mesh = assets.Meshes[meshIndex];
            material = meshIndex < assets.Materials.Length ? assets.Materials[meshIndex] : null;
            return mesh != null;
        }

        public static V3dLoadResult? Load(string filePath)
        {
            if (!File.Exists(filePath))
            {
                Console.WriteLine($"[V3dSceneLoader] File not found: {filePath}");
                return null;
            }

            try
            {
                using var stream = File.OpenRead(filePath);
                using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: false);
                return BuildScene(reader, filePath);
            }
            catch (MeshOptimizerUnavailableException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[V3dSceneLoader] Failed to load {filePath}: {ex.Message}");
                return null;
            }
        }

        private static V3dLoadResult BuildScene(BinaryReader reader, string filePath)
        {
            string magic = Encoding.ASCII.GetString(reader.ReadBytes(4));
            if (magic != Magic)
                throw new InvalidDataException($"Invalid V3D magic: {magic}");

            uint version = reader.ReadUInt32();
            if (version < 1 || version > 2)
                throw new InvalidDataException($"Unsupported V3D version: {version}");

            string sceneDir = Path.GetDirectoryName(filePath) ?? "";

            List<string> texturePaths;
            List<V3dMaterial> materials;
            List<V3dMesh> meshes;
            List<V3dNode> nodes;

            if (version >= 2)
            {
                uint textureCount = reader.ReadUInt32();
                uint materialCount = reader.ReadUInt32();
                uint meshCount = reader.ReadUInt32();
                uint nodeCount = reader.ReadUInt32();

                texturePaths = ReadTextures(reader, textureCount);
                materials = ReadMaterials(reader, materialCount);
                meshes = ReadMeshes(reader, meshCount, hasMaterialIndex: true);
                nodes = ReadNodes(reader, nodeCount);
            }
            else
            {
                uint meshCount = reader.ReadUInt32();
                uint nodeCount = reader.ReadUInt32();

                texturePaths = new List<string>();
                materials = new List<V3dMaterial> { CreateDefaultMaterial() };
                meshes = ReadMeshes(reader, meshCount, hasMaterialIndex: false);
                nodes = ReadNodes(reader, nodeCount);
            }

            var engineMaterials = BuildEngineMaterials(materials, texturePaths, sceneDir);
            var engineMeshes = BuildEngineMeshes(meshes);
            for (int meshIdx = 0; meshIdx < engineMeshes.Length; meshIdx++)
            {
                var mesh = engineMeshes[meshIdx];
                mesh.LodGroup = null;
                mesh.OdoAsset = null;
            }
            var graphNodes = BuildGraphNodes(nodes, meshes, engineMeshes, engineMaterials);

            string modelPath = ResourceManager.NormalizePath(filePath);
            ApplyModelPathTags(graphNodes, nodes, modelPath);
            CacheFileAssets(modelPath, engineMeshes, engineMaterials, meshes);

            CalibrateLightRanges(graphNodes);

            var result = new V3dLoadResult();
            for (int i = 0; i < graphNodes.Count; i++)
            {
                if (nodes[i].ParentIndex < 0)
                    result.Roots.Add(graphNodes[i]);
            }

            result.PrimaryNode = result.Roots.Count > 0 ? result.Roots[0] : graphNodes.Count > 0 ? graphNodes[0] : null;
            Console.WriteLine($"[V3dSceneLoader] Loaded {filePath}: {meshes.Count} mesh(es), {nodes.Count} node(s), {result.Roots.Count} root(s)");
            return result;
        }

        private static List<string> ReadTextures(BinaryReader reader, uint count)
        {
            var textures = new List<string>((int)count);
            for (int i = 0; i < count; i++)
                textures.Add(ReadString(reader));
            return textures;
        }

        private static List<V3dMaterial> ReadMaterials(BinaryReader reader, uint count)
        {
            var materials = new List<V3dMaterial>((int)count);
            for (int i = 0; i < count; i++)
            {
                materials.Add(new V3dMaterial
                {
                    Name = ReadString(reader),
                    BaseColor = new Vector4(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                    Metallic = reader.ReadSingle(),
                    Roughness = reader.ReadSingle(),
                    ColorTex = reader.ReadInt32(),
                    NormalTex = reader.ReadInt32(),
                    RoughnessTex = reader.ReadInt32(),
                    MetallicTex = reader.ReadInt32(),
                });
            }
            return materials;
        }

        private static List<V3dMesh> ReadMeshes(BinaryReader reader, uint count, bool hasMaterialIndex)
        {
            var meshes = new List<V3dMesh>((int)count);
            for (int i = 0; i < count; i++)
            {
                var mesh = new V3dMesh
                {
                    Name = ReadString(reader),
                    MaterialIndex = hasMaterialIndex ? (int)reader.ReadUInt32() : 0,
                };

                uint vertCount = reader.ReadUInt32();
                uint indexCount = reader.ReadUInt32();

                mesh.Positions = new Vector3[vertCount];
                for (int v = 0; v < vertCount; v++)
                    mesh.Positions[v] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

                mesh.Normals = new Vector3[vertCount];
                for (int v = 0; v < vertCount; v++)
                    mesh.Normals[v] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

                mesh.UVs = new Vector2[vertCount];
                for (int v = 0; v < vertCount; v++)
                    mesh.UVs[v] = new Vector2(reader.ReadSingle(), reader.ReadSingle());

                mesh.Indices = new uint[indexCount];
                for (int v = 0; v < indexCount; v++)
                    mesh.Indices[v] = reader.ReadUInt32();

                meshes.Add(mesh);
            }
            return meshes;
        }

        private static List<V3dNode> ReadNodes(BinaryReader reader, uint count)
        {
            var nodes = new List<V3dNode>((int)count);
            for (int i = 0; i < count; i++)
            {
                var node = new V3dNode
                {
                    Type = reader.ReadByte(),
                    Name = ReadString(reader),
                    ParentIndex = reader.ReadInt32(),
                    Position = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                    Rotation = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                    Scale = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                };

                switch (node.Type)
                {
                    case NodeMesh:
                    {
                        uint meshCount = reader.ReadUInt32();
                        for (int m = 0; m < meshCount; m++)
                            node.MeshIndices.Add((int)reader.ReadUInt32());
                        break;
                    }
                    case NodeLight:
                    {
                        node.LightType = reader.ReadByte();
                        node.LightColor = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                        node.LightIntensity = reader.ReadSingle();
                        node.LightRange = reader.ReadSingle();
                        node.LightInnerAngle = reader.ReadSingle();
                        node.LightOuterAngle = reader.ReadSingle();
                        break;
                    }
                    case NodeCamera:
                    {
                        node.CameraFov = reader.ReadSingle();
                        node.CameraNear = reader.ReadSingle();
                        node.CameraFar = reader.ReadSingle();
                        break;
                    }
                }

                nodes.Add(node);
            }
            return nodes;
        }

        private static MaterialPBR[] BuildEngineMaterials(List<V3dMaterial> materials, List<string> texturePaths, string sceneDir)
        {
            var searchDirs = BuildSearchDirs(sceneDir);
            var result = new MaterialPBR[materials.Count];

            for (int i = 0; i < materials.Count; i++)
            {
                var source = materials[i];
                var mat = new MaterialPBR
                {
                    Name = source.Name,
                    AlbedoColor = source.BaseColor,
                    Metallic = source.Metallic,
                    Roughness = source.Roughness,
                    AO = 1.0f,
                };

                mat.AlbedoMap = LoadTexture(texturePaths, source.ColorTex, sceneDir, searchDirs, "Albedo");
                mat.NormalMap = LoadTexture(texturePaths, source.NormalTex, sceneDir, searchDirs, "Normal");

                string? metalResolved = ResolveTexturePath(texturePaths, source.MetallicTex, sceneDir, searchDirs);
                string? roughResolved = ResolveTexturePath(texturePaths, source.RoughnessTex, sceneDir, searchDirs);
                bool metalPacked = TextureImporter.IsPackedMetallicRoughnessPath(metalResolved)
                    || (source.MetallicTex >= 0 && source.MetallicTex < texturePaths.Count
                        && TextureImporter.IsPackedMetallicRoughnessPath(texturePaths[source.MetallicTex]));
                bool roughPacked = TextureImporter.IsPackedMetallicRoughnessPath(roughResolved)
                    || (source.RoughnessTex >= 0 && source.RoughnessTex < texturePaths.Count
                        && TextureImporter.IsPackedMetallicRoughnessPath(texturePaths[source.RoughnessTex]));

                // Packed metallicroughness → split via heuristics; don't bind the RGB blob as a single map.
                if (metalPacked || roughPacked)
                {
                    mat.MetallicMap = null;
                    mat.RoughnessMap = null;
                }
                else
                {
                    mat.RoughnessMap = LoadTexture(texturePaths, source.RoughnessTex, sceneDir, searchDirs, "Roughness");
                    mat.MetallicMap = LoadTexture(texturePaths, source.MetallicTex, sceneDir, searchDirs, "Metallic");
                }

                string? packedPath =
                    (metalPacked ? (metalResolved ?? (source.MetallicTex >= 0 && source.MetallicTex < texturePaths.Count ? texturePaths[source.MetallicTex] : null)) : null) ??
                    (roughPacked ? (roughResolved ?? (source.RoughnessTex >= 0 && source.RoughnessTex < texturePaths.Count ? texturePaths[source.RoughnessTex] : null)) : null);

                string? baseMapPath =
                    ResolveTexturePath(texturePaths, source.ColorTex, sceneDir, searchDirs) ??
                    ResolveTexturePath(texturePaths, source.NormalTex, sceneDir, searchDirs) ??
                    packedPath ??
                    ResolveTexturePath(texturePaths, source.MetallicTex, sceneDir, searchDirs);

                ApplyTextureHeuristics(mat, baseMapPath, searchDirs);

                if (packedPath != null)
                    TextureImporter.ApplyPackedMetallicRoughnessMaps(mat, packedPath, searchDirs, "V3dSceneLoader");

                // The V3D format does not store generated lightmap UVs or a lightmap slot.
                // Do not allow an existing cached/registered material to turn this into the
                // baked-lightmap resolve path, which intentionally skips dynamic + IBL lighting.
                mat.LightmapMap = null;
                result[i] = MaterialRegistry.GetOrRegister(mat);
            }
            return result;
        }

        private static void ApplyTextureHeuristics(MaterialPBR mat, string? baseMapPath, List<string> searchDirs)
        {
            TextureImporter.ApplyMissingPBRMaps(mat, baseMapPath, searchDirs, "V3dSceneLoader");
        }

        private static List<string> BuildSearchDirs(string sceneDir)
        {
            var dirs = new List<string>();
            if (Directory.Exists(sceneDir))
                dirs.Add(sceneDir);

            // Prefer GameManager, fall back to ProjectInfo (editor often sets only the latter).
            string? projectPath = GameManager.ProjectPath;
            if (string.IsNullOrEmpty(projectPath))
                projectPath = ProjectInfo.CurrentProjectPath;

            if (!string.IsNullOrEmpty(projectPath) && Directory.Exists(projectPath))
            {
                if (!dirs.Contains(projectPath, StringComparer.OrdinalIgnoreCase))
                    dirs.Add(projectPath);

                try
                {
                    foreach (var subDir in Directory.GetDirectories(projectPath, "*", SearchOption.AllDirectories))
                    {
                        if (!dirs.Contains(subDir, StringComparer.OrdinalIgnoreCase))
                            dirs.Add(subDir);
                    }
                }
                catch { }
            }

            return dirs;
        }

        /// <summary>
        /// Resolve a V3D texture slot: exact path first, then same filename anywhere under the project
        /// (covers relocated assets / deleted absolute Downloads paths).
        /// </summary>
        private static string? ResolveTexturePath(List<string> texturePaths, int textureIndex, string sceneDir, List<string> searchDirs)
        {
            if (textureIndex < 0 || textureIndex >= texturePaths.Count)
                return null;

            string path = texturePaths[textureIndex];
            if (string.IsNullOrWhiteSpace(path))
                return null;

            string resolved = Path.IsPathRooted(path) ? path : Path.Combine(sceneDir, path);
            if (File.Exists(resolved))
                return resolved;

            string? byName = TextureImporter.ResolveExistingPath(path, searchDirs);
            if (byName != null && !string.Equals(byName, resolved, StringComparison.OrdinalIgnoreCase))
                Console.WriteLine($"[V3dSceneLoader] Texture relocated: {Path.GetFileName(path)} → {byName}");
            return byName;
        }

        private static Tex2D? LoadTexture(List<string> texturePaths, int textureIndex, string sceneDir, List<string> searchDirs, string mapType)
        {
            if (textureIndex < 0 || textureIndex >= texturePaths.Count)
                return null;

            string referenced = texturePaths[textureIndex];
            if (string.IsNullOrWhiteSpace(referenced))
                return null;

            string? resolved = ResolveTexturePath(texturePaths, textureIndex, sceneDir, searchDirs);
            if (resolved == null)
            {
                Console.WriteLine($"[V3dSceneLoader] Texture not found (also scanned project): {Path.GetFileName(referenced)}");
                EngineDiagnostics.LogTextureFailed("V3dSceneLoader", mapType, referenced);
                return null;
            }

            try
            {
                // Packed metallicroughness is handled by channel-split; don't bind as a single map.
                if (TextureImporter.IsPackedMetallicRoughnessPath(resolved) ||
                    TextureImporter.IsPackedMetallicRoughnessPath(referenced))
                {
                    return null;
                }

                var tex = ResourceManager.LoadTexture(resolved);
                EngineDiagnostics.LogTextureLoaded("V3dSceneLoader", mapType, resolved);
                return tex;
            }
            catch (ImageLoadException ex)
            {
                Console.WriteLine($"[V3dSceneLoader] Texture load failed: {ex.Message}");
                EngineDiagnostics.LogTextureFailed("V3dSceneLoader", mapType, resolved);
                return null;
            }
        }

        private static Mesh[] BuildEngineMeshes(List<V3dMesh> meshes)
        {
            var result = new Mesh[meshes.Count];
            for (int i = 0; i < meshes.Count; i++)
            {
                var source = meshes[i];
                var vertices = new Vertex[source.Positions.Length];
                for (int v = 0; v < vertices.Length; v++)
                {
                    Vector2 uv = v < source.UVs.Length ? source.UVs[v] : Vector2.Zero;
                    Vector3 n = v < source.Normals.Length ? source.Normals[v] : Vector3.UnitY;
                    if (n.LengthSquared < 1e-8f) n = Vector3.UnitY;
                    else n.Normalize();
                    vertices[v] = new Vertex(
                        source.Positions[v],
                        n,
                        uv,
                        Vector3.UnitX,
                        Vector4.One);
                }

                // Keep authored normals from tutorial V3Ds; only rebuild tangents.
                MeshTangentSpace.Recalculate(vertices, source.Indices, rebuildNormals: false);
                result[i] = new Mesh(vertices, source.Indices);
            }
            return result;
        }

        private static List<GraphNode> BuildGraphNodes(List<V3dNode> nodes, List<V3dMesh> v3dMeshes, Mesh[] engineMeshes, MaterialPBR[] materials)
        {
            var graphNodes = new List<GraphNode>(nodes.Count);

            for (int i = 0; i < nodes.Count; i++)
            {
                var source = nodes[i];
                var graphNode = new GraphNode { Name = source.Name };
                graphNode.LocalPosition = source.Position;
                graphNode.EulerRotation = source.Rotation;
                graphNode.LocalScale = source.Scale;
                graphNodes.Add(graphNode);
            }

            for (int i = 0; i < nodes.Count; i++)
            {
                var source = nodes[i];
                var graphNode = graphNodes[i];

                if (source.ParentIndex >= 0 && source.ParentIndex < graphNodes.Count)
                    graphNodes[source.ParentIndex].AddChild(graphNode);

                switch (source.Type)
                {
                    case NodeMesh:
                        for (int meshSlot = 0; meshSlot < source.MeshIndices.Count; meshSlot++)
                        {
                            int meshIndex = source.MeshIndices[meshSlot];
                            if (meshIndex < 0 || meshIndex >= engineMeshes.Length || meshIndex >= v3dMeshes.Count)
                                continue;

                            var meshData = v3dMeshes[meshIndex];
                            int materialIndex = Math.Clamp(meshData.MaterialIndex, 0, materials.Length - 1);

                            var component = graphNode.AddComponent<StaticMeshComponent>();
                            component.Name = source.MeshIndices.Count > 1 ? $"{meshData.Name}_{meshSlot}" : meshData.Name;
                            component.Mesh = engineMeshes[meshIndex];
                            component.Material = materials[materialIndex];
                        }
                        break;

                    case NodeLight:
                    {
                        var light = graphNode.AddComponent<GameLight3D>();
                        light.Type = source.LightType switch
                        {
                            LightDirectional => Light3DType.Directional,
                            LightSpot => Light3DType.Spot,
                            _ => Light3DType.Point,
                        };
                        light.Color = source.LightColor;
                        light.Intensity = source.LightIntensity * 1.07f;
                        light.Range = source.LightRange;
                        light.InnerAngle = source.LightInnerAngle;
                        light.OuterAngle = source.LightOuterAngle;
                        if (light.Type == Light3DType.Spot)
                        {
                            if (light.OuterAngle <= 0.1f)
                                light.OuterAngle = 45f;
                            if (light.InnerAngle >= light.OuterAngle)
                                light.InnerAngle = light.OuterAngle * 0.85f;
                        }
                        light.EnableVolumetric = false;
                        light.CastShadows = false;
                        break;
                    }

                    case NodeCamera:
                    {
                        var camera = graphNode.AddComponent<CameraComponent>();
                        camera.FieldOfView = source.CameraFov;
                        camera.NearPlane = source.CameraNear;
                        camera.FarPlane = source.CameraFar;
                        break;
                    }
                }
            }

            return graphNodes;
        }

        private static void CalibrateLightRanges(List<GraphNode> graphNodes)
        {
            var meshPoints = new List<Vector3>();

            void Visit(GraphNode node, Matrix4 parentMatrix)
            {
                Matrix4 world = node.LocalMatrix * parentMatrix;
                foreach (var component in node.Components)
                {
                    if (component is StaticMeshComponent sm && sm.Mesh?.Vertices != null)
                    {
                        foreach (var vertex in sm.Mesh.Vertices)
                        {
                            Vector4 worldPos = world * new Vector4(vertex.Position, 1f);
                            meshPoints.Add(worldPos.Xyz);
                        }
                    }
                }

                foreach (var child in node.Children.OfType<GraphNode>())
                    Visit(child, world);
            }

            foreach (var node in graphNodes)
            {
                if (node.Parent == null)
                    Visit(node, Matrix4.Identity);
            }

            if (meshPoints.Count == 0)
                return;

            foreach (var node in graphNodes)
            {
                var light = node.GetComponent<GameLight3D>();
                if (light == null || light.Type == Light3DType.Directional)
                    continue;

                Vector3 lightPos = GetWorldPosition(node);
                float maxDist = 0f;
                foreach (var point in meshPoints)
                {
                    float dist = (point - lightPos).Length;
                    if (dist > maxDist)
                        maxDist = dist;
                }

                float neededRange = Math.Max(maxDist * 1.15f, 50f);
                if (light.Range < neededRange)
                {
                    Console.WriteLine($"[V3dSceneLoader] Expanding light '{node.Name}' range {light.Range:F1} -> {neededRange:F1}");
                    light.Range = neededRange;
                }
            }
        }

        private static Vector3 GetWorldPosition(GraphNode node)
        {
            var chain = new Stack<GraphNode>();
            GraphNode? current = node;
            while (current != null)
            {
                chain.Push(current);
                current = current.Parent as GraphNode;
            }

            Matrix4 world = Matrix4.Identity;
            while (chain.Count > 0)
                world = chain.Pop().LocalMatrix * world;

            return new Vector3(world.M41, world.M42, world.M43);
        }

        private static V3dMaterial CreateDefaultMaterial()
        {
            return new V3dMaterial
            {
                Name = "Default",
                BaseColor = Vector4.One,
                Roughness = 0.5f,
            };
        }

        private static V3dFileAssets? LoadFileAssets(string physicalPath, string normalizedPath)
        {
            if (!File.Exists(physicalPath))
            {
                Console.WriteLine($"[V3dSceneLoader] File not found: {physicalPath}");
                return null;
            }

            try
            {
                using var stream = File.OpenRead(physicalPath);
                using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: false);

                string magic = Encoding.ASCII.GetString(reader.ReadBytes(4));
                if (magic != Magic)
                    throw new InvalidDataException($"Invalid V3D magic: {magic}");

                uint version = reader.ReadUInt32();
                if (version < 1 || version > 2)
                    throw new InvalidDataException($"Unsupported V3D version: {version}");

                string sceneDir = Path.GetDirectoryName(physicalPath) ?? "";
                List<string> texturePaths;
                List<V3dMaterial> materials;
                List<V3dMesh> meshes;

                if (version >= 2)
                {
                    uint textureCount = reader.ReadUInt32();
                    uint materialCount = reader.ReadUInt32();
                    uint meshCount = reader.ReadUInt32();
                    uint nodeCount = reader.ReadUInt32();

                    texturePaths = ReadTextures(reader, textureCount);
                    materials = ReadMaterials(reader, materialCount);
                    meshes = ReadMeshes(reader, meshCount, hasMaterialIndex: true);
                    ReadNodes(reader, nodeCount);
                }
                else
                {
                    uint meshCount = reader.ReadUInt32();
                    uint nodeCount = reader.ReadUInt32();

                    texturePaths = new List<string>();
                    materials = new List<V3dMaterial> { CreateDefaultMaterial() };
                    meshes = ReadMeshes(reader, meshCount, hasMaterialIndex: false);
                    ReadNodes(reader, nodeCount);
                }

                var engineMaterials = BuildEngineMaterials(materials, texturePaths, sceneDir);
                var engineMeshes = BuildEngineMeshes(meshes);
                for (int meshIdx = 0; meshIdx < engineMeshes.Length; meshIdx++)
                {
                    var mesh = engineMeshes[meshIdx];
                    mesh.LodGroup = null;
                    mesh.OdoAsset = null;
                }
                CacheFileAssets(normalizedPath, engineMeshes, engineMaterials, meshes);
                return _fileAssetsCache[normalizedPath];
            }
            catch (MeshOptimizerUnavailableException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[V3dSceneLoader] Failed to load mesh assets from {physicalPath}: {ex.Message}");
                return null;
            }
        }

        private static void CacheFileAssets(string normalizedPath, Mesh[] engineMeshes, MaterialPBR[] engineMaterials, List<V3dMesh> v3dMeshes)
        {
            var perMeshMaterials = new Material[engineMeshes.Length];
            for (int i = 0; i < engineMeshes.Length; i++)
            {
                int materialIndex = i < v3dMeshes.Count
                    ? Math.Clamp(v3dMeshes[i].MaterialIndex, 0, engineMaterials.Length - 1)
                    : 0;
                perMeshMaterials[i] = engineMaterials[materialIndex];
            }

            _fileAssetsCache[normalizedPath] = new V3dFileAssets
            {
                Meshes = engineMeshes,
                Materials = perMeshMaterials,
            };
        }

        private static void ApplyModelPathTags(List<GraphNode> graphNodes, List<V3dNode> v3dNodes, string modelPath)
        {
            for (int i = 0; i < v3dNodes.Count && i < graphNodes.Count; i++)
            {
                if (v3dNodes[i].Type != NodeMesh)
                    continue;

                var graphNode = graphNodes[i];
                int slot = 0;
                foreach (var component in graphNode.Components)
                {
                    if (component is not StaticMeshComponent smc)
                        continue;

                    if (slot >= v3dNodes[i].MeshIndices.Count)
                        break;

                    smc.ModelPath = modelPath;
                    smc.MeshIndex = v3dNodes[i].MeshIndices[slot];
                    slot++;
                }
            }
        }

        private static string ReadString(BinaryReader reader)
        {
            ushort length = reader.ReadUInt16();
            if (length == 0)
                return string.Empty;
            return Encoding.UTF8.GetString(reader.ReadBytes(length));
        }
    }
}
