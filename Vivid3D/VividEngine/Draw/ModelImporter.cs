using Assimp;
using OpenTK.Mathematics;
using Vivid3D.World;
using Vivid3D.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Vivid3D.Draw
{
    /// <summary>Thrown when a skeletal model is imported without a resolvable albedo texture.</summary>
    public sealed class SkeletalImportException : Exception
    {
        public string? ModelPath { get; }
        public string? NodeName { get; }
        public string? MaterialName { get; }
        public string? ExpectedTexturePath { get; }
        public string? ExpectedTextureName { get; }
        public IReadOnlyList<string> TriedPaths { get; }

        public SkeletalImportException(
            string message,
            string? modelPath = null,
            string? nodeName = null,
            string? materialName = null,
            string? expectedTexturePath = null,
            IEnumerable<string>? triedPaths = null)
            : base(message)
        {
            ModelPath = modelPath;
            NodeName = nodeName;
            MaterialName = materialName;
            ExpectedTexturePath = expectedTexturePath;
            ExpectedTextureName = string.IsNullOrWhiteSpace(expectedTexturePath)
                ? null
                : Path.GetFileName(expectedTexturePath);
            TriedPaths = triedPaths?.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                         ?? (IReadOnlyList<string>)Array.Empty<string>();
        }

        /// <summary>Multi-line text for MessageBox / status UI.</summary>
        public string FormatUserMessage()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(Message);
            if (!string.IsNullOrWhiteSpace(ExpectedTextureName))
                sb.AppendLine($"Expected texture name: {ExpectedTextureName}");
            if (!string.IsNullOrWhiteSpace(ExpectedTexturePath))
                sb.AppendLine($"Expected texture path: {ExpectedTexturePath}");
            if (TriedPaths.Count > 0)
            {
                sb.AppendLine("Looked for:");
                foreach (string p in TriedPaths.Take(12))
                    sb.AppendLine($"  • {p}");
                if (TriedPaths.Count > 12)
                    sb.AppendLine($"  … and {TriedPaths.Count - 12} more");
            }
            return sb.ToString().TrimEnd();
        }
    }

    public class ImportedModel : IDisposable
    {
        public List<Mesh> Meshes { get; } = new List<Mesh>();
        public List<Material> Materials { get; } = new List<Material>();
        public GraphNode RootNode { get; set; } = new GraphNode { Name = "ImportedRoot" };
        public List<Tex2D> LoadedTextures { get; } = new List<Tex2D>();
        public List<AnimationClip> Animations { get; } = new List<AnimationClip>();
        public Skeleton? Skeleton { get; set; }

        /// <summary>
        /// Assimp rest locals captured in <see cref="PostLoadSetup"/> before armature marking.
        /// Used by viewmodel idle-delta so bind is never taken from a live animated instance.
        /// </summary>
        public Dictionary<string, BonePose> RestBindPoses { get; set; } =
            new Dictionary<string, BonePose>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Per-slot texture resolve results for the post-import report.</summary>
        public List<TextureImportRecord> TextureImportLog { get; } = new List<TextureImportRecord>();

        /// <summary>When false, <see cref="Dispose"/> does not destroy shared mesh/texture assets
        /// (used by scene instances cloned from a cached prototype).</summary>
        public bool OwnsSharedAssets { get; set; } = true;

        public void Dispose()
        {
            if (!OwnsSharedAssets)
                return;

            foreach (var mesh in Meshes)
                mesh.Dispose();
            foreach (var tex in LoadedTextures)
                tex.Dispose();
        }
    }

    public readonly struct TextureImportRecord
    {
        public string Material { get; }
        public string Slot { get; }
        public string Requested { get; }
        public string? ResolvedPath { get; }
        public bool Loaded { get; }

        public TextureImportRecord(string material, string slot, string requested, string? resolvedPath, bool loaded)
        {
            Material = material;
            Slot = slot;
            Requested = requested;
            ResolvedPath = resolvedPath;
            Loaded = loaded;
        }
    }

    public static class ModelImporter
    {
        /// <summary>
        /// Fast Assimp post-process set for first-time cooks.
        /// Deliberately omits <see cref="PostProcessSteps.CalculateTangentSpace"/> — Assimp's
        /// implementation uses a near-quadratic spatial neighbor search and is known to turn
        /// large FBX imports from ~30s into 25+ minutes (assimp#5544). Tangents are computed
        /// in-engine with an O(triangles) pass instead.
        /// </summary>
        private static readonly PostProcessSteps FastImportFlags =
            PostProcessSteps.Triangulate |
            PostProcessSteps.FlipUVs |
            PostProcessSteps.GenerateNormals |
            PostProcessSteps.GlobalScale;

        /// <summary>
        /// Assimp FBX importer emits per-component pivot channels like
        /// <c>mixamorig:LeftArm_$AssimpFbx$_Rotation</c>. These must collapse to the real bone name.
        /// </summary>
        private static readonly string[] AssimpFbxPivotSuffixes =
        {
            "_$AssimpFbx$_PreRotation",
            "_$AssimpFbx$_PostRotation",
            "_$AssimpFbx$_Rotation",
            "_$AssimpFbx$_Translation",
            "_$AssimpFbx$_Scaling",
            "_$AssimpFbx$_GeometricTranslation",
            "_$AssimpFbx$_GeometricRotation",
            "_$AssimpFbx$_GeometricScaling",
        };

        private static void ConfigureAssimpForFastImport(AssimpContext context)
        {
            // Collapse FBX pivot chains into one node per bone (Blender / Maya exports).
            // AssimpNet 5.0-beta1 (assimp issue #6114): with PreservePivots=false the node
            // hierarchy collapses, but animation channels can stay in pivot-local space.
            // ConvertAnimation merges *_$AssimpFbx$_* tracks by NormalizeBoneName, and
            // PostLoadSetup retargets FPS_Arms_Rig clips so frame 0 matches the imported
            // node bind (the hold pose from Blender's Pose_PistolReady / rest export).
            context.SetConfig(new Assimp.Configs.FBXPreservePivotsConfig(false));
            context.SetConfig(new Assimp.Configs.FBXImportCamerasConfig(false));
            context.SetConfig(new Assimp.Configs.FBXImportLightsConfig(false));
            context.SetConfig(new Assimp.Configs.FBXImportAllMaterialsConfig(false));
        }

        private static Scene? ImportAssimpFromFile(string filePath, Action<string>? stage = null)
        {
            NativeLibraryBootstrap.EnsureRegistered();
            stage?.Invoke($"creating AssimpContext (fast FBX config, flags={FastImportFlags})...");
            var context = new AssimpContext();
            ConfigureAssimpForFastImport(context);

            // Prefer path-based ImportFile: avoids a second full-file MemoryStream copy and lets
            // Assimp stream/mmap from disk (better for 100MB+ FBX).
            stage?.Invoke($"Assimp ImportFile START — {new FileInfo(filePath).Length / (1024.0 * 1024.0):F1} MB...");
            var scene = context.ImportFile(filePath, FastImportFlags);
            stage?.Invoke($"Assimp ImportFile DONE (scene={(scene != null)}, root={(scene?.RootNode != null)}, meshes={scene?.MeshCount ?? 0})");
            return scene;
        }

        private static Scene? ImportAssimpFromStream(Stream stream, string extension)
        {
            NativeLibraryBootstrap.EnsureRegistered();
            var context = new AssimpContext();
            ConfigureAssimpForFastImport(context);
            return context.ImportFileFromStream(stream, FastImportFlags, extension);
        }

        public static string StripNamespace(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            int idx = name.LastIndexOf(':');
            if (idx >= 0) name = name.Substring(idx + 1);
            idx = name.LastIndexOf('|');
            if (idx >= 0) name = name.Substring(idx + 1);
            return name;
        }

        public static string StripAssimpFbxPivotSuffix(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            foreach (string suffix in AssimpFbxPivotSuffixes)
            {
                if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    return name.Substring(0, name.Length - suffix.Length);
            }

            // Generic catch-all for future Assimp pivot tokens
            int marker = name.IndexOf("_$AssimpFbx$_", StringComparison.OrdinalIgnoreCase);
            if (marker >= 0)
                return name.Substring(0, marker);

            return name;
        }

        /// <summary>
        /// Normalizes bone / channel names for cross-file matching (Mixamo, Blender, Assimp FBX pivots).
        /// </summary>
        public static string NormalizeBoneName(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;

            // Strip Assimp pivot suffixes before namespace — names look like
            // "mixamorig:LeftArm_$AssimpFbx$_Rotation" (colon is the Mixamo namespace, not part of the suffix).
            name = StripAssimpFbxPivotSuffix(name);
            name = StripNamespace(name);
            if (name.StartsWith("mixamorig", StringComparison.OrdinalIgnoreCase))
                name = name.Substring("mixamorig".Length).TrimStart('_', ':');
            return name.Trim();
        }

        /// <summary>
        /// Merge TRS key tracks from <paramref name="src"/> into <paramref name="dst"/> when a slot is empty.
        /// Assimp FBX often splits one bone across Translation / Rotation / Scaling channels.
        /// </summary>
        public static void MergeAnimationChannelKeys(NodeAnimation dst, NodeAnimation src)
        {
            if (dst.PositionKeys.Count == 0 && src.PositionKeys.Count > 0)
            {
                foreach (var k in src.PositionKeys)
                    dst.PositionKeys.Add(k);
            }

            if (dst.RotationKeys.Count == 0 && src.RotationKeys.Count > 0)
            {
                foreach (var k in src.RotationKeys)
                    dst.RotationKeys.Add(k);
            }

            if (dst.ScalingKeys.Count == 0 && src.ScalingKeys.Count > 0)
            {
                foreach (var k in src.ScalingKeys)
                    dst.ScalingKeys.Add(k);
            }
        }

        /// <summary>
        /// Load animation data directly from Assimp (bypasses native mesh cache).
        /// Use for external animation FBX files that may not share the mesh cache layout.
        /// </summary>
        public static (AnimationClip Clip, Dictionary<string, BonePose> BindPoses) LoadAnimationSource(
            string filePath,
            int animationIndex = 0,
            string? preferredClipName = null)
        {
            string normalized = ResourceManager.NormalizePath(filePath);
            string extension = Path.GetExtension(normalized);
            if (string.IsNullOrEmpty(extension))
                extension = ".fbx";

            string physicalPath = ResourceManager.GetPath(normalized);
            string diskCachePath = physicalPath + ".lfm";

            // 1. Local cooked cache (.lfm beside source on disk) — skip if source is newer
            if (NativeModelCache.IsUsableCacheForSource(diskCachePath, physicalPath))
            {
                var cached = NativeModelCache.Load(diskCachePath, null);
                if (TryPickAnimationClip(cached, animationIndex, preferredClipName, out var cachedClip, out var cachedBinds))
                {
                    LogAnimationSourceLoad(normalized, cachedClip, cachedBinds.Count, "disk-lfm");
                    return (cachedClip, cachedBinds);
                }
            }

            // 2. Local raw source file
            if (File.Exists(physicalPath))
            {
                var result = LoadAnimationSourceFromAssimpBytes(
                    File.ReadAllBytes(physicalPath), extension, filePath, animationIndex);
                LogAnimationSourceLoad(normalized, result.Clip, result.BindPoses.Count, "disk-raw");
                return result;
            }

            // 3. Packed content / VFS (payload is usually cooked .lfm keyed as the .fbx path)
            byte[]? fileData = ResourceManager.LoadVFileData(normalized);
            if (fileData != null)
            {
                using (var ms = new MemoryStream(fileData))
                {
                    var cached = NativeModelCache.LoadFromStream(ms, null);
                    if (TryPickAnimationClip(cached, animationIndex, preferredClipName, out var cachedClip, out var cachedBinds))
                    {
                        LogAnimationSourceLoad(normalized, cachedClip, cachedBinds.Count, "vfs-lfm");
                        return (cachedClip, cachedBinds);
                    }
                }

                var assimpResult = LoadAnimationSourceFromAssimpBytes(fileData, extension, filePath, animationIndex);
                LogAnimationSourceLoad(normalized, assimpResult.Clip, assimpResult.BindPoses.Count, "vfs-raw");
                return assimpResult;
            }

            throw new FileNotFoundException($"Animation file not found: {filePath}");
        }

        private static (AnimationClip Clip, Dictionary<string, BonePose> BindPoses) LoadAnimationSourceFromAssimpBytes(
            byte[] fileData,
            string extension,
            string filePath,
            int animationIndex)
        {
            using var stream = new MemoryStream(fileData);
            var context = new AssimpContext();
            ConfigureAssimpForFastImport(context);

            var scene = context.ImportFileFromStream(
                stream,
                PostProcessSteps.Triangulate | PostProcessSteps.GlobalScale,
                extension);

            if (scene == null || scene.AnimationCount == 0)
                throw new Exception($"No animations found in: {filePath}");

            int idx = Math.Clamp(animationIndex, 0, scene.AnimationCount - 1);
            var clip = ConvertAnimation(scene.Animations[idx]);
            var bindPoses = ExtractAssimpBindPoses(scene.RootNode);
            return (clip, bindPoses);
        }

        private static bool TryPickAnimationClip(
            ImportedModel? model,
            int animationIndex,
            string? preferredClipName,
            out AnimationClip clip,
            out Dictionary<string, BonePose> bindPoses)
        {
            bindPoses = new Dictionary<string, BonePose>(StringComparer.OrdinalIgnoreCase);
            clip = null!;

            if (model == null || model.Animations.Count == 0)
                return false;

            AnimationClip? selected = null;
            if (!string.IsNullOrEmpty(preferredClipName))
            {
                selected = model.Animations.FirstOrDefault(a =>
                    string.Equals(a.Name, preferredClipName, StringComparison.OrdinalIgnoreCase));
            }

            selected ??= model.Animations[Math.Clamp(animationIndex, 0, model.Animations.Count - 1)];
            clip = selected;
            return true;
        }

        private static void LogAnimationSourceLoad(string normalized, AnimationClip clip, int bindCount, string source)
        {
            EngineDiagnostics.LogVerbose(
                $"[ModelImporter] LoadAnimationSource '{Path.GetFileName(normalized)}' ({source}): " +
                $"clip='{clip.Name}' channels={clip.Channels.Count} bindNodes={bindCount}");
        }

        /// <summary>
        /// Bind poses from an FBX/GLTF scene hierarchy (same Assimp path as mesh import).
        /// Use for cross-file animation retargeting — graph node locals may differ after scale bake.
        /// </summary>
        public static Dictionary<string, BonePose> LoadSceneBindPoses(string filePath)
        {
            if (!File.Exists(filePath))
                throw new FileNotFoundException($"Model file not found: {filePath}");

            byte[] fileData = File.ReadAllBytes(filePath);
            string extension = Path.GetExtension(filePath);

            using var stream = new MemoryStream(fileData);
            var context = new AssimpContext();
            ConfigureAssimpForFastImport(context);

            var scene = context.ImportFileFromStream(
                stream,
                PostProcessSteps.Triangulate | PostProcessSteps.GlobalScale,
                extension);

            if (scene?.RootNode == null)
                throw new Exception($"Failed to read scene bind poses: {filePath}");

            var poses = ExtractAssimpBindPoses(scene.RootNode);
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose(
                $"[ModelImporter] LoadSceneBindPoses '{Path.GetFileName(filePath)}': {poses.Count} nodes.");
            return poses;
        }

        private static Dictionary<string, BonePose> ExtractAssimpBindPoses(Assimp.Node? root)
        {
            var poses = new Dictionary<string, BonePose>(StringComparer.OrdinalIgnoreCase);
            if (root == null)
                return poses;

            void Traverse(Assimp.Node node)
            {
                string key = NormalizeBoneName(node.Name);
                if (!string.IsNullOrEmpty(key) && !poses.ContainsKey(key))
                {
                    node.Transform.Decompose(out var scale, out var rot, out var pos);
                    poses[key] = new BonePose
                    {
                        Position = new Vector3(pos.X, pos.Y, pos.Z),
                        Rotation = new OpenTK.Mathematics.Quaternion(rot.X, rot.Y, rot.Z, rot.W),
                        Scale = new Vector3(scale.X, scale.Y, scale.Z)
                    };
                }

                foreach (var child in node.Children)
                    Traverse(child);
            }

            Traverse(root);
            return poses;
        }

        public static string? ResolveSkeletonBoneName(string channelName, Skeleton skeleton)
        {
            string norm = NormalizeBoneName(channelName);
            if (string.IsNullOrEmpty(norm))
                return null;

            if (skeleton.BoneMapping.ContainsKey(norm))
                return norm;

            foreach (var bone in skeleton.Bones)
            {
                if (string.Equals(bone.Name, norm, StringComparison.OrdinalIgnoreCase))
                    return bone.Name;
                if (string.Equals(NormalizeBoneName(bone.Name), norm, StringComparison.OrdinalIgnoreCase))
                    return bone.Name;
            }

            foreach (var bone in skeleton.Bones)
            {
                string boneNorm = NormalizeBoneName(bone.Name);
                if (norm.Equals(boneNorm, StringComparison.OrdinalIgnoreCase))
                    return bone.Name;
                if (norm.EndsWith(boneNorm, StringComparison.OrdinalIgnoreCase) ||
                    boneNorm.EndsWith(norm, StringComparison.OrdinalIgnoreCase))
                    return bone.Name;
            }

            if (channelName.EndsWith(":" + norm, StringComparison.OrdinalIgnoreCase) ||
                channelName.EndsWith("|" + norm, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var bone in skeleton.Bones)
                {
                    if (string.Equals(bone.Name, norm, StringComparison.OrdinalIgnoreCase))
                        return bone.Name;
                }
            }

            return null;
        }

        public static ImportedModel Load(string filePath, Shader? shaderBound = null)
        {
            if (!File.Exists(filePath))
                throw new FileNotFoundException($"Model file not found: {filePath}");

            string cachePath = filePath + ".lfm";
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string fileName = Path.GetFileName(filePath);
            long fileBytes = new FileInfo(filePath).Length;

            void Stage(string msg)
            {
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[ModelImporter] [{sw.Elapsed.TotalSeconds:F2}s] {fileName}: {msg}");
                Console.Out.Flush();
            }

            // 1. Try to load from high-speed native cache (version + source mtime)
            Stage($"checking native cache ({cachePath})...");
            if (NativeModelCache.IsUsableCacheForSource(cachePath, filePath))
            {
                var cachedModel = NativeModelCache.Load(cachePath, shaderBound);
                if (cachedModel != null)
                {
                    sw.Stop();
                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[ModelImporter] Finished loading {fileName} in {sw.Elapsed.TotalMilliseconds:F2}ms (Native Cache Method)");
                    return cachedModel;
                }
            }
            else if (File.Exists(cachePath))
            {
                Stage("cache stale/outdated — deleting before recook...");
                try { File.Delete(cachePath); }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ModelImporter] Warning: could not delete stale cache: {ex.Message}");
                }
            }

            // 2. Fallback to slow Assimp parse if cache is missing or outdated
            Stage($"cache missing/outdated — First-Time Cook ({fileBytes / (1024.0 * 1024.0):F1} MB)");

            var scene = ImportAssimpFromFile(filePath, Stage);
            if (scene == null || scene.RootNode == null)
                throw new Exception($"Failed to load model: {filePath}");

            long assimpTime = sw.ElapsedMilliseconds;
            Stage($"InternalLoad START (meshes={scene.MeshCount}, mats={scene.MaterialCount}, anims={scene.AnimationCount})...");
            var model = InternalLoad(scene, Path.GetDirectoryName(filePath) ?? "", shaderBound, filePath);
            Stage("InternalLoad DONE");

            Stage("FinalizeImportedModelMeshes START...");
            FinalizeImportedModelMeshes(model, logFirstTimeCook: true, sourcePathHint: filePath);
            Stage("FinalizeImportedModelMeshes DONE");

            Stage($"NativeModelCache.Save START → {cachePath}");
            NativeModelCache.Save(model, cachePath);
            Stage("NativeModelCache.Save DONE");

            sw.Stop();
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[ModelImporter] Performance breakdown for {fileName}:");
            Console.WriteLine($"   Assimp Parse: {assimpTime}ms");
            Console.WriteLine($"   Engine Conversion: {sw.ElapsedMilliseconds - assimpTime}ms");
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[ModelImporter] Finished loading {fileName} in {sw.Elapsed.TotalMilliseconds:F2}ms (First-Time Cook)");
            Console.Out.Flush();

            return model;
        }

        public static ImportedModel LoadFromStream(Stream stream, string extension, string modelDir, Shader? shaderBound = null)
        {
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[ModelImporter] LoadFromStream (ext={extension}, flags={FastImportFlags})...");
            Console.Out.Flush();
            var scene = ImportAssimpFromStream(stream, extension);

            if (scene == null || scene.RootNode == null)
                throw new Exception($"Failed to load model from stream with extension {extension}");

            var model = InternalLoad(scene, modelDir, shaderBound, modelDir);
            FinalizeImportedModelMeshes(model, logFirstTimeCook: false);
            return model;
        }

        private static ImportedModel InternalLoad(Scene scene, string modelDir, Shader? shaderBound = null, string? modelPath = null)
        {
            var result = new ImportedModel();
            var stageSw = System.Diagnostics.Stopwatch.StartNew();
            void Stage(string msg)
            {
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[ModelImporter]   [conv {stageSw.Elapsed.TotalSeconds:F2}s] {msg}");
                Console.Out.Flush();
            }

            // Build search directories for heuristic-based texture discovery
            string? projectPath = GameManager.ProjectPath ?? ProjectInfo.CurrentProjectPath;
            Stage($"BuildSearchDirs (modelDir={modelDir})...");
            var searchDirs = BuildSearchDirs(modelDir, projectPath);
            Stage($"BuildSearchDirs done ({searchDirs.Count} dirs)");

            Stage($"Scene: {scene.MeshCount} meshes, {scene.MaterialCount} materials, {scene.AnimationCount} animations");

            // 0. Extract Animations
            Stage($"ConvertAnimations START ({scene.AnimationCount})...");
            for (int i = 0; i < scene.AnimationCount; i++)
            {
                result.Animations.Add(ConvertAnimation(scene.Animations[i]));
            }
            Stage($"ConvertAnimations DONE ({result.Animations.Count})");

            var sw = System.Diagnostics.Stopwatch.StartNew();
            // 1. Convert Materials (PBR)
            string? meshStem = !string.IsNullOrEmpty(modelPath)
                ? Path.GetFileNameWithoutExtension(modelPath)
                : Path.GetFileName(modelDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            Stage($"ConvertMaterials START ({scene.MaterialCount})...");
            for (int i = 0; i < scene.MaterialCount; i++)
            {
                if (i == 0 || (i + 1) % 25 == 0 || i + 1 == scene.MaterialCount)
                    Stage($"  material {i + 1}/{scene.MaterialCount}...");
                var mat = ConvertMaterialPBR(scene.Materials[i], shaderBound, searchDirs, result, meshStem, projectPath);
                mat = MaterialRegistry.GetOrRegister(mat);
                result.Materials.Add(mat);
            }
            long matTime = sw.ElapsedMilliseconds;
            Stage($"ConvertMaterials DONE ({matTime}ms)");

            // 2. Pre-scan for Global Skeleton and Convert Shared Meshes
            Stage($"Skeleton pre-scan START ({scene.MeshCount} meshes)...");
            for (int i = 0; i < scene.MeshCount; i++)
            {
                var aiMesh = scene.Meshes[i];
                if (aiMesh.HasBones)
                {
                    if (result.Skeleton == null) result.Skeleton = new Skeleton();
                    foreach (var aiBone in aiMesh.Bones)
                    {
                        var m = aiBone.OffsetMatrix;
                        var offset = new Matrix4(
                            m.A1, m.B1, m.C1, m.D1,
                            m.A2, m.B2, m.C2, m.D2,
                            m.A3, m.B3, m.C3, m.D3,
                            m.A4, m.B4, m.C4, m.D4
                        );
                        string cleanName = NormalizeBoneName(aiBone.Name);
                        result.Skeleton.AddBone(cleanName, offset);
                    }
                }
            }
            Stage($"Skeleton pre-scan DONE (bones={result.Skeleton?.Bones.Count ?? 0})");

            // 2. On-Demand Mesh Generation Registry (to handle mesh sharing)
            var generatedMeshes = new Dictionary<int, Mesh>();

            // 3. Convert Node Hierarchy (This will now drive mesh generation at the correct scale)
            Stage("ConvertNode hierarchy START...");
            result.RootNode = ConvertNode(scene.RootNode, scene, result.Materials, result.Skeleton, generatedMeshes, result, null, 0);
            Stage($"ConvertNode DONE (meshes built={generatedMeshes.Count}, model.Meshes={result.Meshes.Count})");

            // 4. Run Post-Load Setup (Bone Linking, Animator, etc)
            Stage("PostLoadSetup START...");
            PostLoadSetup(result);
            Stage("PostLoadSetup DONE");

            Stage("RequireSkeletalAlbedoTextures START...");
            RequireSkeletalAlbedoTextures(result, modelPath ?? modelDir);
            Stage("RequireSkeletalAlbedoTextures DONE");

            sw.Stop();
            Console.WriteLine($"   -> Materials/Textures: {matTime}ms");
            Console.WriteLine($"   -> Total Conversion: {sw.ElapsedMilliseconds}ms");
            Console.Out.Flush();

            LogTextureImportReport(result, modelPath ?? modelDir);
            return result;
        }

        private static void LogTextureImportReport(ImportedModel model, string? sourceHint)
        {
            string label = string.IsNullOrWhiteSpace(sourceHint)
                ? "(model)"
                : Path.GetFileName(sourceHint);

            var loaded = model.TextureImportLog.Where(r => r.Loaded).ToList();
            var missing = model.TextureImportLog.Where(r => !r.Loaded).ToList();

            // Also surface maps that heuristics attached without going through ResolveAndLoad
            foreach (var matObj in model.Materials)
            {
                if (matObj is not MaterialPBR pbr)
                    continue;
                void NoteLoaded(string slot, Tex2D? tex)
                {
                    if (tex == null || string.IsNullOrEmpty(tex.Path))
                        return;
                    bool already = model.TextureImportLog.Any(r =>
                        r.Loaded
                        && string.Equals(r.ResolvedPath, tex.Path, StringComparison.OrdinalIgnoreCase));
                    if (!already)
                        loaded.Add(new TextureImportRecord(pbr.Name ?? "?", slot, Path.GetFileName(tex.Path), tex.Path, true));
                }
                NoteLoaded("Albedo", pbr.AlbedoMap);
                NoteLoaded("Normal", pbr.NormalMap);
                NoteLoaded("Metallic", pbr.MetallicMap);
                NoteLoaded("Roughness", pbr.RoughnessMap);
                NoteLoaded("AO", pbr.AOMap);
                NoteLoaded("Emissive", pbr.EmissiveMap);
                NoteLoaded("Height", pbr.HeightMap);
            }

            Console.WriteLine();
            Console.WriteLine($"========== Texture Import Report: {label} ==========");
            Console.WriteLine($"Loaded ({loaded.Count}):");
            if (loaded.Count == 0)
                Console.WriteLine("  (none)");
            else
            {
                foreach (var r in loaded)
                {
                    string where = r.ResolvedPath ?? r.Requested;
                    Console.WriteLine($"  ✓ [{r.Material}] {r.Slot}: {where}");
                }
            }

            Console.WriteLine($"Missing ({missing.Count}):");
            if (missing.Count == 0)
                Console.WriteLine("  (none)");
            else
            {
                foreach (var r in missing)
                    Console.WriteLine($"  ✗ [{r.Material}] {r.Slot}: {r.Requested}");
            }
            Console.WriteLine("======================================================");
            Console.Out.Flush();
        }

        private static void FinalizeImportedModelMeshes(ImportedModel model, bool logFirstTimeCook, string? sourcePathHint = null)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[ModelImporter] Finalize: EnsureBVH for {model.Meshes.Count} mesh(es)...");
            Console.Out.Flush();
            for (int i = 0; i < model.Meshes.Count; i++)
            {
                var mesh = model.Meshes[i];
                // Imported FBX and other source meshes retain only their original geometry.
                // Legacy LOD and ODO generation are globally disabled.
                mesh.LodGroup = null;
                mesh.OdoAsset = null;
                if (i == 0 || (i + 1) % 50 == 0 || i + 1 == model.Meshes.Count)
                {
                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[ModelImporter]   EnsureBVH {i + 1}/{model.Meshes.Count} ({sw.Elapsed.TotalSeconds:F2}s)...");
                    Console.Out.Flush();
                }
                mesh.EnsureBVH();
            }
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[ModelImporter] Finalize DONE in {sw.Elapsed.TotalMilliseconds:F0}ms");
            Console.Out.Flush();
        }

        public static void PostLoadSetup(ImportedModel model)
        {
            if (model.RootNode == null) return;

            // Collapse Assimp FBX pivot channel names onto skeleton bones (also fixes older .lfm caches).
            // Read graph binds BEFORE LinkBoneNodes marks armatures: LocalRotation then returns
            // OffsetRotationMatrix, which is still identity, not the imported bone rotation.
            if (model.Skeleton != null && model.Animations.Count > 0)
            {
                for (int i = 0; i < model.Animations.Count; i++)
                    model.Animations[i] = AnimationBlender.RemapClipToSkeleton(model.Animations[i], model.Skeleton);

                // FPS_Arms_Rig: Blender action keys (Pose_PistolReady space) do not match the
                // imported node locals. RlFpsController plays those clips as deltas on the
                // captured hold — do not bake a retarget into the shared clip cache here.
            }

            // 1. Add Animator if we have animations
            if (model.Animations.Count > 0)
            {
                var animator = model.RootNode.GetComponent<AnimatorComponent>() ?? model.RootNode.AddComponent<AnimatorComponent>();
                animator.Animations.Clear();
                animator.Animations.AddRange(model.Animations);
                if (string.IsNullOrEmpty(animator.CurrentAnimation))
                    animator.CurrentAnimation = model.Animations[0].Name;
            }

            // 2. Shared Bone Nodes and Matrices for the whole model
            if (model.Skeleton != null)
            {
                // Capture Assimp rest BEFORE LinkBoneNodes marks IsArmatureNode — after that,
                // LocalRotation multiplies Offset and bind capture for idle-delta can be wrong.
                if (model.RestBindPoses.Count == 0)
                    CaptureRestBindPoses(model);

                var sharedBoneNodes = new Dictionary<int, GraphNode>();
                var sharedMatrices = new Matrix4[100];
                for (int i = 0; i < 100; i++) sharedMatrices[i] = Matrix4.Identity;

                LinkBoneNodes(model.RootNode, model.Skeleton, sharedBoneNodes);

                // Assign to all skeletal components across the whole model hierarchy
                foreach (var node in GetAllNodes(model.RootNode))
                {
                    foreach (var component in node.Components)
                    {
                        if (component is SkeletalMeshComponent skel)
                        {
                            skel.BoneNodes = sharedBoneNodes;
                            skel.BoneMatrices = sharedMatrices;
                            skel.Skeleton = model.Skeleton;
                            skel.ModelRoot = model.RootNode;
                        }
                    }
                }
            }
        }

        static void CaptureRestBindPoses(ImportedModel model)
        {
            if (model.RootNode == null || model.Skeleton == null)
                return;

            var allNodes = GetAllNodes(model.RootNode);
            var poses = new Dictionary<string, BonePose>(StringComparer.OrdinalIgnoreCase);
            foreach (var bone in model.Skeleton.Bones)
            {
                string key = NormalizeBoneName(bone.Name);
                if (string.IsNullOrEmpty(key) || poses.ContainsKey(key))
                    continue;
                var node = FindNodeFuzzy(allNodes, bone.Name);
                if (node == null)
                    continue;
                poses[key] = BonePose.FromNode(node);
            }
            model.RestBindPoses = poses;
        }

        private static AnimationClip ConvertAnimation(Animation aiAnim)
        {
            var clip = new AnimationClip
            {
                Name = aiAnim.Name ?? "Animation",
                Duration = (float)aiAnim.DurationInTicks,
                TicksPerSecond = (float)(aiAnim.TicksPerSecond != 0 ? aiAnim.TicksPerSecond : 25.0f)
            };

            foreach (var channel in aiAnim.NodeAnimationChannels)
            {
                // Collapse Assimp FBX pivot channels onto the real bone name and merge TRS tracks.
                string boneKey = NormalizeBoneName(channel.NodeName);
                if (string.IsNullOrEmpty(boneKey))
                    boneKey = channel.NodeName;

                var nodeAnim = new NodeAnimation { NodeName = boneKey };
                foreach (var key in channel.PositionKeys)
                    nodeAnim.PositionKeys.Add(new VectorKey { Time = (float)key.Time, Value = new Vector3(key.Value.X, key.Value.Y, key.Value.Z) });
                foreach (var key in channel.RotationKeys)
                    nodeAnim.RotationKeys.Add(new QuatKey { Time = (float)key.Time, Value = new OpenTK.Mathematics.Quaternion(key.Value.X, key.Value.Y, key.Value.Z, key.Value.W) });
                foreach (var key in channel.ScalingKeys)
                    nodeAnim.ScalingKeys.Add(new VectorKey { Time = (float)key.Time, Value = new Vector3(key.Value.X, key.Value.Y, key.Value.Z) });

                if (clip.Channels.TryGetValue(boneKey, out var existing))
                    MergeAnimationChannelKeys(existing, nodeAnim);
                else
                    clip.Channels[boneKey] = nodeAnim;
            }

            return clip;
        }

        private static MaterialPBR ConvertMaterialPBR(
            Assimp.Material aiMat,
            Shader? shader,
            List<string> searchDirs,
            ImportedModel model,
            string? meshStem = null,
            string? projectPath = null)
        {
            var mat = new MaterialPBR(shader);
            mat.Name = aiMat.HasName ? aiMat.Name : "Unnamed";

            // Basic color
            if (aiMat.HasColorDiffuse)
            {
                var c = aiMat.ColorDiffuse;
                mat.AlbedoColor = new Vector4(c.R, c.G, c.B, c.A);
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[ModelImporter] Material '{mat.Name}' imported AlbedoColor: {mat.AlbedoColor}");
                if (mat.AlbedoColor.Xyz.LengthSquared < 0.0001f)
                {
                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[ModelImporter]   -> AlbedoColor is near-zero, resetting to Vector4.One");
                    mat.AlbedoColor = Vector4.One;
                }
            }
            
            // Do NOT map Assimp specular RGB → metallic. Classic FBX specular is colour specular,
            // not metalness; treating it as metal kills diffuse (Sketchfab/glTF default metalness = 0).
            // Dedicated Metalness textures / packed ORM maps set metallic via maps below.

            if (aiMat.HasShininess)
            {
                // Shininess is usually the inverse of roughness in older workflows
                float shininess = aiMat.Shininess;
                mat.Roughness = Math.Clamp(1.0f - (shininess / 100.0f), 0.05f, 1.0f);
            }

            if (aiMat.HasColorEmissive)
            {
                var e = aiMat.ColorEmissive;
                mat.EmissiveColor = new Vector3(e.R, e.G, e.B);
            }

            // 1. Load Maps. First from Assimp slots, then from heuristics
            string? albedoPath = aiMat.HasTextureDiffuse ? aiMat.TextureDiffuse.FilePath : null;
            // Height/displacement is not a tangent-space normal map. Treating it as one causes
            // invalid TBN vectors and the sparkly highlights seen on many FBX assets.
            string? normalPath = aiMat.HasTextureNormal ? aiMat.TextureNormal.FilePath : null;
            // Classic FBX specular maps encode coloured/specular workflow data, not metalness.
            // Metalness is populated only from a dedicated slot or a recognised packed ORM map.
            string? metallicPath = null;
            string? roughnessPath = null; // Assimp often has no dedicated Roughness; Fab uses packed metallicroughness
            // AO / Emissive / Height texture slots are ignored on import.

            // Prefer dedicated Assimp Metalness / Roughness slots when present and not packed.
            foreach (var slot in aiMat.GetMaterialTextures(TextureType.Metalness))
            {
                if (!string.IsNullOrWhiteSpace(slot.FilePath) && !TextureImporter.IsPackedMetallicRoughnessPath(slot.FilePath))
                {
                    metallicPath = slot.FilePath;
                    break;
                }
            }
            foreach (var slot in aiMat.GetMaterialTextures(TextureType.Roughness))
            {
                if (!string.IsNullOrWhiteSpace(slot.FilePath) && !TextureImporter.IsPackedMetallicRoughnessPath(slot.FilePath))
                {
                    roughnessPath = slot.FilePath;
                    break;
                }
            }

            // Packed RM/ORM is a fallback only — never stuff it into the metallic slot, which
            // used to skip dedicated *_metallic / *_roughness siblings (HotelBed_metallic.JPEG + HotelBed_rm.PNG).
            string? packedMetalRoughPath = FindPackedMetallicRoughnessPath(aiMat, searchDirs, projectPath);

            mat.ImportedAlbedoSourcePath = albedoPath;
            mat.AlbedoMap = ResolveAndLoad(albedoPath, "Albedo", searchDirs, model, mat.Name, projectPath);
            mat.NormalMap = ResolveAndLoad(normalPath, "Normal", searchDirs, model, mat.Name, projectPath);
            mat.MetallicMap = ResolveAndLoad(metallicPath, "Metalic", searchDirs, model, mat.Name, projectPath);
            mat.RoughnessMap = ResolveAndLoad(roughnessPath, "Roughness", searchDirs, model, mat.Name, projectPath);
            // Scene/model import skips AO and Height maps (IO/GPU cost). Emissive maps ARE loaded
            // (city lights, glowing panels); FBX exporters write EmissiveColor = white with the map as the mask.
            mat.AOMap = null;
            string? emissivePath = aiMat.HasTextureEmissive ? aiMat.TextureEmissive.FilePath : null;
            mat.EmissiveMap = ResolveAndLoad(emissivePath, "Emissive", searchDirs, model, mat.Name, projectPath);
            // A white emissive colour without its map would be a flat white glow over the whole mesh.
            if (aiMat.HasTextureEmissive && mat.EmissiveMap == null)
                mat.EmissiveColor = Vector3.Zero;
            mat.HeightMap = null;

            // Only rediscover sibling maps when Assimp (or a packed RM tip) authored at least one
            // path. Untextured FBX materials must stay lit-only — never invent maps from Content/.
            // Exception: meshStem + local dirs only (Guard1_albedo next to Guard1.fbx). Tripo/DefaultMaterial
            // often embeds no diffuse path; skeletal import still requires albedo beside the mesh.
            bool hadAssimpMapTip =
                !string.IsNullOrWhiteSpace(albedoPath)
                || !string.IsNullOrWhiteSpace(normalPath)
                || !string.IsNullOrWhiteSpace(metallicPath)
                || !string.IsNullOrWhiteSpace(roughnessPath)
                || !string.IsNullOrWhiteSpace(packedMetalRoughPath)
                || mat.AlbedoMap != null
                || mat.NormalMap != null
                || mat.MetallicMap != null
                || mat.RoughnessMap != null;

            if (hadAssimpMapTip)
            {
                // Expand once before heuristics so sibling maps can be found anywhere in the project.
                if (!string.IsNullOrWhiteSpace(projectPath))
                    TextureImporter.AppendAllProjectSubdirectories(searchDirs, projectPath);

                // Heuristic / folder scan — dedicated metallic/roughness first, packed RM leftovers.
                string? baseMap = albedoPath ?? normalPath ?? packedMetalRoughPath ?? metallicPath ?? mat.AlbedoMap?.Path;
                TextureImporter.ApplyMissingPBRMaps(
                    mat,
                    baseMap,
                    searchDirs,
                    "ModelImporter",
                    meshStem: meshStem);

                if (packedMetalRoughPath != null)
                    TextureImporter.ApplyPackedMetallicRoughnessMaps(mat, packedMetalRoughPath, searchDirs, "ModelImporter");
            }
            else if (!string.IsNullOrWhiteSpace(meshStem) && mat.AlbedoMap == null)
            {
                // Local searchDirs only (model dir + parents) — no full-project recurse.
                TextureImporter.ApplyMissingPBRMaps(
                    mat,
                    baseMapPath: null,
                    searchDirs,
                    "ModelImporter",
                    meshStem: meshStem);
            }

            TrackPBRMapTextures(mat, model);

            MaterialPBR.EnsureEmissiveDefaults(mat);

            return mat;
        }

        private static string? FindPackedMetallicRoughnessPath(Assimp.Material aiMat, List<string> searchDirs, string? projectPath)
        {
            var candidates = new List<string?>();

            void AddSlot(string? path)
            {
                if (!string.IsNullOrWhiteSpace(path))
                    candidates.Add(path);
            }

            if (aiMat.HasTextureSpecular) AddSlot(aiMat.TextureSpecular.FilePath);
            if (aiMat.HasTextureDiffuse) AddSlot(aiMat.TextureDiffuse.FilePath);
            if (aiMat.HasTextureAmbient) AddSlot(aiMat.TextureAmbient.FilePath);
            if (aiMat.HasTextureAmbientOcclusion) AddSlot(aiMat.TextureAmbientOcclusion.FilePath);
            if (aiMat.HasTextureEmissive) AddSlot(aiMat.TextureEmissive.FilePath);
            if (aiMat.HasTextureNormal) AddSlot(aiMat.TextureNormal.FilePath);
            if (aiMat.HasTextureHeight) AddSlot(aiMat.TextureHeight.FilePath);
            if (aiMat.HasTextureDisplacement) AddSlot(aiMat.TextureDisplacement.FilePath);
            if (aiMat.HasTextureOpacity) AddSlot(aiMat.TextureOpacity.FilePath);
            if (aiMat.HasTextureReflection) AddSlot(aiMat.TextureReflection.FilePath);
            if (aiMat.HasTextureLightMap) AddSlot(aiMat.TextureLightMap.FilePath);

            foreach (var slot in aiMat.GetMaterialTextures(TextureType.Metalness))
                AddSlot(slot.FilePath);
            foreach (var slot in aiMat.GetMaterialTextures(TextureType.Roughness))
                AddSlot(slot.FilePath);
            foreach (var slot in aiMat.GetMaterialTextures(TextureType.Unknown))
                AddSlot(slot.FilePath);

            // Catch-all for any remaining typed slots (Fab / glTF exports vary)
            foreach (var slot in aiMat.GetAllMaterialTextures())
                AddSlot(slot.FilePath);

            foreach (string? path in candidates)
            {
                if (!TextureImporter.IsPackedMetallicRoughnessPath(path))
                    continue;

                if (File.Exists(path!))
                    return path;

                string fileName = Path.GetFileName(path!);
                foreach (var dir in searchDirs)
                {
                    if (dir.StartsWith(".__", StringComparison.Ordinal))
                        continue;
                    string candidate = Path.Combine(dir, fileName);
                    if (File.Exists(candidate))
                        return candidate;
                }

                string? projectHit = TextureImporter.FindFileInProjectTree(projectPath, fileName);
                if (projectHit != null)
                    return projectHit;
            }

            return null;
        }

        private static void TrackPBRMapTextures(MaterialPBR mat, ImportedModel model)
        {
            foreach (var tex in new Tex2D?[] { mat.AlbedoMap, mat.NormalMap, mat.MetallicMap, mat.RoughnessMap, mat.AOMap, mat.EmissiveMap, mat.HeightMap })
            {
                if (tex != null && !model.LoadedTextures.Contains(tex))
                    model.LoadedTextures.Add(tex);
            }
        }

        private static Tex2D? ResolveAndLoad(
            string? path,
            string type,
            List<string> searchDirs,
            ImportedModel model,
            string? materialName,
            string? projectPath)
        {
            if (string.IsNullOrEmpty(path)) return null;

            // Packed metallicroughness must go through the channel-split path, not as a single map.
            if (TextureImporter.IsPackedMetallicRoughnessPath(path))
                return null;

            string matLabel = string.IsNullOrWhiteSpace(materialName) ? "?" : materialName;
            string requested = Path.GetFileName(path);

            string? absolutePath = TextureImporter.ResolveExistingPath(path, searchDirs);
            if (absolutePath == null && !string.IsNullOrWhiteSpace(projectPath))
            {
                absolutePath = TextureImporter.FindFileInProjectTree(projectPath, path);
                if (absolutePath != null)
                {
                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[ModelImporter]   → {type} found via project-wide search: {absolutePath}");
                    string? hitDir = Path.GetDirectoryName(absolutePath);
                    if (!string.IsNullOrEmpty(hitDir)
                        && !searchDirs.Contains(hitDir, StringComparer.OrdinalIgnoreCase))
                        searchDirs.Add(hitDir);
                }
            }

            if (absolutePath == null)
            {
                Console.WriteLine($"[ModelImporter]   ✗ {type} not found (scanned local dirs + project tree): {requested}");
                EngineDiagnostics.LogTextureFailed("ModelImporter", type, path);
                model.TextureImportLog.Add(new TextureImportRecord(matLabel, type, requested, null, false));
                return null;
            }

            if (!string.Equals(absolutePath, path, StringComparison.OrdinalIgnoreCase) && !File.Exists(path))
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[ModelImporter]   → {type} relocated: {requested} → {absolutePath}");

            try
            {
                var tex = ResourceManager.LoadTexture(absolutePath, forGuiPreview: false, applyTextureQuality: true);
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[ModelImporter]   ✓ {type} found in Slot: {Path.GetFileName(absolutePath)}");
                EngineDiagnostics.LogTextureLoaded("ModelImporter", type, absolutePath);
                model.LoadedTextures.Add(tex);
                model.TextureImportLog.Add(new TextureImportRecord(matLabel, type, requested, absolutePath, true));
                return tex;
            }
            catch (ImageLoadException ex)
            {
                Console.WriteLine($"[ModelImporter]   ✗ {type} failed to load: {ex.Message}");
                EngineDiagnostics.LogTextureFailed("ModelImporter", type, absolutePath);
                model.TextureImportLog.Add(new TextureImportRecord(matLabel, type, requested, absolutePath, false));
                return null;
            }
        }

        private static List<string> BuildSearchDirs(string modelDir, string? projectPath)
        {
            // Keep this cheap: full-project AllDirectories walks hang large projects (NegativePlus, etc.).
            var dirs = new List<string>();
            void Add(string? path)
            {
                if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                    return;
                if (!dirs.Contains(path, StringComparer.OrdinalIgnoreCase))
                    dirs.Add(path);
            }

            Add(modelDir);

            try
            {
                var cur = new DirectoryInfo(modelDir);
                string? projectFull = null;
                if (!string.IsNullOrWhiteSpace(projectPath))
                {
                    try { projectFull = Path.GetFullPath(projectPath); } catch { /* ignore */ }
                }

                for (int i = 0; i < 10 && cur != null; i++, cur = cur.Parent)
                {
                    Add(cur.FullName);
                    if (projectFull != null &&
                        string.Equals(cur.FullName, projectFull, StringComparison.OrdinalIgnoreCase))
                        break;
                }
            }
            catch { /* ignore */ }

            if (!string.IsNullOrWhiteSpace(projectPath))
            {
                Add(projectPath);
                foreach (string name in new[]
                         { "Content", "content", "Assets", "assets", "Textures", "textures", "Materials", "materials" })
                    Add(Path.Combine(projectPath, name));
            }

            try
            {
                if (Directory.Exists(modelDir))
                {
                    foreach (string sub in Directory.EnumerateDirectories(modelDir))
                    {
                        string n = Path.GetFileName(sub);
                        if (n.Contains("tex", StringComparison.OrdinalIgnoreCase)
                            || n.Contains("mat", StringComparison.OrdinalIgnoreCase)
                            || n.Equals("maps", StringComparison.OrdinalIgnoreCase)
                            || n.Equals("textures", StringComparison.OrdinalIgnoreCase)
                            || n.Equals("materials", StringComparison.OrdinalIgnoreCase)
                            || n.EndsWith(".fbm", StringComparison.OrdinalIgnoreCase))
                            Add(sub);
                    }
                }
            }
            catch { /* ignore */ }

            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[ModelImporter] BuildSearchDirs: {dirs.Count} dirs (no full-project recurse)");
            Console.Out.Flush();
            return dirs;
        }

        /// <summary>
        /// O(triangles) tangent generation (accumulate + Gram-Schmidt).
        /// Replaces Assimp CalculateTangentSpace which is pathologically slow on dense meshes.
        /// </summary>
        private static Vector3[] ComputeFastTangents(Assimp.Mesh aiMesh, float scale)
        {
            int count = aiMesh.VertexCount;
            var tanAcc = new Vector3[count];
            var uvs = aiMesh.TextureCoordinateChannels[0];

            foreach (var face in aiMesh.Faces)
            {
                if (face.IndexCount != 3)
                    continue;

                int i0 = face.Indices[0];
                int i1 = face.Indices[1];
                int i2 = face.Indices[2];

                var p0 = aiMesh.Vertices[i0];
                var p1 = aiMesh.Vertices[i1];
                var p2 = aiMesh.Vertices[i2];
                Vector3 v0 = new((float)p0.X * scale, (float)p0.Y * scale, (float)p0.Z * scale);
                Vector3 v1 = new((float)p1.X * scale, (float)p1.Y * scale, (float)p1.Z * scale);
                Vector3 v2 = new((float)p2.X * scale, (float)p2.Y * scale, (float)p2.Z * scale);

                Vector2 w0 = new((float)uvs[i0].X, (float)uvs[i0].Y);
                Vector2 w1 = new((float)uvs[i1].X, (float)uvs[i1].Y);
                Vector2 w2 = new((float)uvs[i2].X, (float)uvs[i2].Y);

                Vector3 e1 = v1 - v0;
                Vector3 e2 = v2 - v0;
                Vector2 d1 = w1 - w0;
                Vector2 d2 = w2 - w0;
                float denom = d1.X * d2.Y - d2.X * d1.Y;
                if (MathF.Abs(denom) < 1e-8f)
                    continue;

                float r = 1f / denom;
                Vector3 t = (e1 * d2.Y - e2 * d1.Y) * r;
                tanAcc[i0] += t;
                tanAcc[i1] += t;
                tanAcc[i2] += t;
            }

            for (int i = 0; i < count; i++)
            {
                Vector3 n = aiMesh.HasNormals
                    ? new Vector3(aiMesh.Normals[i].X, aiMesh.Normals[i].Y, aiMesh.Normals[i].Z)
                    : Vector3.UnitY;
                Vector3 t = tanAcc[i];
                if (t.LengthSquared < 1e-12f)
                {
                    tanAcc[i] = Vector3.UnitX;
                    continue;
                }

                t -= n * Vector3.Dot(n, t);
                float lenSq = t.LengthSquared;
                tanAcc[i] = lenSq > 1e-12f ? Vector3.Normalize(t) : Vector3.UnitX;
            }

            return tanAcc;
        }

        private static Mesh ConvertMesh(Assimp.Mesh aiMesh, Skeleton? globalSkeleton, float scale = 1.0f, string? parentNodeName = null)
        {
            var vertices = new Vertex[aiMesh.VertexCount];
            bool hasNormals = aiMesh.HasNormals;
            bool hasUVs = aiMesh.HasTextureCoords(0);
            bool hasTangents = aiMesh.HasTangentBasis;
            bool hasColors = aiMesh.HasVertexColors(0);

            Vector3[]? fastTangents = null;
            if (!hasTangents && hasNormals && hasUVs && aiMesh.VertexCount > 0)
                fastTangents = ComputeFastTangents(aiMesh, scale);

            Assimp.Vector3D ResolveTangent(int i)
            {
                if (hasTangents)
                    return aiMesh.Tangents[i];
                if (fastTangents != null)
                {
                    var t = fastTangents[i];
                    return new Assimp.Vector3D(t.X, t.Y, t.Z);
                }
                return new Assimp.Vector3D(1, 0, 0);
            }

            if (globalSkeleton != null)
            {
                var boneWeightsPerVertex = new List<(int id, float weight)>[aiMesh.VertexCount];
                for (int i = 0; i < aiMesh.VertexCount; i++) boneWeightsPerVertex[i] = new List<(int, float)>();

                if (aiMesh.HasBones)
                {
                    for (int i = 0; i < aiMesh.BoneCount; i++)
                    {
                        var aiBone = aiMesh.Bones[i];
                        string cleanName = NormalizeBoneName(aiBone.Name);
                        int boneId = globalSkeleton.BoneMapping[cleanName];

                        foreach (var weight in aiBone.VertexWeights)
                        {
                            boneWeightsPerVertex[weight.VertexID].Add((boneId, weight.Weight));
                        }
                    }
                }
                else if (!string.IsNullOrEmpty(parentNodeName))
                {
                    string cleanName = StripNamespace(parentNodeName);
                    // "Skin" 100% to node if in skeletal model but no specific bones
                    globalSkeleton.AddBone(cleanName, Matrix4.Identity);
                    int boneId = globalSkeleton.BoneMapping[cleanName];
                    for (int i = 0; i < aiMesh.VertexCount; i++)
                    {
                        boneWeightsPerVertex[i].Add((boneId, 1.0f));
                    }
                }

                for (int i = 0; i < aiMesh.VertexCount; i++)
                {
                    var p = aiMesh.Vertices[i];
                    var n = hasNormals ? aiMesh.Normals[i] : new Assimp.Vector3D(0, 1, 0);
                    var uv = hasUVs ? aiMesh.TextureCoordinateChannels[0][i] : new Assimp.Vector3D(0, 0, 0);
                    var tan = ResolveTangent(i);
                    var c = hasColors ? aiMesh.VertexColorChannels[0][i] : new Color4D(1.0f, 1.0f, 1.0f, 1.0f);

                    var bWeights = Vector4.Zero;
                    var bIndices = new Vector4i(-1, -1, -1, -1);
                    var weights = boneWeightsPerVertex[i].OrderByDescending(w => w.weight).Take(4).ToList();
                    
                    for (int w = 0; w < weights.Count; w++)
                    {
                        if (w == 0) { bIndices.X = weights[w].id; bWeights.X = weights[w].weight; }
                        if (w == 1) { bIndices.Y = weights[w].id; bWeights.Y = weights[w].weight; }
                        if (w == 2) { bIndices.Z = weights[w].id; bWeights.Z = weights[w].weight; }
                        if (w == 3) { bIndices.W = weights[w].id; bWeights.W = weights[w].weight; }
                    }
                    vertices[i] = new Vertex(
                        new Vector3((float)p.X * scale, (float)p.Y * scale, (float)p.Z * scale),
                        new Vector3((float)n.X, (float)n.Y, (float)n.Z),
                        new Vector2((float)uv.X, (float)uv.Y),
                        new Vector3((float)tan.X, (float)tan.Y, (float)tan.Z),
                        new Vector4((float)c.R, (float)c.G, (float)c.B, (float)c.A),
                        bIndices,
                        bWeights
                    );
                }
            }
            else
            {
                float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
                float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;

                for (int i = 0; i < aiMesh.VertexCount; i++)
                {
                    var p = aiMesh.Vertices[i];
                    if (p.X < minX) minX = p.X; if (p.Y < minY) minY = p.Y; if (p.Z < minZ) minZ = p.Z;
                    if (p.X > maxX) maxX = p.X; if (p.Y > maxY) maxY = p.Y; if (p.Z > maxZ) maxZ = p.Z;

                    var n = hasNormals ? aiMesh.Normals[i] : new Assimp.Vector3D(0, 1, 0);
                    var uv = hasUVs ? aiMesh.TextureCoordinateChannels[0][i] : new Assimp.Vector3D(0, 0, 0);
                    var tan = ResolveTangent(i);
                    var c = hasColors ? aiMesh.VertexColorChannels[0][i] : new Color4D(1.0f, 1.0f, 1.0f, 1.0f);

                    var bWeights = Vector4.Zero;
                    var bIndices = new Vector4i(-1, -1, -1, -1);

                    vertices[i] = new Vertex(
                        new Vector3((float)p.X * scale, (float)p.Y * scale, (float)p.Z * scale),
                        new Vector3((float)n.X, (float)n.Y, (float)n.Z),
                        new Vector2((float)uv.X, (float)uv.Y),
                        new Vector3((float)tan.X, (float)tan.Y, (float)tan.Z),
                        new Vector4((float)c.R, (float)c.G, (float)c.B, (float)c.A),
                        bIndices,
                        bWeights
                    );
                }
            }

            var indices = new List<uint>();
            foreach (var face in aiMesh.Faces)
            {
                if (face.IndexCount == 3)
                {
                    indices.Add((uint)face.Indices[0]);
                    indices.Add((uint)face.Indices[1]);
                    indices.Add((uint)face.Indices[2]);
                }
            }

            return new Mesh(vertices, indices.ToArray());
        }

        private static GraphNode ConvertNode(Node aiNode, Scene scene, List<Material> materials, Skeleton? globalSkeleton, Dictionary<int, Mesh> meshCache, ImportedModel result, GraphNode? modelRoot, int depth)
        {
            var node = new GraphNode();
            node.Name = aiNode.Name ?? "Node";

            if (modelRoot == null) modelRoot = node; // The root of the model

            aiNode.Transform.Decompose(out var aiScale, out var aiRotation, out var aiTranslation);
            
            // Baking Logic: If we see the 100x scale pattern, bake it and reset node scale to 1
            float scaleBake = 1.0f;
            if (Math.Abs(aiScale.X - 100.0f) < 0.1f && aiNode.HasMeshes) {
                scaleBake = aiScale.X;
                node.LocalScale = Vector3.One;
            } else {
                node.LocalScale = new Vector3(aiScale.X, aiScale.Y, aiScale.Z);
            }

            node.LocalPosition = new Vector3(aiTranslation.X, aiTranslation.Y, aiTranslation.Z);
            node.LocalRotation = Matrix4.CreateFromQuaternion(new OpenTK.Mathematics.Quaternion(aiRotation.X, aiRotation.Y, aiRotation.Z, aiRotation.W));

            if (aiNode.HasMeshes)
            {
                foreach (int index in aiNode.MeshIndices)
                {
                    var aiMesh = scene.Meshes[index];
                    
                    if (globalSkeleton != null)
                    {
                        var comp = node.AddComponent<SkeletalMeshComponent>();
                        
                        // Ensure mesh is generated
                        if (!meshCache.TryGetValue(index, out var mesh))
                        {
                            mesh = ConvertMesh(aiMesh, globalSkeleton, scaleBake, node.Name);
                            meshCache[index] = mesh;
                            result.Meshes.Add(mesh);
                        }

                        comp.Mesh = mesh;
                        comp.Skeleton = globalSkeleton;
                        comp.ModelRoot = modelRoot;
                        int matIdx = aiMesh.MaterialIndex;
                        comp.Material = matIdx < materials.Count ? materials[matIdx] : null;
                    }
                    else
                    {
                        var comp = node.AddComponent<StaticMeshComponent>();
                        
                        // Ensure mesh is generated at correct scale
                        if (!meshCache.TryGetValue(index, out var mesh))
                        {
                            mesh = ConvertMesh(aiMesh, null, scaleBake);
                            meshCache[index] = mesh;
                            result.Meshes.Add(mesh);
                        }

                        comp.Mesh = mesh;
                        int matIdx = aiMesh.MaterialIndex;
                        comp.Material = matIdx < materials.Count ? materials[matIdx] : null;
                    }
                }
            }

            foreach (var child in aiNode.Children)
            {
                node.AddChild(ConvertNode(child, scene, materials, globalSkeleton, meshCache, result, modelRoot, depth + 1));
            }

            // Post-process - no longer needed here as we handle it at the end of Load
            return node;
        }

        public static void LinkBoneNodes(GraphNode root, Skeleton skeleton, Dictionary<int, GraphNode> targetNodes)
        {
            var allNodes = GetAllNodes(root);
            
            foreach (var bone in skeleton.Bones)
            {
                var boneNode = FindNodeFuzzy(allNodes, bone.Name);
                if (boneNode != null)
                {
                    targetNodes[bone.Id] = boneNode;
                    boneNode.IsArmatureNode = true;
                }
            }
        }

        public static GraphNode? FindNodeFuzzy(List<GraphNode> allNodes, string name)
        {
            if (string.IsNullOrEmpty(name))
                return null;

            // 1. Exact match
            foreach (var node in allNodes)
                if (node.Name == name) return node;

            // 2. Suffix match (handles Mixamo prefixes like mixamorig:Hips)
            foreach (var node in allNodes)
                if (node.Name.EndsWith(":" + name) || node.Name.EndsWith("|" + name)) return node;

            // 3. Normalized match (mixamorig:Hips ↔ Hips, Assimp pivot leftovers, case)
            string norm = NormalizeBoneName(name);
            foreach (var node in allNodes)
            {
                if (string.Equals(NormalizeBoneName(node.Name), norm, StringComparison.OrdinalIgnoreCase))
                    return node;
            }

            return null;
        }

        static bool HierarchyContains(GraphNode node, string name)
        {
            if (string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase))
                return true;
            foreach (var child in node.Children)
            {
                if (child is GraphNode graph && HierarchyContains(graph, name))
                    return true;
            }
            return false;
        }

        public static List<GraphNode> GetAllNodes(GraphNode root)
        {
            var result = new List<GraphNode> { root };
            foreach (var child in root.Children.OfType<GraphNode>())
                result.AddRange(GetAllNodes(child));
            return result;
        }

        /// <summary>
        /// Fails fast when any skeletal mesh in the model lacks a resolvable albedo texture.
        /// </summary>
        public static void RequireSkeletalAlbedoTextures(ImportedModel model, string modelPath)
        {
            if (model.RootNode == null)
                return;

            string displayPath = ResolveModelPathForErrors(modelPath);
            bool anySkeletal = false;

            foreach (var node in GetAllNodes(model.RootNode))
            {
                foreach (var component in node.Components)
                {
                    if (component is not SkeletalMeshComponent skel || skel.Mesh == null)
                        continue;

                    anySkeletal = true;
                    ValidateSkeletalAlbedo(skel.Material, displayPath, node.Name);
                }
            }

            if (!anySkeletal)
                return;
        }

        private static string ResolveModelPathForErrors(string modelPath)
        {
            if (string.IsNullOrWhiteSpace(modelPath))
                return "unknown";

            if (modelPath.EndsWith(".lfm", StringComparison.OrdinalIgnoreCase))
                return modelPath[..^4];

            return modelPath;
        }

        private static void ValidateSkeletalAlbedo(Material? material, string modelPath, string nodeName)
        {
            if (material is not MaterialPBR pbr)
            {
                throw new SkeletalImportException(
                    $"Skeletal mesh '{nodeName}' in '{modelPath}' requires a PBR material with albedo texture.",
                    modelPath, nodeName);
            }

            Tex2D? albedo = pbr.AlbedoMap;
            string? path = albedo?.Path;
            string? expectedSource = pbr.ImportedAlbedoSourcePath;
            string modelDir = Path.GetDirectoryName(modelPath) ?? "";
            var searchDirs = BuildSearchDirs(modelDir, GameManager.ProjectPath ?? ProjectInfo.CurrentProjectPath);
            var tried = BuildAlbedoLookupCandidates(expectedSource, modelPath, searchDirs);

            if (albedo == null || string.IsNullOrWhiteSpace(path))
            {
                string expectedDesc = !string.IsNullOrWhiteSpace(expectedSource)
                    ? expectedSource
                    : "(no diffuse/basecolor path embedded in the FBX material — expected a file like *_albedo / *_diffuse / *_basecolor next to the mesh)";

                throw new SkeletalImportException(
                    $"Skeletal mesh '{nodeName}' in '{modelPath}' is missing albedo texture (material '{pbr.Name}').",
                    modelPath,
                    nodeName,
                    pbr.Name,
                    expectedSource ?? expectedDesc,
                    tried);
            }

            if (!SkeletalAlbedoPathExists(path))
            {
                throw new SkeletalImportException(
                    $"Skeletal mesh albedo texture not found for '{modelPath}' (node '{nodeName}', material '{pbr.Name}').",
                    modelPath,
                    nodeName,
                    pbr.Name,
                    path,
                    tried.Count > 0 ? tried : new[] { path });
            }

            WaitForTextureDecode(albedo, TimeSpan.FromSeconds(10));

            if (albedo.IsLoading)
            {
                throw new SkeletalImportException(
                    $"Skeletal mesh albedo texture did not finish loading in time.",
                    modelPath,
                    nodeName,
                    pbr.Name,
                    path);
            }

            if (albedo.Width <= 16 && albedo.Height <= 16)
            {
                throw new SkeletalImportException(
                    $"Skeletal mesh albedo texture failed to load (placeholder {albedo.Width}x{albedo.Height}).",
                    modelPath,
                    nodeName,
                    pbr.Name,
                    path);
            }
        }

        private static List<string> BuildAlbedoLookupCandidates(string? sourcePath, string modelPath, List<string> searchDirs)
        {
            var tried = new List<string>();
            if (string.IsNullOrWhiteSpace(sourcePath))
            {
                string stem = Path.GetFileNameWithoutExtension(modelPath);
                if (!string.IsNullOrEmpty(stem))
                {
                    foreach (string suffix in new[] { "_albedo", "_diffuse", "_diff", "_basecolor", "_BaseColor" })
                    {
                        foreach (string dir in searchDirs)
                        {
                            if (string.IsNullOrEmpty(dir)) continue;
                            tried.Add(Path.Combine(dir, stem + suffix + ".png"));
                            tried.Add(Path.Combine(dir, stem + suffix + ".jpg"));
                            tried.Add(Path.Combine(dir, stem + suffix + ".jpeg"));
                        }
                    }

                    // Also note case-/prefix-flexible sibling discovery (Player_albedo.JPEG, etc.)
                    string? discovered = TextureImporter.FindSiblingMap(searchDirs, "Albedo", preferredPrefix: stem);
                    if (discovered != null && !tried.Contains(discovered, StringComparer.OrdinalIgnoreCase))
                        tried.Insert(0, discovered);
                }
                return tried;
            }

            if (Path.IsPathRooted(sourcePath))
                tried.Add(sourcePath);

            string fileName = Path.GetFileName(sourcePath);
            foreach (string dir in searchDirs)
            {
                if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(fileName))
                    continue;
                tried.Add(Path.Combine(dir, fileName));
            }

            return tried;
        }

        private static bool SkeletalAlbedoPathExists(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;

            if (Path.IsPathRooted(path))
                return File.Exists(path);

            if (ResourceManager.VFileExists(path))
                return true;

            return File.Exists(ResourceManager.GetPath(path));
        }

        private static void WaitForTextureDecode(Tex2D tex, TimeSpan timeout)
        {
            DateTime deadline = DateTime.UtcNow + timeout;
            while (tex.IsLoading && DateTime.UtcNow < deadline)
                Thread.Sleep(5);
        }
    }
}
