using System;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.ECS;
using Virtual3D.Graphics.Vulkan;

namespace Virtual3D.Draw
{
    public unsafe partial class VulkanRasterManager
    {
        private VulkanCloudVolume? _cloudVolume;
        private VulkanCloudShafts? _cloudShafts;
        private Vector3 _cloudLastCamPos;
        private Vector3 _cloudLastCamForward;
        private bool _cloudLastCamPosValid;
        private bool _loggedCloudShadowOnce;
        private Virtual3D.Graphics.GPUBuffer?[] _cloudShadowParamsBuffers = new Virtual3D.Graphics.GPUBuffer?[2];

        [StructLayout(LayoutKind.Explicit, Size = 48)]
        private struct CloudShadowGpuParams
        {
            [FieldOffset(0)] public Vector3 Center;
            /// <summary>Froxel inject/integrate cookie strength (0 = off).</summary>
            [FieldOffset(12)] public float Strength;
            [FieldOffset(16)] public Vector3 HalfExtents; // XZ expanded to match shadow map; Y = volume half-height
            /// <summary>
            /// Deferred surface sun modulation. Keep 0 while validating CSM + froxel shafts;
            /// otherwise a dark cookie multiplies out geometric shadows with the sun.
            /// </summary>
            [FieldOffset(28)] public float DeferredStrength;
            [FieldOffset(32)] public Vector3 SunDir;
            [FieldOffset(44)] public float Pad1;
        }

        private void EnsureCloudVolume()
        {
            if (_cloudVolume != null) return;
            if (_rt?.Context == null) return;
            try
            {
                _cloudVolume = new VulkanCloudVolume(_rt.Context, _rt.Sampler);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Clouds] Init failed: {ex.Message}");
                _cloudVolume = null;
            }
        }

        private void EnsureCloudShafts()
        {
            if (_cloudShafts == null)
            {
                if (_rt?.Context == null) return;
                try
                {
                    _cloudShafts = new VulkanCloudShafts(_rt.Context);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[CloudShafts] Init failed: {ex.Message}");
                    _cloudShafts = null;
                    return;
                }
            }
            if (_shadowDescriptorSetLayout.Handle != 0)
                _cloudShafts.FinishPipelines(_shadowDescriptorSetLayout);
        }

        /// <summary>
        /// Migrate older cloud defaults (huge AABB / offset center / ultra-sparse coverage).
        /// </summary>
        private static void MaybeMigrateCloudVolumeSettings()
        {
            bool migrated = false;
            if (CloudSettings.HalfExtents.X > 3500f || CloudSettings.HalfExtents.Z > 3500f)
            {
                CloudSettings.HalfExtents = new Vector3(2000f, 600f, 2000f);
                CloudSettings.Center = new Vector3(0f, 850f, 0f);
                migrated = true;
            }
            // Previous milestone parked the volume at z=1500; center on world origin.
            if (MathF.Abs(CloudSettings.Center.Z - 1500f) < 1f
                && MathF.Abs(CloudSettings.Center.X) < 1f)
            {
                CloudSettings.Center = new Vector3(0f, 850f, 0f);
                migrated = true;
            }
            if (MathF.Abs(CloudSettings.Coverage - 0.42f) < 0.001f)
            {
                CloudSettings.Coverage = 0.58f;
                migrated = true;
            }
            if (CloudSettings.AnimSpeed < 1f)
            {
                CloudSettings.AnimSpeed = 400f;
                migrated = true;
            }
            if (CloudSettings.HalfExtents.Y < 450f)
            {
                CloudSettings.HalfExtents = new Vector3(
                    CloudSettings.HalfExtents.X,
                    600f,
                    CloudSettings.HalfExtents.Z);
                if (CloudSettings.Center.Y < 800f)
                    CloudSettings.Center = new Vector3(CloudSettings.Center.X, 850f, CloudSettings.Center.Z);
                migrated = true;
            }
            if (migrated)
            {
                CloudSettings.MarkBakeDirty();
                Console.WriteLine("[Clouds] Migrated settings: taller volume (Y half-extent 600), center Y=850.");
            }
        }

        private void DisposeClouds()
        {
            _cloudVolume?.Dispose();
            _cloudVolume = null;
            _cloudShafts?.Dispose();
            _cloudShafts = null;
            _cloudLastCamPosValid = false;
            for (int i = 0; i < _cloudShadowParamsBuffers.Length; i++)
            {
                _cloudShadowParamsBuffers[i]?.Dispose();
                _cloudShadowParamsBuffers[i] = null;
            }
        }

        private bool CloudsActive =>
            Renderer.UsesPbrSky
            && CloudSettings.Enabled
            && _atmosphereLuts != null
            && _atmosphereLuts.LutsReady
            && _cloudVolume != null
            && _cloudVolume.PipelinesReady;

        /// <summary>Froxel far plane for point/spot volumetrics (sun shafts are epipolar, not froxel).</summary>
        private static float EffectiveVolFar() => VulkanRTManager.VolFar;

        private void EnsureCloudShadowParamsBuffer(int frameIdx)
        {
            if ((uint)frameIdx > 1)
                return;
            ulong size = (ulong)sizeof(CloudShadowGpuParams);
            var existing = _cloudShadowParamsBuffers[frameIdx];
            if (existing != null && existing.SizeBytes >= size)
                return;
            existing?.Dispose();
            _cloudShadowParamsBuffers[frameIdx] = CreateBuffer(
                size,
                BufferUsageFlags.UniformBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        }

        /// <summary>
        /// Bind cloud shadow cookie into the deferred/volumetric shadow set (bindings 8–9).
        /// Call after RecordCloudPrepare so the projected map is current.
        /// </summary>
        private void UpdateCloudShadowDescriptors(int frameIdx)
        {
            if ((uint)frameIdx > 1)
                return;
            EnsureCloudShadowParamsBuffer(frameIdx);
            var paramsBuffer = _cloudShadowParamsBuffers[frameIdx];
            if (paramsBuffer == null)
                return;

            var cel = PbrSkySettings.Current;
            float day = Math.Clamp((cel.SunElevation + 0.05f) / 0.35f, 0f, 1f);
            day = Math.Max(day, Math.Clamp((cel.SunDir.Y + 0.05f) / 0.35f, 0f, 1f));

            bool cloudsOn = CloudSettings.EnableCloudShadows
                && CloudSettings.Enabled
                && Renderer.UsesPbrSky
                && day > 0.02f;
            bool mapReady = cloudsOn
                && _cloudVolume != null
                && _cloudVolume.CloudShadowReady;

            Vector3 mapHe = CloudSettings.HalfExtents;
            // Must match cloud_shadow_project.comp coverage expansion
            mapHe.X *= 1.85f;
            mapHe.Z *= 1.85f;

            float froxelStrength = 0f;
            float deferredStrength = 0f;
            if (cloudsOn)
            {
                // Full cookie range for epipolar shafts.
                froxelStrength = Math.Max(day, 0.4f);
                // Deferred must not share that floor: cookie * CSM kills sun (and visible shadows)
                // whenever the map is dense. Ground darken stays on the late-apply / deferred path.
                if (CloudSettings.EnableCloudShadowGroundApply)
                    deferredStrength = Math.Clamp(CloudSettings.ShadowStrength, 0f, 1f) * Math.Max(day, 0.4f);
            }

            var paramsCpu = new CloudShadowGpuParams
            {
                Center = CloudSettings.Center,
                Strength = froxelStrength,
                HalfExtents = mapHe,
                DeferredStrength = deferredStrength,
                SunDir = cel.SunDir.LengthSquared > 1e-8f ? Vector3.Normalize(cel.SunDir) : new Vector3(0, 1, 0)
            };
            paramsBuffer.Write(0, &paramsCpu, (ulong)sizeof(CloudShadowGpuParams));

            ImageView shadowView = mapReady ? _cloudVolume!.CloudShadowMapView : _rt.Dummy2DView;
            var img = new DescriptorImageInfo
            {
                Sampler = _rt.Sampler,
                ImageView = shadowView,
                ImageLayout = ImageLayout.ShaderReadOnlyOptimal
            };
            var buf = new DescriptorBufferInfo
            {
                Buffer = ((GPUBufferVK)paramsBuffer).Inner.Buffer,
                Offset = 0,
                Range = (ulong)sizeof(CloudShadowGpuParams)
            };

            // Per-frame UBO — only touch this slot so the in-flight other frame keeps stable params.
            if (_shadowDescriptorSets[frameIdx].Handle == 0)
                return;
            var writes = stackalloc WriteDescriptorSet[2];
            writes[0] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _shadowDescriptorSets[frameIdx],
                DstBinding = 8,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &img
            };
            writes[1] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _shadowDescriptorSets[frameIdx],
                DstBinding = 9,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.UniformBuffer,
                PBufferInfo = &buf
            };
            UpdateDeferredDescriptorSet(_shadowDescriptorSets[frameIdx], new ReadOnlySpan<WriteDescriptorSet>(writes, 2));
        }

        /// <summary>
        /// Bake density + project cloud shadow map. Call before deferred lighting.
        /// </summary>
        private void RecordCloudPrepare(CommandBuffer cmd)
        {
            if (!Renderer.UsesPbrSky || !CloudSettings.Enabled)
            {
                UpdateCloudShadowDescriptors(_frameIndex);
                return;
            }
            if (_atmosphereLuts == null || !_atmosphereLuts.LutsReady)
            {
                UpdateCloudShadowDescriptors(_frameIndex);
                return;
            }

            MaybeMigrateCloudVolumeSettings();
            EnsureAtmosphereLuts();
            EnsureCloudVolume();
            if (_cloudVolume == null || !_cloudVolume.PipelinesReady)
            {
                UpdateCloudShadowDescriptors(_frameIndex);
                return;
            }

            _cloudVolume.EnsureTargets(_rt.RenderWidth, _rt.RenderHeight);
            _cloudVolume.EnsureDensityBaked(cmd);
            // Cloud→ground cookie for froxel sun shafts (and optional late ground apply).
            if (CloudSettings.EnableCloudShadows)
                _cloudVolume.RecordShadowProject(cmd, PbrSkySettings.Current.SunDir);
            UpdateCloudShadowDescriptors(_frameIndex);

            if (CloudSettings.EnableCloudShadows
                && !_loggedCloudShadowOnce
                && _cloudVolume.CloudShadowReady)
            {
                _loggedCloudShadowOnce = true;
                Console.WriteLine(
                    $"[Clouds] Shadow cookie READY (vol shafts) strength={CloudSettings.ShadowStrength:F2} " +
                    $"center={CloudSettings.Center} he={CloudSettings.HalfExtents} " +
                    $"sun={PbrSkySettings.Current.SunDir}");
            }
            else if (CloudSettings.EnableCloudShadows
                     && !_loggedCloudShadowOnce
                     && !_cloudVolume.CloudShadowReady)
            {
                // Retry log next frames until ready; avoid spam after first success path above.
            }
        }

        private void GetCloudHdrTarget(out Image hdrImage, out ImageView hdrView)
        {
            // Must match tonemap / MainOutput: Hybrid only when the RT pass actually composed into it.
            bool useHybrid = _rt.LastOutputIsHybrid && _rt.HybridHdrImage.Handle != 0;
            if (useHybrid)
            {
                hdrImage = _rt.HybridHdrImage;
                hdrView = _rt.HybridHdrView;
            }
            else
            {
                hdrImage = _rt.RenderColorImage;
                hdrView = _rt.RenderColorView;
            }
        }

        /// <summary>
        /// Late HDR darken under clouds (density march). Complements deferred cookie modulation.
        /// </summary>
        private void RecordCloudShadowApply(
            CommandBuffer cmd,
            Matrix4 invView,
            Matrix4 invProj,
            float nearPlane,
            float farPlane)
        {
            if (!CloudSettings.EnableCloudShadows || !CloudSettings.EnableCloudShadowGroundApply)
                return;
            if (!CloudSettings.Enabled || !Renderer.UsesPbrSky)
                return;
            if (_cloudVolume == null || !_cloudVolume.PipelinesReady)
                return;
            if (CloudSettings.ShadowStrength < 1e-3f)
                return;

            GetCloudHdrTarget(out Image hdrImage, out ImageView hdrView);
            if (hdrImage.Handle == 0 || hdrView.Handle == 0)
                return;

            var cel = PbrSkySettings.Current;
            float day = Math.Clamp((cel.SunElevation + 0.05f) / 0.35f, 0f, 1f);
            day = Math.Max(day, Math.Clamp((cel.SunDir.Y + 0.05f) / 0.35f, 0f, 1f));
            if (day < 0.02f)
                return;

            _cloudVolume.EnsureTargets(_rt.RenderWidth, _rt.RenderHeight);
            _cloudVolume.EnsureDensityBaked(cmd);
            _cloudVolume.RecordShadowApply(
                cmd,
                hdrImage,
                hdrView,
                _rt.MainLinearDepthView,
                invView,
                invProj,
                invView.ExtractTranslation(),
                nearPlane,
                farPlane,
                cel.SunDir,
                day);
        }

        /// <summary>
        /// Bake density if needed, then half-res raymarch + temporal.
        /// Call after particles / before skybox.
        /// </summary>
        private void RecordCloudRaymarch(
            CommandBuffer cmd,
            Matrix4 view,
            Matrix4 vulkanProj,
            Matrix4 invView,
            float nearPlane,
            float farPlane)
        {
            if (!Renderer.UsesPbrSky || !CloudSettings.Enabled)
                return;
            if (_atmosphereLuts == null || !_atmosphereLuts.LutsReady)
                return;

            MaybeMigrateCloudVolumeSettings();
            EnsureAtmosphereLuts();
            EnsureCloudVolume();
            if (_cloudVolume == null || !_cloudVolume.PipelinesReady)
                return;

            _cloudVolume.EnsureTargets(_rt.RenderWidth, _rt.RenderHeight);
            _cloudVolume.EnsureDensityBaked(cmd);

            Vector3 camPos = invView.ExtractTranslation();
            Vector3 camForward = -view.Row2.Xyz;
            if (camForward.LengthSquared > 1e-8f)
                camForward = Vector3.Normalize(camForward);

            // Keep temporal history alive while orbiting — kills god-ray flicker from opacity dips.
            float historyWeight = 0.88f;
            bool forceReset = false;
            if (MathF.Abs(PbrSkySettings.PlayRate) > 1e-5f)
                historyWeight = 0.4f;
            if (_cloudLastCamPosValid)
            {
                float move = Vector3.Distance(camPos, _cloudLastCamPos);
                float turn = 1f - Math.Clamp(Vector3.Dot(camForward, _cloudLastCamForward), -1f, 1f);
                if (move > 20f || turn > 0.45f)
                    forceReset = true;
                else if (move > 4f)
                    historyWeight = Math.Min(historyWeight, 0.2f);
                else if (move > 1f)
                    historyWeight = Math.Min(historyWeight, 0.45f);
                else if (turn > 0.12f)
                    historyWeight = Math.Min(historyWeight, 0.55f);
                else if (turn > 0.04f)
                    historyWeight = Math.Min(historyWeight, 0.7f);
                else if (move < 0.08f && turn < 0.004f)
                    historyWeight = Math.Max(historyWeight, 0.92f);
            }

            _cloudLastCamPos = camPos;
            _cloudLastCamForward = camForward;
            _cloudLastCamPosValid = true;

            Matrix4 viewProj = view * vulkanProj;
            Matrix4 invProj = vulkanProj.Inverted();
            var cel = PbrSkySettings.Current;
            float sunIntensity = Math.Max(cel.SunLightIntensity / 3.5f, cel.SunElevation > -0.05f ? 0.85f : 0.08f);
            float moonIntensity = cel.MoonElevation > -0.05f
                ? Math.Max(cel.MoonLightIntensity * 3.5f, cel.NightFactor * 0.18f)
                : cel.NightFactor * 0.08f;

            ImageView transView = _atmosphereLuts.Transmittance?.ImageView ?? _rt.Dummy2DView;
            ImageView multiView = _atmosphereLuts.MultiScatter?.ImageView ?? _rt.Dummy2DView;

            _cloudVolume.RecordRaymarchAndTemporal(
                cmd,
                viewProj,
                invView,
                invProj,
                camPos,
                nearPlane,
                farPlane,
                _rt.MainLinearDepthView,
                transView,
                multiView,
                cel.SunDir,
                sunIntensity,
                cel.MoonDir,
                moonIntensity,
                cel.MoonLightColor.LengthSquared > 1e-8f ? cel.MoonLightColor : new Vector3(0.55f, 0.62f, 0.85f),
                cel.NightFactor,
                historyWeight,
                forceReset);
        }

        /// <summary>Composite clouds over HDR after skybox, before tonemap.</summary>
        private void RecordCloudComposite(CommandBuffer cmd)
        {
            if (!CloudsActive)
                return;

            GetCloudHdrTarget(out Image hdrImage, out ImageView hdrView);
            _cloudVolume!.RecordComposite(cmd, hdrImage, hdrView);
        }

        /// <summary>
        /// Volumetric cloud light shafts: a per-pixel forward raymarch through open air that
        /// samples the existing cloud shadow cookie (a real light-space transmittance map baked
        /// from the actual 3D cloud density volume) at each 3D sample point. Because the source
        /// signal is the same one that already shapes the visible clouds and ground shadow, the
        /// shafts align with what's on screen by construction — no separate screen-space mask,
        /// no temporal accumulation of a mask to ghost. Point/spot froxel volumetrics and CSM
        /// are entirely untouched by this pass.
        /// </summary>
        private void RecordEpipolarShafts(
            CommandBuffer cmd,
            ECSRegistry registry,
            Matrix4 view,
            Matrix4 vulkanProj,
            Matrix4 invView,
            Matrix4 invProj,
            float nearPlane,
            float farPlane)
        {
            if (!CloudsActive)
                return;
            if (!CloudSettings.EnableEpipolarShafts)
                return;
            if (CloudSettings.EpipolarShaftIntensity < 1e-3f)
                return;

            // Looking nearly straight up: shafts fill the screen with little readable
            // structure and dominate GPU time (full-res march). Skip until pitch drops.
            // invView maps camera -Z to world forward (same as GraphNode.Forward).
            Vector3 camForward = -invView.Row2.Xyz;
            if (camForward.LengthSquared > 1e-8f)
            {
                camForward.Normalize();
                if (camForward.Y > 0.82f)
                    return;
            }

            EnsureCloudShafts();
            if (_cloudShafts == null || !_cloudShafts.Ready)
                return;
            if (_shadowDescriptorSet.Handle == 0)
                return;

            var cel = PbrSkySettings.Current;
            float day = Math.Clamp((cel.SunElevation + 0.08f) / 0.35f, 0f, 1f);
            if (day < 0.05f)
                return;

            Vector3 camPos = invView.ExtractTranslation();
            Vector3 sunDir = cel.SunDir.LengthSquared > 1e-8f ? Vector3.Normalize(cel.SunDir) : new Vector3(0, 1, 0);
            Vector3 sunColor = Vector3.Clamp(cel.SunLightColor, Vector3.Zero, Vector3.One);
            if (sunColor.LengthSquared < 1e-4f)
                sunColor = new Vector3(1f, 0.95f, 0.85f);

            float cov = CloudSettings.Coverage;
            float covGate = Math.Clamp((cov - 0.18f) / 0.32f, 0f, 1f);
            float intensity = CloudSettings.EpipolarShaftIntensity * Math.Max(day, 0.35f) * covGate * 1.6f;

            // Cookie contrast: passed straight through to SampleCloudShadowCookieShaft (pow(T, k)).
            float cookieContrast = Math.Max(CloudSettings.ShaftCookieContrast, 1f);
            // Henyey-Greenstein forward-scattering anisotropy — higher ShaftContrast = tighter,
            // brighter beams when looking toward the sun (classic "hard" god rays).
            float phaseG = Math.Clamp(0.45f + CloudSettings.ShaftContrast * 0.12f, 0.3f, 0.92f);
            const float hazeSigma = 0.0008f;
            const float maxMarchDistance = 3500f;

            GetCloudHdrTarget(out _, out ImageView hdrView);
            _cloudShafts.Record(
                cmd,
                _shadowDescriptorSet,
                hdrView,
                _rt.MainLinearDepthView,
                invView,
                invProj,
                camPos,
                nearPlane,
                farPlane,
                sunDir,
                sunColor,
                intensity,
                cookieContrast,
                phaseG,
                hazeSigma,
                maxMarchDistance,
                _rt.RenderWidth,
                _rt.RenderHeight);
        }
    }
}
