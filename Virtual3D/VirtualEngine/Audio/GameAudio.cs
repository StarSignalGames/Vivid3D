using System;
using OpenTK.Mathematics;
using Silk.NET.OpenAL;
using Silk.NET.OpenAL.Extensions.Creative;
using Silk.NET.Core.Contexts;
using Virtual3D.Core;
using Virtual3D.World;

namespace Virtual3D.Audio
{
    /// <summary>
    /// Central audio manager for the OpenAL-based audio system.
    /// Handles device initialization, context creation, and API access (including EFX).
    /// </summary>
    public static class GameAudio
    {
        private static AL? _al;
        private static ALContext? _alc;
        private static unsafe Device* _device;
        private static unsafe Context* _context;

        public static bool IsInitialized { get; private set; } = false;

        /// <summary>Managed thread id that called <see cref="InitAudio"/> (OpenAL context owner).</summary>
        public static int MainThreadId { get; private set; } = -1;

        public static bool IsMainThread =>
            MainThreadId < 0 || Environment.CurrentManagedThreadId == MainThreadId;

        /// <summary>
        /// Last listener world position pushed to OpenAL (camera or cinematic camera track).
        /// Used by <see cref="Channel"/> for distance-based 3D volume.
        /// </summary>
        public static Vector3 ListenerWorldPosition { get; private set; }

        /// <summary>
        /// SceneView registers the editor orbit camera here. During <see cref="RunMode.Playing"/>,
        /// using this (or a node named "Editor Camera") as the audio listener is a hard error.
        /// </summary>
        public static CameraComponent? ForbiddenEditorListenerCamera { get; set; }

        /// <summary>
        /// Gets the OpenAL API instance.
        /// </summary>
        public static AL AL => _al ?? throw new InvalidOperationException("GameAudio not initialized. Call InitAudio() first.");

        /// <summary>
        /// Gets the OpenAL Context API instance.
        /// </summary>
        public static ALContext ALC => _alc ?? throw new InvalidOperationException("GameAudio not initialized. Call InitAudio() first.");

        /// <summary>
        /// Gets the OpenAL EFX (Effects Extension) instance, if supported.
        /// </summary>
        public static EffectExtension? EFX { get; private set; }

        /// <summary>
        /// Initializes the OpenAL audio system, opening the default device and creating a playback context.
        /// </summary>
        public static unsafe void InitAudio()
        {
            if (IsInitialized) return;

            try
            {
                _alc = ALContext.GetApi();
                _al = AL.GetApi();

                // Open default device
                _device = _alc.OpenDevice("");
                if (_device == null)
                {
                    Console.WriteLine("[GameAudio] CRITICAL: Could not open default OpenAL device.");
                    return;
                }

                // Create context
                _context = _alc.CreateContext(_device, null);
                if (_context == null)
                {
                    Console.WriteLine("[GameAudio] CRITICAL: Could not create OpenAL context.");
                    return;
                }

                _alc.MakeContextCurrent(_context);
                MainThreadId = Environment.CurrentManagedThreadId;

                // Initialize EFX extension using the standard retrieval method
                if (_alc.IsExtensionPresent(_device, "ALC_EXT_EFX"))
                {
                    if (_al.TryGetExtension(out EffectExtension? efx))
                    {
                        EFX = efx;
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[GameAudio] OpenAL EFX (Effects Extension) supported and initialized.");
                    }
                }
                else
                {
                    Console.WriteLine("[GameAudio] WARNING: OpenAL EFX extension not supported by the current driver.");
                }

                CheckError("Init");
                IsInitialized = true;

                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[GameAudio] Bespoke OpenAL system initialized successfully.");

            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameAudio] Failed to initialize OpenAL: {ex.Message}");
            }
        }

        public static void CheckError(string label)
        {
            if (_al == null) return;
            var error = _al.GetError();
            if (error != AudioError.NoError)
            {
                Console.WriteLine($"[OpenAL Error] {label}: {error}");
            }
        }

        /// <summary>Re-bind the process OpenAL context to this thread before GenSource / buffer ops.</summary>
        public static unsafe void EnsureContextCurrent()
        {
            if (!IsInitialized || _alc == null || _context == null)
                return;
            _alc.MakeContextCurrent(_context);
        }

        /// <summary>
        /// Linear distance falloff for 3D sources: 1 at the listener, 0 at/ beyond
        /// <paramref name="maxDistance"/>. Matches authored MaxDistance keyframes.
        /// </summary>
        public static float DistanceGain(float distance, float maxDistance)
        {
            float max = Math.Max(0.1f, maxDistance);
            if (distance <= 0f) return 1f;
            if (distance >= max) return 0f;
            return 1f - (distance / max);
        }

        /// <summary>
        /// Sync the OpenAL listener to the active camera so spatial sources are heard relative to it.
        /// </summary>
        public static void UpdateListenerFromCamera(CameraComponent? camera)
        {
            if (!IsInitialized || _al == null || camera?.Owner == null)
                return;

      //      AssertListenerIsNotEditorCamera(camera);

            var owner = camera.Owner;
            Vector3 forward = owner.Forward;
            if (forward.LengthSquared < 1e-8f)
                forward = -Vector3.UnitZ;
            else
                forward.Normalize();

            Vector3 up = owner.WorldMatrix.Row1.Xyz;
            if (up.LengthSquared < 1e-8f)
                up = Vector3.UnitY;
            else
                up.Normalize();

            UpdateListener(owner.WorldPosition, forward, up);
        }

        /// <summary>
        /// Hard-fail in Play mode if anything tries to drive 3D audio from the SceneView editor camera.
        /// </summary>
        public static void AssertListenerIsNotEditorCamera(CameraComponent? camera)
        {
            if (!ProjectInfo.IsPlaySession || camera == null)
                return;

            bool isForbidden =
                ReferenceEquals(camera, ForbiddenEditorListenerCamera) ||
                string.Equals(camera.Owner?.Name, "Editor Camera", StringComparison.Ordinal);

            if (!isForbidden)
                return;

            string msg =
                $"[GameAudio] FATAL: editor camera used as 3D audio listener during Play " +
                $"(Owner='{camera.Owner?.Name ?? "?"}'). Use the cinematic/game camera.";
            Console.WriteLine(msg);
            throw new InvalidOperationException(msg);
        }

        /// <summary>
        /// Place the OpenAL listener at an explicit world pose (e.g. cinematic camera track).
        /// </summary>
        public static unsafe void UpdateListener(Vector3 position, Vector3 forward, Vector3 up)
        {
            if (!IsInitialized || _al == null)
                return;

            if (forward.LengthSquared < 1e-8f)
                forward = -Vector3.UnitZ;
            else
                forward.Normalize();

            if (up.LengthSquared < 1e-8f)
                up = Vector3.UnitY;
            else
                up.Normalize();

            // Keep up orthonormal to forward for a stable listener basis.
            Vector3 right = Vector3.Cross(forward, up);
            if (right.LengthSquared < 1e-8f)
            {
                up = Vector3.UnitY;
                right = Vector3.Cross(forward, up);
            }
            right.Normalize();
            up = Vector3.Cross(right, forward).Normalized();

            ListenerWorldPosition = position;
            _al.SetListenerProperty(ListenerVector3.Position, position.X, position.Y, position.Z);

            float* ori = stackalloc float[6]
            {
                forward.X, forward.Y, forward.Z,
                up.X, up.Y, up.Z
            };
            _al.SetListenerProperty(ListenerFloatArray.Orientation, ori);
        }

        /// <summary>
        /// Place the OpenAL listener for this frame and refresh 3D source gains.
        /// Call after cinematics have applied so the listener matches the visible camera.
        /// </summary>
        public static void SyncListenerForFrame(float dt = 1f / 60f)
        {
            if (!IsInitialized)
                return;

            bool playMode = ProjectInfo.IsPlaySession;

            if (playMode)
            {
                // Play/Paused: never editor orbit cam. Prefer evaluated cinematic camera track pose.
                var cine = GameManager.ActiveCinematic;
                object? ctxObj = GameManager.ActiveCinematicContext ?? (object?)cine;

                if ((GameCine.IsAnyPlaying || cine != null) &&
                    cine != null &&
                    TryUpdateListenerFromCinematic(cine, cine.CurrentTime, ctxObj))
                {
                    // Listener follows cine camera track world pose.
                }
                else if (ctxObj is CinePlaybackContext playback &&
                         playback.ActiveCamera3DOverride != null)
                {
                    UpdateListenerFromCamera(playback.ActiveCamera3DOverride);
                }
                else
                {
                    UpdateListenerFromCamera(CurrentScene.ActiveCamera);
                }
            }
            else if (GameManager.AudioListenerCameraOverride != null)
            {
                UpdateListenerFromCamera(GameManager.AudioListenerCameraOverride);
            }
            else if (GameManager.ActiveCinematic != null &&
                TryUpdateListenerFromCinematic(
                    GameManager.ActiveCinematic,
                    GameManager.ActiveCinematic.CurrentTime,
                    GameManager.ActiveCinematicContext ?? (object?)GameManager.ActiveCinematic))
            {
            }
            else
            {
                UpdateListenerFromCamera(CurrentScene.ActiveCamera);
            }

            SoundNode.SyncAllInScene();
            SpatialAudio.RefreshAll();
            RainWeatherAudio.Tick(dt);
        }

        /// <summary>
        /// While a cinematic is applying tracks, prefer the first enabled 3D node track that owns a
        /// <see cref="CameraComponent"/> (ActivateCamera tracks win) for the listener pose.
        /// </summary>
        public static bool TryUpdateListenerFromCinematic(GameCine? cine, float time, object? context)
        {
            if (cine == null || !IsInitialized)
                return false;

            CameraComponent? overrideCam = null;
            if (context is CinePlaybackContext playbackCtx)
                overrideCam = playbackCtx.ActiveCamera3DOverride;

            // Prefer camera shot director track when present.
            if (cine.HasAudibleCameraShotTrack())
            {
                foreach (var track in cine.Tracks)
                {
                    if (track is not CineCameraShotTrack shot || !cine.IsTrackAudible(shot))
                        continue;
                    if (shot.TryResolveShot(time, context, out _, out var toTrack, out _, out var toNode, out _, out var toCam, out _))
                    {
                        if (toTrack != null && toNode != null && toCam != null)
                        {
                            toTrack.Evaluate(time).ApplyTo(toNode);
                            UpdateListenerFromCamera(toCam);
                            if (ProjectInfo.IsPlaySession)
                                CurrentScene.SetActiveCamera(toCam);
                            return true;
                        }
                    }
                }
            }

            Cine3DNodeTrack? chosen = null;
            GraphNode? chosenNode = null;
            CameraComponent? chosenCam = null;

            foreach (var track in cine.Tracks)
            {
                if (track is not Cine3DNodeTrack nodeTrack || !cine.IsTrackAudible(track))
                    continue;
                if (nodeTrack.KeyframeCount == 0)
                    continue;

                GraphNode? node = ResolveCineGraphNode(nodeTrack.NodeName, context);
                CameraComponent? cam = Cine3DNodeTrack.FindCameraOnNode(node);
                if (cam?.Owner == null)
                    continue;

                // Prefer the ActivateCamera / override camera the player is actually watching.
                bool matchesOverride = overrideCam != null && ReferenceEquals(cam, overrideCam);
                if (chosen == null || matchesOverride || nodeTrack.ActivateCamera)
                {
                    chosen = nodeTrack;
                    chosenNode = node;
                    chosenCam = cam;
                    if (matchesOverride || nodeTrack.ActivateCamera)
                        break;
                }
            }

            if (chosen == null || chosenNode == null || chosenCam == null)
                return false;

            // Ensure the camera node matches the track at this time (covers seek / apply order).
            chosen.Evaluate(time).ApplyTo(chosenNode);
            UpdateListenerFromCamera(chosenCam);

            // Keep CurrentScene.ActiveCamera on the cine cam so SceneView cannot fall back to editor.
            if (ProjectInfo.IsPlaySession)
                CurrentScene.SetActiveCamera(chosenCam);

            return true;
        }

        private static GraphNode? ResolveCineGraphNode(string nodeName, object? context)
        {
            if (string.IsNullOrWhiteSpace(nodeName))
                return null;

            if (context is CinePlaybackContext playback && playback.Graph != null)
            {
                foreach (var root in playback.Graph.Roots)
                {
                    var found = FindNodeByName(root, nodeName);
                    if (found != null) return found;
                }
            }

            return CurrentScene.FindNodeByName(nodeName);
        }

        private static GraphNode? FindNodeByName(GraphNode node, string name)
        {
            if (string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase))
                return node;
            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                {
                    var found = FindNodeByName(gn, name);
                    if (found != null) return found;
                }
            }
            return null;
        }

        public static unsafe void Shutdown()
        {
            if (!IsInitialized) return;

            RainWeatherAudio.Stop();

            if (_context != null)
            {
                _alc!.MakeContextCurrent(null);
                _alc!.DestroyContext(_context);
            }

            if (_device != null)
            {
                _alc!.CloseDevice(_device);
            }

            IsInitialized = false;
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[GameAudio] OpenAL system shut down.");
        }
    }
}
