using System;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.World;

namespace Virtual3D.Audio
{
    /// <summary>
    /// Loops <c>assets/sounds/rain.mp3</c> as a 2D bed while rain is enabled.
    /// Ducks to 50% when the camera is under geo the rain does not reach.
    /// </summary>
    public static class RainWeatherAudio
    {
        public const string ClipPath = "assets/sounds/rain.mp3";

        private static GameMusic? _music;
        private static bool _started;
        private static bool _fadingOut;
        private static float _fadeOutLeft;
        private static bool _loggedMissing;
        private static long _lastTickMs;
        private static float _shelter;
        private static bool _cachedSheltered;
        private static long _lastShelterMs;

        public static void Tick(float dt)
        {
            if (!GameAudio.IsInitialized)
                return;

            long now = Environment.TickCount64;
            if (now - _lastTickMs < 2)
                return;
            _lastTickMs = now;

            if (GameManager.CineExportInProgress)
            {
                Stop();
                return;
            }

            dt = Math.Max(dt, 1f / 120f);
            bool want = RainWeatherSettings.LiveIntensity > 0.02f;
            if (want)
            {
                _fadingOut = false;
                EnsurePlaying();
                if (_music != null)
                {
                    _music.SetVolume(CurrentVolume(dt));
                    _music.Update(dt);
                }
                return;
            }

            _shelter = 0f;
            if (_music == null || (!_started && !_fadingOut && !_music.IsPlaying))
                return;

            if (!_fadingOut)
            {
                _fadingOut = true;
                _fadeOutLeft = 0.45f;
                _music.FadeTo(0f, 0.45f);
            }

            _music.Update(dt);
            _fadeOutLeft -= dt;
            if (_fadeOutLeft <= 0f || !_music.IsPlaying)
                Stop();
        }

        public static void Stop()
        {
            _fadingOut = false;
            _fadeOutLeft = 0f;
            _started = false;
            _shelter = 0f;
            if (_music == null)
                return;
            try { _music.StopImmediate(); }
            catch (Exception ex)
            {
                Console.WriteLine($"[RainWeather] Stop failed: {ex.Message}");
            }
        }

        private static float CurrentVolume(float dt)
        {
            float open = Math.Clamp(RainWeatherSettings.LiveIntensity, 0.08f, 1f);
            float target = QueryCameraSheltered() ? 1f : 0f;
            float rate = 7f;
            _shelter += (target - _shelter) * (1f - MathF.Exp(-rate * dt));
            _shelter = Math.Clamp(_shelter, 0f, 1f);
            return open * (1f - 0.5f * _shelter);
        }

        /// <summary>
        /// Path + volume for offline cine export mixing. False when rain is off or the loop is missing.
        /// </summary>
        public static bool TryGetExportLoop(out string path, out float volume)
        {
            path = "";
            volume = 0f;
            if (RainWeatherSettings.LiveIntensity <= 0.02f)
                return false;
            if (!ResourceManager.VFileExists(ClipPath))
                return false;

            try
            {
                string resolved = ResourceManager.GetPath(ClipPath);
                path = !string.IsNullOrWhiteSpace(resolved) ? resolved : ClipPath;
            }
            catch
            {
                path = ClipPath;
            }

            volume = Math.Clamp(RainWeatherSettings.LiveIntensity, 0.08f, 1f);
            return true;
        }

        /// <summary>Indoor roof test at an explicit listener position (cine export, no cache).</summary>
        public static bool IsShelteredAt(Vector3 listenerPos, GameGraph? graph = null)
        {
            return QueryCameraShelteredAt(listenerPos, useCache: false, graph);
        }

        private static bool QueryCameraSheltered()
        {
            Vector3 cam = GameAudio.ListenerWorldPosition;
            if (cam.LengthSquared < 1e-8f)
            {
                var owner = CurrentScene.ActiveCamera?.Owner;
                cam = owner?.WorldPosition ?? Vector3.Zero;
            }

            return QueryCameraShelteredAt(cam, useCache: true, CurrentScene.Graph);
        }

        private static bool QueryCameraShelteredAt(Vector3 cam, bool useCache, GameGraph? graph)
        {
            if (!RainWeatherSettings.IndoorOcclusion)
                return false;

            if (useCache)
            {
                long now = Environment.TickCount64;
                if (now - _lastShelterMs < 100)
                    return _cachedSheltered;
                _lastShelterMs = now;
            }

            graph ??= CurrentScene.Graph;
            if (graph == null)
            {
                if (useCache)
                    _cachedSheltered = false;
                return false;
            }

            int hits = 0;
            ReadOnlySpan<Vector2> offs =
            [
                Vector2.Zero,
                new Vector2(2.2f, 0f),
                new Vector2(-2.2f, 0f),
                new Vector2(0f, 2.2f),
                new Vector2(0f, -2.2f)
            ];
            var query = RayCastQuery.EditorOverlayProbe;
            for (int i = 0; i < offs.Length; i++)
            {
                Vector3 start = cam + new Vector3(offs[i].X, 0.35f, offs[i].Y);
                Vector3 end = start + Vector3.UnitY * 48f;
                RayCastHit hit = graph.RayCast(start, end, onlyGizmos: false, ignoreNodes: null, ignoreSubtrees: true, query);
                if (hit.Hit && hit.Distance > 0.55f)
                    hits++;
            }

            _cachedSheltered = hits >= 3;
            return _cachedSheltered;
        }

        private static void EnsurePlaying()
        {
            if (_started && _music != null)
                return;

            if (!ResourceManager.VFileExists(ClipPath))
            {
                if (!_loggedMissing)
                {
                    _loggedMissing = true;
                    Console.WriteLine($"[RainWeather] Rain loop not found: {ClipPath}");
                }
                return;
            }

            _loggedMissing = false;
            _music ??= new GameMusic
            {
                IsLooping = true,
                AffectedByTimeTracks = false
            };
            _music.IsLooping = true;
            _music.AffectedByTimeTracks = false;

            try
            {
                _music.Play(ClipPath, CurrentVolume(1f / 60f));
                _started = true;
            }
            catch (Exception ex)
            {
                _started = false;
                Console.WriteLine($"[RainWeather] Failed to play {ClipPath}: {ex.Message}");
            }
        }
    }
}
