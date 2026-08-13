using System;
using OpenTK.Mathematics;
using System.Text.Json.Serialization;
using System.ComponentModel;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>
    /// Represents the full visual pose of a sprite at a specific time.
    /// Bundles all properties into a single snapshot.
    /// </summary>
    public struct CineSpritePose
    {
        [Category("Sprite Pose")] public Vector2 Position { get; set; }
        [Category("Sprite Pose")] public float Rotation { get; set; }
        [Category("Sprite Pose")] public float Scale { get; set; }
        [Category("Sprite Pose")] public Vector4 Color { get; set; }
        [Category("Sprite Pose")] public string Animation { get; set; }

        public static CineSpritePose Lerp(CineSpritePose a, CineSpritePose b, float t, EasingType easing)
        {
            float e = Easing.Evaluate(easing, t);
            return new CineSpritePose
            {
                Position = a.Position + (b.Position - a.Position) * e,
                Rotation = a.Rotation + (b.Rotation - a.Rotation) * e,
                Scale = a.Scale + (b.Scale - a.Scale) * e,
                Color = a.Color + (b.Color - a.Color) * e,
                Animation = t < 0.5f ? a.Animation : b.Animation // Step animation change at midpoint
            };
        }
    }

    /// <summary>
    /// Specialized keyframe for sprites that exposes pose properties to the inspector.
    /// </summary>
    public class CineSpriteKeyframe : CineKeyframe<CineSpritePose>
    {
        public CineSpriteKeyframe() { }
        public CineSpriteKeyframe(float time, CineSpritePose value, EasingType easing) : base(time, value, easing) { }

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

        [ShowInEditor]
        [Category("Keyframe Data")]
        public Vector4 Color 
        { 
            get => Value.Color; 
            set { var v = Value; v.Color = value; Value = v; } 
        }

        [ShowInEditor]
        [Category("Keyframe Data")]
        public string Animation 
        { 
            get => Value.Animation; 
            set { var v = Value; v.Animation = value; Value = v; } 
        }
    }

    /// <summary>
    /// A high-level cinematic track that controls a specific GameSprite using consolidated "Pose" keyframes.
    /// </summary>
    public class CineSpriteTrack : CineTrack<CineSpritePose>
    {
        public string SpriteName { get; set; } = "NewSprite";

        private string? _initialAnimName;

        public CineSpriteTrack()
        {
            Name = "Sprite Track";
            TrackColor = new Vector4(0.2f, 0.8f, 0.4f, 1.0f);
        }

        public override CineKeyframe<CineSpritePose> CreateKeyframe(float time, CineSpritePose value, EasingType easing = EasingType.Linear)
        {
            return new CineSpriteKeyframe(time, value, easing);
        }

        public override CineSpritePose Evaluate(float time)
        {
            if (Keyframes.Count == 0) return default;
            if (Keyframes.Count == 1) return Keyframes[0].Value;

            var (prevIdx, nextIdx) = FindBracket(time);
            if (prevIdx == -1) return Keyframes[nextIdx].Value;
            if (nextIdx == -1) return Keyframes[prevIdx].Value;

            var prev = Keyframes[prevIdx];
            var next = Keyframes[nextIdx];
            float t = (time - prev.Time) / (next.Time - prev.Time);
            return CineSpritePose.Lerp(prev.Value, next.Value, t, prev.Easing);
        }

        public override void Apply(float time, object? context = null)
        {
            if (!IsEnabled || IsMuted || Keyframes.Count == 0) return;

            GameSprite? sprite = ResolveSprite(context);
            if (sprite == null) return;

            var state = Evaluate(time);
            sprite.WorldPosition = state.Position;
            sprite.WorldRotation = state.Rotation;
            sprite.WorldScale = state.Scale;
            sprite.Color = state.Color;

            if (!string.IsNullOrEmpty(state.Animation))
            {
                sprite.PlayAnim(state.Animation);
            }
        }

        public override void OnPlaybackStart(object? context)
        {
            var sprite = ResolveSprite(context);
            if (sprite != null && sprite.CurrentAnimation != null)
            {
                _initialAnimName = sprite.CurrentAnimation.Name;
            }
        }

        public override void OnPlaybackStop(object? context)
        {
            if (GameCine.CommittingFinalState)
                return;

            if (!string.IsNullOrEmpty(_initialAnimName))
            {
                var sprite = ResolveSprite(context);
                if (sprite != null) sprite.PlayAnim(_initialAnimName);
            }
        }

        private GameSprite? ResolveSprite(object? context)
        {
            if (context is CinePlaybackContext playbackContext && playbackContext.Map != null)
                return playbackContext.Map.FindObject<GameSprite>(SpriteName);
            if (context is GameMap map)
                return map.FindObject<GameSprite>(SpriteName);
            return null;
        }

        public void RecordKeyframe(float time, GameSprite sprite, float threshold = 0f)
        {
            var pose = new CineSpritePose
            {
                Position = sprite.WorldPosition,
                Rotation = sprite.WorldRotation,
                Scale = sprite.WorldScale,
                Color = sprite.Color,
                Animation = sprite.CurrentAnimation?.Name ?? ""
            };
            AddKeyframe(time, pose, threshold);
        }
    }
}
