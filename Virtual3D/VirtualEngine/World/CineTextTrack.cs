using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text.Json.Serialization;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>Fade style for the first/last third of a <see cref="CineTextKeyframe"/>.</summary>
    public enum TextFadeType
    {
        Smooth,
        Blur,
        /// <summary>RGB-split horizontal slices — cyan left, red right, white center.</summary>
        CyberGlitch
    }

    /// <summary>
    /// A credits / title text block on a <see cref="CineTextTrack"/>.
    /// Duration is split into equal thirds: fade-in, stable display, fade-out.
    /// </summary>
    public class CineTextKeyframe : CineKeyframe
    {
        public const float DefaultDurationSeconds = 3f;

        private float _time;
        private float _duration = DefaultDurationSeconds;
        private string _text = "Text";
        private TextFadeType _fadeInType = TextFadeType.Smooth;
        private TextFadeType _fadeOutType = TextFadeType.Smooth;
        private float _positionX = 0.5f;
        private float _positionY = 0.5f;
        private float _fontSize = 48f;
        private Vector4 _color = Vector4.One;
        private Tex2D? _image;
        private string? _imagePath;
        private EasingType _easing = EasingType.Step;

        public CineTextKeyframe()
        {
            Name = "Text";
        }

        public CineTextKeyframe(float time, string text, float duration)
        {
            Name = string.IsNullOrWhiteSpace(text) ? "Text" : TruncateName(text);
            Time = time;
            Text = text ?? "";
            Duration = duration;
        }

        [ShowInEditor]
        [Category("Timeline")]
        [Description("Start time of this text block on the cinematic timeline.")]
        public override float Time
        {
            get => _time;
            set => _time = Math.Max(0f, value);
        }

        [Browsable(false)]
        public override EasingType Easing
        {
            get => _easing;
            set => _easing = value;
        }

        [ShowInEditor]
        [Category("Text")]
        [MultilineText(4)]
        [Description("Credits / title text to display (game font). Newlines are preserved.")]
        public string Text
        {
            get => _text;
            set
            {
                _text = value ?? "";
                if (!string.IsNullOrWhiteSpace(_text))
                    Name = TruncateName(_text);
            }
        }

        [ShowInEditor]
        [Category("Text")]
        [Description("Clip length in seconds. Split into equal thirds: fade in, hold, fade out.")]
        public float Duration
        {
            get => _duration;
            set => _duration = Math.Max(0.01f, value);
        }

        [ShowInEditor]
        [Category("Text")]
        [Description("Fade style for the first third of the clip.")]
        public TextFadeType FadeInType
        {
            get => _fadeInType;
            set => _fadeInType = value;
        }

        [ShowInEditor]
        [Category("Text")]
        [Description("Fade style for the last third of the clip.")]
        public TextFadeType FadeOutType
        {
            get => _fadeOutType;
            set => _fadeOutType = value;
        }

        [ShowInEditor]
        [Category("Text")]
        [Range(0f, 1f)]
        [Description("Horizontal anchor (0 = left, 1 = right). Text block is centered on this point.")]
        public float PositionX
        {
            get => _positionX;
            set => _positionX = Math.Clamp(value, 0f, 1f);
        }

        [ShowInEditor]
        [Category("Text")]
        [Range(0f, 1f)]
        [Description("Vertical anchor (0 = top, 1 = bottom). Text block is centered on this point.")]
        public float PositionY
        {
            get => _positionY;
            set => _positionY = Math.Clamp(value, 0f, 1f);
        }

        [ShowInEditor]
        [Category("Text")]
        [DisplayName("Image")]
        [Description("Optional image. When set, draws this instead of text; Font Size scales it. Position, fades, and Color still apply.")]
        [JsonIgnore]
        public Tex2D? Image
        {
            get
            {
                if (_image == null && !string.IsNullOrWhiteSpace(_imagePath))
                    EnsureImageLoaded();
                return _image;
            }
            set
            {
                _image = value;
                _imagePath = string.IsNullOrWhiteSpace(value?.Path) ? null : value!.Path!.Replace('\\', '/');
            }
        }

        /// <summary>Serialized relative path for <see cref="Image"/> (null = empty slot).</summary>
        [Browsable(false)]
        public string? ImagePath
        {
            get => _imagePath;
            set
            {
                string? v = string.IsNullOrWhiteSpace(value) ? null : value.Trim().Replace('\\', '/');
                if (string.Equals(_imagePath, v, StringComparison.OrdinalIgnoreCase))
                    return;
                _imagePath = v;
                _image = null;
            }
        }

        internal void EnsureImageLoaded()
        {
            if (_image != null || string.IsNullOrWhiteSpace(_imagePath))
                return;
            try
            {
                _image = ResourceManager.LoadTexture(_imagePath, forGuiPreview: true);
                if (_image != null && string.IsNullOrWhiteSpace(_image.Path))
                    _image.Path = _imagePath;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CineText] Failed to load image '{_imagePath}': {ex.Message}");
                _image = null;
            }
        }

        [ShowInEditor]
        [Category("Text")]
        [DisplayName("Color")]
        [Description("Text / image color (RGB) and opacity (A).")]
        public Vector4 Color
        {
            get => _color;
            set => _color = value;
        }

        [ShowInEditor]
        [Category("Text")]
        [Range(12f, 256f)]
        [Description("Font size in pixels. For text: re-baked atlas. For Image: sets the image height (aspect preserved).")]
        public float FontSize
        {
            get => _fontSize;
            set => _fontSize = Math.Clamp(value, 12f, 256f);
        }

        [Browsable(false)]
        [JsonIgnore]
        public float EndTime => Time + Duration;

        public bool ContainsTime(float time)
            => time >= Time && time < EndTime;

        public float LocalTimeSeconds(float cineTime)
            => Math.Max(0f, cineTime - Time);

        /// <summary>
        /// Evaluate display alpha (0..1), blur amount (0..1), and cyber-glitch intensity (0..1).
        /// Duration is split into equal thirds: fade-in, stable, fade-out.
        /// </summary>
        public void EvaluateVisual(float localTime, out float alpha, out float blur, out float glitch, out float glitchSettle)
        {
            float dur = Math.Max(0.01f, Duration);
            float phase = dur / 3f;
            localTime = Math.Clamp(localTime, 0f, dur);
            glitch = 0f;
            glitchSettle = 1f;

            if (localTime < phase)
            {
                float t = phase > 1e-6f ? localTime / phase : 1f;
                if (FadeInType == TextFadeType.Blur)
                {
                    float e = EaseOutCubic(t);
                    alpha = e;
                    blur = 1f - e;
                }
                else if (FadeInType == TextFadeType.CyberGlitch)
                {
                    // Hold/step keyframes — Resolve glitches snap between states, they don't ease.
                    float stepped = StepHold(t, CyberGlitchSteps);
                    glitchSettle = stepped;
                    // Brief intensity bursts at step boundaries (AE 3–5 frame impact rule).
                    float burst = GlitchBurst(t);
                    glitch = Math.Clamp((1f - stepped) * CyberGlitchPeak * burst, 0f, 1f);
                    alpha = glitch < 0.08f ? 1f : Math.Clamp(0.5f + stepped * 0.5f, 0f, 1f);
                    blur = 0f;
                }
                else
                {
                    alpha = Smooth01(t);
                    blur = 0f;
                }
            }
            else if (localTime < phase * 2f)
            {
                alpha = 1f;
                blur = 0f;
            }
            else
            {
                float t = phase > 1e-6f ? (localTime - phase * 2f) / phase : 1f;
                if (FadeOutType == TextFadeType.Blur)
                {
                    float e = EaseOutCubic(t);
                    alpha = 1f - e;
                    blur = e;
                }
                else if (FadeOutType == TextFadeType.CyberGlitch)
                {
                    float stepped = StepHold(t, CyberGlitchSteps);
                    glitchSettle = 1f - stepped;
                    float burst = GlitchBurst(t);
                    glitch = Math.Clamp(stepped * CyberGlitchPeak * burst, 0f, 1f);
                    alpha = glitch < 0.08f ? 1f - Smooth01(t) : Math.Clamp(1f - stepped, 0f, 1f);
                    blur = 0f;
                }
                else
                {
                    alpha = 1f - Smooth01(t);
                    blur = 0f;
                }
            }

            alpha = Math.Clamp(alpha, 0f, 1f);
            blur = Math.Clamp(blur, 0f, 1f);
            glitch = Math.Clamp(glitch, 0f, 1f);
        }

        /// <summary>Peak glitch strength during CyberGlitch fade thirds (0..1).</summary>
        private const float CyberGlitchPeak = 1f;

        /// <summary>Discrete hold steps per fade third (Resolve-style, not smooth).</summary>
        private const int CyberGlitchSteps = 10;

        private static float StepHold(float t, int steps)
        {
            t = Math.Clamp(t, 0f, 1f);
            steps = Math.Max(2, steps);
            return MathF.Floor(t * steps) / (steps - 1);
        }

        /// <summary>Spiky micro-bursts at step edges — subliminal jolt, not constant noise.</summary>
        private static float GlitchBurst(float t)
        {
            float stepIdx = MathF.Floor(t * CyberGlitchSteps);
            float within = t * CyberGlitchSteps - stepIdx;
            float edge = Math.Min(within, 1f - within) * CyberGlitchSteps;
            float spike = edge < 0.35f ? 1.25f : 0.88f;
            return spike;
        }

        private static float Smooth01(float t)
        {
            t = Math.Clamp(t, 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        /// <summary>CSS ease-out cubic — rises quickly so the soft title is readable early in the fade.</summary>
        private static float EaseOutCubic(float t)
        {
            t = Math.Clamp(t, 0f, 1f);
            float u = 1f - t;
            return 1f - u * u * u;
        }

        private static string TruncateName(string text)
        {
            string oneLine = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (oneLine.Length <= 24) return oneLine;
            return oneLine.Substring(0, 21) + "...";
        }
    }

    /// <summary>
    /// Cinematic track for centered credits / title cards.
    /// Multiple non-overlapping text blocks; double-click the track to add a 3s key.
    /// </summary>
    public class CineTextTrack : CineTrackBase, IJsonOnDeserialized
    {
        private CineTextKeyframe? _activeClip;
        private static CineTextTrack? _drawOwner;

        public List<CineTextKeyframe> Keyframes { get; set; } = new();

        public CineTextTrack()
        {
            Name = "Text Track";
            TrackColor = new Vector4(0.95f, 0.85f, 0.35f, 1.0f);
        }

        public void OnDeserialized()
        {
            foreach (var kf in Keyframes)
            {
                if (kf == null) continue;
                if (kf.Duration < 0.01f) kf.Duration = CineTextKeyframe.DefaultDurationSeconds;
                // Legacy multiplier (≤4) → pixel size.
                if (kf.FontSize > 0f && kf.FontSize <= 4f)
                    kf.FontSize = Math.Clamp(48f * kf.FontSize, 12f, 256f);
                else if (kf.FontSize < 12f)
                    kf.FontSize = 48f;
                if (string.IsNullOrWhiteSpace(kf.Name) && !string.IsNullOrWhiteSpace(kf.Text))
                    kf.Name = kf.Text.Replace('\r', ' ').Replace('\n', ' ').Trim();
                kf.EnsureImageLoaded();
            }
            SortKeyframes();
        }

        public override int KeyframeCount => Keyframes.Count;

        public override float Duration
        {
            get
            {
                float max = 0f;
                foreach (var kf in Keyframes)
                {
                    if (kf == null) continue;
                    max = Math.Max(max, kf.EndTime);
                }
                return max;
            }
        }

        public override float GetLastKeyframeTime() => Duration;

        public override float GetKeyframeTime(int index)
            => index >= 0 && index < Keyframes.Count ? Keyframes[index].Time : 0f;

        public override int FindKeyframeIndexAt(float time, float tolerance)
        {
            for (int i = 0; i < Keyframes.Count; i++)
            {
                if (Math.Abs(Keyframes[i].Time - time) <= tolerance)
                    return i;
            }
            return -1;
        }

        public override void SetKeyframeTime(int index, float newTime)
        {
            if (index < 0 || index >= Keyframes.Count) return;
            Keyframes[index].Time = ClampKeyframeTime(Keyframes[index], newTime);
            SortKeyframes();
        }

        public override void RemoveKeyframe(int index)
        {
            if (index >= 0 && index < Keyframes.Count)
                Keyframes.RemoveAt(index);
        }

        public override void ClearKeyframes() => Keyframes.Clear();

        public override void SortKeyframes()
            => Keyframes.Sort((a, b) => a.Time.CompareTo(b.Time));

        public override void VisitKeyframes(Action<CineTrackBase, object, float> visitor)
        {
            foreach (var kf in Keyframes)
                visitor(this, kf, kf.Time);
        }

        /// <summary>
        /// Clamp a clip start so it does not overlap neighbors.
        /// Pass <paramref name="neighborAnchorTime"/> (drag start time) so neighbors stay stable mid-drag.
        /// </summary>
        public float ClampKeyframeTime(CineTextKeyframe moving, float proposedTime, float? neighborAnchorTime = null)
        {
            proposedTime = Math.Max(0f, proposedTime);
            float dur = Math.Max(0.01f, moving.Duration);
            float anchor = neighborAnchorTime ?? moving.Time;

            float prevEnd = 0f;
            float nextStart = float.MaxValue;

            foreach (var other in Keyframes)
            {
                if (other == null || ReferenceEquals(other, moving)) continue;

                if (other.Time < anchor - 1e-4f
                    || (Math.Abs(other.Time - anchor) <= 1e-4f
                        && other.GetHashCode() < moving.GetHashCode()))
                {
                    prevEnd = Math.Max(prevEnd, other.EndTime);
                }
                else
                {
                    nextStart = Math.Min(nextStart, other.Time);
                }
            }

            float maxT = nextStart - dur;
            if (maxT < prevEnd)
                return prevEnd;
            return Math.Clamp(proposedTime, prevEnd, maxT);
        }

        /// <summary>
        /// Clamp a start/end resize so the block never overlaps neighbors and stays ≥ 0.01s.
        /// Pass the pre-drag <paramref name="anchorTime"/>/<paramref name="anchorEnd"/> so neighbors stay stable mid-drag.
        /// </summary>
        public void ClampResize(
            CineTextKeyframe moving,
            ref float newTime,
            ref float newDuration,
            bool fromLeft,
            float anchorTime,
            float anchorEnd)
        {
            newTime = Math.Max(0f, newTime);
            newDuration = Math.Max(0.01f, newDuration);

            float prevEnd = 0f;
            float nextStart = float.MaxValue;
            foreach (var other in Keyframes)
            {
                if (other == null || ReferenceEquals(other, moving)) continue;
                if (other.EndTime <= anchorTime + 1e-4f)
                    prevEnd = Math.Max(prevEnd, other.EndTime);
                else if (other.Time >= anchorEnd - 1e-4f)
                    nextStart = Math.Min(nextStart, other.Time);
            }

            if (fromLeft)
            {
                float end = Math.Min(newTime + newDuration, nextStart);
                newTime = Math.Max(prevEnd, newTime);
                if (end - newTime < 0.01f)
                    newTime = end - 0.01f;
                newDuration = Math.Max(0.01f, end - newTime);
            }
            else
            {
                float end = Math.Min(newTime + newDuration, nextStart);
                newTime = Math.Max(prevEnd, Math.Min(newTime, end - 0.01f));
                newDuration = Math.Max(0.01f, end - newTime);
            }
        }

        public float FindFreeStart(float preferredTime, float duration)
        {
            preferredTime = Math.Max(0f, preferredTime);
            duration = Math.Max(0.01f, duration);
            SortKeyframes();

            float t = preferredTime;
            foreach (var kf in Keyframes)
            {
                if (kf == null) continue;
                if (t + duration <= kf.Time + 0.001f)
                    return t;
                if (t < kf.EndTime)
                    t = kf.EndTime;
            }
            return t;
        }

        public CineTextKeyframe AddClip(float time, string? text = null, float? durationOverride = null)
        {
            float dur = durationOverride ?? CineTextKeyframe.DefaultDurationSeconds;
            if (dur < 0.01f) dur = CineTextKeyframe.DefaultDurationSeconds;

            float start = FindFreeStart(time, dur);
            var kf = new CineTextKeyframe(start, text ?? "Text", dur);
            Keyframes.Add(kf);
            SortKeyframes();
            return kf;
        }

        public CineTextKeyframe? FindClipAt(float time)
        {
            foreach (var kf in Keyframes)
            {
                if (kf != null && kf.ContainsTime(time))
                    return kf;
            }
            return null;
        }

        public override void Apply(float time, object? context = null)
        {
            if (!IsEnabled || IsMuted)
            {
                ClearIfOwner();
                return;
            }

            var clip = FindClipAt(time);
            clip?.EnsureImageLoaded();
            bool hasImage = clip?.Image != null && clip.Image.Width > 0 && clip.Image.Height > 0;
            if (clip == null || (string.IsNullOrWhiteSpace(clip.Text) && !hasImage))
            {
                ClearIfOwner();
                _activeClip = null;
                return;
            }

            _activeClip = clip;
            _drawOwner = this;

            float local = clip.LocalTimeSeconds(time);
            clip.EvaluateVisual(local, out float alpha, out float blur, out float glitch, out float glitchSettle);

            GameManager.ActiveCinematicText = clip.Text;
            GameManager.ActiveCinematicTextImage = hasImage ? clip.Image : null;
            GameManager.ActiveCinematicTextAlpha = alpha;
            GameManager.ActiveCinematicTextBlur = blur;
            GameManager.ActiveCinematicTextGlitch = glitch;
            GameManager.ActiveCinematicTextGlitchSettle = glitchSettle;
            GameManager.ActiveCinematicTextGlitchPhase = local;
            GameManager.ActiveCinematicTextPosX = clip.PositionX;
            GameManager.ActiveCinematicTextPosY = clip.PositionY;
            GameManager.ActiveCinematicTextFontSize = clip.FontSize;
            GameManager.ActiveCinematicTextColor = clip.Color;
        }

        public override void Stop()
        {
            ClearIfOwner();
            _activeClip = null;
        }

        public override void OnPlaybackStop(object? context)
        {
            ClearIfOwner();
            _activeClip = null;
        }

        public override void Pause() { }

        public override void Resume() { }

        private void ClearIfOwner()
        {
            if (!ReferenceEquals(_drawOwner, this)) return;
            _drawOwner = null;
            ClearGlobals();
        }

        public static void ClearGlobals()
        {
            GameManager.ActiveCinematicText = null;
            GameManager.ActiveCinematicTextImage = null;
            GameManager.ActiveCinematicTextAlpha = 0f;
            GameManager.ActiveCinematicTextBlur = 0f;
            GameManager.ActiveCinematicTextGlitch = 0f;
            GameManager.ActiveCinematicTextGlitchSettle = 1f;
            GameManager.ActiveCinematicTextGlitchPhase = 0f;
            GameManager.ActiveCinematicTextPosX = 0.5f;
            GameManager.ActiveCinematicTextPosY = 0.5f;
            GameManager.ActiveCinematicTextFontSize = 48f;
            GameManager.ActiveCinematicTextColor = Vector4.One;
        }

        public static void StopAllActive()
        {
            _drawOwner = null;
            ClearGlobals();
        }

        public static bool HasActiveOverlay
            => GameManager.ActiveCinematicTextAlpha > 0.001f
               && (!string.IsNullOrEmpty(GameManager.ActiveCinematicText)
                   || (GameManager.ActiveCinematicTextImage != null
                       && GameManager.ActiveCinematicTextImage.Width > 0
                       && GameManager.ActiveCinematicTextImage.Height > 0));

        /// <summary>Draw active credits text / image into the viewport (game / play font).</summary>
        public static void RenderActiveOverlay(Draw2D renderer, Vector2 viewportSize)
        {
            if (!HasActiveOverlay) return;
            CineTextOverlay.Render(
                renderer,
                viewportSize,
                GameManager.ActiveCinematicText ?? "",
                GameManager.ActiveCinematicTextAlpha,
                GameManager.ActiveCinematicTextBlur,
                GameManager.ActiveCinematicTextGlitch,
                GameManager.ActiveCinematicTextGlitchSettle,
                GameManager.ActiveCinematicTextGlitchPhase,
                GameManager.ActiveCinematicTextPosX,
                GameManager.ActiveCinematicTextPosY,
                GameManager.ActiveCinematicTextFontSize,
                GameManager.ActiveCinematicTextColor,
                GameManager.ActiveCinematicTextImage);
        }
    }
}
