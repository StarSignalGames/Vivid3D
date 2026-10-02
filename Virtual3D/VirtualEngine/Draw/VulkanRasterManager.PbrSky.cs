using System;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.ECS;
using Virtual3D.World;

namespace Virtual3D.Draw
{
    public unsafe partial class VulkanRasterManager
    {
        /// <summary>Sentinel on <see cref="ELight.SourceRadius"/> so we never overwrite scene lights.</summary>
        private const float CelestialLightSentinel = -7777f;

        private VulkanAtmosphereLuts? _atmosphereLuts;
        private int _pbrSkySunEntity = -1;
        private int _pbrSkyMoonEntity = -1;
        private IBLTask? _pbrSkyIblTask;
        private TexCube? _pbrSkyEnvTex;
        private TexCube? _pbrSkyPrefTex;
        private long _pbrSkyLastTickMs;
        private long _pbrSkyLastIblBakeMs;
        private Vector3 _lastSyncedSunDir;
        private Vector3 _lastSyncedMoonDir;
        private bool _pbrSkyIblNeedsExposureRebake = true;
        private bool _pbrSkyShPending;
        /// <summary>Tracks prior-frame PBR sky so leave transitions can rebind skybox descriptors once.</summary>
        private bool _pbrSkyWasActive;

        /// <summary>Minimum real-time seconds between IBL rebakes while time is playing.</summary>
        private const float PbrSkyIblMinRealSeconds = 1.5f;
        /// <summary>Simulated hours of day change before an IBL rebake while playing.</summary>
        private const float PbrSkyIblHoursWhilePlaying = 0.5f;

        private void EnsureAtmosphereLuts()
        {
            if (_atmosphereLuts != null) return;
            IBLProcessor.Init(_rt.Context);
            _atmosphereLuts = new VulkanAtmosphereLuts(_rt.Context, _rt.Sampler);
            _atmosphereLuts.EnsureLuts();
            GameRenderer.Atmosphere = _atmosphereLuts;
            _rasterDescriptorDirty[0] |= RasterDescriptorDirty.Skybox | RasterDescriptorDirty.ClusteredG;
            _rasterDescriptorDirty[1] |= RasterDescriptorDirty.Skybox | RasterDescriptorDirty.ClusteredG;
            _pbrSkyIblNeedsExposureRebake = true;
        }

        private Vector3 _lastShSunDir;
        private float _lastShSunElevation = float.NaN;

        private void TickPbrSky(float deltaSeconds)
        {
            if (!Renderer.UsesPbrSky) return;
            PbrSkySettings.Tick(deltaSeconds);
            if (CloudSettings.Enabled)
                CloudSettings.TickWind(deltaSeconds);
            EnsureAtmosphereLuts();
            if (_pbrSkyIblNeedsExposureRebake)
            {
                PbrSkySettings.ForceIblRebake = true;
                _pbrSkyIblNeedsExposureRebake = false;
            }
            // Diffuse SH only when the sun moved enough — every-frame SH was free compute waste
            // while the editor camera orbits under a static sky.
            var cel = PbrSkySettings.Current;
            bool sunMoved = float.IsNaN(_lastShSunElevation)
                || (cel.SunDir - _lastShSunDir).LengthSquared > 1e-8f
                || Math.Abs(cel.SunElevation - _lastShSunElevation) > 1e-5f;
            if (sunMoved || PbrSkySettings.ForceIblRebake)
            {
                _pbrSkyShPending = true;
                _lastShSunDir = cel.SunDir;
                _lastShSunElevation = cel.SunElevation;
            }
            MaybeRebakePbrSkyIbl();
            BindPbrSkyIblToRenderer();
        }

        /// <summary>
        /// Record clear-sky SH into the frame compute command buffer (before lighting).
        /// Called from the main raster path after Hal(computeCmd).Begin().
        /// </summary>
        private void RecordPbrSkyDiffuseSh(CommandBuffer computeCmd)
        {
            if (!_pbrSkyShPending || !Renderer.UsesPbrSky || _atmosphereLuts == null)
                return;
            _pbrSkyShPending = false;
            try
            {
                _atmosphereLuts.RecordSkyDiffuseSh(computeCmd, PbrSkySettings.Current);
                GameRenderer.Atmosphere = _atmosphereLuts;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[PbrSky] SH diffuse record failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Keep Sun/Moon directionals in sync on the live ECS (and any render snapshot).
        /// Call before snapshot build so cache invalidation sees direction changes.
        /// </summary>
        public void SyncPbrSkyCelestialLightsToRegistry(ECSRegistry registry)
        {
            if (registry == null) return;

            if (!Renderer.UsesPbrSky)
            {
                DeactivateCelestialLight(registry, ref _pbrSkySunEntity);
                DeactivateCelestialLight(registry, ref _pbrSkyMoonEntity);
                // Leaving PBR: stop feeding clear-sky SH into deferred (useSkySh=1 left the
                // CubeMap path with outdoor diffuse + HDR specular ≈ several× too bright).
                if (GameRenderer.Atmosphere == _atmosphereLuts)
                    GameRenderer.Atmosphere = null;
                // Dual-buffered skybox sets may still hold the clear-sky cube — force rebind
                // after SceneView restores the HDR EnvironmentMap (once per leave).
                if (_pbrSkyWasActive)
                {
                    _rasterDescriptorDirty[0] |= RasterDescriptorDirty.Skybox | RasterDescriptorDirty.ClusteredG;
                    _rasterDescriptorDirty[1] |= RasterDescriptorDirty.Skybox | RasterDescriptorDirty.ClusteredG;
                    _skyboxBoundEnvView[0] = ulong.MaxValue;
                    _skyboxBoundEnvView[1] = ulong.MaxValue;
                    _pbrSkyWasActive = false;
                }
                return;
            }

            _pbrSkyWasActive = true;

            PbrSkySettings.Tick(0f); // ensure Current matches latest UI scrub
            var cel = PbrSkySettings.Current;

            // Direction = ray travel direction (scene convention). Lighting uses L = -Direction.
            Vector3 sunRay = -cel.SunDir;
            Vector3 moonRay = -cel.MoonDir;

            bool sunLit = cel.SunElevation > -0.05f && cel.SunLightIntensity > 1e-4f;
            bool moonLit = cel.MoonElevation > -0.05f && cel.MoonLightIntensity > 1e-4f;

            if (sunLit)
            {
                // Keep CSM/VSM defaults healthy while isolating directional shadows.
                if (!GameRenderer.EnableDirectionalCSM)
                    GameRenderer.EnableDirectionalCSM = true;
                if (GameRenderer.EnableVirtualShadowMaps && !GameRenderer.VsmPointLightsOnly)
                    GameRenderer.VsmPointLightsOnly = true;

                // Floor twilight intensity so CastShadows stays on whenever the disc is visible.
                float sunIntensity = Math.Max(cel.SunLightIntensity, cel.SunElevation > -0.05f ? 0.12f : 0f);
                // Sun shafts use a dedicated volumetric raymarch pass (cloud shadow cookie).
                // Keep froxels for point/spot only.
                bool sunVolumetric = false;
                _pbrSkySunEntity = EnsureCelestialDirectional(
                    registry, _pbrSkySunEntity,
                    cel.SunLightColor, sunIntensity, sunRay,
                    Math.Clamp(GameRenderer.DirectionalCsmAtlasResolution, 2048, 8192),
                    castShadows: true,
                    enableVolumetric: sunVolumetric);
            }
            else
            {
                DisableCelestialLight(registry, _pbrSkySunEntity);
            }

            if (moonLit)
            {
                _pbrSkyMoonEntity = EnsureCelestialDirectional(
                    registry, _pbrSkyMoonEntity,
                    cel.MoonLightColor, cel.MoonLightIntensity, moonRay, 1024,
                    castShadows: true,
                    enableVolumetric: false);
            }
            else
            {
                DisableCelestialLight(registry, _pbrSkyMoonEntity);
            }

            // Celestial sun/moon replace authored directionals — BakeToECS restores them each
            // frame, so mute after bake or the scene Directional Light stacks with the sky sun.
            MuteSceneDirectionals(registry);

            _lastSyncedSunDir = sunRay;
            _lastSyncedMoonDir = moonRay;
        }

        private void SyncPbrSkyCelestialLights(ECSRegistry registry, List<int> activeLightIndices)
        {
            SyncPbrSkyCelestialLightsToRegistry(registry);

            activeLightIndices.Clear();
            if (IsActiveCelestialLight(registry, _pbrSkySunEntity))
                activeLightIndices.Add(_pbrSkySunEntity);
            if (IsActiveCelestialLight(registry, _pbrSkyMoonEntity))
                activeLightIndices.Add(_pbrSkyMoonEntity);
            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (i == _pbrSkySunEntity || i == _pbrSkyMoonEntity)
                    continue;
                if (registry.EntityActive[i] && (registry.ComponentMask[i] & ECSRegistry.MaskLight) != 0
                    && registry.Lights[i].Intensity > 1e-5f)
                    activeLightIndices.Add(i);
            }
            _currentLightCount = Math.Min(activeLightIndices.Count, 16);
        }

        /// <summary>
        /// Zero authored directional lights while PBR sky owns the sun/moon.
        /// Safe to call every frame after BakeToECS (which rewrites intensities from the graph).
        /// </summary>
        private void MuteSceneDirectionals(ECSRegistry registry)
        {
            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (i == _pbrSkySunEntity || i == _pbrSkyMoonEntity)
                    continue;
                if (!registry.EntityActive[i]
                    || (registry.ComponentMask[i] & ECSRegistry.MaskLight) == 0)
                    continue;
                ref var light = ref registry.Lights[i];
                if (light.Type != Light3DType.Directional)
                    continue;
                if (light.SourceRadius == CelestialLightSentinel)
                    continue;
                light.Intensity = 0f;
                light.CastShadows = false;
                light.ShadowMapIdx = -1;
            }
        }

        private static void DeactivateCelestialLight(ECSRegistry registry, ref int entity)
        {
            if (entity < 0) return;
            if (entity < registry.EntityCount
                && registry.EntityActive[entity]
                && (registry.ComponentMask[entity] & ECSRegistry.MaskLight) != 0
                && registry.Lights[entity].SourceRadius == CelestialLightSentinel)
            {
                registry.EntityActive[entity] = false;
                registry.ComponentMask[entity] = 0;
            }
            entity = -1;
        }

        private static void DisableCelestialLight(ECSRegistry registry, int entity)
        {
            if (!IsOurCelestial(registry, entity)) return;
            ref var light = ref registry.Lights[entity];
            light.Intensity = 0f;
            light.CastShadows = false;
            light.ShadowMapIdx = -1;
        }

        private static bool IsOurCelestial(ECSRegistry registry, int entity)
        {
            return entity >= 0
                && entity < registry.EntityCount
                && registry.EntityActive[entity]
                && (registry.ComponentMask[entity] & ECSRegistry.MaskLight) != 0
                && registry.Lights[entity].SourceRadius == CelestialLightSentinel;
        }

        private static bool IsActiveCelestialLight(ECSRegistry registry, int entity)
        {
            return IsOurCelestial(registry, entity) && registry.Lights[entity].Intensity > 1e-4f;
        }

        private int EnsureCelestialDirectional(
            ECSRegistry registry, int entity,
            Vector3 color, float intensity, Vector3 direction, int shadowRes, bool castShadows,
            bool enableVolumetric)
        {
            if (intensity <= 1e-5f)
            {
                DisableCelestialLight(registry, entity);
                return entity;
            }

            if (!IsOurCelestial(registry, entity))
            {
                entity = -1;
                entity = registry.CreateEntity();
                if (entity < 0) return -1;
                registry.AddTransform(entity, Matrix4.Identity);
                registry.AddLight(entity, color, intensity, 0f);
            }

            ref var light = ref registry.Lights[entity];
            light.Type = Light3DType.Directional;
            light.Color = color;
            light.Intensity = intensity;
            light.Direction = direction.LengthSquared > 1e-8f ? Vector3.Normalize(direction) : new Vector3(0f, -1f, 0f);
            light.CastShadows = castShadows && intensity > 1e-4f;
            light.ShadowResolution = shadowRes;
            light.EnableVolumetric = enableVolumetric;
            light.HasSpecular = true;
            light.Range = 0f;
            light.SourceRadius = CelestialLightSentinel;
            if (!light.CastShadows)
                light.ShadowMapIdx = -1;
            return entity;
        }

        private void MaybeRebakePbrSkyIbl()
        {
            // Clear-sky specular only (no clouds). Diffuse is SH-in-shader.
            if (!Renderer.UsesPbrSky) return;
            if (_atmosphereLuts == null) return;

            long nowMs = Environment.TickCount64;
            bool playing = MathF.Abs(PbrSkySettings.PlayRate) > 1e-6f;
            float hourThresh = playing ? PbrSkyIblHoursWhilePlaying : 0.15f;

            if (!PbrSkySettings.ForceIblRebake)
            {
                if (!PbrSkySettings.ShouldRebakeIbl(hourThresh))
                    return;
                if (playing && _pbrSkyLastIblBakeMs != 0
                    && (nowMs - _pbrSkyLastIblBakeMs) < (long)(PbrSkyIblMinRealSeconds * 1000f))
                    return;
            }

            try
            {
                DisposePbrSkyIblTaskForRebake();

                var envVk = _atmosphereLuts.BakeEnvCubemap(PbrSkySettings.Current);
                _pbrSkyIblTask = new IBLTask
                {
                    SourcePath = "pbr_sky_procedural",
                    EnvMap = envVk,
                    State = IBLState.GeneratingIrr
                };

                bool needBrdfLut = GameRenderer.BrdfLUT?.VulkanTexture == null
                    || GameRenderer.BrdfLUT.VulkanTexture.ImageView.Handle == 0;

                IBLProcessor.BakeFilteredMapsFromEnv(
                    _pbrSkyIblTask,
                    ensureBrdfLut: needBrdfLut,
                    bakeIrradiance: false);

                _pbrSkyEnvTex = envVk;
                _pbrSkyPrefTex = _pbrSkyIblTask.PrefilterMap;

                BindPbrSkyIblToRenderer();

                if (_pbrSkyIblTask.BrdfLUT != null)
                    GameRenderer.BrdfLUT = _pbrSkyIblTask.BrdfLUT;

                PbrSkySettings.MarkIblBaked();
                _pbrSkyLastIblBakeMs = nowMs;
                _rasterDescriptorDirty[0] |= RasterDescriptorDirty.Skybox | RasterDescriptorDirty.ClusteredG;
                _rasterDescriptorDirty[1] |= RasterDescriptorDirty.Skybox | RasterDescriptorDirty.ClusteredG;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[PbrSky] IBL rebake failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Disposes the previous PBR-sky IBL task without destroying GPU maps still referenced
        /// by <see cref="GameRenderer"/> (especially the BRDF LUT — disposing it left binding 6
        /// with a null ImageView and crashed SceneView on the next Bake).
        /// </summary>
        private void DisposePbrSkyIblTaskForRebake()
        {
            if (_pbrSkyIblTask == null)
                return;

            // Env cubemap is owned by atmosphere LUTs.
            _pbrSkyIblTask.EnvMap = null;

            // BRDF LUT is shared globally — keep it alive across rebakes.
            if (_pbrSkyIblTask.BrdfLUT != null
                && ReferenceEquals(GameRenderer.BrdfLUT?.VulkanTexture, _pbrSkyIblTask.BrdfLUT))
            {
                _pbrSkyIblTask.BrdfLUT = null;
            }

            // Prefilter / irradiance are replaced this rebake — clear renderer refs first
            // so we don't leave GameRenderer pointing at destroyed VkImageViews.
            if (_pbrSkyIblTask.PrefilterMap != null
                && ReferenceEquals(GameRenderer.PrefilterMap?.VulkanTexture, _pbrSkyIblTask.PrefilterMap))
            {
                GameRenderer.PrefilterMap = null;
            }

            if (_pbrSkyIblTask.IrradianceMap != null
                && ReferenceEquals(GameRenderer.IrradianceMap?.VulkanTexture, _pbrSkyIblTask.IrradianceMap))
            {
                GameRenderer.IrradianceMap = null;
            }

            _pbrSkyIblTask.Dispose();
            _pbrSkyIblTask = null;
        }

        private void BindPbrSkyIblToRenderer()
        {
            if (_pbrSkyEnvTex != null)
                GameRenderer.EnvironmentMap = _pbrSkyEnvTex;
            // Diffuse: SH SSBO via Atmosphere — do not stomp IrradianceMap with a sky cube.
            if (_pbrSkyPrefTex != null)
                GameRenderer.PrefilterMap = _pbrSkyPrefTex;
            GameRenderer.Atmosphere = _atmosphereLuts;
        }

        private void DisposePbrSky()
        {
            _pbrSkySunEntity = -1;
            _pbrSkyMoonEntity = -1;
            _pbrSkyShPending = false;
            if (GameRenderer.Atmosphere == _atmosphereLuts)
                GameRenderer.Atmosphere = null;
            DisposePbrSkyIblTaskForRebake();
            _atmosphereLuts?.Dispose();
            _atmosphereLuts = null;
            _pbrSkyEnvTex = null;
            _pbrSkyPrefTex = null;
            DisposeClouds();
        }
    }
}
