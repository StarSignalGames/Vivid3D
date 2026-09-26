using System;

namespace Virtual3D.World
{
    /// <summary>
    /// Contextual data passed to cinematic tracks during playback and recording.
    /// Allows tracks to target specific maps, graphs, and camera instances rather than relying on global state.
    /// </summary>
    public class CinePlaybackContext
    {
        /// <summary>
        /// Optional editor/runtime hooks so VirtualEngine can drive the host play camera
        /// (e.g. EditorGlobals.ActiveGameCamera) without taking a project reference.
        /// </summary>
        public static Func<CameraComponent?>? HostGetActiveCamera3D { get; set; }
        public static Action<CameraComponent?>? HostSetActiveCamera3D { get; set; }

        /// <summary>The active game map (used for sprite resolution).</summary>
        public GameMap? Map { get; set; }

        /// <summary>The active 2D camera (used for map camera animation and viewport sync).</summary>
        public GameCamera? Camera { get; set; }

        /// <summary>The active 3D scene graph (used for <see cref="Cine3DNodeTrack"/> resolution).</summary>
        public GameGraph? Graph { get; set; }

        /// <summary>Owning cinematic when applying tracks (shot track resolution, etc.).</summary>
        public GameCine? Cinematic { get; set; }

        /// <summary>
        /// Depth of nested cinematic-track playback. Nested clips restore node poses
        /// but must not clear the host camera stash owned by the parent cine.
        /// </summary>
        public int CinematicNestLevel { get; set; }

        /// <summary>Offline MP4 export — tracks update visuals/subtitles but skip OpenAL playback.</summary>
        public bool OfflineExport { get; set; }

        /// <summary>
        /// When true, nested <see cref="Cine3DNodeTrack.OnPlaybackStop"/> must not rewind
        /// shared nodes — another overlapping nested clip still owns them.
        /// </summary>
        public bool SuppressNestedPoseRestore { get; set; }

        /// <summary>Camera that was active before a 3D cinematic camera override.</summary>
        public CameraComponent? SavedActiveCamera3D { get; set; }

        /// <summary>True after the first camera-bearing 3D track has stashed <see cref="SavedActiveCamera3D"/>.</summary>
        public bool Camera3DStashed { get; set; }

        /// <summary>Currently applied 3D cinematic camera override (if any).</summary>
        public CameraComponent? ActiveCamera3DOverride { get; set; }

        /// <summary>
        /// Optional host hook (editor) to read the preferred play camera
        /// (e.g. EditorGlobals.ActiveGameCamera). Falls back to <see cref="CurrentScene.ActiveCamera"/>.
        /// </summary>
        public Func<CameraComponent?>? GetHostActiveCamera3D { get; set; }

        /// <summary>
        /// Optional host hook (editor) to write the preferred play camera.
        /// Always also updates <see cref="CurrentScene"/>.
        /// </summary>
        public Action<CameraComponent?>? SetHostActiveCamera3D { get; set; }

        /// <summary>The current subtitle text to display in the game viewport.</summary>
        public string CurrentSubtitle { get; set; } = string.Empty;

        /// <summary>Normalized progress (0.0 to 1.0) of the current subtitle node based on its duration.</summary>
        public float SubtitleProgress { get; set; } = 0.0f;

        public CinePlaybackContext(GameMap? map = null, GameCamera? camera = null, GameGraph? graph = null)
        {
            Map = map;
            Camera = camera;
            Graph = graph;
        }

        public CameraComponent? CaptureActiveCamera3D()
        {
            CameraComponent? host = GetHostActiveCamera3D?.Invoke()
                ?? HostGetActiveCamera3D?.Invoke()
                ?? CurrentScene.ActiveCamera;

            // Inactive / hidden FPS (or any inactive host) must not become the cinematic
            // restore target — OpeningFull would snap to it when an earlier nested clip ends.
            if (host?.Owner != null && !GraphNode.IsEffectivelyVisible(host.Owner))
            {
                var sceneCam = CurrentScene.ActiveCamera;
                if (sceneCam != null
                    && !ReferenceEquals(sceneCam, host)
                    && sceneCam.Owner != null
                    && GraphNode.IsEffectivelyVisible(sceneCam.Owner))
                    return sceneCam;
                return null;
            }

            return host;
        }

        public void ApplyActiveCamera3D(CameraComponent? camera)
        {
            ActiveCamera3DOverride = camera;
            CurrentScene.SetActiveCamera(camera);
            if (SetHostActiveCamera3D != null)
                SetHostActiveCamera3D(camera);
            else
                HostSetActiveCamera3D?.Invoke(camera);
        }

        /// <summary>
        /// Switch the live view to a cinematic camera without changing the toolbar /
        /// <c>ActiveGameCamera</c> selection (so restore can return to FPS etc.).
        /// </summary>
        public void ApplyCinematicCameraOverride(CameraComponent? camera)
        {
            ActiveCamera3DOverride = camera;
            CurrentScene.SetActiveCamera(camera);
        }

        /// <summary>Restore the pre-cine host camera selection and clear stash flags.</summary>
        public void RestoreHostCamera(CameraComponent? camera)
        {
            ActiveCamera3DOverride = null;
            Camera3DStashed = false;
            SavedActiveCamera3D = null;

            if (SetHostActiveCamera3D != null)
                SetHostActiveCamera3D(camera);
            else if (HostSetActiveCamera3D != null)
                HostSetActiveCamera3D.Invoke(camera);
            else
                CurrentScene.SetActiveCamera(camera);
        }
    }
}
