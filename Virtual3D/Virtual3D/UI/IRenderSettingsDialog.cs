using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.UI;
using VirtualEditor;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    public class IRenderSettingsDialog : IWindow
    {
        private const float DefaultSplit = 148f;
        private const float FormPadding = 12f;

        private enum RenderSettingsCategory
        {
            Shadows,
            RayTracing,
            Environment,
            PostProcessing,
            Volumetrics,
            Performance,
            Viewport,
            Advanced
        }

        // Atlas VSM UI is disabled — traditional CSM / 2D / cube maps only.
        // private ICheckbox _chkVsm = null!;
        // private ICheckbox _chkVsmPointOnly = null!;
        // private ICheckbox _chkVsmDebug = null!;
        private ICheckbox _chkShadowCache = null!;
        // private EnumSelector _selectAtlasSize = null!;
        // private TextLabel _lblAtlasValue = null!;
        // private EnumSelector _selectVsmQualityDir = null!;
        // private TextLabel _lblVirtDirValue = null!;
        // private EnumSelector _selectVsmQualitySpot = null!;
        // private TextLabel _lblVirtSpotValue = null!;
        // private EnumSelector _selectVsmQuality = null!;
        // private TextLabel _lblVirtPointValue = null!;
        private ICheckbox _chkHalfResShading = null!;
        private ICheckbox _chkHalfResResolve = null!;
        private ICheckbox _chkResolveTileSkip = null!;
        private EnumSelector _selectSceneMsaa = null!;
        private TextLabel _lblSceneMsaa = null!;
        private EnumSelector _selectOverlayMsaa = null!;
        private TextLabel _lblOverlayMsaa = null!;
        private EnumSelector _selectEditorGuiMsaa = null!;
        private TextLabel _lblEditorGuiMsaa = null!;
        private EnumSelector _selectGameGuiMsaa = null!;
        private TextLabel _lblGameGuiMsaa = null!;
        private ICheckbox _chkGpuDrivenInstances = null!;
        private EnumSelector _selectCullMode = null!;
        private ICheckbox _chkEnableGpuBvhCull = null!;
        private ICheckbox _chkEnableOcclusionCulling = null!;
        private ICheckbox _chkSoftShadowUmbraFloor = null!;
        private ICheckbox _chkShowViewportGrid = null!;
        // Classic Mesh LOD / ODO are globally retired (GameRenderer getters always false).
        // private ICheckbox _chkMeshLod = null!;
        // private ICheckbox _chkOdo = null!;
        // Editor always skips the command cache, so this toggle has no effect in the editor.
        // private ICheckbox _chkDisableCommandCache = null!;
        private ICheckbox _chkVolumetricFog = null!;
        private NumberInput _txtVolShadowContrast = null!;
        private NumberInput _txtVolShadowSoftness = null!;
        private NumberInput _txtVolScatteringScale = null!;
        private NumberInput _txtVolShadowFloor = null!;
        private ICheckbox _chkVolTemporal = null!;
        private NumberInput _txtVolTemporalBlend = null!;
        private UIControl[] _volumetricControls = Array.Empty<UIControl>();
        private ICheckbox _chkEmissiveBloom = null!;
        private ICheckbox _chkGtao = null!;
        private NumberInput _txtGtaoRadius = null!;
        private NumberInput _txtGtaoIntensity = null!;
        private NumberInput _txtGtaoQuality = null!;
        private NumberInput _txtBloomIntensity = null!;
        private NumberInput _txtBloomBlurRadius = null!;
        private NumberInput _txtBloomPasses = null!;
        private NumberInput _txtBloomBoost = null!;
        private NumberInput _txtBloomThreshold = null!;
        private EnumSelector _upscaleSelector = null!;
        private NumberInput _txtRenderScale = null!;
        private EnumSelector _selectEnvironmentType = null!;
        private ICheckbox _chkEnableIbl = null!;
        private IVBox _hdrSkyboxSection = null!;
        private HdrAssetDropSlot _hdrDropSlot = null!;
        private NumberInput _txtHdrBrightness = null!;
        private IHBox _environmentColorRow = null!;
        private EnvironmentColorSwatch _environmentColorSwatch = null!;
        private IVBox _pbrSkySection = null!;
        private EnumSelector _selectPbrTimePreset = null!;
        private NumberInput _txtPbrTime = null!;
        private NumberInput _txtPbrDay = null!;
        private NumberInput _txtPbrLatitude = null!;
        private NumberInput _txtPbrLongitude = null!;
        private NumberInput _txtPbrPlayRate = null!;
        private ICheckbox _chkCloudsEnabled = null!;
        private EnumSelector _selectCloudAmount = null!;
        private EnumSelector _selectCloudQuality = null!;
        private EnumSelector _selectCloudWind = null!;
        private ICheckbox _chkLightShafts = null!;
        private EnumSelector _selectShaftStrength = null!;
        private UIControl _shaftStrengthRow = null!;
        private NumberInput _txtCloudCenterX = null!;
        private NumberInput _txtCloudCenterY = null!;
        private NumberInput _txtCloudCenterZ = null!;
        private NumberInput _txtCloudExtentX = null!;
        private NumberInput _txtCloudExtentY = null!;
        private NumberInput _txtCloudExtentZ = null!;
        private NumberInput _txtCloudSeed = null!;
        private ICheckbox _chkRainEnabled = null!;
        private EnumSelector _selectRainPreset = null!;
        private bool _applyingRainPreset;
        private NumberInput _txtRainIntensity = null!;
        private NumberInput _txtRainWindX = null!;
        private NumberInput _txtRainWindZ = null!;
        private NumberInput _txtRainPuddleAmount = null!;
        private NumberInput _txtRainPuddleRadius = null!;
        private NumberInput _txtRainPuddleFade = null!;
        private NumberInput _txtRainBoxHeight = null!;
        private NumberInput _txtRainFallBase = null!;
        private NumberInput _txtRainFallBoost = null!;
        private NumberInput _txtRainStreakDensity = null!;
        private NumberInput _txtRainSplashRate = null!;
        private NumberInput _txtRainVolumeStrength = null!;
        private NumberInput _txtRainLensStrength = null!;
        private NumberInput _txtRainWetGain = null!;
        private NumberInput _txtRainWetLoss = null!;
        private ICheckbox _chkRainIndoor = null!;
        private ICheckbox _chkRainSplashes = null!;
        private ICheckbox _chkRainLens = null!;
        private ICheckbox _chkRainVolume = null!;
        private IVBox _rainSection = null!;
        private ICheckbox _chkRtReflections = null!;
        private ICheckbox _chkRtBillboardReflections = null!;
        private ICheckbox _chkRtShadows = null!;
        private ICheckbox _chkRtFillLights = null!;
        private ICheckbox _chkRtDenoise = null!;
        private ICheckbox _chkRtTemporal = null!;
        private NumberInput _txtRtBounces = null!;
        private NumberInput _txtRtMaxDistance = null!;
        private NumberInput _txtRtShadowBias = null!;
        private NumberInput _txtRtRoughnessScale = null!;
        private NumberInput _txtRtRoughnessBias = null!;
        private NumberInput _txtRtMetallicScale = null!;
        private NumberInput _txtRtMetallicBias = null!;
        private NumberInput _txtRtReflectionSoftness = null!;
        private NumberInput _txtRtMetallicMin = null!;
        private NumberInput _txtRtIndirect = null!;
        private NumberInput _txtRtEnvIntensity = null!;
        private NumberInput _txtRtDenoisePasses = null!;
        private ICheckbox _chkRtDielectric = null!;
        private ICheckbox _chkRtSkyboxReflections = null!;
        private ICheckbox _chkRtAntiAliasing = null!;
        private ICheckbox _chkRtDistanceAa = null!;
        private ICheckbox _chkRtWater = null!;
        private ICheckbox _chkRtWaterHybridSsr = null!;
        private NumberInput _txtRtTraceScale = null!;
        private ICheckbox _chkRtTlasFrustumCull = null!;
        private ICheckbox _chkRtSer = null!;
        private ICheckbox _chkRtFirefly = null!;
        private NumberInput _txtRtTlasCullDistance = null!;
        private NumberInput _txtRtFireflyThreshold = null!;
        private NumberInput _txtRtFireflyMix = null!;
        private NumberInput _txtRtSpatialStrength = null!;
        private NumberInput _txtRtDepthSensitivity = null!;
        private NumberInput _txtRtNormalSensitivity = null!;
        private NumberInput _txtRtLumaSensitivity = null!;
        private NumberInput _txtRtTemporalHistory = null!;
        private EnumSelector _selectRtSetup = null!;
        private EnumSelector _selectRtReflection = null!;
        private bool _applyingRtSetup;
        private bool _applyingRtReflection;
        private TextLabel _lblHint = null!;
        private bool _syncingEnvironmentUi;

        // private UIControl[] _vsmControls = Array.Empty<UIControl>();
        private UIControl[] _bloomControls = Array.Empty<UIControl>();
        private readonly Dictionary<RenderSettingsCategory, IVBox> _categoryPanels = new();

        private ISplitter _splitter = null!;
        private ICategorySelector _categorySelector = null!;
        private UIControl _rightPanel = null!;
        private IScrollContainer _settingsScroll = null!;
        private RenderSettingsCategory _activeCategory = RenderSettingsCategory.Shadows;
        private float _formWidth = 500f;
        private bool _splitInitialized;

        public IRenderSettingsDialog()
        {
            Title = Loc.T("Render Settings");
            Size = new Vector2(720, 560);
            ShowCloseButton = true;
            IsResizable = true;
            EnableScrollbar = false;
            FooterHeight = 0;

            BuildCategoryPanels();

            _splitter = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                KeepSplitPointFixed = true,
                MinChildSize = 110f
            };

            _categorySelector = new ICategorySelector();
            foreach (RenderSettingsCategory category in Enum.GetValues<RenderSettingsCategory>())
            {
                var captured = category;
                var item = _categorySelector.AddItem(CategoryLabel(captured), () => SelectCategory(captured));
                if (captured == RenderSettingsCategory.Shadows)
                    item.IsSelected = true;
            }
            _splitter.Control1 = _categorySelector;

            _rightPanel = new UIControl
            {
                ClipsContent = true
            };

            _settingsScroll = new IScrollContainer
            {
                AllowScrolling = true,
                ClipsContent = true,
                Position = Vector2.Zero
            };
            _rightPanel.AddChild(_settingsScroll);
            _splitter.Control2 = _rightPanel;
            AddChild(_splitter);

            SelectCategory(RenderSettingsCategory.Shadows);
            // UpdateVsmSectionEnabled();
            UpdateBloomSectionEnabled();
            UpdateVolumetricSectionEnabled();
            UpdateEnvironmentColorVisibility();
            UpdateHdrSkyboxVisibility();
            UpdatePbrSkyVisibility();
        }

        private void BuildCategoryPanels()
        {
            var shadows = CreateCategoryPanel(RenderSettingsCategory.Shadows);
            shadows.AddChild(SectionLabel("Shadows"));
            shadows.AddChild(HintLabel("Traditional maps: CSM for directional, 2D for spot, cubemaps for point lights. Atlas VSM is disabled."));
            // _chkVsm = AddCheckbox(shadows, "Virtual Shadow Maps (VSM)", GameRenderer.EnableVirtualShadowMaps);
            // _chkVsm.OnValueChanged = v =>
            // {
            //     GameRenderer.EnableVirtualShadowMaps = v;
            //     UpdateVsmSectionEnabled();
            //     InvalidateRenderer();
            //     GameRenderer.Current?.RasterManager?.InvalidateResolveCaches();
            //     _lblHint.Text = HintText();
            // };
            // _chkVsmPointOnly = AddCheckbox(shadows, "VSM Point Lights Only (directional = traditional map)", GameRenderer.VsmPointLightsOnly);
            // _chkVsmPointOnly.OnValueChanged = v =>
            // {
            //     GameRenderer.VsmPointLightsOnly = v;
            //     GameRenderer.Current?.RasterManager?.InvalidateResolveCaches();
            //     InvalidateRenderer();
            //     _lblHint.Text = HintText();
            // };
            // _chkVsmDebug = AddCheckbox(shadows, "VSM Debug (gray=no page, black=shadow)", GameRenderer.VsmDebugVisualize);
            // _chkVsmDebug.OnValueChanged = v =>
            // {
            //     GameRenderer.VsmDebugVisualize = v;
            //     if (!v)
            //     {
            //         GameRenderer.VsmDebugShowAtlasDepth = false;
            //         GameRenderer.VsmDebugShowReceiverDepth = false;
            //     }
            //     InvalidateRenderer();
            //     _lblHint.Text = HintText();
            // };
            // AddCheckbox(shadows, "VSM Debug — show atlas depth", GameRenderer.VsmDebugShowAtlasDepth).OnValueChanged = v =>
            // {
            //     GameRenderer.VsmDebugShowAtlasDepth = v;
            //     if (v) GameRenderer.VsmDebugVisualize = true;
            //     InvalidateRenderer();
            // };
            _chkShadowCache = AddCheckbox(shadows, "Shadow Map Cache", GameRenderer.EnableShadowMapCache);
            _chkShadowCache.OnValueChanged = v =>
            {
                GameRenderer.EnableShadowMapCache = v;
                InvalidateRenderer();
            };

            // shadows.AddChild(SectionLabel("Virtual Shadow Maps"));
            // var atlasRow = AddEnumSelectorRow(shadows, "Physical Atlas", typeof(AtlasSize), GetAtlasSizeEnum(GameRenderer.Vsm.PhysicalAtlasRes), out _selectAtlasSize, out _lblAtlasValue);
            // _lblAtlasValue.Text = $"({GameRenderer.Vsm.PhysicalAtlasRes})";
            // _selectAtlasSize.OnValueChanged = _ => ApplyVsmFields();
            // var virtDirRow = AddEnumSelectorRow(shadows, "Virtual Res — Directional", typeof(VSMQuality),
            //     GetVSMQualityEnum(GameRenderer.Vsm.VirtualResDirectional), out _selectVsmQualityDir, out _lblVirtDirValue);
            // _lblVirtDirValue.Text = $"({GameRenderer.Vsm.VirtualResDirectional})";
            // _selectVsmQualityDir.OnValueChanged = _ => ApplyVsmFields();
            // var virtSpotRow = AddEnumSelectorRow(shadows, "Virtual Res — Spot", typeof(VSMQuality),
            //     GetVSMQualityEnum(GameRenderer.Vsm.VirtualResSpot), out _selectVsmQualitySpot, out _lblVirtSpotValue);
            // _lblVirtSpotValue.Text = $"({GameRenderer.Vsm.VirtualResSpot})";
            // _selectVsmQualitySpot.OnValueChanged = _ => ApplyVsmFields();
            // var virtPointRow = AddEnumSelectorRow(shadows, "Virtual Res — Point", typeof(VSMQuality),
            //     GetVSMQualityEnum(GameRenderer.Vsm.VirtualResPointFace), out _selectVsmQuality, out _lblVirtPointValue);
            // _lblVirtPointValue.Text = $"({GameRenderer.Vsm.VirtualResPointFace})";
            // _selectVsmQuality.OnValueChanged = _ => ApplyVsmFields();
            // _vsmControls = new UIControl[] { _chkVsmPointOnly, atlasRow, virtDirRow, virtSpotRow, virtPointRow };
            // var btnAutoAtlas = new IButton { Text = "Auto VSM Atlas", Size = new Vector2(130, 28), TextScale = 0.65f };
            // btnAutoAtlas.OnClick = AutoConfigureVsmAtlas;
            // shadows.AddChild(btnAutoAtlas);

            var rayTracing = CreateCategoryPanel(RenderSettingsCategory.RayTracing);
            rayTracing.AddChild(SectionLabel("Ray Tracing (Vulkan)"));
            rayTracing.AddChild(HintLabel("Tracing/denoise pack and reflection look are independent. Manual edits switch that dropdown to Custom."));
            var rtSetupRow = new IHBox { Size = new Vector2(_formWidth, 28), Interval = 10, AutoSizeChildren = false };
            rtSetupRow.AddChild(new TextLabel { Text = Loc.T("Raytracing Setup"), Size = new Vector2(180, 28), TextScale = 0.7f });
            _selectRtSetup = new EnumSelector(typeof(RaytracingSetup))
            {
                Size = new Vector2(_formWidth - 190, 28),
                SelectedValue = RtSettings.Setup,
                ShowTypePrefix = false,
                TextScale = 0.7f
            };
            _selectRtSetup.OnValueChanged = v =>
            {
                if (_applyingRtSetup) return;
                var setup = (RaytracingSetup)v;
                if (setup == RaytracingSetup.Custom)
                    return;
                _applyingRtSetup = true;
                RtSettings.ApplySetup(setup);
                SyncFromRenderer();
                _applyingRtSetup = false;
                DirtyRt();
            };
            rtSetupRow.AddChild(_selectRtSetup);
            rayTracing.AddChild(rtSetupRow);

            var rtReflectionRow = new IHBox { Size = new Vector2(_formWidth, 28), Interval = 10, AutoSizeChildren = false };
            rtReflectionRow.AddChild(new TextLabel { Text = Loc.T("Reflections"), Size = new Vector2(180, 28), TextScale = 0.7f });
            _selectRtReflection = new EnumSelector(typeof(RtReflectionQuality))
            {
                Size = new Vector2(_formWidth - 190, 28),
                SelectedValue = RtSettings.ReflectionQuality,
                ShowTypePrefix = false,
                TextScale = 0.7f
            };
            _selectRtReflection.OnValueChanged = v =>
            {
                if (_applyingRtReflection) return;
                var quality = (RtReflectionQuality)v;
                if (quality == RtReflectionQuality.Custom)
                    return;
                _applyingRtReflection = true;
                RtSettings.ApplyReflectionQuality(quality);
                SyncFromRenderer();
                _applyingRtReflection = false;
                DirtyRt();
            };
            rtReflectionRow.AddChild(_selectRtReflection);
            rayTracing.AddChild(rtReflectionRow);

            _chkRtReflections = AddCheckbox(rayTracing, "Enable Reflections", RtSettings.EnableReflections);
            _chkRtReflections.OnValueChanged = v => { RtSettings.EnableReflections = v; DirtyRt(); };
            _chkRtBillboardReflections = AddCheckbox(rayTracing, "Billboard Reflections", RtSettings.EnableBillboardReflections);
            _chkRtBillboardReflections.OnValueChanged = v => { RtSettings.EnableBillboardReflections = v; DirtyRt(); };
            _chkRtShadows = AddCheckbox(rayTracing, "Shadows", RtSettings.EnableShadows);
            _chkRtShadows.OnValueChanged = v => { RtSettings.EnableShadows = v; MarkRtCustom(); DirtyRt(); };
            _chkRtFillLights = AddCheckbox(rayTracing, "Other lights add light", RtSettings.EnableFillLights);
            _chkRtFillLights.OnValueChanged = v => { RtSettings.EnableFillLights = v; MarkRtCustom(); DirtyRt(); };
            _chkRtDielectric = AddCheckbox(rayTracing, "Glossy dielectric reflections", RtSettings.EnableDielectricReflections);
            _chkRtDielectric.OnValueChanged = v => { RtSettings.EnableDielectricReflections = v; MarkRtReflectionCustom(); DirtyRt(); };
            _chkRtSkyboxReflections = AddCheckbox(rayTracing, "Cubemap sky in reflections", RtSettings.EnableSkyboxReflections);
            _chkRtSkyboxReflections.OnValueChanged = v => { RtSettings.EnableSkyboxReflections = v; DirtyRt(); };
            _txtRtBounces = AddIntField(rayTracing, "Bounce Count", RtSettings.BounceCount, RtSettings.MinBounces, RtSettings.MaxBounces);
            _txtRtBounces.OnTextChanged = _ => ApplyRtFields();
            _txtRtMaxDistance = AddFloatField(rayTracing, "Max Ray Distance", RtSettings.MaxRayDistance, 1f, 1_000_000f);
            _txtRtMaxDistance.OnTextChanged = _ => ApplyRtFields();
            _txtRtShadowBias = AddFloatField(rayTracing, "Shadow Ray Bias", RtSettings.ShadowRayBias, 0.0001f, 0.25f);
            _txtRtShadowBias.OnTextChanged = _ => ApplyRtFields();

            rayTracing.AddChild(SectionLabel("Materials"));
            rayTracing.AddChild(HintLabel("Scale then add bias on every hit. Scale 0 + bias 0.4 forces all surfaces to 0.4."));
            _txtRtRoughnessScale = AddFloatField(rayTracing, "Roughness Scale", RtSettings.RoughnessScale, 0f, 4f);
            _txtRtRoughnessScale.OnTextChanged = _ => ApplyRtFields();
            _txtRtRoughnessBias = AddFloatField(rayTracing, "Roughness Bias", RtSettings.RoughnessBias, -1f, 1f);
            _txtRtRoughnessBias.OnTextChanged = _ => ApplyRtFields();
            _txtRtMetallicScale = AddFloatField(rayTracing, "Metallic Scale", RtSettings.MetallicScale, 0f, 4f);
            _txtRtMetallicScale.OnTextChanged = _ => ApplyRtFields();
            _txtRtMetallicBias = AddFloatField(rayTracing, "Metallic Bias", RtSettings.MetallicBias, -1f, 1f);
            _txtRtMetallicBias.OnTextChanged = _ => ApplyRtFields();

            rayTracing.AddChild(SectionLabel("Reflections"));
            rayTracing.AddChild(HintLabel("Softness 0 is a sharp mirror. Raise it for GGX gloss; keep Temporal on so samples integrate into a blur."));
            _txtRtReflectionSoftness = AddFloatField(rayTracing, "Reflection Softness", RtSettings.ReflectionSoftness, 0f, 4f);
            _txtRtReflectionSoftness.OnTextChanged = _ => ApplyRtReflectionFields();
            _txtRtMetallicMin = AddFloatField(rayTracing, "Reflect Min Metallic", RtSettings.ReflectionMetallicMin, 0f, 1f);
            _txtRtMetallicMin.OnTextChanged = _ => ApplyRtReflectionFields();
            _txtRtIndirect = AddFloatField(rayTracing, "Indirect Scale", RtSettings.IndirectScale, 0f, 4f);
            _txtRtIndirect.OnTextChanged = _ => ApplyRtFields();
            _txtRtEnvIntensity = AddFloatField(rayTracing, "Environment Intensity", RtSettings.EnvIntensity, 0f, 8f);
            _txtRtEnvIntensity.OnTextChanged = _ => ApplyRtFields();

            rayTracing.AddChild(SectionLabel("Denoiser"));
            rayTracing.AddChild(HintLabel("Off leaves the raw ray image. Temporal and spatial filters both skip."));
            _chkRtDenoise = AddCheckbox(rayTracing, "Denoiser", RtSettings.EnableDenoise);
            _chkRtDenoise.OnValueChanged = v => { RtSettings.EnableDenoise = v; MarkRtCustom(); DirtyRt(); };
            _txtRtDenoisePasses = AddIntField(rayTracing, "Denoise Passes", RtSettings.DenoisePasses, RtSettings.MinDenoisePasses, RtSettings.MaxDenoisePasses);
            _txtRtDenoisePasses.OnTextChanged = _ => ApplyRtFields();
            _chkRtFirefly = AddCheckbox(rayTracing, "Firefly Clamp", RtSettings.EnableFireflyClamp);
            _chkRtFirefly.OnValueChanged = v => { RtSettings.EnableFireflyClamp = v; MarkRtCustom(); DirtyRt(); };
            _txtRtFireflyThreshold = AddFloatField(rayTracing, "Firefly Threshold", RtSettings.FireflyThreshold, 0.5f, 8f);
            _txtRtFireflyThreshold.OnTextChanged = _ => ApplyRtFields();
            _txtRtFireflyMix = AddFloatField(rayTracing, "Firefly Mix", RtSettings.FireflyMix, 0f, 1f);
            _txtRtFireflyMix.OnTextChanged = _ => ApplyRtFields();
            _txtRtSpatialStrength = AddFloatField(rayTracing, "Spatial Strength", RtSettings.SpatialStrength, 0.1f, 4f);
            _txtRtSpatialStrength.OnTextChanged = _ => ApplyRtFields();
            _txtRtDepthSensitivity = AddFloatField(rayTracing, "Depth Sensitivity", RtSettings.DepthSensitivity, 0.1f, 4f);
            _txtRtDepthSensitivity.OnTextChanged = _ => ApplyRtFields();
            _txtRtNormalSensitivity = AddFloatField(rayTracing, "Normal Sensitivity", RtSettings.NormalSensitivity, 0.1f, 4f);
            _txtRtNormalSensitivity.OnTextChanged = _ => ApplyRtFields();
            _txtRtLumaSensitivity = AddFloatField(rayTracing, "Luma Sensitivity", RtSettings.LumaSensitivity, 0.1f, 4f);
            _txtRtLumaSensitivity.OnTextChanged = _ => ApplyRtFields();
            _chkRtTemporal = AddCheckbox(rayTracing, "Temporal Accumulate", RtSettings.EnableTemporal);
            _chkRtTemporal.OnValueChanged = v => { RtSettings.EnableTemporal = v; MarkRtCustom(); DirtyRt(); };
            _txtRtTemporalHistory = AddFloatField(rayTracing, "Temporal History", RtSettings.TemporalHistory, 0f, 0.99f);
            _chkRtAntiAliasing = AddCheckbox(rayTracing, "RT Anti-Aliasing", RtSettings.EnableRtAntiAliasing);
            _chkRtAntiAliasing.OnValueChanged = v => { RtSettings.EnableRtAntiAliasing = v; DirtyRt(); };
            _chkRtDistanceAa = AddCheckbox(rayTracing, "Distance RT AA", RtSettings.EnableDistanceRtAa);
            _chkRtDistanceAa.OnValueChanged = v => { RtSettings.EnableDistanceRtAa = v; DirtyRt(); };
            _chkRtWater = AddCheckbox(rayTracing, "Enable RT Water", RtSettings.EnableRtWater);
            _chkRtWater.OnValueChanged = v => { RtSettings.EnableRtWater = v; DirtyRt(); };
            _chkRtWaterHybridSsr = AddCheckbox(rayTracing, "RT Water Hybrid SSR", RtSettings.EnableRtWaterHybridSsr);
            _chkRtWaterHybridSsr.OnValueChanged = v => { RtSettings.EnableRtWaterHybridSsr = v; DirtyRt(); };
            rayTracing.AddChild(SectionLabel("Performance"));
            rayTracing.AddChild(HintLabel("Trace scale is relative to raster/FSR render size (1.0 = match). Below 1 upsamples before denoise. TLAS cull: 0 = off."));
            _txtRtTraceScale = AddFloatField(rayTracing, "RT Trace Scale", RtSettings.TraceResolutionScale,
                RtSettings.MinTraceResolutionScale, RtSettings.MaxTraceResolutionScale);
            _txtRtTraceScale.OnTextChanged = _ => ApplyRtFields();
            _chkRtTlasFrustumCull = AddCheckbox(rayTracing, "TLAS Frustum Cull", RtSettings.EnableTlasFrustumCull);
            _chkRtTlasFrustumCull.OnValueChanged = v => { RtSettings.EnableTlasFrustumCull = v; MarkRtCustom(); DirtyRt(); };
            _chkRtSer = AddCheckbox(rayTracing, "SER (Shader Execution Reorder)", RtSettings.EnableSer);
            _chkRtSer.OnValueChanged = v => { RtSettings.EnableSer = v; MarkRtCustom(); DirtyRt(); };
            _txtRtTlasCullDistance = AddFloatField(rayTracing, "TLAS Cull Distance", RtSettings.TlasCullDistance, 0f, 1_000_000f);
            _txtRtTlasCullDistance.OnTextChanged = _ => ApplyRtFields();
            _txtRtTemporalHistory.OnTextChanged = _ => ApplyRtFields();

            var environment = CreateCategoryPanel(RenderSettingsCategory.Environment);
            environment.AddChild(SectionLabel("Environment"));
            var envTypeRow = new IHBox { Size = new Vector2(_formWidth, 28), Interval = 10, AutoSizeChildren = false };
            envTypeRow.AddChild(new TextLabel { Text = Loc.T("Environment Type"), Size = new Vector2(180, 28), TextScale = 0.7f });
            _selectEnvironmentType = new EnumSelector(typeof(EnvironmentType))
            {
                Size = new Vector2(_formWidth - 190, 28),
                SelectedValue = GameRenderer.ActiveEnvironmentType,
                ShowTypePrefix = false,
                TextScale = 0.7f
            };
            _selectEnvironmentType.OnValueChanged = v =>
            {
                GameRenderer.ActiveEnvironmentType = (EnvironmentType)v;
                UpdateEnvironmentColorVisibility();
                UpdateHdrSkyboxVisibility();
                UpdatePbrSkyVisibility();
                if (GameRenderer.UsesPbrSky)
                {
                    PbrSkySettings.ForceIblRebake = true;
                    PbrSkySettings.LastIblBakeHours = float.NaN;
                }
                MarkSceneRenderSettingsDirty();
                InvalidateRenderer();
            };
            envTypeRow.AddChild(_selectEnvironmentType);
            environment.AddChild(envTypeRow);

            _chkEnableIbl = AddCheckbox(environment, "Image-Based Lighting (IBL)", GameRenderer.EnableIBL);
            _chkEnableIbl.OnValueChanged = v =>
            {
                GameRenderer.EnableIBL = v;
                MarkSceneRenderSettingsDirty();
                InvalidateRenderer();
            };

            environment.AddChild(SectionLabel("Lighting"));
            _chkSoftShadowUmbraFloor = AddCheckbox(
                environment,
                "Soft Shadow Umbra Floor",
                GameRenderer.SoftShadowUmbraFloor);
            _chkSoftShadowUmbraFloor.OnValueChanged = v =>
            {
                GameRenderer.SoftShadowUmbraFloor = v;
                EngineSettings.Current.SoftShadowUmbraFloor = v;
                MarkSceneRenderSettingsDirty();
                InvalidateRenderer();
            };

            _hdrSkyboxSection = new IVBox
            {
                Size = new Vector2(_formWidth + FormPadding * 2f, 110),
                Padding = Vector4.Zero,
                Interval = 4,
                AutoSizeChildren = false
            };
            _hdrSkyboxSection.AddChild(new TextLabel
            {
                Text = Loc.T("HDR Skybox"),
                Size = new Vector2(_formWidth, 20),
                TextScale = 0.7f
            });
            _hdrDropSlot = new HdrAssetDropSlot
            {
                Size = new Vector2(_formWidth, 48),
                AssetPath = GameRenderer.EnvironmentHdrPath ?? ""
            };
            _hdrDropSlot.OnPathDropped = path =>
            {
                GameRenderer.EnvironmentHdrPath = Virtual3D.Core.ResourceManager.NormalizePath(path);
                _hdrDropSlot.AssetPath = GameRenderer.EnvironmentHdrPath;
                MarkSceneRenderSettingsDirty();
                GlobalWindows.SceneView?.RequestEnvironmentHdrReload();
                InvalidateRenderer();
            };
            _hdrSkyboxSection.AddChild(_hdrDropSlot);
            _txtHdrBrightness = AddFloatField(_hdrSkyboxSection, "HDR IBL Brightness", GameRenderer.EnvironmentHdrBrightness, 0.05f, 8f);
            _txtHdrBrightness.OnTextChanged = _ =>
            {
                if (_syncingEnvironmentUi) return;
                GameRenderer.EnvironmentHdrBrightness = (float)_txtHdrBrightness.Value;
                MarkSceneRenderSettingsDirty();
                InvalidateRenderer();
            };
            environment.AddChild(_hdrSkyboxSection);

            _environmentColorRow = new IHBox { Size = new Vector2(_formWidth, 28), Interval = 10, AutoSizeChildren = false };
            _environmentColorRow.AddChild(new TextLabel { Text = Loc.T("Background Color"), Size = new Vector2(180, 28), TextScale = 0.7f });
            var color = GameRenderer.EnvironmentColor;
            _environmentColorSwatch = new EnvironmentColorSwatch
            {
                Size = new Vector2(22, 22),
                Color = new Vector4(color, 1f)
            };
            _environmentColorSwatch.OnClick = OpenEnvironmentColorPicker;
            _environmentColorRow.AddChild(_environmentColorSwatch);
            environment.AddChild(_environmentColorRow);

            _pbrSkySection = new IVBox
            {
                Size = new Vector2(_formWidth + FormPadding * 2f, 200),
                Padding = Vector4.Zero,
                Interval = 8,
                AutoSizeChildren = false
            };
            _pbrSkySection.AddChild(SectionLabel("PBR Sky (SunCalc / Meeus)"));
            AddEnumSelectorRow(_pbrSkySection, "Time of Day", typeof(PbrSkyTimePreset),
                PbrSkySettings.DetectTimePreset(), out _selectPbrTimePreset, out _);
            _selectPbrTimePreset.OnValueChanged = v =>
            {
                if (_syncingEnvironmentUi) return;
                var preset = (PbrSkyTimePreset)v;
                if (preset == PbrSkyTimePreset.Custom)
                    return;
                PbrSkySettings.ApplyTimePreset(preset);
                MarkSceneRenderSettingsDirty();
                InvalidateRenderer();
            };
            _txtPbrTime = AddFloatField(_pbrSkySection, "Time (hours)", PbrSkySettings.TimeOfDayHours, 0f, 23.999f);
            _txtPbrTime.OnTextChanged = _ =>
            {
                if (_syncingEnvironmentUi) return;
                PbrSkySettings.TimeOfDayHours = (float)_txtPbrTime.Value;
                PbrSkySettings.ForceIblRebake = true;
                PbrSkySettings.Tick(0f);
                MarkSceneRenderSettingsDirty();
                InvalidateRenderer();
            };
            _txtPbrDay = AddIntField(_pbrSkySection, "Day of Year", PbrSkySettings.DayOfYear, 1, 366);
            _txtPbrDay.OnTextChanged = _ =>
            {
                PbrSkySettings.DayOfYear = Math.Clamp((int)_txtPbrDay.Value, 1, 366);
                PbrSkySettings.ForceIblRebake = true;
                PbrSkySettings.Tick(0f);
                MarkSceneRenderSettingsDirty();
                InvalidateRenderer();
            };
            _txtPbrLatitude = AddFloatField(_pbrSkySection, "Latitude (deg)", PbrSkySettings.LatitudeDeg, -89f, 89f);
            _txtPbrLatitude.OnTextChanged = _ =>
            {
                PbrSkySettings.LatitudeDeg = (float)_txtPbrLatitude.Value;
                PbrSkySettings.ForceIblRebake = true;
                PbrSkySettings.Tick(0f);
                MarkSceneRenderSettingsDirty();
                InvalidateRenderer();
            };
            _txtPbrLongitude = AddFloatField(_pbrSkySection, "Longitude (deg)", PbrSkySettings.LongitudeDeg, -180f, 180f);
            _txtPbrLongitude.OnTextChanged = _ =>
            {
                PbrSkySettings.LongitudeDeg = (float)_txtPbrLongitude.Value;
                PbrSkySettings.ForceIblRebake = true;
                PbrSkySettings.Tick(0f);
                MarkSceneRenderSettingsDirty();
                InvalidateRenderer();
            };
            _txtPbrPlayRate = AddFloatField(_pbrSkySection, "Play Rate (hours/sec)", PbrSkySettings.PlayRate, 0f, 24f);
            _txtPbrPlayRate.OnTextChanged = _ =>
            {
                PbrSkySettings.PlayRate = (float)_txtPbrPlayRate.Value;
                MarkSceneRenderSettingsDirty();
            };

            _pbrSkySection.AddChild(SectionLabel("Volumetric Clouds (Vulkan)"));
            _chkCloudsEnabled = AddCheckbox(_pbrSkySection, "Enable Volumetric Clouds", CloudSettings.Enabled);
            _chkCloudsEnabled.OnValueChanged = v =>
            {
                CloudSettings.Enabled = v;
                CloudSettings.MarkTemporalDirty();
                MarkSceneRenderSettingsDirty();
                InvalidateRenderer();
            };

            AddEnumSelectorRow(_pbrSkySection, "Cloud Amount", typeof(CloudAmountPreset),
                CloudSettings.DetectAmountPreset(), out _selectCloudAmount, out _);
            _selectCloudAmount.OnValueChanged = v =>
            {
                if (_syncingEnvironmentUi) return;
                var preset = (CloudAmountPreset)v;
                if (preset == CloudAmountPreset.Custom)
                    return;
                CloudSettings.ApplyAmountPreset(preset);
                MarkSceneRenderSettingsDirty();
                InvalidateRenderer();
            };

            AddEnumSelectorRow(_pbrSkySection, "Cloud Quality", typeof(CloudQualityPreset),
                CloudSettings.DetectQualityPreset(), out _selectCloudQuality, out _);
            _selectCloudQuality.OnValueChanged = v =>
            {
                if (_syncingEnvironmentUi) return;
                CloudSettings.ApplyQualityPreset((CloudQualityPreset)v);
                MarkSceneRenderSettingsDirty();
                InvalidateRenderer();
            };

            AddEnumSelectorRow(_pbrSkySection, "Cloud Wind", typeof(CloudWindPreset),
                CloudSettings.DetectWindPreset(), out _selectCloudWind, out _);
            _selectCloudWind.OnValueChanged = v =>
            {
                if (_syncingEnvironmentUi) return;
                var preset = (CloudWindPreset)v;
                if (preset == CloudWindPreset.Custom)
                    return;
                CloudSettings.ApplyWindPreset(preset);
                MarkSceneRenderSettingsDirty();
            };

            _chkLightShafts = AddCheckbox(_pbrSkySection, "Enable Light Shafts (through clouds)", CloudSettings.EnableEpipolarShafts);
            _chkLightShafts.OnValueChanged = v =>
            {
                CloudSettings.EnableEpipolarShafts = v;
                CloudSettings.MarkTemporalDirty();
                UpdateShaftStrengthRowEnabled();
                MarkSceneRenderSettingsDirty();
                InvalidateRenderer();
            };

            _shaftStrengthRow = AddEnumSelectorRow(_pbrSkySection, "Shaft Strength", typeof(CloudShaftStrengthPreset),
                CloudSettings.DetectShaftStrengthPreset(), out _selectShaftStrength, out _);
            _selectShaftStrength.OnValueChanged = v =>
            {
                if (_syncingEnvironmentUi) return;
                var preset = (CloudShaftStrengthPreset)v;
                if (preset == CloudShaftStrengthPreset.Custom)
                    return;
                CloudSettings.ApplyShaftStrengthPreset(preset);
                MarkSceneRenderSettingsDirty();
                InvalidateRenderer();
            };
            UpdateShaftStrengthRowEnabled();

            _txtCloudSeed = AddIntField(_pbrSkySection, "Cloud Seed", CloudSettings.Seed, 0, 999999);
            _txtCloudSeed.OnTextChanged = _ =>
            {
                CloudSettings.Seed = (int)_txtCloudSeed.Value;
                CloudSettings.MarkBakeDirty();
                MarkSceneRenderSettingsDirty();
                InvalidateRenderer();
            };

            _pbrSkySection.AddChild(SectionLabel("Cloud Placement"));
            _txtCloudCenterX = AddFloatField(_pbrSkySection, "Cloud Center X", CloudSettings.Center.X, -200000f, 200000f);
            _txtCloudCenterY = AddFloatField(_pbrSkySection, "Cloud Center Y", CloudSettings.Center.Y, -200000f, 200000f);
            _txtCloudCenterZ = AddFloatField(_pbrSkySection, "Cloud Center Z", CloudSettings.Center.Z, -200000f, 200000f);
            void ApplyCloudCenter()
            {
                CloudSettings.Center = new Vector3(
                    (float)_txtCloudCenterX.Value,
                    (float)_txtCloudCenterY.Value,
                    (float)_txtCloudCenterZ.Value);
                CloudSettings.MarkBakeDirty();
                MarkSceneRenderSettingsDirty();
                InvalidateRenderer();
            }
            _txtCloudCenterX.OnTextChanged = _ => ApplyCloudCenter();
            _txtCloudCenterY.OnTextChanged = _ => ApplyCloudCenter();
            _txtCloudCenterZ.OnTextChanged = _ => ApplyCloudCenter();
            _txtCloudExtentX = AddFloatField(_pbrSkySection, "Cloud Half Ext X", CloudSettings.HalfExtents.X, 10f, 200000f);
            _txtCloudExtentY = AddFloatField(_pbrSkySection, "Cloud Half Ext Y", CloudSettings.HalfExtents.Y, 10f, 200000f);
            _txtCloudExtentZ = AddFloatField(_pbrSkySection, "Cloud Half Ext Z", CloudSettings.HalfExtents.Z, 10f, 200000f);
            void ApplyCloudExtents()
            {
                CloudSettings.HalfExtents = new Vector3(
                    Math.Max(10f, (float)_txtCloudExtentX.Value),
                    Math.Max(10f, (float)_txtCloudExtentY.Value),
                    Math.Max(10f, (float)_txtCloudExtentZ.Value));
                CloudSettings.MarkBakeDirty();
                MarkSceneRenderSettingsDirty();
                InvalidateRenderer();
            }
            _txtCloudExtentX.OnTextChanged = _ => ApplyCloudExtents();
            _txtCloudExtentY.OnTextChanged = _ => ApplyCloudExtents();
            _txtCloudExtentZ.OnTextChanged = _ => ApplyCloudExtents();
            environment.AddChild(_pbrSkySection);

            _rainSection = new IVBox
            {
                Size = new Vector2(_formWidth + FormPadding * 2f, 640),
                Padding = Vector4.Zero,
                Interval = 8,
                AutoSizeChildren = false
            };
            _rainSection.AddChild(SectionLabel("Rain"));
            _rainSection.AddChild(HintLabel("Rain, splashes, and puddles follow the active camera."));

            AddEnumSelectorRow(_rainSection, "Rain Preset", typeof(RainWeatherPreset),
                RainWeatherSettings.DetectPreset(), out _selectRainPreset, out _);
            _selectRainPreset.OnValueChanged = v =>
            {
                if (_applyingRainPreset || _syncingEnvironmentUi)
                    return;
                var preset = (RainWeatherPreset)v;
                if (preset == RainWeatherPreset.Custom)
                    return;
                _applyingRainPreset = true;
                RainWeatherSettings.ApplyPreset(preset);
                SyncRainFieldsFromSettings();
                _applyingRainPreset = false;
                MarkSceneRenderSettingsDirty();
                InvalidateRenderer();
            };

            _chkRainEnabled = AddCheckbox(_rainSection, "Enable Rain", RainWeatherSettings.Enabled);
            _chkRainEnabled.OnValueChanged = v =>
            {
                RainWeatherSettings.Enabled = v;
                RainWeatherSystem.SyncPostProcesses();
                MarkRainCustomIfNeeded();
                MarkSceneRenderSettingsDirty();
                InvalidateRenderer();
            };
            _txtRainIntensity = AddFloatField(_rainSection, "Rain Intensity", RainWeatherSettings.Intensity, 0f, 1f);
            _txtRainIntensity.OnTextChanged = _ =>
            {
                RainWeatherSettings.Intensity = Math.Clamp((float)_txtRainIntensity.Value, 0f, 1f);
                MarkRainCustomIfNeeded();
                MarkSceneRenderSettingsDirty();
            };
            _txtRainWindX = AddFloatField(_rainSection, "Rain Wind X", RainWeatherSettings.Wind.X, -40f, 40f);
            _txtRainWindZ = AddFloatField(_rainSection, "Rain Wind Z", RainWeatherSettings.Wind.Z, -40f, 40f);
            void ApplyRainWind()
            {
                RainWeatherSettings.Wind = new Vector3(
                    (float)_txtRainWindX.Value,
                    0f,
                    (float)_txtRainWindZ.Value);
                MarkRainCustomIfNeeded();
                MarkSceneRenderSettingsDirty();
            }
            _txtRainWindX.OnTextChanged = _ => ApplyRainWind();
            _txtRainWindZ.OnTextChanged = _ => ApplyRainWind();

            _rainSection.AddChild(SectionLabel("Streaks"));
            _txtRainStreakDensity = AddFloatField(_rainSection, "Streak Density", RainWeatherSettings.StreakDensity, 0.05f, 2.5f);
            _txtRainStreakDensity.OnTextChanged = _ =>
            {
                RainWeatherSettings.StreakDensity = Math.Clamp((float)_txtRainStreakDensity.Value, 0.05f, 2.5f);
                MarkRainCustomIfNeeded();
                MarkSceneRenderSettingsDirty();
            };
            _txtRainFallBase = AddFloatField(_rainSection, "Fall Speed Base", RainWeatherSettings.FallSpeedBase, 1f, 20f);
            _txtRainFallBase.OnTextChanged = _ =>
            {
                RainWeatherSettings.FallSpeedBase = Math.Clamp((float)_txtRainFallBase.Value, 1f, 20f);
                MarkRainCustomIfNeeded();
                MarkSceneRenderSettingsDirty();
            };
            _txtRainFallBoost = AddFloatField(_rainSection, "Fall Speed Boost", RainWeatherSettings.FallSpeedBoost, 0f, 12f);
            _txtRainFallBoost.OnTextChanged = _ =>
            {
                RainWeatherSettings.FallSpeedBoost = Math.Clamp((float)_txtRainFallBoost.Value, 0f, 12f);
                MarkRainCustomIfNeeded();
                MarkSceneRenderSettingsDirty();
            };
            _txtRainBoxHeight = AddFloatField(_rainSection, "Rain Box Height", RainWeatherSettings.RainBoxHeight, 8f, 80f);
            _txtRainBoxHeight.OnTextChanged = _ =>
            {
                RainWeatherSettings.RainBoxHeight = Math.Clamp((float)_txtRainBoxHeight.Value, 8f, 80f);
                MarkRainCustomIfNeeded();
                MarkSceneRenderSettingsDirty();
            };

            _rainSection.AddChild(SectionLabel("Puddles & Wetness"));
            _txtRainPuddleAmount = AddFloatField(_rainSection, "Puddle Amount", RainWeatherSettings.PuddleAmount, 0f, 1f);
            _txtRainPuddleAmount.OnTextChanged = _ =>
            {
                RainWeatherSettings.PuddleAmount = Math.Clamp((float)_txtRainPuddleAmount.Value, 0f, 1f);
                MarkRainCustomIfNeeded();
                MarkSceneRenderSettingsDirty();
            };
            _txtRainPuddleRadius = AddFloatField(_rainSection, "Puddle Radius", RainWeatherSettings.PuddleRadius, 6f, 400f);
            _txtRainPuddleRadius.OnTextChanged = _ =>
            {
                RainWeatherSettings.PuddleRadius = Math.Clamp((float)_txtRainPuddleRadius.Value, 6f, 400f);
                MarkRainCustomIfNeeded();
                MarkSceneRenderSettingsDirty();
            };
            _txtRainPuddleFade = AddFloatField(_rainSection, "Puddle Fade Seconds", RainWeatherSettings.PuddleFadeSeconds, 0.15f, 8f);
            _txtRainPuddleFade.OnTextChanged = _ =>
            {
                RainWeatherSettings.PuddleFadeSeconds = Math.Clamp((float)_txtRainPuddleFade.Value, 0.15f, 8f);
                MarkRainCustomIfNeeded();
                MarkSceneRenderSettingsDirty();
            };
            _txtRainWetGain = AddFloatField(_rainSection, "Wetness Gain", RainWeatherSettings.WetnessGain, 0.01f, 2f);
            _txtRainWetGain.OnTextChanged = _ =>
            {
                RainWeatherSettings.WetnessGain = Math.Clamp((float)_txtRainWetGain.Value, 0.01f, 2f);
                MarkRainCustomIfNeeded();
                MarkSceneRenderSettingsDirty();
            };
            _txtRainWetLoss = AddFloatField(_rainSection, "Wetness Loss", RainWeatherSettings.WetnessLoss, 0.01f, 2f);
            _txtRainWetLoss.OnTextChanged = _ =>
            {
                RainWeatherSettings.WetnessLoss = Math.Clamp((float)_txtRainWetLoss.Value, 0.01f, 2f);
                MarkRainCustomIfNeeded();
                MarkSceneRenderSettingsDirty();
            };
            _chkRainIndoor = AddCheckbox(_rainSection, "Indoor Occlusion", RainWeatherSettings.IndoorOcclusion);
            _chkRainIndoor.OnValueChanged = v =>
            {
                RainWeatherSettings.IndoorOcclusion = v;
                MarkRainCustomIfNeeded();
                MarkSceneRenderSettingsDirty();
            };

            _rainSection.AddChild(SectionLabel("Effects"));
            _chkRainSplashes = AddCheckbox(_rainSection, "Rain Splashes", RainWeatherSettings.Splashes);
            _chkRainSplashes.OnValueChanged = v =>
            {
                RainWeatherSettings.Splashes = v;
                MarkRainCustomIfNeeded();
                MarkSceneRenderSettingsDirty();
            };
            _txtRainSplashRate = AddFloatField(_rainSection, "Splash Rate", RainWeatherSettings.SplashRate, 0f, 2.5f);
            _txtRainSplashRate.OnTextChanged = _ =>
            {
                RainWeatherSettings.SplashRate = Math.Clamp((float)_txtRainSplashRate.Value, 0f, 2.5f);
                MarkRainCustomIfNeeded();
                MarkSceneRenderSettingsDirty();
            };
            _chkRainVolume = AddCheckbox(_rainSection, "Volume Haze", RainWeatherSettings.VolumeHaze);
            _chkRainVolume.OnValueChanged = v =>
            {
                RainWeatherSettings.VolumeHaze = v;
                RainWeatherSystem.SyncPostProcesses();
                MarkRainCustomIfNeeded();
                MarkSceneRenderSettingsDirty();
                InvalidateRenderer();
            };
            _txtRainVolumeStrength = AddFloatField(_rainSection, "Volume Strength", RainWeatherSettings.VolumeStrength, 0f, 2f);
            _txtRainVolumeStrength.OnTextChanged = _ =>
            {
                RainWeatherSettings.VolumeStrength = Math.Clamp((float)_txtRainVolumeStrength.Value, 0f, 2f);
                MarkRainCustomIfNeeded();
                MarkSceneRenderSettingsDirty();
            };
            _chkRainLens = AddCheckbox(_rainSection, "Screen Flecks", RainWeatherSettings.LensFlecks);
            _chkRainLens.OnValueChanged = v =>
            {
                RainWeatherSettings.LensFlecks = v;
                RainWeatherSystem.SyncPostProcesses();
                MarkRainCustomIfNeeded();
                MarkSceneRenderSettingsDirty();
                InvalidateRenderer();
            };
            _txtRainLensStrength = AddFloatField(_rainSection, "Fleck Strength", RainWeatherSettings.LensStrength, 0f, 2f);
            _txtRainLensStrength.OnTextChanged = _ =>
            {
                RainWeatherSettings.LensStrength = Math.Clamp((float)_txtRainLensStrength.Value, 0f, 2f);
                MarkRainCustomIfNeeded();
                MarkSceneRenderSettingsDirty();
            };
            environment.AddChild(_rainSection);
            _rainSection.Size = new Vector2(_formWidth + FormPadding * 2f, Math.Max(120f, _rainSection.GetContentHeight()));

            var post = CreateCategoryPanel(RenderSettingsCategory.PostProcessing);
            post.AddChild(SectionLabel("Screen-Space Effects"));
            // Cinematic SSR is toggled in Tools → Post Processes (list checkbox), not here.
            _chkGtao = AddCheckbox(post, "Ground-Truth Ambient Occlusion (GTAO)", GameRenderer.EnableGtao);
            _chkGtao.OnValueChanged = v =>
            {
                GameRenderer.EnableGtao = v;
                InvalidateRenderer();
            };
            _txtGtaoRadius = AddFloatField(post, "GTAO Radius (m)", GameRenderer.GtaoRadius, 0.05f, 8f);
            _txtGtaoRadius.OnTextChanged = _ => ApplyGtaoFields();
            _txtGtaoIntensity = AddFloatField(post, "GTAO Intensity", GameRenderer.GtaoIntensity, 0f, 4f);
            _txtGtaoIntensity.OnTextChanged = _ => ApplyGtaoFields();
            _txtGtaoQuality = AddIntField(post, "GTAO Quality (0 Low, 1 Med, 2 High)", GameRenderer.GtaoQuality, 0, 2);
            _txtGtaoQuality.OnTextChanged = _ => ApplyGtaoFields();

            post.AddChild(SectionLabel("Lighting Effects"));
            _chkEmissiveBloom = AddCheckbox(post, "Emissive Bloom (disable to skip pass)", GameRenderer.EnableEmissiveBloom);
            _chkEmissiveBloom.OnValueChanged = v =>
            {
                GameRenderer.EnableEmissiveBloom = v;
                if (!v)
                    EngineSettings.Current.BloomQuality = PostEffectQuality.Off;
                else if (EngineSettings.Current.BloomQuality == PostEffectQuality.Off)
                    EngineSettings.Current.BloomQuality = PostEffectQuality.Mid;
                UpdateBloomSectionEnabled();
                InvalidateRenderer();
            };
            _txtBloomIntensity = AddFloatField(post, "Bloom Intensity", GameRenderer.EmissiveBloomIntensity, 0f, 8f);
            _txtBloomIntensity.OnTextChanged = _ => ApplyBloomFields();
            _txtBloomBlurRadius = AddFloatField(post, "Bloom Blur Spread", GameRenderer.EmissiveBloomBlurRadius, 1f, 8f);
            _txtBloomBlurRadius.OnTextChanged = _ => ApplyBloomFields();
            _txtBloomPasses = AddIntField(post, "Bloom Blur Passes", GameRenderer.EmissiveBloomBlurPasses, 1, 6);
            _txtBloomPasses.OnTextChanged = _ => ApplyBloomFields();
            _txtBloomBoost = AddFloatField(post, "Bloom Boost", GameRenderer.EmissiveBloomBoost, 0f, 8f);
            _txtBloomBoost.OnTextChanged = _ => ApplyBloomFields();
            _txtBloomThreshold = AddFloatField(post, "Bloom Threshold", GameRenderer.EmissiveBloomThreshold, 0f, 1f);
            _txtBloomThreshold.OnTextChanged = _ => ApplyBloomFields();
            _bloomControls = new UIControl[]
            {
                _txtBloomIntensity, _txtBloomBlurRadius, _txtBloomPasses, _txtBloomBoost, _txtBloomThreshold
            };

            var volumetrics = CreateCategoryPanel(RenderSettingsCategory.Volumetrics);
            volumetrics.AddChild(SectionLabel("Froxel Volumetrics"));
            volumetrics.AddChild(HintLabel("Global fog pass. Per-light Volumetric still selects which lights scatter. Softness vs Contrast trade banding for shaft depth. Halton froxel jitter is applied each frame."));
            _chkVolumetricFog = AddCheckbox(volumetrics, "Enable Volumetric Fog", GameRenderer.EnableVolumetricFog);
            _chkVolumetricFog.OnValueChanged = v =>
            {
                GameRenderer.EnableVolumetricFog = v;
                UpdateVolumetricSectionEnabled();
                MarkSceneRenderSettingsDirty();
                InvalidateRenderer();
            };
            _txtVolShadowContrast = AddFloatField(volumetrics, "Shadow Contrast", GameRenderer.VolumetricShadowContrast, 0.5f, 4f);
            _txtVolShadowContrast.OnTextChanged = _ => ApplyVolumetricFields();
            _txtVolShadowSoftness = AddFloatField(volumetrics, "Shadow Softness", GameRenderer.VolumetricShadowSoftness, 0f, 1f);
            _txtVolShadowSoftness.OnTextChanged = _ => ApplyVolumetricFields();
            _txtVolShadowFloor = AddFloatField(volumetrics, "Shadow Floor", GameRenderer.VolumetricShadowFloor, 0f, 0.15f);
            _txtVolShadowFloor.OnTextChanged = _ => ApplyVolumetricFields();
            _txtVolScatteringScale = AddFloatField(volumetrics, "Scattering Scale", GameRenderer.VolumetricScatteringScale, 0.05f, 8f);
            _txtVolScatteringScale.OnTextChanged = _ => ApplyVolumetricFields();
            _chkVolTemporal = AddCheckbox(volumetrics, "Temporal Froxel History", GameRenderer.EnableVolumetricTemporal);
            _chkVolTemporal.OnValueChanged = v =>
            {
                GameRenderer.EnableVolumetricTemporal = v;
                MarkSceneRenderSettingsDirty();
                InvalidateRenderer();
            };
            _txtVolTemporalBlend = AddFloatField(volumetrics, "Temporal Blend (current)", GameRenderer.VolumetricTemporalBlend, 0.04f, 0.5f);
            _txtVolTemporalBlend.OnTextChanged = _ => ApplyVolumetricFields();
            _volumetricControls = new UIControl[]
            {
                _txtVolShadowContrast, _txtVolShadowSoftness, _txtVolShadowFloor, _txtVolScatteringScale, _txtVolTemporalBlend
            };
            UpdateVolumetricSectionEnabled();

            var performance = CreateCategoryPanel(RenderSettingsCategory.Performance);
            performance.AddChild(SectionLabel("Anti-Aliasing"));
            _ = AddEnumSelectorRow(performance, "Scene MSAA", typeof(GameRenderer.MsaaQuality),
                GameRenderer.SceneMsaaQuality, out _selectSceneMsaa, out _lblSceneMsaa);
            _selectSceneMsaa.OnValueChanged = _ =>
            {
                if (_selectSceneMsaa.SelectedValue is GameRenderer.MsaaQuality q)
                {
                    GameRenderer.SceneMsaaQuality = q;
                    EngineSettings.Current.SceneAntiAliasing = EngineSettings.FromMsaa(q);
                }
                InvalidateRenderer();
            };
            var overlayMsaaRow = AddEnumSelectorRow(performance, "Overlay MSAA", typeof(GameRenderer.MsaaQuality),
                GameRenderer.OverlayMsaaQuality, out _selectOverlayMsaa, out _lblOverlayMsaa);
            _ = overlayMsaaRow;
            _selectOverlayMsaa.OnValueChanged = _ =>
            {
                if (_selectOverlayMsaa.SelectedValue is GameRenderer.MsaaQuality q)
                    GameRenderer.OverlayMsaaQuality = q;
                InvalidateRenderer();
            };
            _ = AddEnumSelectorRow(performance, "Editor GUI MSAA", typeof(GameRenderer.MsaaQuality),
                GameRenderer.EditorGuiMsaaQuality, out _selectEditorGuiMsaa, out _lblEditorGuiMsaa);
            _selectEditorGuiMsaa.OnValueChanged = _ =>
            {
                if (_selectEditorGuiMsaa.SelectedValue is GameRenderer.MsaaQuality q)
                    GameRenderer.EditorGuiMsaaQuality = q;
                InvalidateRenderer();
            };
            _ = AddEnumSelectorRow(performance, "Game GUI MSAA", typeof(GameRenderer.MsaaQuality),
                GameRenderer.GameGuiMsaaQuality, out _selectGameGuiMsaa, out _lblGameGuiMsaa);
            _selectGameGuiMsaa.OnValueChanged = _ =>
            {
                if (_selectGameGuiMsaa.SelectedValue is GameRenderer.MsaaQuality q)
                {
                    GameRenderer.GameGuiMsaaQuality = q;
                    EngineSettings.Current.GuiAntiAliasing = EngineSettings.FromMsaa(q);
                }
                InvalidateRenderer();
            };
            performance.AddChild(new TextLabel
            {
                Text = "GUI MSAA is Vulkan-only. DX12 has been deprecated.",
                Size = new Vector2(_formWidth, 22),
                TextScale = 0.62f,
                TextColor = new Vector4(0.72f, 0.72f, 0.55f, 1f)
            });

            performance.AddChild(SectionLabel("Ray Tracing Resolution"));
            performance.AddChild(new TextLabel
            {
                Text = "1.0 = same pixels as rasterizer output (FSR internal size when FSR is on). 0.5 = half.",
                Size = new Vector2(_formWidth, 36),
                TextScale = 0.62f,
                TextColor = new Vector4(0.72f, 0.72f, 0.55f, 1f)
            });
            // Shared control with Ray Tracing → Performance (same RtSettings field).
            var perfRtScale = AddFloatField(performance, "RT Trace Scale", RtSettings.TraceResolutionScale,
                RtSettings.MinTraceResolutionScale, RtSettings.MaxTraceResolutionScale);
            perfRtScale.OnTextChanged = _ =>
            {
                perfRtScale.CommitPendingEdit();
                RtSettings.TraceResolutionScale = (float)perfRtScale.Value;
                RtSettings.Clamp();
                MarkRtCustom();
                DirtyRt();
                if (_txtRtTraceScale != null && !_txtRtTraceScale.IsEditing)
                    _txtRtTraceScale.SetValue(RtSettings.TraceResolutionScale, notify: false);
            };

            performance.AddChild(SectionLabel("Resolution Paths"));
            _chkHalfResShading = AddCheckbox(performance, "Half-Res Deferred Shading", GameRenderer.HalfResShading);
            _chkHalfResShading.OnValueChanged = v => { GameRenderer.HalfResShading = v; InvalidateRenderer(); };
            _chkHalfResResolve = AddCheckbox(performance, "Half-Res G-Buffer Resolve", GameRenderer.HalfResResolve);
            _chkHalfResResolve.OnValueChanged = v => { GameRenderer.HalfResResolve = v; InvalidateRenderer(); };
            _chkResolveTileSkip = AddCheckbox(performance, "Resolve Tile Skip (8×8)", GameRenderer.ResolveTileSkip);
            _chkResolveTileSkip.OnValueChanged = v => { GameRenderer.ResolveTileSkip = v; InvalidateRenderer(); };
            _chkGpuDrivenInstances = AddCheckbox(performance, "GPU-Driven Instance Pool", GameRenderer.GpuDrivenInstances);
            _chkGpuDrivenInstances.OnValueChanged = v => { GameRenderer.GpuDrivenInstances = v; InvalidateRenderer(); };

            performance.AddChild(SectionLabel("Culling"));
            var cullRow = new IHBox { Size = new Vector2(_formWidth, 28), Interval = 10, AutoSizeChildren = false };
            cullRow.AddChild(new TextLabel { Text = Loc.T("Instance Cull Mode"), Size = new Vector2(160, 28), TextScale = 0.7f });
            _selectCullMode = new EnumSelector(typeof(GameRenderer.InstanceCullMode))
            {
                Size = new Vector2(_formWidth - 170, 28),
                SelectedValue = GameRenderer.CullMode,
                ShowTypePrefix = false
            };
            _selectCullMode.OnValueChanged = v =>
            {
                if (v is GameRenderer.InstanceCullMode mode)
                {
                    GameRenderer.CullMode = mode;
                    EngineSettings.Current.InstanceCullMode = mode;
                    if (_chkEnableGpuBvhCull != null)
                        _chkEnableGpuBvhCull.IsChecked = mode == GameRenderer.InstanceCullMode.GpuBvhCull;
                    // CullMode already requests a resolve rebuild — do not InvalidateAllCaches
                    // (destroys UI samplers mid-frame).
                    MarkSceneRenderSettingsDirty();
                }
            };
            cullRow.AddChild(_selectCullMode);
            performance.AddChild(cullRow);
            _chkEnableGpuBvhCull = AddCheckbox(performance, "Enable GPU BVH Cull", GameRenderer.EnableGpuBvhCull);
            _chkEnableGpuBvhCull.OnValueChanged = v =>
            {
                GameRenderer.EnableGpuBvhCull = v;
                EngineSettings.Current.EnableGpuBvhCull = v;
                if (_selectCullMode != null)
                    _selectCullMode.SelectedValue = GameRenderer.CullMode;
                MarkSceneRenderSettingsDirty();
            };
            _chkEnableOcclusionCulling = AddCheckbox(performance, "Occlusion Culling (Hi-Z)", GameRenderer.EnableOcclusionCulling);
            _chkEnableOcclusionCulling.OnValueChanged = v =>
            {
                GameRenderer.EnableOcclusionCulling = v;
                EngineSettings.Current.EnableOcclusionCulling = v;
                MarkSceneRenderSettingsDirty();
            };
            // Editor always records a fresh command buffer, so this toggle has no effect here.
            // _chkDisableCommandCache = AddCheckbox(performance, "Disable Command Cache", GameRenderer.DisableCommandCache);
            // _chkDisableCommandCache.OnValueChanged = v => GameRenderer.DisableCommandCache = v;

            performance.AddChild(SectionLabel("Upscaling & Scale"));
            var upscaleRow = new IHBox { Size = new Vector2(_formWidth, 28), Interval = 10, AutoSizeChildren = false };
            upscaleRow.AddChild(new TextLabel { Text = Loc.T("Upscaler"), Size = new Vector2(160, 28), TextScale = 0.7f });
            _upscaleSelector = new EnumSelector(typeof(GameRenderer.UpScalingType))
            {
                Size = new Vector2(_formWidth - 170, 28),
                SelectedValue = CurrentUpscale(),
                ShowTypePrefix = false
            };
            _upscaleSelector.OnValueChanged = v =>
            {
                if (GameRenderer.Current != null && v is GameRenderer.UpScalingType t)
                {
                    if (t == GameRenderer.UpScalingType.FSR3)
                    {
                        GameRenderer.Current.EnableFsr3Quality();
                        EngineSettings.Current.AiScaling = AiScalingMode.FSR3;
                        if (_txtRenderScale != null)
                            _txtRenderScale.SetValue(GameRenderer.Current.RenderScale, notify: false);
                        if (_upscaleSelector != null)
                            _upscaleSelector.SelectedValue = GameRenderer.UpScalingType.FSR3;
                    }
                    else
                    {
                        // AiScaling first so NotifyChanged→ApplyUpscaling does not briefly keep
                        // FSR3 while forcing scale to 1 (and so leaving FSR restores Half-RT).
                        EngineSettings.Current.AiScaling = EngineSettings.FromUpscaling(t);
                        if (t == GameRenderer.UpScalingType.None)
                        {
                            EngineSettings.Current.RenderScale = 1f;
                            GameRenderer.Current.RenderScale = 1f;
                            GameRenderer.Current.Upscaling = GameRenderer.UpScalingType.None;
                            // Upscaling may already be None during Resizing — still force Off.
                            GameRenderer.Current.CancelFsrLifecycle();
                            if (_txtRenderScale != null)
                                _txtRenderScale.SetValue(1f, notify: false);
                        }
                        else
                        {
                            GameRenderer.Current.Upscaling = t;
                        }
                    }
                }
                InvalidateRenderer();
            };
            upscaleRow.AddChild(_upscaleSelector);
            performance.AddChild(upscaleRow);
            _txtRenderScale = AddFloatField(performance, "Internal Render Scale", CurrentRenderScale(), 0.25f, 2f);
            // Apply on Enter / focus-lost only — live OnTextChanged while typing "0.5" applies 0→0.25
            // mid-edit and rebuilds all RTs + FSR (Release freeze).
            _txtRenderScale.OnTextChanged = _ =>
            {
                if (_txtRenderScale.IsEditing)
                    return;
                ApplyRenderScale();
            };

            var viewport = CreateCategoryPanel(RenderSettingsCategory.Viewport);
            viewport.AddChild(SectionLabel("Editor Viewport"));
            _chkShowViewportGrid = AddCheckbox(viewport, "Show Floor Grid", EditorGlobals.ShowViewportGrid);
            _chkShowViewportGrid.OnValueChanged = v =>
            {
                EditorGlobals.ShowViewportGrid = v;
                EditorGlobals.SaveEditorConfig();
                InvalidateRenderer();
            };

            var advanced = CreateCategoryPanel(RenderSettingsCategory.Advanced);
            // GameRenderer.MeshLodEnabled / OdoEnabled are retired no-ops — keep the UI commented, not deleted.
            // advanced.AddChild(SectionLabel("Legacy Level of Detail"));
            // _chkMeshLod = AddCheckbox(advanced, "Classic Mesh LOD — non-ODO meshes only", GameRenderer.MeshLodEnabled);
            // _chkMeshLod.OnValueChanged = v =>
            // {
            //     GameRenderer.MeshLodEnabled = v;
            //     MarkSceneRenderSettingsDirty();
            //     InvalidateRenderer();
            // };
            // _chkOdo = AddCheckbox(advanced, "ODO Continuous LOD — scene master switch (per-node Use ODO also required)", GameRenderer.OdoEnabled);
            // _chkOdo.OnValueChanged = v =>
            // {
            //     GameRenderer.OdoEnabled = v;
            //     MarkSceneRenderSettingsDirty();
            //     InvalidateRenderer();
            // };

            advanced.AddChild(SectionLabel("Scene Defaults"));
            _lblHint = new TextLabel
            {
                Text = HintText(),
                Size = new Vector2(_formWidth, 52),
                TextScale = 0.62f
            };
            advanced.AddChild(_lblHint);
            var btnReset = new IButton { Text = Loc.T("Reset Defaults"), Size = new Vector2(130, 28), TextScale = 0.65f };
            btnReset.OnClick = ResetDefaults;
            advanced.AddChild(btnReset);
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            if (!IsVisible)
                return;

            SyncThemeColors();
            LayoutChrome();
            SyncFromRenderer();
        }

        private void SyncThemeColors()
        {
            var theme = GameUI.CurrentTheme;
            _rightPanel.BackgroundColor = theme.PanelContentBgColor;
        }

        private void LayoutChrome()
        {
            // ContentRoot is already below the title bar; fill it edge-to-edge (no footer).
            float bodyW = Math.Max(200f, Size.X - 4); // 2px inset from the window outline
            float bodyH = Math.Max(80f, Size.Y - GetContentOffset() - 1f);
            _splitter.Position = Vector2.Zero;
            _splitter.Size = new Vector2(bodyW, bodyH);

            // SplitPoint > 1 is treated as absolute pixels; must set after splitter has a real size.
            if (!_splitInitialized && _splitter.Size.X > 200f)
            {
                _splitter.SplitPoint = DefaultSplit;
                _splitInitialized = true;
            }

            float rightWidth = Math.Max(180f, _rightPanel.Size.X);

            _settingsScroll.Position = Vector2.Zero;
            _settingsScroll.Size = new Vector2(rightWidth, Math.Max(80f, _rightPanel.Size.Y));

            float nextFormWidth = Math.Max(280f, rightWidth - FormPadding * 2f - 8f);
            if (Math.Abs(nextFormWidth - _formWidth) > 0.5f)
            {
                _formWidth = nextFormWidth;
                RelayoutActiveForm();
            }

            if (_categoryPanels.TryGetValue(_activeCategory, out var panel))
            {
                float contentH = Math.Max(panel.GetContentHeight(), _settingsScroll.Size.Y);
                panel.Size = new Vector2(_formWidth + FormPadding * 2f, contentH);
                _settingsScroll.UpdateLayout();
            }
        }

        private void RelayoutActiveForm()
        {
            foreach (var panel in _categoryPanels.Values)
                ResizePanelRows(panel);
        }

        private void ResizePanelRows(IVBox panel)
        {
            foreach (var child in panel.Children)
            {
                if (child is TextLabel label && label.Size.Y <= 22f)
                {
                    label.Size = new Vector2(_formWidth, label.Size.Y);
                    continue;
                }

                if (child is ICheckbox checkbox)
                {
                    checkbox.Size = new Vector2(_formWidth, checkbox.Size.Y);
                    continue;
                }

                if (child is IHBox row && row.Children.Count >= 2)
                {
                    row.Size = new Vector2(_formWidth, row.Size.Y);
                    float labelW = Math.Min(180f, _formWidth * 0.38f);
                    row.Children[0].Size = new Vector2(labelW, row.Children[0].Size.Y);
                    float remain = Math.Max(80f, _formWidth - labelW - 10f);
                    if (row.Children.Count == 2)
                    {
                        if (row.Children[1] is EnvironmentColorSwatch)
                        {
                            const float swatch = 22f;
                            row.Children[1].Size = new Vector2(swatch, swatch);
                        }
                        else
                        {
                            row.Children[1].Size = new Vector2(remain, row.Children[1].Size.Y);
                        }
                    }
                    else if (row.Children.Count >= 3)
                    {
                        float valueW = 60f;
                        row.Children[1].Size = new Vector2(Math.Max(80f, remain - valueW - 10f), row.Children[1].Size.Y);
                        row.Children[2].Size = new Vector2(valueW, row.Children[2].Size.Y);
                    }
                }
            }
        }

        private void SyncFromRenderer()
        {
            // _chkVsm.IsChecked = GameRenderer.EnableVirtualShadowMaps;
            // _chkVsmPointOnly.IsChecked = GameRenderer.VsmPointLightsOnly;
            // _chkVsmDebug.IsChecked = GameRenderer.VsmDebugVisualize;
            _chkShadowCache.IsChecked = GameRenderer.EnableShadowMapCache;
            _chkHalfResShading.IsChecked = GameRenderer.HalfResShading;
            _chkHalfResResolve.IsChecked = GameRenderer.HalfResResolve;
            _chkResolveTileSkip.IsChecked = GameRenderer.ResolveTileSkip;
            if (!Equals(_selectSceneMsaa.SelectedValue, GameRenderer.SceneMsaaQuality))
                _selectSceneMsaa.SelectedValue = GameRenderer.SceneMsaaQuality;
            if (!Equals(_selectOverlayMsaa.SelectedValue, GameRenderer.OverlayMsaaQuality))
                _selectOverlayMsaa.SelectedValue = GameRenderer.OverlayMsaaQuality;
            if (!Equals(_selectEditorGuiMsaa.SelectedValue, GameRenderer.EditorGuiMsaaQuality))
                _selectEditorGuiMsaa.SelectedValue = GameRenderer.EditorGuiMsaaQuality;
            if (!Equals(_selectGameGuiMsaa.SelectedValue, GameRenderer.GameGuiMsaaQuality))
                _selectGameGuiMsaa.SelectedValue = GameRenderer.GameGuiMsaaQuality;
            _chkGpuDrivenInstances.IsChecked = GameRenderer.GpuDrivenInstances;
            if (_selectCullMode != null && !Equals(_selectCullMode.SelectedValue, GameRenderer.CullMode))
                _selectCullMode.SelectedValue = GameRenderer.CullMode;
            if (_chkEnableGpuBvhCull != null)
                _chkEnableGpuBvhCull.IsChecked = GameRenderer.EnableGpuBvhCull;
            if (_chkEnableOcclusionCulling != null)
                _chkEnableOcclusionCulling.IsChecked = GameRenderer.EnableOcclusionCulling;
            _chkShowViewportGrid.IsChecked = EditorGlobals.ShowViewportGrid;
            // _chkMeshLod.IsChecked = GameRenderer.MeshLodEnabled;
            // _chkOdo.IsChecked = GameRenderer.OdoEnabled;
            // _chkDisableCommandCache.IsChecked = GameRenderer.DisableCommandCache;
            _chkVolumetricFog.IsChecked = GameRenderer.EnableVolumetricFog;
            if (_txtVolShadowContrast != null && !_txtVolShadowContrast.IsEditing)
                _txtVolShadowContrast.SetValue(GameRenderer.VolumetricShadowContrast, notify: false);
            if (_txtVolShadowSoftness != null && !_txtVolShadowSoftness.IsEditing)
                _txtVolShadowSoftness.SetValue(GameRenderer.VolumetricShadowSoftness, notify: false);
            if (_txtVolShadowFloor != null && !_txtVolShadowFloor.IsEditing)
                _txtVolShadowFloor.SetValue(GameRenderer.VolumetricShadowFloor, notify: false);
            if (_txtVolScatteringScale != null && !_txtVolScatteringScale.IsEditing)
                _txtVolScatteringScale.SetValue(GameRenderer.VolumetricScatteringScale, notify: false);
            if (_chkVolTemporal != null)
                _chkVolTemporal.IsChecked = GameRenderer.EnableVolumetricTemporal;
            if (_txtVolTemporalBlend != null && !_txtVolTemporalBlend.IsEditing)
                _txtVolTemporalBlend.SetValue(GameRenderer.VolumetricTemporalBlend, notify: false);
            UpdateVolumetricSectionEnabled();
            _chkEmissiveBloom.IsChecked = GameRenderer.EnableEmissiveBloom;
            _chkGtao.IsChecked = GameRenderer.EnableGtao;
            _upscaleSelector.SelectedValue = CurrentUpscale();
            if (!Equals(_selectEnvironmentType.SelectedValue, GameRenderer.ActiveEnvironmentType))
                _selectEnvironmentType.SelectedValue = GameRenderer.ActiveEnvironmentType;
            _chkEnableIbl.IsChecked = GameRenderer.EnableIBL;
            if (_chkSoftShadowUmbraFloor != null)
                _chkSoftShadowUmbraFloor.IsChecked = GameRenderer.SoftShadowUmbraFloor;
            if (_hdrDropSlot != null
                && !string.Equals(_hdrDropSlot.AssetPath, GameRenderer.EnvironmentHdrPath ?? "", StringComparison.OrdinalIgnoreCase))
                _hdrDropSlot.AssetPath = GameRenderer.EnvironmentHdrPath ?? "";
            if (_txtHdrBrightness != null && !_txtHdrBrightness.IsEditing)
                _txtHdrBrightness.SetValue(GameRenderer.EnvironmentHdrBrightness, notify: false);
            var envColor = GameRenderer.EnvironmentColor;
            _environmentColorSwatch.Color = new Vector4(envColor, 1f);
            if (!_txtPbrTime.IsEditing)
                _txtPbrTime.SetValue(PbrSkySettings.TimeOfDayHours, notify: false);
            if (!_txtPbrDay.IsEditing)
                _txtPbrDay.SetValue(PbrSkySettings.DayOfYear, notify: false);
            if (!_txtPbrLatitude.IsEditing)
                _txtPbrLatitude.SetValue(PbrSkySettings.LatitudeDeg, notify: false);
            if (_txtPbrLongitude != null && !_txtPbrLongitude.IsEditing)
                _txtPbrLongitude.SetValue(PbrSkySettings.LongitudeDeg, notify: false);
            if (!_txtPbrPlayRate.IsEditing)
                _txtPbrPlayRate.SetValue(PbrSkySettings.PlayRate, notify: false);
            _chkCloudsEnabled.IsChecked = CloudSettings.Enabled;
            _chkLightShafts.IsChecked = CloudSettings.EnableEpipolarShafts;
            _syncingEnvironmentUi = true;
            try
            {
                _selectPbrTimePreset.SelectedValue = PbrSkySettings.DetectTimePreset();
                _selectCloudAmount.SelectedValue = CloudSettings.DetectAmountPreset();
                _selectCloudQuality.SelectedValue = CloudSettings.DetectQualityPreset();
                _selectCloudWind.SelectedValue = CloudSettings.DetectWindPreset();
                _selectShaftStrength.SelectedValue = CloudSettings.DetectShaftStrengthPreset();
            }
            finally
            {
                _syncingEnvironmentUi = false;
            }
            UpdateShaftStrengthRowEnabled();
            if (!_txtCloudCenterX.IsEditing) _txtCloudCenterX.SetValue(CloudSettings.Center.X, notify: false);
            if (!_txtCloudCenterY.IsEditing) _txtCloudCenterY.SetValue(CloudSettings.Center.Y, notify: false);
            if (!_txtCloudCenterZ.IsEditing) _txtCloudCenterZ.SetValue(CloudSettings.Center.Z, notify: false);
            if (!_txtCloudExtentX.IsEditing) _txtCloudExtentX.SetValue(CloudSettings.HalfExtents.X, notify: false);
            if (!_txtCloudExtentY.IsEditing) _txtCloudExtentY.SetValue(CloudSettings.HalfExtents.Y, notify: false);
            if (!_txtCloudExtentZ.IsEditing) _txtCloudExtentZ.SetValue(CloudSettings.HalfExtents.Z, notify: false);
            if (!_txtCloudSeed.IsEditing) _txtCloudSeed.SetValue(CloudSettings.Seed, notify: false);
            if (_chkRainEnabled != null) _chkRainEnabled.IsChecked = RainWeatherSettings.Enabled;
            if (_selectRainPreset != null)
                _selectRainPreset.SelectedValue = RainWeatherSettings.DetectPreset();
            if (_txtRainIntensity != null && !_txtRainIntensity.IsEditing)
                _txtRainIntensity.SetValue(RainWeatherSettings.Intensity, notify: false);
            if (_txtRainWindX != null && !_txtRainWindX.IsEditing)
                _txtRainWindX.SetValue(RainWeatherSettings.Wind.X, notify: false);
            if (_txtRainWindZ != null && !_txtRainWindZ.IsEditing)
                _txtRainWindZ.SetValue(RainWeatherSettings.Wind.Z, notify: false);
            if (_txtRainPuddleAmount != null && !_txtRainPuddleAmount.IsEditing)
                _txtRainPuddleAmount.SetValue(RainWeatherSettings.PuddleAmount, notify: false);
            if (_txtRainPuddleRadius != null && !_txtRainPuddleRadius.IsEditing)
                _txtRainPuddleRadius.SetValue(RainWeatherSettings.PuddleRadius, notify: false);
            if (_txtRainPuddleFade != null && !_txtRainPuddleFade.IsEditing)
                _txtRainPuddleFade.SetValue(RainWeatherSettings.PuddleFadeSeconds, notify: false);
            if (_txtRainBoxHeight != null && !_txtRainBoxHeight.IsEditing)
                _txtRainBoxHeight.SetValue(RainWeatherSettings.RainBoxHeight, notify: false);
            if (_txtRainFallBase != null && !_txtRainFallBase.IsEditing)
                _txtRainFallBase.SetValue(RainWeatherSettings.FallSpeedBase, notify: false);
            if (_txtRainFallBoost != null && !_txtRainFallBoost.IsEditing)
                _txtRainFallBoost.SetValue(RainWeatherSettings.FallSpeedBoost, notify: false);
            if (_txtRainStreakDensity != null && !_txtRainStreakDensity.IsEditing)
                _txtRainStreakDensity.SetValue(RainWeatherSettings.StreakDensity, notify: false);
            if (_txtRainSplashRate != null && !_txtRainSplashRate.IsEditing)
                _txtRainSplashRate.SetValue(RainWeatherSettings.SplashRate, notify: false);
            if (_txtRainVolumeStrength != null && !_txtRainVolumeStrength.IsEditing)
                _txtRainVolumeStrength.SetValue(RainWeatherSettings.VolumeStrength, notify: false);
            if (_txtRainLensStrength != null && !_txtRainLensStrength.IsEditing)
                _txtRainLensStrength.SetValue(RainWeatherSettings.LensStrength, notify: false);
            if (_txtRainWetGain != null && !_txtRainWetGain.IsEditing)
                _txtRainWetGain.SetValue(RainWeatherSettings.WetnessGain, notify: false);
            if (_txtRainWetLoss != null && !_txtRainWetLoss.IsEditing)
                _txtRainWetLoss.SetValue(RainWeatherSettings.WetnessLoss, notify: false);
            if (_chkRainIndoor != null) _chkRainIndoor.IsChecked = RainWeatherSettings.IndoorOcclusion;
            if (_chkRainSplashes != null) _chkRainSplashes.IsChecked = RainWeatherSettings.Splashes;
            if (_chkRainLens != null) _chkRainLens.IsChecked = RainWeatherSettings.LensFlecks;
            if (_chkRainVolume != null) _chkRainVolume.IsChecked = RainWeatherSettings.VolumeHaze;

            if (_selectRtSetup != null)
                _selectRtSetup.SelectedValue = RtSettings.Setup;
            if (_selectRtReflection != null)
                _selectRtReflection.SelectedValue = RtSettings.ReflectionQuality;
            if (_chkRtReflections != null) _chkRtReflections.IsChecked = RtSettings.EnableReflections;
            if (_chkRtBillboardReflections != null) _chkRtBillboardReflections.IsChecked = RtSettings.EnableBillboardReflections;
            if (_chkRtShadows != null) _chkRtShadows.IsChecked = RtSettings.EnableShadows;
            if (_chkRtFillLights != null) _chkRtFillLights.IsChecked = RtSettings.EnableFillLights;
            if (_chkRtDielectric != null) _chkRtDielectric.IsChecked = RtSettings.EnableDielectricReflections;
            if (_chkRtSkyboxReflections != null) _chkRtSkyboxReflections.IsChecked = RtSettings.EnableSkyboxReflections;
            if (_chkRtDenoise != null) _chkRtDenoise.IsChecked = RtSettings.EnableDenoise;
            if (_chkRtFirefly != null) _chkRtFirefly.IsChecked = RtSettings.EnableFireflyClamp;
            if (_chkRtTemporal != null) _chkRtTemporal.IsChecked = RtSettings.EnableTemporal;
            if (_chkRtAntiAliasing != null) _chkRtAntiAliasing.IsChecked = RtSettings.EnableRtAntiAliasing;
            if (_chkRtDistanceAa != null) _chkRtDistanceAa.IsChecked = RtSettings.EnableDistanceRtAa;
            if (_chkRtWater != null) _chkRtWater.IsChecked = RtSettings.EnableRtWater;
            if (_chkRtWaterHybridSsr != null) _chkRtWaterHybridSsr.IsChecked = RtSettings.EnableRtWaterHybridSsr;
            if (_txtRtTraceScale != null && !_txtRtTraceScale.IsEditing)
                _txtRtTraceScale.SetValue(RtSettings.TraceResolutionScale, notify: false);
            if (_chkRtTlasFrustumCull != null) _chkRtTlasFrustumCull.IsChecked = RtSettings.EnableTlasFrustumCull;
            if (_chkRtSer != null) _chkRtSer.IsChecked = RtSettings.EnableSer;
            if (_txtRtTlasCullDistance != null && !_txtRtTlasCullDistance.IsEditing)
                _txtRtTlasCullDistance.SetValue(RtSettings.TlasCullDistance, notify: false);
            if (_txtRtBounces != null && !_txtRtBounces.IsEditing)
                _txtRtBounces.SetValue(RtSettings.BounceCount, notify: false);
            if (_txtRtMaxDistance != null && !_txtRtMaxDistance.IsEditing)
                _txtRtMaxDistance.SetValue(RtSettings.MaxRayDistance, notify: false);
            if (_txtRtShadowBias != null && !_txtRtShadowBias.IsEditing)
                _txtRtShadowBias.SetValue(RtSettings.ShadowRayBias, notify: false);
            if (_txtRtRoughnessScale != null && !_txtRtRoughnessScale.IsEditing)
                _txtRtRoughnessScale.SetValue(RtSettings.RoughnessScale, notify: false);
            if (_txtRtRoughnessBias != null && !_txtRtRoughnessBias.IsEditing)
                _txtRtRoughnessBias.SetValue(RtSettings.RoughnessBias, notify: false);
            if (_txtRtMetallicScale != null && !_txtRtMetallicScale.IsEditing)
                _txtRtMetallicScale.SetValue(RtSettings.MetallicScale, notify: false);
            if (_txtRtMetallicBias != null && !_txtRtMetallicBias.IsEditing)
                _txtRtMetallicBias.SetValue(RtSettings.MetallicBias, notify: false);
            if (_txtRtReflectionSoftness != null && !_txtRtReflectionSoftness.IsEditing)
                _txtRtReflectionSoftness.SetValue(RtSettings.ReflectionSoftness, notify: false);
            if (_txtRtMetallicMin != null && !_txtRtMetallicMin.IsEditing)
                _txtRtMetallicMin.SetValue(RtSettings.ReflectionMetallicMin, notify: false);
            if (_txtRtIndirect != null && !_txtRtIndirect.IsEditing)
                _txtRtIndirect.SetValue(RtSettings.IndirectScale, notify: false);
            if (_txtRtEnvIntensity != null && !_txtRtEnvIntensity.IsEditing)
                _txtRtEnvIntensity.SetValue(RtSettings.EnvIntensity, notify: false);
            if (_txtRtDenoisePasses != null && !_txtRtDenoisePasses.IsEditing)
                _txtRtDenoisePasses.SetValue(RtSettings.DenoisePasses, notify: false);
            if (_txtRtFireflyThreshold != null && !_txtRtFireflyThreshold.IsEditing)
                _txtRtFireflyThreshold.SetValue(RtSettings.FireflyThreshold, notify: false);
            if (_txtRtFireflyMix != null && !_txtRtFireflyMix.IsEditing)
                _txtRtFireflyMix.SetValue(RtSettings.FireflyMix, notify: false);
            if (_txtRtSpatialStrength != null && !_txtRtSpatialStrength.IsEditing)
                _txtRtSpatialStrength.SetValue(RtSettings.SpatialStrength, notify: false);
            if (_txtRtDepthSensitivity != null && !_txtRtDepthSensitivity.IsEditing)
                _txtRtDepthSensitivity.SetValue(RtSettings.DepthSensitivity, notify: false);
            if (_txtRtNormalSensitivity != null && !_txtRtNormalSensitivity.IsEditing)
                _txtRtNormalSensitivity.SetValue(RtSettings.NormalSensitivity, notify: false);
            if (_txtRtLumaSensitivity != null && !_txtRtLumaSensitivity.IsEditing)
                _txtRtLumaSensitivity.SetValue(RtSettings.LumaSensitivity, notify: false);
            if (_txtRtTemporalHistory != null && !_txtRtTemporalHistory.IsEditing)
                _txtRtTemporalHistory.SetValue(RtSettings.TemporalHistory, notify: false);

            UpdatePbrSkyVisibility();
            _lblHint.Text = HintText();
            _lblHint.Size = new Vector2(_formWidth, 52);

            // var atlasVal = GameRenderer.Vsm.PhysicalAtlasRes;
            // var virtDirVal = GameRenderer.Vsm.VirtualResDirectional;
            // var virtSpotVal = GameRenderer.Vsm.VirtualResSpot;
            // var virtPointVal = GameRenderer.Vsm.VirtualResPointFace;
            //
            // var atlasSize = GetAtlasSizeEnum(atlasVal);
            // if (!Equals(_selectAtlasSize.SelectedValue, atlasSize))
            //     _selectAtlasSize.SelectedValue = atlasSize;
            // _lblAtlasValue.Text = $"({atlasVal})";
            //
            // var dirQuality = GetVSMQualityEnum(virtDirVal);
            // if (!Equals(_selectVsmQualityDir.SelectedValue, dirQuality))
            //     _selectVsmQualityDir.SelectedValue = dirQuality;
            // _lblVirtDirValue.Text = $"({virtDirVal})";
            //
            // var spotQuality = GetVSMQualityEnum(virtSpotVal);
            // if (!Equals(_selectVsmQualitySpot.SelectedValue, spotQuality))
            //     _selectVsmQualitySpot.SelectedValue = spotQuality;
            // _lblVirtSpotValue.Text = $"({virtSpotVal})";
            //
            // var pointQuality = GetVSMQualityEnum(virtPointVal);
            // if (!Equals(_selectVsmQuality.SelectedValue, pointQuality))
            //     _selectVsmQuality.SelectedValue = pointQuality;
            // _lblVirtPointValue.Text = $"({virtPointVal})";
            //
            // UpdateVsmSectionEnabled();
            UpdateBloomSectionEnabled();
            UpdateEnvironmentColorVisibility();
            UpdateHdrSkyboxVisibility();
        }

        // Atlas VSM UI helpers — kept but unused while VSM is disabled.
#if false
        private void ApplyVsmFields()
        {
            var atlasSize = (AtlasSize)_selectAtlasSize.SelectedValue;
            var dirQuality = (VSMQuality)_selectVsmQualityDir.SelectedValue;
            var spotQuality = (VSMQuality)_selectVsmQualitySpot.SelectedValue;
            var pointQuality = (VSMQuality)_selectVsmQuality.SelectedValue;

            if (ClampVsmQualityForAtlas(ref dirQuality, atlasSize))
                _selectVsmQualityDir.SelectedValue = dirQuality;
            if (ClampVsmQualityForAtlas(ref spotQuality, atlasSize))
                _selectVsmQualitySpot.SelectedValue = spotQuality;
            if (ClampVsmQualityForAtlas(ref pointQuality, atlasSize))
                _selectVsmQuality.SelectedValue = pointQuality;

            var atlasVal = GetAtlasSizeValue(atlasSize);
            var virtDirVal = GetVSMQualityValue(dirQuality);
            var virtSpotVal = GetVSMQualityValue(spotQuality);
            var virtPointVal = GetVSMQualityValue(pointQuality);

            VsmSettings.EnableAutoAtlas = false;
            GameRenderer.Vsm.PhysicalAtlasRes = atlasVal;
            GameRenderer.Vsm.VirtualResDirectional = virtDirVal;
            GameRenderer.Vsm.VirtualResSpot = virtSpotVal;
            GameRenderer.Vsm.VirtualResPointFace = virtPointVal;

            _lblAtlasValue.Text = $"({atlasVal})";
            _lblVirtDirValue.Text = $"({virtDirVal})";
            _lblVirtSpotValue.Text = $"({virtSpotVal})";
            _lblVirtPointValue.Text = $"({virtPointVal})";
            InvalidateRenderer();
        }
#endif

        private void ApplyBloomFields()
        {
            _txtBloomIntensity.CommitPendingEdit();
            _txtBloomBlurRadius.CommitPendingEdit();
            _txtBloomPasses.CommitPendingEdit();
            _txtBloomBoost.CommitPendingEdit();
            _txtBloomThreshold.CommitPendingEdit();

            GameRenderer.EmissiveBloomIntensity = (float)_txtBloomIntensity.Value;
            GameRenderer.EmissiveBloomBlurRadius = (float)_txtBloomBlurRadius.Value;
            GameRenderer.EmissiveBloomBlurPasses = (int)_txtBloomPasses.Value;
            GameRenderer.EmissiveBloomBoost = (float)_txtBloomBoost.Value;
            GameRenderer.EmissiveBloomThreshold = (float)_txtBloomThreshold.Value;
            InvalidateRenderer();
        }

        private void ApplyGtaoFields()
        {
            _txtGtaoRadius.CommitPendingEdit();
            _txtGtaoIntensity.CommitPendingEdit();
            _txtGtaoQuality.CommitPendingEdit();
            GameRenderer.GtaoRadius = Math.Clamp((float)_txtGtaoRadius.Value, 0.05f, 8f);
            GameRenderer.GtaoIntensity = Math.Clamp((float)_txtGtaoIntensity.Value, 0f, 4f);
            GameRenderer.GtaoQuality = Math.Clamp((int)_txtGtaoQuality.Value, 0, 2);
            InvalidateRenderer();
        }

        private void ApplyRtFields()
        {
            _txtRtBounces?.CommitPendingEdit();
            _txtRtMaxDistance?.CommitPendingEdit();
            _txtRtShadowBias?.CommitPendingEdit();
            _txtRtRoughnessScale?.CommitPendingEdit();
            _txtRtRoughnessBias?.CommitPendingEdit();
            _txtRtMetallicScale?.CommitPendingEdit();
            _txtRtMetallicBias?.CommitPendingEdit();
            _txtRtIndirect?.CommitPendingEdit();
            _txtRtEnvIntensity?.CommitPendingEdit();
            _txtRtDenoisePasses?.CommitPendingEdit();
            _txtRtFireflyThreshold?.CommitPendingEdit();
            _txtRtFireflyMix?.CommitPendingEdit();
            _txtRtSpatialStrength?.CommitPendingEdit();
            _txtRtDepthSensitivity?.CommitPendingEdit();
            _txtRtNormalSensitivity?.CommitPendingEdit();
            _txtRtLumaSensitivity?.CommitPendingEdit();
            _txtRtTemporalHistory?.CommitPendingEdit();
            _txtRtTlasCullDistance?.CommitPendingEdit();
            _txtRtTraceScale?.CommitPendingEdit();

            if (_txtRtBounces != null) RtSettings.BounceCount = (int)_txtRtBounces.Value;
            if (_txtRtMaxDistance != null) RtSettings.MaxRayDistance = (float)_txtRtMaxDistance.Value;
            if (_txtRtShadowBias != null) RtSettings.ShadowRayBias = (float)_txtRtShadowBias.Value;
            if (_txtRtRoughnessScale != null) RtSettings.RoughnessScale = (float)_txtRtRoughnessScale.Value;
            if (_txtRtRoughnessBias != null) RtSettings.RoughnessBias = (float)_txtRtRoughnessBias.Value;
            if (_txtRtMetallicScale != null) RtSettings.MetallicScale = (float)_txtRtMetallicScale.Value;
            if (_txtRtMetallicBias != null) RtSettings.MetallicBias = (float)_txtRtMetallicBias.Value;
            if (_txtRtIndirect != null) RtSettings.IndirectScale = (float)_txtRtIndirect.Value;
            if (_txtRtEnvIntensity != null) RtSettings.EnvIntensity = (float)_txtRtEnvIntensity.Value;
            if (_txtRtDenoisePasses != null) RtSettings.DenoisePasses = (int)_txtRtDenoisePasses.Value;
            if (_txtRtFireflyThreshold != null) RtSettings.FireflyThreshold = (float)_txtRtFireflyThreshold.Value;
            if (_txtRtFireflyMix != null) RtSettings.FireflyMix = (float)_txtRtFireflyMix.Value;
            if (_txtRtSpatialStrength != null) RtSettings.SpatialStrength = (float)_txtRtSpatialStrength.Value;
            if (_txtRtDepthSensitivity != null) RtSettings.DepthSensitivity = (float)_txtRtDepthSensitivity.Value;
            if (_txtRtNormalSensitivity != null) RtSettings.NormalSensitivity = (float)_txtRtNormalSensitivity.Value;
            if (_txtRtLumaSensitivity != null) RtSettings.LumaSensitivity = (float)_txtRtLumaSensitivity.Value;
            if (_txtRtTemporalHistory != null) RtSettings.TemporalHistory = (float)_txtRtTemporalHistory.Value;
            if (_txtRtTlasCullDistance != null) RtSettings.TlasCullDistance = (float)_txtRtTlasCullDistance.Value;
            if (_txtRtTraceScale != null) RtSettings.TraceResolutionScale = (float)_txtRtTraceScale.Value;
            RtSettings.Clamp();
            MarkRtCustom();
            DirtyRt();
        }

        private void ApplyRtReflectionFields()
        {
            _txtRtReflectionSoftness?.CommitPendingEdit();
            _txtRtMetallicMin?.CommitPendingEdit();
            if (_txtRtReflectionSoftness != null) RtSettings.ReflectionSoftness = (float)_txtRtReflectionSoftness.Value;
            if (_txtRtMetallicMin != null) RtSettings.ReflectionMetallicMin = (float)_txtRtMetallicMin.Value;
            RtSettings.Clamp();
            MarkRtReflectionCustom();
            DirtyRt();
        }

        private void MarkRtCustom()
        {
            if (_applyingRtSetup) return;
            RtSettings.NotifyManualEdit();
            if (_selectRtSetup != null)
                _selectRtSetup.SelectedValue = RaytracingSetup.Custom;
        }

        private void MarkRtReflectionCustom()
        {
            if (_applyingRtReflection) return;
            RtSettings.NotifyReflectionEdit();
            if (_selectRtReflection != null)
                _selectRtReflection.SelectedValue = RtReflectionQuality.Custom;
        }

        private static void DirtyRt()
        {
            MarkSceneRenderSettingsDirty();
            VulkanRTManager.Current?.RequestRtQualitySettle();
            InvalidateRenderer();
        }

        private void ApplyRenderScale()
        {
            if (_txtRenderScale.IsEditing)
                return;
            _txtRenderScale.CommitPendingEdit();
            if (GameRenderer.Current == null)
                return;
            float scale = (float)_txtRenderScale.Value;
            if (Math.Abs(GameRenderer.Current.RenderScale - scale) < 0.0001f &&
                Math.Abs(EngineSettings.Current.RenderScale - scale) < 0.0001f)
                return;
            GameRenderer.Current.RenderScale = scale;
            EngineSettings.Current.RenderScale = scale;
            InvalidateRenderer();
        }

        // private void AutoConfigureVsmAtlas()
        // {
        //     VsmSettings.EnableAutoAtlas = true;
        //     var rt = VulkanRTManager.Current;
        //     int w = rt?.RenderWidth ?? 1920;
        //     int h = rt?.RenderHeight ?? 1080;
        //     GameRenderer.Vsm.AutoConfigureAtlas(w, h, 2, VsmSettings.PagesPerPointLight());
        //     _selectAtlasSize.SelectedValue = GetAtlasSizeEnum(GameRenderer.Vsm.PhysicalAtlasRes);
        //     _lblAtlasValue.Text = $"({GameRenderer.Vsm.PhysicalAtlasRes})";
        //     InvalidateRenderer();
        //     _lblHint.Text = $"VSM atlas set to {GameRenderer.Vsm.PhysicalAtlasRes}px for {w}×{h} viewport.";
        // }

        private void ResetDefaults()
        {
            EditorGlobals.ShowViewportGrid = true;
            EditorGlobals.SaveEditorConfig();

            GameRenderer.ResetSceneRenderSettingsToDefaults();
            GlobalWindows.SceneView?.RequestEnvironmentHdrReload();

            _txtBloomIntensity.SetValue(GameRenderer.EmissiveBloomIntensity, notify: true);
            _txtBloomBlurRadius.SetValue(GameRenderer.EmissiveBloomBlurRadius, notify: true);
            _txtBloomPasses.SetValue(GameRenderer.EmissiveBloomBlurPasses, notify: true);
            _txtBloomBoost.SetValue(GameRenderer.EmissiveBloomBoost, notify: true);
            _txtBloomThreshold.SetValue(GameRenderer.EmissiveBloomThreshold, notify: true);
            _txtRenderScale.SetValue(1f, notify: true);
            _selectEnvironmentType.SelectedValue = GameRenderer.ActiveEnvironmentType;
            _chkEnableIbl.IsChecked = GameRenderer.EnableIBL;
            if (_chkSoftShadowUmbraFloor != null)
                _chkSoftShadowUmbraFloor.IsChecked = GameRenderer.SoftShadowUmbraFloor;
            _environmentColorSwatch.Color = new Vector4(GameRenderer.EnvironmentColor, 1f);

            SyncFromRenderer();
            InvalidateRenderer();
            _lblHint.Text = Loc.T("Restored default render settings.");
        }

        private IVBox CreateCategoryPanel(RenderSettingsCategory category)
        {
            if (_categoryPanels.TryGetValue(category, out var existing))
                return existing;

            var panel = new IVBox
            {
                Size = new Vector2(_formWidth + FormPadding * 2f, 1100),
                Padding = new Vector4(FormPadding, FormPadding, FormPadding, FormPadding),
                Interval = 8,
                AutoSizeChildren = false
            };
            _categoryPanels.Add(category, panel);
            return panel;
        }

        private void SelectCategory(RenderSettingsCategory category)
        {
            _activeCategory = category;
            var panel = _categoryPanels[category];
            panel.Position = Vector2.Zero;
            _settingsScroll.SetContent(panel);
            ResizePanelRows(panel);
            float contentH = Math.Max(panel.GetContentHeight(), _settingsScroll.Size.Y);
            panel.Size = new Vector2(_formWidth + FormPadding * 2f, contentH);
            _settingsScroll.UpdateLayout();
        }

        private static string CategoryLabel(RenderSettingsCategory category) => Loc.T(category switch
        {
            RenderSettingsCategory.Shadows => "Shadows",
            RenderSettingsCategory.RayTracing => "Ray Tracing",
            RenderSettingsCategory.Environment => "Environment",
            RenderSettingsCategory.PostProcessing => "Post Processes",
            RenderSettingsCategory.Volumetrics => "Volumetrics",
            RenderSettingsCategory.Performance => "Performance",
            RenderSettingsCategory.Viewport => "Viewport",
            RenderSettingsCategory.Advanced => "Advanced",
            _ => category.ToString()
        });

        // private void UpdateVsmSectionEnabled()
        // {
        //     bool enabled = _chkVsm.IsChecked;
        //     _chkVsmDebug.IsEnabled = enabled;
        //     foreach (var control in _vsmControls)
        //         control.IsEnabled = enabled;
        // }

        private void UpdateBloomSectionEnabled()
        {
            bool enabled = _chkEmissiveBloom.IsChecked;
            foreach (var control in _bloomControls)
                control.IsEnabled = enabled;
        }

        private void UpdateVolumetricSectionEnabled()
        {
            bool enabled = _chkVolumetricFog != null && _chkVolumetricFog.IsChecked;
            foreach (var control in _volumetricControls)
                control.IsEnabled = enabled;
        }

        private void ApplyVolumetricFields()
        {
            GameRenderer.VolumetricShadowContrast = (float)_txtVolShadowContrast.Value;
            GameRenderer.VolumetricShadowSoftness = (float)_txtVolShadowSoftness.Value;
            GameRenderer.VolumetricShadowFloor = (float)_txtVolShadowFloor.Value;
            GameRenderer.VolumetricScatteringScale = (float)_txtVolScatteringScale.Value;
            GameRenderer.VolumetricTemporalBlend = (float)_txtVolTemporalBlend.Value;
            MarkSceneRenderSettingsDirty();
            InvalidateRenderer();
        }

        private void UpdateShaftStrengthRowEnabled()
        {
            bool on = _chkLightShafts != null && _chkLightShafts.IsChecked;
            if (_shaftStrengthRow != null)
                _shaftStrengthRow.IsEnabled = on;
            if (_selectShaftStrength != null)
                _selectShaftStrength.IsEnabled = on;
        }

        private void UpdateEnvironmentColorVisibility()
        {
            bool showColor = GameRenderer.ActiveEnvironmentType == EnvironmentType.Color;
            _environmentColorRow.IsVisible = showColor;
            _environmentColorRow.IsEnabled = showColor;
            _environmentColorRow.Size = new Vector2(_formWidth, showColor ? 28f : 0f);
        }

        private void UpdateHdrSkyboxVisibility()
        {
            // HDR equirect drives CubeMap sky and IBL probes; PBR sky bakes its own probes.
            bool show = GameRenderer.ActiveEnvironmentType != EnvironmentType.PbrSky;
            _hdrSkyboxSection.IsVisible = show;
            _hdrSkyboxSection.IsEnabled = show;
            _hdrSkyboxSection.Size = new Vector2(_formWidth + FormPadding * 2f, show ? 110f : 0f);
        }

        private void UpdatePbrSkyVisibility()
        {
            bool show = GameRenderer.ActiveEnvironmentType == EnvironmentType.PbrSky;
            _pbrSkySection.IsVisible = show;
            _pbrSkySection.IsEnabled = show;
            // Collapse when hidden so the category panel doesn't leave a blank gap.
            float contentH = show ? Math.Max(120f, _pbrSkySection.GetContentHeight()) : 0f;
            _pbrSkySection.Size = new Vector2(_formWidth + FormPadding * 2f, contentH);
            if (_rainSection != null)
            {
                float rainH = Math.Max(120f, _rainSection.GetContentHeight());
                _rainSection.Size = new Vector2(_formWidth + FormPadding * 2f, rainH);
            }
        }

        private void OpenEnvironmentColorPicker()
        {
            Matrix4 worldM = _environmentColorSwatch.GetWorldMatrix();
            Vector4 localPos = new Vector4(20, -100, 0, 1);
            Vector4 screenPos4 = localPos * worldM;
            float invW = 1.0f / (screenPos4.W != 0 ? screenPos4.W : 1.0f);
            Vector2 targetPos = new Vector2(screenPos4.X * invW, screenPos4.Y * invW);

            var picker = new IColorPicker
            {
                Color = _environmentColorSwatch.Color,
                Position = targetPos
            };
            picker.OnColorChanged = c =>
            {
                GameRenderer.EnvironmentColor = new Vector3(c.X, c.Y, c.Z);
                _environmentColorSwatch.Color = c;
                MarkSceneRenderSettingsDirty();
                InvalidateRenderer();
            };
            OwnerUI?.AddEditorControl(picker);
        }

        private sealed class EnvironmentColorSwatch : UIControl
        {
            public Vector4 Color { get; set; }
            public Action? OnClick { get; set; }

            public override void OnMouseDown(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton button)
            {
                base.OnMouseDown(button);
                if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left)
                    OnClick?.Invoke();
            }

            public override void OnRender(Draw2D renderer, Virtual3D.Draw.Font? font)
            {
                renderer.DrawRect(Vector2.Zero, Size, Color, null);
                renderer.DrawRectOutline(Vector2.Zero, Size, new Vector4(1, 1, 1, 0.5f), 1.0f);
            }
        }

        /// <summary>Drop target for a Content Browser <c>.hdr</c> asset.</summary>
        private sealed class HdrAssetDropSlot : UIControl
        {
            private string _assetPath = "";
            private bool _dragHover;

            public string AssetPath
            {
                get => _assetPath;
                set => _assetPath = value ?? "";
            }

            public Action<string>? OnPathDropped { get; set; }

            public override void OnDragEnter(object data)
            {
                _dragHover = IsHdrDrag(data);
                base.OnDragEnter(data);
            }

            public override void OnDragLeave(object data)
            {
                _dragHover = false;
                base.OnDragLeave(data);
            }

            public override void OnDrop(object data)
            {
                _dragHover = false;
                if (data is DragContent content && !content.IsFolder && IsHdrExtension(content))
                {
                    string path = Virtual3D.Core.ResourceManager.NormalizePath(content.FilePath);
                    AssetPath = path;
                    OnPathDropped?.Invoke(path);
                    return;
                }
                base.OnDrop(data);
            }

            public override void OnRender(Draw2D renderer, Virtual3D.Draw.Font? font)
            {
                var theme = GameUI.CurrentTheme;
                Vector4 bg = _dragHover ? theme.DropZoneHoverBgColor : theme.DropZoneBgColor;
                renderer.DrawRect(Vector2.Zero, Size, bg, null);
                renderer.DrawRectOutline(
                    Vector2.Zero,
                    Size,
                    _dragHover ? theme.DropZoneHoverBorderColor : theme.DropZoneBorderColor,
                    1f);

                if (font == null) return;

                bool empty = string.IsNullOrWhiteSpace(AssetPath);
                string line1 = empty ? Loc.T("Drop .hdr here") : System.IO.Path.GetFileName(AssetPath);
                string line2 = empty
                    ? Loc.T("from Content Browser")
                    : (AssetPath.Length > 54 ? "…" + AssetPath[^53..] : AssetPath);

                const float scale1 = 0.72f;
                const float scale2 = 0.58f;
                const float gap = 4f;
                const float textNudgeY = 6f;
                float lineH1 = font.Height * scale1;
                float lineH2 = font.Height * scale2;
                float blockH = lineH1 + gap + lineH2;
                float yTop = MathF.Max(4f, (Size.Y - blockH) * 0.5f) + textNudgeY;

                font.DrawString(renderer, line1, new Vector2(10, yTop + font.Ascent * scale1), scale1, theme.DropZoneTextColor);
                font.DrawString(
                    renderer,
                    line2,
                    new Vector2(10, yTop + lineH1 + gap + font.Ascent * scale2),
                    scale2,
                    empty ? theme.DropZoneMutedTextColor : theme.DropZoneTextColor * new Vector4(1f, 1f, 1f, 0.85f));
            }

            private static bool IsHdrDrag(object data)
                => data is DragContent content && !content.IsFolder && IsHdrExtension(content);

            private static bool IsHdrExtension(DragContent content)
            {
                string ext = content.Extension;
                if (string.IsNullOrEmpty(ext))
                    ext = System.IO.Path.GetExtension(content.FilePath);
                return string.Equals(ext, ".hdr", StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// Invalidate GPU caches and mark the open scene dirty so Performance / MSAA / GUI MSAA
        /// (and any other setting that calls this) persist on Save Scene.
        /// </summary>
        private static void InvalidateRenderer()
        {
            MarkSceneRenderSettingsDirty();
            GameRenderer.InvalidateAllCaches();
        }

        private static GameRenderer.UpScalingType CurrentUpscale() =>
            GameRenderer.Current?.Upscaling ?? GameRenderer.UpScalingType.None;

        private static float CurrentRenderScale() =>
            GameRenderer.Current?.RenderScale ?? 1f;

        private static string HintText()
        {
            // string shadow = GameRenderer.EnableVirtualShadowMaps
            //     ? "Shadows: VSM only (legacy fallback disabled)."
            //     : "Shadows: legacy cubemap / 2D maps only.";
            // string odo = GameRenderer.OdoEnabled ? "ODO: on" : "ODO: off";
            string upscale = GameRenderer.Current?.Upscaling.ToString() ?? "None";
            return Loc.Tf("Shadows: CSM / 2D / cube (atlas VSM disabled). Upscaler: {0}. Save the scene to ship these settings in a game build.", upscale);
        }

        private static void MarkSceneRenderSettingsDirty()
        {
            if (EditorGlobals.CurrentGraph != null)
                EditorGlobals.CurrentGraph.IsDirty = true;
        }

        private TextLabel SectionLabel(string text) =>
            new TextLabel { Text = Loc.T(text), Size = new Vector2(_formWidth, 20), TextScale = 0.72f, LabelTextStyle = LabelTextStyle.SectionHeader };

        private TextLabel HintLabel(string text) =>
            new TextLabel { Text = Loc.T(text), Size = new Vector2(_formWidth, 28), TextScale = 0.58f, LabelTextStyle = LabelTextStyle.Hint };

        private ICheckbox AddCheckbox(IVBox root, string label, bool isChecked)
        {
            var checkbox = new ICheckbox
            {
                Text = Loc.T(label),
                Size = new Vector2(_formWidth, 24),
                IsChecked = isChecked,
                TextScale = 0.7f
            };
            root.AddChild(checkbox);
            return checkbox;
        }

        private NumberInput AddFloatField(IVBox root, string label, float defaultValue, float min, float max)
        {
            var row = new IHBox { Size = new Vector2(_formWidth, 22), Interval = 10, AutoSizeChildren = false };
            row.AddChild(new TextLabel { Text = Loc.T(label), Size = new Vector2(180, 22), TextScale = 0.7f });
            var input = new NumberInput
            {
                Text = defaultValue.ToString(),
                Size = new Vector2(_formWidth - 190, 22),
                TextScale = 0.75f,
                DefaultValue = defaultValue,
                Min = min,
                Max = max,
                DecimalPlaces = 3
            };
            row.AddChild(input);
            root.AddChild(row);
            return input;
        }

        private NumberInput AddIntField(IVBox root, string label, int defaultValue, int min, int max)
        {
            var row = new IHBox { Size = new Vector2(_formWidth, 22), Interval = 10, AutoSizeChildren = false };
            row.AddChild(new TextLabel { Text = Loc.T(label), Size = new Vector2(180, 22), TextScale = 0.7f });
            var input = new NumberInput
            {
                Text = defaultValue.ToString(),
                Size = new Vector2(_formWidth - 190, 22),
                TextScale = 0.75f,
                DefaultValue = defaultValue,
                Min = min,
                Max = max,
                IntegerMode = true
            };
            row.AddChild(input);
            root.AddChild(row);
            return input;
        }

        // private static AtlasSize GetAtlasSizeEnum(uint value)
        // {
        //     if (value >= 8192) return AtlasSize.Ultra;
        //     if (value >= 4096) return AtlasSize.High;
        //     return AtlasSize.Medium;
        // }
        //
        // private static uint GetAtlasSizeValue(AtlasSize size) => size switch
        // {
        //     AtlasSize.Medium => 2048,
        //     AtlasSize.High => 4096,
        //     AtlasSize.Ultra => 8192,
        //     _ => 4096
        // };
        //
        // private static bool ClampVsmQualityForAtlas(ref VSMQuality quality, AtlasSize atlasSize)
        // {
        //     // Ultra point (2048 virt) needs 1536 phys tiles → atlas edge >= 8192.
        //     if (quality == VSMQuality.Ultra && atlasSize != AtlasSize.Ultra)
        //     {
        //         quality = VSMQuality.High;
        //         return true;
        //     }
        //     return false;
        // }
        //
        // private static VSMQuality GetVSMQualityEnum(uint value)
        // {
        //     if (value >= 2048) return VSMQuality.Ultra;
        //     if (value >= 1024) return VSMQuality.High;
        //     if (value >= 512) return VSMQuality.Medium;
        //     return VSMQuality.Low;
        // }
        //
        // private static uint GetVSMQualityValue(VSMQuality quality) => quality switch
        // {
        //     VSMQuality.Low => 256,
        //     VSMQuality.Medium => 512,
        //     VSMQuality.High => 1024,
        //     VSMQuality.Ultra => 2048,
        //     _ => 512
        // };

        private void SyncRainFieldsFromSettings()
        {
            if (_chkRainEnabled != null) _chkRainEnabled.IsChecked = RainWeatherSettings.Enabled;
            if (_selectRainPreset != null)
                _selectRainPreset.SelectedValue = RainWeatherSettings.DetectPreset();
            _txtRainIntensity?.SetValue(RainWeatherSettings.Intensity, notify: false);
            _txtRainWindX?.SetValue(RainWeatherSettings.Wind.X, notify: false);
            _txtRainWindZ?.SetValue(RainWeatherSettings.Wind.Z, notify: false);
            _txtRainPuddleAmount?.SetValue(RainWeatherSettings.PuddleAmount, notify: false);
            _txtRainPuddleRadius?.SetValue(RainWeatherSettings.PuddleRadius, notify: false);
            _txtRainPuddleFade?.SetValue(RainWeatherSettings.PuddleFadeSeconds, notify: false);
            _txtRainBoxHeight?.SetValue(RainWeatherSettings.RainBoxHeight, notify: false);
            _txtRainFallBase?.SetValue(RainWeatherSettings.FallSpeedBase, notify: false);
            _txtRainFallBoost?.SetValue(RainWeatherSettings.FallSpeedBoost, notify: false);
            _txtRainStreakDensity?.SetValue(RainWeatherSettings.StreakDensity, notify: false);
            _txtRainSplashRate?.SetValue(RainWeatherSettings.SplashRate, notify: false);
            _txtRainVolumeStrength?.SetValue(RainWeatherSettings.VolumeStrength, notify: false);
            _txtRainLensStrength?.SetValue(RainWeatherSettings.LensStrength, notify: false);
            _txtRainWetGain?.SetValue(RainWeatherSettings.WetnessGain, notify: false);
            _txtRainWetLoss?.SetValue(RainWeatherSettings.WetnessLoss, notify: false);
            if (_chkRainIndoor != null) _chkRainIndoor.IsChecked = RainWeatherSettings.IndoorOcclusion;
            if (_chkRainSplashes != null) _chkRainSplashes.IsChecked = RainWeatherSettings.Splashes;
            if (_chkRainLens != null) _chkRainLens.IsChecked = RainWeatherSettings.LensFlecks;
            if (_chkRainVolume != null) _chkRainVolume.IsChecked = RainWeatherSettings.VolumeHaze;
        }

        private void MarkRainCustomIfNeeded()
        {
            if (_applyingRainPreset || _selectRainPreset == null)
                return;
            _selectRainPreset.SelectedValue = RainWeatherSettings.DetectPreset();
        }

        private IHBox AddEnumSelectorRow(IVBox root, string label, Type enumType, object initialValue, out EnumSelector selector, out TextLabel valueLabel)
        {
            var row = new IHBox { Size = new Vector2(_formWidth, 24), Interval = 10, AutoSizeChildren = false };
            row.AddChild(new TextLabel { Text = Loc.T(label), Size = new Vector2(180, 24), TextScale = 0.7f });

            selector = new EnumSelector(enumType)
            {
                Size = new Vector2(_formWidth - 260, 24),
                SelectedValue = initialValue,
                ShowTypePrefix = false,
                TextScale = 0.7f
            };
            row.AddChild(selector);

            valueLabel = new TextLabel
            {
                Text = $"({initialValue})",
                Size = new Vector2(60, 24),
                TextScale = 0.7f
            };
            row.AddChild(valueLabel);
            root.AddChild(row);
            return row;
        }
    }
}
