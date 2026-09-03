using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text.Json.Serialization;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.UI;

namespace Virtual3D.World
{
    public enum CineCameraTransition
    {
        Cut,
        Blend
    }

    /// <summary>
    /// Director key: switches the active cinematic camera to a named 3D node track.
    /// </summary>
    public class CineCameraShotKeyframe : CineKeyframe<string>
    {
        [ShowInEditor]
        [Category("Shot")]
        [Description("How to switch into this shot.")]
        public CineCameraTransition Transition { get; set; } = CineCameraTransition.Cut;

        [ShowInEditor]
        [Category("Shot")]
        [Description("Blend length in seconds when Transition is Blend.")]
        public float BlendDuration { get; set; } = 0.5f;

        public CineCameraShotKeyframe()
        {
            Name = "Camera Shot";
            Easing = EasingType.Hold;
        }

        public CineCameraShotKeyframe(float time, string targetTrackName, CineCameraTransition transition = CineCameraTransition.Cut, float blendDuration = 0.5f)
            : base(time, targetTrackName, EasingType.Hold)
        {
            Name = "Camera Shot";
            Transition = transition;
            BlendDuration = Math.Max(0.01f, blendDuration);
        }
    }

    /// <summary>
    /// Multi-camera cut/blend director track. Keyframe Value = name of a <see cref="Cine3DNodeTrack"/>.
    /// When present and audible, it owns ActivateCamera instead of individual node tracks.
    /// </summary>
    public class CineCameraShotTrack : CineTrack<string>
    {
        public CineCameraShotTrack()
        {
            Name = "Camera Shot Track";
            TrackColor = new Vector4(0.95f, 0.35f, 0.45f, 1f);
        }

        public override CineKeyframe<string> CreateKeyframe(float time, string value, EasingType easing)
            => new CineCameraShotKeyframe(time, value ?? "", CineCameraTransition.Cut, 0.5f) { Easing = easing };

        public override string Evaluate(float time)
        {
            if (Keyframes.Count == 0) return "";
            int idx = -1;
            for (int i = 0; i < Keyframes.Count; i++)
            {
                if (Keyframes[i].Time <= time) idx = i;
                else break;
            }
            return idx >= 0 ? (Keyframes[idx].Value ?? "") : "";
        }

        public override void Apply(float time, object? context = null)
        {
            if (!IsEnabled || IsMuted || Keyframes.Count == 0)
                return;

            if (context is not CinePlaybackContext playback)
                return;

            if (!TryResolveShot(time, playback, out var fromTrack, out var toTrack, out var fromNode, out var toNode, out var fromCam, out var toCam, out float blendT))
                return;

            if (!playback.Camera3DStashed)
            {
                playback.SavedActiveCamera3D = playback.CaptureActiveCamera3D();
                playback.Camera3DStashed = true;
            }

            if (blendT <= 0.001f || fromTrack == null || fromNode == null || fromCam == null)
            {
                toTrack!.Evaluate(time).ApplyTo(toNode!);
                playback.ApplyCinematicCameraOverride(toCam!);
                return;
            }

            // Blend: evaluate both poses and lerp onto the destination camera node.
            var fromPose = fromTrack.Evaluate(time);
            var toPose = toTrack!.Evaluate(time);
            var blended = Cine3DNodePose.Lerp(fromPose, toPose, blendT, EasingType.Linear);
            blended.ApplyTo(toNode!);
            playback.ApplyCinematicCameraOverride(toCam!);
        }

        public override void OnPlaybackStop(object? context)
        {
            if (context is CinePlaybackContext nested && nested.CinematicNestLevel > 0)
                return;

            if (context is CinePlaybackContext playback && playback.Camera3DStashed)
                playback.RestoreHostCamera(playback.SavedActiveCamera3D);
        }

        /// <summary>
        /// Resolve the active shot at <paramref name="time"/> for editor preview / listener.
        /// </summary>
        public bool TryResolveShot(
            float time,
            object? context,
            out Cine3DNodeTrack? fromTrack,
            out Cine3DNodeTrack? toTrack,
            out GraphNode? fromNode,
            out GraphNode? toNode,
            out CameraComponent? fromCam,
            out CameraComponent? toCam,
            out float blendT)
        {
            fromTrack = null;
            toTrack = null;
            fromNode = null;
            toNode = null;
            fromCam = null;
            toCam = null;
            blendT = 0f;

            if (Keyframes.Count == 0) return false;

            int activeIdx = -1;
            for (int i = 0; i < Keyframes.Count; i++)
            {
                if (Keyframes[i].Time <= time)
                    activeIdx = i;
                else
                    break;
            }
            if (activeIdx < 0) return false;

            var active = Keyframes[activeIdx] as CineCameraShotKeyframe ?? new CineCameraShotKeyframe
            {
                Time = Keyframes[activeIdx].Time,
                Value = Keyframes[activeIdx].Value
            };

            toTrack = FindNodeTrack(active.Value, context as CinePlaybackContext);
            if (toTrack == null) return false;
            toNode = toTrack.ResolveNode(context);
            toCam = Cine3DNodeTrack.FindCameraOnNode(toNode);
            if (toCam == null) return false;

            float blendDur = Math.Max(0.01f, active.BlendDuration);
            bool blending = active.Transition == CineCameraTransition.Blend
                && activeIdx > 0
                && (time - active.Time) < blendDur;

            if (!blending)
            {
                blendT = 0f;
                return true;
            }

            var prev = Keyframes[activeIdx - 1];
            fromTrack = FindNodeTrack(prev.Value, context as CinePlaybackContext);
            fromNode = fromTrack?.ResolveNode(context);
            fromCam = Cine3DNodeTrack.FindCameraOnNode(fromNode);
            if (fromTrack == null || fromNode == null || fromCam == null)
            {
                blendT = 0f;
                return true;
            }

            blendT = Math.Clamp((time - active.Time) / blendDur, 0f, 1f);
            return true;
        }

        private static Cine3DNodeTrack? FindNodeTrack(string? name, CinePlaybackContext? playback)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            GameCine? cine = playback?.Cinematic ?? GameManager.ActiveCinematic;
            if (cine == null) return null;

            foreach (var track in cine.Tracks)
            {
                if (track is Cine3DNodeTrack nodeTrack
                    && string.Equals(nodeTrack.Name, name, StringComparison.OrdinalIgnoreCase))
                    return nodeTrack;
            }

            foreach (var track in cine.Tracks)
            {
                if (track is Cine3DNodeTrack nodeTrack
                    && string.Equals(nodeTrack.NodeName, name, StringComparison.OrdinalIgnoreCase))
                    return nodeTrack;
            }

            return null;
        }
    }
}
