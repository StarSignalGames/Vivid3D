using System;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw.Particles;
using Virtual3D.World;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Owns the camera-following rain + splash GPU emitters driven by <see cref="RainWeatherSettings"/>.
    /// Close / mid / far world boxes so the field has density at the lens and depth toward the horizon.
    /// </summary>
    public sealed class RainWeatherSystem
    {
        private QuadParticleEmitter? _rainNear;
        private QuadParticleEmitter? _rain;
        private QuadParticleEmitter? _rainFar;
        private QuadParticleEmitter? _splash;
        private ParticleSystemManager? _bound;
        private bool _registered;
        private bool _rainPrewarmed;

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
                return;
            }

            EnsureCreated();
            gpu.UpdateBox(cameraPos, cameraForward);

            float i = RainWeatherSettings.LiveIntensity;
            Vector3 wind = RainWeatherSettings.Wind;
            float fall = -(6.6f + i * 3.2f);
            Tex2D atlas = RainStreakAtlas.Get();

            ConfigureRain(
                _rainNear!,
                cameraPos + new Vector3(0f, 1.6f, 0f),
                new Vector3(7f, 8f, 7f),
                size: 0.034f,
                alpha: 0.50f + i * 0.10f,
                layer: 1,
                spawnRate: 50_000f,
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
                spawnRate: 95_000f,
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
                spawnRate: 75_000f,
                atlas,
                wind,
                fall);

            if (!_rainPrewarmed)
            {
                _rainNear!.Accumulator += 3072f;
                _rain!.Accumulator += 4096f;
                _rainFar!.Accumulator += 3072f;
                _rainPrewarmed = true;
            }

            Vector3 splashCenter = new Vector3(cameraPos.X, cameraPos.Y + 5f, cameraPos.Z);
            Vector3 splashHalf = new Vector3(22f, 18f, 22f);
            bool wantSplash = RainWeatherSettings.Splashes && i > 0.08f;
            if (_splash != null)
            {
                _splash.IsActive = wantSplash;
                _splash.SpawnMode = ParticleSpawnMode3D.Constant;
                _splash.SpawnRate = wantSplash ? (40f + i * 220f) : 0f;
                _splash.MaxParticles = 4096;
                _splash.Lifetime = 0.38f;
                _splash.Size = 0.045f;
                _splash.EndSize = 0.09f;
                _splash.StartColor = new Vector4(0.75f, 0.82f, 0.90f, 0.45f);
                _splash.EndColor = new Vector4(0.55f, 0.65f, 0.78f, 0f);
                _splash.GravityEnabled = true;
                _splash.GravityScale = 1.1f;
                _splash.InitialVelocityMin = new Vector3(-1.2f, 0.8f, -1.2f);
                _splash.InitialVelocityMax = new Vector3(1.2f, 2.6f, 1.2f);
                _splash.OrientationMode = ParticleBillboardOrientation.FaceCamera;
                _splash.SpawnInBox = true;
                _splash.ExtraTypeFlags = ParticleTypeFlags.WeatherSplash;
                var splashBox = Matrix4.CreateTranslation(new Vector3(splashCenter.X, splashCenter.Y - splashHalf.Y * 0.65f, splashCenter.Z))
                    * Matrix4.CreateScale(splashHalf.X * 0.92f, 0.35f, splashHalf.Z * 0.92f);
                _splash.WorldTransform = splashBox;
                _splash.Position = new Vector3(splashCenter.X, splashCenter.Y - splashHalf.Y * 0.65f, splashCenter.Z);
                _splash.FreezeRenderPose();
            }

            if (!_registered || _bound.RegisteredEmitterCount == 0)
            {
                if (_rainNear != null) particles.RegisterEmitter(_rainNear);
                if (_rain != null) particles.RegisterEmitter(_rain);
                if (_rainFar != null) particles.RegisterEmitter(_rainFar);
                if (_splash != null) particles.RegisterEmitter(_splash);
                _registered = true;
            }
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
            e.MaxParticles = 180000;
            e.Lifetime = 10f;
            e.Size = size;
            e.EndSize = size * 0.9f;
            e.StartColor = new Vector4(0.74f, 0.82f, 0.92f, alpha);
            e.EndColor = new Vector4(0.74f, 0.82f, 0.92f, alpha);
            e.GravityEnabled = false;
            e.GravityScale = 0f;
            e.InitialVelocityMin = new Vector3(wind.X - 0.35f, fall - 0.8f, wind.Z - 0.35f);
            e.InitialVelocityMax = new Vector3(wind.X + 0.35f, fall + 0.4f, wind.Z + 0.35f);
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
        }

        public static void SyncPostProcesses()
        {
            var list = GameRenderer.PostProcesses;
            if (list == null)
                return;
            bool rain = RainWeatherSettings.LiveIntensity > 0.02f || RainWeatherSettings.Wetness > 0.02f;
            foreach (var pp in list)
            {
                if (pp is RainPuddlePostProcess puddle)
                    puddle.Enabled = rain && RainWeatherSettings.PuddleAmount > 0.02f;
                else if (pp is RainLensPostProcess lens)
                    lens.Enabled = RainWeatherSettings.LensFlecks && RainWeatherSettings.LiveIntensity > 0.02f;
                else if (pp is RainVolumePostProcess volume)
                    volume.Enabled = RainWeatherSettings.LiveIntensity > 0.02f;
            }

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
