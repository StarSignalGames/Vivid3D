using System;
using OpenTK.Mathematics;
using System.Text.Json.Serialization;
using System.ComponentModel;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>
    /// Represents the full visual pose of a camera at a specific time.
    /// Bundles all properties into a single snapshot.
    /// </summary>
    public struct CineCameraPose
    {
        [Category("Camera Pose")] public Vector2 Position { get; set; }
        [Category("Camera Pose")] public float Rotation { get; set; }
        [Category("Camera Pose")] public float Scale { get; set; }

        public static CineCameraPose Lerp(CineCameraPose a, CineCameraPose b, float t, EasingType easing)
        {
            float e = Easing.Evaluate(easing, t);
            return new CineCameraPose
            {
                Position = a.Position + (b.Position - a.Position) * e,
                Rotation = a.Rotation + (b.Rotation - a.Rotation) * e,
                Scale = a.Scale + (b.Scale - a.Scale) * e
            };
        }
    }

    /// <summary>
    /// Specialized keyframe for cameras that exposes pose properties to the inspector.
    /// </summary>
    public class CineCameraKeyframe : CineKeyframe<CineCameraPose>
    {
        public CineCameraKeyframe() { }
        public CineCameraKeyframe(float time, CineCameraPose value, EasingType easing) : base(time, value, easing) { }

        [ShowInEditor]
        [Category("Keyframe Data")]
        public Vector2 Position 
        { 
            get => Value.Position; 
            set { var v = Value; v.Position = value; Value = v; } 
        }

        [ShowInEditor]
        [Category("Keyframe Data")]
        public float Rotation 
        { 
            get => Value.Rotation; 
            set { var v = Value; v.Rotation = value; Value = v; } 
        }

        [ShowInEditor]
        [Category("Keyframe Data")]
        public float Scale 
        { 
            get => Value.Scale; 
            set { var v = Value; v.Scale = value; Value = v; } 
        }
    }

    /// <summary>
    /// A high-level cinematic track that controls the main viewport camera using consolidated "Pose" keyframes.
    /// </summary>
    public class CineCameraTrack : CineTrack<CineCameraPose>
    {
        public CineCameraTrack()
        {
            Name = "Camera Track";
            TrackColor = new Vector4(0.3f, 0.4f, 0.9f, 1.0f);
        }

        public override CineKeyframe<CineCameraPose> CreateKeyframe(float time, CineCameraPose value, EasingType easing = EasingType.Linear)
        {
            return new CineCameraKeyframe(time, value, easing);
        }

        public override CineCameraPose Evaluate(float time)
        {
            if (Keyframes.Count == 0) return default;
            if (Keyframes.Count == 1) return Keyframes[0].Value;

            var (prevIdx, nextIdx) = FindBracket(time);
            if (prevIdx == -1) return Keyframes[nextIdx].Value;
            if (nextIdx == -1) return Keyframes[prevIdx].Value;

            var prev = Keyframes[prevIdx];
            var next = Keyframes[nextIdx];
            float t = (time - prev.Time) / (next.Time - prev.Time);
            return CineCameraPose.Lerp(prev.Value, next.Value, t, prev.Easing);
        }

        public override void Apply(float time, object? context = null)
        {
            if (!IsEnabled || IsMuted || Keyframes.Count == 0) return;

            GameCamera? camera = null;
            if (context is CinePlaybackContext playbackContext) camera = playbackContext.Camera;
            else if (context is GameCamera directCamera) camera = directCamera;

            if (camera == null) return;

            var pose = Evaluate(time);
            camera.Position = pose.Position;
            camera.Rotation = pose.Rotation;
            camera.Scale = pose.Scale;
        }

        public void RecordKeyframe(float time, GameCamera camera, float threshold = 0f)
        {
            var pose = new CineCameraPose
            {
                Position = camera.Position,
                Rotation = camera.Rotation,
                Scale = camera.Scale
            };
            AddKeyframe(time, pose, threshold);
        }
    }
}
