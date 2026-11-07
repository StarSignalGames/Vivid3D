using System;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Draw;
using Virtual3D.UI;
using Virtual3D.World;

namespace Virtual3D.Core
{
    /// <summary>
    /// Project-wide texture cook quality for 3D model maps.
    /// Divisor is applied to each dimension (Ultra=1, High=2, Mid=4, Low=8).
    /// </summary>
    public enum TextureQuality
    {
        Ultra = 0,
        High = 1,
        Mid = 2,
        Low = 3
    }

    /// <summary>
    /// Shader / material quality tier. Stored and selectable; runtime effect TBD.
    /// </summary>
    public enum ShaderQuality
    {
        High = 0,
        Mid = 1,
        Low = 2
    }

    /// <summary>
    /// Global cap / driver for traditional shadow-map resolution (Ultra=8K … Low=1K).
    /// Player Settings use this as the authoritative atlas size for all lights.
    /// </summary>
    public enum ShadowQuality
    {
        Ultra = 0,
        High = 1,
        Mid = 2,
        Low = 3
    }

    /// <summary>
    /// Per-tier directional CSM generation profile (atlas size, cascade layout, update policy).
    /// </summary>
    public readonly struct DirectionalShadowProfile
    {
        public DirectionalShadowProfile(
            int atlasPixels,
            int cascadeCount,
            float splitLambda,
            float cascade0MaxDistance,
            bool updateAllCascadesEveryFrame,
            float fitRadiusPadFraction,
            float fitRadiusPadTexels)
        {
            AtlasPixels = atlasPixels;
            CascadeCount = cascadeCount;
            SplitLambda = splitLambda;
            Cascade0MaxDistance = cascade0MaxDistance;
            UpdateAllCascadesEveryFrame = updateAllCascadesEveryFrame;
            FitRadiusPadFraction = fitRadiusPadFraction;
            FitRadiusPadTexels = fitRadiusPadTexels;
        }

        /// <summary>Full CSM atlas edge (each cascade tile is atlas/2).</summary>
        public int AtlasPixels { get; }
        public int CascadeCount { get; }
        /// <summary>PSSM blend toward logarithmic splits (higher = denser near field).</summary>
        public float SplitLambda { get; }
        /// <summary>Hard cap on cascade-0 far distance (meters) for contact density.</summary>
        public float Cascade0MaxDistance { get; }
        /// <summary>When true, rebuild every cascade each frame (no hybrid skip).</summary>
        public bool UpdateAllCascadesEveryFrame { get; }
        /// <summary>Extra ortho radius as a fraction of the fit sphere (PCF margin).</summary>
        public float FitRadiusPadFraction { get; }
        /// <summary>Extra ortho radius in cascade texels (PCF margin).</summary>
        public float FitRadiusPadTexels { get; }
    }

    /// <summary>
    /// Hardware MSAA sample count for 3D scene / GUI (matches <see cref="GameRenderer.MsaaQuality"/> values).
    /// </summary>
    public enum AntiAliasingQuality
    {
        Off = 0,
        X2 = 2,
        X4 = 4,
        X8 = 8
    }

    /// <summary>
    /// Temporal / spatial upscaler (maps to <see cref="GameRenderer.UpScalingType"/>).
    /// </summary>
    public enum AiScalingMode
    {
        None = 0,
        FSR3 = 1,
        /// <summary>Built-in temporal super-resolution (TSR3).</summary>
        TSR = 2
    }

    /// <summary>Quality tier for bloom / lens flare post effects.</summary>
    public enum PostEffectQuality
    {
        Off = 0,
        High = 1,
        Mid = 2,
        Low = 3
    }

    /// <summary>
    /// Named graphics bundle for Settings. <see cref="Custom"/> means the user mixed options
    /// (or never picked a named tier). Resolution is never changed by a preset.
    /// </summary>
    public enum GraphicsPreset
    {
        Ultra = 0,
        High = 1,
        Mid = 2,
        Low = 3,
        Custom = 4
    }

    /// <summary>
    /// GPU limits snapped at device init. Settings greys out tiers the device cannot allocate.
    /// </summary>
    public static class GpuGraphicsCaps
    {
        /// <summary>True after <see cref="CaptureFromVulkan"/> (or DX12) has run.</summary>
        public static bool IsCaptured { get; private set; }

        public static uint MaxImageDimension2D { get; private set; } = 16384;
        public static uint MaxImageDimensionCube { get; private set; } = 16384;
        /// <summary>Largest DEVICE_LOCAL heap size in bytes (VRAM budget proxy).</summary>
        public static ulong DeviceLocalHeapBytes { get; private set; } = ulong.MaxValue;
        /// <summary>Bit mask of supported MSAA sample counts (same as <see cref="GameRenderer.SupportedMsaaSampleMask"/>).</summary>
        public static int MsaaSampleMask { get; private set; } = 1 | 2 | 4 | 8;

        public static void CaptureFromVulkan(
            uint maxImageDimension2D,
            uint maxImageDimensionCube,
            ulong deviceLocalHeapBytes,
            int msaaSampleMask)
        {
            MaxImageDimension2D = Math.Max(64u, maxImageDimension2D);
            MaxImageDimensionCube = Math.Max(64u, maxImageDimensionCube);
            DeviceLocalHeapBytes = deviceLocalHeapBytes;
            MsaaSampleMask = msaaSampleMask <= 0 ? 1 : msaaSampleMask;
            IsCaptured = true;
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose(
                $"[GpuGraphicsCaps] 2D={MaxImageDimension2D}, Cube={MaxImageDimensionCube}, " +
                $"DeviceLocal={DeviceLocalHeapBytes / (1024ul * 1024ul)} MiB, MSAA=0x{MsaaSampleMask:X}, " +
                $"Ultra→ dir={ResolvedDirectionalPixels(ShadowQuality.Ultra)} " +
                $"point={ResolvedPointCubePixels(ShadowQuality.Ultra)} " +
                $"spot={ResolvedSpotPixels(ShadowQuality.Ultra)}");
        }

        /// <summary>
        /// Whether Settings <paramref name="quality"/> can run its <b>directional</b> atlas target.
        /// Point / spot sizes clamp independently to GPU cube/2D limits — a GPU that cannot
        /// do 8K cubemaps can still pick Ultra for an 8K directional CSM atlas.
        /// </summary>
        public static bool SupportsShadowQuality(ShadowQuality quality)
        {
            int dirTarget = EngineSettings.ToShadowPixels(quality);
            // Tier is available when the GPU can create the directional atlas at that size.
            if (MaxImageDimension2D < (uint)dirTarget)
                return false;

            ulong estimate = EstimateShadowFootprintBytes(quality);
            // Need headroom for the rest of the frame (textures, G-buffers, IBL).
            if (DeviceLocalHeapBytes != ulong.MaxValue && DeviceLocalHeapBytes < estimate * 3ul)
                return false;

            // Point cube must be able to allocate at least Retro (512) faces.
            if (ClampCubeFacePixels(LightShadowQualityUtil.RetroPixels) < LightShadowQualityUtil.RetroPixels)
                return false;

            return true;
        }

        public static ShadowQuality HighestSupportedShadowQuality()
        {
            foreach (ShadowQuality q in new[]
                     { ShadowQuality.Ultra, ShadowQuality.High, ShadowQuality.Mid, ShadowQuality.Low })
            {
                if (SupportsShadowQuality(q))
                    return q;
            }
            return ShadowQuality.Low;
        }

        public static bool SupportsAntiAliasing(AntiAliasingQuality quality)
        {
            if (quality == AntiAliasingQuality.Off)
                return true;
            int samples = (int)quality;
            int mask = IsCaptured ? MsaaSampleMask : GameRenderer.SupportedMsaaSampleMask;
            return samples > 0 && (mask & samples) == samples;
        }

        /// <summary>
        /// Named presets that pull Ultra shadows / 8x MSAA are only available when the GPU
        /// can run every option the preset would set.
        /// </summary>
        public static bool SupportsGraphicsPreset(GraphicsPreset preset)
        {
            if (preset == GraphicsPreset.Custom)
                return true;
            EngineSettings.GraphicsPresetSnapshot snap = EngineSettings.GetPresetSnapshot(preset);
            if (!SupportsShadowQuality(snap.ShadowQuality))
                return false;
            if (!SupportsAntiAliasing(snap.SceneAntiAliasing))
                return false;
            if (!SupportsAntiAliasing(snap.GuiAntiAliasing))
                return false;
            return true;
        }

        /// <summary>
        /// Directional / spot 2D edge size clamped to <see cref="MaxImageDimension2D"/>.
        /// </summary>
        public static int ClampShadowMap2DPixels(int requested)
        {
            int capped = Math.Min(Math.Max(requested, LightShadowQualityUtil.RetroPixels), (int)MaxImageDimension2D);
            return FloorShadowTier(capped);
        }

        /// <summary>
        /// Point cubemap face size clamped to <see cref="MaxImageDimensionCube"/> and a soft
        /// VRAM-safe max (never 8K six-face cubes — those blow up VRAM even when the limit allows it).
        /// </summary>
        public static int ClampCubeFacePixels(int requested)
        {
            int softMax = SoftMaxCubeFacePixels();
            int gpuMax = (int)Math.Min(MaxImageDimensionCube, (uint)softMax);
            int capped = Math.Min(Math.Max(requested, LightShadowQualityUtil.RetroPixels), gpuMax);
            return FloorShadowTier(capped);
        }

        /// <summary>
        /// Soft ceiling for traditional point-shadow cube faces. Scales with DEVICE_LOCAL heap
        /// but never reaches Ultra (8K) — six faces × color+depth is not practical.
        /// </summary>
        public static int SoftMaxCubeFacePixels()
        {
            // Prefer 4K so per-light High is actually denser than Mid. Unknown caps /
            // ≥4 GiB DEVICE_LOCAL → 4K; smaller heaps stay at 2K.
            if (DeviceLocalHeapBytes == ulong.MaxValue)
                return LightShadowQualityUtil.HighPixels;
            const ulong fourGiB = 4ul * 1024ul * 1024ul * 1024ul;
            return DeviceLocalHeapBytes >= fourGiB
                ? LightShadowQualityUtil.HighPixels
                : LightShadowQualityUtil.MidPixels;
        }

        /// <summary>Snap down to the nearest quality tier pixel size (Ultra…Retro).</summary>
        public static int FloorShadowTier(int pixels)
        {
            if (pixels >= LightShadowQualityUtil.UltraPixels) return LightShadowQualityUtil.UltraPixels;
            if (pixels >= LightShadowQualityUtil.HighPixels) return LightShadowQualityUtil.HighPixels;
            if (pixels >= LightShadowQualityUtil.MidPixels) return LightShadowQualityUtil.MidPixels;
            if (pixels >= LightShadowQualityUtil.LowPixels) return LightShadowQualityUtil.LowPixels;
            return LightShadowQualityUtil.RetroPixels;
        }

        /// <summary>Resolved directional atlas size for a Settings tier on this GPU.</summary>
        public static int ResolvedDirectionalPixels(ShadowQuality quality) =>
            ClampShadowMap2DPixels(EngineSettings.ToShadowPixels(quality));

        /// <summary>Resolved point cube face size for a Settings tier on this GPU.</summary>
        public static int ResolvedPointCubePixels(ShadowQuality quality) =>
            ClampCubeFacePixels(EngineSettings.ToPointShadowPixels(quality));

        /// <summary>Resolved spot / 2D map size for a Settings tier on this GPU.</summary>
        public static int ResolvedSpotPixels(ShadowQuality quality) =>
            ClampShadowMap2DPixels(EngineSettings.ToSpotShadowPixels(quality));

        /// <summary>Rough DEVICE_LOCAL bytes for one directional atlas + one point cube (depth+color) + one spot map.</summary>
        public static ulong EstimateShadowFootprintBytes(ShadowQuality quality)
        {
            int dir = ResolvedDirectionalPixels(quality);
            int point = ResolvedPointCubePixels(quality);
            int spot = ResolvedSpotPixels(quality);
            ulong dirBytes = (ulong)dir * (ulong)dir * 4ul;
            // Point traditional path often allocates depth + color transmittance cubes (6 faces each).
            ulong pointBytes = (ulong)point * (ulong)point * 4ul * 6ul * 2ul;
            ulong spotBytes = (ulong)spot * (ulong)spot * 4ul;
            return dirBytes + pointBytes + spotBytes;
        }
    }

    /// <summary>
    /// Project-wide engine settings stored as <c>engineSettings.json</c> in the project root.
    /// Packed into content builds and loaded from disk or VFS at runtime.
    /// </summary>
    public sealed class EngineSettings
    {
        public const string FileName = "engineSettings.json";

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
        };

        /// <summary>Common display sizes for the Settings / GamePlayer resolution picker.</summary>
        public static readonly (int Width, int Height)[] ResolutionPresets =
        {
            (1280, 720),
            (1600, 900),
            (1920, 1080),
            (2560, 1440),
            (3840, 2160)
        };

        /// <summary>
        /// Internal render-scale presets when AI Scaling is on (Native / Quality / Balanced / Performance / Ultra Performance).
        /// </summary>
        public static readonly float[] RenderScalePresets =
        {
            1.00f,
            0.77f,
            0.67f,
            0.59f,
            0.50f
        };

        private static bool _suppressNotify;

        /// <summary>Mutable singleton for the active project (properties editor binds here).</summary>
        public static EngineSettings Current { get; } = new();

        /// <summary>Raised after a user-facing property change is saved (not during <see cref="Load"/>).</summary>
        public static event Action? Changed;

        /// <summary>
        /// When true, <see cref="Changed"/> listeners must not rebuild textures synchronously.
        /// Settings Apply owns the chunked rebuild so progress can track each asset.
        /// </summary>
        public static bool SuppressTextureRebuildOnChanged { get; set; }

        private GraphicsPreset _graphicsPreset = GraphicsPreset.Custom;
        private TextureQuality _textureQuality = TextureQuality.Ultra;
        private ShaderQuality _shaderQuality = ShaderQuality.High;
        private ShadowQuality _shadowQuality = ShadowQuality.Ultra;
        private AntiAliasingQuality _sceneAntiAliasing = AntiAliasingQuality.Off;
        private AntiAliasingQuality _guiAntiAliasing = AntiAliasingQuality.Off;
        private AiScalingMode _aiScaling = AiScalingMode.None;
        private float _renderScale = 0.67f;
        private PostEffectQuality _bloomQuality = PostEffectQuality.Mid;
        private PostEffectQuality _lensFlareQuality = PostEffectQuality.Mid;
        private bool _volumetricLighting;
        private int _resolutionWidth = 1920;
        private int _resolutionHeight = 1080;
        private bool _fullscreen = true;
        private bool _multiThreadedGraphUpdate;
        private bool _multiThreadedRender;
        private GameRenderer.InstanceCullMode _instanceCullMode = GameRenderer.InstanceCullMode.GpuBvhCull;
        private bool _enableOcclusionCulling = true;
        private bool _softShadowUmbraFloor;
        private bool _shadowBudgetEnabled;
        private int _shadowBudgetMaxLights = 3;
        private int _shadowBudgetMaxSpotLights = 3;
        private bool _guiProfile;
        private bool _presentUncapped;
        private bool _playHud = true;
        private string _hudHidden = "";

        /// <summary>
        /// True when a HUD element is listed in Engine settings → Diagnostics → Hidden HUD elements.
        /// Diagnostic only: hidden elements are not drawn, but their scripts still update.
        /// </summary>
        public static bool HudElementHidden(string? name)
        {
            var list = Current?._hudHidden;
            if (string.IsNullOrEmpty(list) || string.IsNullOrEmpty(name))
                return false;
            foreach (var part in list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (string.Equals(part, name, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        /// <summary>True when the GUI frame profiler is enabled (Engine settings → Diagnostics).</summary>
        public static bool GuiProfileEnabled => Current != null && Current._guiProfile;

        /// <summary>True when the swapchain presents without waiting for the display (Engine settings → Graphics). Off by default.</summary>
        public static bool PresentUncappedEnabled => Current != null && Current._presentUncapped;


        /// <summary>True when the play HUD should be drawn (Engine settings → Diagnostics). Defaults to on.</summary>
        public static bool PlayHudEnabled => Current == null || Current._playHud;

        [ShowInEditor]
        [Category("Graphics")]
        [DisplayName("Graphics Preset")]
        [Description("Ultra / High / Mid / Low apply a full quality bundle. Custom = mixed or user-tuned options (default). Resolution is never changed by a preset.")]
        public GraphicsPreset GraphicsPreset
        {
            get => _graphicsPreset;
            set
            {
                if (_graphicsPreset == value)
                    return;
                if (value == GraphicsPreset.Custom)
                {
                    _graphicsPreset = GraphicsPreset.Custom;
                    NotifyChanged();
                    return;
                }
                ApplyGraphicsPreset(value);
            }
        }

        [ShowInEditor]
        [Category("Display")]
        [DisplayName("Resolution Width")]
        [Description("Window client width. Applied only in standalone GamePlayer builds (not inside the editor / Test Project).")]
        public int ResolutionWidth
        {
            get => _resolutionWidth;
            set
            {
                int w = Math.Max(320, value);
                if (_resolutionWidth == w)
                    return;
                _resolutionWidth = w;
                NotifyChanged();
            }
        }

        [ShowInEditor]
        [Category("Display")]
        [DisplayName("Resolution Height")]
        [Description("Window client height. Applied only in standalone GamePlayer builds (not inside the editor / Test Project).")]
        public int ResolutionHeight
        {
            get => _resolutionHeight;
            set
            {
                int h = Math.Max(240, value);
                if (_resolutionHeight == h)
                    return;
                _resolutionHeight = h;
                NotifyChanged();
            }
        }

        [ShowInEditor]
        [Category("Display")]
        [DisplayName("Fullscreen")]
        [Description("Standalone GamePlayer starts fullscreen when true (Settings app / engineSettings.json). CLI -windowed / -fullscreen overrides.")]
        public bool Fullscreen
        {
            get => _fullscreen;
            set
            {
                if (_fullscreen == value)
                    return;
                _fullscreen = value;
                NotifyChanged();
            }
        }

        [ShowInEditor]
        [Category("Textures")]
        [DisplayName("Texture Quality")]
        [Description("Downscales 3D model textures on import. Ultra keeps the original size; High/Mid/Low divide each dimension by 2/4/8.")]
        public TextureQuality TextureQuality
        {
            get => _textureQuality;
            set
            {
                if (_textureQuality == value)
                    return;
                _textureQuality = value;
                NotifyChanged();
            }
        }

        [ShowInEditor]
        [Category("Shaders")]
        [DisplayName("Shader Quality")]
        [Description("Shader / material quality tier (High / Mid / Low). Stored for now; runtime effect not wired yet.")]
        public ShaderQuality ShaderQuality
        {
            get => _shaderQuality;
            set
            {
                if (_shaderQuality == value)
                    return;
                _shaderQuality = value;
                NotifyChanged();
            }
        }

        [ShowInEditor]
        [Category("Shadows")]
        [DisplayName("Shadow Quality")]
        [Description("Authoritative traditional shadow-map size and directional CSM profile (Ultra=8K atlas / densest cascades … Low=1K / 2 cascades).")]
        public ShadowQuality ShadowQuality
        {
            get => _shadowQuality;
            set
            {
                ShadowQuality next = GpuGraphicsCaps.SupportsShadowQuality(value)
                    ? value
                    : GpuGraphicsCaps.HighestSupportedShadowQuality();
                if (_shadowQuality == next)
                    return;
                _shadowQuality = next;
                NotifyChanged();
            }
        }

        [ShowInEditor]
        [Category("Anti-Aliasing")]
        [DisplayName("3D Anti-Aliasing")]
        [Description("Hardware MSAA on the 3D vis-buffer path (Off / 2x / 4x / 8x). Same as Render Settings → Scene MSAA.")]
        public AntiAliasingQuality SceneAntiAliasing
        {
            get => _sceneAntiAliasing;
            set
            {
                AntiAliasingQuality next = GpuGraphicsCaps.SupportsAntiAliasing(value)
                    ? value
                    : ClampAaToSupported(value);
                if (_sceneAntiAliasing == next)
                    return;
                _sceneAntiAliasing = next;
                NotifyChanged();
            }
        }

        [ShowInEditor]
        [Category("Anti-Aliasing")]
        [DisplayName("GUI Anti-Aliasing")]
        [Description("Hardware MSAA for game GUI chrome (Off / 2x / 4x / 8x). Same as Render Settings → Game GUI MSAA.")]
        public AntiAliasingQuality GuiAntiAliasing
        {
            get => _guiAntiAliasing;
            set
            {
                AntiAliasingQuality next = GpuGraphicsCaps.SupportsAntiAliasing(value)
                    ? value
                    : ClampAaToSupported(value);
                if (_guiAntiAliasing == next)
                    return;
                _guiAntiAliasing = next;
                NotifyChanged();
            }
        }

        [ShowInEditor]
        [Category("Upscaling")]
        [DisplayName("AI Scaling")]
        [Description("None = native resolution. FSR3 = AMD FidelityFX. TSR = built-in temporal super-resolution.")]
        public AiScalingMode AiScaling
        {
            get => _aiScaling;
            set
            {
                if (_aiScaling == value)
                    return;
                _aiScaling = value;
                NotifyChanged();
            }
        }

        [ShowInEditor]
        [Category("Upscaling")]
        [DisplayName("Render Scale")]
        [Description("Internal 3D render scale before upscaling (0.25–2). Ignored when AI Scaling is None (forced to 1).")]
        [Range(0.25f, 2f)]
        public float RenderScale
        {
            get => _renderScale;
            set
            {
                float s = Math.Clamp(value, 0.25f, 2f);
                if (Math.Abs(_renderScale - s) < 0.0001f)
                    return;
                _renderScale = s;
                NotifyChanged();
            }
        }

        [ShowInEditor]
        [Category("Post Processing")]
        [DisplayName("Bloom")]
        [Description("Bloom quality (Off / High / Mid / Low). Scales BloomPostProcess and emissive bloom.")]
        public PostEffectQuality BloomQuality
        {
            get => _bloomQuality;
            set
            {
                if (_bloomQuality == value)
                    return;
                _bloomQuality = value;
                NotifyChanged();
                ApplyPostProcessing();
            }
        }

        [ShowInEditor]
        [Category("Post Processing")]
        [DisplayName("Lens Flare")]
        [Description("Lens flare quality (Off / High / Mid / Low). Scales LensFlarePostProcess.")]
        public PostEffectQuality LensFlareQuality
        {
            get => _lensFlareQuality;
            set
            {
                if (_lensFlareQuality == value)
                    return;
                _lensFlareQuality = value;
                NotifyChanged();
                ApplyPostProcessing();
            }
        }

        [ShowInEditor]
        [Category("Post Processing")]
        [DisplayName("Volumetric Lighting")]
        [Description("Froxel volumetric fog / light shafts (GameRenderer.EnableVolumetricFog).")]
        public bool VolumetricLighting
        {
            get => _volumetricLighting;
            set
            {
                if (_volumetricLighting == value)
                    return;
                _volumetricLighting = value;
                NotifyChanged();
                ApplyPostProcessing();
            }
        }

        [ShowInEditor]
        [Category("Performance")]
        [DisplayName("Multi-Threaded Graph Update")]
        [Description("When on, Play scene-graph Update / world transforms / interactions fan out across EngineJobSystem workers (sibling batches; nested walks stay serial). Physics body sync stays single-threaded. Off = previous single-threaded walks (default).")]
        public bool MultiThreadedGraphUpdate
        {
            get => _multiThreadedGraphUpdate;
            set
            {
                if (_multiThreadedGraphUpdate == value)
                    return;
                _multiThreadedGraphUpdate = value;
                NotifyChanged();
            }
        }

        [ShowInEditor]
        [Category("Performance")]
        [DisplayName("Multi-Threaded Render")]
        [Description("When on, ECS dirty/cull, BakeToECS refresh, bone matrix compute, resolve transform patches (classic+no-cull DAG), VSM caster cull, and early-shadow CB recording use EngineJobSystem workers. Off = previous serial CPU prep / record (default).")]
        public bool MultiThreadedRender
        {
            get => _multiThreadedRender;
            set
            {
                if (_multiThreadedRender == value)
                    return;
                _multiThreadedRender = value;
                NotifyChanged();
            }
        }

        [ShowInEditor]
        [Category("Culling")]
        [DisplayName("Instance Cull Mode")]
        [Description("Cpu No Cull: CPU fills indirect draws. Instance Cull: flat GPU instance_cull + Hi-Z. Gpu Bvh Cull: hierarchical BVH compute + indirect count (default).")]
        public GameRenderer.InstanceCullMode InstanceCullMode
        {
            get => _instanceCullMode;
            set
            {
                if (_instanceCullMode == value)
                    return;
                _instanceCullMode = value;
                // Persist only — do not NotifyChanged (that rebuilds textures / invalidates
                // RTs and races UI Draw2D samplers). CullMode notifies resolve rebuild.
                GameRenderer.CullMode = value;
                if (!_suppressNotify)
                    Save();
            }
        }

        [ShowInEditor]
        [Category("Culling")]
        [DisplayName("Enable GPU BVH Cull")]
        [Description("Shortcut for Instance Cull Mode = Gpu Bvh Cull. Off switches to flat GPU Instance Cull (or Cpu No Cull if GPU cull was already off).")]
        public bool EnableGpuBvhCull
        {
            get => _instanceCullMode == GameRenderer.InstanceCullMode.GpuBvhCull;
            set
            {
                var next = value
                    ? GameRenderer.InstanceCullMode.GpuBvhCull
                    : (_instanceCullMode == GameRenderer.InstanceCullMode.CpuNoCull
                        ? GameRenderer.InstanceCullMode.CpuNoCull
                        : GameRenderer.InstanceCullMode.InstanceCull);
                if (_instanceCullMode == next)
                    return;
                _instanceCullMode = next;
                GameRenderer.CullMode = next;
                if (!_suppressNotify)
                    Save();
            }
        }

        [ShowInEditor]
        [Category("Culling")]
        [DisplayName("Occlusion Culling")]
        [Description("Prev-frame Hi-Z occlusion. Disable to test disappearing meshes when moving the camera.")]
        public bool EnableOcclusionCulling
        {
            get => _enableOcclusionCulling;
            set
            {
                if (_enableOcclusionCulling == value)
                    return;
                _enableOcclusionCulling = value;
                GameRenderer.EnableOcclusionCulling = value;
                if (!_suppressNotify)
                    Save();
            }
        }

        [ShowInEditor]
        [Category("Diagnostics")]
        [DisplayName("Play HUD")]
        [Description("Draws the in-game HUD during play. Turn off to compare frame rate with and without it.")]
        public bool PlayHud
        {
            get => _playHud;
            set
            {
                if (_playHud == value)
                    return;
                _playHud = value;
                if (!_suppressNotify)
                    Save();
            }
        }

        [ShowInEditor]
        [Category("Diagnostics")]
        [DisplayName("Hidden HUD elements")]
        [Description("Comma-separated HUD element names not to draw during play (e.g. HudRadar,QuickSlots). Diagnostic only.")]
        public string HudHidden
        {
            get => _hudHidden;
            set
            {
                value ??= "";
                if (_hudHidden == value)
                    return;
                _hudHidden = value;
                if (!_suppressNotify)
                    Save();
            }
        }

        [ShowInEditor]
        [Category("Graphics")]
        [DisplayName("Uncapped present")]
        [Description("Present without waiting for the display refresh (immediate or mailbox). Frame rate is no longer tied to vsync. Takes effect when the swapchain is next created.")]
        public bool PresentUncapped
        {
            get => _presentUncapped;
            set
            {
                if (_presentUncapped == value)
                    return;
                _presentUncapped = value;
                Virtual3D.Vulkan.VulkanSwapchain.PreferUncappedPresent = value;
                if (!_suppressNotify)
                    Save();
            }
        }

        [ShowInEditor]
        [Category("Diagnostics")]
        [DisplayName("GUI Profiler")]
        [Description("Prints HUD/menu timing every 300 frames to the console: build time, draw flushes, and fps.")]
        public bool GuiProfile
        {
            get => _guiProfile;
            set
            {
                if (_guiProfile == value)
                    return;
                _guiProfile = value;
                if (!_suppressNotify)
                    Save();
            }
        }

        [ShowInEditor]
        [Category("Lighting")]
        [DisplayName("Soft Shadow Umbra Floor")]
        [Description("When on, deep cast shadows keep ~12% of the light. Off (default) = fully black umbras.")]
        public bool SoftShadowUmbraFloor
        {
            get => _softShadowUmbraFloor;
            set
            {
                if (_softShadowUmbraFloor == value)
                    return;
                _softShadowUmbraFloor = value;
                GameRenderer.SoftShadowUmbraFloor = value;
                if (!_suppressNotify)
                    Save();
            }
        }

        [ShowInEditor]
        [Category("Budget")]
        [DisplayName("Shadow Light Budget")]
        [Description("When on, point-light shadows come from a fixed pool of cube maps (Max Shadow Lights). The closest / brightest lights to the camera get a slot; the rest cast no shadows. Off = one cube per shadow-casting light (default).")]
        public bool ShadowBudgetEnabled
        {
            get => _shadowBudgetEnabled;
            set
            {
                if (_shadowBudgetEnabled == value)
                    return;
                _shadowBudgetEnabled = value;
                if (!_suppressNotify)
                    Save();
                NotifyChanged();
            }
        }

        [ShowInEditor]
        [Category("Budget")]
        [DisplayName("Max Shadow Lights")]
        [Description("Number of point-light shadow cube maps allocated when Shadow Light Budget is on. Each cube is allocated once and reused; more slots = more VRAM.")]
        public int ShadowBudgetMaxLights
        {
            get => _shadowBudgetMaxLights;
            set
            {
                int next = Math.Clamp(value, 1, 16);
                if (_shadowBudgetMaxLights == next)
                    return;
                _shadowBudgetMaxLights = next;
                if (!_suppressNotify)
                    Save();
                NotifyChanged();
            }
        }

        [ShowInEditor]
        [Category("Budget")]
        [DisplayName("Max Spot Shadow Lights")]
        [Description("Number of spot-light shadow maps allocated when Shadow Light Budget is on. Spots closest to the camera and widest in cone get the slots; the rest cast no shadow.")]
        public int ShadowBudgetMaxSpotLights
        {
            get => _shadowBudgetMaxSpotLights;
            set
            {
                int next = Math.Clamp(value, 1, 16);
                if (_shadowBudgetMaxSpotLights == next)
                    return;
                _shadowBudgetMaxSpotLights = next;
                if (!_suppressNotify)
                    Save();
                NotifyChanged();
            }
        }

        /// <summary>Number of spot-light shadow slots when the budget is on.</summary>
        public static int ShadowBudgetSpotSlots => Current == null ? 3 : Current._shadowBudgetMaxSpotLights;

        /// <summary>Shadow light budget is on (read by the renderer).</summary>
        public static bool ShadowBudgetActive => Current != null && Current._shadowBudgetEnabled;

        /// <summary>Number of point-light shadow slots when the budget is on.</summary>
        public static int ShadowBudgetSlots => Current == null ? 3 : Current._shadowBudgetMaxLights;

        /// <summary>True when graph update should use <see cref="EngineJobSystem"/> fan-out.</summary>
        public static bool GraphJobsEnabled => Current._multiThreadedGraphUpdate;

        /// <summary>True when render CPU prep / early-shadow job should use <see cref="EngineJobSystem"/>.</summary>
        public static bool RenderJobsEnabled => Current._multiThreadedRender;

        /// <summary>
        /// Sets both resolution dimensions and notifies once (Settings UI / GamePlayer).
        /// </summary>
        public void SetResolution(int width, int height)
        {
            int w = Math.Max(320, width);
            int h = Math.Max(240, height);
            if (_resolutionWidth == w && _resolutionHeight == h)
                return;
            _resolutionWidth = w;
            _resolutionHeight = h;
            NotifyChanged();
        }

        /// <summary>
        /// Applies a named graphics bundle (textures, shaders, shadows, AA, upscaling, post FX).
        /// Does not change resolution. <see cref="GraphicsPreset.Custom"/> only marks the preset.
        /// </summary>
        public void ApplyGraphicsPreset(GraphicsPreset preset)
        {
            if (preset == GraphicsPreset.Custom)
            {
                if (_graphicsPreset == GraphicsPreset.Custom)
                    return;
                _graphicsPreset = GraphicsPreset.Custom;
                if (!_suppressNotify)
                {
                    Save();
                    Changed?.Invoke();
                }
                return;
            }

            if (!GpuGraphicsCaps.SupportsGraphicsPreset(preset))
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose(
                    $"[EngineSettings] Graphics preset {preset} not supported by GPU — keeping current settings.");
                return;
            }

            GraphicsPresetSnapshot snap = GetPresetSnapshot(preset);
            TextureQuality previousTex = _textureQuality;
            _suppressNotify = true;
            try
            {
                _graphicsPreset = preset;
                _textureQuality = snap.TextureQuality;
                _shaderQuality = snap.ShaderQuality;
                _shadowQuality = snap.ShadowQuality;
                _sceneAntiAliasing = snap.SceneAntiAliasing;
                _guiAntiAliasing = snap.GuiAntiAliasing;
                _aiScaling = snap.AiScaling;
                _renderScale = snap.RenderScale;
                _bloomQuality = snap.BloomQuality;
                _lensFlareQuality = snap.LensFlareQuality;
                _volumetricLighting = snap.VolumetricLighting;
                ClampUnsupportedToGpu();
            }
            finally
            {
                _suppressNotify = false;
            }

            Save();
            ApplyAntiAliasing();
            ApplyUpscaling();
            ApplyPostProcessing();
            if (previousTex != _textureQuality)
                RebuildTextures();
            Changed?.Invoke();
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose(
                $"[EngineSettings] Graphics preset → {_graphicsPreset} " +
                $"(Tex={_textureQuality}, Shader={_shaderQuality}, Shadow={_shadowQuality}, " +
                $"AI={_aiScaling}, Scale={_renderScale:0.##}, Bloom={_bloomQuality}, " +
                $"Flare={_lensFlareQuality}, Vol={_volumetricLighting}, " +
                $"SceneAA={_sceneAntiAliasing}, GuiAA={_guiAntiAliasing})");
        }

        /// <summary>
        /// Drops Shadow / AA (and mismatched named presets) that the captured GPU cannot run.
        /// Safe to call before caps are captured (no-op until then except Soft clamps).
        /// </summary>
        public static void ClampUnsupportedToGpu()
        {
            if (!GpuGraphicsCaps.SupportsShadowQuality(Current._shadowQuality))
            {
                ShadowQuality next = GpuGraphicsCaps.HighestSupportedShadowQuality();
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose(
                    $"[EngineSettings] ShadowQuality {Current._shadowQuality} unsupported → {next}");
                Current._shadowQuality = next;
            }

            if (!GpuGraphicsCaps.SupportsAntiAliasing(Current._sceneAntiAliasing))
                Current._sceneAntiAliasing = ClampAaToSupported(Current._sceneAntiAliasing);
            if (!GpuGraphicsCaps.SupportsAntiAliasing(Current._guiAntiAliasing))
                Current._guiAntiAliasing = ClampAaToSupported(Current._guiAntiAliasing);

            if (Current._graphicsPreset != GraphicsPreset.Custom
                && !GpuGraphicsCaps.SupportsGraphicsPreset(Current._graphicsPreset))
                Current._graphicsPreset = GraphicsPreset.Custom;
        }

        private static AntiAliasingQuality ClampAaToSupported(AntiAliasingQuality requested)
        {
            foreach (AntiAliasingQuality q in new[]
                     { AntiAliasingQuality.X8, AntiAliasingQuality.X4, AntiAliasingQuality.X2, AntiAliasingQuality.Off })
            {
                if ((int)q <= (int)requested && GpuGraphicsCaps.SupportsAntiAliasing(q))
                    return q;
            }
            return AntiAliasingQuality.Off;
        }

        /// <summary>Values that a named <see cref="GraphicsPreset"/> would apply (not Custom).</summary>
        public static GraphicsPresetSnapshot GetPresetSnapshot(GraphicsPreset preset) => preset switch
        {
            GraphicsPreset.Ultra => new GraphicsPresetSnapshot(
                TextureQuality.Ultra, ShaderQuality.High, ShadowQuality.Ultra,
                AntiAliasingQuality.X8, AntiAliasingQuality.X4,
                AiScalingMode.None, 1.00f,
                PostEffectQuality.High, PostEffectQuality.High, volumetricLighting: true),
            GraphicsPreset.High => new GraphicsPresetSnapshot(
                TextureQuality.High, ShaderQuality.High, ShadowQuality.High,
                AntiAliasingQuality.X4, AntiAliasingQuality.X2,
                AiScalingMode.None, 1.00f,
                PostEffectQuality.High, PostEffectQuality.Mid, volumetricLighting: true),
            GraphicsPreset.Mid => new GraphicsPresetSnapshot(
                TextureQuality.Mid, ShaderQuality.Mid, ShadowQuality.Mid,
                AntiAliasingQuality.X2, AntiAliasingQuality.Off,
                AiScalingMode.FSR3, 0.67f,
                PostEffectQuality.Mid, PostEffectQuality.Mid, volumetricLighting: false),
            GraphicsPreset.Low => new GraphicsPresetSnapshot(
                TextureQuality.Low, ShaderQuality.Low, ShadowQuality.Low,
                AntiAliasingQuality.Off, AntiAliasingQuality.Off,
                AiScalingMode.FSR3, 0.50f,
                PostEffectQuality.Low, PostEffectQuality.Off, volumetricLighting: false),
            _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, "Custom has no snapshot.")
        };

        /// <summary>True when current quality options match the named preset (resolution ignored).</summary>
        public bool MatchesGraphicsPreset(GraphicsPreset preset)
        {
            if (preset == GraphicsPreset.Custom)
                return true;
            GraphicsPresetSnapshot snap = GetPresetSnapshot(preset);
            return _textureQuality == snap.TextureQuality
                && _shaderQuality == snap.ShaderQuality
                && _shadowQuality == snap.ShadowQuality
                && _sceneAntiAliasing == snap.SceneAntiAliasing
                && _guiAntiAliasing == snap.GuiAntiAliasing
                && _aiScaling == snap.AiScaling
                && Math.Abs(_renderScale - snap.RenderScale) < 0.0001f
                && _bloomQuality == snap.BloomQuality
                && _lensFlareQuality == snap.LensFlareQuality
                && _volumetricLighting == snap.VolumetricLighting;
        }

        public static string FormatGraphicsPreset(GraphicsPreset preset) => preset.ToString();

        /// <summary>Snapshot of quality options controlled by a graphics preset.</summary>
        public readonly struct GraphicsPresetSnapshot
        {
            public GraphicsPresetSnapshot(
                TextureQuality textureQuality,
                ShaderQuality shaderQuality,
                ShadowQuality shadowQuality,
                AntiAliasingQuality sceneAntiAliasing,
                AntiAliasingQuality guiAntiAliasing,
                AiScalingMode aiScaling,
                float renderScale,
                PostEffectQuality bloomQuality,
                PostEffectQuality lensFlareQuality,
                bool volumetricLighting)
            {
                TextureQuality = textureQuality;
                ShaderQuality = shaderQuality;
                ShadowQuality = shadowQuality;
                SceneAntiAliasing = sceneAntiAliasing;
                GuiAntiAliasing = guiAntiAliasing;
                AiScaling = aiScaling;
                RenderScale = renderScale;
                BloomQuality = bloomQuality;
                LensFlareQuality = lensFlareQuality;
                VolumetricLighting = volumetricLighting;
            }

            public TextureQuality TextureQuality { get; }
            public ShaderQuality ShaderQuality { get; }
            public ShadowQuality ShadowQuality { get; }
            public AntiAliasingQuality SceneAntiAliasing { get; }
            public AntiAliasingQuality GuiAntiAliasing { get; }
            public AiScalingMode AiScaling { get; }
            public float RenderScale { get; }
            public PostEffectQuality BloomQuality { get; }
            public PostEffectQuality LensFlareQuality { get; }
            public bool VolumetricLighting { get; }
        }

        /// <summary>
        /// Pushes Scene / GUI AA into <see cref="GameRenderer"/> and refreshes MSAA images when present.
        /// </summary>
        public static void ApplyAntiAliasing()
        {
            GameRenderer.SceneMsaaQuality = ToMsaa(Current._sceneAntiAliasing);
            GameRenderer.GameGuiMsaaQuality = ToMsaa(Current._guiAntiAliasing);
            // Do not destroy the MSAA images here. This runs on the settings thread
            // while a frame is still sampling them, and the driver times out.
            // The render thread recreates them after that frame's fence (EnsureSceneMsaaVisPipelines).
        }

        /// <summary>
        /// Pushes AI Scaling + internal render scale onto the active play / ambient renderer.
        /// When AI Scaling is None, render scale is forced to 1 (native).
        /// </summary>
        public static void ApplyUpscaling()
        {
            GameRenderer.UpScalingType mode = ToUpscaling(Current._aiScaling);
            float scale = Current._aiScaling == AiScalingMode.None
                ? 1f
                : Math.Clamp(Current._renderScale, 0.25f, 2f);

            void Apply(GameRenderer? renderer)
            {
                if (renderer == null)
                    return;

                // Resizing: keep Upscaling=None until Ready — but if the user left FSR
                // (AiScaling≠FSR3), cancel immediately. Early-return without cancel left
                // Halton+DrainGpu stuck forever (white outlines + ~100fps cliff with FSR "off").
                if (renderer.FsrNativeInitPending
                    || renderer.FsrLifecycle == Draw.FsrLifecycleState.Resizing)
                {
                    if (mode != GameRenderer.UpScalingType.FSR3)
                    {
                        renderer.CancelFsrLifecycle();
                        // Fall through to apply None/TSR + native scale.
                    }
                    else
                    {
                        float pendingScale = Math.Clamp(Current._renderScale, 0.25f, 2f);
                        if (Math.Abs(renderer.RenderScale - pendingScale) > 0.0001f)
                            renderer.RenderScale = pendingScale;
                        if (renderer.Upscaling == GameRenderer.UpScalingType.FSR3)
                            renderer.Upscaling = GameRenderer.UpScalingType.None;
                        return;
                    }
                }

                // Scale first when leaving FSR so Resize lands at native before Upscaling clears.
                if (Math.Abs(renderer.RenderScale - scale) > 0.0001f)
                    renderer.RenderScale = scale;
                renderer.Upscaling = mode;

                if (mode == GameRenderer.UpScalingType.None)
                    renderer.CancelFsrLifecycle();

                // Do not auto-enable Half-Res TraceRays on FSR — it changed RT resolution under
                // FSR and contributed to enable hangs; leave Half-RT as a manual RT option.
            }

            Apply(GameRenderer.Current);
            if (GameManager.StateHost?.GetCurrentState() is Virtual3D.States.GameState play)
                Apply(play.PlayRenderer);
        }

        /// <summary>
        /// Applies Bloom / Lens Flare quality tiers and volumetric fog to the active renderer(s).
        /// </summary>
        public static void ApplyPostProcessing()
        {
            GameRenderer.EnableVolumetricFog = Current._volumetricLighting;
            ApplyEmissiveBloomTier(Current._bloomQuality);

            ApplyPostEffectsToList(GameRenderer.Current?.InstancePostProcesses);
            if (GameManager.StateHost?.GetCurrentState() is Virtual3D.States.GameState play)
                ApplyPostEffectsToList(play.PlayRenderer?.InstancePostProcesses);
        }

        private static void ApplyPostEffectsToList(System.Collections.Generic.List<PostProcess>? list)
        {
            if (list == null)
                return;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] is BloomPostProcess bloom)
                    ApplyBloomTier(bloom, Current._bloomQuality);
                else if (list[i] is LensFlarePostProcess flare)
                    ApplyLensFlareTier(flare, Current._lensFlareQuality);
            }
        }

        private static void ApplyEmissiveBloomTier(PostEffectQuality quality)
        {
            if (quality == PostEffectQuality.Off)
            {
                GameRenderer.EnableEmissiveBloom = false;
                return;
            }

            GameRenderer.EnableEmissiveBloom = true;
            switch (quality)
            {
                case PostEffectQuality.High:
                    GameRenderer.EmissiveBloomIntensity = 1.55f;
                    GameRenderer.EmissiveBloomBlurRadius = 4.0f;
                    GameRenderer.EmissiveBloomBlurPasses = 3;
                    GameRenderer.EmissiveBloomBoost = 2.0f;
                    GameRenderer.EmissiveBloomThreshold = 0.04f;
                    break;
                case PostEffectQuality.Low:
                    GameRenderer.EmissiveBloomIntensity = 0.9f;
                    GameRenderer.EmissiveBloomBlurRadius = 2.0f;
                    GameRenderer.EmissiveBloomBlurPasses = 2;
                    GameRenderer.EmissiveBloomBoost = 1.4f;
                    GameRenderer.EmissiveBloomThreshold = 0.08f;
                    break;
                default:
                    GameRenderer.EmissiveBloomIntensity = 1.35f;
                    GameRenderer.EmissiveBloomBlurRadius = 3.5f;
                    GameRenderer.EmissiveBloomBlurPasses = 3;
                    GameRenderer.EmissiveBloomBoost = 1.8f;
                    GameRenderer.EmissiveBloomThreshold = 0.05f;
                    break;
            }
        }

        private static void ApplyBloomTier(BloomPostProcess bloom, PostEffectQuality quality)
        {
            if (quality == PostEffectQuality.Off)
            {
                bloom.Enabled = false;
                return;
            }

            bloom.Enabled = true;
            switch (quality)
            {
                case PostEffectQuality.High:
                    bloom.Threshold = 0.8f;
                    bloom.SoftKnee = 0.45f;
                    bloom.Intensity = 0.95f;
                    bloom.Scatter = 1.3f;
                    bloom.AnamorphicIntensity = 0.5f;
                    bloom.AnamorphicStretch = 0.8f;
                    break;
                case PostEffectQuality.Low:
                    bloom.Threshold = 1.05f;
                    bloom.SoftKnee = 0.3f;
                    bloom.Intensity = 0.35f;
                    bloom.Scatter = 0.95f;
                    bloom.AnamorphicIntensity = 0.12f;
                    bloom.AnamorphicStretch = 0.5f;
                    break;
                default:
                    bloom.Threshold = 0.9f;
                    bloom.SoftKnee = 0.4f;
                    bloom.Intensity = 0.6f;
                    bloom.Scatter = 1.1f;
                    bloom.AnamorphicIntensity = 0.3f;
                    bloom.AnamorphicStretch = 0.65f;
                    break;
            }
        }

        private static void ApplyLensFlareTier(LensFlarePostProcess flare, PostEffectQuality quality)
        {
            if (quality == PostEffectQuality.Off)
            {
                flare.Enabled = false;
                return;
            }

            flare.Enabled = true;
            switch (quality)
            {
                case PostEffectQuality.High:
                    flare.Intensity = 0.9f;
                    flare.GhostCount = 5;
                    flare.StreakIntensity = 0.5f;
                    flare.SampleDimmer = 0.55f;
                    flare.StarburstIntensity = 0.22f;
                    break;
                case PostEffectQuality.Low:
                    flare.Intensity = 0.3f;
                    flare.GhostCount = 2;
                    flare.StreakIntensity = 0.15f;
                    flare.SampleDimmer = 0.35f;
                    flare.StarburstIntensity = 0.08f;
                    break;
                default:
                    flare.Intensity = 0.55f;
                    flare.GhostCount = 3;
                    flare.StreakIntensity = 0.3f;
                    flare.SampleDimmer = 0.45f;
                    flare.StarburstIntensity = 0.15f;
                    break;
            }
        }

        public static string FormatPostEffectQuality(PostEffectQuality quality) => quality switch
        {
            PostEffectQuality.Off => "Off",
            _ => quality.ToString()
        };

        public static string FormatOnOff(bool on) => on ? "On" : "Off";

        public static GameRenderer.UpScalingType ToUpscaling(AiScalingMode mode) => mode switch
        {
            AiScalingMode.FSR3 => GameRenderer.UpScalingType.FSR3,
            AiScalingMode.TSR => GameRenderer.UpScalingType.TSR3,
            _ => GameRenderer.UpScalingType.None
        };

        public static AiScalingMode FromUpscaling(GameRenderer.UpScalingType mode) => mode switch
        {
            GameRenderer.UpScalingType.FSR3 => AiScalingMode.FSR3,
            GameRenderer.UpScalingType.TSR3 => AiScalingMode.TSR,
            _ => AiScalingMode.None
        };

        public static string FormatAiScaling(AiScalingMode mode) => mode switch
        {
            AiScalingMode.FSR3 => "FSR3",
            AiScalingMode.TSR => "TSR",
            _ => "None"
        };

        /// <summary>Label for the internal render-scale row (percent + pixel size at current display resolution).</summary>
        public static string FormatRenderScale(float scale)
        {
            float s = Math.Clamp(scale, 0.25f, 2f);
            int rw = Math.Max(1, (int)(Current._resolutionWidth * s));
            int rh = Math.Max(1, (int)(Current._resolutionHeight * s));
            return $"{s * 100f:0}% ({rw}×{rh})";
        }

        /// <summary>True when <c>engineSettings.json</c> exists on disk or in the VFS pack.</summary>
        public static bool HasPersistedSettings(string? projectPath = null)
        {
            projectPath ??= ProjectInfo.CurrentProjectPath;
            if (!string.IsNullOrWhiteSpace(projectPath))
            {
                string diskPath = Path.Combine(projectPath, FileName);
                if (File.Exists(diskPath))
                    return true;
            }

            try
            {
                byte[]? vfs = ResourceManager.LoadVFileData(FileName);
                return vfs != null && vfs.Length > 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Copies live GameRenderer AA (and window size when available) into <see cref="Current"/>.
        /// Texture / shader / shadow / threading stay as already held in memory.
        /// </summary>
        public static void CaptureFromRuntime()
        {
            _suppressNotify = true;
            try
            {
                Current._sceneAntiAliasing = FromMsaa(GameRenderer.SceneMsaaQuality);
                Current._guiAntiAliasing = FromMsaa(GameRenderer.GameGuiMsaaQuality);

                if (GameRenderer.Current != null)
                {
                    Current._aiScaling = FromUpscaling(GameRenderer.Current.Upscaling);
                    Current._renderScale = Math.Clamp(GameRenderer.Current.RenderScale, 0.25f, 2f);
                }

                Current._volumetricLighting = GameRenderer.EnableVolumetricFog;
                Current._instanceCullMode = GameRenderer.CullMode;

                // Keep quality enums aligned with live enable flags so a later ApplyPostProcessing
                // (Load / preset) does not turn Bloom/Flare back on after the user disabled them.
                if (!GameRenderer.EnableEmissiveBloom)
                    Current._bloomQuality = PostEffectQuality.Off;
                else if (Current._bloomQuality == PostEffectQuality.Off)
                    Current._bloomQuality = PostEffectQuality.Mid;

                bool flareOn = false;
                var pps = GameRenderer.Current?.InstancePostProcesses;
                if (pps != null)
                {
                    for (int i = 0; i < pps.Count; i++)
                    {
                        if (pps[i] is LensFlarePostProcess flare && flare.Enabled)
                        {
                            flareOn = true;
                            break;
                        }
                    }
                }
                if (!flareOn)
                    Current._lensFlareQuality = PostEffectQuality.Off;
                else if (Current._lensFlareQuality == PostEffectQuality.Off)
                    Current._lensFlareQuality = PostEffectQuality.Mid;

                if (GameManager.StateHost is LightWindow window)
                {
                    Current._resolutionWidth = Math.Max(320, window.ClientSize.X);
                    Current._resolutionHeight = Math.Max(240, window.ClientSize.Y);
                }
                else if (GameManager.ScreenSize.X >= 320f && GameManager.ScreenSize.Y >= 240f)
                {
                    Current._resolutionWidth = Math.Max(320, (int)GameManager.ScreenSize.X);
                    Current._resolutionHeight = Math.Max(240, (int)GameManager.ScreenSize.Y);
                }
            }
            finally
            {
                _suppressNotify = false;
            }
        }

        /// <summary>
        /// Boot / main-menu: reload saved settings if a file exists. Does not create a first-run file
        /// (that waits until <see cref="ApplyForPlaySession"/> after a scene has applied its defaults).
        /// </summary>
        public static void ApplyForBoot(string? projectPath = null)
        {
            if (!HasPersistedSettings(projectPath))
                return;

            Load(projectPath);
            TryApplyResolution();
        }

        /// <summary>
        /// Play / Test Project / GamePlayer after a scene is ready: load saved settings, or seed from
        /// current runtime values and write the first <c>engineSettings.json</c>.
        /// </summary>
        public static void ApplyForPlaySession(string? projectPath = null)
        {
            if (HasPersistedSettings(projectPath))
            {
                Load(projectPath);
                TryApplyResolution();
                return;
            }

            CaptureFromRuntime();
            Save(projectPath);
            ApplyAntiAliasing();
            ApplyUpscaling();
            ApplyPostProcessing();
            ApplyCulling();
            ApplyLighting();
            TryApplyResolution();
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose(
                $"[EngineSettings] First-run seed → Tex={Current._textureQuality}, Shader={Current._shaderQuality}, " +
                $"Shadow={Current._shadowQuality}, AI={Current._aiScaling}, Scale={Current._renderScale:0.##}, " +
                $"Bloom={Current._bloomQuality}, Flare={Current._lensFlareQuality}, Vol={Current._volumetricLighting}, " +
                $"SceneAA={Current._sceneAntiAliasing}, GuiAA={Current._guiAntiAliasing}, " +
                $"Res={Current._resolutionWidth}x{Current._resolutionHeight}, Cull={Current._instanceCullMode}");
        }

        /// <summary>
        /// Applies stored resolution to the game window. No-op unless
        /// <see cref="ProjectInfo.IsStandaloneGamePlayer"/> (outside the editor).
        /// </summary>
        public static void TryApplyResolution()
        {
            if (!ProjectInfo.IsStandaloneGamePlayer)
                return;

            if (GameManager.StateHost is not LightWindow window)
                return;

            int w = Math.Max(320, Current._resolutionWidth);
            int h = Math.Max(240, Current._resolutionHeight);
            try
            {
                if (window.WindowState == WindowState.Fullscreen)
                {
                    // Keep fullscreen; still update the desktop size used when leaving fullscreen.
                    window.ClientSize = new Vector2i(w, h);
                }
                else
                {
                    window.ClientSize = new Vector2i(w, h);
                }

                GameManager.Renderer?.Resize(w, h);
                GameManager.ScreenSize = new Vector2(w, h);
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[EngineSettings] Applied GamePlayer resolution {w}x{h}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[EngineSettings] Apply resolution failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Resolves shadow-map edge size for a light. The light's own pixels are used, then
        /// clamped to the Settings tier and the GPU limit for that light type (a directional
        /// atlas can be 8K while point faces stay at 2K–4K on the same Settings tier).
        /// </summary>
        public static int ResolveShadowMapPixels(Light3DType type, int lightPixels)
        {
            ShadowQuality tier = Current._shadowQuality;
            int requested = lightPixels > 0 ? lightPixels : LightShadowQualityUtil.MidPixels;
            if (type == Light3DType.Directional)
            {
                // The light's Shadow Quality picks the atlas (Ultra=8K … Retro=512).
                // Settings Shadow Quality is only the ceiling.
                int tierMax = GpuGraphicsCaps.ResolvedDirectionalPixels(tier);
                return Math.Clamp(Math.Min(requested, tierMax), LightShadowQualityUtil.RetroPixels, tierMax);
            }
            if (type == Light3DType.Point)
            {
                // Per-light Shadow Quality drives face size. Settings tier used to be a
                // second ceiling that mapped High→2K (same as Mid). Only VRAM soft-max caps.
                int softMax = GpuGraphicsCaps.SoftMaxCubeFacePixels();
                int gpuMax = (int)Math.Min(GpuGraphicsCaps.MaxImageDimensionCube, (uint)softMax);
                int capped = Math.Min(requested, gpuMax);
                return GpuGraphicsCaps.FloorShadowTier(
                    Math.Clamp(capped, LightShadowQualityUtil.RetroPixels, gpuMax));
            }

            int spotMax = GpuGraphicsCaps.ResolvedSpotPixels(tier);
            return Math.Clamp(Math.Min(requested, spotMax), LightShadowQualityUtil.RetroPixels, spotMax);
        }

        /// <summary>Legacy overload — treats the light as a spot (conservative 2D cap).</summary>
        public static int ResolveShadowMapPixels(int lightPixels) =>
            ResolveShadowMapPixels(Light3DType.Spot, lightPixels);

        /// <summary>
        /// Target per-face size for point-light cubemaps at a Settings tier (before GPU clamp).
        /// Ultra aims high; <see cref="GpuGraphicsCaps.ClampCubeFacePixels"/> keeps it VRAM-safe.
        /// </summary>
        public static int ToPointShadowPixels(ShadowQuality quality) => quality switch
        {
            // Ceiling for per-light Shadow Quality. High/Ultra allow 4K faces (VRAM may still clamp).
            ShadowQuality.Ultra => LightShadowQualityUtil.HighPixels,
            ShadowQuality.High => LightShadowQualityUtil.HighPixels,
            ShadowQuality.Mid => LightShadowQualityUtil.MidPixels,
            ShadowQuality.Low => LightShadowQualityUtil.LowPixels,
            _ => LightShadowQualityUtil.MidPixels
        };

        /// <summary>Target edge size for spot / single 2D shadow maps at a Settings tier (before GPU clamp).</summary>
        public static int ToSpotShadowPixels(ShadowQuality quality) => quality switch
        {
            ShadowQuality.Ultra => LightShadowQualityUtil.HighPixels,
            ShadowQuality.High => LightShadowQualityUtil.MidPixels,
            ShadowQuality.Mid => LightShadowQualityUtil.MidPixels,
            ShadowQuality.Low => LightShadowQualityUtil.LowPixels,
            _ => LightShadowQualityUtil.MidPixels
        };

        /// <summary>Target directional CSM atlas size for a Settings tier (before GPU clamp).</summary>
        public static int ToShadowPixels(ShadowQuality quality) => quality switch
        {
            ShadowQuality.Ultra => LightShadowQualityUtil.UltraPixels,
            ShadowQuality.High => LightShadowQualityUtil.HighPixels,
            ShadowQuality.Mid => LightShadowQualityUtil.MidPixels,
            ShadowQuality.Low => LightShadowQualityUtil.LowPixels,
            _ => LightShadowQualityUtil.MidPixels
        };

        /// <summary>
        /// Directional CSM generation knobs for the current Settings tier.
        /// Atlas size is GPU-clamped per light type (Ultra may still be 8K directional with 2K points).
        /// </summary>
        public static DirectionalShadowProfile GetDirectionalShadowProfile()
        {
            ShadowQuality q = Current._shadowQuality;
            int atlas = GpuGraphicsCaps.ResolvedDirectionalPixels(q);
            return q switch
            {
                ShadowQuality.Ultra => new DirectionalShadowProfile(
                    atlasPixels: atlas,
                    cascadeCount: 4,
                    splitLambda: 0.92f,
                    cascade0MaxDistance: 16f,
                    updateAllCascadesEveryFrame: false,
                    fitRadiusPadFraction: 0.05f,
                    fitRadiusPadTexels: 1.5f),
                ShadowQuality.High => new DirectionalShadowProfile(
                    atlasPixels: atlas,
                    cascadeCount: 4,
                    splitLambda: 0.88f,
                    cascade0MaxDistance: 22f,
                    updateAllCascadesEveryFrame: false,
                    fitRadiusPadFraction: 0.06f,
                    fitRadiusPadTexels: 2f),
                ShadowQuality.Mid => new DirectionalShadowProfile(
                    atlasPixels: atlas,
                    cascadeCount: 4,
                    splitLambda: 0.80f,
                    cascade0MaxDistance: 28f,
                    updateAllCascadesEveryFrame: false,
                    fitRadiusPadFraction: 0.08f,
                    fitRadiusPadTexels: 2f),
                _ => new DirectionalShadowProfile(
                    atlasPixels: atlas,
                    cascadeCount: 2,
                    splitLambda: 0.70f,
                    cascade0MaxDistance: 40f,
                    updateAllCascadesEveryFrame: false,
                    fitRadiusPadFraction: 0.10f,
                    fitRadiusPadTexels: 3f)
            };
        }

        /// <summary>
        /// Writes a full settings snapshot without intermediate Apply/Save (for Settings Apply button).
        /// Caller is responsible for texture rebuild when TextureQuality changed.
        /// </summary>
        public void CommitSnapshot(
            GraphicsPreset graphicsPreset,
            int resolutionWidth,
            int resolutionHeight,
            AiScalingMode aiScaling,
            float renderScale,
            TextureQuality textureQuality,
            ShaderQuality shaderQuality,
            ShadowQuality shadowQuality,
            AntiAliasingQuality sceneAntiAliasing,
            AntiAliasingQuality guiAntiAliasing,
            PostEffectQuality bloomQuality,
            PostEffectQuality lensFlareQuality,
            bool volumetricLighting)
        {
            _suppressNotify = true;
            try
            {
                _graphicsPreset = graphicsPreset;
                _resolutionWidth = Math.Max(320, resolutionWidth);
                _resolutionHeight = Math.Max(240, resolutionHeight);
                _aiScaling = aiScaling;
                _renderScale = Math.Clamp(renderScale, 0.25f, 2f);
                _textureQuality = textureQuality;
                _shaderQuality = shaderQuality;
                _shadowQuality = shadowQuality;
                _sceneAntiAliasing = sceneAntiAliasing;
                _guiAntiAliasing = guiAntiAliasing;
                _bloomQuality = bloomQuality;
                _lensFlareQuality = lensFlareQuality;
                _volumetricLighting = volumetricLighting;
                ClampUnsupportedToGpu();
                if (_graphicsPreset != GraphicsPreset.Custom && !MatchesGraphicsPreset(_graphicsPreset))
                    _graphicsPreset = GraphicsPreset.Custom;
            }
            finally
            {
                _suppressNotify = false;
            }

            Save();
            ApplyAntiAliasing();
            ApplyUpscaling();
            ApplyPostProcessing();
            TryApplyResolution();
            Changed?.Invoke();
        }

        /// <summary>
        /// Rebuilds quality-scaled textures for the active play graph (and optional extra graph).
        /// Same path the editor uses when Texture Quality changes.
        /// </summary>
        public static void RebuildTextures(GameGraph? extraGraph = null)
        {
            ResourceManager.RebuildQualityScaledTextures(CurrentScene.Graph);
            if (extraGraph != null && !ReferenceEquals(extraGraph, CurrentScene.Graph))
                ResourceManager.RebuildQualityScaledTextures(extraGraph);
        }

        /// <summary>Starts a chunkable texture rebuild for Settings Apply progress.</summary>
        public static ResourceManager.QualityScaledTextureRebuild BeginRebuildTextures(GameGraph? extraGraph = null)
        {
            // Prefer the play graph; merge both by walking the primary and letting cache cover the rest.
            GameGraph? graph = CurrentScene.Graph;
            if (extraGraph != null && graph == null)
                graph = extraGraph;
            return ResourceManager.BeginQualityScaledTextureRebuild(graph);
        }

        private void NotifyChanged()
        {
            if (_suppressNotify)
                return;
            if (_graphicsPreset != GraphicsPreset.Custom && !MatchesGraphicsPreset(_graphicsPreset))
                _graphicsPreset = GraphicsPreset.Custom;
            Save();
            ApplyAntiAliasing();
            ApplyUpscaling();
            // Do not ApplyPostProcessing here — every RenderScale / AiScaling / AA / MT toggle
            // used to re-run Bloom/LensFlare tiers and force Enabled=true (Mid default) even when
            // the user had turned those PP off. Post FX apply only from Bloom/LensFlare/Vol
            // setters, Load, ApplyGraphicsPreset, and ApplyForPlaySession seed.
            TryApplyResolution();
            Changed?.Invoke();
        }

        /// <summary>Dimension divisor for <paramref name="quality"/> (1, 2, 4, or 8).</summary>
        public static int GetScaleDivisor(TextureQuality quality) => quality switch
        {
            TextureQuality.High => 2,
            TextureQuality.Mid => 4,
            TextureQuality.Low => 8,
            _ => 1
        };

        public static string FormatResolution(int width, int height) => $"{width}×{height}";

        public static string FormatAntiAliasing(AntiAliasingQuality quality) => quality switch
        {
            AntiAliasingQuality.X8 => "8x",
            AntiAliasingQuality.X4 => "4x",
            AntiAliasingQuality.X2 => "2x",
            _ => "Off"
        };

        public static GameRenderer.MsaaQuality ToMsaa(AntiAliasingQuality quality) => quality switch
        {
            AntiAliasingQuality.X8 => GameRenderer.MsaaQuality.X8,
            AntiAliasingQuality.X4 => GameRenderer.MsaaQuality.X4,
            AntiAliasingQuality.X2 => GameRenderer.MsaaQuality.X2,
            _ => GameRenderer.MsaaQuality.Off
        };

        public static AntiAliasingQuality FromMsaa(GameRenderer.MsaaQuality quality) => quality switch
        {
            GameRenderer.MsaaQuality.X8 => AntiAliasingQuality.X8,
            GameRenderer.MsaaQuality.X4 => AntiAliasingQuality.X4,
            GameRenderer.MsaaQuality.X2 => AntiAliasingQuality.X2,
            _ => AntiAliasingQuality.Off
        };

        /// <summary>
        /// Loads settings from the project folder, then VFS (<c>engineSettings.json</c>).
        /// Missing file keeps defaults. Does not raise <see cref="Changed"/>.
        /// <paramref name="apply"/> pushes AA, upscaling, and post effects onto the live renderer.
        /// Settings UI passes false so opening the window does not enable Bloom and the other tiers.
        /// </summary>
        public static void Load(string? projectPath = null, bool apply = true)
        {
            _suppressNotify = true;
            try
            {
                Current._graphicsPreset = GraphicsPreset.Custom;
                Current._textureQuality = TextureQuality.Ultra;
                Current._shaderQuality = ShaderQuality.High;
                Current._shadowQuality = ShadowQuality.Ultra;
                Current._sceneAntiAliasing = AntiAliasingQuality.Off;
                Current._guiAntiAliasing = AntiAliasingQuality.Off;
                Current._aiScaling = AiScalingMode.None;
                Current._renderScale = 0.67f;
                Current._bloomQuality = PostEffectQuality.Mid;
                Current._lensFlareQuality = PostEffectQuality.Mid;
                Current._volumetricLighting = false;
                Current._resolutionWidth = 1920;
                Current._resolutionHeight = 1080;
                Current._multiThreadedGraphUpdate = false;
                Current._multiThreadedRender = false;
                Current._instanceCullMode = GameRenderer.InstanceCullMode.GpuBvhCull;
                Current._enableOcclusionCulling = true;
                Current._softShadowUmbraFloor = false;
                Current._shadowBudgetEnabled = false;
                Current._shadowBudgetMaxLights = 3;
                Current._shadowBudgetMaxSpotLights = 3;

                string? json = TryReadJson(projectPath);
                if (string.IsNullOrWhiteSpace(json))
                {
                    // Keep in-memory defaults; do not wipe GameRenderer — ApplyForPlaySession seeds later.
                    ClampUnsupportedToGpu();
                    return;
                }

                var dto = JsonSerializer.Deserialize<EngineSettingsDto>(json, JsonOptions);
                if (dto == null)
                {
                    ClampUnsupportedToGpu();
                    return;
                }

                Current._graphicsPreset = dto.GraphicsPreset;
                Current._textureQuality = dto.TextureQuality;
                Current._shaderQuality = dto.ShaderQuality;
                Current._shadowQuality = dto.ShadowQuality;
                Current._sceneAntiAliasing = dto.SceneAntiAliasing;
                Current._guiAntiAliasing = dto.GuiAntiAliasing;
                Current._aiScaling = dto.AiScaling;
                Current._renderScale = Math.Clamp(dto.RenderScale, 0.25f, 2f);
                Current._bloomQuality = dto.BloomQuality;
                Current._lensFlareQuality = dto.LensFlareQuality;
                Current._volumetricLighting = dto.VolumetricLighting;
                Current._resolutionWidth = Math.Max(320, dto.ResolutionWidth);
                Current._resolutionHeight = Math.Max(240, dto.ResolutionHeight);
                Current._fullscreen = dto.Fullscreen ?? true;
                Current._multiThreadedGraphUpdate = dto.MultiThreadedGraphUpdate;
                Current._multiThreadedRender = dto.MultiThreadedRender;
                Current._instanceCullMode = NormalizeCullMode(dto.InstanceCullMode, dto.EnableGpuBvhCull);
                Current._enableOcclusionCulling = dto.EnableOcclusionCulling ?? true;
                Current._softShadowUmbraFloor = dto.SoftShadowUmbraFloor ?? false;
                Current._shadowBudgetEnabled = dto.ShadowBudgetEnabled ?? false;
                Current._shadowBudgetMaxLights = Math.Clamp(dto.ShadowBudgetMaxLights ?? 3, 1, 16);
                Current._shadowBudgetMaxSpotLights = Math.Clamp(dto.ShadowBudgetMaxSpotLights ?? 3, 1, 16);
                Current._guiProfile = dto.GuiProfile ?? false;
                Current._presentUncapped = dto.PresentUncapped ?? false;
                Virtual3D.Vulkan.VulkanSwapchain.PreferUncappedPresent = Current._presentUncapped;
                Current._playHud = dto.PlayHud ?? true;
                Current._hudHidden = dto.HudHidden ?? "";
                if (Current._graphicsPreset != GraphicsPreset.Custom
                    && !Current.MatchesGraphicsPreset(Current._graphicsPreset))
                    Current._graphicsPreset = GraphicsPreset.Custom;
                ClampUnsupportedToGpu();
                if (apply)
                {
                    ApplyAntiAliasing();
                    ApplyUpscaling();
                    ApplyPostProcessing();
                    ApplyCulling();
                    ApplyLighting();
                }
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose(
                    $"[EngineSettings] Loaded Preset={Current._graphicsPreset}, TextureQuality={Current._textureQuality}, ShaderQuality={Current._shaderQuality}, " +
                    $"ShadowQuality={Current._shadowQuality}, AI={Current._aiScaling}, Scale={Current._renderScale:0.##}, " +
                    $"Bloom={Current._bloomQuality}, Flare={Current._lensFlareQuality}, Vol={Current._volumetricLighting}, " +
                    $"SceneAA={Current._sceneAntiAliasing}, GuiAA={Current._guiAntiAliasing}, " +
                    $"Res={Current._resolutionWidth}x{Current._resolutionHeight}, " +
                    $"MT Graph={Current._multiThreadedGraphUpdate}, MT Render={Current._multiThreadedRender}, " +
                    $"Cull={Current._instanceCullMode}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[EngineSettings] Load failed: {ex.Message}");
                Current._graphicsPreset = GraphicsPreset.Custom;
                Current._textureQuality = TextureQuality.Ultra;
                Current._shaderQuality = ShaderQuality.High;
                Current._shadowQuality = ShadowQuality.Ultra;
                Current._sceneAntiAliasing = AntiAliasingQuality.Off;
                Current._guiAntiAliasing = AntiAliasingQuality.Off;
                Current._aiScaling = AiScalingMode.None;
                Current._renderScale = 0.67f;
                Current._bloomQuality = PostEffectQuality.Mid;
                Current._lensFlareQuality = PostEffectQuality.Mid;
                Current._volumetricLighting = false;
                Current._resolutionWidth = 1920;
                Current._resolutionHeight = 1080;
                Current._multiThreadedGraphUpdate = false;
                Current._multiThreadedRender = false;
                Current._instanceCullMode = GameRenderer.InstanceCullMode.GpuBvhCull;
                Current._enableOcclusionCulling = true;
                Current._softShadowUmbraFloor = false;
                Current._shadowBudgetEnabled = false;
                Current._shadowBudgetMaxLights = 3;
                Current._shadowBudgetMaxSpotLights = 3;
                ClampUnsupportedToGpu();
                if (apply)
                {
                    ApplyAntiAliasing();
                    ApplyUpscaling();
                    ApplyPostProcessing();
                    ApplyCulling();
                    ApplyLighting();
                }
            }
            finally
            {
                _suppressNotify = false;
            }
        }

        /// <summary>Writes <c>engineSettings.json</c> next to the current project.</summary>
        public static void Save(string? projectPath = null)
        {
            projectPath ??= ProjectInfo.CurrentProjectPath;
            if (string.IsNullOrWhiteSpace(projectPath) || !Directory.Exists(projectPath))
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[EngineSettings] Save skipped — no project path.");
                return;
            }

            try
            {
                string path = Path.Combine(projectPath, FileName);
                var dto = new EngineSettingsDto
                {
                    GraphicsPreset = Current._graphicsPreset,
                    TextureQuality = Current._textureQuality,
                    ShaderQuality = Current._shaderQuality,
                    ShadowQuality = Current._shadowQuality,
                    SceneAntiAliasing = Current._sceneAntiAliasing,
                    GuiAntiAliasing = Current._guiAntiAliasing,
                    AiScaling = Current._aiScaling,
                    RenderScale = Current._renderScale,
                    BloomQuality = Current._bloomQuality,
                    LensFlareQuality = Current._lensFlareQuality,
                    VolumetricLighting = Current._volumetricLighting,
                    ResolutionWidth = Current._resolutionWidth,
                    ResolutionHeight = Current._resolutionHeight,
                    Fullscreen = Current._fullscreen,
                    MultiThreadedGraphUpdate = Current._multiThreadedGraphUpdate,
                    MultiThreadedRender = Current._multiThreadedRender,
                    InstanceCullMode = (int)Current._instanceCullMode,
                    EnableGpuBvhCull = Current._instanceCullMode == GameRenderer.InstanceCullMode.GpuBvhCull,
                    EnableOcclusionCulling = Current._enableOcclusionCulling,
                    SoftShadowUmbraFloor = Current._softShadowUmbraFloor,
                    ShadowBudgetEnabled = Current._shadowBudgetEnabled,
                    ShadowBudgetMaxLights = Current._shadowBudgetMaxLights,
                    ShadowBudgetMaxSpotLights = Current._shadowBudgetMaxSpotLights,
                    GuiProfile = Current._guiProfile,
                    PresentUncapped = Current._presentUncapped,
                    PlayHud = Current._playHud,
                    HudHidden = Current._hudHidden
                };
                string json = JsonSerializer.Serialize(dto, JsonOptions);
                File.WriteAllText(path, json);
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose(
                    $"[EngineSettings] Saved {path} (Preset={Current._graphicsPreset}, TextureQuality={Current._textureQuality}, " +
                    $"ShaderQuality={Current._shaderQuality}, ShadowQuality={Current._shadowQuality}, " +
                    $"AI={Current._aiScaling}, Scale={Current._renderScale:0.##}, " +
                    $"Bloom={Current._bloomQuality}, Flare={Current._lensFlareQuality}, Vol={Current._volumetricLighting}, " +
                    $"SceneAA={Current._sceneAntiAliasing}, GuiAA={Current._guiAntiAliasing}, " +
                    $"Res={Current._resolutionWidth}x{Current._resolutionHeight})");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[EngineSettings] Save failed: {ex.Message}");
            }
        }

        private static string? TryReadJson(string? projectPath)
        {
            projectPath ??= ProjectInfo.CurrentProjectPath;
            if (!string.IsNullOrWhiteSpace(projectPath))
            {
                string diskPath = Path.Combine(projectPath, FileName);
                if (File.Exists(diskPath))
                    return File.ReadAllText(diskPath);
            }

            try
            {
                byte[]? vfs = ResourceManager.LoadVFileData(FileName);
                if (vfs != null && vfs.Length > 0)
                    return System.Text.Encoding.UTF8.GetString(vfs);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[EngineSettings] VFS read failed: {ex.Message}");
            }

            return null;
        }

        private static void ApplyCulling()
        {
            GameRenderer.CullMode = Current._instanceCullMode;
            GameRenderer.EnableOcclusionCulling = Current._enableOcclusionCulling;
        }

        private static void ApplyLighting()
        {
            GameRenderer.SoftShadowUmbraFloor = Current._softShadowUmbraFloor;
        }

        private static GameRenderer.InstanceCullMode NormalizeCullMode(int? mode, bool? enableGpuBvh)
        {
            if (mode.HasValue && Enum.IsDefined(typeof(GameRenderer.InstanceCullMode), mode.Value))
                return (GameRenderer.InstanceCullMode)mode.Value;
            // Legacy files without InstanceCullMode: keep BVH on by default unless explicitly disabled.
            if (enableGpuBvh == false)
                return GameRenderer.InstanceCullMode.InstanceCull;
            return GameRenderer.InstanceCullMode.GpuBvhCull;
        }

        private sealed class EngineSettingsDto
        {
            public GraphicsPreset GraphicsPreset { get; set; } = GraphicsPreset.Custom;
            public TextureQuality TextureQuality { get; set; } = TextureQuality.Ultra;
            public ShaderQuality ShaderQuality { get; set; } = ShaderQuality.High;
            public ShadowQuality ShadowQuality { get; set; } = ShadowQuality.Ultra;
            public AntiAliasingQuality SceneAntiAliasing { get; set; } = AntiAliasingQuality.Off;
            public AntiAliasingQuality GuiAntiAliasing { get; set; } = AntiAliasingQuality.Off;
            public AiScalingMode AiScaling { get; set; } = AiScalingMode.None;
            public float RenderScale { get; set; } = 0.67f;
            public PostEffectQuality BloomQuality { get; set; } = PostEffectQuality.Mid;
            public PostEffectQuality LensFlareQuality { get; set; } = PostEffectQuality.Mid;
            public bool VolumetricLighting { get; set; }
            public int ResolutionWidth { get; set; } = 1920;
            public int ResolutionHeight { get; set; } = 1080;
            public bool? Fullscreen { get; set; }
            public bool MultiThreadedGraphUpdate { get; set; }
            public bool MultiThreadedRender { get; set; }
            /// <summary><see cref="GameRenderer.InstanceCullMode"/> as int. Null = legacy file.</summary>
            public int? InstanceCullMode { get; set; }
            /// <summary>Legacy / companion flag for BVH enable.</summary>
            public bool? EnableGpuBvhCull { get; set; }
            /// <summary>Prev-frame Hi-Z occlusion. Null = legacy file (default on).</summary>
            public bool? EnableOcclusionCulling { get; set; }
            /// <summary>Soft 12% umbra floor. Null = legacy (default off = hard black umbras).</summary>
            public bool? SoftShadowUmbraFloor { get; set; }
            /// <summary>Budget category: fixed point-shadow slot pool. Null = off.</summary>
            public bool? ShadowBudgetEnabled { get; set; }
            /// <summary>Budget category: number of shadow slots. Null = 3.</summary>
            public int? ShadowBudgetMaxLights { get; set; }
            /// <summary>Budget category: number of spot shadow slots. Null = 3.</summary>
            public int? ShadowBudgetMaxSpotLights { get; set; }
            /// <summary>GUI frame profiler. Null = off.</summary>
            public bool? GuiProfile { get; set; }
            /// <summary>Present without waiting for the display. Null = off.</summary>
            public bool? PresentUncapped { get; set; }
            /// <summary>Play HUD drawn during play. Null = on.</summary>
            public bool? PlayHud { get; set; }
            /// <summary>Comma-separated HUD element names not drawn during play. Null = none.</summary>
            public string? HudHidden { get; set; }
        }
    }
}
