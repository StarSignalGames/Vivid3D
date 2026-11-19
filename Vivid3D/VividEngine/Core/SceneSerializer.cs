using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Vivid3D.World;
using Vivid3D.World.Modifiers;
using Vivid3D.Core;
using Vivid3D.Draw;
using Vivid3D.Draw.Particles;
using OpenTK.Mathematics;
using System.Linq;
using Vivid3D.IO;

namespace Vivid3D.Core
{
    public class SceneSerializer
    {
        public class Vector2Data
        {
            public float X { get; set; }
            public float Y { get; set; }

            public Vector2Data() { }
            public Vector2Data(Vector2 v) { X = v.X; Y = v.Y; }
            public Vector2 ToVector2() => new Vector2(X, Y);
        }

        public class Vector3Data
        {
            public float X { get; set; }
            public float Y { get; set; }
            public float Z { get; set; }

            public Vector3Data() { }
            public Vector3Data(Vector3 v) { X = v.X; Y = v.Y; Z = v.Z; }
            public Vector3 ToVector3() => new Vector3(X, Y, Z);
        }

        public class Vector4Data
        {
            public float X { get; set; }
            public float Y { get; set; }
            public float Z { get; set; }
            public float W { get; set; }

            public Vector4Data() { }
            public Vector4Data(Vector4 v) { X = v.X; Y = v.Y; Z = v.Z; W = v.W; }
            public Vector4 ToVector4() => new Vector4(X, Y, Z, W);
        }

        public class MaterialData
        {
            public string? FilePath { get; set; }
            public string? Name { get; set; }
            public string? Type { get; set; }
            public Vector4Data? AlbedoColor { get; set; }
            public float Metallic { get; set; }
            public float Roughness { get; set; }
            public float AO { get; set; }
            public Vector3Data? EmissiveColor { get; set; }
            
            // Texture paths
            public string? AlbedoMap { get; set; }
            public string? NormalMap { get; set; }
            public string? MetallicMap { get; set; }
            public string? RoughnessMap { get; set; }
            public string? AOMap { get; set; }
            public string? EmissiveMap { get; set; }
            public string? HeightMap { get; set; }
            public bool Transparent { get; set; }
            public float Opacity { get; set; } = 0.5f;
            public bool AdditiveBlend { get; set; }
        }

        public class CameraComponentData
        {
            public float FieldOfView { get; set; } = 60.0f;
            public float NearPlane { get; set; } = 0.1f;
            public float FarPlane { get; set; } = 1000.0f;
            public float AspectRatio { get; set; } = 1.77f;
            public bool EnableDepthOfField { get; set; }
            public float FocusDistance { get; set; } = 5.0f;
            public float FocusRange { get; set; } = 2.5f;
            public float MaxBlurSize { get; set; } = 12.0f;
            public float DoFIntensity { get; set; } = 1.0f;
            public int DoFSampleCount { get; set; } = 32;
        }

        public class ComponentData
        {
            public string Type { get; set; } = "";
            public bool IsEnabled { get; set; } = true;
            public CameraComponentData? CameraSettings { get; set; }
            public Dictionary<string, object> Properties { get; set; } = new Dictionary<string, object>();
        }

        public class ModifierData
        {
            public string Type { get; set; } = "";
            public bool IsApplied { get; set; }
            public Dictionary<string, object> Properties { get; set; } = new Dictionary<string, object>();
        }

        public class NodeData
        {
            public string Name { get; set; } = "Node";
            /// <summary>Persistent id for <c>ref_node:id:…</c> references. Empty on legacy scenes.</summary>
            public string StableId { get; set; } = "";
            public string Type { get; set; } = "GraphNode";
            public bool IsActive { get; set; } = true;
            public Vector3Data LocalPosition { get; set; } = new Vector3Data();
            public Vector3Data EulerRotation { get; set; } = new Vector3Data();
            public Vector4Data? RotationQuat { get; set; }
            public Vector3Data LocalScale { get; set; } = new Vector3Data(Vector3.One);
            public string RenderKind { get; set; } = "Rasterizer";
            public string PhysicsType { get; set; } = "None";
            public bool IsStatic { get; set; }
            public string MovementType { get; set; } = "Static";
            public float Friction { get; set; } = 0.2f;
            public float Restitution { get; set; } = 0.6f;
            public float Mass { get; set; }
            public bool UseODO { get; set; }
            public bool EnvironmentMapping { get; set; } = true;
            public bool CastShadows { get; set; } = true;
            public bool RenderInBloom { get; set; } = true;
            public bool Interaction { get; set; }
            public float InteractionRange { get; set; } = 3.0f;
            public string InteractionCollision { get; set; } = "Tris";
            public bool UseOnce { get; set; }
            public bool DisplayInteraction { get; set; } = true;
            public bool Carryable { get; set; }
            public bool Pickupable { get; set; }
            public int CollisionLayer { get; set; } = 1;
            /// <summary>Editor Scene Graph folder/layer (empty = ungrouped).</summary>
            public string FolderName { get; set; } = "";
            /// <summary>Gameplay tags on the node (e.g. Enemy). Null/omitted on legacy scenes.</summary>
            public List<string>? Tags { get; set; }
            /// <summary>
            /// Viewport visibility. Null on legacy scenes (treat as true).
            /// </summary>
            public bool? IsVisible { get; set; }
            /// <summary>
            /// When false, no physics body is created. Null on legacy scenes (treat as true).
            /// </summary>
            public bool? PhysicsEnabled { get; set; }
            /// <summary>
            /// When false, OnUpdate is skipped. Null on legacy scenes (treat as true).
            /// </summary>
            public bool? UpdateEnabled { get; set; }

            public Dictionary<string, object> Properties { get; set; } = new Dictionary<string, object>();
            public List<ComponentData> Components { get; set; } = new List<ComponentData>();
            public List<ComponentData> Interactions { get; set; } = new List<ComponentData>();
            /// <summary>End-user <see cref="NodeLogic"/> scripts attached to the node.</summary>
            public List<ComponentData> Logics { get; set; } = new List<ComponentData>();
            public List<ModifierData> Modifiers { get; set; } = new List<ModifierData>();
            public List<NodeData> Children { get; set; } = new List<NodeData>();
            /// <summary>
            /// User nodes parented under a GameNode runtime mesh root (e.g. ParticleFX on an FBX).
            /// The mesh root itself is not serialized; these are reattached after mesh reload.
            /// </summary>
            public List<MeshAttachmentData>? MeshAttachments { get; set; }
            /// <summary>
            /// Per-node RenderKind under a skipped GameNode mesh tree (path from mesh root).
            /// Omitted when the whole mesh shares one kind (stored on <see cref="RenderKind"/>).
            /// </summary>
            public Dictionary<string, string>? MeshRenderKinds { get; set; }
        }

        /// <summary>A scene node stored relative to a GameNode's runtime mesh root.</summary>
        public class MeshAttachmentData
        {
            /// <summary>
            /// Path from the mesh root to the attachment's parent (empty = mesh root itself).
            /// Segments are child names separated by '/'.
            /// </summary>
            public string ParentPath { get; set; } = "";
            public NodeData Node { get; set; } = new NodeData();
        }

        public class RenderSettingsData
        {
            public bool EnableVirtualShadowMaps { get; set; } = false;
            public bool VsmPointLightsOnly { get; set; } = true;
            public bool VsmDebugVisualize { get; set; }
            public bool VsmDebugShowAtlasDepth { get; set; }
            public bool VsmDebugShowReceiverDepth { get; set; }
            public bool EnableShadowMapCache { get; set; } = true;
            public uint PhysicalAtlasRes { get; set; } = 4096;
            public bool EnableAutoAtlas { get; set; } = true;
            public uint VirtualResDirectional { get; set; } = 2048;
            public uint VirtualResSpot { get; set; } = 1024;
            public uint VirtualResPointFace { get; set; } = 512;
            public bool HalfResShading { get; set; }
            public bool HalfResResolve { get; set; }
            public bool ResolveTileSkip { get; set; } = true;
            /// <summary><see cref="GameRenderer.MsaaQuality"/> as int (0/2/4/8).</summary>
            public int SceneMsaaQuality { get; set; } = (int)GameRenderer.MsaaQuality.Off;
            /// <summary><see cref="GameRenderer.MsaaQuality"/> as int (0/2/4/8).</summary>
            public int OverlayMsaaQuality { get; set; } = (int)GameRenderer.MsaaQuality.Off;
            /// <summary>Editor chrome GUI MSAA (Vulkan). Default Off.</summary>
            public int EditorGuiMsaaQuality { get; set; } = (int)GameRenderer.MsaaQuality.Off;
            /// <summary>Game/play chrome GUI MSAA (Vulkan). Default Off.</summary>
            public int GameGuiMsaaQuality { get; set; } = (int)GameRenderer.MsaaQuality.Off;
            public bool EnableCinematicSSR { get; set; }
            public bool EnableGtao { get; set; }
            public float GtaoRadius { get; set; } = 1.25f;
            public float GtaoIntensity { get; set; } = 1.0f;
            public int GtaoQuality { get; set; } = 1;
            public bool GpuDrivenInstances { get; set; } = true;
            public bool EnableEditorGpuCull { get; set; } = true;
            /// <summary><see cref="GameRenderer.InstanceCullMode"/> as int. Null = legacy scene (derive from flags).</summary>
            public int? InstanceCullMode { get; set; }
            public bool? EnableGpuBvhCull { get; set; }
            /// <summary>Prev-frame Hi-Z. Null = scene saved before this field existed.</summary>
            public bool? EnableOcclusionCulling { get; set; }
            /// <summary>Mesh-shader clusters for rigid meshes over the triangle threshold. Null = legacy scene.</summary>
            public bool? MeshletsEnabled { get; set; }
            /// <summary>Coarser cluster levels under the pixel-error target. Null = legacy scene.</summary>
            public bool? MeshletFlux { get; set; }
            /// <summary>Scenes saved when the cut was named Nanite. Not written.</summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
            public bool? MeshletNanite { get; set; }
            public int? MeshletTriangleThreshold { get; set; }
            public float? MeshletErrorPixels { get; set; }
            /// <summary>Largest cook-time surface move, percent of mesh size. Null = 5.</summary>
            public float? MeshletCollapsePercent { get; set; }
            /// <summary><see cref="FluxLodQuality"/> as int. Null = scene saved before the quality steps.</summary>
            public int? FluxLodQuality { get; set; }
            public bool MeshLodEnabled { get; set; } = true;
            public bool OdoEnabled { get; set; } = false;
            public float OdoTargetErrorPixels { get; set; } = 0.5f;
            public float OdoRefineHysteresisPixels { get; set; } = 0.125f;
            public bool DisableCommandCache { get; set; }
            public bool EnableVolumetricFog { get; set; } = false;
            public float VolumetricShadowContrast { get; set; } = 1.85f;
            public float VolumetricShadowSoftness { get; set; } = 0.72f;
            public float VolumetricShadowFloor { get; set; } = 0.04f;
            public float VolumetricScatteringScale { get; set; } = 1.0f;
            public bool EnableVolumetricTemporal { get; set; } = true;
            public float VolumetricTemporalBlend { get; set; } = 0.07f;
            public bool EnableEmissiveBloom { get; set; } = true;
            public float EmissiveBloomIntensity { get; set; } = 1.35f;
            public float EmissiveBloomBlurRadius { get; set; } = 3.5f;
            public int EmissiveBloomBlurPasses { get; set; } = 3;
            public float EmissiveBloomBoost { get; set; } = 1.8f;
            public float EmissiveBloomThreshold { get; set; } = 0.05f;
            public string UpscaleMethod { get; set; } = "None";
            public float RenderScale { get; set; } = 1.0f;
            public string EnvironmentType { get; set; } = "CubeMap";
            public bool EnableIBL { get; set; } = true;
            /// <summary>Project-relative path to an HDR equirect for CubeMap sky / IBL.</summary>
            public string? HdrPath { get; set; }
            /// <summary>CubeMap IBL brightness multiplier (1 = default, up to 8).</summary>
            public float HdrBrightness { get; set; } = 1f;
            public Vector3Data? EnvironmentColor { get; set; }
            public float PbrSkyTimeOfDayHours { get; set; } = 14f;
            public int PbrSkyDayOfYear { get; set; } = 174;
            public float PbrSkyLatitudeDeg { get; set; } = 51.5f;
            public float PbrSkyLongitudeDeg { get; set; } = 0f;
            public float PbrSkyPlayRate { get; set; } = 0f;
            public float PbrSkyStarSeed { get; set; } = 42.17f;
            public bool CloudsEnabled { get; set; }
            public Vector3Data? CloudCenter { get; set; }
            public Vector3Data? CloudHalfExtents { get; set; }
            public float CloudCoverage { get; set; } = 0.58f;
            public float CloudDensityScale { get; set; } = 0.06f;
            public float CloudAbsorption { get; set; } = 0.004f;
            public float CloudScattering { get; set; } = 0.22f;
            public float CloudPhaseG { get; set; } = 0.55f;
            public int CloudSeed { get; set; } = 1337;
            public Vector3Data? CloudWindOffset { get; set; }
            public float CloudAnimSpeed { get; set; } = 400f;
            public int CloudMaxSteps { get; set; } = 80;
            public int CloudQuality { get; set; } = 1;
            public float CloudShadowStrength { get; set; } = 0.85f;
            public float CloudGodRayIntensity { get; set; } = 0f;
            public bool EnableEpipolarShafts { get; set; } = true;
            public float EpipolarShaftIntensity { get; set; } = 0.75f;
            public float ShaftCookieContrast { get; set; } = 2.0f;
            public float ShaftContrast { get; set; } = 1.7f;

            public bool RainEnabled { get; set; }
            public float RainIntensity { get; set; } = 0.55f;
            public Vector3Data? RainWind { get; set; }
            public float RainPuddleAmount { get; set; } = 0.85f;
            public float RainPuddleRadius { get; set; } = 44f;
            public float RainPuddleFadeSeconds { get; set; } = 0.8f;
            public bool RainIndoorOcclusion { get; set; } = true;
            public bool RainSplashes { get; set; } = true;
            public bool RainLensFlecks { get; set; } = true;
            public bool RainVolumeHaze { get; set; } = true;
            public float RainVolumeStrength { get; set; } = 1f;
            public float RainLensStrength { get; set; } = 1f;
            public float RainBoxHeight { get; set; } = 32f;
            public float RainFallSpeedBase { get; set; } = 6.6f;
            public float RainFallSpeedBoost { get; set; } = 3.2f;
            public float RainStreakDensity { get; set; } = 1f;
            public float RainSplashRate { get; set; } = 1f;
            public float RainWetnessGain { get; set; } = 0.35f;
            public float RainWetnessLoss { get; set; } = 0.12f;

            public int RtSetup { get; set; }
            public int RtReflectionQuality { get; set; }
            public int RtBounceCount { get; set; } = 2;
            public float RtMaxRayDistance { get; set; } = 10000f;
            public float RtShadowRayBias { get; set; } = 0.01f;
            public bool RtEnableReflections { get; set; } = true;
            public bool RtEnableBillboardReflections { get; set; } = true;
            public bool RtEnableShadows { get; set; } = true;
            public bool RtEnableFillLights { get; set; } = true;
            public bool RtEnableSkyboxReflections { get; set; } = true;
            public float RtRoughnessScale { get; set; } = 1f;
            public float RtRoughnessBias { get; set; } = 0f;
            public float RtMetallicScale { get; set; } = 1f;
            public float RtMetallicBias { get; set; } = 0f;
            public float RtReflectionSoftness { get; set; } = 0f;
            public float RtReflectionMetallicMin { get; set; } = 0f;
            public bool RtEnableDielectricReflections { get; set; } = true;
            public float RtIndirectScale { get; set; } = 1f;
            public float RtEnvIntensity { get; set; } = 0.4f;
            public bool RtEnableDenoise { get; set; } = true;
            public int RtDenoisePasses { get; set; } = 4;
            public bool RtEnableFireflyClamp { get; set; } = true;
            public float RtFireflyThreshold { get; set; } = 1.5f;
            public float RtFireflyMix { get; set; } = 0.9f;
            public float RtSpatialStrength { get; set; } = 1f;
            public float RtDepthSensitivity { get; set; } = 1f;
            public float RtNormalSensitivity { get; set; } = 1f;
            public float RtLumaSensitivity { get; set; } = 1f;
            public bool RtEnableTemporal { get; set; } = true;
            public float RtTemporalHistory { get; set; } = 0.92f;
            public bool RtEnableRtAntiAliasing { get; set; } = true;
            public bool RtEnableDistanceRtAa { get; set; } = true;
            public bool RtEnableRtWater { get; set; } = true;
            public bool RtEnableRtWaterHybridSsr { get; set; } = true;
            /// <summary>1.0 = raster/FSR render size. Legacy scenes may omit this.</summary>
            public float RtTraceResolutionScale { get; set; } = 1f;
            /// <summary>Legacy; migrated into <see cref="RtTraceResolutionScale"/> on load.</summary>
            public bool RtEnableRtWaterHalfRes { get; set; } = true;
            /// <summary>Legacy; migrated into <see cref="RtTraceResolutionScale"/> on load.</summary>
            public bool RtEnableHalfResTracing { get; set; } = false;
            public float RtTlasCullDistance { get; set; } = 0f;
            public bool RtEnableTlasFrustumCull { get; set; } = true;
            public bool RtEnableSer { get; set; } = true;
        }

        /// <summary>Serialized post-process instance (type + Enabled + all writable public properties).</summary>
        public class PostProcessData
        {
            public string TypeName { get; set; } = "";
            public bool Enabled { get; set; }
            public Dictionary<string, object?> Properties { get; set; } = new Dictionary<string, object?>();
        }

        public class SceneData
        {
            /// <summary>Display name for loading UI / tools. Serialized first in scene JSON.</summary>
            public string? SceneName { get; set; }
            /// <summary>Project-relative path to the loading-screen image texture.</summary>
            public string? SceneImage { get; set; }
            /// <summary>Multi-line scenario blurb for loading UI (ISmartText SceneScenario).</summary>
            public string? SceneScenario { get; set; }
            public int Version { get; set; } = 4;
            public string? ActiveGameCameraNodeName { get; set; }
            public string? SceneHud { get; set; }
            public string? ConversationUI { get; set; }
            public string? StartEvent { get; set; }
            public string? GuiTheme { get; set; }
            public string? GuiFontPath { get; set; }
            public string? NavigationPath { get; set; }
            /// <summary>Project-relative .scene this graph came from. Saves store it so a reload can find the nav sidecar.</summary>
            public string? SourceScenePath { get; set; }
            public Vector3Data? EditorCameraPosition { get; set; }
            public float EditorCameraYaw { get; set; }
            public float EditorCameraPitch { get; set; }
            /// <summary>Full type name of the selected editor CameraOverload; null/missing = Normal.</summary>
            public string? EditorCameraOverload { get; set; }
            public CameraComponentData? EditorCameraSettings { get; set; }
            public RenderSettingsData? RenderSettings { get; set; }
            public List<PostProcessData>? PostProcesses { get; set; }
            /// <summary>Collapsed Scene Graph folder names (editor UI state).</summary>
            public List<string>? CollapsedFolders { get; set; }
            /// <summary>All Scene Graph folder names, including empty folders.</summary>
            public List<string>? SceneFolders { get; set; }
            /// <summary>Child layer → parent layer nesting (empty/missing = top-level).</summary>
            public Dictionary<string, string>? SceneFolderParents { get; set; }
            /// <summary>Per-layer render enable; omit or true = on. Only false entries need persist.</summary>
            public Dictionary<string, bool>? SceneFolderVisible { get; set; }
            /// <summary>Per-layer physics enable; omit or true = on.</summary>
            public Dictionary<string, bool>? SceneFolderPhysicsEnabled { get; set; }
            /// <summary>Per-layer update enable; omit or true = on.</summary>
            public Dictionary<string, bool>? SceneFolderUpdateEnabled { get; set; }
            public List<NodeData> Roots { get; set; } = new List<NodeData>();
        }

        /// <summary>Full type name of the editor CameraOverload in use (set by the editor); null = Normal. Written to scenes on save.</summary>
        public static string? CurrentEditorCameraOverload { get; set; }

        /// <summary>Editor camera FOV / far plane from before the active camera overload forced its own; null when none is forced. Saved instead of the forced values.</summary>
        public static float? EditorCameraFovBeforeOverload { get; set; }
        public static float? EditorCameraFarBeforeOverload { get; set; }

        public class LoadSceneResult
        {
            public string? SceneName { get; set; }
            public string? SceneImagePath { get; set; }
            public string? SceneScenario { get; set; }
            public string? ActiveGameCameraNodeName { get; set; }
            public Vector3? EditorCameraPosition { get; set; }
            public float EditorCameraYaw { get; set; }
            public float EditorCameraPitch { get; set; }
            /// <summary>Full type name of the selected editor CameraOverload; null/missing = Normal.</summary>
            public string? EditorCameraOverload { get; set; }
        }

        /// <summary>
        /// Optional progress + main-thread marshal for editor scene loads.
        /// GPU work (graph clear, bake, texture wait) runs on the render/UI thread.
        /// </summary>
        public sealed class SceneLoadOptions
        {
            public Action<float, string>? OnProgress { get; set; }
            public Action<Action>? RunOnMainThread { get; set; }

            /// <summary>
            /// Populate <see cref="GameGraph"/> only — skip applying global render settings,
            /// <see cref="GameRenderer.ReleaseSceneGpuResources"/>, bake, and FX bind.
            /// Used by Project Audit so loading every <c>.scene</c> does not destroy Scene View.
            /// </summary>
            public bool GraphOnly { get; set; }

            /// <summary>
            /// StopPlay restore: reload graph nodes from the pre-play snapshot but keep mesh
            /// atlases / texture / BLAS caches. Full <see cref="GameRenderer.ReleaseSceneGpuResources"/>
            /// on NYBridge Shift+Esc was a multi-second pause then AMD TDR on the first editor frame.
            /// </summary>
            public bool PreserveGpuResources { get; set; }
        }

        public class DeferredReference
        {
            public object TargetObject { get; set; } = null!;
            public System.Reflection.PropertyInfo Property { get; set; } = null!;
            public string Path { get; set; } = "";
            /// <summary>True when <see cref="Path"/> is a <see cref="GameObject.StableId"/> (not a hierarchy path).</summary>
            public bool IsByStableId { get; set; }
            /// <summary>Component slot (<c>ref_comp:</c>). Mutually exclusive with <see cref="IsInteraction"/>.</summary>
            public bool IsComponent { get; set; }
            /// <summary>NodeInteraction slot (<c>ref_ix:</c>). Mutually exclusive with <see cref="IsComponent"/>.</summary>
            public bool IsInteraction { get; set; }
        }

        private static readonly List<DeferredReference> _deferredReferences = new List<DeferredReference>();
        private static string? _currentSceneDirectory;

        public static string GetNodePath(GameObject? obj)
        {
            if (obj == null) return "";
            var pathParts = new List<string>();
            GameObject? current = obj;
            while (current != null)
            {
                if (current.Name == "Editor Camera" || current.Name == "Translation Gizmo" || current.Name == "Rotation Gizmo" || current.IsEditorTransient)
                {
                    // Skip editor transient nodes/gizmos in paths
                }
                else
                {
                    pathParts.Insert(0, current.Name);
                }
                current = current.Parent;
            }
            // '/' so names like "smoke.FX" are not ambiguous (legacy used '.').
            return "scene/" + string.Join("/", pathParts);
        }

        /// <summary>Find a node by persistent <see cref="GameObject.StableId"/>.</summary>
        public static GraphNode? FindNodeByStableId(GameGraph graph, string stableId)
        {
            if (graph == null || string.IsNullOrWhiteSpace(stableId))
                return null;

            // Prefer O(1) index when GameGraph has one (avoids NYBridge full DFS on every resolve).
            if (graph.TryFindByStableId(stableId, out var indexed))
                return indexed;

            GraphNode? Walk(GraphNode node)
            {
                if (string.Equals(node.StableId, stableId, StringComparison.OrdinalIgnoreCase))
                    return node;
                foreach (var child in node.Children.OfType<GraphNode>())
                {
                    var hit = Walk(child);
                    if (hit != null) return hit;
                }
                return null;
            }

            foreach (var root in graph.Roots)
            {
                var hit = Walk(root);
                if (hit != null) return hit;
            }
            return null;
        }

        public static GraphNode? FindNodeByPath(GameGraph graph, string path)
        {
            if (string.IsNullOrEmpty(path) || graph == null) return null;

            // New format: scene/Root/Child (safe with '.' in names)
            if (path.StartsWith("scene/", StringComparison.Ordinal))
            {
                string rest = path.Substring("scene/".Length);
                if (string.IsNullOrEmpty(rest)) return null;
                return FindNodeBySegments(graph, rest.Split('/', StringSplitOptions.RemoveEmptyEntries));
            }

            if (!path.StartsWith("scene.", StringComparison.Ordinal))
                return null;

            string legacy = path.Substring("scene.".Length);
            if (string.IsNullOrEmpty(legacy)) return null;

            // Legacy dotted paths: prefer longest name match so "smoke.FX" is one node, not smoke→FX.
            return FindNodeByLegacyDottedPath(graph, legacy);
        }

        private static GraphNode? FindNodeBySegments(GameGraph graph, string[] parts)
        {
            if (parts.Length == 0) return null;
            GraphNode? current = graph.Roots.FirstOrDefault(r => r.Name == parts[0]);
            if (current == null) return null;
            for (int i = 1; i < parts.Length; i++)
            {
                current = current.Children.OfType<GraphNode>().FirstOrDefault(c => c.Name == parts[i]);
                if (current == null) return null;
            }
            return current;
        }

        /// <summary>
        /// Resolve <c>scene.a.b.c</c> when node names may contain dots.
        /// At each level, pick the longest child/root name that is a prefix of the remaining path.
        /// </summary>
        private static GraphNode? FindNodeByLegacyDottedPath(GameGraph graph, string remaining)
        {
            IEnumerable<GraphNode> candidates = graph.Roots;
            GraphNode? current = null;

            while (!string.IsNullOrEmpty(remaining))
            {
                GraphNode? best = null;
                int bestLen = -1;
                foreach (var node in candidates)
                {
                    string name = node.Name ?? "";
                    if (name.Length == 0) continue;
                    if (remaining.Equals(name, StringComparison.Ordinal))
                    {
                        if (name.Length > bestLen)
                        {
                            best = node;
                            bestLen = name.Length;
                        }
                    }
                    else if (remaining.StartsWith(name + ".", StringComparison.Ordinal) && name.Length > bestLen)
                    {
                        best = node;
                        bestLen = name.Length;
                    }
                }

                if (best == null)
                    return null;

                current = best;
                if (remaining.Length == best.Name.Length)
                    return current;

                remaining = remaining.Substring(best.Name.Length + 1); // skip "name."
                candidates = current.Children.OfType<GraphNode>();
            }

            return current;
        }

        private static GraphNode? ResolveNodeRef(GameGraph graph, string pathOrId, bool byStableId)
        {
            if (byStableId)
                return FindNodeByStableId(graph, pathOrId);
            return FindNodeByPath(graph, pathOrId);
        }

        private static void ResolveDeferredReferences(GameGraph graph)
        {
            foreach (var def in _deferredReferences)
            {
                try
                {
                    if (def.IsInteraction)
                    {
                        var parts = def.Path.Split('#');
                        if (parts.Length == 2)
                        {
                            var nodeKey = parts[0];
                            var ixTypeName = parts[1];
                            var targetNode = ResolveNodeRef(graph, nodeKey, def.IsByStableId);
                            if (targetNode != null)
                            {
                                var interaction = targetNode.Interactions.FirstOrDefault(ix =>
                                    ix != null && (
                                        ix.GetType().Name == ixTypeName
                                        || ix.GetType().Name.Equals(ixTypeName, StringComparison.OrdinalIgnoreCase)
                                        || IsAssignableInteractionTypeName(ix.GetType(), def.Property.PropertyType, ixTypeName)));
                                if (interaction != null && def.Property.PropertyType.IsInstanceOfType(interaction))
                                {
                                    def.Property.SetValue(def.TargetObject, interaction);
                                }
                                else if (interaction != null)
                                {
                                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneSerializer] Deferred interaction ref '{def.Path}' type mismatch for {def.Property.Name} ({def.Property.PropertyType.Name}).");
                                }
                                else
                                {
                                    // Fallback: first interaction assignable to the property type (script assembly rename).
                                    interaction = targetNode.Interactions.FirstOrDefault(ix =>
                                        ix != null && def.Property.PropertyType.IsInstanceOfType(ix));
                                    if (interaction != null)
                                        def.Property.SetValue(def.TargetObject, interaction);
                                }
                            }
                            else
                            {
                                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneSerializer] Deferred interaction ref unresolved: '{def.Path}'");
                            }
                        }
                    }
                    else if (def.IsComponent)
                    {
                        var parts = def.Path.Split('#');
                        if (parts.Length == 2)
                        {
                            var nodeKey = parts[0];
                            var compTypeName = parts[1];
                            var targetNode = ResolveNodeRef(graph, nodeKey, def.IsByStableId);
                            if (targetNode != null)
                            {
                                var comp = targetNode.Components.FirstOrDefault(c =>
                                    c.GetType().Name == compTypeName
                                    || c.GetType().Name.Equals(compTypeName, StringComparison.OrdinalIgnoreCase));
                                if (comp != null && def.Property.PropertyType.IsInstanceOfType(comp))
                                {
                                    def.Property.SetValue(def.TargetObject, comp);
                                }
                                else if (comp != null)
                                {
                                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneSerializer] Deferred component ref '{def.Path}' type mismatch for {def.Property.Name} ({def.Property.PropertyType.Name}).");
                                }
                            }
                            else
                            {
                                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneSerializer] Deferred component ref unresolved: '{def.Path}'");
                            }
                        }
                    }
                    else
                    {
                        var targetNode = ResolveNodeRef(graph, def.Path, def.IsByStableId);
                        if (targetNode != null)
                        {
                            if (def.Property.PropertyType.IsInstanceOfType(targetNode))
                            {
                                def.Property.SetValue(def.TargetObject, targetNode);
                            }
                            else
                            {
                                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneSerializer] Deferred node ref '{def.Path}' type mismatch for {def.Property.Name} ({def.Property.PropertyType.Name}).");
                            }
                        }
                        else
                        {
                            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneSerializer] Deferred node ref unresolved: '{def.Path}' (byId={def.IsByStableId})");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[SceneSerializer] Error resolving deferred reference {def.Path} for property {def.Property.Name}: {ex.Message}");
                }
            }
            _deferredReferences.Clear();
        }

        private static bool IsAssignableInteractionTypeName(Type instanceType, Type propertyType, string savedTypeName)
        {
            if (propertyType.IsAssignableFrom(instanceType)) return true;
            if (instanceType.Name.Equals(savedTypeName, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static object? SerializePropertyVal(object val)
        {
            if (val is Vector2 v2) return new Vector2Data(v2);
            if (val is Vector3 v3) return new Vector3Data(v3);
            if (val is Vector4 v4) return new Vector4Data(v4);
            if (val is GraphNode gn)
            {
                gn.EnsureStableId();
                return "ref_node:id:" + gn.StableId;
            }
            if (val is NodeComponent nc)
            {
                nc.Owner?.EnsureStableId();
                string ownerId = nc.Owner?.StableId ?? "";
                return "ref_comp:id:" + ownerId + "#" + nc.GetType().Name;
            }
            if (val is NodeInteraction nix)
            {
                nix.Node?.EnsureStableId();
                string ownerId = nix.Node?.StableId ?? "";
                return "ref_ix:id:" + ownerId + "#" + nix.GetType().Name;
            }
            if (val is Enum)
                return Convert.ToInt32(val);
            return val;
        }

        private static readonly HashSet<string> PostProcessSkipProps = new(StringComparer.Ordinal)
        {
            "Name", "Presets", "IsAltered", "Enabled", "BlurRadius"
        };

        private static bool IsPostProcessPropertySerializable(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal))
                return true;
            if (type == typeof(Vector2) || type == typeof(Vector3) || type == typeof(Vector4))
                return true;
            return false;
        }

        /// <summary>
        /// Ensures the editor Vulkan post stack has the standard effects (including Bloom)
        /// so save/load always has something to round-trip against.
        /// </summary>
        public static void EnsureStandardPostProcesses(IList<PostProcess>? live)
        {
            if (live == null) return;
            EnsureLivePostProcess(live, typeof(CinematicSSR), () => new CinematicSSR { Enabled = false, DebugMode = 0 });
            EnsureLivePostProcess(live, typeof(RainPuddlePostProcess), () => new RainPuddlePostProcess { Enabled = false });
            EnsureLivePostProcess(live, typeof(RainVolumePostProcess), () => new RainVolumePostProcess { Enabled = false });
            EnsureLivePostProcess(live, typeof(RainLensPostProcess), () => new RainLensPostProcess { Enabled = false });
            EnsureLivePostProcess(live, typeof(CinematicMotionBlur), () => new CinematicMotionBlur
            {
                Enabled = false,
                ShutterAngle = 0.5f,
                SampleCount = 64,
                Strength = 1.0f,
                DebugMode = CinematicMotionBlur.CMBlurDebugMode.Off
            });
            EnsureLivePostProcess(live, typeof(BloomPostProcess), () => new BloomPostProcess { Enabled = false });
            EnsureLivePostProcess(live, typeof(LensFlarePostProcess), () => new LensFlarePostProcess { Enabled = false });
            EnsureLivePostProcess(live, typeof(AcesTonemapPostProcess), () => new AcesTonemapPostProcess { Enabled = false });
        }

        private static void EnsureLivePostProcess(IList<PostProcess> live, Type type, Func<PostProcess> factory)
        {
            foreach (var pp in live)
            {
                if (pp != null && type.IsInstanceOfType(pp))
                    return;
            }

            var created = factory();
            int insertAt = live.Count;
            for (int i = 0; i < live.Count; i++)
            {
                if (live[i] is AcesTonemapPostProcess)
                {
                    insertAt = i;
                    break;
                }
            }
            // Tonemap itself always appends.
            if (type == typeof(AcesTonemapPostProcess))
                live.Add(created);
            else
                live.Insert(insertAt, created);
        }

        private static PostProcess? CreatePostProcessByTypeName(string? typeName)
        {
            if (string.IsNullOrWhiteSpace(typeName)) return null;
            Type? type = ResolvePostProcessType(typeName);
            if (type == null || type.IsAbstract || !typeof(PostProcess).IsAssignableFrom(type))
                return null;
            try
            {
                return (PostProcess?)Activator.CreateInstance(type);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SceneSerializer] Failed to create PostProcess '{typeName}': {ex.Message}");
                return null;
            }
        }

        private static Type? ResolvePostProcessType(string typeName)
        {
            Type? type = Type.GetType(typeName, throwOnError: false);
            if (type != null) return type;

            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    type = asm.GetType(typeName, throwOnError: false);
                    if (type != null) return type;
                    type = asm.GetTypes().FirstOrDefault(t =>
                        typeof(PostProcess).IsAssignableFrom(t)
                        && (string.Equals(t.FullName, typeName, StringComparison.Ordinal)
                            || string.Equals(t.Name, typeName, StringComparison.OrdinalIgnoreCase)));
                    if (type != null) return type;
                }
                catch
                {
                    // Dynamic assemblies may throw on GetTypes.
                }
            }
            return null;
        }

        private static bool PostProcessTypeMatches(PostProcess pp, string typeName)
        {
            string full = pp.GetType().FullName ?? "";
            string name = pp.GetType().Name;
            return string.Equals(full, typeName, StringComparison.Ordinal)
                || string.Equals(name, typeName, StringComparison.Ordinal)
                || full.EndsWith("." + typeName, StringComparison.Ordinal);
        }

        private static List<PostProcessData> SerializePostProcesses(IReadOnlyList<PostProcess>? list)
        {
            var result = new List<PostProcessData>();
            if (list == null) return result;

            foreach (var pp in list)
            {
                var data = new PostProcessData
                {
                    TypeName = pp.GetType().FullName ?? pp.GetType().Name,
                    Enabled = pp.Enabled
                };

                var props = pp.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .GroupBy(p => p.Name)
                    .Select(g => g.First());

                foreach (var prop in props)
                {
                    if (!prop.CanRead || !prop.CanWrite) continue;
                    if (PostProcessSkipProps.Contains(prop.Name)) continue;
                    if (prop.GetIndexParameters().Length > 0) continue;
                    if (!IsPostProcessPropertySerializable(prop.PropertyType)) continue;

                    try
                    {
                        object? val = prop.GetValue(pp);
                        if (val == null) continue;

                        data.Properties[prop.Name] = SerializePropertyVal(val);
                    }
                    catch { /* skip unreadable */ }
                }

                result.Add(data);
            }

            return result;
        }

        private static List<PostProcessData>? _lastScenePostProcesses;

        /// <summary>
        /// Re-apply the post-process values authored in the last loaded scene (after something such as the
        /// project's graphics tier has overwritten them), so a preview matches the editor's play mode.
        /// </summary>
        public static void ReapplyLastScenePostProcesses(IList<PostProcess>? live)
        {
            if (live == null || live.Count == 0 || _lastScenePostProcesses == null)
                return;
            ApplyPostProcesses(_lastScenePostProcesses, live, null);
        }

        private static List<PostProcessData>? _pendingPostProcessLoad;
        private static bool? _pendingLegacyEnableSsr;

        /// <summary>
        /// Apply any post-process settings deferred because the live stack was empty at load time
        /// (e.g. scene opened before SceneView finished creating InstancePostProcesses).
        /// </summary>
        public static void ApplyPendingPostProcesses(IList<PostProcess>? live)
        {
            if (_pendingPostProcessLoad == null && !_pendingLegacyEnableSsr.HasValue)
                return;
            ApplyPostProcesses(_pendingPostProcessLoad, live, _pendingLegacyEnableSsr);
            _pendingPostProcessLoad = null;
            _pendingLegacyEnableSsr = null;
        }

        private static void ApplyPostProcesses(List<PostProcessData>? saved, IList<PostProcess>? live, bool? legacyEnableSsr)
        {
            if (saved != null && saved.Count > 0)
                _lastScenePostProcesses = saved;
            if (live == null)
            {
                _pendingPostProcessLoad = saved;
                _pendingLegacyEnableSsr = legacyEnableSsr;
                return;
            }

            // Empty stack at load time: keep pending until SceneView registers effects.
            if (live.Count == 0 && (saved == null || saved.Count == 0) && !legacyEnableSsr.HasValue)
                return;
            if (live.Count == 0)
            {
                _pendingPostProcessLoad = saved;
                _pendingLegacyEnableSsr = legacyEnableSsr;
                return;
            }

            EnsureStandardPostProcesses(live);

            if (saved != null && saved.Count > 0)
            {
                foreach (var data in saved)
                {
                    PostProcess? match = null;
                    foreach (var pp in live)
                    {
                        if (PostProcessTypeMatches(pp, data.TypeName))
                        {
                            match = pp;
                            break;
                        }
                    }

                    if (match == null)
                    {
                        match = CreatePostProcessByTypeName(data.TypeName);
                        if (match != null)
                        {
                            int insertAt = live.Count;
                            for (int i = 0; i < live.Count; i++)
                            {
                                if (live[i] is AcesTonemapPostProcess)
                                {
                                    insertAt = i;
                                    break;
                                }
                            }
                            if (match is AcesTonemapPostProcess)
                                live.Add(match);
                            else
                                live.Insert(insertAt, match);
                        }
                    }

                    if (match == null) continue;

                    match.Enabled = data.Enabled;
                    ApplyPostProcessProperties(match, data.Properties);
                    // Old inspector range was 0–10; scenes saved while clamped still have 10.
                    if (match is CinematicSSR ssr && ssr.MaxSteps <= 10)
                        ssr.MaxSteps = 300;
                }
            }
            else if (legacyEnableSsr.HasValue)
            {
                // Older scenes only stored EnableCinematicSSR in RenderSettings.
                foreach (var pp in live)
                {
                    if (pp is CinematicSSR)
                        pp.Enabled = legacyEnableSsr.Value;
                }
            }

            _pendingPostProcessLoad = null;
            _pendingLegacyEnableSsr = null;
        }

        // Property metadata is fixed per type, so each (type, name) lookup is done once per process.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Type, string), PropertyInfo?> _writablePropertyCache = new();

        private static PropertyInfo? FindWritablePublicProperty(Type type, string name) =>
            _writablePropertyCache.GetOrAdd((type, name), key =>
            {
                var p = key.Item1.GetProperty(key.Item2, BindingFlags.Public | BindingFlags.Instance);
                return p != null && p.CanWrite ? p : null;
            });

        private static void ApplyPostProcessProperties(PostProcess target, Dictionary<string, object?>? properties)
        {
            if (properties == null || properties.Count == 0) return;

            var type = target.GetType();
            foreach (var kv in properties)
            {
                var prop = FindWritablePublicProperty(type, kv.Key);
                if (prop == null) continue;

                try
                {
                    object? raw = kv.Value;
                    if (raw is JsonElement je)
                        raw = ConvertJsonElement(je, prop.PropertyType);
                    if (raw == null) continue;

                    if (prop.PropertyType.IsEnum)
                    {
                        if (raw is string es)
                            prop.SetValue(target, Enum.Parse(prop.PropertyType, es, ignoreCase: true));
                        else
                            prop.SetValue(target, Enum.ToObject(prop.PropertyType, Convert.ToInt32(raw)));
                        continue;
                    }

                    if (prop.PropertyType == typeof(Vector2) && raw is Vector2Data v2d)
                    {
                        prop.SetValue(target, v2d.ToVector2());
                        continue;
                    }
                    if (prop.PropertyType == typeof(Vector3) && raw is Vector3Data v3d)
                    {
                        prop.SetValue(target, v3d.ToVector3());
                        continue;
                    }
                    if (prop.PropertyType == typeof(Vector4) && raw is Vector4Data v4d)
                    {
                        prop.SetValue(target, v4d.ToVector4());
                        continue;
                    }

                    // JsonElement → Dictionary round-trip may yield JsonElement for nested Vector*Data
                    if (raw is JsonElement nested)
                        raw = ConvertJsonElement(nested, prop.PropertyType);

                    prop.SetValue(target, Convert.ChangeType(raw, prop.PropertyType));
                }
                catch (Exception ex)
                {
                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneSerializer] PostProcess property '{kv.Key}' on {type.Name}: {ex.Message}");
                }
            }
        }

        private static object? ConvertJsonElement(JsonElement je, Type targetType)
        {
            if (je.ValueKind == JsonValueKind.Null || je.ValueKind == JsonValueKind.Undefined)
                return null;

            if (targetType == typeof(string))
                return je.GetString();
            if (targetType == typeof(bool))
                return je.GetBoolean();
            if (targetType == typeof(int) || targetType == typeof(int?))
                return je.TryGetInt32(out int i) ? i : Convert.ToInt32(je.GetDouble());
            if (targetType == typeof(float) || targetType == typeof(float?))
                return (float)je.GetDouble();
            if (targetType == typeof(double) || targetType == typeof(double?))
                return je.GetDouble();
            if (targetType == typeof(long) || targetType == typeof(long?))
                return je.TryGetInt64(out long l) ? l : (long)je.GetDouble();
            if (targetType.IsEnum)
            {
                if (je.ValueKind == JsonValueKind.String)
                    return Enum.Parse(targetType, je.GetString()!, ignoreCase: true);
                return Enum.ToObject(targetType, je.GetInt32());
            }
            if (targetType == typeof(Vector2))
            {
                var d = JsonSerializer.Deserialize<Vector2Data>(je.GetRawText());
                return d?.ToVector2();
            }
            if (targetType == typeof(Vector3))
            {
                var d = JsonSerializer.Deserialize<Vector3Data>(je.GetRawText());
                return d?.ToVector3();
            }
            if (targetType == typeof(Vector4))
            {
                var d = JsonSerializer.Deserialize<Vector4Data>(je.GetRawText());
                return d?.ToVector4();
            }

            return JsonSerializer.Deserialize(je.GetRawText(), targetType);
        }

        /// <summary>
        /// Union of explicit <see cref="GameGraph.SceneFolders"/> and every non-empty
        /// <see cref="GraphNode.FolderName"/> in the hierarchy.
        /// </summary>
        private static List<string>? CollectSceneFolders(GameGraph graph)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (graph.SceneFolders != null)
            {
                foreach (var f in graph.SceneFolders)
                {
                    string key = NormalizeFolderKey(f);
                    if (!string.IsNullOrEmpty(key))
                        set.Add(key);
                }
            }

            void Walk(GraphNode n)
            {
                if (n is SceneFolderNode) return;
                string key = NormalizeFolderKey(n.FolderName);
                if (!string.IsNullOrEmpty(key))
                    set.Add(key);
                foreach (var c in n.Children.OfType<GraphNode>())
                    Walk(c);
            }

            foreach (var root in graph.Roots)
                Walk(root);

            if (set.Count == 0) return null;
            return set.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static void MergeFolderNamesFromNodes(GameGraph graph, List<NodeData> roots)
        {
            var set = new HashSet<string>(graph.SceneFolders ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            void Walk(NodeData n)
            {
                string key = NormalizeFolderKey(n.FolderName);
                if (!string.IsNullOrEmpty(key))
                    set.Add(key);
                if (n.Children != null)
                {
                    foreach (var c in n.Children)
                        Walk(c);
                }
            }
            foreach (var r in roots)
                Walk(r);
            graph.SceneFolders = set.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static string NormalizeFolderKey(string? folder)
            => string.IsNullOrWhiteSpace(folder) ? "" : folder.Trim();

        private static Dictionary<string, string>? CollectSceneFolderParents(GameGraph graph)
        {
            if (graph.SceneFolderParents == null || graph.SceneFolderParents.Count == 0)
                return null;

            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (graph.SceneFolders != null)
            {
                foreach (var f in graph.SceneFolders)
                {
                    string key = NormalizeFolderKey(f);
                    if (!string.IsNullOrEmpty(key))
                        folders.Add(key);
                }
            }

            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in graph.SceneFolderParents)
            {
                string child = NormalizeFolderKey(kv.Key);
                string parent = NormalizeFolderKey(kv.Value);
                if (string.IsNullOrEmpty(child) || string.IsNullOrEmpty(parent))
                    continue;
                if (string.Equals(child, parent, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (folders.Count > 0 && (!folders.Contains(child) || !folders.Contains(parent)))
                    continue;
                result[child] = parent;
            }

            return result.Count > 0 ? result : null;
        }

        private static void ApplySceneFolderParents(GameGraph graph, Dictionary<string, string>? parents)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (parents != null)
            {
                foreach (var kv in parents)
                {
                    string child = NormalizeFolderKey(kv.Key);
                    string parent = NormalizeFolderKey(kv.Value);
                    if (string.IsNullOrEmpty(child) || string.IsNullOrEmpty(parent))
                        continue;
                    if (string.Equals(child, parent, StringComparison.OrdinalIgnoreCase))
                        continue;
                    map[child] = parent;
                }
            }
            graph.SceneFolderParents = map;
            graph.InvalidateLayerEffectiveCache();
        }

        private static Dictionary<string, bool>? CollectSceneFolderBoolFlags(Dictionary<string, bool>? map)
        {
            if (map == null || map.Count == 0)
                return null;
            var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in map)
            {
                string key = NormalizeFolderKey(kv.Key);
                if (string.IsNullOrEmpty(key))
                    continue;
                // Persist only off flags (on is the default).
                if (!kv.Value)
                    result[key] = false;
            }
            return result.Count > 0 ? result : null;
        }

        private static void ApplySceneFolderBoolFlags(GameGraph graph, Dictionary<string, bool>? visible,
            Dictionary<string, bool>? physics, Dictionary<string, bool>? update)
        {
            graph.SceneFolderVisible = ApplyBoolFlagMap(visible);
            graph.SceneFolderPhysicsEnabled = ApplyBoolFlagMap(physics);
            graph.SceneFolderUpdateEnabled = ApplyBoolFlagMap(update);
            graph.InvalidateLayerEffectiveCache();
        }

        private static Dictionary<string, bool> ApplyBoolFlagMap(Dictionary<string, bool>? source)
        {
            var map = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            if (source == null)
                return map;
            foreach (var kv in source)
            {
                string key = NormalizeFolderKey(kv.Key);
                if (string.IsNullOrEmpty(key))
                    continue;
                if (!kv.Value)
                    map[key] = false;
            }
            return map;
        }

        public static string SaveSceneToString(GameGraph graph, CameraComponent? activeGameCamera = null, GraphNode? editorCameraNode = null, float editorCameraYaw = 0f, float editorCameraPitch = 0f, string? navigationPath = null)
        {
            var scene = new SceneData();
            scene.SceneName = graph.SceneName;
            scene.SceneImage = TexturePathForScene(graph.SceneImage);
            scene.SceneScenario = graph.SceneScenario;
            scene.NavigationPath = navigationPath ?? graph.NavigationPath;
            scene.SourceScenePath = graph.SourceScenePath;
            scene.SceneHud = graph.SceneHud;
            scene.ConversationUI = graph.ConversationUI;
            scene.StartEvent = graph.StartEvent;
            scene.GuiTheme = graph.GuiTheme.ToString();
            scene.GuiFontPath = graph.GuiFontPath;
            scene.CollapsedFolders = graph.CollapsedFolders != null && graph.CollapsedFolders.Count > 0
                ? new List<string>(graph.CollapsedFolders)
                : null;
            scene.SceneFolders = CollectSceneFolders(graph);
            scene.SceneFolderParents = CollectSceneFolderParents(graph);
            scene.SceneFolderVisible = CollectSceneFolderBoolFlags(graph.SceneFolderVisible);
            scene.SceneFolderPhysicsEnabled = CollectSceneFolderBoolFlags(graph.SceneFolderPhysicsEnabled);
            scene.SceneFolderUpdateEnabled = CollectSceneFolderBoolFlags(graph.SceneFolderUpdateEnabled);

            // Save render settings
            scene.RenderSettings = new RenderSettingsData
            {
                EnableVirtualShadowMaps = false,
                VsmPointLightsOnly = GameRenderer.VsmPointLightsOnly,
                VsmDebugVisualize = GameRenderer.VsmDebugVisualize,
                VsmDebugShowAtlasDepth = GameRenderer.VsmDebugShowAtlasDepth,
                VsmDebugShowReceiverDepth = GameRenderer.VsmDebugShowReceiverDepth,
                EnableShadowMapCache = GameRenderer.EnableShadowMapCache,
                PhysicalAtlasRes = VsmSettings.PhysicalAtlasRes,
                EnableAutoAtlas = VsmSettings.EnableAutoAtlas,
                VirtualResDirectional = VsmSettings.VirtualResDirectional,
                VirtualResSpot = VsmSettings.VirtualResSpot,
                VirtualResPointFace = VsmSettings.VirtualResPointFace,
                HalfResShading = GameRenderer.HalfResShading,
                HalfResResolve = GameRenderer.HalfResResolve,
                ResolveTileSkip = GameRenderer.ResolveTileSkip,
                SceneMsaaQuality = (int)GameRenderer.SceneMsaaQuality,
                OverlayMsaaQuality = (int)GameRenderer.OverlayMsaaQuality,
                EditorGuiMsaaQuality = (int)GameRenderer.EditorGuiMsaaQuality,
                GameGuiMsaaQuality = (int)GameRenderer.GameGuiMsaaQuality,
                EnableCinematicSSR = GameRenderer.EnableCinematicSSR,
                EnableGtao = GameRenderer.EnableGtao,
                GtaoRadius = GameRenderer.GtaoRadius,
                GtaoIntensity = GameRenderer.GtaoIntensity,
                GtaoQuality = GameRenderer.GtaoQuality,
                GpuDrivenInstances = GameRenderer.GpuDrivenInstances,
                EnableEditorGpuCull = GameRenderer.EnableEditorGpuCull,
                InstanceCullMode = (int)GameRenderer.CullMode,
                EnableGpuBvhCull = GameRenderer.CullMode == GameRenderer.InstanceCullMode.GpuBvhCull,
                EnableOcclusionCulling = GameRenderer.EnableOcclusionCulling,
                MeshletsEnabled = GameRenderer.MeshletsEnabled,
                MeshletFlux = GameRenderer.MeshletFlux,
                MeshletTriangleThreshold = GameRenderer.MeshletTriangleThreshold,
                MeshletErrorPixels = GameRenderer.MeshletErrorPixels,
                MeshletCollapsePercent = GameRenderer.MeshletCollapsePercent,
                FluxLodQuality = (int)GameRenderer.LodQuality,
                MeshLodEnabled = GameRenderer.MeshLodEnabled,
                OdoEnabled = GameRenderer.OdoEnabled,
                OdoTargetErrorPixels = GameRenderer.OdoTargetErrorPixels,
                OdoRefineHysteresisPixels = GameRenderer.OdoRefineHysteresisPixels,
                DisableCommandCache = GameRenderer.DisableCommandCache,
                EnableVolumetricFog = GameRenderer.EnableVolumetricFog,
                VolumetricShadowContrast = GameRenderer.VolumetricShadowContrast,
                VolumetricShadowSoftness = GameRenderer.VolumetricShadowSoftness,
                VolumetricShadowFloor = GameRenderer.VolumetricShadowFloor,
                VolumetricScatteringScale = GameRenderer.VolumetricScatteringScale,
                EnableVolumetricTemporal = GameRenderer.EnableVolumetricTemporal,
                VolumetricTemporalBlend = GameRenderer.VolumetricTemporalBlend,
                EnableEmissiveBloom = GameRenderer.EnableEmissiveBloom,
                EmissiveBloomIntensity = GameRenderer.EmissiveBloomIntensity,
                EmissiveBloomBlurRadius = GameRenderer.EmissiveBloomBlurRadius,
                EmissiveBloomBlurPasses = GameRenderer.EmissiveBloomBlurPasses,
                EmissiveBloomBoost = GameRenderer.EmissiveBloomBoost,
                EmissiveBloomThreshold = GameRenderer.EmissiveBloomThreshold,
                UpscaleMethod = GameRenderer.CurrentMethod.ToString(),
                RenderScale = GameRenderer.Current?.RenderScale ?? 1.0f,
                EnvironmentType = GameRenderer.ActiveEnvironmentType.ToString(),
                EnableIBL = GameRenderer.EnableIBL,
                HdrPath = string.IsNullOrWhiteSpace(GameRenderer.EnvironmentHdrPath)
                    ? null
                    : GameRenderer.EnvironmentHdrPath,
                HdrBrightness = GameRenderer.EnvironmentHdrBrightness,
                EnvironmentColor = new Vector3Data(GameRenderer.EnvironmentColor),
                PbrSkyTimeOfDayHours = PbrSkySettings.TimeOfDayHours,
                PbrSkyDayOfYear = PbrSkySettings.DayOfYear,
                PbrSkyLatitudeDeg = PbrSkySettings.LatitudeDeg,
                PbrSkyLongitudeDeg = PbrSkySettings.LongitudeDeg,
                PbrSkyPlayRate = PbrSkySettings.PlayRate,
                PbrSkyStarSeed = PbrSkySettings.StarSeed,
                CloudsEnabled = CloudSettings.Enabled,
                CloudCenter = new Vector3Data(CloudSettings.Center),
                CloudHalfExtents = new Vector3Data(CloudSettings.HalfExtents),
                CloudCoverage = CloudSettings.Coverage,
                CloudDensityScale = CloudSettings.DensityScale,
                CloudAbsorption = CloudSettings.Absorption,
                CloudScattering = CloudSettings.Scattering,
                CloudPhaseG = CloudSettings.PhaseG,
                CloudSeed = CloudSettings.Seed,
                CloudWindOffset = new Vector3Data(CloudSettings.WindOffset),
                CloudAnimSpeed = CloudSettings.AnimSpeed,
                CloudMaxSteps = CloudSettings.MaxSteps,
                CloudQuality = CloudSettings.Quality,
                CloudShadowStrength = CloudSettings.ShadowStrength,
                CloudGodRayIntensity = CloudSettings.GodRayIntensity,
                EnableEpipolarShafts = CloudSettings.EnableEpipolarShafts,
                EpipolarShaftIntensity = CloudSettings.EpipolarShaftIntensity,
                ShaftCookieContrast = CloudSettings.ShaftCookieContrast,
                ShaftContrast = CloudSettings.ShaftContrast,
                RainEnabled = RainWeatherSettings.Enabled,
                RainIntensity = RainWeatherSettings.Intensity,
                RainWind = new Vector3Data(RainWeatherSettings.Wind),
                RainPuddleAmount = RainWeatherSettings.PuddleAmount,
                RainPuddleRadius = RainWeatherSettings.PuddleRadius,
                RainPuddleFadeSeconds = RainWeatherSettings.PuddleFadeSeconds,
                RainIndoorOcclusion = RainWeatherSettings.IndoorOcclusion,
                RainSplashes = RainWeatherSettings.Splashes,
                RainLensFlecks = RainWeatherSettings.LensFlecks,
                RainVolumeHaze = RainWeatherSettings.VolumeHaze,
                RainVolumeStrength = RainWeatherSettings.VolumeStrength,
                RainLensStrength = RainWeatherSettings.LensStrength,
                RainBoxHeight = RainWeatherSettings.RainBoxHeight,
                RainFallSpeedBase = RainWeatherSettings.FallSpeedBase,
                RainFallSpeedBoost = RainWeatherSettings.FallSpeedBoost,
                RainStreakDensity = RainWeatherSettings.StreakDensity,
                RainSplashRate = RainWeatherSettings.SplashRate,
                RainWetnessGain = RainWeatherSettings.WetnessGain,
                RainWetnessLoss = RainWeatherSettings.WetnessLoss,
                RtSetup = (int)RtSettings.Setup,
                RtReflectionQuality = (int)RtSettings.ReflectionQuality,
                RtBounceCount = RtSettings.BounceCount,
                RtMaxRayDistance = RtSettings.MaxRayDistance,
                RtShadowRayBias = RtSettings.ShadowRayBias,
                RtEnableReflections = RtSettings.EnableReflections,
                RtEnableBillboardReflections = RtSettings.EnableBillboardReflections,
                RtEnableSkyboxReflections = RtSettings.EnableSkyboxReflections,
                RtEnableShadows = RtSettings.EnableShadows,
                RtEnableFillLights = RtSettings.EnableFillLights,
                RtRoughnessScale = RtSettings.RoughnessScale,
                RtRoughnessBias = RtSettings.RoughnessBias,
                RtMetallicScale = RtSettings.MetallicScale,
                RtMetallicBias = RtSettings.MetallicBias,
                RtReflectionSoftness = RtSettings.ReflectionSoftness,
                RtReflectionMetallicMin = RtSettings.ReflectionMetallicMin,
                RtEnableDielectricReflections = RtSettings.EnableDielectricReflections,
                RtIndirectScale = RtSettings.IndirectScale,
                RtEnvIntensity = RtSettings.EnvIntensity,
                RtEnableDenoise = RtSettings.EnableDenoise,
                RtDenoisePasses = RtSettings.DenoisePasses,
                RtEnableFireflyClamp = RtSettings.EnableFireflyClamp,
                RtFireflyThreshold = RtSettings.FireflyThreshold,
                RtFireflyMix = RtSettings.FireflyMix,
                RtSpatialStrength = RtSettings.SpatialStrength,
                RtDepthSensitivity = RtSettings.DepthSensitivity,
                RtNormalSensitivity = RtSettings.NormalSensitivity,
                RtLumaSensitivity = RtSettings.LumaSensitivity,
                RtEnableTemporal = RtSettings.EnableTemporal,
                RtEnableRtAntiAliasing = RtSettings.EnableRtAntiAliasing,
                RtEnableDistanceRtAa = RtSettings.EnableDistanceRtAa,
                RtEnableRtWater = RtSettings.EnableRtWater,
                RtEnableRtWaterHybridSsr = RtSettings.EnableRtWaterHybridSsr,
                RtTraceResolutionScale = RtSettings.TraceResolutionScale,
                RtEnableRtWaterHalfRes = RtSettings.TraceResolutionScale <= 0.55f,
                RtTemporalHistory = RtSettings.TemporalHistory,
                RtEnableHalfResTracing = RtSettings.TraceResolutionScale <= 0.55f,
                RtTlasCullDistance = RtSettings.TlasCullDistance,
                RtEnableTlasFrustumCull = RtSettings.EnableTlasFrustumCull,
                RtEnableSer = RtSettings.EnableSer
            };

            EnsureStandardPostProcesses(GameRenderer.PostProcesses);
            scene.PostProcesses = SerializePostProcesses(GameRenderer.PostProcesses);

            // Legacy flag: keep in sync with the Cinematic SSR list entry when present.
            if (scene.PostProcesses != null)
            {
                foreach (var pp in scene.PostProcesses)
                {
                    if (pp.TypeName.EndsWith(".CinematicSSR", StringComparison.Ordinal) ||
                        pp.TypeName.Equals("CinematicSSR", StringComparison.Ordinal))
                    {
                        scene.RenderSettings.EnableCinematicSSR = pp.Enabled;
                        break;
                    }
                }
            }
            
            // Save active camera reference
            if (activeGameCamera != null)
            {
                scene.ActiveGameCameraNodeName = activeGameCamera.Owner?.Name;
            }

            // Save editor camera transform and lens settings (editor camera is excluded from Roots)
            scene.EditorCameraOverload = CurrentEditorCameraOverload;
            if (editorCameraNode != null)
            {
                scene.EditorCameraPosition = new Vector3Data(editorCameraNode.LocalPosition);
                scene.EditorCameraYaw = editorCameraYaw;
                scene.EditorCameraPitch = editorCameraPitch;

                var editorCam = editorCameraNode.GetComponent<CameraComponent>();
                if (editorCam != null)
                {
                    scene.EditorCameraSettings = SerializeCameraSettings(editorCam);
                    // A camera overload may force FOV / far plane; save the camera's own values instead.
                    if (EditorCameraFovBeforeOverload.HasValue)
                        scene.EditorCameraSettings.FieldOfView = EditorCameraFovBeforeOverload.Value;
                    if (EditorCameraFarBeforeOverload.HasValue)
                        scene.EditorCameraSettings.FarPlane = EditorCameraFarBeforeOverload.Value;
                }
            }

            foreach (var root in graph.Roots)
            {
                // Skip editor camera, gizmos, and editor-only folder proxies
                if (root is SceneFolderNode || root.IsEditorTransient)
                    continue;
                if (root.Name == "Editor Camera" || root.Name == "Translation Gizmo" || root.Name == "Rotation Gizmo"
                    || root.Name == "Omni Gizmo" || root.Name == "Scale Gizmo"
                    || root.Name == "NavMesh_Debug")
                    continue;

                scene.Roots.Add(SerializeNode(root));
            }

            var options = new JsonSerializerOptions { WriteIndented = true };
            return JsonSerializer.Serialize(scene, options);
        }

        public static void SaveScene(GameGraph graph, string filePath, CameraComponent? activeGameCamera = null, GraphNode? editorCameraNode = null, float editorCameraYaw = 0f, float editorCameraPitch = 0f, NavMeshSettings? navigationSettings = null)
        {
            try
            {
                graph.SourceScenePath = ResourceManager.NormalizePath(filePath);
                string absolutePath = ResourceManager.ResolveWritablePath(filePath);
                string navRelativePath = ResourceManager.GetNavigationRelativePath(absolutePath);
                string navPhysicalPath = ResourceManager.GetNavigationPhysicalPath(absolutePath);
                string? navigationPathToStore = null;

                if (graph.NavMesh != null && graph.NavMesh.Vertices.Count > 0)
                {
                    NavigationSerializer.SaveToFile(
                        navPhysicalPath,
                        graph,
                        navigationSettings);
                    navigationPathToStore = navRelativePath;
                }
                else if (File.Exists(navPhysicalPath))
                {
                    File.Delete(navPhysicalPath);
                }

                graph.NavigationPath = navigationPathToStore;

                string json = SaveSceneToString(
                    graph,
                    activeGameCamera,
                    editorCameraNode,
                    editorCameraYaw,
                    editorCameraPitch,
                    navigationPathToStore);
                string? dir = Path.GetDirectoryName(absolutePath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(absolutePath, json);
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneSerializer] Saved scene successfully to: {absolutePath}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SceneSerializer] Error saving scene: {ex.Message}");
                throw;
            }
        }

        public static LoadSceneResult? LoadScene(GameGraph graph, string filePath, IGameRenderer? renderer = null, SceneLoadOptions? options = null)
        {
            return ResourceManager.LoadScene(graph, filePath, renderer, options);
        }

        /// <summary>
        /// Deep-clone a node subtree via the same <see cref="NodeData"/> path as scene load.
        /// Assigns fresh stable IDs so the clone can live beside the original.
        /// </summary>
        public static GraphNode? CloneNode(GraphNode source, bool assignNewStableIds = true)
        {
            if (source == null)
                return null;

            try
            {
                var data = SerializeNode(source);
                string json = JsonSerializer.Serialize(data);
                return LoadNodeFromJson(json, assignNewStableIds);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SceneSerializer] CloneNode failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Save a single scene node (and its subtree) using the same <see cref="NodeData"/> format as scene roots.
        /// </summary>
        public static void SaveNodeToFile(GraphNode node, string filePath)
        {
            if (node == null)
                throw new ArgumentNullException(nameof(node));
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("Path required.", nameof(filePath));

            try
            {
                var data = SerializeNode(node);
                var options = new JsonSerializerOptions { WriteIndented = true };
                string? dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(filePath, JsonSerializer.Serialize(data, options));
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneSerializer] Saved node '{node.Name}' to: {filePath}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SceneSerializer] Error saving node: {ex.Message}");
                throw;
            }
        }

        /// <summary>
        /// Load a <c>.node</c> file into a new graph subtree (same deserialize path as scene roots).
        /// When <paramref name="assignNewStableIds"/> is true (default), every node gets a fresh
        /// <see cref="GameObject.StableId"/> so multiple instances can coexist in one scene.
        /// </summary>
        public static GraphNode? LoadNodeFromFile(string filePath, bool assignNewStableIds = true)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return null;

            try
            {
                string? json = File.Exists(filePath)
                    ? File.ReadAllText(filePath)
                    : ResourceManager.LoadVFileText(filePath);
                if (string.IsNullOrEmpty(json))
                {
                    Console.WriteLine($"[SceneSerializer] Node file empty or missing: {filePath}");
                    return null;
                }

                return LoadNodeFromJson(json, assignNewStableIds);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SceneSerializer] Error loading node '{filePath}': {ex.Message}");
                return null;
            }
        }

        /// <summary>Deserialize a node JSON blob (contents of a <c>.node</c> file).</summary>
        public static GraphNode? LoadNodeFromJson(string json, bool assignNewStableIds = true)
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;

            try
            {
                _deferredReferences.Clear();
                var data = JsonSerializer.Deserialize<NodeData>(json);
                if (data == null)
                    return null;

                var node = DeserializeNode(data);

                // Resolve internal ref_node / ref_comp / ref_ix links within this subtree.
                var tempGraph = new GameGraph();
                tempGraph.AddRoot(node);
                ResolveDeferredReferences(tempGraph);
                FinalizeModifiersAfterLoad(tempGraph);
                tempGraph.RemoveRoot(node);

                if (assignNewStableIds)
                    AssignNewStableIdsRecursive(node);

                return node;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SceneSerializer] Error deserializing node JSON: {ex.Message}");
                _deferredReferences.Clear();
                return null;
            }
        }

        /// <summary>Deep-clone a node subtree through the scene JSON path (new stable ids).</summary>
        public static GraphNode? CloneNode(GraphNode node)
        {
            if (node == null)
                return null;
            try
            {
                var data = SerializeNode(node);
                string json = JsonSerializer.Serialize(data);
                return LoadNodeFromJson(json, assignNewStableIds: true);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SceneSerializer] CloneNode failed: {ex.Message}");
                return null;
            }
        }

        public static string NodeToJson(GraphNode node)
        {
            var data = SerializeNode(node);
            return JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
        }

        private static void AssignNewStableIdsRecursive(GraphNode node)
        {
            node.StableId = GameObject.CreateStableId();
            foreach (var child in node.Children.OfType<GraphNode>())
                AssignNewStableIdsRecursive(child);
        }

        [ThreadStatic] private static SceneLoadOptions? _activeLoadOptions;
        [ThreadStatic] private static int _loadNodeTotal;
        [ThreadStatic] private static int _loadNodeDone;

        private static bool IsSceneFile(string? path)
        {
            return !string.IsNullOrEmpty(path)
                && path.EndsWith(".scene", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Nav sidecar for this load. A .npsave path is not a scene file, so it must not be
        /// turned into slot.navigation. Prefer the path stored on the save, then the scene
        /// this graph was opened from, then a SceneName match on disk.
        /// </summary>
        private static string? ResolveNavigationPathForLoad(string filePath, SceneData scene, GameGraph graph)
        {
            if (IsSceneFile(filePath))
                graph.SourceScenePath = ResourceManager.NormalizePath(filePath);
            else if (!string.IsNullOrEmpty(scene.SourceScenePath))
                graph.SourceScenePath = ResourceManager.NormalizePath(scene.SourceScenePath);

            if (!string.IsNullOrEmpty(scene.NavigationPath))
                return scene.NavigationPath;

            string? sceneFile = null;
            if (IsSceneFile(filePath))
                sceneFile = filePath;
            else if (!string.IsNullOrEmpty(scene.SourceScenePath))
                sceneFile = scene.SourceScenePath;
            else if (!string.IsNullOrEmpty(graph.SourceScenePath))
                sceneFile = graph.SourceScenePath;
            else if (!string.IsNullOrEmpty(scene.SceneName))
                sceneFile = ResourceManager.FindSceneFileByDisplayName(scene.SceneName);

            if (!string.IsNullOrEmpty(sceneFile))
            {
                if (string.IsNullOrEmpty(graph.SourceScenePath))
                    graph.SourceScenePath = ResourceManager.NormalizePath(sceneFile);
                return ResourceManager.GetNavigationRelativePath(sceneFile);
            }

            return IsSceneFile(filePath) ? null : graph.NavigationPath;
        }

        public static LoadSceneResult? LoadSceneFromJson(GameGraph graph, string json, IGameRenderer? renderer = null, string filePath = "", SceneLoadOptions? options = null)
        {
            try
            {
                ReportProgress(options, 0.08f, "Parsing scene...");
                _deferredReferences.Clear();
                _currentSceneDirectory = string.IsNullOrEmpty(filePath) ? null : Path.GetDirectoryName(filePath);

                var scene = JsonSerializer.Deserialize<SceneData>(json);
                if (scene == null) return null;

                int serializedNodeCount = 0;
                foreach (var rootData in scene.Roots)
                    serializedNodeCount += CountSerializedNodes(rootData);
                _activeLoadOptions = options;
                _loadNodeTotal = Math.Max(1, serializedNodeCount);
                _loadNodeDone = 0;
                ReportProgress(options, 0.12f, "Preparing renderer...");

                GraphNode? editorCamera = null;
                OnMain(options, () =>
                {
                graph.SceneName = scene.SceneName;
                if (!string.IsNullOrWhiteSpace(scene.SceneImage))
                {
                    try { graph.SceneImage = ResourceManager.LoadTexture(scene.SceneImage); }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[SceneSerializer] SceneImage '{scene.SceneImage}' failed: {ex.Message}");
                        graph.SceneImage = null;
                    }
                }
                else
                {
                    graph.SceneImage = null;
                }
                graph.SceneScenario = scene.SceneScenario;
                graph.SceneHud = scene.SceneHud;
                graph.ConversationUI = scene.ConversationUI;
                graph.StartEvent = scene.StartEvent;
                graph.GuiFontPath = scene.GuiFontPath;
                graph.CollapsedFolders = scene.CollapsedFolders != null
                    ? new List<string>(scene.CollapsedFolders)
                    : new List<string>();
                graph.SceneFolders?.Clear();
                graph.SceneFolderParents?.Clear();
                graph.SceneFolderVisible?.Clear();
                graph.SceneFolderPhysicsEnabled?.Clear();
                graph.SceneFolderUpdateEnabled?.Clear();
                graph.SceneFolders = new List<string>();
                // Layers are per scene and only exist when this scene's nodes use them.
                // A copied SceneFolders list with no members must not appear in every scene.
                MergeFolderNamesFromNodes(graph, scene.Roots);
                ApplySceneFolderParents(graph, scene.SceneFolderParents);
                ApplySceneFolderBoolFlags(graph, scene.SceneFolderVisible,
                    scene.SceneFolderPhysicsEnabled, scene.SceneFolderUpdateEnabled);
                if (!string.IsNullOrWhiteSpace(scene.GuiTheme)
                    && System.Enum.TryParse(scene.GuiTheme, ignoreCase: true, out Vivid3D.UI.ThemeKind guiTheme))
                {
                    graph.GuiTheme = guiTheme;
                }

                // Apply render settings (live editor/game load only — never for GraphOnly audits).
                // Play restore keeps the same scene settings — re-applying InvalidateAllCaches
                // mid-StopPlay was another hang / DeviceLost source.
                if (options?.GraphOnly != true
                    && options?.PreserveGpuResources != true
                    && scene.RenderSettings != null)
                {
                    // Atlas VSM is forced off at runtime; restore the preference only so it round-trips.
                    // VSM permanently disabled — ignore scene flag (always store/load as off).
                    GameRenderer.EnableVirtualShadowMapsPref = false;
                    GameRenderer.VsmPointLightsOnly = scene.RenderSettings.VsmPointLightsOnly;
                    GameRenderer.VsmDebugVisualize = scene.RenderSettings.VsmDebugVisualize;
                    GameRenderer.VsmDebugShowAtlasDepth = scene.RenderSettings.VsmDebugShowAtlasDepth;
                    GameRenderer.VsmDebugShowReceiverDepth = scene.RenderSettings.VsmDebugShowReceiverDepth;
                    GameRenderer.EnableShadowMapCache = scene.RenderSettings.EnableShadowMapCache;
                    VsmSettings.PhysicalAtlasRes = scene.RenderSettings.PhysicalAtlasRes;
                    VsmSettings.EnableAutoAtlas = scene.RenderSettings.EnableAutoAtlas;
                    VsmSettings.VirtualResDirectional = scene.RenderSettings.VirtualResDirectional;
                    VsmSettings.VirtualResSpot = scene.RenderSettings.VirtualResSpot;
                    VsmSettings.VirtualResPointFace = VsmSettings.SnapPointFaceVirtualRes(scene.RenderSettings.VirtualResPointFace);
                    GameRenderer.InvalidateAllCaches();

                    GameRenderer.HalfResShading = scene.RenderSettings.HalfResShading;
                    GameRenderer.HalfResResolve = scene.RenderSettings.HalfResResolve;
                    GameRenderer.ResolveTileSkip = scene.RenderSettings.ResolveTileSkip;
                    GameRenderer.SceneMsaaQuality = NormalizeMsaaQuality(scene.RenderSettings.SceneMsaaQuality);
                    GameRenderer.OverlayMsaaQuality = NormalizeMsaaQuality(scene.RenderSettings.OverlayMsaaQuality);
                    GameRenderer.EditorGuiMsaaQuality = NormalizeMsaaQuality(scene.RenderSettings.EditorGuiMsaaQuality);
                    GameRenderer.GameGuiMsaaQuality = NormalizeMsaaQuality(scene.RenderSettings.GameGuiMsaaQuality);
                    GameRenderer.EnableCinematicSSR = scene.RenderSettings.EnableCinematicSSR;
                    GameRenderer.EnableGtao = scene.RenderSettings.EnableGtao;
                    GameRenderer.GtaoRadius = Math.Clamp(scene.RenderSettings.GtaoRadius, 0.05f, 8.0f);
                    GameRenderer.GtaoIntensity = Math.Clamp(scene.RenderSettings.GtaoIntensity, 0.0f, 4.0f);
                    GameRenderer.GtaoQuality = Math.Clamp(scene.RenderSettings.GtaoQuality, 0, 2);
                    GameRenderer.GpuDrivenInstances = scene.RenderSettings.GpuDrivenInstances;
                    if (scene.RenderSettings.InstanceCullMode is int cullMode
                        && Enum.IsDefined(typeof(GameRenderer.InstanceCullMode), cullMode))
                        GameRenderer.CullMode = (GameRenderer.InstanceCullMode)cullMode;
                    else if (!scene.RenderSettings.EnableEditorGpuCull)
                        GameRenderer.CullMode = GameRenderer.InstanceCullMode.CpuNoCull;
                    else if (scene.RenderSettings.EnableGpuBvhCull == false)
                        GameRenderer.CullMode = GameRenderer.InstanceCullMode.InstanceCull;
                    else
                        GameRenderer.CullMode = GameRenderer.InstanceCullMode.GpuBvhCull;
                    if (scene.RenderSettings.EnableOcclusionCulling is bool occlusion)
                        GameRenderer.EnableOcclusionCulling = occlusion;
                    if (scene.RenderSettings.MeshletsEnabled is bool meshlets)
                        GameRenderer.MeshletsEnabled = meshlets;
                    if (scene.RenderSettings.FluxLodQuality is int lodQuality
                        && Enum.IsDefined(typeof(FluxLodQuality), lodQuality))
                    {
                        GameRenderer.LodQuality = (FluxLodQuality)lodQuality;
                    }
                    else
                    {
                        if (scene.RenderSettings.MeshletFlux is bool flux)
                            GameRenderer.MeshletFlux = flux;
                        else if (scene.RenderSettings.MeshletNanite is bool fluxLegacy)
                            GameRenderer.MeshletFlux = fluxLegacy;
                        if (scene.RenderSettings.MeshletTriangleThreshold is int meshletThreshold)
                            GameRenderer.MeshletTriangleThreshold = meshletThreshold;
                        if (scene.RenderSettings.MeshletErrorPixels is float meshletError)
                            GameRenderer.MeshletErrorPixels = Math.Clamp(meshletError, 0.25f, 64f);
                        if (scene.RenderSettings.MeshletCollapsePercent is float meshletCollapse)
                            GameRenderer.MeshletCollapsePercent = meshletCollapse;
                        GameRenderer.AdoptLodQualityFromValues();
                    }
                    GameRenderer.MeshLodEnabled = scene.RenderSettings.MeshLodEnabled;
                    GameRenderer.OdoEnabled = scene.RenderSettings.OdoEnabled;
                    GameRenderer.OdoTargetErrorPixels = scene.RenderSettings.OdoTargetErrorPixels;
                    GameRenderer.OdoRefineHysteresisPixels = scene.RenderSettings.OdoRefineHysteresisPixels;
                    GameRenderer.DisableCommandCache = scene.RenderSettings.DisableCommandCache;
                    GameRenderer.EnableVolumetricFog = scene.RenderSettings.EnableVolumetricFog;
                    GameRenderer.VolumetricShadowContrast = scene.RenderSettings.VolumetricShadowContrast > 0.1f
                        ? Math.Clamp(scene.RenderSettings.VolumetricShadowContrast, 0.5f, 4f) : 1.85f;
                    GameRenderer.VolumetricShadowSoftness = Math.Clamp(scene.RenderSettings.VolumetricShadowSoftness, 0f, 1f);
                    GameRenderer.VolumetricShadowFloor = Math.Clamp(scene.RenderSettings.VolumetricShadowFloor, 0f, 0.15f);
                    GameRenderer.VolumetricScatteringScale = scene.RenderSettings.VolumetricScatteringScale > 0.01f
                        ? Math.Clamp(scene.RenderSettings.VolumetricScatteringScale, 0.05f, 8f) : 1f;
                    GameRenderer.EnableVolumetricTemporal = scene.RenderSettings.EnableVolumetricTemporal;
                    GameRenderer.VolumetricTemporalBlend = scene.RenderSettings.VolumetricTemporalBlend > 0.01f
                        ? Math.Clamp(scene.RenderSettings.VolumetricTemporalBlend, 0.04f, 0.5f) : 0.07f;
                    GameRenderer.EnableEmissiveBloom = scene.RenderSettings.EnableEmissiveBloom;
                    GameRenderer.EmissiveBloomIntensity = scene.RenderSettings.EmissiveBloomIntensity;
                    GameRenderer.EmissiveBloomBlurRadius = scene.RenderSettings.EmissiveBloomBlurRadius;
                    GameRenderer.EmissiveBloomBlurPasses = scene.RenderSettings.EmissiveBloomBlurPasses;
                    GameRenderer.EmissiveBloomBoost = scene.RenderSettings.EmissiveBloomBoost;
                    GameRenderer.EmissiveBloomThreshold = scene.RenderSettings.EmissiveBloomThreshold;

                    if (Enum.TryParse<EnvironmentType>(scene.RenderSettings.EnvironmentType, out var envType))
                        GameRenderer.ActiveEnvironmentType = envType;
                    GameRenderer.EnableIBL = scene.RenderSettings.EnableIBL;
                    GameRenderer.EnvironmentHdrPath = scene.RenderSettings.HdrPath ?? "";
                    GameRenderer.EnvironmentHdrBrightness = scene.RenderSettings.HdrBrightness > 0.01f
                        ? scene.RenderSettings.HdrBrightness
                        : 1f;
                    if (scene.RenderSettings.EnvironmentColor != null)
                    {
                        GameRenderer.EnvironmentColor = new Vector3(
                            scene.RenderSettings.EnvironmentColor.X,
                            scene.RenderSettings.EnvironmentColor.Y,
                            scene.RenderSettings.EnvironmentColor.Z);
                    }
                    PbrSkySettings.TimeOfDayHours = scene.RenderSettings.PbrSkyTimeOfDayHours;
                    PbrSkySettings.DayOfYear = Math.Clamp(scene.RenderSettings.PbrSkyDayOfYear, 1, 366);
                    PbrSkySettings.LatitudeDeg = scene.RenderSettings.PbrSkyLatitudeDeg;
                    PbrSkySettings.LongitudeDeg = scene.RenderSettings.PbrSkyLongitudeDeg;
                    PbrSkySettings.PlayRate = scene.RenderSettings.PbrSkyPlayRate;
                    PbrSkySettings.StarSeed = scene.RenderSettings.PbrSkyStarSeed;
                    PbrSkySettings.ForceIblRebake = true;
                    PbrSkySettings.Tick(0f);

                    CloudSettings.Enabled = scene.RenderSettings.CloudsEnabled;
                    if (scene.RenderSettings.CloudCenter != null)
                        CloudSettings.Center = scene.RenderSettings.CloudCenter.ToVector3();
                    if (scene.RenderSettings.CloudHalfExtents != null)
                        CloudSettings.HalfExtents = scene.RenderSettings.CloudHalfExtents.ToVector3();
                    CloudSettings.Coverage = scene.RenderSettings.CloudCoverage;
                    CloudSettings.DensityScale = scene.RenderSettings.CloudDensityScale;
                    CloudSettings.Absorption = scene.RenderSettings.CloudAbsorption;
                    CloudSettings.Scattering = scene.RenderSettings.CloudScattering;
                    CloudSettings.PhaseG = scene.RenderSettings.CloudPhaseG;
                    CloudSettings.Seed = scene.RenderSettings.CloudSeed;
                    if (scene.RenderSettings.CloudWindOffset != null)
                        CloudSettings.WindOffset = scene.RenderSettings.CloudWindOffset.ToVector3();
                    CloudSettings.AnimSpeed = scene.RenderSettings.CloudAnimSpeed;
                    CloudSettings.MaxSteps = Math.Clamp(scene.RenderSettings.CloudMaxSteps, 24, 128);
                    CloudSettings.Quality = Math.Clamp(scene.RenderSettings.CloudQuality, 0, 2);
                    CloudSettings.ShadowStrength = Math.Clamp(scene.RenderSettings.CloudShadowStrength, 0f, 1f);
                    CloudSettings.GodRayIntensity = Math.Max(0f, scene.RenderSettings.CloudGodRayIntensity);
                    CloudSettings.EnableEpipolarShafts = scene.RenderSettings.EnableEpipolarShafts;
                    // Prefer new shaft fields; fall back to legacy god-ray intensity if shafts were never saved.
                    if (scene.RenderSettings.EpipolarShaftIntensity > 1e-6f
                        || scene.RenderSettings.ShaftContrast > 1e-6f
                        || scene.RenderSettings.ShaftCookieContrast > 1e-6f)
                    {
                        CloudSettings.EpipolarShaftIntensity = Math.Max(0f, scene.RenderSettings.EpipolarShaftIntensity);
                        CloudSettings.ShaftCookieContrast = Math.Clamp(scene.RenderSettings.ShaftCookieContrast, 1f, 5f);
                        CloudSettings.ShaftContrast = Math.Clamp(scene.RenderSettings.ShaftContrast, 0.25f, 4f);
                    }
                    else if (scene.RenderSettings.CloudGodRayIntensity > 1e-6f)
                    {
                        CloudSettings.EnableEpipolarShafts = true;
                        CloudSettings.EpipolarShaftIntensity = Math.Max(0f, scene.RenderSettings.CloudGodRayIntensity);
                    }
                    CloudSettings.MarkBakeDirty();

                    RainWeatherSettings.Enabled = scene.RenderSettings.RainEnabled;
                    RainWeatherSettings.Intensity = Math.Clamp(scene.RenderSettings.RainIntensity, 0f, 1f);
                    if (scene.RenderSettings.RainWind != null)
                        RainWeatherSettings.Wind = scene.RenderSettings.RainWind.ToVector3();
                    RainWeatherSettings.PuddleAmount = Math.Clamp(scene.RenderSettings.RainPuddleAmount, 0f, 1f);
                    RainWeatherSettings.PuddleRadius = Math.Clamp(scene.RenderSettings.RainPuddleRadius, 4f, 400f);
                    RainWeatherSettings.PuddleFadeSeconds = Math.Clamp(scene.RenderSettings.RainPuddleFadeSeconds, 0.15f, 8f);
                    RainWeatherSettings.IndoorOcclusion = scene.RenderSettings.RainIndoorOcclusion;
                    RainWeatherSettings.Splashes = scene.RenderSettings.RainSplashes;
                    RainWeatherSettings.LensFlecks = scene.RenderSettings.RainLensFlecks;
                    RainWeatherSettings.VolumeHaze = scene.RenderSettings.RainVolumeHaze;
                    RainWeatherSettings.VolumeStrength = Math.Clamp(scene.RenderSettings.RainVolumeStrength, 0f, 2f);
                    RainWeatherSettings.LensStrength = Math.Clamp(scene.RenderSettings.RainLensStrength, 0f, 2f);
                    RainWeatherSettings.RainBoxHeight = Math.Clamp(scene.RenderSettings.RainBoxHeight, 8f, 80f);
                    RainWeatherSettings.FallSpeedBase = Math.Clamp(scene.RenderSettings.RainFallSpeedBase, 1f, 20f);
                    RainWeatherSettings.FallSpeedBoost = Math.Clamp(scene.RenderSettings.RainFallSpeedBoost, 0f, 12f);
                    RainWeatherSettings.StreakDensity = Math.Clamp(scene.RenderSettings.RainStreakDensity, 0.05f, 2.5f);
                    RainWeatherSettings.SplashRate = Math.Clamp(scene.RenderSettings.RainSplashRate, 0f, 2.5f);
                    RainWeatherSettings.WetnessGain = Math.Clamp(scene.RenderSettings.RainWetnessGain, 0.01f, 2f);
                    RainWeatherSettings.WetnessLoss = Math.Clamp(scene.RenderSettings.RainWetnessLoss, 0.01f, 2f);
                    RainWeatherSystem.InvalidatePostProcessOrder();
                    RainWeatherSystem.SyncPostProcesses();

                    if (Enum.TryParse<GameRenderer.UpscaleMethod>(scene.RenderSettings.UpscaleMethod, out var upscaleMethod))
                    {
                        GameRenderer.CurrentMethod = upscaleMethod;
                    }

                    if (GameRenderer.Current != null)
                    {
                        GameRenderer.Current.RenderScale = scene.RenderSettings.RenderScale;
                    }

                    RtSettings.Setup = Enum.IsDefined(typeof(RaytracingSetup), scene.RenderSettings.RtSetup)
                        ? (RaytracingSetup)scene.RenderSettings.RtSetup
                        : RaytracingSetup.Custom;
                    RtSettings.ReflectionQuality = Enum.IsDefined(typeof(RtReflectionQuality), scene.RenderSettings.RtReflectionQuality)
                        ? (RtReflectionQuality)scene.RenderSettings.RtReflectionQuality
                        : RtReflectionQuality.Custom;
                    RtSettings.BounceCount = scene.RenderSettings.RtBounceCount;
                    RtSettings.MaxRayDistance = scene.RenderSettings.RtMaxRayDistance;
                    RtSettings.ShadowRayBias = scene.RenderSettings.RtShadowRayBias;
                    RtSettings.EnableReflections = scene.RenderSettings.RtEnableReflections;
                    RtSettings.EnableBillboardReflections = scene.RenderSettings.RtEnableBillboardReflections;
                    RtSettings.EnableShadows = scene.RenderSettings.RtEnableShadows;
                    RtSettings.EnableFillLights = scene.RenderSettings.RtEnableFillLights;
                    RtSettings.EnableSkyboxReflections = scene.RenderSettings.RtEnableSkyboxReflections;
                    RtSettings.RoughnessScale = scene.RenderSettings.RtRoughnessScale;
                    RtSettings.RoughnessBias = scene.RenderSettings.RtRoughnessBias;
                    RtSettings.MetallicScale = scene.RenderSettings.RtMetallicScale;
                    RtSettings.MetallicBias = scene.RenderSettings.RtMetallicBias;
                    RtSettings.ReflectionSoftness = scene.RenderSettings.RtReflectionSoftness;
                    RtSettings.ReflectionMetallicMin = scene.RenderSettings.RtReflectionMetallicMin;
                    RtSettings.EnableDielectricReflections = scene.RenderSettings.RtEnableDielectricReflections;
                    RtSettings.IndirectScale = scene.RenderSettings.RtIndirectScale;
                    RtSettings.EnvIntensity = scene.RenderSettings.RtEnvIntensity;
                    RtSettings.EnableDenoise = scene.RenderSettings.RtEnableDenoise;
                    RtSettings.DenoisePasses = scene.RenderSettings.RtDenoisePasses;
                    RtSettings.EnableFireflyClamp = scene.RenderSettings.RtEnableFireflyClamp;
                    RtSettings.FireflyThreshold = scene.RenderSettings.RtFireflyThreshold;
                    RtSettings.FireflyMix = scene.RenderSettings.RtFireflyMix;
                    RtSettings.SpatialStrength = scene.RenderSettings.RtSpatialStrength;
                    RtSettings.DepthSensitivity = scene.RenderSettings.RtDepthSensitivity;
                    RtSettings.NormalSensitivity = scene.RenderSettings.RtNormalSensitivity;
                    RtSettings.LumaSensitivity = scene.RenderSettings.RtLumaSensitivity;
                    RtSettings.EnableTemporal = scene.RenderSettings.RtEnableTemporal;
                    RtSettings.TemporalHistory = scene.RenderSettings.RtTemporalHistory;
                    RtSettings.EnableRtAntiAliasing = scene.RenderSettings.RtEnableRtAntiAliasing;
                    RtSettings.EnableDistanceRtAa = scene.RenderSettings.RtEnableDistanceRtAa;
                    RtSettings.EnableRtWater = scene.RenderSettings.RtEnableRtWater;
                    RtSettings.EnableRtWaterHybridSsr = scene.RenderSettings.RtEnableRtWaterHybridSsr;
                    float scale = scene.RenderSettings.RtTraceResolutionScale;
                    if (scale <= 0f || float.IsNaN(scale))
                        scale = 1f;
                    // Legacy Half-Res TraceRays → 0.5 when the new float was omitted (still default 1).
                    if (scene.RenderSettings.RtEnableHalfResTracing
                        && Math.Abs(scale - 1f) < 0.0001f)
                        scale = 0.5f;
                    RtSettings.TraceResolutionScale = scale;
                    RtSettings.TlasCullDistance = scene.RenderSettings.RtTlasCullDistance;
                    RtSettings.EnableTlasFrustumCull = scene.RenderSettings.RtEnableTlasFrustumCull;
                    RtSettings.EnableSer = scene.RenderSettings.RtEnableSer;
                    // Old Default+LookingGlass factory left EnvIntensity 0 and dielectrics off —
                    // Full RT looked flat (no IBL, no glossy bounce). Promote that combo only.
                    if (RtSettings.Setup == RaytracingSetup.Default
                        && RtSettings.EnvIntensity <= 0f
                        && !RtSettings.EnableDielectricReflections)
                    {
                        RtSettings.EnvIntensity = 0.4f;
                        RtSettings.ApplyReflectionQuality(RtReflectionQuality.ClearCoat);
                    }
                    RtSettings.Clamp();

                    // Do NOT invoke OnSceneRenderSettingsApplied here. That restarts IBL HDR
                    // bake on the GPU while the rest of the scene is still loading meshes/
                    // textures and will Bake shortly — concurrent submits → ErrorDeviceLost.
                    // Notify after Bake (below) once the graph is built.
                }

                if (options?.GraphOnly != true && options?.PreserveGpuResources != true)
                    ApplyPostProcesses(scene.PostProcesses, (renderer as GameRenderer)?.InstancePostProcesses ?? GameRenderer.PostProcesses, scene.RenderSettings?.EnableCinematicSSR);

                graph.NavMesh = null;
                graph.Influences.Clear();
                graph.SetDebugNavPath(null);

                ParticleFXNode.UnbindAllInGraph(graph);

                // Keep the editor camera when loading a new scene (live graph only)
                editorCamera = options?.GraphOnly == true
                    ? null
                    : graph.Roots.FirstOrDefault(r => r.Name == "Editor Camera");

                // Roots.Clear() alone leaves Graph pointers on discarded nodes. Mid-play OpenScene
                // then restores a host camera from the previous scene that still looks "alive".
                foreach (var root in graph.Roots.ToList())
                {
                    if (ReferenceEquals(root, editorCamera))
                        continue;
                    root.SetGraphInternal(null);
                }

                graph.Roots.Clear();
                graph.InvalidateBVH();
                graph.InvalidatePickStructure();

                if (options?.PreserveGpuResources == true)
                {
                    // Soft: drop TLAS + hold TraceRays. Keep BLAS/textures/atlases for the same scene.
                    try { VulkanRTManager.Current?.SoftResetForPlayRestore(); }
                    catch (Exception ex)
                    {
                        global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneSerializer] SoftResetForPlayRestore: {ex.Message}");
                    }
                }
                else if (options?.GraphOnly != true)
                {
                    GameRenderer.ReleaseSceneGpuResources();
                    ResourceManager.ClearModelCache();
                    ResourceManager.PurgeSceneTextureCache();
                    RuntimeGc.CollectAtTransition();
                }

                if (editorCamera != null)
                {
                    editorCamera.FolderName = "";
                    graph.AddRoot(editorCamera);
                }
                });

                var loadedRoots = new List<GraphNode>(scene.Roots.Count);
                ReportProgress(options, 0.18f, "Preloading meshes...");
                PrewarmUniqueModels(scene.Roots, options);

                ReportProgress(options, 0.28f, "Loading resources...");
                foreach (var nodeData in scene.Roots)
                    loadedRoots.Add(DeserializeNode(nodeData));

                LoadSceneResult? result = null;
                OnMain(options, () =>
                {
                    ReportProgress(options, 0.84f, "Building scene...");
                    foreach (var rootNode in loadedRoots)
                        graph.AddRoot(rootNode);

                if (editorCamera != null && scene.EditorCameraSettings != null)
                {
                    var editorCam = editorCamera.GetComponent<CameraComponent>();
                    if (editorCam != null)
                        ApplyCameraSettings(editorCam, scene.EditorCameraSettings);
                }

                // Resolve any references once all nodes exist in the graph
                ResolveDeferredReferences(graph);
                FinalizeModifiersAfterLoad(graph);

                graph.UpdateAnimationMatrices();
                graph.IsDirty = true;
                graph.StructureDirty = true;

                // Rebake renderer to compile pipelines (skipped for GraphOnly audits).
                // Play restore: InvalidateCache only here — OnEditorPlayStopped Bakes once
                // (avoids double Bake + WaitForTexturesECS stall on Shift+Esc).
                if (options?.GraphOnly != true)
                {
                    renderer?.InvalidateCache();
                    if (options?.PreserveGpuResources != true)
                    {
                        renderer?.Bake(graph);
                        if (renderer?.World != null)
                            VulkanRTManager.Current?.WaitForTexturesECS(renderer.World);

                        // Drop CPU RGBA mirrors once GPU images exist — cuts Working Set before next load.
                        ResourceManager.ReleaseRetainedTextureCpuPixels();

                        // Do not compact the mesh atlas on load — WaitForGpuIdle + rebuild while
                        // NYBridge is uploading races AMD drivers (Depot→NYBridge TDR). Atlas already
                        // shrinks to MINIMAL on ReleaseSceneGpuResources; grow-on-demand covers the rest.

                        // Scene deserialize sets FxAssetPath (loads FX layers) but has no GPU particle
                        // system yet. After Bake, bind + preview-play so afterburners/etc. render.
                        BindParticleFxAfterSceneLoad(graph, renderer);

                        // Safe to restart IBL now that mesh/texture import for this load is done.
                        try { GameRenderer.OnSceneRenderSettingsApplied?.Invoke(); }
                        catch (Exception ex)
                        {
                            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneSerializer] OnSceneRenderSettingsApplied: {ex.Message}");
                        }
                    }
                }

                string? navigationPath = ResolveNavigationPathForLoad(filePath, scene, graph);
                if (!string.IsNullOrEmpty(navigationPath))
                {
                    if (!ResourceManager.LoadNavigation(graph, navigationPath))
                        global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneSerializer] Navigation not applied from: {navigationPath}");
                }
                else if (!IsSceneFile(filePath))
                {
                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[SceneSerializer] Save load has no navigation path (Q pathfinding needs the scene .navigation sidecar).");
                }

                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneSerializer] Loaded scene successfully from: {filePath}");
                try
                {
                    string hint = !string.IsNullOrEmpty(scene.SceneName)
                        ? scene.SceneName
                        : Path.GetFileName(filePath);
                    BenchGpuTiming.NotifySceneChanged(hint);
                }
                catch { }

                result = new LoadSceneResult
                {
                    SceneName = scene.SceneName,
                    SceneImagePath = scene.SceneImage,
                    SceneScenario = scene.SceneScenario,
                    ActiveGameCameraNodeName = scene.ActiveGameCameraNodeName,
                    EditorCameraYaw = scene.EditorCameraYaw,
                    EditorCameraPitch = scene.EditorCameraPitch,
                    EditorCameraOverload = scene.EditorCameraOverload
                };
                if (scene.EditorCameraPosition != null)
                {
                    result.EditorCameraPosition = scene.EditorCameraPosition.ToVector3();
                }
                ReportProgress(options, 1f, "Done");
                });
                return result;
            }
            catch (OutOfMemoryException ex)
            {
                _deferredReferences.Clear();
                _currentSceneDirectory = null;
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneSerializer] Out of memory loading scene: {ex.Message}");
                MemoryPressure.NotifyExhausted($"System RAM exhausted while loading the scene. {ex.Message}");
                return null;
            }
            catch (GpuOutOfMemoryException ex)
            {
                _deferredReferences.Clear();
                _currentSceneDirectory = null;
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneSerializer] GPU out of memory loading scene: {ex.Message}");
                MemoryPressure.NotifyExhausted(ex.Message);
                return null;
            }
            catch (Exception ex)
            {
                _deferredReferences.Clear();
                _currentSceneDirectory = null;
                Console.WriteLine($"[SceneSerializer] Error loading scene: {ex.Message}");
                if (ex.InnerException != null)
                    Console.WriteLine($"[SceneSerializer] Inner: {ex.InnerException.Message}");
                Console.WriteLine(ex.StackTrace);
                throw;
            }
            finally
            {
                _currentSceneDirectory = null;
                _activeLoadOptions = null;
                _loadNodeTotal = 0;
                _loadNodeDone = 0;
            }
        }

        /// <summary>
        /// After Bake, wire every <see cref="ParticleFXNode"/> to the Vulkan particle system
        /// and start Begin-mode layers so FX visible in the editor after Open Scene.
        /// </summary>
        private static void BindParticleFxAfterSceneLoad(GameGraph graph, IGameRenderer? renderer)
        {
            ParticleSystemManager? particles = null;
            if (renderer is GameRenderer gr)
                particles = gr.RasterManager?.ParticleSystem;
            else if (renderer?.RasterManager is VulkanRasterManager vrm)
                particles = vrm.ParticleSystem;

            if (particles == null)
                return;

            ParticleFXNode.BindAllInGraph(graph, particles);
        }

        private static CameraComponent? FindCameraByName(GameGraph graph, string name)
        {
            foreach (var root in graph.Roots)
            {
                var cam = FindCameraInNodeByName(root, name);
                if (cam != null) return cam;
            }
            return null;
        }

        private static CameraComponent? FindCameraInNodeByName(GraphNode node, string name)
        {
            if (node.Name == name)
            {
                var cam = node.GetComponent<CameraComponent>();
                if (cam != null) return cam;
            }
            foreach (var child in node.Children.OfType<GraphNode>())
            {
                var cam = FindCameraInNodeByName(child, name);
                if (cam != null) return cam;
            }
            return null;
        }

        private static NodeData SerializeNode(GraphNode node)
        {
            node.EnsureStableId();
            var data = new NodeData
            {
                Name = node.Name,
                StableId = node.StableId,
                Type = node.GetType().Name,
                IsActive = node.IsActive,
                LocalPosition = new Vector3Data(node.LocalPosition),
                EulerRotation = new Vector3Data(node.EulerRotation),
                RotationQuat = SerializeRotationQuat(node.LocalRotation),
                LocalScale = new Vector3Data(node.LocalScale),
                RenderKind = node.RenderKind.ToString(),
                PhysicsType = node.PhysicsType.ToString(),
                IsStatic = node.IsStatic,
                MovementType = node.MovementType.ToString(),
                Friction = node.Friction,
                Restitution = node.Restitution,
                Mass = node.Mass,
                UseODO = node.UseODO,
                EnvironmentMapping = node.EnvironmentMapping,
                CastShadows = node.CastShadows,
                RenderInBloom = node.RenderInBloom,
                Interaction = node.Interaction,
                InteractionRange = node.InteractionRange,
                InteractionCollision = node.InteractionCollision.ToString(),
                UseOnce = node.UseOnce,
                DisplayInteraction = node.DisplayInteraction,
                Carryable = node.Carryable,
                Pickupable = node.Pickupable,
                CollisionLayer = node.CollisionLayer,
                FolderName = node.FolderName ?? "",
                Tags = node.GameplayTags.Count > 0 ? new List<string>(node.GameplayTags) : null,
                IsVisible = node.IsVisible,
                PhysicsEnabled = node.PhysicsEnabled,
                UpdateEnabled = node.UpdateEnabled
            };

            // Custom properties for custom node subclasses
            var nodeType = node.GetType();
            if (nodeType != typeof(GraphNode) && nodeType != typeof(GameNode))
            {
                var props = nodeType.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                foreach (var prop in props)
                {
                    if (!prop.CanRead || !prop.CanWrite) continue;
                    if (prop.DeclaringType == typeof(GraphNode) || prop.DeclaringType == typeof(GameObject)) continue;
                    if (!IsSerializableType(prop.PropertyType)) continue;

                    var val = prop.GetValue(node);
                    if (val != null)
                    {
                        var serializedVal = SerializePropertyVal(val);
                        if (serializedVal != null)
                        {
                            data.Properties[prop.Name] = serializedVal;
                        }
                    }
                }
            }

            node.WriteVehicleSettings(data.Properties);

            if (node is TerrainData terrain)
                WriteTerrainSceneProperties(terrain, data.Properties);

            // Terrain owns a runtime StaticMeshComponent + MaterialTerrain; persist via
            // WriteTerrainSceneProperties instead of a second empty mesh on reload.
            // DecalComponent owns its projected mesh + material — skip the sibling StaticMeshComponent.
            if (node is not TerrainData)
            {
                bool hasDecal = node.GetComponent<DecalComponent>() != null;
                foreach (var comp in node.Components)
                {
                    if (hasDecal && comp is StaticMeshComponent)
                        continue;
                    data.Components.Add(SerializeComponent(comp));
                }
            }

            foreach (var interaction in node.Interactions)
                data.Interactions.Add(SerializeInteraction(interaction));

            foreach (var logic in node.Logics)
                data.Logics.Add(SerializeLogic(logic));

            foreach (var modifier in node.Modifiers)
                data.Modifiers.Add(SerializeModifier(modifier));

            if (node is GameNode gameNode)
            {
                if (gameNode.IsPlayer)
                    data.Properties["IsPlayer"] = true;
                if (!string.IsNullOrEmpty(gameNode.SkeletalMeshPath))
                    data.Properties["SkeletalMeshPath"] = gameNode.SkeletalMeshPath;
                if (!string.IsNullOrEmpty(gameNode.StaticMeshPath))
                    data.Properties["StaticMeshPath"] = gameNode.StaticMeshPath;
                if (!string.IsNullOrEmpty(gameNode.BlendSpacePath))
                    data.Properties["BlendSpacePath"] = gameNode.BlendSpacePath;

                // Mesh children are skipped below — persist the kind the user set on the mesh.
                data.RenderKind = gameNode.GetSerializedRenderKind().ToString();
                data.MovementType = gameNode.GetSerializedMovementType().ToString();
                var meshKinds = gameNode.CollectMeshRenderKindsForSerialize();
                if (meshKinds != null && meshKinds.Count > 0)
                    data.MeshRenderKinds = meshKinds;
            }

            // Particle FX layers are IsEditorTransient children (skipped below) — persist the
            // asset path + scene overrides so Clone/Duplicate/Paste reload the FX document.
            if (node is ParticleFXNode pfxNode)
            {
                if (!string.IsNullOrEmpty(pfxNode.FxAssetPath))
                    data.Properties["FxAssetPath"] = pfxNode.FxAssetPath;
                if (!string.IsNullOrEmpty(pfxNode.SceneFxOverrides))
                    data.Properties["SceneFxOverrides"] = pfxNode.SceneFxOverrides;
                if (!string.IsNullOrEmpty(pfxNode.LayerDisplayNames))
                    data.Properties["LayerDisplayNames"] = pfxNode.LayerDisplayNames;
            }

            if (!string.IsNullOrEmpty(node.LogicGraphPath))
                data.Properties["LogicGraphPath"] = node.LogicGraphPath;

            if (!string.IsNullOrEmpty(node.CollisionFxPath))
            {
                data.Properties["CollisionFxPath"] = node.CollisionFxPath;
                // Written alongside the path even at the default so the pair always round-trips together.
                data.Properties["CollisionFxCooldown"] = node.CollisionFxCooldown;
                data.Properties["UseCollisionFxCooldown"] = node.UseCollisionFxCooldown;
                data.Properties["CollisionFxMinimumImpactStrength"] =
                    node.CollisionFxMinimumImpactStrength;
            }
            else if (Math.Abs(node.CollisionFxCooldown - 0.15f) > 0.0001f ||
                     !node.UseCollisionFxCooldown ||
                     node.CollisionFxMinimumImpactStrength > 0.0001f)
            {
                data.Properties["CollisionFxCooldown"] = node.CollisionFxCooldown;
                data.Properties["UseCollisionFxCooldown"] = node.UseCollisionFxCooldown;
                data.Properties["CollisionFxMinimumImpactStrength"] =
                    node.CollisionFxMinimumImpactStrength;
            }

            if (!string.IsNullOrEmpty(node.CollisionSoundPath))
                data.Properties["CollisionSoundPath"] = node.CollisionSoundPath;

            if (node.ProceduralPrimitive != ProceduralPrimitiveType.None)
            {
                data.Properties["ProceduralPrimitive"] = node.ProceduralPrimitive.ToString();

                string? procMatPath = node.ProceduralRasterizerMaterialPath;
                if (string.IsNullOrEmpty(procMatPath))
                {
                    var smc = node.GetComponent<StaticMeshComponent>();
                    procMatPath = ProceduralMaterialPersistence.ResolveScriptMaterialPath(smc?.Material);
                }

                if (!string.IsNullOrEmpty(procMatPath))
                {
                    node.ProceduralRasterizerMaterialPath = procMatPath;
                    data.Properties["ProceduralRasterizerMaterialPath"] = procMatPath;
                }
            }

            foreach (var child in node.Children.OfType<GraphNode>())
            {
                if (child.IsEditorTransient) continue;
                if (node is GameNode gn && gn.ShouldSkipSerializingChild(child)) continue;
                data.Children.Add(SerializeNode(child));
            }

            // Runtime mesh roots are skipped above — persist user attachments (FX, etc.) separately.
            if (node is GameNode gameNodeWithMesh)
            {
                var attachments = gameNodeWithMesh.CollectMeshAttachmentsForSerialize();
                if (attachments.Count > 0)
                {
                    data.MeshAttachments = new List<MeshAttachmentData>();
                    foreach (var (parentPath, attachment) in attachments)
                    {
                        data.MeshAttachments.Add(new MeshAttachmentData
                        {
                            ParentPath = parentPath,
                            Node = SerializeNode(attachment)
                        });
                    }
                }
            }

            return data;
        }

        private static ModifierData SerializeModifier(NodeModifier modifier)
        {
            var data = new ModifierData
            {
                Type = modifier.GetType().Name,
                IsApplied = modifier.IsApplied
            };

            var modifierType = modifier.GetType();
            var props = modifierType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .GroupBy(p => p.Name)
                .Select(g => g.First());

            foreach (var prop in props)
            {
                if (!prop.CanRead || !prop.CanWrite) continue;
                if (prop.Name == nameof(NodeModifier.Source)
                    || prop.Name == nameof(NodeModifier.Name)
                    || prop.Name == nameof(NodeModifier.DisplayName)
                    || prop.Name == nameof(NodeModifier.IsApplied)
                    || prop.Name == nameof(NodeModifier.SuspendRebuild))
                    continue;
                if (prop.DeclaringType == typeof(object)) continue;

                // Always persist modifier payloads even when Browsable(false).
                bool forcePersist = string.Equals(prop.Name, "OwnedInstanceIds", StringComparison.Ordinal)
                    || string.Equals(prop.Name, "BasePositions", StringComparison.Ordinal)
                    || string.Equals(prop.Name, "BaseUVs", StringComparison.Ordinal)
                    || string.Equals(prop.Name, "BaseColors", StringComparison.Ordinal)
                    || string.Equals(prop.Name, "BaseIndices", StringComparison.Ordinal)
                    || string.Equals(prop.Name, "EdgeMaskKeys", StringComparison.Ordinal);
                if (!forcePersist && Attribute.IsDefined(prop, typeof(BrowsableAttribute)))
                {
                    var browsable = prop.GetCustomAttribute<BrowsableAttribute>();
                    if (browsable != null && !browsable.Browsable) continue;
                }

                var val = prop.GetValue(modifier);
                if (val == null) continue;

                if (val is System.Collections.IList list && prop.PropertyType != typeof(string))
                {
                    var items = new List<object?>();
                    foreach (var item in list)
                        items.Add(item);
                    data.Properties[prop.Name] = items;
                    continue;
                }

                if (!IsSerializableType(prop.PropertyType)) continue;

                var serializedVal = SerializePropertyVal(val);
                if (serializedVal != null)
                    data.Properties[prop.Name] = serializedVal;
            }

            return data;
        }

        private static NodeModifier? DeserializeModifier(ModifierData data)
        {
            try
            {
                Type? modType = Vivid3D.Scripting.ScriptManager.Instance.GetScriptType(data.Type);
                if (modType == null)
                {
                    modType = Type.GetType(data.Type) ??
                              AppDomain.CurrentDomain.GetAssemblies()
                              .Select(a =>
                                  a.GetType(data.Type)
                                  ?? a.GetType("Vivid3D.World.Modifiers." + data.Type)
                                  ?? a.GetType("VirtualEditor.Modifiers." + data.Type))
                              .FirstOrDefault(t => t != null);
                }

                if (modType == null || !typeof(NodeModifier).IsAssignableFrom(modType))
                {
                    Console.WriteLine($"[SceneSerializer] Warning: Could not resolve NodeModifier type '{data.Type}'.");
                    return null;
                }

                var modifier = (NodeModifier)Activator.CreateInstance(modType)!;
                modifier.SuspendRebuild = true;
                modifier.IsApplied = data.IsApplied;

                var props = modType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .GroupBy(p => p.Name)
                    .Select(g => g.First());

                foreach (var prop in props)
                {
                    if (!prop.CanWrite) continue;
                    if (prop.Name == nameof(NodeModifier.Source)
                        || prop.Name == nameof(NodeModifier.Name)
                        || prop.Name == nameof(NodeModifier.DisplayName)
                        || prop.Name == nameof(NodeModifier.IsApplied)
                        || prop.Name == nameof(NodeModifier.SuspendRebuild))
                        continue;
                    if (!data.Properties.TryGetValue(prop.Name, out var val) || val == null) continue;

                    try
                    {
                        if (prop.PropertyType.IsGenericType
                            && prop.PropertyType.GetGenericTypeDefinition() == typeof(List<>))
                        {
                            Type elemType = prop.PropertyType.GetGenericArguments()[0];
                            if (elemType == typeof(string))
                            {
                                var list = new List<string>();
                                FillModifierStringList(val, list);
                                prop.SetValue(modifier, list);
                                continue;
                            }
                            if (elemType == typeof(float))
                            {
                                var list = new List<float>();
                                FillModifierFloatList(val, list);
                                prop.SetValue(modifier, list);
                                continue;
                            }
                            if (elemType == typeof(uint))
                            {
                                var list = new List<uint>();
                                FillModifierUIntList(val, list);
                                prop.SetValue(modifier, list);
                                continue;
                            }
                            if (elemType == typeof(ulong))
                            {
                                var list = new List<ulong>();
                                FillModifierULongList(val, list);
                                prop.SetValue(modifier, list);
                                continue;
                            }
                        }

                        object? convertedVal = null;
                        if (prop.PropertyType == typeof(Vector2))
                        {
                            var v2Data = JsonSerializer.Deserialize<Vector2Data>(JsonSerializer.Serialize(val));
                            if (v2Data != null) convertedVal = v2Data.ToVector2();
                        }
                        else if (prop.PropertyType == typeof(Vector3))
                        {
                            var v3Data = JsonSerializer.Deserialize<Vector3Data>(JsonSerializer.Serialize(val));
                            if (v3Data != null) convertedVal = v3Data.ToVector3();
                        }
                        else if (prop.PropertyType == typeof(Vector4))
                        {
                            var v4Data = JsonSerializer.Deserialize<Vector4Data>(JsonSerializer.Serialize(val));
                            if (v4Data != null) convertedVal = v4Data.ToVector4();
                        }
                        else if (prop.PropertyType.IsEnum)
                        {
                            if (val is JsonElement eje)
                            {
                                if (eje.ValueKind == JsonValueKind.Number)
                                    convertedVal = Enum.ToObject(prop.PropertyType, eje.GetInt32());
                                else
                                {
                                    string? enumStr = eje.ValueKind == JsonValueKind.String ? eje.GetString() : eje.ToString();
                                    if (!string.IsNullOrEmpty(enumStr))
                                        convertedVal = Enum.Parse(prop.PropertyType, enumStr, true);
                                }
                            }
                            else if (val is int ei)
                                convertedVal = Enum.ToObject(prop.PropertyType, ei);
                            else if (val is long el)
                                convertedVal = Enum.ToObject(prop.PropertyType, el);
                            else
                            {
                                string? enumStr = val.ToString();
                                if (!string.IsNullOrEmpty(enumStr))
                                    convertedVal = Enum.Parse(prop.PropertyType, enumStr, true);
                            }
                        }
                        else if (val is JsonElement je)
                        {
                            if (prop.PropertyType == typeof(string)) convertedVal = je.GetString();
                            else if (prop.PropertyType == typeof(bool)) convertedVal = je.GetBoolean();
                            else if (prop.PropertyType == typeof(int)) convertedVal = je.GetInt32();
                            else if (prop.PropertyType == typeof(float)) convertedVal = (float)je.GetDouble();
                            else if (prop.PropertyType == typeof(double)) convertedVal = je.GetDouble();
                            else convertedVal = JsonSerializer.Deserialize(je.GetRawText(), prop.PropertyType);
                        }
                        else
                        {
                            convertedVal = Convert.ChangeType(val.ToString(), prop.PropertyType);
                        }

                        if (convertedVal != null)
                            prop.SetValue(modifier, convertedVal);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[SceneSerializer] Warning: Failed to set property {prop.Name} on modifier {data.Type}: {ex.Message}");
                    }
                }

                return modifier;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SceneSerializer] Error deserializing modifier {data.Type}: {ex.Message}");
                return null;
            }
        }

        private static void FillModifierStringList(object val, List<string> list)
        {
            if (val is JsonElement jeList && jeList.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in jeList.EnumerateArray())
                {
                    string? s = el.ValueKind == JsonValueKind.String ? el.GetString() : el.ToString();
                    if (!string.IsNullOrEmpty(s))
                        list.Add(s);
                }
            }
            else if (val is System.Collections.IEnumerable enumerable && val is not string)
            {
                foreach (var item in enumerable)
                {
                    string? s = item?.ToString();
                    if (!string.IsNullOrEmpty(s))
                        list.Add(s);
                }
            }
        }

        private static void FillModifierFloatList(object val, List<float> list)
        {
            if (val is JsonElement jeList && jeList.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in jeList.EnumerateArray())
                {
                    if (el.ValueKind == JsonValueKind.Number)
                        list.Add((float)el.GetDouble());
                    else if (float.TryParse(el.ToString(), out float f))
                        list.Add(f);
                }
            }
            else if (val is System.Collections.IEnumerable enumerable && val is not string)
            {
                foreach (var item in enumerable)
                {
                    if (item is float f) list.Add(f);
                    else if (item is double d) list.Add((float)d);
                    else if (item is int i) list.Add(i);
                    else if (item != null && float.TryParse(item.ToString(), out float p))
                        list.Add(p);
                }
            }
        }

        private static void FillModifierUIntList(object val, List<uint> list)
        {
            if (val is JsonElement jeList && jeList.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in jeList.EnumerateArray())
                {
                    if (el.ValueKind == JsonValueKind.Number)
                        list.Add(el.TryGetUInt32(out uint u) ? u : (uint)el.GetInt64());
                    else if (uint.TryParse(el.ToString(), out uint p))
                        list.Add(p);
                }
            }
            else if (val is System.Collections.IEnumerable enumerable && val is not string)
            {
                foreach (var item in enumerable)
                {
                    if (item is uint u) list.Add(u);
                    else if (item is int i && i >= 0) list.Add((uint)i);
                    else if (item is long l && l >= 0) list.Add((uint)l);
                    else if (item != null && uint.TryParse(item.ToString(), out uint p))
                        list.Add(p);
                }
            }
        }

        private static void FillModifierULongList(object val, List<ulong> list)
        {
            if (val is JsonElement jeList && jeList.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in jeList.EnumerateArray())
                {
                    if (el.ValueKind == JsonValueKind.Number)
                        list.Add(el.TryGetUInt64(out ulong u) ? u : (ulong)el.GetInt64());
                    else if (ulong.TryParse(el.ToString(), out ulong p))
                        list.Add(p);
                }
            }
            else if (val is System.Collections.IEnumerable enumerable && val is not string)
            {
                foreach (var item in enumerable)
                {
                    if (item is ulong u) list.Add(u);
                    else if (item is long l && l >= 0) list.Add((ulong)l);
                    else if (item is int i && i >= 0) list.Add((ulong)i);
                    else if (item != null && ulong.TryParse(item.ToString(), out ulong p))
                        list.Add(p);
                }
            }
        }

        private static void FinalizeModifiersAfterLoad(GameGraph graph)
        {
            if (graph == null) return;

            void Walk(GraphNode n)
            {
                if (n.Modifiers.Count > 0)
                {
                    // Snapshot: OnAfterSceneLoad (e.g. ArrayModifier rebuild) may Add/Remove
                    // siblings under the parent while we are still walking that parent's Children.
                    foreach (var mod in n.Modifiers.ToList())
                    {
                        if (!ReferenceEquals(mod.Source, n))
                            mod.AttachTo(n);
                        mod.OnAfterSceneLoad();
                    }
                }
                foreach (var c in n.Children.OfType<GraphNode>().ToList())
                    Walk(c);
            }

            foreach (var r in graph.Roots.ToList())
                Walk(r);
        }

        private static ComponentData SerializeComponent(NodeComponent comp)
        {
            var data = new ComponentData
            {
                Type = comp.GetType().Name,
                IsEnabled = comp.IsEnabled
            };

            if (comp is StaticMeshComponent smc)
            {
                data.Properties["ModelPath"] = smc.ModelPath ?? "";
                data.Properties["MeshIndex"] = smc.MeshIndex;
                if (smc.GpuInstanceGridCount > 1)
                {
                    data.Properties["GpuInstanceGridCount"] = smc.GpuInstanceGridCount;
                    data.Properties["GpuInstanceSpacing"] = smc.GpuInstanceSpacing;
                }
                bool hasCustomMaterial = HasPersistedCustomMaterial(smc.HasCustomMaterial, smc.Material);
                smc.HasCustomMaterial = hasCustomMaterial;
                data.Properties["HasCustomMaterial"] = hasCustomMaterial;
                if (hasCustomMaterial && smc.Material != null)
                    data.Properties["Material"] = SerializeMaterial(smc.Material);
            }
            else if (comp is SkeletalMeshComponent skmc)
            {
                data.Properties["ModelPath"] = skmc.ModelPath ?? "";
                data.Properties["MeshIndex"] = skmc.MeshIndex;
                bool hasCustomMaterial = HasPersistedCustomMaterial(skmc.HasCustomMaterial, skmc.Material);
                skmc.HasCustomMaterial = hasCustomMaterial;
                data.Properties["HasCustomMaterial"] = hasCustomMaterial;
                if (hasCustomMaterial && skmc.Material != null)
                    data.Properties["Material"] = SerializeMaterial(skmc.Material);
            }
            else if (comp is CameraComponent cam)
            {
                data.CameraSettings = SerializeCameraSettings(cam);
            }
            else if (comp is GameLight3D light)
            {
                data.Properties["Type"] = light.Type.ToString();
                data.Properties["Color"] = new Vector3Data(light.Color);
                data.Properties["Intensity"] = light.Intensity;
                data.Properties["Range"] = light.Range;
                data.Properties["InnerAngle"] = light.InnerAngle;
                data.Properties["OuterAngle"] = light.OuterAngle;
                data.Properties["CastShadows"] = light.CastShadows;
                data.Properties["HasSpecular"] = light.HasSpecular;
                data.Properties["ShadowQuality"] = light.ShadowQuality.ToString();
                data.Properties["Smooth"] = light.Smooth;
                data.Properties["SoftShadowsQuality"] = light.SoftShadowsQuality.ToString();
                data.Properties["Mobility"] = light.Mobility.ToString();
                data.Properties["ShadowResolution"] = light.ShadowResolution;
                data.Properties["ShadowBias"] = light.ShadowBias;
                data.Properties["SourceRadius"] = light.SourceRadius;
                data.Properties["EnableVolumetric"] = light.EnableVolumetric;
                data.Properties["AmbientEnabled"] = light.AmbientEnabled;
                data.Properties["AmbientColor"] = new Vector3Data(light.AmbientColor);
            }
            else if (comp is WaterComponent water)
            {
                data.Properties["Width"] = water.Width;
                data.Properties["Depth"] = water.Depth;
                data.Properties["Subdivisions"] = water.Subdivisions;
                data.Properties["Infinite"] = water.Infinite;
                data.Properties["NormalMapPath"] = water.NormalMapPath ?? "";
            }
            else if (comp is AnimatorComponent animator)
            {
                data.Properties["CurrentAnimation"] = animator.CurrentAnimation ?? "";
            }
            else if (comp is DecalComponent decal)
            {
                data.Properties["AlbedoPath"] = decal.AlbedoPath ?? "";
                data.Properties["NormalPath"] = decal.NormalPath ?? "";
                data.Properties["Size"] = decal.Size;
                data.Properties["Center"] = new Vector3Data(decal.Center);
                data.Properties["ProjectionNormal"] = new Vector3Data(decal.ProjectionNormal);
                data.Properties["ProjectionTangent"] = new Vector3Data(decal.ProjectionTangent);
                if (decal.MeshPositions != null) data.Properties["MeshPositions"] = decal.MeshPositions;
                if (decal.MeshNormals != null) data.Properties["MeshNormals"] = decal.MeshNormals;
                if (decal.MeshUVs != null) data.Properties["MeshUVs"] = decal.MeshUVs;
                if (decal.MeshTangents != null) data.Properties["MeshTangents"] = decal.MeshTangents;
                if (decal.MeshIndices != null) data.Properties["MeshIndices"] = decal.MeshIndices;
            }
            else
            {
                // Fallback for custom components
                var compType = comp.GetType();
                var props = compType.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                foreach (var prop in props)
                {
                    if (!prop.CanRead || !prop.CanWrite) continue;
                    if (prop.DeclaringType == typeof(NodeComponent)) continue; // skip base properties like IsEnabled, Owner, etc.
                    if (!IsSerializableType(prop.PropertyType)) continue; // skip complex/cyclic types
                    
                    var val = prop.GetValue(comp);
                    if (val != null)
                    {
                        var serializedVal = SerializePropertyVal(val);
                        if (serializedVal != null)
                        {
                            data.Properties[prop.Name] = serializedVal;
                        }
                    }
                }
            }

            return data;
        }

        private static ComponentData SerializeInteraction(NodeInteraction interaction)
        {
            var data = new ComponentData
            {
                Type = interaction.GetType().Name,
                IsEnabled = interaction.IsActive
            };

            // Always persist identity.
            data.Properties["Name"] = string.IsNullOrEmpty(interaction.Name) ? interaction.GetType().Name : interaction.Name;
            data.Properties["IsActive"] = interaction.IsActive;

            var interactionType = interaction.GetType();
            var props = interactionType.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
                .GroupBy(p => p.Name)
                .Select(g => g.First());

            foreach (var prop in props)
            {
                if (!prop.CanRead || !prop.CanWrite) continue;
                if (prop.Name == "Name" || prop.Name == "IsActive") continue;
                if (prop.DeclaringType == typeof(GameObject)) continue;
                if (prop.Name == nameof(NodeInteraction.Node)) continue; // Node back-ref
                if (Attribute.IsDefined(prop, typeof(BrowsableAttribute)))
                {
                    var browsable = prop.GetCustomAttribute<BrowsableAttribute>();
                    if (browsable != null && !browsable.Browsable) continue;
                }
                if (!IsSerializableType(prop.PropertyType)) continue;

                var val = prop.GetValue(interaction);
                if (val == null) continue;

                var serializedVal = SerializePropertyVal(val);
                if (serializedVal != null)
                    data.Properties[prop.Name] = serializedVal;
            }

            return data;
        }

        private static ComponentData SerializeLogic(NodeLogic logic)
        {
            var data = new ComponentData
            {
                Type = logic.GetType().Name,
                IsEnabled = logic.IsActive
            };

            data.Properties["Name"] = string.IsNullOrEmpty(logic.Name) ? logic.GetType().Name : logic.Name;
            data.Properties["IsActive"] = logic.IsActive;

            var logicType = logic.GetType();
            var props = logicType.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
                .GroupBy(p => p.Name)
                .Select(g => g.First());

            foreach (var prop in props)
            {
                if (!prop.CanRead || !prop.CanWrite) continue;
                if (prop.Name == "Name" || prop.Name == "IsActive") continue;
                if (prop.DeclaringType == typeof(GameObject)) continue;
                if (prop.DeclaringType == typeof(NodeLogic)) continue; // Owner/Node/DeltaTime etc.
                if (prop.Name == nameof(NodeLogic.Node) || prop.Name == nameof(NodeLogic.Owner)) continue;
                if (Attribute.IsDefined(prop, typeof(BrowsableAttribute)))
                {
                    var browsable = prop.GetCustomAttribute<BrowsableAttribute>();
                    if (browsable != null && !browsable.Browsable) continue;
                }
                if (!IsSerializableType(prop.PropertyType)) continue;

                var val = prop.GetValue(logic);
                if (val == null) continue;

                var serializedVal = SerializePropertyVal(val);
                if (serializedVal != null)
                    data.Properties[prop.Name] = serializedVal;
            }

            return data;
        }

        private static bool TryReadReferencePath(object val, out string path, out bool isComponent, out bool isInteraction, out bool isByStableId)
        {
            path = "";
            isComponent = false;
            isInteraction = false;
            isByStableId = false;
            string? strVal = null;
            if (val is JsonElement je && je.ValueKind == JsonValueKind.String)
                strVal = je.GetString();
            else if (val is string s)
                strVal = s;

            if (string.IsNullOrEmpty(strVal))
                return false;

            if (strVal.StartsWith("ref_node:id:", StringComparison.Ordinal))
            {
                path = strVal.Substring("ref_node:id:".Length);
                isByStableId = true;
                return true;
            }

            if (strVal.StartsWith("ref_comp:id:", StringComparison.Ordinal))
            {
                path = strVal.Substring("ref_comp:id:".Length);
                isComponent = true;
                isByStableId = true;
                return true;
            }

            if (strVal.StartsWith("ref_ix:id:", StringComparison.Ordinal))
            {
                path = strVal.Substring("ref_ix:id:".Length);
                isInteraction = true;
                isByStableId = true;
                return true;
            }

            if (strVal.StartsWith("ref_node:", StringComparison.Ordinal))
            {
                path = strVal.Substring("ref_node:".Length);
                return true;
            }

            if (strVal.StartsWith("ref_comp:", StringComparison.Ordinal))
            {
                path = strVal.Substring("ref_comp:".Length);
                isComponent = true;
                return true;
            }

            if (strVal.StartsWith("ref_ix:", StringComparison.Ordinal))
            {
                path = strVal.Substring("ref_ix:".Length);
                isInteraction = true;
                return true;
            }

            return false;
        }

        private static bool IsSerializableType(Type type)
        {
            if (type.IsPrimitive || type == typeof(string) || type.IsEnum) return true;
            if (type == typeof(Vector2) || type == typeof(Vector3) || type == typeof(Vector4)) return true;
            if (typeof(GraphNode).IsAssignableFrom(type) || typeof(NodeComponent).IsAssignableFrom(type)) return true;
            if (typeof(NodeInteraction).IsAssignableFrom(type)) return true;
            // NodeLogic attachables are serialized via NodeData.Logics, not as property refs.
            return false;
        }

        private static bool HasPersistedCustomMaterial(bool hasCustomMaterialFlag, Material? material)
        {
            if (ProceduralMaterialPersistence.IsScriptMaterial(material))
                return true;
            if (hasCustomMaterialFlag)
                return true;
            return false;
        }

        private static bool ShouldApplySerializedCustomMaterial(bool hasCustomMaterialFlag, MaterialData? customMaterial)
        {
            if (hasCustomMaterialFlag)
                return true;
            if (customMaterial == null)
                return false;
            if (string.Equals(customMaterial.Type, "UserMaterial", StringComparison.OrdinalIgnoreCase))
                return true;
            return !string.IsNullOrEmpty(customMaterial.FilePath)
                && customMaterial.FilePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
        }

        private static MaterialData SerializeMaterial(Material mat)
        {
            var data = new MaterialData
            {
                Name = mat.Name,
                FilePath = mat.FilePath
            };

            if (mat is MaterialPBR pbr)
            {
                data.Type = "PBR";
                // Inline PBR overrides must not reload via FilePath (that would drop map/color edits).
                data.FilePath = null;
                data.AlbedoColor = new Vector4Data(pbr.AlbedoColor);
                data.Metallic = pbr.Metallic;
                data.Roughness = pbr.Roughness;
                data.AO = pbr.AO;
                data.EmissiveColor = new Vector3Data(pbr.EmissiveColor);
                
                data.AlbedoMap = pbr.AlbedoMap?.Path;
                data.NormalMap = pbr.NormalMap?.Path;
                data.MetallicMap = pbr.MetallicMap?.Path;
                data.RoughnessMap = pbr.RoughnessMap?.Path;
                data.AOMap = pbr.AOMap?.Path;
                data.EmissiveMap = pbr.EmissiveMap?.Path;
                data.HeightMap = pbr.HeightMap?.Path;
                data.Transparent = pbr.Transparent;
                data.Opacity = pbr.Opacity;
                data.AdditiveBlend = pbr.AdditiveBlend;
            }
            else if (mat is MaterialSimple simple)
            {
                data.Type = "Simple";
                data.AlbedoColor = new Vector4Data(simple.Color);
                data.AlbedoMap = simple.DiffuseTexture?.Path;
                data.NormalMap = simple.NormalMap?.Path;
            }
            else if (mat is MaterialWater waterMat)
            {
                data.Type = "Water";
                data.AlbedoColor = new Vector4Data(waterMat.AlbedoColor);
                data.Metallic = waterMat.Metallic;
                data.Roughness = waterMat.Roughness;
                data.NormalMap = waterMat.NormalMap?.Path;
            }
            else if (mat is UserMaterial)
            {
                data.Type = "UserMaterial";
                // Editor-assigned .cs materials rely on FilePath — inline PBR fields are unused.
                data.FilePath = mat.FilePath;
            }

            return data;
        }

        // -------------------------------------------------------------------------
        // Terrain scene persistence
        // -------------------------------------------------------------------------

        private class TerrainFieldData
        {
            public float? Uniform { get; set; }
            public int W { get; set; }
            public int H { get; set; }
            public int Bits { get; set; } = 16;
            public string? Deflate { get; set; }
        }

        private class TerrainLayerSaveData
        {
            public bool IsActive { get; set; }
            public float TileScale { get; set; } = 4f;
            public string? AlbedoMap { get; set; }
            public string? NormalMap { get; set; }
            public string? SpecularMap { get; set; }
            public TerrainFieldData? LayerMap { get; set; }
        }

        private static GraphNode CreateGraphNodeInstance(Type nodeType, NodeData data)
        {
            if (typeof(TerrainData).IsAssignableFrom(nodeType))
            {
                int w = Math.Max(2, ReadPropInt(data.Properties, "HeightmapWidth", 129));
                int h = Math.Max(2, ReadPropInt(data.Properties, "HeightmapHeight", 129));
                float ww = Math.Max(0.01f, ReadPropFloat(data.Properties, "WorldWidth", 100f));
                float wd = Math.Max(0.01f, ReadPropFloat(data.Properties, "WorldDepth", 100f));
                Vector3 centre = ReadPropVector3(data.Properties, "CentrePosition", Vector3.Zero);
                return new TerrainData(w, h, ww, wd, centre);
            }

            try
            {
                return (GraphNode)Activator.CreateInstance(nodeType)!;
            }
            catch (MissingMethodException)
            {
                // Optional-parameter constructors are not parameterless for Activator.
                var ctor = nodeType.GetConstructors(BindingFlags.Instance | BindingFlags.Public)
                    .OrderBy(c => c.GetParameters().Length)
                    .FirstOrDefault(c => c.GetParameters().All(p => p.HasDefaultValue));
                if (ctor != null)
                    return (GraphNode)ctor.Invoke(ctor.GetParameters().Select(p => p.DefaultValue).ToArray())!;

                var any = nodeType.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .OrderBy(c => c.GetParameters().Length)
                    .FirstOrDefault();
                if (any == null)
                    throw;

                object?[] args = any.GetParameters().Select(p =>
                    p.HasDefaultValue
                        ? p.DefaultValue
                        : p.ParameterType.IsValueType
                            ? Activator.CreateInstance(p.ParameterType)
                            : null).ToArray();
                return (GraphNode)any.Invoke(args)!;
            }
        }

        private static void WriteTerrainSceneProperties(TerrainData terrain, Dictionary<string, object> properties)
        {
            properties["HeightmapWidth"] = terrain.HeightmapWidth;
            properties["HeightmapHeight"] = terrain.HeightmapHeight;
            properties["WorldWidth"] = terrain.WorldWidth;
            properties["WorldDepth"] = terrain.WorldDepth;
            properties["HeightScale"] = terrain.HeightScale;
            properties["CentrePosition"] = new Vector3Data(terrain.CentrePosition);
            properties["Heightmap"] = EncodeFloat01Field(terrain.Heightmap, terrain.HeightmapWidth, terrain.HeightmapHeight);

            var layers = new List<TerrainLayerSaveData>(TerrainData.MaxLayers);
            for (int i = 0; i < TerrainData.MaxLayers; i++)
            {
                var layer = terrain.Layers[i];
                layers.Add(new TerrainLayerSaveData
                {
                    IsActive = layer.IsActive,
                    TileScale = layer.TileScale,
                    AlbedoMap = TexturePathForScene(layer.AlbedoMap),
                    NormalMap = TexturePathForScene(layer.NormalMap),
                    SpecularMap = TexturePathForScene(layer.SpecularMap),
                    LayerMap = EncodeFloat01Field(layer.LayerMap, layer.LayerMapWidth, layer.LayerMapHeight)
                });
            }
            properties["TerrainLayers"] = layers;
        }

        private static void ApplyTerrainSceneProperties(TerrainData terrain, Dictionary<string, object> properties)
        {
            if (TryDecodeFloat01Field(properties, "Heightmap", out float[] heights, out int hw, out int hh))
                terrain.ReplaceHeightmap(heights, hw, hh);

            if (!TryGetProp(properties, "TerrainLayers", out var layersObj) || layersObj == null)
                return;

            TerrainLayerSaveData[]? layers = null;
            try
            {
                if (layersObj is JsonElement je)
                    layers = JsonSerializer.Deserialize<TerrainLayerSaveData[]>(je.GetRawText());
                else if (layersObj is TerrainLayerSaveData[] arr)
                    layers = arr;
                else if (layersObj is List<TerrainLayerSaveData> list)
                    layers = list.ToArray();
                else
                    layers = JsonSerializer.Deserialize<TerrainLayerSaveData[]>(JsonSerializer.Serialize(layersObj));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SceneSerializer] Failed to read TerrainLayers: {ex.Message}");
            }

            if (layers == null)
                return;

            int count = Math.Min(layers.Length, TerrainData.MaxLayers);
            for (int i = 0; i < count; i++)
            {
                var src = layers[i];
                var dst = terrain.Layers[i];
                dst.IsActive = src.IsActive || i == 0;
                dst.TileScale = src.TileScale > 0f ? src.TileScale : dst.TileScale;

                if (!string.IsNullOrWhiteSpace(src.AlbedoMap))
                    dst.AlbedoMap = TryLoadTerrainTexture(src.AlbedoMap);
                if (!string.IsNullOrWhiteSpace(src.NormalMap))
                    dst.NormalMap = TryLoadTerrainTexture(src.NormalMap);
                if (!string.IsNullOrWhiteSpace(src.SpecularMap))
                    dst.SpecularMap = TryLoadTerrainTexture(src.SpecularMap);

                if (src.LayerMap != null && TryDecodeFloat01Field(src.LayerMap, out float[] map, out int mw, out int mh))
                    dst.SetLayerMap(map, mw, mh);
                else
                    dst.UploadLayerMapTexture();
            }
        }

        private static string? TexturePathForScene(Tex2D? tex)
        {
            if (string.IsNullOrWhiteSpace(tex?.Path))
                return null;
            return ResourceManager.NormalizePath(tex.Path);
        }

        private static Tex2D? TryLoadTerrainTexture(string path)
        {
            try
            {
                return ResourceManager.LoadTexture(path);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SceneSerializer] Terrain texture '{path}' failed to load: {ex.Message}");
                return null;
            }
        }

        private static TerrainFieldData EncodeFloat01Field(float[] data, int width, int height)
        {
            var field = new TerrainFieldData { W = width, H = height, Bits = 16 };
            if (data == null || data.Length == 0 || width < 1 || height < 1)
            {
                field.Uniform = 0f;
                return field;
            }

            float first = data[0];
            bool uniform = true;
            for (int i = 1; i < data.Length; i++)
            {
                if (MathF.Abs(data[i] - first) > 1e-5f)
                {
                    uniform = false;
                    break;
                }
            }

            if (uniform)
            {
                field.Uniform = first;
                return field;
            }

            int count = width * height;
            byte[] raw = new byte[count * 2];
            int n = Math.Min(count, data.Length);
            for (int i = 0; i < n; i++)
            {
                ushort packed = (ushort)(Math.Clamp(data[i], 0f, 1f) * 65535f + 0.5f);
                raw[i * 2] = (byte)packed;
                raw[i * 2 + 1] = (byte)(packed >> 8);
            }

            using var ms = new MemoryStream();
            using (var deflate = new DeflateStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
                deflate.Write(raw, 0, raw.Length);
            field.Deflate = Convert.ToBase64String(ms.ToArray());
            return field;
        }

        private static bool TryDecodeFloat01Field(Dictionary<string, object> properties, string key, out float[] data, out int width, out int height)
        {
            data = Array.Empty<float>();
            width = 0;
            height = 0;
            if (!TryGetProp(properties, key, out var obj) || obj == null)
                return false;

            TerrainFieldData? field = null;
            try
            {
                if (obj is TerrainFieldData td)
                    field = td;
                else if (obj is JsonElement je)
                    field = JsonSerializer.Deserialize<TerrainFieldData>(je.GetRawText());
                else
                    field = JsonSerializer.Deserialize<TerrainFieldData>(JsonSerializer.Serialize(obj));
            }
            catch
            {
                return false;
            }

            return field != null && TryDecodeFloat01Field(field, out data, out width, out height);
        }

        private static bool TryDecodeFloat01Field(TerrainFieldData field, out float[] data, out int width, out int height)
        {
            width = Math.Max(0, field.W);
            height = Math.Max(0, field.H);
            data = Array.Empty<float>();

            if (field.Uniform.HasValue)
            {
                if (width < 1 || height < 1)
                {
                    width = 1;
                    height = 1;
                }
                data = new float[width * height];
                Array.Fill(data, field.Uniform.Value);
                return true;
            }

            if (string.IsNullOrEmpty(field.Deflate) || width < 1 || height < 1)
                return false;

            try
            {
                byte[] compressed = Convert.FromBase64String(field.Deflate);
                using var input = new MemoryStream(compressed);
                using var deflate = new DeflateStream(input, CompressionMode.Decompress);
                using var output = new MemoryStream();
                deflate.CopyTo(output);
                byte[] raw = output.ToArray();

                int count = width * height;
                data = new float[count];
                int bits = field.Bits == 8 ? 8 : 16;
                if (bits == 8)
                {
                    int n = Math.Min(count, raw.Length);
                    for (int i = 0; i < n; i++)
                        data[i] = raw[i] / 255f;
                }
                else
                {
                    int n = Math.Min(count, raw.Length / 2);
                    for (int i = 0; i < n; i++)
                    {
                        ushort packed = (ushort)(raw[i * 2] | (raw[i * 2 + 1] << 8));
                        data[i] = packed / 65535f;
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SceneSerializer] Failed to decode terrain field: {ex.Message}");
                data = Array.Empty<float>();
                return false;
            }
        }

        private static bool TryGetProp(Dictionary<string, object> properties, string key, out object? value)
        {
            if (properties.TryGetValue(key, out value) && value != null)
                return true;
            foreach (var kvp in properties)
            {
                if (string.Equals(kvp.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    value = kvp.Value;
                    return value != null;
                }
            }
            value = null;
            return false;
        }

        private static int ReadPropInt(Dictionary<string, object> properties, string key, int fallback)
        {
            if (!TryGetProp(properties, key, out var v) || v == null)
                return fallback;
            try
            {
                if (v is JsonElement je)
                {
                    if (je.ValueKind == JsonValueKind.Number && je.TryGetInt32(out int i))
                        return i;
                    if (je.ValueKind == JsonValueKind.Number)
                        return (int)je.GetDouble();
                }
                return Convert.ToInt32(v);
            }
            catch
            {
                return fallback;
            }
        }

        private static float ReadPropFloat(Dictionary<string, object> properties, string key, float fallback)
        {
            if (!TryGetProp(properties, key, out var v) || v == null)
                return fallback;
            try
            {
                if (v is JsonElement je && je.ValueKind == JsonValueKind.Number)
                    return (float)je.GetDouble();
                return Convert.ToSingle(v);
            }
            catch
            {
                return fallback;
            }
        }

        private static Vector3 ReadPropVector3(Dictionary<string, object> properties, string key, Vector3 fallback)
        {
            if (!TryGetProp(properties, key, out var v) || v == null)
                return fallback;
            try
            {
                Vector3Data? data = v is JsonElement je
                    ? JsonSerializer.Deserialize<Vector3Data>(je.GetRawText())
                    : JsonSerializer.Deserialize<Vector3Data>(JsonSerializer.Serialize(v));
                return data?.ToVector3() ?? fallback;
            }
            catch
            {
                return fallback;
            }
        }

        private static void ReportProgress(SceneLoadOptions? options, float fraction, string status)
        {
            options?.OnProgress?.Invoke(Math.Clamp(fraction, 0f, 1f), status);
        }

        private static void OnMain(SceneLoadOptions? options, Action action)
        {
            if (options?.RunOnMainThread != null)
                options.RunOnMainThread(action);
            else
                action();
        }

        private static int CountSerializedNodes(NodeData data)
        {
            int count = 1;
            foreach (var child in data.Children)
                count += CountSerializedNodes(child);
            if (data.MeshAttachments != null)
            {
                foreach (var attachment in data.MeshAttachments)
                {
                    if (attachment?.Node != null)
                        count += CountSerializedNodes(attachment.Node);
                }
            }
            return count;
        }

        private static void ReportNodeProgress(string? name, string verb)
        {
            if (_loadNodeTotal <= 0 || _activeLoadOptions?.OnProgress == null)
                return;
            float t = 0.18f + 0.64f * Math.Clamp(_loadNodeDone / (float)_loadNodeTotal, 0f, 1f);
            string label = string.IsNullOrWhiteSpace(name) ? $"{verb} resources..." : $"{verb} {name}";
            _activeLoadOptions.OnProgress(t, label);
        }

        private static void ReportNodeLoaded(string? name)
        {
            if (_loadNodeTotal <= 0 || _activeLoadOptions?.OnProgress == null)
                return;
            _loadNodeDone++;
            ReportNodeProgress(name, "Loaded");
        }

        private static GraphNode DeserializeNode(NodeData data)
        {
            ReportNodeProgress(data.Name, "Loading");
            Type? nodeType = Vivid3D.Scripting.ScriptManager.Instance.GetScriptType(data.Type);
            if (nodeType == null)
            {
                nodeType = Type.GetType(data.Type) ??
                           AppDomain.CurrentDomain.GetAssemblies()
                           .Select(a => a.GetType(data.Type) ?? a.GetType("Vivid3D.World." + data.Type) ?? a.GetType("Vivid3D.Core." + data.Type))
                           .FirstOrDefault(t => t != null);
            }
            if (nodeType == null)
            {
                string? source = ResourceManager.LoadVFileText(data.Type + ".cs");
                if (!string.IsNullOrEmpty(source))
                {
                    Console.WriteLine($"[SceneSerializer] Node type '{data.Type}' not found in active assembly. Attempting on-the-fly compilation...");
                    nodeType = Vivid3D.Scripting.ScriptManager.Instance.AddAndCompileSource(source, data.Type);
                }
            }
            if (nodeType == null || !typeof(GraphNode).IsAssignableFrom(nodeType))
            {
                if (!string.IsNullOrWhiteSpace(data.Type)
                    && !string.Equals(data.Type, nameof(GraphNode), StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(data.Type, nameof(GameNode), StringComparison.OrdinalIgnoreCase))
                {
                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose(
                        $"[SceneSerializer] Node type '{data.Type}' unresolved — falling back to GraphNode. " +
                        "Custom OnInit/mesh paths will not run for this node.");
                }
                nodeType = typeof(GraphNode);
            }

            // Recover script subclasses saved as GraphNode after a failed compile (e.g. Name
            // "NPFpsController" but Type wiped to GraphNode — look/HUD camera with no FPS drive).
            if ((nodeType == typeof(GraphNode) || nodeType == typeof(GameNode))
                && !string.IsNullOrWhiteSpace(data.Name))
            {
                Type? byName = Vivid3D.Scripting.ScriptManager.Instance.GetScriptType(data.Name);
                if (byName != null
                    && typeof(GraphNode).IsAssignableFrom(byName)
                    && byName != typeof(GraphNode)
                    && byName != typeof(GameNode))
                {
                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose(
                        $"[SceneSerializer] Node '{data.Name}' was typed '{data.Type}' but matches script " +
                        $"{byName.Name} — restoring script type.");
                    nodeType = byName;
                }
            }

            GraphNode node;
            try
            {
                node = CreateGraphNodeInstance(nodeType, data);
            }
            catch (Exception ex)
            {
                Console.WriteLine(
                    $"[SceneSerializer] Failed to construct '{data.Type}' ({ex.Message}) — falling back to GraphNode.");
                node = new GraphNode();
            }

            node.Name = data.Name;
            if (!string.IsNullOrWhiteSpace(data.StableId))
                node.StableId = data.StableId;
            else
                node.EnsureStableId();
            node.IsActive = data.IsActive;
            node.LocalPosition = data.LocalPosition.ToVector3();
            if (data.RotationQuat != null)
            {
                var q = new Quaternion(data.RotationQuat.X, data.RotationQuat.Y, data.RotationQuat.Z, data.RotationQuat.W);
                if (q.LengthSquared > 0.000001f)
                    node.LocalRotation = Matrix4.CreateFromQuaternion(Quaternion.Normalize(q));
                else
                    node.EulerRotation = data.EulerRotation.ToVector3();
            }
            else
            {
                node.EulerRotation = data.EulerRotation.ToVector3();
            }
            node.LocalScale = data.LocalScale.ToVector3();

            if (Enum.TryParse<RenderKind>(data.RenderKind, out var rKind)) node.RenderKind = rKind;
            if (Enum.TryParse<PhysicsType>(data.PhysicsType, out var pType)) node.PhysicsType = pType;
            
            node.IsStatic = data.IsStatic;
            if (Enum.TryParse<MovementType>(data.MovementType, out var movementType))
                node.MovementType = movementType;
            node.Friction = data.Friction;
            node.Restitution = data.Restitution;
            node.Mass = data.Mass;
            node.UseODO = data.UseODO;
            // Environment mapping on by default (Sketchfab-style). Migrate legacy scenes that saved false.
            node.EnvironmentMapping = true;
            node.CastShadows = data.CastShadows;
            node.RenderInBloom = data.RenderInBloom;
            node.Interaction = data.Interaction;
            node.InteractionRange = data.InteractionRange > 0f ? data.InteractionRange : 3.0f;
            if (Enum.TryParse<InteractionCollisionType>(data.InteractionCollision, out var ixCol))
                node.InteractionCollision = ixCol;
            else
                node.InteractionCollision = InteractionCollisionType.Tris;
            node.UseOnce = data.UseOnce;
            node.DisplayInteraction = data.DisplayInteraction;
            node.Carryable = data.Carryable;
            node.Pickupable = data.Pickupable;
            node.CollisionLayer = (ushort)data.CollisionLayer;
            node.FolderName = data.FolderName ?? "";
            node.ClearTags();
            if (data.Tags != null)
            {
                for (int ti = 0; ti < data.Tags.Count; ti++)
                {
                    string? tag = data.Tags[ti];
                    if (!string.IsNullOrWhiteSpace(tag))
                        node.AddTag(tag);
                }
            }
            node.IsVisible = data.IsVisible ?? true;
            node.PhysicsEnabled = data.PhysicsEnabled ?? true;
            node.UpdateEnabled = data.UpdateEnabled ?? true;

            string logicGraphPath = GetPropString(data.Properties, "LogicGraphPath");
            if (!string.IsNullOrEmpty(logicGraphPath))
                node.LogicGraphPath = logicGraphPath;

            string collisionFxPath = GetPropString(data.Properties, "CollisionFxPath");
            if (!string.IsNullOrEmpty(collisionFxPath))
                node.CollisionFxPath = collisionFxPath;

            node.CollisionFxCooldown = GetPropFloat(
                data.Properties, "CollisionFxCooldown", node.CollisionFxCooldown);
            node.UseCollisionFxCooldown = GetPropBool(
                data.Properties, "UseCollisionFxCooldown", true);
            node.CollisionFxMinimumImpactStrength = GetPropFloat(
                data.Properties, "CollisionFxMinimumImpactStrength", 0f);

            string collisionSoundPath = GetPropString(data.Properties, "CollisionSoundPath");
            if (!string.IsNullOrEmpty(collisionSoundPath))
                node.CollisionSoundPath = collisionSoundPath;

            node.ReadVehicleSettings(data.Properties);

            string proceduralPrimitive = GetPropString(data.Properties, "ProceduralPrimitive");
            if (!string.IsNullOrEmpty(proceduralPrimitive) &&
                Enum.TryParse<ProceduralPrimitiveType>(proceduralPrimitive, out var primType))
            {
                node.ProceduralPrimitive = primType;
            }

            string proceduralMatPath = GetPropString(data.Properties, "ProceduralRasterizerMaterialPath");
            if (!string.IsNullOrEmpty(proceduralMatPath))
                node.ProceduralRasterizerMaterialPath = ResourceManager.NormalizePath(proceduralMatPath);

            // Deserialize custom properties for custom GraphNode subclasses
            var customNodeType = node.GetType();
            if (customNodeType != typeof(GraphNode) && customNodeType != typeof(GameNode))
            {
                var props = customNodeType.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                foreach (var prop in props)
                {
                    if (!prop.CanWrite) continue;
                    if (prop.DeclaringType == typeof(GraphNode) || prop.DeclaringType == typeof(GameObject)) continue;
                    
                    if (data.Properties.TryGetValue(prop.Name, out var val) && val != null)
                    {
                        try
                        {
                            object? convertedVal = null;
                            if (prop.PropertyType == typeof(Vector2))
                            {
                                var v2Data = JsonSerializer.Deserialize<Vector2Data>(JsonSerializer.Serialize(val));
                                if (v2Data != null) convertedVal = v2Data.ToVector2();
                            }
                            else if (prop.PropertyType == typeof(Vector3))
                            {
                                var v3Data = JsonSerializer.Deserialize<Vector3Data>(JsonSerializer.Serialize(val));
                                if (v3Data != null) convertedVal = v3Data.ToVector3();
                            }
                            else if (prop.PropertyType == typeof(Vector4))
                            {
                                var v4Data = JsonSerializer.Deserialize<Vector4Data>(JsonSerializer.Serialize(val));
                                if (v4Data != null) convertedVal = v4Data.ToVector4();
                            }
                            else
                            {
                                if (val is JsonElement je)
                                {
                                    if (je.ValueKind == JsonValueKind.String)
                                    {
                                        string strVal = je.GetString() ?? "";
                                        if (TryReadReferencePath(strVal, out string refPath, out bool isComp, out bool isIx, out bool byId))
                                        {
                                            _deferredReferences.Add(new DeferredReference
                                            {
                                                TargetObject = node,
                                                Property = prop,
                                                Path = refPath,
                                                IsByStableId = byId,
                                                IsComponent = isComp,
                                                IsInteraction = isIx
                                            });
                                            continue;
                                        }
                                    }

                                    if (prop.PropertyType == typeof(string)) convertedVal = je.GetString();
                                    else if (prop.PropertyType == typeof(bool)) convertedVal = je.GetBoolean();
                                    else if (prop.PropertyType == typeof(int)) convertedVal = je.GetInt32();
                                    else if (prop.PropertyType == typeof(float)) convertedVal = (float)je.GetDouble();
                                    else if (prop.PropertyType == typeof(double)) convertedVal = je.GetDouble();
                                    else convertedVal = JsonSerializer.Deserialize(je.GetRawText(), prop.PropertyType);
                                }
                                else
                                {
                                    convertedVal = Convert.ChangeType(val.ToString(), prop.PropertyType);
                                }
                            }

                            if (convertedVal != null)
                            {
                                prop.SetValue(node, convertedVal);
                            }
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[SceneSerializer] Warning: Failed to set property {prop.Name} on custom Node {data.Type}: {ex.Message}");
                        }
                    }
                }
            }

            if (node is TerrainData loadedTerrain)
                ApplyTerrainSceneProperties(loadedTerrain, data.Properties);

            foreach (var compData in data.Components)
            {
                // TerrainData already created its mesh + MaterialTerrain in the constructor.
                if (node is TerrainData &&
                    string.Equals(compData.Type, nameof(StaticMeshComponent), StringComparison.Ordinal))
                    continue;

                var comp = DeserializeComponent(compData);
                if (comp != null)
                {
                    node.AddComponent(comp);
                }
            }

            if (data.Interactions != null && data.Interactions.Count > 0)
            {
                foreach (var ixData in data.Interactions)
                {
                    var interaction = DeserializeInteraction(ixData);
                    if (interaction != null)
                        node.AddInteraction(interaction);

                    // Legacy: UseOnce used to live on NodeInteraction Properties — promote to the node.
                    if (ixData != null && GetPropBool(ixData.Properties, "UseOnce", false))
                        node.UseOnce = true;
                }
            }

            if (data.Logics != null && data.Logics.Count > 0)
            {
                foreach (var logicData in data.Logics)
                {
                    var logic = DeserializeLogic(logicData);
                    if (logic != null)
                        node.AddLogic(logic);
                }
            }

            if (data.Modifiers != null && data.Modifiers.Count > 0)
            {
                foreach (var modData in data.Modifiers)
                {
                    var modifier = DeserializeModifier(modData);
                    if (modifier != null)
                        node.AddModifierInternal(modifier);
                }
            }

            foreach (var childData in data.Children)
            {
                var child = DeserializeNode(childData);
                node.AddChild(child);
            }

            if (node is GameNode gameNode)
            {
                gameNode.IsPlayer = GetPropBool(data.Properties, "IsPlayer", gameNode.IsPlayer);
                data.Properties.TryGetValue("SkeletalMeshPath", out var skelPathObj);
                data.Properties.TryGetValue("StaticMeshPath", out var staticPathObj);
                data.Properties.TryGetValue("BlendSpacePath", out var blendPathObj);
                if (!string.IsNullOrWhiteSpace(skelPathObj?.ToString()) || !string.IsNullOrWhiteSpace(staticPathObj?.ToString()))
                    ReportNodeProgress(node.Name, "Loading mesh for");
                gameNode.ApplyScenePaths(
                    skelPathObj?.ToString(),
                    staticPathObj?.ToString(),
                    blendPathObj?.ToString());
                gameNode.RestoreAfterSceneLoad();
                gameNode.ApplyMeshRenderKinds(data.MeshRenderKinds);

                if (data.MeshAttachments != null && data.MeshAttachments.Count > 0)
                {
                    foreach (var att in data.MeshAttachments)
                    {
                        if (att?.Node == null)
                            continue;
                        var attached = DeserializeNode(att.Node);
                        gameNode.AttachUnderMeshRoot(att.ParentPath ?? "", attached);
                    }
                }
            }

            if (node.ProceduralPrimitive != ProceduralPrimitiveType.None)
                PrefabGen.RestoreProceduralMesh(node);

            ReportNodeLoaded(node.Name);
            return node;
        }

        private static NodeComponent? DeserializeComponent(ComponentData data)
        {
            try
            {
                switch (data.Type)
                {
                    case "StaticMeshComponent":
                        {
                            var comp = new StaticMeshComponent();
                            comp.IsEnabled = data.IsEnabled;

                            string modelPath = GetPropString(data.Properties, "ModelPath");
                            int meshIdx = GetPropInt(data.Properties, "MeshIndex");
                            bool hasCustomMaterial = GetPropBool(data.Properties, "HasCustomMaterial");
                            comp.GpuInstanceGridCount = Math.Max(1, GetPropInt(data.Properties, "GpuInstanceGridCount", 1));
                            float spacing = GetPropFloat(data.Properties, "GpuInstanceSpacing", 2.5f);
                            comp.GpuInstanceSpacing = spacing > 1e-4f ? spacing : 2.5f;

                            MaterialData? customMaterial = null;
                            if (data.Properties.TryGetValue("Material", out var matObj))
                            {
                                customMaterial = JsonSerializer.Deserialize<MaterialData>(JsonSerializer.Serialize(matObj));
                                if (!hasCustomMaterial)
                                    hasCustomMaterial = ShouldApplySerializedCustomMaterial(false, customMaterial);
                            }

                            ApplyMeshReference(comp, modelPath, meshIdx, hasCustomMaterial, customMaterial);
                            return comp;
                        }

                    case "SkeletalMeshComponent":
                        {
                            var comp = new SkeletalMeshComponent();
                            comp.IsEnabled = data.IsEnabled;

                            string modelPath = GetPropString(data.Properties, "ModelPath");
                            int meshIdx = GetPropInt(data.Properties, "MeshIndex");
                            bool hasCustomMaterial = GetPropBool(data.Properties, "HasCustomMaterial");

                            MaterialData? customMaterial = null;
                            if (data.Properties.TryGetValue("Material", out var matObj))
                            {
                                customMaterial = JsonSerializer.Deserialize<MaterialData>(JsonSerializer.Serialize(matObj));
                                if (!hasCustomMaterial)
                                    hasCustomMaterial = ShouldApplySerializedCustomMaterial(false, customMaterial);
                            }

                            ApplySkeletalMeshReference(comp, modelPath, meshIdx, hasCustomMaterial, customMaterial);
                            return comp;
                        }

                    case "CameraComponent":
                        {
                            var comp = new CameraComponent();
                            comp.IsEnabled = data.IsEnabled;
                            if (data.CameraSettings != null)
                                ApplyCameraSettings(comp, data.CameraSettings);
                            else
                                ApplyCameraSettingsFromProperties(comp, data.Properties);
                            return comp;
                        }

                    case "GameLight3D":
                        {
                            var comp = new GameLight3D();
                            comp.IsEnabled = data.IsEnabled;
                            if (data.Properties.TryGetValue("Type", out var typeVal) && Enum.TryParse<Light3DType>(typeVal.ToString(), out var lType))
                            {
                                comp.Type = lType;
                            }
                            
                            if (data.Properties.TryGetValue("Color", out var colorObj))
                            {
                                var colorData = JsonSerializer.Deserialize<Vector3Data>(JsonSerializer.Serialize(colorObj));
                                if (colorData != null) comp.Color = colorData.ToVector3();
                            }

                            comp.Intensity = GetPropFloat(data.Properties, "Intensity", 1.0f);
                            comp.Range = GetPropFloat(data.Properties, "Range", 10.0f);
                            // Load InnerAngle/OuterAngle; fall back to legacy SpotAngle if present
                            float legacySpotAngle = GetPropFloat(data.Properties, "SpotAngle", -1.0f);
                            comp.InnerAngle = GetPropFloat(data.Properties, "InnerAngle", legacySpotAngle > 0 ? legacySpotAngle * 0.6f : 25.0f);
                            comp.OuterAngle = GetPropFloat(data.Properties, "OuterAngle", legacySpotAngle > 0 ? legacySpotAngle : 35.0f);
                            comp.CastShadows = GetPropBool(data.Properties, "CastShadows", true);
                            comp.HasSpecular = GetPropBool(data.Properties, "HasSpecular", true);
                            comp.AmbientEnabled = GetPropBool(data.Properties, "AmbientEnabled", true);
                            if (data.Properties.TryGetValue("AmbientColor", out var ambientObj))
                            {
                                var ambientData = JsonSerializer.Deserialize<Vector3Data>(JsonSerializer.Serialize(ambientObj));
                                if (ambientData != null) comp.AmbientColor = ambientData.ToVector3();
                            }
                            if (data.Properties.TryGetValue("ShadowQuality", out var qualityObj))
                            {
                                string qualityName = qualityObj?.ToString() ?? "";
                                // Ultra was removed from the light. Saved scenes load as High.
                                if (qualityName.Equals("Ultra", StringComparison.OrdinalIgnoreCase))
                                    comp.ShadowQuality = LightShadowQuality.High;
                                else if (Enum.TryParse(qualityName, ignoreCase: true, out LightShadowQuality quality))
                                    comp.ShadowQuality = quality;
                                else
                                {
                                    int legacyRes = GetPropInt(data.Properties, "ShadowResolution", LightShadowQualityUtil.MidPixels);
                                    comp.ShadowResolution = legacyRes;
                                }
                            }
                            else
                            {
                                // Legacy scenes: snap stored pixel size to nearest quality tier (default Mid=2K).
                                int legacyRes = GetPropInt(data.Properties, "ShadowResolution", LightShadowQualityUtil.MidPixels);
                                comp.ShadowResolution = legacyRes;
                            }
                            comp.Smooth = GetPropBool(data.Properties, "Smooth", true);
                            if (data.Properties.TryGetValue("SoftShadowsQuality", out var softObj)
                                && Enum.TryParse(softObj?.ToString(), ignoreCase: true, out SoftShadowsQuality softQuality))
                                comp.SoftShadowsQuality = softQuality;
                            if (data.Properties.TryGetValue("Mobility", out var mobilityObj)
                                && Enum.TryParse(mobilityObj?.ToString(), ignoreCase: true, out LightMobility mobility))
                                comp.Mobility = mobility;
                            comp.ShadowBias = GetPropFloat(data.Properties, "ShadowBias", 0.005f);
                            comp.SourceRadius = GetPropFloat(data.Properties, "SourceRadius", 0.0f);
                            comp.EnableVolumetric = GetPropBool(data.Properties, "EnableVolumetric", true);
                            return comp;
                        }

                    case "WaterComponent":
                        {
                            var comp = new WaterComponent();
                            comp.IsEnabled = data.IsEnabled;
                            comp.Infinite = GetPropBool(data.Properties, "Infinite", false);
                            comp.Width = GetPropFloat(data.Properties, "Width", 2000.0f);
                            comp.Depth = GetPropFloat(data.Properties, "Depth", 2000.0f);
                            comp.Subdivisions = GetPropInt(data.Properties, "Subdivisions", 128);
                            string nrm = GetPropString(data.Properties, "NormalMapPath");
                            if (!string.IsNullOrWhiteSpace(nrm))
                                comp.NormalMapPath = nrm;
                            return comp;
                        }

                    case "AnimatorComponent":
                        {
                            var comp = new AnimatorComponent();
                            comp.IsEnabled = data.IsEnabled;
                            comp.CurrentAnimation = GetPropString(data.Properties, "CurrentAnimation");
                            return comp;
                        }

                    case "DecalComponent":
                        {
                            var comp = new DecalComponent();
                            comp.IsEnabled = data.IsEnabled;
                            comp.AlbedoPath = GetPropString(data.Properties, "AlbedoPath");
                            comp.NormalPath = GetPropString(data.Properties, "NormalPath");
                            comp.Size = GetPropFloat(data.Properties, "Size", DecalComponent.DefaultSize);
                            comp.Center = ReadPropVector3(data.Properties, "Center", Vector3.Zero);
                            comp.ProjectionNormal = ReadPropVector3(data.Properties, "ProjectionNormal", Vector3.UnitY);
                            comp.ProjectionTangent = ReadPropVector3(data.Properties, "ProjectionTangent", Vector3.UnitX);
                            comp.MeshPositions = GetPropFloatArray(data.Properties, "MeshPositions");
                            comp.MeshNormals = GetPropFloatArray(data.Properties, "MeshNormals");
                            comp.MeshUVs = GetPropFloatArray(data.Properties, "MeshUVs");
                            comp.MeshTangents = GetPropFloatArray(data.Properties, "MeshTangents");
                            comp.MeshIndices = GetPropIntArray(data.Properties, "MeshIndices");
                            return comp;
                        }

                    default:
                        {
                            // Prefer Resonance GameComponent when a matching .rl exists (e.g. UIComponent).
                            try
                            {
                                var session = VirtualEngine.Resonance.ResonanceSession.Current;
                                string className = data.Type;
                                if (string.Equals(className, "RlGameComponent", StringComparison.OrdinalIgnoreCase) &&
                                    data.Properties.TryGetValue("ClassName", out var cnObj) && cnObj != null)
                                    className = cnObj is JsonElement cje2 ? (cje2.GetString() ?? className) : (cnObj.ToString() ?? className);

                                if (!string.IsNullOrWhiteSpace(className) &&
                                    session.TryFindScriptForClass(className, out var rlPath, out _) &&
                                    session.IsRlClassOfKind(className, "GameComponent"))
                                {
                                    var rlComp = new RlGameComponent
                                    {
                                        ScriptPath = data.Properties.TryGetValue("ScriptPath", out var sp2) && sp2 != null
                                            ? (sp2 is JsonElement spe2 ? spe2.GetString() ?? rlPath : sp2.ToString() ?? rlPath)
                                            : rlPath,
                                        ClassName = className,
                                        IsEnabled = data.IsEnabled,
                                        Name = className
                                    };
                                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneSerializer] RL component '{className}' ({Path.GetFileName(rlComp.ScriptPath)})");
                                    return rlComp;
                                }
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine($"[SceneSerializer] RL component resolve failed for '{data.Type}': {ex.Message}");
                            }

                            // Try to resolve the type dynamically via ScriptManager or reflection
                             // Resolved types are cached by name. Only successful lookups are cached, so a script that
                             // is compiled later is still found on the next attempt.
                             Type? compType = ResolveComponentTypeCached(data.Type);
                             if (compType == null)
                             {
                                 string? source = ResourceManager.LoadVFileText(data.Type + ".cs");
                                 if (!string.IsNullOrEmpty(source))
                                 {
                                     Console.WriteLine($"[SceneSerializer] Component type '{data.Type}' not found in active assembly. Attempting on-the-fly compilation...");
                                     compType = Vivid3D.Scripting.ScriptManager.Instance.AddAndCompileSource(source, data.Type);
                                 }
                             }

                            if (compType != null && typeof(NodeComponent).IsAssignableFrom(compType))
                            {
                                var comp = (NodeComponent)Activator.CreateInstance(compType)!;
                                comp.IsEnabled = data.IsEnabled;

                                // Restore properties
                                var props = compType.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                                foreach (var prop in props)
                                {
                                    if (!prop.CanWrite) continue;
                                    if (data.Properties.TryGetValue(prop.Name, out var val) && val != null)
                                    {
                                        try
                                        {
                                            object? convertedVal = null;
                                            // Values from the scene file are already JsonElements: read them directly
                                            // instead of re-serialising them (the round trip was most of the load cost).
                                            if (prop.PropertyType == typeof(Vector2))
                                            {
                                                var v2Data = val is JsonElement e2 ? e2.Deserialize<Vector2Data>() : JsonSerializer.Deserialize<Vector2Data>(JsonSerializer.Serialize(val));
                                                if (v2Data != null) convertedVal = v2Data.ToVector2();
                                            }
                                            else if (prop.PropertyType == typeof(Vector3))
                                            {
                                                var v3Data = val is JsonElement e3 ? e3.Deserialize<Vector3Data>() : JsonSerializer.Deserialize<Vector3Data>(JsonSerializer.Serialize(val));
                                                if (v3Data != null) convertedVal = v3Data.ToVector3();
                                            }
                                            else if (prop.PropertyType == typeof(Vector4))
                                            {
                                                var v4Data = val is JsonElement e4 ? e4.Deserialize<Vector4Data>() : JsonSerializer.Deserialize<Vector4Data>(JsonSerializer.Serialize(val));
                                                if (v4Data != null) convertedVal = v4Data.ToVector4();
                                            }
                                            else
                                            {
                                                // Convert json elements or primitives
                                                if (val is JsonElement je)
                                                {
                                                    if (je.ValueKind == JsonValueKind.String)
                                                    {
                                                        string strVal = je.GetString() ?? "";
                                                        if (TryReadReferencePath(strVal, out string refPath, out bool isComp, out bool isIx, out bool byId))
                                                        {
                                                            _deferredReferences.Add(new DeferredReference
                                                            {
                                                                TargetObject = comp,
                                                                Property = prop,
                                                                Path = refPath,
                                                                IsByStableId = byId,
                                                                IsComponent = isComp,
                                                                IsInteraction = isIx
                                                            });
                                                            continue; // Skip setting immediately
                                                        }
                                                    }

                                                    if (prop.PropertyType == typeof(string)) convertedVal = je.GetString();
                                                    else if (prop.PropertyType == typeof(bool)) convertedVal = je.GetBoolean();
                                                    else if (prop.PropertyType == typeof(int)) convertedVal = je.GetInt32();
                                                    else if (prop.PropertyType == typeof(float)) convertedVal = (float)je.GetDouble();
                                                    else if (prop.PropertyType == typeof(double)) convertedVal = je.GetDouble();
                                                    else convertedVal = JsonSerializer.Deserialize(je.GetRawText(), prop.PropertyType);
                                                }
                                                else
                                                {
                                                    convertedVal = Convert.ChangeType(val.ToString(), prop.PropertyType);
                                                }
                                            }

                                            if (convertedVal != null)
                                            {
                                                prop.SetValue(comp, convertedVal);
                                            }
                                        }
                                        catch (Exception ex)
                                        {
                                            Console.WriteLine($"[SceneSerializer] Warning: Failed to set property {prop.Name} on {data.Type}: {ex.Message}");
                                        }
                                    }
                                }
                                return comp;
                            }
                            break;
                        }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SceneSerializer] Error deserializing component {data.Type}: {ex.Message}");
            }
            return null;
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Type> _componentTypeCache = new(StringComparer.Ordinal);

        /// <summary>Resolves a component type name the way the loader always has, caching successful results.</summary>
        private static Type? ResolveComponentTypeCached(string typeName)
        {
            if (_componentTypeCache.TryGetValue(typeName, out var cached))
                return cached;

            Type? compType = Vivid3D.Scripting.ScriptManager.Instance.GetScriptType(typeName);
            if (compType == null)
            {
                // Try fallback assembly type lookup (incl. engine Resonance bridges)
                compType = Type.GetType(typeName) ??
                           AppDomain.CurrentDomain.GetAssemblies()
                           .Select(a =>
                               a.GetType(typeName)
                               ?? a.GetType("Vivid3D.World." + typeName)
                               ?? a.GetType("VirtualEngine.Resonance." + typeName))
                           .FirstOrDefault(t => t != null);
            }
            if (compType != null)
                _componentTypeCache[typeName] = compType;
            return compType;
        }

        private static NodeInteraction? DeserializeInteraction(ComponentData data)
        {
            try
            {
                // Prefer Resonance NodeInteraction when a matching .rl exists.
                try
                {
                    var session = VirtualEngine.Resonance.ResonanceSession.Current;
                    string className = data.Type;
                    if (string.Equals(className, "RlNodeInteraction", StringComparison.OrdinalIgnoreCase) &&
                        data.Properties.TryGetValue("ClassName", out var cn) && cn != null)
                        className = cn is JsonElement cje ? (cje.GetString() ?? className) : (cn.ToString() ?? className);

                    if (!string.IsNullOrWhiteSpace(className) &&
                        session.TryFindScriptForClass(className, out var rlPath, out _) &&
                        session.IsRlClassOfKind(className, "NodeInteraction"))
                    {
                        var rlIx = new RlNodeInteraction
                        {
                            ScriptPath = data.Properties.TryGetValue("ScriptPath", out var sp) && sp != null
                                ? (sp is JsonElement spe ? spe.GetString() ?? rlPath : sp.ToString() ?? rlPath)
                                : rlPath,
                            ClassName = className,
                            IsActive = data.IsEnabled,
                            Name = className
                        };
                        if (data.Properties.TryGetValue("Name", out var nm) && nm != null)
                        {
                            string? ns = nm is JsonElement nje ? nje.GetString() : nm.ToString();
                            if (!string.IsNullOrEmpty(ns))
                                rlIx.Name = ns;
                        }
                        rlIx.ApplyScenePropertyBag(data.Properties);
                        rlIx.EnsureBound();
                        global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneSerializer] RL interaction '{className}' ({Path.GetFileName(rlIx.ScriptPath)})");
                        return rlIx;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[SceneSerializer] RL interaction resolve failed for '{data.Type}': {ex.Message}");
                }

                Type? ixType = Vivid3D.Scripting.ScriptManager.Instance.GetScriptType(data.Type);
                if (ixType == null)
                {
                    ixType = Type.GetType(data.Type) ??
                             AppDomain.CurrentDomain.GetAssemblies()
                             .Select(a => a.GetType(data.Type) ?? a.GetType("Vivid3D.World." + data.Type))
                             .FirstOrDefault(t => t != null);
                }
                if (ixType == null)
                {
                    string? source = ResourceManager.LoadVFileText(data.Type + ".cs");
                    if (!string.IsNullOrEmpty(source))
                    {
                        Console.WriteLine($"[SceneSerializer] Interaction type '{data.Type}' not found in active assembly. Attempting on-the-fly compilation...");
                        ixType = Vivid3D.Scripting.ScriptManager.Instance.AddAndCompileSource(source, data.Type);
                    }
                }

                if (ixType == null || !typeof(NodeInteraction).IsAssignableFrom(ixType))
                {
                    Console.WriteLine($"[SceneSerializer] Warning: Could not resolve NodeInteraction type '{data.Type}'.");
                    return null;
                }

                var interaction = (NodeInteraction)Activator.CreateInstance(ixType)!;
                interaction.IsActive = data.IsEnabled;

                if (data.Properties.TryGetValue("Name", out var nameVal) && nameVal != null)
                {
                    string? nameStr = nameVal is JsonElement nameJe ? nameJe.GetString() : nameVal.ToString();
                    if (!string.IsNullOrEmpty(nameStr))
                        interaction.Name = nameStr;
                }
                else
                {
                    interaction.Name = data.Type;
                }

                if (data.Properties.TryGetValue("IsActive", out var activeVal) && activeVal != null)
                {
                    if (activeVal is JsonElement activeJe
                        && (activeJe.ValueKind == JsonValueKind.True || activeJe.ValueKind == JsonValueKind.False))
                        interaction.IsActive = activeJe.GetBoolean();
                    else if (activeVal is bool b)
                        interaction.IsActive = b;
                    else if (bool.TryParse(activeVal.ToString(), out var parsedActive))
                        interaction.IsActive = parsedActive;
                }

                var props = ixType.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
                    .GroupBy(p => p.Name)
                    .Select(g => g.First());

                foreach (var prop in props)
                {
                    if (!prop.CanWrite) continue;
                    if (prop.Name == "Name" || prop.Name == "IsActive") continue;
                    if (prop.DeclaringType == typeof(GameObject)) continue;
                    if (prop.Name == nameof(NodeInteraction.Node)) continue;
                    if (!data.Properties.TryGetValue(prop.Name, out var val) || val == null) continue;

                    try
                    {
                        if (TryReadReferencePath(val, out string refPath, out bool isComponent, out bool isInteraction, out bool byId))
                        {
                            _deferredReferences.Add(new DeferredReference
                            {
                                TargetObject = interaction,
                                Property = prop,
                                Path = refPath,
                                IsByStableId = byId,
                                IsComponent = isComponent,
                                IsInteraction = isInteraction
                            });
                            continue;
                        }

                        object? convertedVal = null;
                        if (prop.PropertyType == typeof(Vector2))
                        {
                            var v2Data = JsonSerializer.Deserialize<Vector2Data>(JsonSerializer.Serialize(val));
                            if (v2Data != null) convertedVal = v2Data.ToVector2();
                        }
                        else if (prop.PropertyType == typeof(Vector3))
                        {
                            var v3Data = JsonSerializer.Deserialize<Vector3Data>(JsonSerializer.Serialize(val));
                            if (v3Data != null) convertedVal = v3Data.ToVector3();
                        }
                        else if (prop.PropertyType == typeof(Vector4))
                        {
                            var v4Data = JsonSerializer.Deserialize<Vector4Data>(JsonSerializer.Serialize(val));
                            if (v4Data != null) convertedVal = v4Data.ToVector4();
                        }
                        else if (prop.PropertyType.IsEnum)
                        {
                            string? enumStr = val is JsonElement eje
                                ? (eje.ValueKind == JsonValueKind.String ? eje.GetString() : eje.ToString())
                                : val.ToString();
                            if (!string.IsNullOrEmpty(enumStr))
                                convertedVal = Enum.Parse(prop.PropertyType, enumStr, true);
                        }
                        else if (val is JsonElement je)
                        {
                            if (prop.PropertyType == typeof(string)) convertedVal = je.GetString();
                            else if (prop.PropertyType == typeof(bool)) convertedVal = je.GetBoolean();
                            else if (prop.PropertyType == typeof(int)) convertedVal = je.GetInt32();
                            else if (prop.PropertyType == typeof(float)) convertedVal = (float)je.GetDouble();
                            else if (prop.PropertyType == typeof(double)) convertedVal = je.GetDouble();
                            else convertedVal = JsonSerializer.Deserialize(je.GetRawText(), prop.PropertyType);
                        }
                        else
                        {
                            convertedVal = Convert.ChangeType(val.ToString(), prop.PropertyType);
                        }

                        if (convertedVal != null)
                            prop.SetValue(interaction, convertedVal);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[SceneSerializer] Warning: Failed to set property {prop.Name} on interaction {data.Type}: {ex.Message}");
                    }
                }

                return interaction;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SceneSerializer] Error deserializing interaction {data.Type}: {ex.Message}");
                return null;
            }
        }

        private static NodeLogic? DeserializeLogic(ComponentData data)
        {
            try
            {
                Type? logicType = Vivid3D.Scripting.ScriptManager.Instance.GetScriptType(data.Type);
                if (logicType == null)
                {
                    logicType = Type.GetType(data.Type) ??
                             AppDomain.CurrentDomain.GetAssemblies()
                             .Select(a => a.GetType(data.Type) ?? a.GetType("Vivid3D.World." + data.Type))
                             .FirstOrDefault(t => t != null);
                }
                if (logicType == null)
                {
                    string? source = ResourceManager.LoadVFileText(data.Type + ".cs");
                    if (!string.IsNullOrEmpty(source))
                    {
                        Console.WriteLine($"[SceneSerializer] NodeLogic type '{data.Type}' not found in active assembly. Attempting on-the-fly compilation...");
                        logicType = Vivid3D.Scripting.ScriptManager.Instance.AddAndCompileSource(source, data.Type);
                    }
                }

                if (logicType == null || !typeof(NodeLogic).IsAssignableFrom(logicType))
                {
                    Console.WriteLine($"[SceneSerializer] Warning: Could not resolve NodeLogic type '{data.Type}'.");
                    return null;
                }

                var logic = (NodeLogic)Activator.CreateInstance(logicType)!;
                logic.IsActive = data.IsEnabled;

                if (data.Properties.TryGetValue("Name", out var nameVal) && nameVal != null)
                {
                    string? nameStr = nameVal is JsonElement nameJe ? nameJe.GetString() : nameVal.ToString();
                    if (!string.IsNullOrEmpty(nameStr))
                        logic.Name = nameStr;
                }
                else
                {
                    logic.Name = data.Type;
                }

                if (data.Properties.TryGetValue("IsActive", out var activeVal) && activeVal != null)
                {
                    if (activeVal is JsonElement activeJe
                        && (activeJe.ValueKind == JsonValueKind.True || activeJe.ValueKind == JsonValueKind.False))
                        logic.IsActive = activeJe.GetBoolean();
                    else if (activeVal is bool b)
                        logic.IsActive = b;
                    else if (bool.TryParse(activeVal.ToString(), out var parsedActive))
                        logic.IsActive = parsedActive;
                }

                var props = logicType.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
                    .GroupBy(p => p.Name)
                    .Select(g => g.First());

                foreach (var prop in props)
                {
                    if (!prop.CanWrite) continue;
                    if (prop.Name == "Name" || prop.Name == "IsActive") continue;
                    if (prop.DeclaringType == typeof(GameObject)) continue;
                    if (prop.DeclaringType == typeof(NodeLogic)) continue;
                    if (prop.Name == nameof(NodeLogic.Node) || prop.Name == nameof(NodeLogic.Owner)) continue;
                    if (!data.Properties.TryGetValue(prop.Name, out var val) || val == null) continue;

                    try
                    {
                        if (TryReadReferencePath(val, out string refPath, out bool isComponent, out bool isInteraction, out bool byId))
                        {
                            _deferredReferences.Add(new DeferredReference
                            {
                                TargetObject = logic,
                                Property = prop,
                                Path = refPath,
                                IsByStableId = byId,
                                IsComponent = isComponent,
                                IsInteraction = isInteraction
                            });
                            continue;
                        }

                        object? convertedVal = null;
                        if (prop.PropertyType == typeof(Vector2))
                        {
                            var v2Data = JsonSerializer.Deserialize<Vector2Data>(JsonSerializer.Serialize(val));
                            if (v2Data != null) convertedVal = v2Data.ToVector2();
                        }
                        else if (prop.PropertyType == typeof(Vector3))
                        {
                            var v3Data = JsonSerializer.Deserialize<Vector3Data>(JsonSerializer.Serialize(val));
                            if (v3Data != null) convertedVal = v3Data.ToVector3();
                        }
                        else if (prop.PropertyType == typeof(Vector4))
                        {
                            var v4Data = JsonSerializer.Deserialize<Vector4Data>(JsonSerializer.Serialize(val));
                            if (v4Data != null) convertedVal = v4Data.ToVector4();
                        }
                        else if (prop.PropertyType.IsEnum)
                        {
                            string? enumStr = val is JsonElement eje
                                ? (eje.ValueKind == JsonValueKind.String ? eje.GetString() : eje.ToString())
                                : val.ToString();
                            if (!string.IsNullOrEmpty(enumStr))
                                convertedVal = Enum.Parse(prop.PropertyType, enumStr, true);
                        }
                        else if (val is JsonElement je)
                        {
                            convertedVal = JsonSerializer.Deserialize(je.GetRawText(), prop.PropertyType);
                        }
                        else
                        {
                            convertedVal = Convert.ChangeType(val, prop.PropertyType);
                        }

                        if (convertedVal != null)
                            prop.SetValue(logic, convertedVal);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[SceneSerializer] Failed to set NodeLogic property '{prop.Name}' on {data.Type}: {ex.Message}");
                    }
                }

                return logic;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SceneSerializer] Error deserializing NodeLogic {data.Type}: {ex.Message}");
                return null;
            }
        }

        private static void ApplyMeshReference(
            StaticMeshComponent comp,
            string modelPath,
            int meshIdx,
            bool hasCustomMaterial,
            MaterialData? customMaterial)
        {
            comp.HasCustomMaterial = hasCustomMaterial;
            ApplySerializedCustomMaterial(comp, hasCustomMaterial, customMaterial);

            // Editor-created primitives (PrefabGen) have no ModelPath — mesh is rebuilt from
            // GraphNode.ProceduralPrimitive after components deserialize.
            if (string.IsNullOrEmpty(modelPath))
                return;

            comp.ModelPath = modelPath;
            comp.MeshIndex = meshIdx;

            if (IsV3dPath(modelPath))
            {
                if (V3dSceneLoader.TryGetMeshAssets(modelPath, meshIdx, out var mesh, out var defaultMaterial))
                {
                    comp.Mesh = mesh;
                    if (!hasCustomMaterial || comp.Material == null)
                        comp.Material = defaultMaterial ?? new MaterialPBR();
                }
                return;
            }

            var model = TryLoadModelForScene(modelPath);
            if (model == null || model.Meshes.Count == 0)
            {
                Console.WriteLine($"[SceneSerializer] Failed to resolve mesh '{modelPath}' for StaticMeshComponent.");
                return;
            }

            int validIdx = (meshIdx >= 0 && meshIdx < model.Meshes.Count) ? meshIdx : 0;
            comp.Mesh = model.Meshes[validIdx];
            if (!hasCustomMaterial || comp.Material == null)
                comp.Material = ResolveDefaultMaterialFromModel(model, validIdx) ?? new MaterialPBR();
        }

        /// <summary>
        /// Parallel-prewarm unique ModelPaths into the shared model cache (modern dependency fan-out).
        /// Scene StaticMesh instances then bind mesh/material handles without per-instance hierarchy clones.
        /// </summary>
        private static void PrewarmUniqueModels(List<NodeData> roots, SceneLoadOptions? options)
        {
            // Play soft-restore: mesh cache already warm — skip parallel Resolve (was seconds on NYBridge).
            if (options?.GraphOnly == true
                || options?.PreserveGpuResources == true
                || roots == null
                || roots.Count == 0)
                return;

            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CollectModelPaths(roots, paths);
            if (paths.Count == 0)
                return;

            var sw = Stopwatch.StartNew();
            var list = paths.ToList();
            Parallel.ForEach(
                list,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount) },
                path =>
                {
                    try { ResolveSharedModelForScene(path); }
                    catch (Exception ex)
                    {
                        global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneSerializer] Prewarm '{path}': {ex.Message}");
                    }
                });

            global::Vivid3D.Core.EngineDiagnostics.LogVerbose(
                $"[SceneSerializer] Prewarmed {list.Count} unique model(s) in {sw.Elapsed.TotalMilliseconds:F0}ms");
        }

        private static void CollectModelPaths(List<NodeData> nodes, HashSet<string> paths)
        {
            foreach (var node in nodes)
            {
                if (node.Components != null)
                {
                    foreach (var comp in node.Components)
                    {
                        if (comp?.Properties == null) continue;
                        if (!comp.Properties.TryGetValue("ModelPath", out var mp) || mp == null)
                            continue;
                        string path = mp is JsonElement je
                            ? (je.ValueKind == JsonValueKind.String ? je.GetString() ?? "" : je.ToString())
                            : mp.ToString() ?? "";
                        if (string.IsNullOrWhiteSpace(path) || IsV3dPath(path))
                            continue;
                        paths.Add(path);
                    }
                }

                if (node.Children != null && node.Children.Count > 0)
                    CollectModelPaths(node.Children, paths);

                if (node.MeshAttachments != null)
                {
                    foreach (var att in node.MeshAttachments)
                    {
                        if (att?.Node != null)
                            CollectModelPaths(new List<NodeData> { att.Node }, paths);
                    }
                }
            }
        }

        private static ImportedModel? TryLoadModelForScene(string modelPath)
            => ResolveSharedModelForScene(modelPath);

        private static ImportedModel? ResolveSharedModelForScene(string modelPath)
        {
            var model = ResourceManager.GetSharedModel(modelPath);
            if (model != null) return model;

            if (string.IsNullOrEmpty(_currentSceneDirectory))
                return TryProjectRelativeShared(modelPath);

            string sceneRelative = Path.Combine(_currentSceneDirectory, modelPath).Replace('\\', '/');
            model = ResourceManager.GetSharedModel(sceneRelative);
            if (model != null)
                return model;

            return TryProjectRelativeShared(modelPath);
        }

        private static ImportedModel? TryProjectRelativeShared(string modelPath)
        {
            if (string.IsNullOrEmpty(ProjectInfo.CurrentProjectPath))
                return null;
            string projectRelative = Path.Combine(ProjectInfo.CurrentProjectPath, modelPath).Replace('\\', '/');
            return ResourceManager.GetSharedModel(projectRelative);
        }

        private static void ApplySkeletalMeshReference(
            SkeletalMeshComponent comp,
            string modelPath,
            int meshIdx,
            bool hasCustomMaterial,
            MaterialData? customMaterial)
        {
            comp.HasCustomMaterial = hasCustomMaterial;
            ApplySerializedCustomMaterial(comp, hasCustomMaterial, customMaterial);

            if (string.IsNullOrEmpty(modelPath))
                return;

            comp.ModelPath = modelPath;
            comp.MeshIndex = meshIdx;

            if (IsV3dPath(modelPath))
            {
                Console.WriteLine($"[SceneSerializer] Warning: V3D skeletal mesh not supported for {modelPath}");
                return;
            }

            var model = TryLoadModelForScene(modelPath);
            if (model == null || model.Meshes.Count == 0)
            {
                Console.WriteLine($"[SceneSerializer] Failed to resolve skeletal mesh '{modelPath}'.");
                return;
            }

            int validIdx = (meshIdx >= 0 && meshIdx < model.Meshes.Count) ? meshIdx : 0;
            comp.Mesh = model.Meshes[validIdx];
            comp.Skeleton = model.Skeleton;
            if (!hasCustomMaterial || comp.Material == null)
                comp.Material = ResolveDefaultMaterialFromModel(model, validIdx) ?? new MaterialPBR();
            // ModelRoot / bone links are resolved from the placed scene hierarchy (see GameNode.RestoreAfterSceneLoad).
        }

        private static bool IsV3dPath(string modelPath) =>
            modelPath.EndsWith(".v3d", StringComparison.OrdinalIgnoreCase);

        private static Material? ResolveDefaultMaterialFromModel(ImportedModel model, int meshIndex)
        {
            if (meshIndex < 0 || meshIndex >= model.Meshes.Count)
                return null;

            var targetMesh = model.Meshes[meshIndex];
            return FindMaterialForMesh(model.RootNode, targetMesh);
        }

        private static Material? FindMaterialForMesh(GraphNode node, Mesh targetMesh)
        {
            foreach (var component in node.Components)
            {
                if (component is StaticMeshComponent sm && sm.Mesh == targetMesh)
                    return sm.Material;
                if (component is SkeletalMeshComponent sk && sk.Mesh == targetMesh)
                    return sk.Material;
            }

            foreach (var child in node.Children.OfType<GraphNode>())
            {
                var material = FindMaterialForMesh(child, targetMesh);
                if (material != null)
                    return material;
            }

            return null;
        }

        private static void ApplySerializedCustomMaterial(
            StaticMeshComponent comp,
            bool hasCustomMaterial,
            MaterialData? customMaterial)
        {
            if (!ShouldApplySerializedCustomMaterial(hasCustomMaterial, customMaterial))
                return;

            var material = DeserializeMaterial(customMaterial);
            if (material == null)
                return;

            // Assign first, then set the flag — Material setter must not wipe HasCustomMaterial.
            comp.Material = material;
            comp.HasCustomMaterial = true;
        }

        private static void ApplySerializedCustomMaterial(
            SkeletalMeshComponent comp,
            bool hasCustomMaterial,
            MaterialData? customMaterial)
        {
            if (!ShouldApplySerializedCustomMaterial(hasCustomMaterial, customMaterial))
                return;

            var material = DeserializeMaterial(customMaterial);
            if (material == null)
                return;

            comp.Material = material;
            comp.HasCustomMaterial = true;
        }

        private static Material? DeserializeMaterial(MaterialData? data)
        {
            if (data == null) return null;

            // Script / UserMaterial assets load by path. Inline PBR/Simple/Water use the fields below.
            bool isInlinePbrOrSimple =
                string.Equals(data.Type, "PBR", StringComparison.OrdinalIgnoreCase)
                || string.Equals(data.Type, "Simple", StringComparison.OrdinalIgnoreCase)
                || string.Equals(data.Type, "Water", StringComparison.OrdinalIgnoreCase);

            if (!isInlinePbrOrSimple && !string.IsNullOrEmpty(data.FilePath))
            {
                var loaded = ResourceManager.LoadMaterial(data.FilePath);
                if (loaded != null)
                    return loaded;
            }

            if (string.Equals(data.Type, "UserMaterial", StringComparison.OrdinalIgnoreCase))
                return null;

            if (data.Type == "PBR")
            {
                var mat = new MaterialPBR();
                mat.Name = data.Name ?? "MaterialPBR";
                if (data.AlbedoColor != null) mat.AlbedoColor = data.AlbedoColor.ToVector4();
                mat.Metallic = data.Metallic;
                mat.Roughness = data.Roughness;
                mat.AO = data.AO;
                if (data.EmissiveColor != null) mat.EmissiveColor = data.EmissiveColor.ToVector3();

                if (!string.IsNullOrEmpty(data.AlbedoMap)) mat.AlbedoMap = ResourceManager.LoadMaterialTexture(data.AlbedoMap);
                if (!string.IsNullOrEmpty(data.NormalMap)) mat.NormalMap = ResourceManager.LoadMaterialTexture(data.NormalMap);
                if (!string.IsNullOrEmpty(data.MetallicMap)) mat.MetallicMap = ResourceManager.LoadMaterialTexture(data.MetallicMap);
                if (!string.IsNullOrEmpty(data.RoughnessMap)) mat.RoughnessMap = ResourceManager.LoadMaterialTexture(data.RoughnessMap);
                if (!string.IsNullOrEmpty(data.AOMap)) mat.AOMap = ResourceManager.LoadMaterialTexture(data.AOMap);
                if (!string.IsNullOrEmpty(data.EmissiveMap)) mat.EmissiveMap = ResourceManager.LoadMaterialTexture(data.EmissiveMap);
                if (!string.IsNullOrEmpty(data.HeightMap)) mat.HeightMap = ResourceManager.LoadMaterialTexture(data.HeightMap);
                mat.Transparent = data.Transparent;
                mat.Opacity = data.Opacity;
                mat.AdditiveBlend = data.AdditiveBlend;

                return MaterialRegistry.GetOrRegister(mat);
            }
            else if (data.Type == "Simple")
            {
                var mat = new MaterialSimple();
                mat.Name = data.Name ?? "MaterialSimple";
                if (data.AlbedoColor != null) mat.Color = data.AlbedoColor.ToVector4();
                if (!string.IsNullOrEmpty(data.AlbedoMap)) mat.DiffuseTexture = ResourceManager.LoadMaterialTexture(data.AlbedoMap);
                if (!string.IsNullOrEmpty(data.NormalMap)) mat.NormalMap = ResourceManager.LoadMaterialTexture(data.NormalMap);

                return mat;
            }
            else if (data.Type == "Water")
            {
                var mat = new MaterialWater();
                mat.Name = data.Name ?? "MaterialWater";
                if (data.AlbedoColor != null) mat.AlbedoColor = data.AlbedoColor.ToVector4();
                mat.Metallic = data.Metallic;
                mat.Roughness = data.Roughness;
                if (!string.IsNullOrEmpty(data.NormalMap)) mat.NormalMap = ResourceManager.LoadMaterialTexture(data.NormalMap);

                return mat;
            }

            return null;
        }

        private static string GetPropString(Dictionary<string, object> props, string name)
        {
            if (props.TryGetValue(name, out var val) && val != null) return val.ToString() ?? "";
            return "";
        }

        private static int GetPropInt(Dictionary<string, object> props, string name, int def = 0)
        {
            if (props.TryGetValue(name, out var val) && val != null)
            {
                if (val is JsonElement je && je.ValueKind == JsonValueKind.Number) return je.GetInt32();
                if (int.TryParse(val.ToString(), out var res)) return res;
            }
            return def;
        }

        private static float GetPropFloat(Dictionary<string, object> props, string name, float def = 0.0f)
        {
            if (props.TryGetValue(name, out var val) && val != null)
            {
                if (val is JsonElement je && je.ValueKind == JsonValueKind.Number) return (float)je.GetDouble();
                if (float.TryParse(val.ToString(), out var res)) return res;
            }
            return def;
        }

        private static bool GetPropBool(Dictionary<string, object> props, string name, bool def = false)
        {
            if (props.TryGetValue(name, out var val) && val != null)
            {
                if (val is JsonElement je)
                {
                    if (je.ValueKind == JsonValueKind.True || je.ValueKind == JsonValueKind.False)
                        return je.GetBoolean();
                    if (je.ValueKind == JsonValueKind.Number && je.TryGetInt32(out int num))
                        return num != 0;
                    if (je.ValueKind == JsonValueKind.String && bool.TryParse(je.GetString(), out bool strBool))
                        return strBool;
                }
                if (val is bool b) return b;
                if (bool.TryParse(val.ToString(), out var res)) return res;
            }
            return def;
        }

        private static float[]? GetPropFloatArray(Dictionary<string, object> props, string name)
        {
            if (!props.TryGetValue(name, out var val) || val == null)
                return null;
            try
            {
                if (val is float[] fa) return fa;
                if (val is JsonElement je)
                    return JsonSerializer.Deserialize<float[]>(je.GetRawText());
                return JsonSerializer.Deserialize<float[]>(JsonSerializer.Serialize(val));
            }
            catch
            {
                return null;
            }
        }

        private static int[]? GetPropIntArray(Dictionary<string, object> props, string name)
        {
            if (!props.TryGetValue(name, out var val) || val == null)
                return null;
            try
            {
                if (val is int[] ia) return ia;
                if (val is JsonElement je)
                    return JsonSerializer.Deserialize<int[]>(je.GetRawText());
                return JsonSerializer.Deserialize<int[]>(JsonSerializer.Serialize(val));
            }
            catch
            {
                return null;
            }
        }

        private static Vector4Data SerializeRotationQuat(Matrix4 rotation)
        {
            Quaternion q = rotation.ExtractRotation();
            return new Vector4Data(new Vector4(q.X, q.Y, q.Z, q.W));
        }

        private static CameraComponentData SerializeCameraSettings(CameraComponent cam)
        {
            return new CameraComponentData
            {
                FieldOfView = cam.FieldOfView,
                NearPlane = cam.NearPlane,
                FarPlane = cam.FarPlane,
                AspectRatio = cam.AspectRatio,
                EnableDepthOfField = cam.EnableDepthOfField,
                FocusDistance = cam.FocusDistance,
                FocusRange = cam.FocusRange,
                MaxBlurSize = cam.MaxBlurSize,
                DoFIntensity = cam.DoFIntensity,
                DoFSampleCount = cam.DoFSampleCount
            };
        }

        private static void ApplyCameraSettings(CameraComponent cam, CameraComponentData data)
        {
            cam.FieldOfView = data.FieldOfView;
            cam.NearPlane = data.NearPlane;
            cam.FarPlane = data.FarPlane;
            cam.AspectRatio = data.AspectRatio;
            cam.EnableDepthOfField = data.EnableDepthOfField;
            cam.FocusDistance = data.FocusDistance;
            cam.FocusRange = data.FocusRange;
            cam.MaxBlurSize = data.MaxBlurSize;
            cam.DoFIntensity = data.DoFIntensity;
            cam.DoFSampleCount = data.DoFSampleCount;
        }

        private static void ApplyCameraSettingsFromProperties(CameraComponent cam, Dictionary<string, object> props)
        {
            cam.FieldOfView = GetPropFloat(props, "FieldOfView", 60.0f);
            cam.NearPlane = GetPropFloat(props, "NearPlane", 0.1f);
            cam.FarPlane = GetPropFloat(props, "FarPlane", 1000.0f);
            cam.AspectRatio = GetPropFloat(props, "AspectRatio", 1.77f);
            cam.EnableDepthOfField = GetPropBool(props, "EnableDepthOfField", false);
            cam.FocusDistance = GetPropFloat(props, "FocusDistance", 5.0f);
            cam.FocusRange = GetPropFloat(props, "FocusRange", 2.5f);
            cam.MaxBlurSize = GetPropFloat(props, "MaxBlurSize", 12.0f);
            cam.DoFIntensity = GetPropFloat(props, "DoFIntensity", 1.0f);
            cam.DoFSampleCount = GetPropInt(props, "DoFSampleCount", 32);
        }

        private static GameRenderer.MsaaQuality NormalizeMsaaQuality(int value) => value switch
        {
            2 => GameRenderer.MsaaQuality.X2,
            4 => GameRenderer.MsaaQuality.X4,
            8 => GameRenderer.MsaaQuality.X8,
            _ => GameRenderer.MsaaQuality.Off
        };
    }
}
