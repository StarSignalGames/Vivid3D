using System;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw.Particles;
using Virtual3D.World;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Owns the camera-following rain GPU emitters driven by <see cref="RainWeatherSettings"/>.
    /// Close / mid / far world boxes so the field has density at the lens and depth toward the horizon.
    /// Ground impacts: 100%/30% wet film in the puddle pass, plus short ballistic drop bursts.
    /// </summary>
    public sealed class RainWeatherSystem
    {
        /// <summary>Matches particle_simulate.comp rain soft-cap — do not spawn past this budget.</summary>
        public const int RainVisualBudget = 42000;

        private QuadParticleEmitter? _rainNear;
        private QuadParticleEmitter? _rain;
        private QuadParticleEmitter? _rainFar;
        private QuadParticleEmitter? _splash;
        private ParticleSystemManager? _bound;
        private bool _registered;
        private bool _rainPrewarmed;
        private static bool _postProcessOrderDirty = true;

        public static void InvalidatePostProcessOrder() => _postProcessOrderDirty = true;

        public void SyncEmitters(ParticleSystemManager particles, RainWeatherGpu gpu, Vector3 cameraPos, Vector3 cameraForward)
        {
            if (particles == null)
                return;

            if (!ReferenceEquals(_bound, particles))
            {
                Unregister();
                _bound = particles;
            }

            bool want = RainWeatherSettings.LiveIntensity > 0.01f;
            if (!want)
            {
                Unregister();
                // Rain quads use Lifetime=10s — unregister alone leaves streaks/splashes flying.
                particles.RetireParticlesWithTypeFlags(
                    ParticleTypeFlags.WeatherRain | ParticleTypeFlags.WeatherSplash);
                return;
            }

            EnsureCreated();
            // Caller already ran UpdateBox this frame — avoid a second origin snap.

            float i = RainWeatherSettings.LiveIntensity;
            Vector3 wind = RainWeatherSettings.Wind;
            float fall = -RainWeatherSettings.LiveFallSpeed;
            Tex2D atlas = RainStreakAtlas.Get();
            atlas.EnsureGpuUpload();

            // GPU soft-caps at RainVisualBudget. Old rates (50k+95k+75k/s) only burned spawn
            // slots that were rejected — same on-screen density, far less CPU/GPU spawn work.
            float fill = 1f;
            if (particles.TryGetCounters(out var counters))
            {
                float alive = counters.PrevAliveQuadCount;
                fill = Math.Clamp(1.15f - alive / RainVisualBudget, 0.08f, 1f);
            }
            float density = Math.Clamp(RainWeatherSettings.StreakDensity, 0.05f, 2.5f);
            float rateScale = i * fill * density;

            ConfigureRain(
                _rainNear!,
                cameraPos + new Vector3(0f, 1.6f, 0f),
                new Vector3(7f, 8f, 7f),
                size: 0.034f,
                alpha: 0.50f + i * 0.10f,
                layer: 1,
                spawnRate: 6_000f * rateScale,
                atlas,
                wind,
                fall);

            ConfigureRain(
                _rain!,
                cameraPos + new Vector3(0f, 5f, 0f),
                new Vector3(22f, 18f, 22f),
                size: 0.018f,
                alpha: 0.36f + i * 0.08f,
                layer: 0,
                spawnRate: 10_000f * rateScale,
                atlas,
                wind,
                fall);

            ConfigureRain(
                _rainFar!,
                cameraPos + new Vector3(0f, 8f, 0f),
                new Vector3(42f, 26f, 42f),
                size: 0.012f,
                alpha: 0.24f + i * 0.06f,
                layer: 2,
                spawnRate: 8_000f * rateScale,
                atlas,
                wind,
                fall);

            if (!_rainPrewarmed)
            {
                _rainNear!.Accumulator += 3072f;
                _rain!.Accumulator += 4096f;
                _rainFar!.Accumulator += 3072f;
                if (_splash != null) _splash.Accumulator += 512f;
                _rainPrewarmed = true;
            }

            bool wantSplash = RainWeatherSettings.Splashes;
            if (_splash != null)
            {
                Tex2D dropAtlas = RainSplashDropAtlas.Get();
                dropAtlas.EnsureGpuUpload();
                Vector3 splashCenter = new Vector3(cameraPos.X, cameraPos.Y - 1.2f, cameraPos.Z);
                Vector3 splashHalf = new Vector3(12f, 0.55f, 12f);
                _splash.IsActive = wantSplash;
                _splash.SpawnMode = ParticleSpawnMode3D.Constant;
                _splash.SpawnRate = wantSplash
                    ? (900f + i * 1400f) * fill * Math.Clamp(RainWeatherSettings.SplashRate, 0f, 2.5f)
                    : 0f;
                _splash.MaxParticles = 6144;
                _splash.Lifetime = 0.16f;
                _splash.Size = 0.011f;
                _splash.EndSize = 0.005f;
                _splash.StartColor = new Vector4(0.62f, 0.70f, 0.78f, 0.55f);
                _splash.EndColor = new Vector4(0.58f, 0.66f, 0.74f, 0.55f);
                _splash.GravityEnabled = true;
                _splash.GravityScale = 1.55f;
                _splash.InitialVelocityMin = Vector3.Zero;
                _splash.InitialVelocityMax = Vector3.Zero;
                _splash.OrientationMode = ParticleBillboardOrientation.FaceCamera;
                _splash.SpawnInBox = true;
                _splash.ExtraTypeFlags = ParticleTypeFlags.WeatherSplash;
                _splash.Texture = dropAtlas;
                _splash.WorldTransform = Matrix4.CreateTranslation(splashCenter)
                    * Matrix4.CreateScale(splashHalf.X, splashHalf.Y, splashHalf.Z);
                _splash.Position = splashCenter;
                _splash.FreezeRenderPose();
            }

            if (!_registered)
            {
                if (_rainNear != null) particles.RegisterEmitter(_rainNear);
                if (_rain != null) particles.RegisterEmitter(_rain);
                if (_rainFar != null) particles.RegisterEmitter(_rainFar);
                _registered = true;
            }
            if (_splash != null && wantSplash) particles.RegisterEmitter(_splash);
            else if (_splash != null) particles.UnregisterEmitter(_splash);
        }

        private static void ConfigureRain(
            QuadParticleEmitter e,
            Vector3 center,
            Vector3 half,
            float size,
            float alpha,
            int layer,
            float spawnRate,
            Tex2D atlas,
            Vector3 wind,
            float fall)
        {
            e.IsActive = true;
            e.SpawnMode = ParticleSpawnMode3D.Constant;
            e.SpawnRate = spawnRate;
            e.MaxParticles = RainVisualBudget;
            e.Lifetime = 10f;
            e.Size = size;
            e.EndSize = size * 0.9f;
            e.StartColor = new Vector4(0.74f, 0.82f, 0.92f, alpha);
            e.EndColor = new Vector4(0.74f, 0.82f, 0.92f, alpha);
            e.GravityEnabled = false;
            e.GravityScale = 0f;
            e.InitialVelocityMin = new Vector3(wind.X - 1.05f, fall - 0.8f, wind.Z - 1.05f);
            e.InitialVelocityMax = new Vector3(wind.X + 1.05f, fall + 0.4f, wind.Z + 1.05f);
            e.OrientationMode = ParticleBillboardOrientation.FaceCamera;
            e.SpawnInBox = true;
            e.RainVolumeLayer = layer;
            e.ExtraTypeFlags = ParticleTypeFlags.WeatherRain | ParticleTypeFlags.VelocityStretch;
            e.Texture = atlas;
            e.WorldTransform = Matrix4.CreateTranslation(center) * Matrix4.CreateScale(half.X, half.Y, half.Z);
            e.Position = center;
            e.FreezeRenderPose();
        }

        public void Unregister()
        {
            if (_bound != null)
            {
                if (_rainNear != null) _bound.UnregisterEmitter(_rainNear);
                if (_rain != null) _bound.UnregisterEmitter(_rain);
                if (_rainFar != null) _bound.UnregisterEmitter(_rainFar);
                if (_splash != null) _bound.UnregisterEmitter(_splash);
            }
            _registered = false;
            _rainPrewarmed = false;
            _bound = null;
            _postProcessOrderDirty = true;
        }

        /// <param name="list">
        /// Explicit post stack (e.g. GameState.InstancePostProcesses). When null, uses
        /// <see cref="GameRenderer.PostProcesses"/> (<see cref="GameRenderer.Current"/>).
        /// Create Build / Test Project SetScene often runs while Current is null — without an
        /// explicit list, RainPuddle stayed Enabled=false until a later render happened to sync.
        /// </param>
        public static void SyncPostProcesses(System.Collections.Generic.List<PostProcess>? list = null)
        {
            list ??= GameRenderer.PostProcesses;
            if (list == null)
                return;

            // Disabled = completely skip rain FX (not a faded wetness residual).
            bool wantPuddles = RainWeatherSettings.WantsPuddles;
            bool wantVolume = RainWeatherSettings.WantsVolumeHaze;
            bool wantLens = RainWeatherSettings.WantsLensFlecks;

            foreach (var pp in list)
            {
                if (pp is RainPuddlePostProcess puddle)
                    puddle.Enabled = wantPuddles;
                else if (pp is RainLensPostProcess lens)
                    lens.Enabled = wantLens;
                else if (pp is RainVolumePostProcess volume)
                    volume.Enabled = wantVolume;
            }

            if (!RainWeatherSettings.Enabled || !_postProcessOrderDirty)
                return;

            int ssrIdx = list.FindIndex(p => p is CinematicSSR);
            int puddleIdx = list.FindIndex(p => p is RainPuddlePostProcess);
            if (ssrIdx >= 0 && puddleIdx >= 0 && puddleIdx < ssrIdx)
            {
                var puddlePp = list[puddleIdx];
                list.RemoveAt(puddleIdx);
                if (ssrIdx > puddleIdx)
                    ssrIdx--;
                list.Insert(Math.Min(ssrIdx + 1, list.Count), puddlePp);
            }

            int volIdx = list.FindIndex(p => p is RainVolumePostProcess);
            puddleIdx = list.FindIndex(p => p is RainPuddlePostProcess);
            int lensIdx = list.FindIndex(p => p is RainLensPostProcess);
            if (volIdx >= 0)
            {
                var vol = list[volIdx];
                list.RemoveAt(volIdx);
                int insert = list.Count;
                puddleIdx = list.FindIndex(p => p is RainPuddlePostProcess);
                lensIdx = list.FindIndex(p => p is RainLensPostProcess);
                if (lensIdx >= 0)
                    insert = lensIdx;
                else if (puddleIdx >= 0)
                    insert = puddleIdx + 1;
                list.Insert(Math.Min(insert, list.Count), vol);
            }

            _postProcessOrderDirty = false;
        }

        private void EnsureCreated()
        {
            _rainNear ??= new QuadParticleEmitter();
            _rain ??= new QuadParticleEmitter();
            _rainFar ??= new QuadParticleEmitter();
            _splash ??= new QuadParticleEmitter();
        }
    }
}
