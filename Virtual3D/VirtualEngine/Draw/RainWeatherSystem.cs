using System;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw.Particles;
using Virtual3D.World;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Owns the camera-following rain + splash GPU emitters driven by <see cref="RainWeatherSettings"/>.
    /// </summary>
    public sealed class RainWeatherSystem
    {
        private QuadParticleEmitter? _rain;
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
            Vector3 half = gpu.BoxHalfExtents;
            Vector3 center = gpu.BoxCenter;
            var box = Matrix4.CreateTranslation(center) * Matrix4.CreateScale(half.X, half.Y, half.Z);

            float i = RainWeatherSettings.LiveIntensity;
            Vector3 wind = RainWeatherSettings.Wind;

            if (_rain != null)
            {
                _rain.IsActive = true;
                _rain.SpawnMode = ParticleSpawnMode3D.Constant;
                _rain.SpawnRate = (900f + i * 2800f) * Math.Clamp(half.Y / 16f, 0.85f, 3.5f);
                _rain.MaxParticles = 65536;
                _rain.Lifetime = 10f;
                _rain.Size = 0.042f;
                _rain.EndSize = 0.036f;
                _rain.StartColor = new Vector4(0.78f, 0.84f, 0.92f, 0.40f + i * 0.12f);
                _rain.EndColor = new Vector4(0.78f, 0.84f, 0.92f, 0.40f + i * 0.12f);
                // Already at terminal velocity (NASA / Gunn–Kinzer: ~2 m/s drizzle, ~6.5 m/s
                // typical 2 mm drops, ~9–10 m/s max). Extra gravity would keep speeding them up.
                _rain.GravityEnabled = false;
                _rain.GravityScale = 0f;
                float fall = -(5.4f + i * 3.6f); // 5.4–9.0 m/s from light rain to storm
                _rain.InitialVelocityMin = new Vector3(wind.X - 0.35f, fall - 0.8f, wind.Z - 0.35f);
                _rain.InitialVelocityMax = new Vector3(wind.X + 0.35f, fall + 0.4f, wind.Z + 0.35f);
                _rain.OrientationMode = ParticleBillboardOrientation.FaceCameraDirection;
                _rain.SpawnInBox = true;
                _rain.ExtraTypeFlags = ParticleTypeFlags.WeatherRain | ParticleTypeFlags.VelocityStretch;
                if (GameManager.BlankWhite != null)
                    _rain.Texture = GameManager.BlankWhite;
                _rain.WorldTransform = box;
                _rain.Position = center;
                _rain.FreezeRenderPose();
                if (!_rainPrewarmed)
                {
                    // Fill the column as if rain had already been falling (scene load / play).
                    float fallSpeed = Math.Max(4f, 5.4f + i * 3.6f);
                    float fillSec = Math.Clamp(2f * half.Y / fallSpeed, 3.5f, 5.5f);
                    _rain.Accumulator += _rain.SpawnRate * fillSec;
                    _rainPrewarmed = true;
                }
                else
                {
                    // Immortal drops recycle in simulate. Keeping SpawnRate on filled the
                    // 262k pool in ~20s, overflowed alive-index buffers, and looked like
                    // the height map "broke" (rain only visible looking up, puddles junk).
                    _rain.SpawnRate = 0f;
                }
            }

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
                // Flatten splash box onto the ground slab of the rain volume.
                var splashBox = Matrix4.CreateTranslation(new Vector3(center.X, center.Y - half.Y * 0.65f, center.Z))
                    * Matrix4.CreateScale(half.X * 0.92f, 0.35f, half.Z * 0.92f);
                _splash.WorldTransform = splashBox;
                _splash.Position = new Vector3(center.X, center.Y - half.Y * 0.65f, center.Z);
                _splash.FreezeRenderPose();
            }

            if (!_registered || _bound.RegisteredEmitterCount == 0)
            {
                if (_rain != null) particles.RegisterEmitter(_rain);
                if (_splash != null) particles.RegisterEmitter(_splash);
                _registered = true;
            }
        }

        public void Unregister()
        {
            if (_bound != null)
            {
                if (_rain != null) _bound.UnregisterEmitter(_rain);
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
            }

            // Sample Cinematic SSR's output: puddles must run after it in the ping-pong chain.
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
        }

        private void EnsureCreated()
        {
            _rain ??= new QuadParticleEmitter();
            _splash ??= new QuadParticleEmitter();
        }
    }
}
