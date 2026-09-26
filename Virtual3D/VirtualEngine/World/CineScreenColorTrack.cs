using System;
using System.ComponentModel;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>
    /// RGBA keyframe for a <see cref="CineScreenColorTrack"/>. Easing on this key blends
    /// TO the next key (Hold/Step keep this color until the next time, then cut).
    /// </summary>
    public class CineScreenColorKeyframe : CineKeyframe<Vector4>
    {
        public CineScreenColorKeyframe()
        {
            Name = "Screen Color";
            Value = new Vector4(0f, 0f, 0f, 0f);
        }

        public CineScreenColorKeyframe(float time, Vector4 color, EasingType easing = EasingType.Linear)
            : base(time, color, easing)
        {
            Name = "Screen Color";
        }

        [ShowInEditor]
        [Category("Screen Color")]
        [DisplayName("Color")]
        [Description("Fullscreen wash RGBA. Alpha 0 = invisible; 1 = fully opaque.")]
        public Vector4 Color
        {
            get => Value;
            set => Value = value;
        }
    }

    /// <summary>
    /// Fullscreen RGBA color wash over the cinematic (under Text Track overlays).
    /// Keyframe easing: Hold/Step keep the key color until the next key; Linear/Ease* fade between keys.
    /// </summary>
    public class CineScreenColorTrack : CineTrack<Vector4>
    {
        private static CineScreenColorTrack? _drawOwner;

        public CineScreenColorTrack()
        {
            Name = "Screen Color";
            TrackColor = new Vector4(0.75f, 0.78f, 0.85f, 1.0f);
        }

        public override CineKeyframe<Vector4> CreateKeyframe(float time, Vector4 value, EasingType easing = EasingType.Linear)
            => new CineScreenColorKeyframe(time, value, easing);

        /// <summary>Add a color key at <paramref name="time"/> (default transparent black).</summary>
        public CineScreenColorKeyframe AddColorKey(float time, Vector4? color = null, EasingType easing = EasingType.Linear)
        {
            var kf = (CineScreenColorKeyframe)AddKeyframe(
                time,
                color ?? new Vector4(0f, 0f, 0f, 0f),
                replaceThreshold: 0.02f,
                easing: easing);
            return kf;
        }

        public override Vector4 Evaluate(float time)
        {
            if (Keyframes.Count == 0) return Vector4.Zero;
            if (Keyframes.Count == 1) return Keyframes[0].Value;

            var (prevIdx, nextIdx) = FindBracket(time);
            if (prevIdx == -1) return Keyframes[nextIdx].Value;
            if (nextIdx == -1) return Keyframes[prevIdx].Value;

            var prev = Keyframes[prevIdx];
            var next = Keyframes[nextIdx];
            float span = next.Time - prev.Time;
            float t = span > 1e-6f ? (time - prev.Time) / span : 1f;
            return Easing.Lerp(prev.Value, next.Value, t, prev.Easing);
        }

        public override void Apply(float time, object? context = null)
        {
            if (!IsEnabled || IsMuted || Keyframes.Count == 0)
            {
                ClearIfOwner();
                return;
            }

            _drawOwner = this;
            GameManager.ActiveCinematicScreenColor = Evaluate(time);
            GameManager.ActiveCinematicScreenColorActive = true;
        }

        public override void Stop()
        {
            ClearIfOwner();
        }

        public override void OnPlaybackStop(object? context)
        {
            ClearIfOwner();
        }

        private void ClearIfOwner()
        {
            if (!ReferenceEquals(_drawOwner, this)) return;
            _drawOwner = null;
            ClearGlobals();
        }

        public static void ClearGlobals()
        {
            GameManager.ActiveCinematicScreenColor = Vector4.Zero;
            GameManager.ActiveCinematicScreenColorActive = false;
        }

        public static void StopAllActive()
        {
            _drawOwner = null;
            ClearGlobals();
        }

        public static bool HasActiveOverlay
            => GameManager.ActiveCinematicScreenColorActive
               && GameManager.ActiveCinematicScreenColor.W > 0.001f;

        /// <summary>Draw the fullscreen color wash (call before cine text overlays).</summary>
        public static void RenderActiveOverlay(Draw2D renderer, Vector2 position, Vector2 size)
        {
            if (!HasActiveOverlay) return;
            if (size.X < 1f || size.Y < 1f) return;

            var c = GameManager.ActiveCinematicScreenColor;
            renderer.DrawRect(position, size, c, null, BlendMode.Alpha);
        }

        /// <summary>Convenience when the overlay fills the whole viewport from the origin.</summary>
        public static void RenderActiveOverlay(Draw2D renderer, Vector2 viewportSize)
            => RenderActiveOverlay(renderer, Vector2.Zero, viewportSize);
    }
}
