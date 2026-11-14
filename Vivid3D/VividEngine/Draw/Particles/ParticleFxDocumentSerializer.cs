using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenTK.Mathematics;
using Vivid3D.Core;

namespace Vivid3D.Draw.Particles
{
    /// <summary>
    /// JSON save/load for authored 3D particle FX documents (<see cref="ParticleFxGraph"/>).
    /// Uses <c>*.particlefx.json</c> — distinct from legacy 2D <c>*.pfx</c>.
    /// </summary>
    public static class ParticleFxDocumentSerializer
    {
        public const int CurrentVersion = 1;
        public const string FileExtension = ".particlefx.json";

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            Converters =
            {
                new JsonStringEnumConverter(JsonNamingPolicy.CamelCase),
                new Vector2Converter(),
                new Vector3Converter(),
                new Vector4Converter(),
            }
        };

        private static readonly ConcurrentDictionary<string, string> JsonCache =
            new(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentDictionary<string, ParticleFxDocumentData> DocumentCache =
            new(StringComparer.OrdinalIgnoreCase);

        public sealed class ParticleFxDocumentData
        {
            public int Version { get; set; } = CurrentVersion;
            public string Name { get; set; } = "Untitled FX";
            /// <summary>Graph-root pose. Children stay parent-relative.</summary>
            public Vector3 RootLocalPosition { get; set; } = Vector3.Zero;
            public Vector3 RootEulerRotation { get; set; } = Vector3.Zero;
            /// <summary>Direct children of the FX graph root.</summary>
            public List<ParticleFxNodeData> Effects { get; set; } = new();
        }

        public sealed class ParticleFxNodeData
        {
            public string TemplateId { get; set; } = "";
            public string Name { get; set; } = "Particle FX";
            public ParticleFxPlaybackMode PlaybackMode { get; set; } = ParticleFxPlaybackMode.Once;
            public ParticleFxSceneBeginMode SceneBeginMode { get; set; } = ParticleFxSceneBeginMode.Begin;
            public Vector3 LocalPosition { get; set; } = Vector3.Zero;
            public Vector3 EulerRotation { get; set; } = Vector3.Zero;
            public Vector3 LocalScale { get; set; } = Vector3.One;
            /// <summary>Live emitter layers (edited properties), not necessarily the catalog template.</summary>
            public List<ParticleTemplate> Layers { get; set; } = new();
            public List<ParticleFxNodeData> Children { get; set; } = new();
        }

        public static string Serialize(ParticleFxGraph graph)
        {
            if (graph == null)
                throw new ArgumentNullException(nameof(graph));
            return JsonSerializer.Serialize(Capture(graph), JsonOptions);
        }

        public static ParticleFxDocumentData? Deserialize(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;

            try
            {
                var data = JsonSerializer.Deserialize<ParticleFxDocumentData>(json, JsonOptions);
                if (data == null)
                    return null;

                data.Effects ??= new List<ParticleFxNodeData>();
                NormalizeNodeList(data.Effects);
                // Existing assets may have been saved with a non-zero editor Y offset.
                NormalizeRootEffectsToOrigin(data.Effects);
                if (data.Version <= 0)
                    data.Version = CurrentVersion;
                if (string.IsNullOrWhiteSpace(data.Name))
                    data.Name = "Untitled FX";
                return data;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ParticleFxDocument] Deserialize error: {ex.Message}");
                return null;
            }
        }

        public static ParticleFxDocumentData Capture(ParticleFxGraph graph)
        {
            var data = new ParticleFxDocumentData
            {
                Version = CurrentVersion,
                Name = string.IsNullOrWhiteSpace(graph.Name) ? graph.Root.Name : graph.Name,
                RootLocalPosition = graph.Root.LocalPosition,
                RootEulerRotation = graph.Root.EulerRotation,
            };

            foreach (var child in graph.Root.FxChildren)
                data.Effects.Add(CaptureNode(child));

            // Scene / drag-drop placement uses the ParticleFXNode transform as the nozzle
            // origin. Bake root FX poses relative to (0,0,0) so an effect edited away from
            // the preview origin still drops on the gizmo (not floating above it).
            NormalizeRootEffectsToOrigin(data.Effects);

            return data;
        }

        public static ParticleFxGraph Rebuild(ParticleFxDocumentData data)
        {
            string name = string.IsNullOrWhiteSpace(data.Name) ? "Untitled FX" : data.Name;
            var graph = new ParticleFxGraph(name);
            graph.Root.Name = name;
            graph.Root.LocalPosition = data.RootLocalPosition;
            graph.Root.EulerRotation = data.RootEulerRotation;
            graph.Root.UpdateWorldTransform(Matrix4.Identity);

            foreach (var node in data.Effects ?? Enumerable.Empty<ParticleFxNodeData>())
                AttachLoaded(graph.Root, node);

            return graph;
        }

        public static void SaveToFile(string path, ParticleFxGraph graph)
        {
            var data = Capture(graph);
            string json = JsonSerializer.Serialize(data, JsonOptions);
            string dir = Path.GetDirectoryName(path) ?? "";
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(path, json);

            // LoadFromFile prefers the in-memory document. A save must replace that
            // copy or the next reload keeps the pre-edit rotation and emitter fields.
            string normalized = ResourceManager.NormalizePath(path);
            JsonCache[normalized] = json;
            DocumentCache[normalized] = data;
        }

        // Last-write time of each document when it was cached, so an edit on disk is picked up without restarting.
        private static readonly ConcurrentDictionary<string, long> DiskStamp =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Drop the cached copy of a document when its file has changed on disk since it was cached (edited in another
        /// tool or by hand). Without this an FX edit is invisible until the editor is restarted.
        /// </summary>
        private static void DropCacheIfChangedOnDisk(string normalizedPath)
        {
            try
            {
                string disk = ResourceManager.GetPath(normalizedPath);
                if (!File.Exists(disk))
                    return;
                long stamp = File.GetLastWriteTimeUtc(disk).Ticks;
                if (DiskStamp.TryGetValue(normalizedPath, out long known) && known != stamp)
                {
                    JsonCache.TryRemove(normalizedPath, out _);
                    DocumentCache.TryRemove(normalizedPath, out _);
                }
                DiskStamp[normalizedPath] = stamp;
            }
            catch
            {
                // Best effort: a failed stat just keeps the cached copy.
            }
        }

        public static ParticleFxGraph? LoadFromFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;

            string normalized = ResourceManager.NormalizePath(path);
            DropCacheIfChangedOnDisk(normalized);
            if (DocumentCache.TryGetValue(normalized, out ParticleFxDocumentData? cached) && cached != null)
                return Rebuild(cached);

            string? json = LoadOrCacheJson(normalized);
            if (string.IsNullOrEmpty(json))
                return null;

            var data = Deserialize(json);
            if (data == null)
                return null;

            DocumentCache[normalized] = data;
            return Rebuild(data);
        }

        /// <summary>
        /// Reads and caches a particle FX document so collision / one-shot spawns avoid disk I/O.
        /// </summary>
        public static void Precache(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;
            if (!path.EndsWith(FileExtension, StringComparison.OrdinalIgnoreCase))
                return;

            string normalized = ResourceManager.NormalizePath(path);
            DropCacheIfChangedOnDisk(normalized);
            if (DocumentCache.ContainsKey(normalized))
                return;

            string? json = LoadOrCacheJson(normalized);
            if (string.IsNullOrEmpty(json))
                return;

            var data = Deserialize(json);
            if (data != null)
                DocumentCache[normalized] = data;
        }

        private static string? LoadOrCacheJson(string normalizedPath)
        {
            if (JsonCache.TryGetValue(normalizedPath, out string? cached))
                return cached;

            string? json = null;
            string diskPath = ResourceManager.GetPath(normalizedPath);
            if (File.Exists(diskPath))
                json = File.ReadAllText(diskPath);
            else
                json = ResourceManager.LoadVFileText(normalizedPath);

            if (!string.IsNullOrEmpty(json))
                JsonCache[normalizedPath] = json;

            return json;
        }

        public static string ResolveDefaultDirectory()
        {
            const string folderName = "fx3D";

            if (!string.IsNullOrWhiteSpace(ProjectInfo.CurrentProjectPath))
            {
                string projectFx = Path.Combine(ProjectInfo.CurrentProjectPath, "game", folderName);
                Directory.CreateDirectory(projectFx);
                return projectFx;
            }

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string cur = baseDir;
            for (int i = 0; i < 6; i++)
            {
                string candidateGame = Path.Combine(cur, "game");
                if (Directory.Exists(candidateGame))
                {
                    string fxDir = Path.Combine(candidateGame, folderName);
                    Directory.CreateDirectory(fxDir);
                    return fxDir;
                }

                string? parent = Path.GetDirectoryName(cur);
                if (string.IsNullOrEmpty(parent))
                    break;
                cur = parent;
            }

            string fallback = Path.Combine(baseDir, "game", folderName);
            Directory.CreateDirectory(fallback);
            return fallback;
        }

        private static void NormalizeNodeList(List<ParticleFxNodeData> nodes)
        {
            foreach (var node in nodes)
            {
                if (node == null) continue;
                node.Layers ??= new List<ParticleTemplate>();
                node.Children ??= new List<ParticleFxNodeData>();
                if (string.IsNullOrWhiteSpace(node.Name))
                    node.Name = "Particle FX";

                // Older smoke FX assets saved before collision existed omit CollideWithScene
                // (bool defaults false). Re-enable from the catalog when TemplateId is smoke_*.
                bool smokeFx = !string.IsNullOrWhiteSpace(node.TemplateId)
                    && node.TemplateId.Contains("smoke", StringComparison.OrdinalIgnoreCase);

                foreach (var layer in node.Layers)
                {
                    if (layer == null) continue;
                    if (!string.IsNullOrWhiteSpace(layer.MeshPath))
                        layer.MeshPath = ResourceManager.NormalizePath(layer.MeshPath);
                    if (!string.IsNullOrWhiteSpace(layer.TexturePath))
                        layer.TexturePath = ResourceManager.NormalizePath(layer.TexturePath);

                    if (smokeFx && layer.VisualType == ParticleTemplateVisualType.Quad && !layer.CollideWithScene)
                    {
                        layer.CollideWithScene = true;
                        layer.CollisionResponse = ParticleCollisionResponse.StickSlide;
                        if (layer.CollisionFriction < 1e-4f)
                            layer.CollisionFriction = 0.45f;
                        if (layer.CollisionRadius < 1e-4f)
                            layer.CollisionRadius = 0.04f;
                    }
                }
                NormalizeNodeList(node.Children);
            }
        }

        /// <summary>
        /// Shifts every root-level effect so the first one's LocalPosition is (0,0,0).
        /// Sibling relative layout is preserved; nested children stay parent-relative.
        /// </summary>
        private static void NormalizeRootEffectsToOrigin(List<ParticleFxNodeData>? effects)
        {
            if (effects == null || effects.Count == 0)
                return;

            ParticleFxNodeData? first = null;
            foreach (var e in effects)
            {
                if (e != null) { first = e; break; }
            }
            if (first == null)
                return;

            Vector3 origin = first.LocalPosition;
            if (origin.LengthSquared < 1e-12f)
                return;

            foreach (var e in effects)
            {
                if (e == null) continue;
                e.LocalPosition -= origin;
            }
        }

        private static ParticleFxNodeData CaptureNode(ParticleEffectInstance fx)
        {
            var data = new ParticleFxNodeData
            {
                TemplateId = fx.TemplateId ?? "",
                Name = fx.Name ?? "Particle FX",
                PlaybackMode = fx.PlaybackMode,
                SceneBeginMode = fx.SceneBeginMode,
                LocalPosition = fx.LocalPosition,
                EulerRotation = fx.EulerRotation,
                LocalScale = fx.LocalScale,
            };

            foreach (var emitter in fx.Emitters)
                data.Layers.Add(CaptureEmitter(emitter));

            foreach (var child in fx.FxChildren)
                data.Children.Add(CaptureNode(child));

            return data;
        }

        /// <summary>Capture a live FX layer (emitters + playback) for scene overrides / Play restore.</summary>
        public static ParticleFxNodeData CaptureEffect(ParticleEffectInstance fx) => CaptureNode(fx);

        /// <summary>Rebuild a live FX layer from captured override data.</summary>
        public static ParticleEffectInstance RebuildEffect(ParticleFxNodeData data) => RebuildNode(data);

        public static string SerializeEffectOverrides(IReadOnlyList<ParticleFxNodeData> effects)
            => JsonSerializer.Serialize(effects, JsonOptions);

        public static List<ParticleFxNodeData>? DeserializeEffectOverrides(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;
            try
            {
                var list = JsonSerializer.Deserialize<List<ParticleFxNodeData>>(json, JsonOptions);
                if (list == null)
                    return null;
                NormalizeNodeList(list);
                return list;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ParticleFxDocument] Override deserialize error: {ex.Message}");
                return null;
            }
        }

        private static void AttachLoaded(ParticleEffectInstance parent, ParticleFxNodeData data)
        {
            var fx = RebuildNode(data);
            // Local transform is already authored — do not preserve world.
            parent.AddChild(fx, preserveWorldTransform: false);
            fx.SyncGpuEmitters();

            foreach (var child in data.Children ?? Enumerable.Empty<ParticleFxNodeData>())
                AttachLoaded(fx, child);
        }

        private static ParticleEffectInstance RebuildNode(ParticleFxNodeData data)
        {
            var emitters = new List<GpuParticleEmitter>();
            foreach (var layer in data.Layers ?? Enumerable.Empty<ParticleTemplate>())
            {
                if (layer == null) continue;
                // Composite layer entries should never appear here; flatten was already done at capture.
                if (layer.IsComposite && layer.VisualType == ParticleTemplateVisualType.Composite)
                    continue;

                var e = layer.InstantiateEmitter(Vector3.Zero);
                e.LocalSpawnOffset = layer.LocalOffset;
                e.RadiusScaleReference = layer.RadiusScaleReference;
                if (string.IsNullOrWhiteSpace(e.DisplayName))
                    e.DisplayName = string.IsNullOrWhiteSpace(layer.Name) ? layer.Id : layer.Name;
                emitters.Add(e);
            }

            string id = data.TemplateId ?? "";
            string name = string.IsNullOrWhiteSpace(data.Name) ? "Particle FX" : data.Name;
            var fx = new ParticleEffectInstance(id, name, data.LocalPosition, emitters)
            {
                LocalScale = data.LocalScale.LengthSquared > 1e-12f ? data.LocalScale : Vector3.One,
                EulerRotation = data.EulerRotation,
                PlaybackMode = data.PlaybackMode,
                SceneBeginMode = data.SceneBeginMode,
            };
            return fx;
        }

        internal static ParticleTemplate CaptureEmitter(GpuParticleEmitter emitter)
        {
            var t = new ParticleTemplate
            {
                Id = "",
                Name = string.IsNullOrWhiteSpace(emitter.DisplayName) ? emitter.GetType().Name : emitter.DisplayName,
                SpawnMode = emitter.SpawnMode,
                SpawnDurationSeconds = emitter.SpawnDurationSeconds,
                BurstSpawnCount = emitter.BurstSpawnCount,
                SpawnRate = emitter.SpawnRate,
                Lifetime = emitter.Lifetime,
                Size = emitter.Size,
                MaxParticles = (int)Math.Max(1u, emitter.MaxParticles),
                LocalOffset = emitter.LocalSpawnOffset,
                RadiusScaleReference = emitter.RadiusScaleReference,
                SpawnRadius = emitter.SpawnRadius,
                GravityScale = emitter.GravityScale,
            };

            switch (emitter)
            {
                case QuadParticleEmitter quad:
                    t.VisualType = ParticleTemplateVisualType.Quad;
                    t.StartColor = quad.StartColor;
                    t.EndColor = quad.EndColor;
                    t.InitialVelocityMin = quad.InitialVelocityMin;
                    t.InitialVelocityMax = quad.InitialVelocityMax;
                    t.InitialVelocity = (quad.InitialVelocityMin + quad.InitialVelocityMax) * 0.5f;
                    t.VelocityVariance = 0f;
                    t.SpawnRadius = quad.SpawnRadius;
                    t.GravityScale = quad.GravityScale;
                    t.GravityEnabled = quad.GravityEnabled;
                    t.OrientationMode = quad.OrientationMode;
                    t.StaticEulerDegrees = quad.StaticEulerDegrees;
                    t.EndSize = quad.EndSize;
                    t.SizeInertia = quad.SizeInertia;
                    t.SpeedMultiplier = quad.SpeedMultiplier;
                    t.CollideWithScene = quad.CollideWithScene;
                    t.TwinkleAmount = quad.TwinkleAmount;
                    t.TwinkleSpeed = quad.TwinkleSpeed;
                    t.CollisionResponse = quad.CollisionResponse;
                    t.CollisionFriction = quad.CollisionFriction;
                    t.CollisionRestitution = quad.CollisionRestitution;
                    t.CollisionRadius = quad.CollisionRadius;
                    t.Size = quad.Size;
                    t.TexturePath = string.IsNullOrWhiteSpace(quad.TexturePath)
                        ? ParticleTextureGpu.DefaultPath
                        : ResourceManager.NormalizePath(quad.TexturePath);
                    break;

                case StreakParticleEmitter ribbon:
                    t.VisualType = ParticleTemplateVisualType.Ribbon;
                    t.RibbonWidth = ribbon.RibbonWidth;
                    t.NodeSpacing = ribbon.NodeSpacing;
                    t.Stiffness = ribbon.Stiffness;
                    t.TrailDrag = ribbon.TrailDrag;
                    t.MaxTrailLength = ribbon.MaxTrailLength;
                    t.TipDriven = ribbon.TipDriven;
                    t.StartColor = ribbon.StartColor;
                    t.EndColor = ribbon.EndColor;
                    t.InitialVelocity = ribbon.InitialVelocity;
                    t.VelocityVariance = ribbon.VelocityVariance;
                    t.Size = ribbon.RibbonWidth;
                    t.TexturePath = string.IsNullOrWhiteSpace(ribbon.TexturePath)
                        ? ParticleTextureGpu.DefaultPath
                        : ResourceManager.NormalizePath(ribbon.TexturePath);
                    break;

                case LightningParticleEmitter bolt:
                    t.VisualType = ParticleTemplateVisualType.Lightning;
                    t.BranchCount = (int)Math.Max(1u, bolt.BranchCount);
                    t.BranchGrowDuration = bolt.BranchGrowDuration;
                    t.HoldDuration = bolt.HoldDuration;
                    t.FadeOutDuration = bolt.FadeOutDuration;
                    t.DisplacementScale = bolt.DisplacementScale;
                    t.Chaos = bolt.Chaos;
                    t.SegmentLength = bolt.SegmentLength;
                    t.TargetOffset = bolt.TargetOffset;
                    t.CoreColor = bolt.CoreColor;
                    t.GlowColor = bolt.GlowColor;
                    t.DirectionSpreadDegrees = bolt.DirectionSpreadDegrees;
                    t.FollowShieldRippleFront = bolt.FollowShieldRippleFront;
                    t.RippleFollowReach = bolt.RippleFollowReach;
                    t.Size = bolt.Size;
                    break;

                case ForceFieldParticleEmitter field:
                    t.VisualType = ParticleTemplateVisualType.ForceField;
                    t.Size = field.Radius;
                    t.HexSize = field.HexSize;
                    t.LineWidth = field.LineWidth;
                    t.RippleSpeed = field.RippleSpeed;
                    t.RippleWidth = field.RippleWidth;
                    t.ImpactIntensity = field.ImpactIntensity;
                    t.IdleShell = field.IdleShell;
                    t.ShellColor = field.ShellColor;
                    t.RippleColor = field.RippleColor;
                    t.InternalHexStrength = field.InternalHexStrength;
                    t.InternalHexColor = field.InternalHexColor;
                    t.MeshPath = string.IsNullOrWhiteSpace(field.MeshPath)
                        ? ""
                        : ResourceManager.NormalizePath(field.MeshPath);
                    break;

                case AfterburnerParticleEmitter ab:
                    t.VisualType = ParticleTemplateVisualType.Afterburner;
                    t.StartRadius = ab.StartRadius;
                    t.EndRadius = ab.EndRadius;
                    t.Length = ab.Length;
                    t.CoreColor = ab.CoreColor;
                    t.GlowColor = ab.GlowColor;
                    t.DiamondCount = ab.DiamondCount;
                    t.DiamondSpacing = ab.DiamondSpacing;
                    t.DiamondBrightness = ab.DiamondBrightness;
                    t.FlickerSpeed = ab.FlickerSpeed;
                    t.Opacity = ab.Opacity;
                    t.EmissiveStrength = ab.EmissiveStrength;
                    t.SoftDepthFade = ab.SoftDepthFade;
                    t.BlendMode = ab.BlendMode;
                    t.EnableRibbon = ab.EnableRibbon;
                    t.RibbonWidth = ab.RibbonWidth;
                    t.RibbonNodeSpacing = ab.RibbonNodeSpacing;
                    t.RibbonLifetime = ab.RibbonLifetime;
                    t.RibbonMaxTrailLength = ab.RibbonMaxTrailLength;
                    t.RibbonStartColor = ab.RibbonStartColor;
                    t.RibbonEndColor = ab.RibbonEndColor;
                    t.Size = ab.StartRadius;
                    break;

                default:
                    t.VisualType = ParticleTemplateVisualType.Quad;
                    break;
            }

            return t;
        }
    }
}
