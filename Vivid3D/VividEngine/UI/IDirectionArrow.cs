using System;
using System.ComponentModel;
using OpenTK.Mathematics;
using Vivid3D.Core;
using Vivid3D.Draw;

namespace Vivid3D.UI
{
    /// <summary>
    /// Sci-fi direction arrow drawn procedurally from <see cref="Start"/> to <see cref="End"/> (control-local pixels):
    /// a soft glow, a flowing dashed guide line, chevrons running toward the tip, a start bar and a solid arrowhead
    /// backed by a double chevron. Every part has a fixed pixel size at any length; only the spacing between the
    /// dashes/chevrons follows the length. Like <see cref="ISelectionRing"/> it ignores the mouse.
    /// Size the control to the area it may draw in (e.g. the whole play surface) and move Start/End each frame.
    /// </summary>
    public class IDirectionArrow : UIControl
    {
        public override Vector2 DefaultSize => new Vector2(256, 256);

        /// <summary>Tail of the arrow, in control-local pixels.</summary>
        [Browsable(false)]
        public Vector2 Start { get; set; }

        /// <summary>Tip of the arrow, in control-local pixels.</summary>
        [Browsable(false)]
        public Vector2 End { get; set; }

        /// <summary>Main colour (line, chevrons, glow).</summary>
        [ShowInEditor]
        [Category("Arrow")]
        public Vector4 Color { get; set; } = new Vector4(0.43f, 0.84f, 1f, 1f);

        /// <summary>Start bar colour.</summary>
        [ShowInEditor]
        [Category("Arrow")]
        public Vector4 Accent { get; set; } = new Vector4(1f, 0.67f, 0.24f, 1f);

        /// <summary>How fast the dashes and chevrons run toward the tip, pixels per second. 0 = still.</summary>
        [ShowInEditor]
        [Category("Arrow")]
        public float FlowSpeed { get; set; } = 70f;

        /// <summary>Overall opacity multiplier (fade the arrow in and out with this).</summary>
        [ShowInEditor]
        [Category("Arrow")]
        [Range(0f, 1f)]
        public float Opacity01 { get; set; } = 1f;

        private float _time;

        private const float HeadLength = 24f;
        private const float HeadHalfWidth = 12f;
        private const float DashLength = 12f;
        private const float DashGap = 8f;
        private const float ChevronSpacing = 30f;

        public IDirectionArrow()
        {
            Size = DefaultSize;
            CanBeEdited = true;
            IgnoresHitTest = true;
            BackgroundColor = Vector4.Zero;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            _time += Math.Clamp(GameManager.DeltaTime, 0f, 0.1f);

            Vector2 delta = End - Start;
            float len = delta.Length;
            if (len >= 6f && Opacity01 > 0.001f)
                DrawArrow(renderer, delta / len, len);

            base.OnRender(renderer, font);
        }

        private void DrawArrow(Draw2D r, Vector2 dir, float len)
        {
            Vector2 perp = new Vector2(-dir.Y, dir.X);
            Vector2 s = Start;
            Vector2 e = End;

            // The shaft stops where the head starts; very short arrows are all head.
            float head = Math.Min(HeadLength, len);
            float shaftLen = Math.Max(0f, len - head);
            Vector2 shaftEnd = s + dir * shaftLen;
            float flow = (_time * FlowSpeed) % (DashLength + DashGap);

            Vector4 main = Tinted(Color, 1f);
            Vector4 pale = Tinted(Vector4.Lerp(Color, Vector4.One, 0.65f), 1f);
            Vector4 accent = Tinted(Accent, 1f);

            if (shaftLen > 1f)
            {
                // Glow under the shaft.
                r.DrawLine(s, shaftEnd, Tinted(Color, 0.07f), 14f);
                r.DrawLine(s, shaftEnd, Tinted(Color, 0.12f), 8f);

                // Flowing dashed guide line, brighter toward the tip.
                for (float d = flow - (DashLength + DashGap); d < shaftLen; d += DashLength + DashGap)
                {
                    float a0 = Math.Max(0f, d);
                    float a1 = Math.Min(shaftLen, d + DashLength);
                    if (a1 <= a0)
                        continue;
                    float t = (a0 + a1) * 0.5f / shaftLen;
                    r.DrawLine(s + dir * a0, s + dir * a1, Tinted(Color, 0.35f + 0.55f * t), 2f);
                }

                // Chevrons running toward the tip.
                float chevOffset = (_time * FlowSpeed) % ChevronSpacing;
                for (float d = chevOffset; d < shaftLen - 4f; d += ChevronSpacing)
                {
                    float t = d / shaftLen;
                    Vector2 apex = s + dir * d;
                    Vector2 back = apex - dir * 7f;
                    Vector4 col = Tinted(Color, 0.25f + 0.75f * t);
                    r.DrawLine(back + perp * 8f, apex, col, 2.5f);
                    r.DrawLine(back - perp * 8f, apex, col, 2.5f);
                }
            }

            // Start bar across the tail, with a small accent mark either side.
            r.DrawLine(s - perp * 11f, s + perp * 11f, main, 2.5f);
            r.DrawLine(s - perp * 17f, s - perp * 13f, accent, 3f);
            r.DrawLine(s + perp * 13f, s + perp * 17f, accent, 3f);

            // Arrowhead: solid triangle with its tip on End, backed by a double chevron.
            FillTriangle(r, e, dir, perp, head, HeadHalfWidth * (head / HeadLength), pale);
            if (len > HeadLength + 16f)
            {
                for (int i = 0; i < 2; i++)
                {
                    Vector2 apex = e - dir * (head + 5f + i * 9f);
                    Vector2 back = apex - dir * 8f;
                    Vector4 col = Tinted(Color, i == 0 ? 0.9f : 0.5f);
                    r.DrawLine(back + perp * 10f, apex, col, 2.5f);
                    r.DrawLine(back - perp * 10f, apex, col, 2.5f);
                }
            }
        }

        private Vector4 Tinted(Vector4 col, float alpha) =>
            new Vector4(col.X, col.Y, col.Z, col.W * alpha * Opacity01);

        /// <summary>Solid triangle with its tip at <paramref name="tip"/> pointing along <paramref name="dir"/>.</summary>
        private static void FillTriangle(Draw2D r, Vector2 tip, Vector2 dir, Vector2 perp, float height, float halfBase, Vector4 col)
        {
            int n = Math.Max(5, (int)(height / 1.5f));
            float thick = height / n * 1.5f;
            for (int i = 0; i < n; i++)
            {
                float t = (i + 0.5f) / n;               // 0 at the tip, 1 at the base
                Vector2 mid = tip - dir * (height * t);
                float hw = halfBase * t;
                r.DrawLine(mid - perp * hw, mid + perp * hw, col, thick);
            }
        }
    }
}
