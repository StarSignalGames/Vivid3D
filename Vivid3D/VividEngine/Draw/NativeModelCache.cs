using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Vivid3D.World;
using Vivid3D.Core;
using System.Linq;

namespace Vivid3D.Draw
{
    public static class NativeModelCache
    {
        private const string Magic = "LFMDL";
        private const int CurrentVersion = 36; // v36: emissive maps load again. Dedupe requires full vert/index equality (v34 sampled-hash false matches).
        private const int LfmStreamBufferSize = 1 << 20; // 1 MiB — better for large sequential .lfm reads/writes

        public static bool IsCurrentCache(string cachePath)
        {
            return TryReadCacheVersion(cachePath, out int version) && version == CurrentVersion;
        }

        /// <summary>
        /// True when <paramref name="cachePath"/> exists, matches <see cref="CurrentVersion"/>,
        /// and is not older than the source model (FBX/OBJ/etc.). When the source is missing
        /// (VFS-only), version match alone is enough.
        /// </summary>
        public static bool IsUsableCacheForSource(string cachePath, string? sourcePath)
        {
            if (!IsCurrentCache(cachePath))
                return false;

            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
                return true;

            try
            {
                // Prefer last-write (edit). Also treat a newer creation time as an update
                // (some tools rewrite the file with a fresh CreationTime).
                DateTime sourceStamp = SourceContentStampUtc(sourcePath);
                DateTime cacheStamp = File.GetLastWriteTimeUtc(cachePath);
                if (sourceStamp > cacheStamp)
                {
                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose(
                        $"[NativeModelCache] Stale cache — source newer than .lfm " +
                        $"(source={sourceStamp:u}, cache={cacheStamp:u}): {Path.GetFileName(sourcePath)}");
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[NativeModelCache] Cache freshness check failed ({ex.Message}); treating as stale.");
                return false;
            }
        }

        /// <summary>Latest of LastWriteTimeUtc / CreationTimeUtc for the source asset.</summary>
        public static DateTime SourceContentStampUtc(string sourcePath)
        {
            DateTime write = File.GetLastWriteTimeUtc(sourcePath);
            DateTime create = File.GetCreationTimeUtc(sourcePath);
            return create > write ? create : write;
        }

        public static bool TryReadCacheVersion(string cachePath, out int version)
        {
            version = -1;
            if (!File.Exists(cachePath))
                return false;

            try
            {
                using var fs = new FileStream(cachePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var br = new BinaryReader(fs, Encoding.UTF8);
                string magic = br.ReadString();
                if (!string.Equals(magic, Magic, StringComparison.Ordinal))
                    return false;

                version = br.ReadInt32();
                return true;
            }
            catch
            {
                version = -1;
                return false;
            }
        }

        public static void Save(ImportedModel model, string cachePath)
        {
            if (model.RootNode == null) return;

            var sw = System.Diagnostics.Stopwatch.StartNew();
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[NativeModelCache] Save START → {cachePath} (mats={model.Materials.Count}, meshes={model.Meshes.Count})");
            Console.Out.Flush();

            using (var fs = new FileStream(cachePath, FileMode.Create, FileAccess.Write, FileShare.None, LfmStreamBufferSize, FileOptions.SequentialScan))
            using (var bw = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: false))
            {
                bw.Write(Magic);
                bw.Write(CurrentVersion);

                // 1. Materials
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[NativeModelCache] writing materials ({model.Materials.Count})...");
                Console.Out.Flush();
                bw.Write(model.Materials.Count);
                foreach (var mat in model.Materials)
                {
                    bw.Write(mat.Name ?? "Unnamed");
                    if (mat is MaterialPBR pbr)
                    {
                        bw.Write(true); // Is PBR
                        bw.Write(pbr.AlbedoColor.X); bw.Write(pbr.AlbedoColor.Y); bw.Write(pbr.AlbedoColor.Z); bw.Write(pbr.AlbedoColor.W);
                        bw.Write(pbr.Metallic);
                        bw.Write(pbr.Roughness);
                        // Store normalized portable texture paths
                        bw.Write(ResourceManager.NormalizePath(pbr.AlbedoMap?.Path ?? ""));
                        bw.Write(ResourceManager.NormalizePath(pbr.NormalMap?.Path ?? ""));
                        bw.Write(ResourceManager.NormalizePath(pbr.MetallicMap?.Path ?? ""));
                        bw.Write(ResourceManager.NormalizePath(pbr.RoughnessMap?.Path ?? ""));
                        bw.Write(ResourceManager.NormalizePath(pbr.AOMap?.Path ?? ""));
                        bw.Write(ResourceManager.NormalizePath(pbr.EmissiveMap?.Path ?? ""));
                    }
                    else
                    {
                        bw.Write(false); // Basic material fallback
                    }
                }

                // 2. Meshes
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[NativeModelCache] writing meshes ({model.Meshes.Count})...");
                Console.Out.Flush();
                bw.Write(model.Meshes.Count);
                // Group UNIQUE meshes by (vCount, iCount) + their computed hash for fast lookups
                var meshBuckets = new Dictionary<(int vCount, int iCount), List<(int index, long hash)>>();

                for (int i = 0; i < model.Meshes.Count; i++)
                {
                    var mesh = model.Meshes[i];
                    int vCount = mesh.Vertices.Length;
                    int iCount = mesh.Indices.Length;
                    var bucketKey = (vCount, iCount);

                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[NativeModelCache]   mesh {i + 1}/{model.Meshes.Count}: verts={vCount}, indices={iCount}, id={mesh.MeshId}");
                    Console.Out.Flush();

                    bool foundDuplicate = false;

                    // Hash is a filter only — inner/outer cubes share vert/index counts and
                    // the old 5-sample hash often collided, collapsing both to one mesh
                    // (backface cull then hides the room on .lfm reload).
                    long currentHash = CalculateHash(
                        MemoryMarshal.AsBytes(mesh.Vertices.AsSpan()),
                        MemoryMarshal.AsBytes(mesh.Indices.AsSpan()));

                    if (meshBuckets.TryGetValue(bucketKey, out var uniqueMeshesInBucket))
                    {
                        foreach (var uniqueMesh in uniqueMeshesInBucket)
                        {
                            if (uniqueMesh.hash != currentHash)
                                continue;
                            if (!MeshesBinaryEqual(mesh, model.Meshes[uniqueMesh.index]))
                                continue;

                            bw.Write((byte)1); // Type: Duplicate
                            bw.Write(uniqueMesh.index);
                            bw.Write(mesh.MeshId);
                            foundDuplicate = true;
                            break;
                        }
                    }

                    if (!foundDuplicate)
                    {
                        // This is a new UNIQUE mesh. Store its hash for future comparisons.
                        if (!meshBuckets.ContainsKey(bucketKey)) meshBuckets[bucketKey] = new List<(int, long)>();
                        meshBuckets[bucketKey].Add((i, currentHash));

                        bw.Write((byte)0); // Type: Unique
                        bw.Write(mesh.MeshId);
                        bw.Write(vCount);
                        bw.Write(iCount);

                        WriteBlittableArray(bw.BaseStream, mesh.Vertices.AsSpan());
                        WriteBlittableArray(bw.BaseStream, mesh.Indices.AsSpan());

                        // Write BVH Data
                        if (mesh.FlatBVH != null && mesh.TriIndices != null)
                        {
                            bw.Write(true);
                            bw.Write(mesh.FlatBVH.Length);
                            WriteBlittableArray(bw.BaseStream, mesh.FlatBVH.AsSpan());

                            bw.Write(mesh.TriIndices.Length);
                            WriteBlittableArray(bw.BaseStream, mesh.TriIndices.AsSpan());
                        }
                        else
                        {
                            bw.Write(false);
                        }

                        WriteLodGroup(bw, mesh);
                        WriteOdoAsset(bw, mesh);
                    }
                }

                // 3. Skeleton
                if (model.Skeleton != null)
                {
                    bw.Write(true);
                    bw.Write(model.Skeleton.Bones.Count);
                    foreach (var bone in model.Skeleton.Bones)
                    {
                        bw.Write(bone.Name);
                        bw.Write(bone.Id);
                        var m = bone.InverseBindMatrix;
                        bw.Write(m.M11); bw.Write(m.M12); bw.Write(m.M13); bw.Write(m.M14);
                        bw.Write(m.M21); bw.Write(m.M22); bw.Write(m.M23); bw.Write(m.M24);
                        bw.Write(m.M31); bw.Write(m.M32); bw.Write(m.M33); bw.Write(m.M34);
                        bw.Write(m.M41); bw.Write(m.M42); bw.Write(m.M43); bw.Write(m.M44);
                    }
                }
                else
                {
                    bw.Write(false);
                }

                // 4. Animations
                bw.Write(model.Animations.Count);
                foreach (var anim in model.Animations)
                {
                    bw.Write(anim.Name ?? "");
                    bw.Write(anim.Duration);
                    bw.Write(anim.TicksPerSecond);
                    bw.Write(anim.Channels.Count);
                    foreach (var kvp in anim.Channels)
                    {
                        var channel = kvp.Value;
                        bw.Write(channel.NodeName);
                        
                        bw.Write(channel.PositionKeys.Count);
                        foreach (var pk in channel.PositionKeys) { bw.Write(pk.Time); bw.Write(pk.Value.X); bw.Write(pk.Value.Y); bw.Write(pk.Value.Z); }
                        
                        bw.Write(channel.RotationKeys.Count);
                        foreach (var rk in channel.RotationKeys) { bw.Write(rk.Time); bw.Write(rk.Value.X); bw.Write(rk.Value.Y); bw.Write(rk.Value.Z); bw.Write(rk.Value.W); }
                        
                        bw.Write(channel.ScalingKeys.Count);
                        foreach (var sk in channel.ScalingKeys) { bw.Write(sk.Time); bw.Write(sk.Value.X); bw.Write(sk.Value.Y); bw.Write(sk.Value.Z); }
                    }
                }

                // 5. Hierarchy
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[NativeModelCache] writing hierarchy...");
                Console.Out.Flush();
                var matMapping = new Dictionary<Material, int>();
                for (int i = 0; i < model.Materials.Count; i++) matMapping[model.Materials[i]] = i;
                
                SaveNodeRecursive(bw, model.RootNode, matMapping);
            }

            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[NativeModelCache] Save DONE in {sw.Elapsed.TotalMilliseconds:F0}ms → {cachePath}");
            Console.Out.Flush();
        }

        private static void SaveNodeRecursive(BinaryWriter bw, GraphNode node, Dictionary<Material, int> matMapping)
        {
            bw.Write(node.Name ?? "Node");
            
            // Direct Transform Properties (More robust than combined matrix)
            bw.Write(node.LocalPosition.X); bw.Write(node.LocalPosition.Y); bw.Write(node.LocalPosition.Z);
            
            Matrix4 rot = node.LocalRotation;
            bw.Write(rot.M11); bw.Write(rot.M12); bw.Write(rot.M13); bw.Write(rot.M14);
            bw.Write(rot.M21); bw.Write(rot.M22); bw.Write(rot.M23); bw.Write(rot.M24);
            bw.Write(rot.M31); bw.Write(rot.M32); bw.Write(rot.M33); bw.Write(rot.M34);
            bw.Write(rot.M41); bw.Write(rot.M42); bw.Write(rot.M43); bw.Write(rot.M44);

            bw.Write(node.LocalScale.X); bw.Write(node.LocalScale.Y); bw.Write(node.LocalScale.Z);

            // StaticMeshComponents attached to this node
            var staticMeshes = node.Components.OfType<StaticMeshComponent>().Where(sm => sm.Mesh != null).ToList();
            bw.Write(staticMeshes.Count);
            foreach (var sm in staticMeshes)
            {
                bw.Write(sm.Mesh.MeshId);
                int matIdx = (sm.Material != null && matMapping.TryGetValue(sm.Material, out var idx)) ? idx : -1;
                bw.Write(matIdx);
            }

            // SkeletalMeshComponents attached to this node
            var skeletalMeshes = node.Components.OfType<SkeletalMeshComponent>().Where(sm => sm.Mesh != null).ToList();
            bw.Write(skeletalMeshes.Count);
            foreach (var sm in skeletalMeshes)
            {
                bw.Write(sm.Mesh.MeshId);
                int matIdx = (sm.Material != null && matMapping.TryGetValue(sm.Material, out var idx)) ? idx : -1;
                bw.Write(matIdx);
            }

            // Children (Filter only GraphNodes, as components are stored separately)
            var childNodes = node.Children.OfType<GraphNode>().ToList();
            bw.Write(childNodes.Count);
            foreach (var childNode in childNodes)
            {
                SaveNodeRecursive(bw, childNode, matMapping);
            }
        }

        public static ImportedModel? Load(string cachePath, Shader? shaderBound)
        {
            if (!File.Exists(cachePath)) return null;

            try
            {
                using var fs = new FileStream(
                    cachePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    LfmStreamBufferSize, FileOptions.SequentialScan);
                using var br = new BinaryReader(fs, Encoding.UTF8, leaveOpen: false);
                return LoadFromStream(br, shaderBound, cachePath);
            }
            catch (SkeletalImportException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[NativeModelCache] Failed to load cache: {ex.Message}");
                return null;
            }
        }

        public static ImportedModel? LoadFromStream(Stream stream, Shader? shaderBound, string? modelSourcePath = null)
        {
            using (var br = new BinaryReader(stream, Encoding.UTF8, true)) // LeaveOpen = true
            {
                return LoadFromStream(br, shaderBound, modelSourcePath);
            }
        }

        private static Tex2D? TryLoadCachedTexture(string path, string mapType, ImportedModel model)
        {
            if (string.IsNullOrEmpty(path))
                return null;

            try
            {
                var tex = ResourceManager.LoadTexture(path, forGuiPreview: false, applyTextureQuality: true);
                EngineDiagnostics.LogTextureLoaded("NativeModelCache", mapType, path);
                model.LoadedTextures.Add(tex);
                return tex;
            }
            catch (ImageLoadException ex)
            {
                Console.WriteLine($"[NativeModelCache]   ✗ {mapType} failed to load: {ex.Message}");
                EngineDiagnostics.LogTextureFailed("NativeModelCache", mapType, path);
                return null;
            }
        }

        private static ImportedModel? LoadFromStream(BinaryReader br, Shader? shaderBound, string? modelSourcePath = null)
        {
            try
            {
                if (br.ReadString() != Magic) return null;
                if (br.ReadInt32() != CurrentVersion) return null;

                var model = new ImportedModel();
                List<string>? searchDirs = null;
                if (!string.IsNullOrEmpty(modelSourcePath))
                {
                    string sourcePath = modelSourcePath.EndsWith(".lfm", StringComparison.OrdinalIgnoreCase)
                        ? modelSourcePath[..^4]
                        : modelSourcePath;
                    searchDirs = BuildSearchDirs(Path.GetDirectoryName(sourcePath) ?? "");
                }

                    // 1. Materials
                    int matCount = br.ReadInt32();
                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[NativeModelCache] Loading {matCount} Materials...");
                    for (int i = 0; i < matCount; i++)
                    {
                        string name = br.ReadString();
                        bool isPbr = br.ReadBoolean();
                        if (isPbr)
                        {
                            var mat = new MaterialPBR(shaderBound);
                            mat.Name = name;
                            mat.AlbedoColor = new Vector4(br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
                            mat.Metallic = br.ReadSingle();
                            mat.Roughness = br.ReadSingle();
                            
                            string albP = br.ReadString();
                            string normP = br.ReadString();
                            string metP = br.ReadString();
                            string rougP = br.ReadString();
                            string aoP = br.ReadString();
                            string emissP = br.ReadString();

                            mat.AlbedoMap = TryLoadCachedTexture(albP, "Albedo", model);
                            mat.NormalMap = TryLoadCachedTexture(normP, "Normal", model);
                            // Packed RM paths are not valid dedicated maps. When search dirs are
                            // available, skip them here so ApplyMissingPBRMaps can prefer
                            // *_metallic / *_roughness siblings and unpack RM only if still missing.
                            bool hasCachedMapPath =
                                !string.IsNullOrWhiteSpace(albP)
                                || !string.IsNullOrWhiteSpace(normP)
                                || !string.IsNullOrWhiteSpace(metP)
                                || !string.IsNullOrWhiteSpace(rougP);
                            bool rediscoverMaps = searchDirs != null && hasCachedMapPath;
                            mat.MetallicMap = rediscoverMaps && TextureImporter.IsPackedMetallicRoughnessPath(metP)
                                ? null
                                : TryLoadCachedTexture(metP, "Metallic", model);
                            mat.RoughnessMap = rediscoverMaps && TextureImporter.IsPackedMetallicRoughnessPath(rougP)
                                ? null
                                : TryLoadCachedTexture(rougP, "Roughness", model);
                            // Model import skips AO maps; emissive maps are loaded from the cached path.
                            mat.AOMap = null;
                            mat.EmissiveMap = TryLoadCachedTexture(emissP, "Emissive", model);
                            MaterialPBR.EnsureEmissiveDefaults(mat);

                            // Empty cached paths are authoritative: untextured FBX materials must
                            // stay untextured. Do not scan Content/ for random *_albedo siblings.
                            if (rediscoverMaps)
                            {
                                string? baseMap =
                                    !string.IsNullOrWhiteSpace(albP) ? albP
                                    : !string.IsNullOrWhiteSpace(normP) ? normP
                                    : !string.IsNullOrWhiteSpace(metP) ? metP
                                    : !string.IsNullOrWhiteSpace(rougP) ? rougP
                                    : null;
                                TextureImporter.ApplyMissingPBRMaps(mat, baseMap, searchDirs!, "NativeModelCache");
                                foreach (var tex in new Tex2D?[] { mat.AlbedoMap, mat.NormalMap, mat.MetallicMap, mat.RoughnessMap })
                                {
                                    if (tex != null && !model.LoadedTextures.Contains(tex))
                                        model.LoadedTextures.Add(tex);
                                }
                            }

                            MaterialPBR.EnsureEmissiveDefaults(mat);

                            var finalMat = MaterialRegistry.GetOrRegister(mat);
                            model.Materials.Add(finalMat);
                        }
                    }

                    // 2. Meshes
                    int meshCount = br.ReadInt32();
                    Dictionary<int, Mesh> meshMap = new Dictionary<int, Mesh>();
                    List<Mesh> allMeshes = new List<Mesh>();

                    for (int i = 0; i < meshCount; i++)
                    {
                        byte type = br.ReadByte();
                        Mesh? mesh = null;

                        if (type == 1) // Duplicate Reference
                        {
                            int originalIdx = br.ReadInt32();
                            int meshId = br.ReadInt32();
                            mesh = allMeshes[originalIdx];
                            meshMap[meshId] = mesh;
                            allMeshes.Add(mesh);
                            continue; 
                        }

                        // Unique Mesh (type == 0)
                        int currentMeshId = br.ReadInt32();
                        int vCount = br.ReadInt32();
                        int iCount = br.ReadInt32();

                        Vertex[] vertices = ReadBlittableArray<Vertex>(br, vCount);
                        uint[] indices = ReadBlittableArray<uint>(br, iCount);

                        mesh = new Mesh(vertices, indices);
                        
                        // Load Pre-built BVH
                        if (br.ReadBoolean())
                        {
                            int nodesCount = br.ReadInt32();
                            var bvhNodes = ReadBlittableArray<Vivid3D.Core.MeshBVH.GPUBVHNode>(br, nodesCount);

                            int triIdxCount = br.ReadInt32();
                            var triIndices = ReadBlittableArray<int>(br, triIdxCount);

                            mesh.SetPrebuiltBVH(bvhNodes, triIndices);
                        }
                        else
                        {
                            mesh.EnsureBVH(); // Fallback if cache is incomplete
                        }

                        ReadLodGroup(br, mesh);
                        ReadOdoAsset(br, mesh);
                        // Consume the legacy cache fields for binary compatibility, then discard
                        // them: source meshes are the only supported representation at runtime.
                        mesh.LodGroup = null;
                        mesh.OdoAsset?.DisposeOwnedMeshes(mesh);
                        mesh.OdoAsset = null;
                        MeshLodDiagnostics.LogCacheLoad(mesh, "NativeModelCache", rebuilt: false);

                        allMeshes.Add(mesh);
                        meshMap[currentMeshId] = mesh;
                    }
                    model.Meshes.AddRange(allMeshes);

                    // 3. Skeleton
                    if (br.ReadBoolean())
                    {
                        model.Skeleton = new Skeleton();
                        int boneCount = br.ReadInt32();
                        for (int i = 0; i < boneCount; i++)
                        {
                            string bName = br.ReadString();
                            int bId = br.ReadInt32();
                            var invBind = new Matrix4(
                                br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle(),
                                br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle(),
                                br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle(),
                                br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle()
                            );
                            model.Skeleton.AddBone(bName, invBind);
                        }
                    }

                    // 4. Animations
                    int animCount = br.ReadInt32();
                    for (int i = 0; i < animCount; i++)
                    {
                        var clip = new AnimationClip();
                        clip.Name = br.ReadString();
                        clip.Duration = br.ReadSingle();
                        clip.TicksPerSecond = br.ReadSingle();
                        int channelCount = br.ReadInt32();
                        for (int c = 0; c < channelCount; c++)
                        {
                            var chan = new NodeAnimation();
                            chan.NodeName = br.ReadString();
                            
                            int posCount = br.ReadInt32();
                            for (int p = 0; p < posCount; p++) chan.PositionKeys.Add(new VectorKey { Time = br.ReadSingle(), Value = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle()) });
                            
                            int rotCount = br.ReadInt32();
                            for (int r = 0; r < rotCount; r++) chan.RotationKeys.Add(new QuatKey { Time = br.ReadSingle(), Value = new Quaternion(br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle()) });
                            
                            int scaleCount = br.ReadInt32();
                            for (int s = 0; s < scaleCount; s++) chan.ScalingKeys.Add(new VectorKey { Time = br.ReadSingle(), Value = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle()) });
                            
                            clip.Channels[chan.NodeName] = chan;
                        }
                        model.Animations.Add(clip);
                    }

                    // 5. Hierarchy
                    model.RootNode = LoadNodeRecursive(br, meshMap, model.Materials, 0);

                    // 6. Post-Load Setup (Bone Linking, etc)
                    ModelImporter.PostLoadSetup(model);
                    ModelImporter.RequireSkeletalAlbedoTextures(model, modelSourcePath ?? "unknown");

                    return model;
            }
            catch (SkeletalImportException)
            {
                throw;
            }
            catch (MeshOptimizerUnavailableException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[NativeModelCache] Error in LoadFromStream: {ex.Message}");
                return null;
            }
        }

        private static GraphNode LoadNodeRecursive(BinaryReader br, Dictionary<int, Mesh> meshMap, List<Material> materials, int depth)
        {
            string name = br.ReadString();
            var node = new GraphNode { Name = name };
            
            // Direct Transform Properties
            node.LocalPosition = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
            
            node.LocalRotation = new Matrix4(
                br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle(),
                br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle(),
                br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle(),
                br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle()
            );

            node.LocalScale = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());

            // Static Meshes
            int meshCompCount = br.ReadInt32();
            for (int i = 0; i < meshCompCount; i++)
            {
                int meshId = br.ReadInt32();
                int matIdx = br.ReadInt32();
                if (meshMap.TryGetValue(meshId, out var mesh))
                {
                    var sm = node.AddComponent<StaticMeshComponent>();
                    sm.Mesh = mesh;
                    if (matIdx >= 0 && matIdx < materials.Count)
                    {
                        sm.Material = materials[matIdx];
                    }
                }
            }

            // Skeletal Meshes
            int skeletalCompCount = br.ReadInt32();
            for (int i = 0; i < skeletalCompCount; i++)
            {
                int meshId = br.ReadInt32();
                int matIdx = br.ReadInt32();
                if (meshMap.TryGetValue(meshId, out var mesh))
                {
                    var sm = node.AddComponent<SkeletalMeshComponent>();
                    sm.Mesh = mesh;
                    if (matIdx >= 0 && matIdx < materials.Count)
                    {
                        sm.Material = materials[matIdx];
                    }
                }
            }

            // Children
            int childCount = br.ReadInt32();
            for (int i = 0; i < childCount; i++)
            {
                var child = LoadNodeRecursive(br, meshMap, materials, depth + 1);
                node.AddChild(child);
            }

            return node;
        }

        private static void WriteEmbeddedMeshPayload(BinaryWriter bw, Mesh mesh)
        {
            int vCount = mesh.Vertices.Length;
            int iCount = mesh.Indices.Length;
            bw.Write(vCount);
            bw.Write(iCount);

            WriteBlittableArray(bw.BaseStream, mesh.Vertices.AsSpan());
            WriteBlittableArray(bw.BaseStream, mesh.Indices.AsSpan());

            if (mesh.FlatBVH != null && mesh.TriIndices != null)
            {
                bw.Write(true);
                bw.Write(mesh.FlatBVH.Length);
                WriteBlittableArray(bw.BaseStream, mesh.FlatBVH.AsSpan());

                bw.Write(mesh.TriIndices.Length);
                WriteBlittableArray(bw.BaseStream, mesh.TriIndices.AsSpan());
            }
            else
            {
                bw.Write(false);
            }
        }

        private static Mesh ReadEmbeddedMeshPayload(BinaryReader br)
        {
            int vCount = br.ReadInt32();
            int iCount = br.ReadInt32();

            Vertex[] vertices = ReadBlittableArray<Vertex>(br, vCount);
            uint[] indices = ReadBlittableArray<uint>(br, iCount);

            var mesh = new Mesh(vertices, indices);

            if (br.ReadBoolean())
            {
                int nodesCount = br.ReadInt32();
                var bvhNodes = ReadBlittableArray<Vivid3D.Core.MeshBVH.GPUBVHNode>(br, nodesCount);

                int triIdxCount = br.ReadInt32();
                var triIndices = ReadBlittableArray<int>(br, triIdxCount);

                mesh.SetPrebuiltBVH(bvhNodes, triIndices);
            }
            else
            {
                mesh.EnsureBVH();
            }

            return mesh;
        }

        /// <summary>
        /// Single-copy load: allocate destination once (uninit) and ReadExactly into its bytes.
        /// Avoids ReadBytes + Cast.ToArray (temp byte[] + second array).
        /// </summary>
        private static T[] ReadBlittableArray<T>(BinaryReader br, int count) where T : unmanaged
        {
            if (count < 0)
                throw new InvalidDataException($"Invalid {typeof(T).Name} count: {count}");
            if (count == 0)
                return Array.Empty<T>();

            long byteCount = (long)count * Unsafe.SizeOf<T>();
            if (byteCount > int.MaxValue)
                throw new InvalidDataException($"Blob too large for {typeof(T).Name}[{count}]");

            var arr = GC.AllocateUninitializedArray<T>(count);
            br.ReadExactly(MemoryMarshal.AsBytes(arr.AsSpan()));
            return arr;
        }

        private static void WriteBlittableArray<T>(Stream stream, ReadOnlySpan<T> data) where T : unmanaged
        {
            if (data.IsEmpty) return;
            stream.Write(MemoryMarshal.AsBytes(data));
        }

        private static void WriteLodGroup(BinaryWriter bw, Mesh mesh)
        {
            if (mesh.LodGroup == null || mesh.LodGroup.Levels.Length <= 1)
            {
                bw.Write(false);
                return;
            }

            var group = mesh.LodGroup;
            bw.Write(true);
            bw.Write(group.LocalCenter.X);
            bw.Write(group.LocalCenter.Y);
            bw.Write(group.LocalCenter.Z);
            bw.Write(group.BoundingRadius);
            bw.Write(group.DistanceThresholds.Length);
            foreach (float threshold in group.DistanceThresholds)
                bw.Write(threshold);

            int extraCount = group.Levels.Length - 1;
            bw.Write(extraCount);
            for (int i = 1; i < group.Levels.Length; i++)
                WriteEmbeddedMeshPayload(bw, group.Levels[i]);
        }

        private static void ReadLodGroup(BinaryReader br, Mesh lod0)
        {
            if (!br.ReadBoolean())
                return;

            var center = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
            float radius = br.ReadSingle();
            int thresholdCount = br.ReadInt32();
            var thresholds = new float[thresholdCount];
            for (int i = 0; i < thresholdCount; i++)
                thresholds[i] = br.ReadSingle();

            int extraCount = br.ReadInt32();
            var levels = new Mesh[extraCount + 1];
            levels[0] = lod0;
            for (int i = 0; i < extraCount; i++)
                levels[i + 1] = ReadEmbeddedMeshPayload(br);

            lod0.LodGroup = MeshLodGroup.Create(lod0, levels, thresholds, center, radius);
        }

        private static void WriteOdoAsset(BinaryWriter bw, Mesh mesh)
        {
            if (mesh.OdoAsset == null || !mesh.OdoAsset.IsValid)
            {
                bw.Write(false);
                return;
            }

            var asset = mesh.OdoAsset;
            bw.Write(true);
            bw.Write(asset.Version);
            bw.Write(asset.MaxDepth);
            bw.Write(asset.RootGroupIndices.Length);
            for (int i = 0; i < asset.RootGroupIndices.Length; i++)
                bw.Write(asset.RootGroupIndices[i]);
            bw.Write(asset.Groups.Length);
            for (int i = 0; i < asset.Groups.Length; i++)
            {
                var group = asset.Groups[i];
                bw.Write(group.Depth);
                bw.Write(group.ClusterStart);
                bw.Write(group.ClusterCount);
                bw.Write(group.Error);
            }

            bw.Write(asset.Clusters.Length);
            for (int i = 0; i < asset.Clusters.Length; i++)
            {
                var cluster = asset.Clusters[i];
                bw.Write(cluster.GroupIndex);
                bw.Write(cluster.RefinedGroupIndex);
                bw.Write(cluster.LocalFirstIndex);
                bw.Write(cluster.IndexCount);
                bw.Write(cluster.VertexStart);
                bw.Write(cluster.VertexCount);
                bw.Write(cluster.LocalCenter.X);
                bw.Write(cluster.LocalCenter.Y);
                bw.Write(cluster.LocalCenter.Z);
                bw.Write(cluster.LocalRadius);
            }

            bw.Write(asset.Vertices.Length);
            for (int i = 0; i < asset.Vertices.Length; i++)
            {
                var vertex = asset.Vertices[i];
                bw.Write(vertex.SourceVertexIndex);
                bw.Write(vertex.Position.X);
                bw.Write(vertex.Position.Y);
                bw.Write(vertex.Position.Z);
                bw.Write(vertex.MorphTargetPosition.X);
                bw.Write(vertex.MorphTargetPosition.Y);
                bw.Write(vertex.MorphTargetPosition.Z);
                bw.Write(vertex.PackedNormal);
                bw.Write(vertex.UV.X);
                bw.Write(vertex.UV.Y);
                bw.Write(vertex.PackedTangent);
                bw.Write(vertex.PackedColor);
                bw.Write(vertex.LightmapUV.X);
                bw.Write(vertex.LightmapUV.Y);
            }

            bw.Write(asset.Indices.Length);
            for (int i = 0; i < asset.Indices.Length; i++)
            {
                bw.Write(asset.Indices[i]);
            }
        }

        private static void ReadOdoAsset(BinaryReader br, Mesh lod0)
        {
            if (!br.ReadBoolean())
            {
                lod0.OdoAsset = null;
                lod0.OdoBuildStatus = "missing_cached_odo";
                return;
            }

            int version = br.ReadInt32();
            int maxDepth = br.ReadInt32();
            int rootGroupCount = br.ReadInt32();
            var rootGroupIndices = new int[rootGroupCount];
            for (int i = 0; i < rootGroupCount; i++)
                rootGroupIndices[i] = br.ReadInt32();
            int groupCount = br.ReadInt32();
            var groups = new OdoGroup[groupCount];
            for (int i = 0; i < groupCount; i++)
            {
                groups[i] = new OdoGroup
                {
                    Depth = br.ReadInt32(),
                    ClusterStart = br.ReadInt32(),
                    ClusterCount = br.ReadInt32(),
                    Error = br.ReadSingle()
                };
            }

            int clusterCount = br.ReadInt32();
            var clusters = new OdoCluster[clusterCount];
            for (int i = 0; i < clusterCount; i++)
            {
                clusters[i] = new OdoCluster
                {
                    GroupIndex = br.ReadInt32(),
                    RefinedGroupIndex = br.ReadInt32(),
                    LocalFirstIndex = br.ReadInt32(),
                    IndexCount = br.ReadInt32(),
                    VertexStart = br.ReadInt32(),
                    VertexCount = br.ReadInt32(),
                    LocalCenter = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle()),
                    LocalRadius = br.ReadSingle()
                };
            }

            int vertexCount = br.ReadInt32();
            var vertices = new OdoClusterVertex[vertexCount];
            for (int i = 0; i < vertexCount; i++)
            {
                vertices[i] = new OdoClusterVertex
                {
                    SourceVertexIndex = br.ReadUInt32(),
                    Position = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle()),
                    MorphTargetPosition = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle()),
                    PackedNormal = br.ReadUInt32(),
                    UV = new Vector2(br.ReadSingle(), br.ReadSingle()),
                    PackedTangent = br.ReadUInt32(),
                    PackedColor = br.ReadUInt32(),
                    LightmapUV = new Vector2(br.ReadSingle(), br.ReadSingle())
                };
            }

            int indexCount = br.ReadInt32();
            var indices = new uint[indexCount];
            for (int i = 0; i < indexCount; i++)
                indices[i] = br.ReadUInt32();

            lod0.OdoAsset = new OdoAsset
            {
                Version = version,
                MaxDepth = maxDepth,
                RootGroupIndices = rootGroupIndices,
                Groups = groups,
                Clusters = clusters,
                Vertices = vertices,
                Indices = indices
            };
            lod0.OdoBuildStatus = lod0.OdoAsset.IsValid ? "valid_cached" : "invalid_cached_odo";
        }

        private static bool MeshesBinaryEqual(Mesh a, Mesh b)
        {
            if (ReferenceEquals(a, b))
                return true;
            if (a.Vertices.Length != b.Vertices.Length || a.Indices.Length != b.Indices.Length)
                return false;
            return MemoryMarshal.AsBytes(a.Vertices.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(b.Vertices.AsSpan()))
                && MemoryMarshal.AsBytes(a.Indices.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(b.Indices.AsSpan()));
        }

        private static long CalculateHash(ReadOnlySpan<byte> vData, ReadOnlySpan<byte> iData)
        {
            unchecked
            {
                long hash = 17;
                // Coarse filter before MeshesBinaryEqual — not cryptographic.
                hash = HashBytes(vData, hash);
                hash = HashBytes(iData, hash);
                return hash;
            }
        }

        private static long HashBytes(ReadOnlySpan<byte> data, long currentHash)
        {
            unchecked
            {
                long hash = currentHash;
                int len = data.Length;
                hash = hash * 31 + len;
                if (len == 0)
                    return hash;

                // Stride sample (~64 probes) so flipped normals / winding change the hash.
                int step = Math.Max(1, len / 64);
                for (int i = 0; i < len; i += step)
                    hash = hash * 31 + data[i];
                hash = hash * 31 + data[len - 1];
                return hash;
            }
        }

        private static List<string> BuildSearchDirs(string modelDir)
        {
            var dirs = new List<string>();
            if (Directory.Exists(modelDir))
                dirs.Add(modelDir);

            string? projectPath = GameManager.ProjectPath;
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
    }
}
