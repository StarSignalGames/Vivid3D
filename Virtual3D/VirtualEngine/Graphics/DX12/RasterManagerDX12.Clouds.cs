using System;
using OpenTK.Mathematics;
using Virtual3D.Draw;

namespace Virtual3D.Graphics.DX12
{
    public unsafe partial class RasterManagerDX12
    {
        private CloudVolumeDX12? _cloudVolume;
        private CloudShaftsDX12? _cloudShafts;
        private Vector3 _cloudLastCamPos;
        private Vector3 _cloudLastCamForward;
        private bool _cloudLastCamPosValid;
        private bool _loggedCloudShadowOnceDx12;

        private void EnsureCloudVolume()
        {
            if (_cloudVolume != null) return;
            try
            {
                _cloudVolume = new CloudVolumeDX12(_api);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Clouds/DX12] Init failed: {ex.Message}");
                _cloudVolume = null;
            }
        }

        private void EnsureCloudShafts()
        {
            if (_cloudShafts != null) return;
            try
            {
                _cloudShafts = new CloudShaftsDX12(_api);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CloudShafts/DX12] Init failed: {ex.Message}");
                _cloudShafts = null;
            }
        }

        /// <summary>Migrate older cloud defaults (huge AABB / offset center / ultra-sparse coverage).</summary>
        private static void MaybeMigrateCloudVolumeSettings()
        {
            bool migrated = false;
            if (CloudSettings.HalfExtents.X > 3500f || CloudSettings.HalfExtents.Z > 3500f)
            {
                CloudSettings.HalfExtents = new Vector3(2000f, 600f, 2000f);
                CloudSettings.Center = new Vector3(0f, 850f, 0f);
                migrated = true;
            }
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
                Console.WriteLine("[Clouds/DX12] Migrated settings: taller volume (Y half-extent 600), center Y=850.");
            }
        }

        private void DisposeClouds()
        {
            _cloudVolume?.Dispose();
            _cloudVolume = null;
            _cloudShafts?.Dispose();
            _cloudShafts = null;
            _cloudLastCamPosValid = false;
        }

        private bool CloudsActive =>
            GameRenderer.UsesPbrSky
            && CloudSettings.Enabled
            && _atmosphereLuts != null
            && _atmosphereLuts.LutsReady
            && _cloudVolume != null
            && _cloudVolume.PipelinesReady;

        /// <summary>
        /// Bake density + project cloud shadow map. Call before deferred lighting.
        /// </summary>
        private void RecordCloudPrepare(CommandBuffer cmd)
        {
            if (!GameRenderer.UsesPbrSky || !CloudSettings.Enabled) return;
            if (_atmosphereLuts == null || !_atmosphereLuts.LutsReady) return;

            MaybeMigrateCloudVolumeSettings();
            EnsureCloudVolume();
            if (_cloudVolume == null || !_cloudVolume.PipelinesReady) return;

            var gb = _ctx.Deferred;
            _cloudVolume.EnsureTargets((int)gb.Width, (int)gb.Height);
            _cloudVolume.EnsureDensityBaked(cmd);
            if (CloudSettings.EnableCloudShadows)
                _cloudVolume.RecordShadowProject(cmd, PbrSkySettings.Current.SunDir);

            if (CloudSettings.EnableCloudShadows && !_loggedCloudShadowOnceDx12 && _cloudVolume.CloudShadowReady)
            {
                _loggedCloudShadowOnceDx12 = true;
                Console.WriteLine(
                    $"[Clouds/DX12] Shadow cookie READY (vol shafts) strength={CloudSettings.ShadowStrength:F2} " +
                    $"center={CloudSettings.Center} he={CloudSettings.HalfExtents} sun={PbrSkySettings.Current.SunDir}");
            }
        }

        /// <summary>
        /// Bake density if needed, then half-res raymarch + temporal.
        /// Call after deferred lighting, before skybox.
        /// </summary>
        private void RecordCloudRaymarch(CommandBuffer cmd, Matrix4 view, Matrix4 vulkanProj, Matrix4 invView, float nearPlane, float farPlane)
        {
            if (!GameRenderer.UsesPbrSky || !CloudSettings.Enabled) return;
            if (_atmosphereLuts == null || !_atmosphereLuts.LutsReady) return;

            MaybeMigrateCloudVolumeSettings();
            EnsureCloudVolume();
            if (_cloudVolume == null || !_cloudVolume.PipelinesReady) return;

            var gb = _ctx.Deferred;
            _cloudVolume.EnsureTargets((int)gb.Width, (int)gb.Height);
            _cloudVolume.EnsureDensityBaked(cmd);

            Vector3 camPos = invView.ExtractTranslation();
            Vector3 camForward = -view.Row2.Xyz;
            if (camForward.LengthSquared > 1e-8f)
                camForward = Vector3.Normalize(camForward);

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

            TextureView transView = _atmosphereLuts.Transmittance?.SampledView ?? gb.LinearDepthView;
            TextureView multiView = _atmosphereLuts.MultiScatter?.SampledView ?? gb.LinearDepthView;

            _cloudVolume.RecordRaymarchAndTemporal(
                cmd,
                viewProj,
                invView,
                invProj,
                camPos,
                nearPlane,
                farPlane,
                gb.LinearDepthView,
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
            if (!CloudsActive) return;
            var gb = _ctx.Deferred;
            _cloudVolume!.RecordComposite(cmd, gb.Color, gb.ColorView);
        }

        /// <summary>
        /// Volumetric cloud light shafts: a per-pixel forward raymarch through open air that
        /// samples the existing cloud shadow cookie (a real light-space transmittance map baked
        /// from the actual 3D cloud density volume) at each 3D sample point. Because the source
        /// signal is the same one that already shapes the visible clouds, the shafts align with
        /// what's on screen by construction - no separate screen-space mask, no temporal
        /// accumulation of a mask to ghost.
        /// </summary>
        private void RecordCloudShafts(CommandBuffer cmd, Matrix4 view, Matrix4 vulkanProj, Matrix4 invView, Matrix4 invProj, float nearPlane, float farPlane)
        {
            if (!CloudsActive) return;
            if (!CloudSettings.EnableEpipolarShafts) return;
            if (CloudSettings.EpipolarShaftIntensity < 1e-3f) return;

            EnsureCloudShafts();
            if (_cloudShafts == null || !_cloudShafts.Ready) return;

            var cel = PbrSkySettings.Current;
            float shaftDay = Math.Clamp((cel.SunElevation + 0.08f) / 0.35f, 0f, 1f);
            if (shaftDay < 0.05f) return;

            Vector3 camPos = invView.ExtractTranslation();
            Vector3 sunDir = cel.SunDir.LengthSquared > 1e-8f ? Vector3.Normalize(cel.SunDir) : new Vector3(0, 1, 0);
            Vector3 sunColor = Vector3.Clamp(cel.SunLightColor, Vector3.Zero, Vector3.One);
            if (sunColor.LengthSquared < 1e-4f)
                sunColor = new Vector3(1f, 0.95f, 0.85f);

            float cov = CloudSettings.Coverage;
            float covGate = Math.Clamp((cov - 0.18f) / 0.32f, 0f, 1f);
            float intensity = CloudSettings.EpipolarShaftIntensity * Math.Max(shaftDay, 0.35f) * covGate * 1.6f;

            float cookieContrast = Math.Max(CloudSettings.ShaftCookieContrast, 1f);
            float phaseG = Math.Clamp(0.45f + CloudSettings.ShaftContrast * 0.12f, 0.3f, 0.92f);
            const float hazeSigma = 0.0008f;
            const float maxMarchDistance = 3500f;

            // Cookie strength: matches VulkanRasterManager.UpdateCloudShadowDescriptors' froxelStrength
            // (full-range cookie for the sky shaft pass, independent of ground-apply strength).
            float cookieDay = Math.Clamp((cel.SunElevation + 0.05f) / 0.35f, 0f, 1f);
            cookieDay = Math.Max(cookieDay, Math.Clamp((cel.SunDir.Y + 0.05f) / 0.35f, 0f, 1f));
            bool cookieCloudsOn = CloudSettings.EnableCloudShadows && CloudSettings.Enabled && GameRenderer.UsesPbrSky && cookieDay > 0.02f;
            float cookieStrength = cookieCloudsOn ? Math.Max(cookieDay, 0.4f) : 0f;
            Vector3 mapHalfExtents = CloudSettings.HalfExtents;
            mapHalfExtents.X *= 1.85f;
            mapHalfExtents.Z *= 1.85f;
            bool cookieReady = cookieCloudsOn && _cloudVolume != null && _cloudVolume.CloudShadowReady;

            var gb = _ctx.Deferred;
            _cloudShafts.Record(
                cmd,
                gb.Color,
                gb.ColorView,
                gb.LinearDepthView,
                _cloudVolume?.CloudShadowMap,
                cookieReady,
                CloudSettings.Center,
                mapHalfExtents,
                cel.SunDir,
                cookieStrength,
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
                (int)gb.Width,
                (int)gb.Height);
        }
    }
}
