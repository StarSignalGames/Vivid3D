using System;
using OpenTK.Mathematics;
using System.ComponentModel;
using System.Text.Json.Serialization;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>
    /// Easing functions for keyframe interpolation.
    /// </summary>
    public enum EasingType
    {
        Linear,
        EaseInQuad,
        EaseOutQuad,
        EaseInOutQuad,
        EaseInCubic,
        EaseOutCubic,
        EaseInOutCubic,
        EaseInSine,
        EaseOutSine,
        EaseInOutSine,
        EaseInExpo,
        EaseOutExpo,
        EaseInOutExpo,
        Step,           // Hold previous until segment end, then snap to next
        Hold            // Same cut behavior as Step (keeps previous until next key time)
    }

    /// <summary>
    /// Base class for all keyframes, inheriting from GameObject.
    /// This allows keyframes to be selected and edited in the Property Editor.
    /// </summary>
    [JsonPolymorphic]
    [JsonDerivedType(typeof(CineSpriteKeyframe), "sprite")]
    [JsonDerivedType(typeof(CineCameraKeyframe), "camera")]
    [JsonDerivedType(typeof(Cine3DNodeKeyframe), "node3d")]
    [JsonDerivedType(typeof(CineGameEventKeyframe), "gameevent")]
    [JsonDerivedType(typeof(CineAudioTriggerKeyframe), "audiotrigger")]
    [JsonDerivedType(typeof(CineTimeKeyframe), "time")]
    [JsonDerivedType(typeof(CineParticleTriggerKeyframe), "particletrigger")]
    [JsonDerivedType(typeof(CineParticleParamKeyframe), "particleparam")]
    [JsonDerivedType(typeof(CineParticleOneShotKeyframe), "particleoneshot")]
    [JsonDerivedType(typeof(CineFloatKeyframe), "float")]
    [JsonDerivedType(typeof(Cine3DSoundKeyframe), "sound3d")]
    [JsonDerivedType(typeof(CineSkeletalAnimKeyframe), "skeletal")]
    [JsonDerivedType(typeof(CineCameraShotKeyframe), "camerashot")]
    [JsonDerivedType(typeof(CineVideoKeyframe), "video")]
    [JsonDerivedType(typeof(CineTextKeyframe), "text")]
    [JsonDerivedType(typeof(CineScreenColorKeyframe), "screencolor")]
    [JsonDerivedType(typeof(CineCinematicKeyframe), "cinematic")]
    public abstract class CineKeyframe : GameObject
    {
        [ShowInEditor]
        [Category("Timeline")]
        [Description("Time in seconds from the start of the cinematic.")]
        public abstract float Time { get; set; }

        [ShowInEditor]
        [Category("Timeline")]
        [Description("Blend FROM this keyframe TO the next: Linear/Ease* interpolate; Hold keeps this pose until the next time then cuts; Step snaps at the end of the segment.")]
        public abstract EasingType Easing { get; set; }

        public CineKeyframe()
        {
            Name = "Keyframe";
            Category = "Cinematic";
        }

        // Hide irrelevant GameObject properties from the Keyframe inspector
        [Browsable(false)] public new Vector2 Position { get => base.Position; set => base.Position = value; }
        [Browsable(false)] public new float Rotation { get => base.Rotation; set => base.Rotation = value; }
        [Browsable(false)] public new float Scale { get => base.Scale; set => base.Scale = value; }
        [Browsable(false)] public new float Z { get => base.Z; set => base.Z = value; }
        [Browsable(false)] public new float Direction { get => base.Direction; set => base.Direction = value; }
    }

    /// <summary>
    /// A single keyframe at a specific time, holding a typed value.
    /// </summary>
    public class CineKeyframe<T> : CineKeyframe
    {
        private float _time;
        [ShowInEditor]
        [Category("Timeline")]
        [Description("Time in seconds from the start of the cinematic.")]
        public override float Time 
        { 
            get => _time; 
            set => _time = value; 
        }

        private EasingType _easing = EasingType.Linear;
        [ShowInEditor]
        [Category("Timeline")]
        [Description("Blend FROM this keyframe TO the next: Linear/Ease* interpolate; Hold keeps this pose until the next time then cuts; Step snaps at the end of the segment.")]
        public override EasingType Easing 
        { 
            get => _easing; 
            set => _easing = value; 
        }

        /// <summary>The value at this keyframe.</summary>
        public T Value { get; set; }

        public CineKeyframe() 
        {
            Value = default!;
        }

        public CineKeyframe(float time, T value, EasingType easing = EasingType.Linear)
        {
            Time = time;
            Value = value;
            Easing = easing;
        }
    }

    /// <summary>
    /// Standard easing math. All functions take t in [0,1] and return [0,1].
    /// </summary>
    public static class Easing
    {
        public static float Evaluate(EasingType type, float t)
        {
            t = Math.Clamp(t, 0f, 1f);
            return type switch
            {
                EasingType.Linear       => t,
                EasingType.EaseInQuad   => t * t,
                EasingType.EaseOutQuad  => t * (2f - t),
                EasingType.EaseInOutQuad => t < 0.5f ? 2f * t * t : -1f + (4f - 2f * t) * t,
                EasingType.EaseInCubic  => t * t * t,
                EasingType.EaseOutCubic => (--t) * t * t + 1f,
                EasingType.EaseInOutCubic => t < 0.5f ? 4f * t * t * t : (t - 1f) * (2f * t - 2f) * (2f * t - 2f) + 1f,
                EasingType.EaseInSine   => 1f - MathF.Cos(t * MathF.PI * 0.5f),
                EasingType.EaseOutSine  => MathF.Sin(t * MathF.PI * 0.5f),
                EasingType.EaseInOutSine => 0.5f * (1f - MathF.Cos(MathF.PI * t)),
                EasingType.EaseInExpo   => t == 0f ? 0f : MathF.Pow(2f, 10f * (t - 1f)),
                EasingType.EaseOutExpo  => t == 1f ? 1f : 1f - MathF.Pow(2f, -10f * t),
                EasingType.EaseInOutExpo => t == 0f ? 0f : t == 1f ? 1f
                    : t < 0.5f ? MathF.Pow(2f, 20f * t - 10f) * 0.5f
                    : (2f - MathF.Pow(2f, -20f * t + 10f)) * 0.5f,
                // Step/Hold: keep previous until the segment end, then cut to the next key.
                EasingType.Step         => t >= 1f ? 1f : 0f,
                EasingType.Hold         => t >= 1f ? 1f : 0f,
                _ => t,
            };
        }

        /// <summary>Interpolate between two floats using an easing curve.</summary>
        public static float Lerp(float a, float b, float t, EasingType easing)
        {
            float e = Evaluate(easing, t);
            return a + (b - a) * e;
        }

        /// <summary>Interpolate between two Vector2 values using an easing curve.</summary>
        public static Vector2 Lerp(Vector2 a, Vector2 b, float t, EasingType easing)
        {
            float e = Evaluate(easing, t);
            return a + (b - a) * e;
        }

        /// <summary>Interpolate between two Vector4 values (color, etc.) using an easing curve.</summary>
        public static Vector4 Lerp(Vector4 a, Vector4 b, float t, EasingType easing)
        {
            float e = Evaluate(easing, t);
            return a + (b - a) * e;
        }

        /// <summary>Interpolate between two Vector3 values using an easing curve.</summary>
        public static Vector3 Lerp(Vector3 a, Vector3 b, float t, EasingType easing)
        {
            float e = Evaluate(easing, t);
            return a + (b - a) * e;
        }
    }
}
