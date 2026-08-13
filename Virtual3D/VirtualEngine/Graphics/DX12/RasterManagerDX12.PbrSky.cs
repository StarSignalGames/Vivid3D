using System;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.ECS;
using Virtual3D.World;

namespace Virtual3D.Graphics.DX12
{
    public unsafe partial class RasterManagerDX12
    {
        private const float CelestialLightSentinel = -7777f;

        private AtmosphereLutsDX12? _atmosphereLuts;
        private int _pbrSkySunEntity = -1;
        private int _pbrSkyMoonEntity = -1;
        private IBLTask? _pbrSkyIblTask;
        private Texture? _pbrSkyEnvTex;
        private Texture? _pbrSkyPrefTex;
        private long _pbrSkyLastTickMs;
        private long _pbrSkyLastIblBakeMs;
        private bool _pbrSkyWasActive;
        private long _pbrSkyBakeBackoffUntilMs;
        private long _pbrSkyLutBackoffUntilMs;
        private bool _pbrSkyIblNeedsExposureRebake = true;
        private bool _pbrSkyShPending;
        private GPUBuffer? _dummySkyShBuffer;

        private const float PbrSkyIblMinRealSeconds = 1.5f;
        private const float PbrSkyIblHoursWhilePlaying = 0.5f;

        private void EnsureAtmosphereLuts()
        {
            if (_atmosphereLuts != null)
            {
                // Recover if a prior dispose left a dead instance referenced.
                if (_atmosphereLuts.LutsReady
                    && _atmosphereLuts.Transmittance != null
                    && !IsDisposedTexture(_atmosphereLuts.Transmittance))
                    return;
                try { _atmosphereLuts.Dispose(); } catch { /* best effort */ }
                _atmosphereLuts = null;
            }

            // LUT bake uses a separate short backoff from env-cube failures.
            if (Environment.TickCount64 < _pbrSkyLutBackoffUntilMs)
                return;

            try
            {
                IBLProcessorDX12.Init(_api);
                var luts = new AtmosphereLutsDX12(_api);
                try
                {
                    luts.EnsureLuts();
                }
                catch
                {
                    luts.Dispose();
                    throw;
                }

                _atmosphereLuts = luts;
                GameRenderer.Atmosphere = _atmosphereLuts;
                _pbrSkyIblNeedsExposureRebake = true;
                _loggedPbrSkyMode = false; // allow mode log to refresh once LUTs exist
                _pbrSkyLutBackoffUntilMs = 0;
                Console.WriteLine("[PbrSky/DX12] Atmosphere provider ready (LUTs baked).");
            }
            catch (Exception ex)
            {
                _pbrSkyLutBackoffUntilMs = Environment.TickCount64 + 3000;
                Console.WriteLine($"[PbrSky/DX12] Atmosphere LUT ensure failed: {ex.GetType().Name}: {ex.Message}");
                throw;
            }
        }

        private void EnsureDummySkyShBuffer()
        {
            if (_dummySkyShBuffer != null) return;
            // Storage + HostVisible is illegal on DX12 (UAV flag cannot sit on UPLOAD heap).
            // Device-local + staged zero upload → useSkySh stays 0 for non-PBR-sky frames.
            _dummySkyShBuffer = _api.CreateBuffer(
                AtmosphereLutsDX12.SkyShBufferBytesConst,
                GPUBufferUsage.Storage,
                GPUMemoryUsage.DeviceLocal);
            byte[] zeros = new byte[AtmosphereLutsDX12.SkyShBufferBytesConst];
            fixed (byte* p = zeros)
                _dummySkyShBuffer.Write(0, p, (ulong)zeros.Length);
        }

        /// <summary>
        /// CPU-side PBR sky advance + LUT/IBL bake. Must run <b>outside</b> the frame
        /// <see cref="GraphicsAPI.ExecuteImmediate"/> — nested immediate submits during
        /// open command-list recording caused SEH / DEVICE_REMOVED and sampler-heap leaks.
        /// </summary>
        public void PreparePbrSky()
        {
            if (!GameRenderer.UsesPbrSky) return;

            long nowMs = Environment.TickCount64;
            float dt = _pbrSkyLastTickMs == 0
                ? (1f / 60f)
                : Math.Clamp((nowMs - _pbrSkyLastTickMs) / 1000f, 0f, 0.25f);
            _pbrSkyLastTickMs = nowMs;

            try
            {
                TickPbrSky(dt);
            }
            catch (Exception ex)
            {
                // Heap exhaustion / DEVICE_REMOVED leave the process in a bad descriptor state —
                // stop retrying every frame (each failed EnsureAtmosphere/CreateSampler burned slots).
                bool exhausted = ex is InvalidOperationException
                    && ex.Message.Contains("DescriptorHeapAllocatorDX12", StringComparison.Ordinal);
                bool seh = ex is System.Runtime.InteropServices.SEHException
                    || ex.GetType().Name.Contains("SEH", StringComparison.OrdinalIgnoreCase)
                    || ex.Message.Contains("External component", StringComparison.OrdinalIgnoreCase);
                if (exhausted || seh)
                {
                    PbrSkySettings.ForceIblRebake = false;
                    _pbrSkyBakeBackoffUntilMs = Environment.TickCount64 + (exhausted ? 30000 : 5000);
                }
                Console.WriteLine($"[PbrSky/DX12] Tick failed: {ex.GetType().Name}: {ex.Message}");
            }
        }

        private void TickPbrSky(float deltaSeconds)
        {
            if (!GameRenderer.UsesPbrSky) return;
            PbrSkySettings.Tick(deltaSeconds);
            if (CloudSettings.Enabled)
                CloudSettings.TickWind(deltaSeconds);
            EnsureAtmosphereLuts();
            EnsureDummySkyShBuffer();
            if (_pbrSkyIblNeedsExposureRebake)
            {
                PbrSkySettings.ForceIblRebake = true;
                _pbrSkyIblNeedsExposureRebake = false;
            }
            // Static LastIblBakeHours can survive RasterManager rebuild / failed bind —
            // never skip rebake while we have no clear-sky cube or LUTs to show.
            bool missingEnv = _pbrSkyEnvTex == null || IsDisposedTexture(_pbrSkyEnvTex);
            bool missingLuts = _atmosphereLuts == null || !_atmosphereLuts.LutsReady;
            if (missingEnv)
            {
                _pbrSkyEnvTex = null;
                PbrSkySettings.ForceIblRebake = true;
                PbrSkySettings.LastIblBakeHours = float.NaN;
                _pbrSkyBakeBackoffUntilMs = 0;
            }
            else if (missingLuts)
            {
                // Keep the short LUT backoff — clearing it every frame defeated retries and
                // hammered the sampler heap when the Atmosphere ctor was failing.
            }
            else if (PbrSkySettings.ForceIblRebake)
            {
                _pbrSkyBakeBackoffUntilMs = 0;
            }
            _pbrSkyShPending = true;
            MaybeRebakePbrSkyIbl();
            BindPbrSkyIblToRenderer();
        }

        private void RecordPbrSkyDiffuseSh(CommandBuffer cmd)
        {
            if (!_pbrSkyShPending || !GameRenderer.UsesPbrSky || _atmosphereLuts == null)
                return;
            _pbrSkyShPending = false;
            try
            {
                _atmosphereLuts.RecordSkyDiffuseSh(cmd, PbrSkySettings.Current);
                GameRenderer.Atmosphere = _atmosphereLuts;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[PbrSky/DX12] SH diffuse record failed: {ex.Message}");
            }
        }

        /// <summary>Sync Sun/Moon directionals into the live ECS (call before snapshot).</summary>
        public void SyncPbrSkyCelestialLightsToRegistry(ECSRegistry registry)
        {
            if (registry == null) return;

            if (!GameRenderer.UsesPbrSky)
            {
                DeactivateCelestialLight(registry, ref _pbrSkySunEntity);
                DeactivateCelestialLight(registry, ref _pbrSkyMoonEntity);
                // Leaving PBR: stop feeding clear-sky SH into deferred (useSkySh=1 left the
                // CubeMap path with outdoor diffuse + HDR specular ≈ several× too bright).
                if (GameRenderer.Atmosphere == _atmosphereLuts)
                    GameRenderer.Atmosphere = null;
                if (_pbrSkyWasActive)
                {
                    // Force skybox to rebind the restored HDR cube (same race as VK dual-buffer).
                    _skyboxBoundCubeId = 0;
                    _pbrSkyWasActive = false;
                }
                return;
            }

            _pbrSkyWasActive = true;

            PbrSkySettings.Tick(0f);
            var cel = PbrSkySettings.Current;
            Vector3 sunRay = -cel.SunDir;
            Vector3 moonRay = -cel.MoonDir;

            bool sunLit = cel.SunDir.Y > 0f && cel.SunLightIntensity > 1e-4f;
            bool moonLit = cel.MoonDir.Y > 0f && cel.MoonLightIntensity > 1e-4f;

            if (sunLit)
            {
                _pbrSkySunEntity = EnsureCelestialDirectional(
                    registry, _pbrSkySunEntity,
                    cel.SunLightColor, cel.SunLightIntensity, sunRay,
                    Math.Clamp(GameRenderer.DirectionalCsmAtlasResolution, 4096, 8192),
                    castShadows: true);
            }
            else
            {
                DisableCelestialLight(registry, _pbrSkySunEntity);
            }

            if (moonLit)
            {
                _pbrSkyMoonEntity = EnsureCelestialDirectional(
                    registry, _pbrSkyMoonEntity,
                    cel.MoonLightColor, cel.MoonLightIntensity, moonRay, 1024, castShadows: true);
            }
            else
            {
                DisableCelestialLight(registry, _pbrSkyMoonEntity);
            }

            // Celestial sun/moon replace authored directionals — BakeToECS restores them each
            // frame, so mute after bake or the scene Directional Light stacks with the sky sun.
            MuteSceneDirectionals(registry);
        }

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

        private int EnsureCelestialDirectional(
            ECSRegistry registry, int entity,
            Vector3 color, float intensity, Vector3 direction, int shadowRes, bool castShadows)
        {
            if (intensity <= 1e-5f)
            {
                DisableCelestialLight(registry, entity);
                return entity;
            }

            if (!IsOurCelestial(registry, entity))
            {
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
            light.CastShadows = castShadows && intensity > 0.05f;
            light.ShadowResolution = shadowRes;
            light.EnableVolumetric = false;
            light.HasSpecular = true;
            light.Range = 0f;
            light.SourceRadius = CelestialLightSentinel;
            if (!light.CastShadows)
                light.ShadowMapIdx = -1;
            return entity;
        }

        private void MaybeRebakePbrSkyIbl()
        {
            if (!GameRenderer.UsesPbrSky || _atmosphereLuts == null) return;
            if (Environment.TickCount64 < _pbrSkyBakeBackoffUntilMs)
                return;

            long nowMs = Environment.TickCount64;
            bool playing = MathF.Abs(PbrSkySettings.PlayRate) > 1e-6f;
            float hourThresh = playing ? PbrSkyIblHoursWhilePlaying : 0.15f;

            // Missing clear-sky cube always forces a bake (static LastIblBakeHours can lie).
            bool missingEnv = _pbrSkyEnvTex == null || IsDisposedTexture(_pbrSkyEnvTex);
            if (!PbrSkySettings.ForceIblRebake && !missingEnv)
            {
                if (!PbrSkySettings.ShouldRebakeIbl(hourThresh))
                    return;
                if (playing && _pbrSkyLastIblBakeMs != 0
                    && (nowMs - _pbrSkyLastIblBakeMs) < (long)(PbrSkyIblMinRealSeconds * 1000f))
                    return;
            }

            try
            {
                if (_pbrSkyIblTask != null)
                {
                    _pbrSkyIblTask.EnvMapHal = null;
                    _pbrSkyIblTask.Dispose();
                    _pbrSkyIblTask = null;
                }

                var envHal = _atmosphereLuts.BakeEnvCubemap(PbrSkySettings.Current);
                _pbrSkyEnvTex = envHal;
                GameRenderer.EnvironmentMap = TexCube.FromHal(envHal);
                GameRenderer.IrradianceMap = null;

                // Do NOT run BakeFilteredMapsFromEnv (512³ Karis) on the clear-sky path —
                // each attempt alloc'd descriptor sets via AllocateContiguous (no reclaim) and
                // exhausted the global sampler/CBV heaps under rebake storms. Env mip0 (+ mips)
                // is enough for sky fill + specular; SH owns diffuse.
                _pbrSkyPrefTex = null;
                if (_pbrSkyIblTask != null)
                {
                    _pbrSkyIblTask.EnvMapHal = null;
                    _pbrSkyIblTask.Dispose();
                    _pbrSkyIblTask = null;
                }

                BindPbrSkyIblToRenderer();
                PbrSkySettings.MarkIblBaked();
                _pbrSkyLastIblBakeMs = nowMs;
                _pbrSkyBakeBackoffUntilMs = 0;
                Console.WriteLine(
                    $"[PbrSky/DX12] IBL bound env={_pbrSkyEnvTex?.Width}x{_pbrSkyEnvTex?.MipLevels}mips (no 512 pref bake)");
            }
            catch (Exception ex)
            {
                // Stop ForceIblRebake storms — each failed attempt burned descriptor heap slots.
                PbrSkySettings.ForceIblRebake = false;
                long backoffMs = ex is InvalidOperationException && ex.Message.Contains("exhausted", StringComparison.OrdinalIgnoreCase)
                    ? 30000
                    : 5000;
                _pbrSkyBakeBackoffUntilMs = Environment.TickCount64 + backoffMs;
                Console.WriteLine($"[PbrSky/DX12] IBL rebake failed: {ex.GetType().Name}: {ex.Message}");
            }
        }

        private void BindPbrSkyIblToRenderer()
        {
            if (_pbrSkyEnvTex != null && !IsDisposedTexture(_pbrSkyEnvTex))
            {
                GameRenderer.EnvironmentMap = TexCube.FromHal(_pbrSkyEnvTex);
            }
            else if (GameRenderer.UsesPbrSky)
            {
                // Drop studio HDR so skybox/lighting cannot keep sampling it while LUTs bake.
                var envHal = GameRenderer.EnvironmentMap?.HalTexture;
                if (envHal != null && !IsDisposedTexture(envHal) && envHal.Width > 256)
                    GameRenderer.EnvironmentMap = null;
            }

            if (GameRenderer.UsesPbrSky)
            {
                GameRenderer.IrradianceMap = null; // SH owns diffuse
                // Pref when ready; else clear-sky env (mip0 is Bruneton) so lighting/sky aren't stubs.
                if (_pbrSkyPrefTex != null && !IsDisposedTexture(_pbrSkyPrefTex))
                    GameRenderer.PrefilterMap = TexCube.FromHal(_pbrSkyPrefTex);
                else if (_pbrSkyEnvTex != null && !IsDisposedTexture(_pbrSkyEnvTex))
                    GameRenderer.PrefilterMap = TexCube.FromHal(_pbrSkyEnvTex);
                else
                {
                    var prefHal = GameRenderer.PrefilterMap?.HalTexture;
                    if (prefHal != null && !IsDisposedTexture(prefHal) && prefHal.Width > 256)
                        GameRenderer.PrefilterMap = null;
                }
            }
            else if (_pbrSkyPrefTex != null && !IsDisposedTexture(_pbrSkyPrefTex))
            {
                GameRenderer.PrefilterMap = TexCube.FromHal(_pbrSkyPrefTex);
            }
            GameRenderer.Atmosphere = _atmosphereLuts;
        }

        /// <summary>
        /// Clear-sky probe for lighting + background: specular pref, else env cubemap.
        /// </summary>
        private Texture? GetPbrSkyLightingProbe()
        {
            if (_pbrSkyPrefTex != null && !IsDisposedTexture(_pbrSkyPrefTex) && _pbrSkyPrefTex.Width >= 32)
                return _pbrSkyPrefTex;
            if (_pbrSkyEnvTex != null && !IsDisposedTexture(_pbrSkyEnvTex) && _pbrSkyEnvTex.Width >= 32)
                return _pbrSkyEnvTex;
            return null;
        }

        /// <summary>
        /// Drop HDR studio irr/pref while PBR sky is active. Prefer clear-sky pref/env —
        /// never replace those with 1×1 stubs (that caused the black silhouette + solid bg).
        /// </summary>
        private void StripHdrIblUnderPbrSky()
        {
            if (!GameRenderer.UsesPbrSky) return;

            Texture? probe = GetPbrSkyLightingProbe();
            if (probe != null)
            {
                if (!ReferenceEquals(_prefilter, probe))
                {
                    if (_ownsIblTextures && _prefilter != null && !IsDisposedTexture(_prefilter)
                        && !ReferenceEquals(_prefilter, _pbrSkyEnvTex)
                        && !ReferenceEquals(_prefilter, _pbrSkyPrefTex))
                        _prefilter.Dispose();
                    _prefilter = probe;
                    DisposePrefMipViews();
                    _ownsIblTextures = false;
                    _loggedIblBindless = false;
                }
            }
            else
            {
                // Always strip studio HDR / any leftover large probe when clear-sky isn't ready.
                if (_prefilter != null && !IsDisposedTexture(_prefilter)
                    && (_prefilter.Width > 256
                        || (!ReferenceEquals(_prefilter, _pbrSkyEnvTex) && !ReferenceEquals(_prefilter, _pbrSkyPrefTex))))
                {
                    if (_ownsIblTextures)
                        _prefilter.Dispose();
                    _prefilter = null;
                    DisposePrefMipViews();
                }
            }

            if (_envCube != null && !IsDisposedTexture(_envCube) && _envCube.Width > 256
                && !ReferenceEquals(_envCube, _pbrSkyEnvTex))
            {
                _envCube = null;
                _skyboxBoundCubeId = 0;
            }

            // SH owns diffuse — tiny irradiance binder is fine.
            if (_irradiance != null && !IsDisposedTexture(_irradiance) && _irradiance.Width >= 32)
            {
                if (_ownsIblTextures
                    && !ReferenceEquals(_irradiance, _pbrSkyEnvTex)
                    && !ReferenceEquals(_irradiance, _pbrSkyPrefTex))
                    _irradiance.Dispose();
                _irradiance = null;
            }

            if (_prefilter == null || _irradiance == null || _brdfLut == null)
                EnsureMinimalIblBinders();
        }

        private GPUBuffer GetSkyShBufferForLighting()
        {
            EnsureDummySkyShBuffer();
            // Only bind live clear-sky SH while PBR sky is active; otherwise useSkySh stays 0
            // and deferred samples the HDR irradiance cubemap.
            if (GameRenderer.UsesPbrSky)
            {
                var atm = GameRenderer.Atmosphere;
                if (atm?.SkyShBuffer != null && atm.SkyShReady)
                    return atm.SkyShBuffer;
            }
            return _dummySkyShBuffer!;
        }

        private void DisposePbrSky()
        {
            _pbrSkySunEntity = -1;
            _pbrSkyMoonEntity = -1;
            _pbrSkyShPending = false;
            if (GameRenderer.Atmosphere == _atmosphereLuts)
                GameRenderer.Atmosphere = null;
            if (_pbrSkyIblTask != null)
            {
                _pbrSkyIblTask.EnvMapHal = null;
                _pbrSkyIblTask.Dispose();
                _pbrSkyIblTask = null;
            }
            _atmosphereLuts?.Dispose();
            _atmosphereLuts = null;
            _pbrSkyEnvTex = null;
            _pbrSkyPrefTex = null;
            _dummySkyShBuffer?.Dispose();
            _dummySkyShBuffer = null;
        }
    }
}
