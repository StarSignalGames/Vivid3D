using System;
using System.ComponentModel;
using OpenTK.Mathematics;
using Vivid3D.Core;
using Vivid3D.Draw;

namespace Vivid3D.UI
{
    /// <summary>
    /// Sci-fi target ring drawn procedurally (no texture). It is a circle of diameter min(Size.X, Size.Y),
    /// centred in the control, built as a band of layers measured INWARD from the outer edge in screen pixels:
    /// glow, thin outer ring, compass ticks, four heavy arcs with accent marks, a dashed ring and four
    /// lock-on triangles. Every element has the same pixel size at every ring size; only the radius changes,
    /// and the number of ticks and dashes follows the circumference so spacing stays even.
    ///
    /// The band is <see cref="EdgeMargin"/> pixels deep, so size the control as
    /// (target's on-screen radius + EdgeMargin) * 2 and the target sits clear of every layer at any size.
    /// </summary>
    public class ISelectionRing : UIControl
    {
        /// <summary>Depth of the ring's decoration band in pixels. Ring radius = target radius + this.</summary>
        public static float EdgeMargin => 62f;

        public override Vector2 DefaultSize => new Vector2(128, 128);

        /// <summary>Main ring colour (arcs, dashes, ticks, glow).</summary>
        [ShowInEditor]
        [Category("Ring")]
        public Vector4 Color { get; set; } = new Vector4(0.43f, 0.84f, 1f, 1f);

        /// <summary>Small accent marks beside the heavy arcs.</summary>
        [ShowInEditor]
        [Category("Ring")]
        public Vector4 Accent { get; set; } = new Vector4(1f, 0.67f, 0.24f, 1f);

        /// <summary>Slow rotation of the arcs and ticks, degrees per second (the dashes turn the other way). 0 = still.</summary>
        [ShowInEditor]
        [Category("Ring")]
        public float SpinDegreesPerSecond { get; set; } = 14f;

        /// <summary>Rotates the whole ring (ticks, arcs, dashes and the lock-on triangles) by this many degrees,
        /// on top of the slow spin. Screen-space angle, clockwise on screen (0 = the first triangle points right).
        /// A game sets it every frame to the owner's yaw so the ring turns with the target.</summary>
        [ShowInEditor]
        [Category("Ring")]
        public float YawDegrees { get; set; }

        /// <summary>Overall opacity multiplier.</summary>
        [ShowInEditor]
        [Category("Ring")]
        [Range(0f, 1f)]
        public float Opacity01 { get; set; } = 1f;

        private float _angle;
        private float _time;

        // Tick spacing steps (degrees): all divide 30, so the long marks always land on the 30 degree grid.
        private static readonly float[] TickSteps = { 1.25f, 2.5f, 5f, 10f, 15f, 30f };

        public ISelectionRing()
        {
            Size = DefaultSize;
            CanBeEdited = true;
            IgnoresHitTest = true;
            BackgroundColor = Vector4.Zero;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            float dt = Math.Clamp(GameManager.DeltaTime, 0f, 0.1f);
            _time += dt;
            _angle = (_angle + SpinDegreesPerSecond * dt) % 360f;

            Vector2 c = Size * 0.5f;
            float R = MathF.Min(Size.X, Size.Y) * 0.5f - 1.5f;
            if (R >= 8f && Opacity01 > 0.001f)
                DrawRing(renderer, c, R);

            base.OnRender(renderer, font);
        }

        private void DrawRing(Draw2D r, Vector2 c, float R)
        {
            // Full size whenever the ring has its EdgeMargin; a ring smaller than the band shrinks the parts to fit.
            float u = Math.Clamp(R / EdgeMargin, 0.35f, 1f);
            float spin = _angle;

            Vector4 main = Tinted(Color, 1f);
            Vector4 core = Tinted(Vector4.Lerp(Color, Vector4.One, 0.7f), 1f);
            Vector4 accent = Tinted(Accent, 1f);
            Vector4 pale = Vector4.Lerp(Color, Vector4.One, 0.3f);

            // Layer radii, measured inward from the outer edge (pixels).
            float rOuter = R;
            float rTickOut = R - 4f * u;
            float rArc = R - 24f * u;
            float rDash = R - 35f * u;
            float rTri = R - 40f * u;      // triangle tip radius; the base is further in

            // Glow under the arcs: wide faint strokes.
            r.DrawCircleOutline(c, rArc, Tinted(Color, 0.05f), 18f * u);
            r.DrawCircleOutline(c, rArc, Tinted(Color, 0.08f), 12f * u);
            r.DrawCircleOutline(c, rArc, Tinted(Color, 0.13f), 7f * u);

            // Thin full outer ring.
            r.DrawCircleOutline(c, rOuter, Tinted(pale, 0.9f), 1.5f);

            // Compass ticks just inside the outer ring: as many as fit, never closer than ~11 px apart.
            float tickCirc = MathF.Tau * rTickOut;
            float tickStep = TickSteps[TickSteps.Length - 1];
            foreach (float s in TickSteps)
            {
                if (tickCirc * s / 360f >= 11f)
                {
                    tickStep = s;
                    break;
                }
            }

            Vector4 tickCol = Tinted(Color, 0.8f);
            int ticks = (int)MathF.Round(360f / tickStep);
            for (int k = 0; k < ticks; k++)
            {
                float d = k * tickStep;
                float len = Near(d % 30f, 30f) ? 12f : Near(d % 10f, 10f) ? 8f : 5f;
                float a = (spin * 0.5f + YawDegrees + d) * MathF.PI / 180f;
                Vector2 dir = new Vector2(MathF.Cos(a), MathF.Sin(a));
                r.DrawLine(c + dir * (rTickOut - len * u), c + dir * rTickOut, tickCol, 1.5f);
            }

            // Four heavy arcs on the diagonals with a bright core line, each followed by one accent mark.
            // Length is about a fifth of the circle, clamped to a sensible pixel range, so a big ring has bigger
            // gaps rather than ever-longer arcs.
            float arcLen = Math.Clamp(MathF.Tau * rArc * 0.2f, 56f, 240f);
            float arcSweep = Math.Min(70f, PxToDeg(arcLen, rArc));
            float accentSweep = PxToDeg(14f * u, rArc);
            float accentGap = PxToDeg(8f * u, rArc);
            for (int i = 0; i < 4; i++)
            {
                float mid = spin + YawDegrees + i * 90f + 45f;
                float a0 = mid - arcSweep * 0.5f;
                Arc(r, c, rArc, a0, arcSweep, main, 4.5f * u);
                Arc(r, c, rArc, a0, arcSweep, core, 1.6f);
                Arc(r, c, rArc, a0 + arcSweep + accentGap, accentSweep, accent, 4f * u);
            }

            // Dashed ring, turning the other way: a fixed 10 px dash and 8 px gap, in a multiple of four so it
            // stays symmetric. Even spacing at every size.
            float dashCirc = MathF.Tau * rDash;
            int dashes = Math.Max(16, (int)MathF.Round(dashCirc / 18f / 4f) * 4);
            float dashStep = 360f / dashes;
            float dashSweep = Math.Min(dashStep * 0.6f, PxToDeg(10f * u, rDash));
            Vector4 dashCol = Tinted(Color, 0.7f);
            for (int i = 0; i < dashes; i++)
                Arc(r, c, rDash, -spin * 1.6f + YawDegrees + i * dashStep, dashSweep, dashCol, 2f);

            // Lock-on triangles at the four compass points, apex pointing in, breathing slightly.
            float breathe = 1.5f * MathF.Sin(_time * 3f);
            float height = 15f * u;
            float halfBase = height * 0.5f;
            Vector4 triCol = Tinted(pale, 1f);
            for (int i = 0; i < 4; i++)
            {
                float a = (i * 90f + YawDegrees) * MathF.PI / 180f;
                FillTriangle(r, c, a, rTri - height + breathe, height, halfBase, triCol);
            }
        }

        private static bool Near(float value, float period) =>
            value < 0.01f || MathF.Abs(value - period) < 0.01f;

        /// <summary>Angle (degrees) that spans <paramref name="px"/> pixels along a circle of the given radius.</summary>
        private static float PxToDeg(float px, float radius) => px / MathF.Max(radius, 1f) * (180f / MathF.PI);

        private Vector4 Tinted(Vector4 col, float alpha) =>
            new Vector4(col.X, col.Y, col.Z, col.W * alpha * Opacity01);

        /// <summary>Arc as a polyline of short segments (about 4 px each).</summary>
        private static void Arc(Draw2D r, Vector2 c, float radius, float startDeg, float sweepDeg, Vector4 col, float thickness)
        {
            float sweep = sweepDeg * MathF.PI / 180f;
            int segs = Math.Clamp((int)(sweep * radius / 4f), 2, 128);
            float a0 = startDeg * MathF.PI / 180f;
            Vector2 prev = c + new Vector2(MathF.Cos(a0), MathF.Sin(a0)) * radius;
            for (int i = 1; i <= segs; i++)
            {
                float a = a0 + sweep * i / segs;
                Vector2 p = c + new Vector2(MathF.Cos(a), MathF.Sin(a)) * radius;
                r.DrawLine(prev, p, col, thickness);
                prev = p;
            }
        }

        /// <summary>
        /// Solid triangle: base <paramref name="height"/> px further out along <paramref name="angle"/> than the apex
        /// at <paramref name="apex"/> px from the centre (apex points toward the centre), built from stacked strokes.
        /// </summary>
        private static void FillTriangle(Draw2D r, Vector2 c, float angle, float apex, float height, float halfBase, Vector4 col)
        {
            Vector2 dir = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            Vector2 perp = new Vector2(-dir.Y, dir.X);
            int n = Math.Max(5, (int)(height / 1.5f));
            float thick = height / n * 1.5f;
            for (int i = 0; i < n; i++)
            {
                float t = (i + 0.5f) / n;
                Vector2 mid = c + dir * (apex + height * t);
                float hw = halfBase * t;
                r.DrawLine(mid - perp * hw, mid + perp * hw, col, thick);
            }
        }
    }
}
