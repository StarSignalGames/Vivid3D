using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.World;

namespace Virtual3D.Core
{
    /// <summary>
    /// Builds a structured project audit (every <c>*.scene</c>) and writes it as
    /// Media JSON <c>.mx</c> with tables, embedded images, and a linked outline.
    /// Word <c>.docx</c> export remains available via <see cref="WriteDocxToFile"/>.
    /// </summary>
    public static partial class ProjectAuditWriter
    {
        private static readonly HashSet<string> SkipRootNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "Editor Camera",
            "Translation Gizmo",
            "Rotation Gizmo",
            "Scale Gizmo",
            "Omni Gizmo"
        };

        private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tga", ".webp"
        };

        // ── Public entry points ───────────────────────────────────────────────

        /// <summary>
        /// Optional editor hook: capture an offscreen PNG of a static/skeletal mesh for the audit.
        /// Set by VirtualEditor <c>AuditMeshPreviewCapture</c> while exporting.
        /// </summary>
        public static Func<GraphNode, NodeComponent, string?>? CaptureMeshPreviewImage;

        /// <summary>Progress + main-thread marshal for async Project Audit exports.</summary>
        public sealed class AuditExportOptions
        {
            public Action<float, string>? OnProgress { get; set; }
            public Action<Action>? RunOnMainThread { get; set; }
        }

        // WriteMxToFile is in ProjectAuditWriter.Mx.cs
        // WriteDocxToFile is in ProjectAuditWriter.Docx.cs

        // ── Audit model ───────────────────────────────────────────────────────

        public sealed class AuditDocument
        {
            public string ProjectRoot = "";
            public DateTime GeneratedLocal;
            public DateTime GeneratedUtc;
            public string EngineMode = "";
            public List<AuditScene> Scenes = new();
            public List<AuditMeshUsage> MeshUsages = new();
            public List<AuditTextureUsage> TextureUsages = new();
            public List<AuditAssetRef> AssetRefs = new();
            public List<AuditBottleneck> Bottlenecks = new();
        }

        public sealed class AuditScene
        {
            public int Index;
            public int Total;
            public string AbsolutePath = "";
            public string RelativePath = "";
            public string? LoadError;
            public string? SceneImagePath;
            public List<(string Key, string Value)> Settings = new();
            public List<AuditNode> Roots = new();
            public int NodeCount;
            public int ShadowLightCount;
        }

        public sealed class AuditNode
        {
            public int Ordinal;
            public int Depth;
            public string Name = "";
            public string TypeName = "";
            public string FullTypeName = "";
            public string StableId = "";
            public string Path = "";
            public List<(string Key, string Value)> Properties = new();
            public List<AuditAttachment> Components = new();
            public List<AuditAttachment> Interactions = new();
            public List<(string ParentPath, AuditNode Node)> MeshAttachments = new();
            public List<AuditNode> Children = new();
            public List<string> PreviewImagePaths = new();
        }

        public sealed class AuditAttachment
        {
            public int Index;
            public string TypeName = "";
            public string FullTypeName = "";
            public string Name = "";
            public bool EnabledOrActive;
            public string Summary = "";
            public List<(string Key, string Value)> Properties = new();
            public List<string> PreviewImagePaths = new();
        }

        public sealed class AuditMeshUsage
        {
            public string SceneRelative = "";
            public string NodePath = "";
            public string NodeName = "";
            public string ComponentType = "";
            public string ModelPath = "";
            public int MeshIndex;
            public int TriangleCount;
            public int VertexCount;
        }

        public sealed class AuditTextureUsage
        {
            public string SceneRelative = "";
            public string NodePath = "";
            public string Role = "";
            public string Path = "";
            public int Width;
            public int Height;
            public long FileBytes;
        }

        public sealed class AuditAssetRef
        {
            public string Kind = "";
            public string Path = "";
            public string SceneRelative = "";
            public string NodePath = "";
        }

        public sealed class AuditBottleneck
        {
            public string Severity = "";
            public string Category = "";
            public string Summary = "";
            public string Detail = "";
        }

        // Thresholds for bottleneck detection
        private const int MeshTrisWarn = 100_000;
        private const int MeshTrisHigh = 500_000;
        private const int MeshTrisCritical = 1_000_000;
        private const int TexDim4K = 4096;
        private const int TexDim8K = 8192;
        private const long TexBytesWarn = 16L * 1024 * 1024;
        private const int SceneNodesWarn = 2_000;
        private const int SceneNodesHigh = 5_000;
        private const int ShadowLightsWarn = 8;

        // ── Collect ───────────────────────────────────────────────────────────

        public static AuditDocument Collect(string? projectRoot = null, AuditExportOptions? options = null)
        {
            string root = string.IsNullOrWhiteSpace(projectRoot)
                ? ProjectInfo.CurrentProjectPath
                : projectRoot!;
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                throw new DirectoryNotFoundException("Project path is missing or invalid.");

            Report(options, 0.02f, "Scanning project for .scene files...");
            var scenes = Directory.EnumerateFiles(root, "*.scene", SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var doc = new AuditDocument
            {
                ProjectRoot = root,
                GeneratedLocal = DateTime.Now,
                GeneratedUtc = DateTime.UtcNow,
                EngineMode = ProjectInfo.Mode.ToString()
            };

            for (int i = 0; i < scenes.Count; i++)
            {
                float sceneStart = 0.05f + 0.85f * (i / (float)Math.Max(1, scenes.Count));
                float sceneEnd = 0.05f + 0.85f * ((i + 1) / (float)Math.Max(1, scenes.Count));
                string rel = GetRelativePath(root, scenes[i]);
                Report(options, sceneStart, $"Loading scene {i + 1}/{scenes.Count}: {rel}");
                doc.Scenes.Add(CollectScene(doc, root, scenes[i], i + 1, scenes.Count, options, sceneStart, sceneEnd));
            }

            Report(options, 0.90f, "Analyzing bottlenecks...");
            BuildBottlenecks(doc);
            Report(options, 0.92f, "Scene walk complete");
            return doc;
        }

        private static void Report(AuditExportOptions? options, float fraction, string status)
            => options?.OnProgress?.Invoke(Math.Clamp(fraction, 0f, 1f), status);

        private static AuditScene CollectScene(
            AuditDocument doc,
            string projectRoot,
            string scenePath,
            int index,
            int total,
            AuditExportOptions? options,
            float progressStart,
            float progressEnd)
        {
            var scene = new AuditScene
            {
                Index = index,
                Total = total,
                AbsolutePath = scenePath,
                RelativePath = GetRelativePath(projectRoot, scenePath)
            };

            var graph = new GameGraph();
            try
            {
                var loadResult = ResourceManager.LoadScene(
                    graph,
                    scenePath,
                    renderer: null,
                    new SceneSerializer.SceneLoadOptions
                    {
                        GraphOnly = true,
                        RunOnMainThread = options?.RunOnMainThread,
                        OnProgress = (fraction, status) =>
                        {
                            float mapped = progressStart + (progressEnd - progressStart) * 0.55f * Math.Clamp(fraction, 0f, 1f);
                            Report(options, mapped, status);
                        }
                    });
                if (loadResult == null)
                {
                    scene.LoadError = "LoadScene returned null (file unreadable or empty).";
                    return scene;
                }
            }
            catch (Exception ex)
            {
                scene.LoadError = ex.Message;
                return scene;
            }

            Report(options, progressStart + (progressEnd - progressStart) * 0.6f, $"Auditing {scene.RelativePath}...");

            scene.SceneImagePath = ResolveExistingImagePath(TexturePath(graph.SceneImage));
            NoteTexture(doc, scene.RelativePath, "(scene)", "SceneImage", graph.SceneImage, TexturePath(graph.SceneImage));
            scene.Settings.Add(("SceneName", NullNone(graph.SceneName)));
            scene.Settings.Add(("SceneScenario", NullNone(Truncate(graph.SceneScenario, 200))));
            scene.Settings.Add(("SceneImage", NullNone(TexturePath(graph.SceneImage))));
            scene.Settings.Add(("SceneHud", NullNone(graph.SceneHud)));
            scene.Settings.Add(("ConversationUI", NullNone(graph.ConversationUI)));
            scene.Settings.Add(("StartEvent", NullNone(graph.StartEvent)));
            scene.Settings.Add(("GuiTheme", graph.GuiTheme.ToString()));
            scene.Settings.Add(("GuiFontPath", NullNone(graph.GuiFontPath)));
            scene.Settings.Add(("NavMesh", graph.NavMesh != null ? "present" : "(none)"));
            scene.Settings.Add(("NavInfluences", graph.Influences?.Count.ToString(CultureInfo.InvariantCulture) ?? "0"));
            if (graph.CollapsedFolders != null && graph.CollapsedFolders.Count > 0)
                scene.Settings.Add(("CollapsedFolders", string.Join(", ", graph.CollapsedFolders)));

            NoteAsset(doc, scene.RelativePath, "(scene)", "Hud", graph.SceneHud);
            NoteAsset(doc, scene.RelativePath, "(scene)", "ConversationUI", graph.ConversationUI);
            NoteAsset(doc, scene.RelativePath, "(scene)", "StartEvent", graph.StartEvent);
            NoteAsset(doc, scene.RelativePath, "(scene)", "GuiFont", graph.GuiFontPath);

            var roots = graph.Roots
                .Where(r => r != null && !r.IsEditorTransient && !(r is SceneFolderNode) && !SkipRootNames.Contains(r.Name ?? ""))
                .ToList();

            int ordinal = 0;
            for (int r = 0; r < roots.Count; r++)
            {
                float t = progressStart + (progressEnd - progressStart) * (0.6f + 0.4f * ((r + 1) / (float)Math.Max(1, roots.Count)));
                Report(options, t, $"Scene {index}/{total}: {roots[r].Name}");
                scene.Roots.Add(CollectNode(doc, scene, roots[r], depth: 0, ref ordinal));
            }

            scene.NodeCount = ordinal;
            return scene;
        }

        private static AuditNode CollectNode(AuditDocument doc, AuditScene scene, GraphNode node, int depth, ref int ordinal)
        {
            ordinal++;
            node.EnsureStableId();

            var audit = new AuditNode
            {
                Ordinal = ordinal,
                Depth = depth,
                Name = Safe(node.Name),
                TypeName = node.GetType().Name,
                FullTypeName = node.GetType().FullName ?? node.GetType().Name,
                StableId = node.StableId,
                Path = SceneSerializer.GetNodePath(node)
            };

            audit.Properties.Add(("Active / Visible", $"{node.IsActive} / {node.IsVisible}"));
            audit.Properties.Add(("Position", FormatVec3(node.LocalPosition)));
            audit.Properties.Add(("EulerRotation", FormatVec3(node.EulerRotation)));
            audit.Properties.Add(("Scale", FormatVec3(node.LocalScale)));
            audit.Properties.Add(("RenderKind", node.RenderKind.ToString()));
            audit.Properties.Add(("Physics", $"{node.PhysicsType}  static={node.IsStatic}  friction={node.Friction:0.###}  restitution={node.Restitution:0.###}  layer={node.CollisionLayer}"));
            audit.Properties.Add(("Interaction", $"enabled={node.Interaction}  range={node.InteractionRange:0.###}  collision={node.InteractionCollision}  useOnce={node.UseOnce}  display={node.DisplayInteraction}  carryable={node.Carryable}  pickupable={node.Pickupable}"));
            audit.Properties.Add(("CastShadows / EnvMap / ODO", $"{node.CastShadows} / {node.EnvironmentMapping} / {node.UseODO}"));

            if (!string.IsNullOrWhiteSpace(node.FolderName))
                audit.Properties.Add(("FolderName", node.FolderName));
            if (!string.IsNullOrWhiteSpace(node.LogicGraphPath))
            {
                audit.Properties.Add(("LogicGraphPath", node.LogicGraphPath));
                NoteAsset(doc, scene.RelativePath, audit.Path, "LogicGraph", node.LogicGraphPath);
            }
            if (!string.IsNullOrWhiteSpace(node.CollisionFxPath) || !string.IsNullOrWhiteSpace(node.CollisionSoundPath))
            {
                audit.Properties.Add(("CollisionFxPath", NullNone(node.CollisionFxPath)));
                audit.Properties.Add(("CollisionFx", $"cooldown={node.CollisionFxCooldown:0.###}  useCooldown={node.UseCollisionFxCooldown}  minImpact={node.CollisionFxMinimumImpactStrength:0.###}"));
                audit.Properties.Add(("CollisionSoundPath", NullNone(node.CollisionSoundPath)));
                NoteAsset(doc, scene.RelativePath, audit.Path, "CollisionFx", node.CollisionFxPath);
                NoteAsset(doc, scene.RelativePath, audit.Path, "CollisionSound", node.CollisionSoundPath);
            }
            if (node.ProceduralPrimitive != ProceduralPrimitiveType.None)
            {
                audit.Properties.Add(("ProceduralPrimitive", node.ProceduralPrimitive.ToString()));
                audit.Properties.Add(("ProceduralMaterial", NullNone(node.ProceduralRasterizerMaterialPath)));
                NoteAsset(doc, scene.RelativePath, audit.Path, "Material", node.ProceduralRasterizerMaterialPath);
            }

            try
            {
                if (node.GameplayTags != null && node.GameplayTags.Count > 0)
                    audit.Properties.Add(("GameplayTags", string.Join(", ", node.GameplayTags)));
            }
            catch { /* ignore */ }

            CollectReflectedExtras(audit.Properties, node, typeof(GraphNode), typeof(GameObject));

            if (node is GameNode gameNode)
            {
                audit.Properties.Add(("IsPlayer", gameNode.IsPlayer.ToString()));
                audit.Properties.Add(("SkeletalMeshPath", NullNone(gameNode.SkeletalMeshPath)));
                audit.Properties.Add(("StaticMeshPath", NullNone(gameNode.StaticMeshPath)));
                audit.Properties.Add(("BlendSpacePath", NullNone(gameNode.BlendSpacePath)));
                NoteAsset(doc, scene.RelativePath, audit.Path, "SkeletalMesh", gameNode.SkeletalMeshPath);
                NoteAsset(doc, scene.RelativePath, audit.Path, "StaticMesh", gameNode.StaticMeshPath);
                NoteAsset(doc, scene.RelativePath, audit.Path, "BlendSpace", gameNode.BlendSpacePath);
            }

            int cIdx = 0;
            foreach (var comp in node.Components)
            {
                var att = CollectComponent(doc, scene, audit, ++cIdx, comp);
                audit.Components.Add(att);
                foreach (var img in att.PreviewImagePaths)
                    if (!audit.PreviewImagePaths.Contains(img, StringComparer.OrdinalIgnoreCase))
                        audit.PreviewImagePaths.Add(img);
            }

            int iIdx = 0;
            foreach (var ix in node.Interactions ?? Enumerable.Empty<NodeInteraction>())
                audit.Interactions.Add(CollectInteraction(++iIdx, ix));

            if (node is GameNode gnAttach)
            {
                List<(string ParentPath, GraphNode Attachment)> attachments;
                try { attachments = gnAttach.CollectMeshAttachmentsForSerialize(); }
                catch { attachments = new List<(string, GraphNode)>(); }

                foreach (var (parentPath, attachment) in attachments)
                    audit.MeshAttachments.Add((parentPath, CollectNode(doc, scene, attachment, depth + 1, ref ordinal)));
            }

            foreach (var child in node.Children.OfType<GraphNode>()
                .Where(c => !c.IsEditorTransient)
                .Where(c => !(node is GameNode gn && gn.ShouldSkipSerializingChild(c))))
            {
                audit.Children.Add(CollectNode(doc, scene, child, depth + 1, ref ordinal));
            }

            return audit;
        }

        private static AuditAttachment CollectComponent(
            AuditDocument doc,
            AuditScene scene,
            AuditNode node,
            int index,
            NodeComponent comp)
        {
            var att = new AuditAttachment
            {
                Index = index,
                TypeName = comp.GetType().Name,
                FullTypeName = comp.GetType().FullName ?? comp.GetType().Name,
                Name = Safe(comp.Name),
                EnabledOrActive = comp.IsEnabled
            };

            if (comp is StaticMeshComponent smc)
            {
                att.Summary = $"ModelPath={NullNone(smc.ModelPath)}  MeshIndex={smc.MeshIndex}";
                att.Properties.Add(("ModelPath", NullNone(smc.ModelPath)));
                att.Properties.Add(("MeshIndex", smc.MeshIndex.ToString(CultureInfo.InvariantCulture)));
                att.Properties.Add(("HasCustomMaterial", smc.HasCustomMaterial.ToString()));
                NoteMeshUsage(doc, scene, node, "StaticMeshComponent", smc.ModelPath, smc.MeshIndex, smc.Mesh);
                if (smc.Material != null)
                {
                    att.Properties.Add(("Material", DescribeMaterial(smc.Material)));
                    AddMaterialPreview(att, smc.Material);
                    NoteMaterialTextures(doc, scene.RelativePath, node.Path, smc.Material);
                }
                TryAddMeshPreview(att, smc);
            }
            else if (comp is SkeletalMeshComponent sk)
            {
                att.Summary = $"ModelPath={NullNone(sk.ModelPath)}  MeshIndex={sk.MeshIndex}";
                att.Properties.Add(("ModelPath", NullNone(sk.ModelPath)));
                att.Properties.Add(("MeshIndex", sk.MeshIndex.ToString(CultureInfo.InvariantCulture)));
                att.Properties.Add(("HasCustomMaterial", sk.HasCustomMaterial.ToString()));
                NoteMeshUsage(doc, scene, node, "SkeletalMeshComponent", sk.ModelPath, sk.MeshIndex, sk.Mesh);
                if (sk.Material != null)
                {
                    att.Properties.Add(("Material", DescribeMaterial(sk.Material)));
                    AddMaterialPreview(att, sk.Material);
                    NoteMaterialTextures(doc, scene.RelativePath, node.Path, sk.Material);
                }
                TryAddMeshPreview(att, sk);
            }
            else if (comp is GameLight3D light)
            {
                att.Summary = $"{light.Type}  intensity={light.Intensity:0.###}  range={light.Range:0.###}";
                att.Properties.Add(("Type", light.Type.ToString()));
                att.Properties.Add(("Color", FormatVec3(light.Color)));
                att.Properties.Add(("Intensity / Range", $"{light.Intensity:0.###} / {light.Range:0.###}"));
                att.Properties.Add(("Angles", $"inner={light.InnerAngle:0.###} outer={light.OuterAngle:0.###}"));
                att.Properties.Add(("Shadows / Specular / Volumetric", $"{light.CastShadows} / {light.HasSpecular} / {light.EnableVolumetric}"));
                if (light.CastShadows && light.IsEnabled)
                    scene.ShadowLightCount++;
            }
            else if (comp is WaterComponent water)
            {
                att.Summary = $"{water.Width:0.###} x {water.Depth:0.###}  subdiv={water.Subdivisions}"
                    + (water.Infinite ? "  infinite" : "");
                att.Properties.Add(("Size", $"{water.Width:0.###} x {water.Depth:0.###}"));
                att.Properties.Add(("Subdivisions", water.Subdivisions.ToString()));
                att.Properties.Add(("Infinite", water.Infinite.ToString()));
            }
            else if (comp is AnimatorComponent anim)
            {
                att.Summary = NullNone(anim.CurrentAnimation);
                att.Properties.Add(("CurrentAnimation", att.Summary));
            }
            else if (comp is DecalComponent decal)
            {
                att.Summary = $"Albedo={NullNone(decal.AlbedoPath)}  Size={decal.Size:0.###}";
                att.Properties.Add(("AlbedoPath", NullNone(decal.AlbedoPath)));
                att.Properties.Add(("NormalPath", NullNone(decal.NormalPath)));
                att.Properties.Add(("Size", decal.Size.ToString("0.###", CultureInfo.InvariantCulture)));
                string? albedo = ResolveExistingImagePath(decal.AlbedoPath);
                if (albedo != null) att.PreviewImagePaths.Add(albedo);
                NoteTexture(doc, scene.RelativePath, node.Path, "DecalAlbedo", null, decal.AlbedoPath);
                NoteTexture(doc, scene.RelativePath, node.Path, "DecalNormal", null, decal.NormalPath);
            }
            else if (comp is CameraComponent)
            {
                att.Summary = "Camera";
                CollectReflectedExtras(att.Properties, comp, typeof(NodeComponent), typeof(GameObject));
            }
            else
            {
                CollectReflectedExtras(att.Properties, comp, typeof(NodeComponent), typeof(GameObject));
                if (att.Properties.Count > 0)
                    att.Summary = string.Join("; ", att.Properties.Take(3).Select(p => $"{p.Key}={p.Value}"));
            }

            if (string.IsNullOrWhiteSpace(att.Summary))
                att.Summary = att.EnabledOrActive ? "enabled" : "disabled";

            return att;
        }

        private static AuditAttachment CollectInteraction(int index, NodeInteraction ix)
        {
            var att = new AuditAttachment
            {
                Index = index,
                TypeName = ix.GetType().Name,
                FullTypeName = ix.GetType().FullName ?? ix.GetType().Name,
                Name = Safe(ix.Name),
                EnabledOrActive = ix.IsActive,
                Summary = $"active={ix.IsActive}  colliderForPlayer={ix.ColliderForPlayer}"
            };
            att.Properties.Add(("ColliderForPlayer", ix.ColliderForPlayer.ToString()));
            CollectReflectedExtras(att.Properties, ix, typeof(NodeInteraction), typeof(GameObject));
            return att;
        }

        private static void NoteMeshUsage(
            AuditDocument doc,
            AuditScene scene,
            AuditNode node,
            string componentType,
            string? modelPath,
            int meshIndex,
            Mesh? mesh)
        {
            if (mesh == null && string.IsNullOrWhiteSpace(modelPath))
                return;

            doc.MeshUsages.Add(new AuditMeshUsage
            {
                SceneRelative = scene.RelativePath,
                NodePath = node.Path,
                NodeName = node.Name,
                ComponentType = componentType,
                ModelPath = string.IsNullOrWhiteSpace(modelPath) ? "(embedded/procedural)" : modelPath.Trim(),
                MeshIndex = meshIndex,
                TriangleCount = mesh?.TriangleCount ?? 0,
                VertexCount = mesh?.VertexCount ?? 0
            });

            if (!string.IsNullOrWhiteSpace(modelPath))
                NoteAsset(doc, scene.RelativePath, node.Path, "Model", modelPath);
        }

        private static void NoteMaterialTextures(AuditDocument doc, string sceneRel, string nodePath, Material mat)
        {
            if (mat is MaterialPBR pbr)
            {
                NoteTexture(doc, sceneRel, nodePath, "Albedo", pbr.AlbedoMap, TexturePath(pbr.AlbedoMap) ?? pbr.ImportedAlbedoSourcePath);
                NoteTexture(doc, sceneRel, nodePath, "Normal", pbr.NormalMap, TexturePath(pbr.NormalMap));
                NoteTexture(doc, sceneRel, nodePath, "Metallic", pbr.MetallicMap, TexturePath(pbr.MetallicMap));
                NoteTexture(doc, sceneRel, nodePath, "Roughness", pbr.RoughnessMap, TexturePath(pbr.RoughnessMap));
                NoteTexture(doc, sceneRel, nodePath, "AO", pbr.AOMap, TexturePath(pbr.AOMap));
                NoteTexture(doc, sceneRel, nodePath, "Emissive", pbr.EmissiveMap, TexturePath(pbr.EmissiveMap));
                NoteTexture(doc, sceneRel, nodePath, "Height", pbr.HeightMap, TexturePath(pbr.HeightMap));
            }
            else if (mat is MaterialSimple simple)
            {
                NoteTexture(doc, sceneRel, nodePath, "Diffuse", simple.DiffuseTexture, TexturePath(simple.DiffuseTexture));
                NoteTexture(doc, sceneRel, nodePath, "Normal", simple.NormalMap, TexturePath(simple.NormalMap));
            }
            else if (mat is MaterialStandard std)
            {
                NoteTexture(doc, sceneRel, nodePath, "Albedo", std.AlbedoMap, TexturePath(std.AlbedoMap));
                NoteTexture(doc, sceneRel, nodePath, "Normal", std.NormalMap, TexturePath(std.NormalMap));
            }
            else if (mat is UserMaterial user && user.Textures != null)
            {
                foreach (var kvp in user.Textures)
                    NoteTexture(doc, sceneRel, nodePath, $"User:{kvp.Key}", kvp.Value, TexturePath(kvp.Value));
                NoteAsset(doc, sceneRel, nodePath, "Material", user.FilePath);
            }
        }

        private static void NoteTexture(
            AuditDocument doc,
            string sceneRel,
            string nodePath,
            string role,
            Tex2D? tex,
            string? logicalPath)
        {
            string? path = TexturePath(tex);
            if (string.IsNullOrWhiteSpace(path) || path == "(Tex2D)")
                path = logicalPath;
            if (string.IsNullOrWhiteSpace(path) || path == "(none)" || path == "(Tex2D)")
                return;

            int w = tex is { Width: > 0, Height: > 0 } ? tex.Width : 0;
            int h = tex is { Width: > 0, Height: > 0 } ? tex.Height : 0;
            long bytes = 0;
            string? resolved = ResolveExistingImagePath(path);
            if (resolved != null)
            {
                try
                {
                    bytes = new FileInfo(resolved).Length;
                    if (w <= 0 || h <= 0)
                        TryReadImageSize(resolved, out w, out h);
                }
                catch { /* ignore */ }
            }

            doc.TextureUsages.Add(new AuditTextureUsage
            {
                SceneRelative = sceneRel,
                NodePath = nodePath,
                Role = role,
                Path = path.Trim().Replace('\\', '/'),
                Width = w,
                Height = h,
                FileBytes = bytes
            });
        }

        private static void NoteAsset(AuditDocument doc, string sceneRel, string nodePath, string kind, string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || path == "(none)")
                return;
            doc.AssetRefs.Add(new AuditAssetRef
            {
                Kind = kind,
                Path = path.Trim().Replace('\\', '/'),
                SceneRelative = sceneRel,
                NodePath = nodePath
            });
        }

        private static void TryReadImageSize(string path, out int width, out int height)
        {
            width = 0;
            height = 0;
            try
            {
                using var stream = File.OpenRead(path);
                var info = StbImageSharp.ImageInfo.FromStream(stream);
                if (info != null)
                {
                    width = info.Value.Width;
                    height = info.Value.Height;
                }
            }
            catch { /* ignore */ }
        }

        private static void BuildBottlenecks(AuditDocument doc)
        {
            doc.Bottlenecks.Clear();

            foreach (var mesh in doc.MeshUsages
                .Where(m => m.TriangleCount >= MeshTrisWarn)
                .OrderByDescending(m => m.TriangleCount))
            {
                string severity = mesh.TriangleCount >= MeshTrisCritical ? "Critical"
                    : mesh.TriangleCount >= MeshTrisHigh ? "High" : "Medium";
                doc.Bottlenecks.Add(new AuditBottleneck
                {
                    Severity = severity,
                    Category = "Mesh",
                    Summary = $"{mesh.TriangleCount:N0} triangles — {mesh.ModelPath}",
                    Detail = $"{mesh.ComponentType} on '{mesh.NodeName}' ({mesh.NodePath}) in {mesh.SceneRelative}; vertices={mesh.VertexCount:N0}, meshIndex={mesh.MeshIndex}"
                });
            }

            var seenTex = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tex in doc.TextureUsages
                .OrderByDescending(t => Math.Max(t.Width, t.Height))
                .ThenByDescending(t => t.FileBytes))
            {
                int dim = Math.Max(tex.Width, tex.Height);
                bool largeDim = dim >= TexDim4K;
                bool largeFile = tex.FileBytes >= TexBytesWarn;
                if (!largeDim && !largeFile)
                    continue;

                string key = $"{tex.Path}|{dim}|{tex.FileBytes}";
                if (!seenTex.Add(key))
                    continue;

                string severity = dim >= TexDim8K ? "High" : "Medium";
                string sizeLabel = dim >= TexDim8K ? "8K+" : dim >= TexDim4K ? "4K+" : "large file";
                string dims = tex.Width > 0 && tex.Height > 0 ? $"{tex.Width}×{tex.Height}" : "unknown size";
                string fileMb = tex.FileBytes > 0 ? $"{tex.FileBytes / (1024.0 * 1024.0):0.0} MB" : "n/a";
                doc.Bottlenecks.Add(new AuditBottleneck
                {
                    Severity = severity,
                    Category = "Texture",
                    Summary = $"{sizeLabel} texture — {tex.Path}",
                    Detail = $"{tex.Role} on {tex.NodePath} in {tex.SceneRelative}; {dims}, disk={fileMb}"
                });
            }

            foreach (var scene in doc.Scenes.Where(s => string.IsNullOrEmpty(s.LoadError)))
            {
                if (scene.NodeCount >= SceneNodesWarn)
                {
                    doc.Bottlenecks.Add(new AuditBottleneck
                    {
                        Severity = scene.NodeCount >= SceneNodesHigh ? "High" : "Medium",
                        Category = "Scene",
                        Summary = $"{scene.NodeCount:N0} audited nodes — {scene.RelativePath}",
                        Detail = "Large scene graphs increase load time, audit size, and editor overhead."
                    });
                }

                if (scene.ShadowLightCount >= ShadowLightsWarn)
                {
                    doc.Bottlenecks.Add(new AuditBottleneck
                    {
                        Severity = "Medium",
                        Category = "Lighting",
                        Summary = $"{scene.ShadowLightCount} shadow-casting lights — {scene.RelativePath}",
                        Detail = "Many simultaneous shadow casters are expensive for raster and VSM paths."
                    });
                }
            }

            foreach (var group in doc.MeshUsages
                .Where(m => m.TriangleCount >= MeshTrisWarn)
                .GroupBy(m => m.ModelPath, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() >= 3))
            {
                doc.Bottlenecks.Add(new AuditBottleneck
                {
                    Severity = "Info",
                    Category = "Mesh",
                    Summary = $"Heavy mesh reused {group.Count()}× — {group.Key}",
                    Detail = $"Max tris={group.Max(m => m.TriangleCount):N0} across scenes: {string.Join(", ", group.Select(m => m.SceneRelative).Distinct().Take(6))}"
                });
            }

            // Stable severity order: Critical → High → Medium → Info
            int Rank(string s) => s switch
            {
                "Critical" => 0,
                "High" => 1,
                "Medium" => 2,
                _ => 3
            };
            doc.Bottlenecks = doc.Bottlenecks
                .OrderBy(b => Rank(b.Severity))
                .ThenBy(b => b.Category, StringComparer.OrdinalIgnoreCase)
                .ThenBy(b => b.Summary, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static void TryAddMeshPreview(AuditAttachment att, NodeComponent meshComponent)
        {
            var capture = CaptureMeshPreviewImage;
            if (capture == null)
                return;
            var owner = meshComponent.Owner;
            if (owner == null)
                return;

            try
            {
                string? png = capture(owner, meshComponent);
                if (string.IsNullOrWhiteSpace(png) || !File.Exists(png))
                    return;
                // Mesh render first so the docx image slot prefers it over albedo thumbnails.
                att.PreviewImagePaths.Insert(0, png);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ProjectAuditWriter] Mesh preview failed: {ex.Message}");
            }
        }

        private static void AddMaterialPreview(AuditAttachment att, Material mat)
        {
            string? path = null;
            if (mat is MaterialPBR pbr)
                path = TexturePath(pbr.AlbedoMap) ?? pbr.ImportedAlbedoSourcePath;
            else if (mat is MaterialSimple simple)
                path = TexturePath(simple.DiffuseTexture);
            else if (mat is MaterialStandard std)
                path = TexturePath(std.AlbedoMap);

            string? resolved = ResolveExistingImagePath(path);
            if (resolved != null)
                att.PreviewImagePaths.Add(resolved);
        }

        private static void CollectReflectedExtras(List<(string Key, string Value)> dst, object obj, params Type[] skipDeclaring)
        {
            var skip = new HashSet<Type>(skipDeclaring);
            var existing = new HashSet<string>(dst.Select(p => p.Key), StringComparer.Ordinal);
            var props = obj.GetType()
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .GroupBy(p => p.Name)
                .Select(g => g.First())
                .OrderBy(p => p.Name, StringComparer.Ordinal);

            foreach (var prop in props)
            {
                if (!prop.CanRead) continue;
                if (prop.GetIndexParameters().Length > 0) continue;
                if (prop.DeclaringType != null && skip.Contains(prop.DeclaringType)) continue;
                if (prop.DeclaringType == typeof(object)) continue;
                if (existing.Contains(prop.Name)) continue;

                var browsable = prop.GetCustomAttribute<BrowsableAttribute>();
                if (browsable != null && !browsable.Browsable) continue;
                if (typeof(GameObject).IsAssignableFrom(prop.PropertyType)) continue;
                if (typeof(IEnumerable).IsAssignableFrom(prop.PropertyType) && prop.PropertyType != typeof(string))
                {
                    if (prop.PropertyType != typeof(IReadOnlyList<string>) && prop.PropertyType != typeof(List<string>))
                        continue;
                }

                object? val;
                try { val = prop.GetValue(obj); }
                catch { continue; }
                if (val == null) continue;

                string rendered = FormatValue(val);
                if (string.IsNullOrWhiteSpace(rendered)) continue;
                if (rendered is "False" or "0" or "0.0" or "" or "(none)") continue;

                dst.Add((prop.Name, rendered));
                existing.Add(prop.Name);
            }
        }

        // ── Helpers ───────────────────────────────────────────────────────────

        private static string? ResolveExistingImagePath(string? logicalOrPhysical)
        {
            if (string.IsNullOrWhiteSpace(logicalOrPhysical) || logicalOrPhysical == "(none)" || logicalOrPhysical == "(Tex2D)")
                return null;

            string candidate = logicalOrPhysical.Trim();
            try
            {
                if (File.Exists(candidate) && IsImageFile(candidate))
                    return Path.GetFullPath(candidate);

                string? physical = ResourceManager.ResolvePhysicalAssetPath(candidate);
                if (!string.IsNullOrEmpty(physical) && File.Exists(physical) && IsImageFile(physical))
                    return Path.GetFullPath(physical);
            }
            catch { /* ignore */ }

            return null;
        }

        private static bool IsImageFile(string path)
        {
            string ext = Path.GetExtension(path);
            return ImageExtensions.Contains(ext);
        }

        private static string FormatValue(object val) => val switch
        {
            string s => Truncate(s, 240),
            bool b => b.ToString(),
            Enum e => e.ToString(),
            Vector2 v2 => $"({v2.X:0.####}, {v2.Y:0.####})",
            Vector3 v3 => FormatVec3(v3),
            Vector4 v4 => $"({v4.X:0.####}, {v4.Y:0.####}, {v4.Z:0.####}, {v4.W:0.####})",
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture) ?? "",
            IEnumerable<string> list => string.Join(", ", list),
            _ => Truncate(val.ToString() ?? "", 200)
        };

        private static string DescribeMaterial(Material mat)
        {
            string type = mat.GetType().Name;
            string name = string.IsNullOrWhiteSpace(mat.Name) ? "(unnamed)" : mat.Name;
            string path = string.IsNullOrWhiteSpace(mat.FilePath) ? "" : $" path={mat.FilePath}";
            return $"{type} '{name}'{path}";
        }

        private static string? TexturePath(Tex2D? tex)
        {
            if (tex == null) return null;
            try
            {
                return string.IsNullOrWhiteSpace(tex.Path) ? "(Tex2D)" : tex.Path;
            }
            catch
            {
                return "(Tex2D)";
            }
        }

        private static string FormatVec3(Vector3 v)
            => $"({v.X.ToString("0.####", CultureInfo.InvariantCulture)}, {v.Y.ToString("0.####", CultureInfo.InvariantCulture)}, {v.Z.ToString("0.####", CultureInfo.InvariantCulture)})";

        private static string Safe(string? name) => string.IsNullOrWhiteSpace(name) ? "(unnamed)" : name.Trim();

        private static string NullNone(string? s) => string.IsNullOrWhiteSpace(s) ? "(none)" : s.Trim();

        private static string Truncate(string? s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace('\r', ' ').Replace('\n', ' ');
            return s.Length <= max ? s : s.Substring(0, max - 1) + "…";
        }

        private static string GetRelativePath(string root, string full)
        {
            try
            {
                string r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                           + Path.DirectorySeparatorChar;
                string f = Path.GetFullPath(full);
                if (f.StartsWith(r, StringComparison.OrdinalIgnoreCase))
                    return f.Substring(r.Length).Replace('\\', '/');
            }
            catch { /* fall through */ }
            return full;
        }
    }
}
