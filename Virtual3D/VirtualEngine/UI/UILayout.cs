using System;
using OpenTK.Mathematics;

namespace Virtual3D.UI
{
    /// <summary>
    /// Where a control sits in its parent. Anchors are 0–1 of the parent (Y down).
    /// Offsets are reference-resolution pixels and are multiplied by one uniform scale.
    /// </summary>
    public readonly struct UIPlacement
    {
        public Vector2 AnchorMin { get; init; }
        public Vector2 AnchorMax { get; init; }
        public Vector2 OffsetMin { get; init; }
        public Vector2 OffsetMax { get; init; }

        public static UIPlacement Fill { get; } = new()
        {
            AnchorMin = Vector2.Zero,
            AnchorMax = Vector2.One
        };

        /// <summary>Pin the control's top-left to <paramref name="anchor"/>. <paramref name="size"/> is in reference pixels.</summary>
        public static UIPlacement TopLeft(Vector2 anchor, Vector2 size) => new()
        {
            AnchorMin = anchor,
            AnchorMax = anchor,
            OffsetMin = Vector2.Zero,
            OffsetMax = size
        };

        /// <summary>Center the control on <paramref name="anchor"/>. <paramref name="size"/> is in reference pixels.</summary>
        public static UIPlacement Centered(Vector2 anchor, Vector2 size) => new()
        {
            AnchorMin = anchor,
            AnchorMax = anchor,
            OffsetMin = new Vector2(-size.X * 0.5f, -size.Y * 0.5f),
            OffsetMax = new Vector2(size.X * 0.5f, size.Y * 0.5f)
        };
    }

    /// <summary>
    /// Resolution layout for in-play UI. One scale keeps controls the same shape;
    /// anchors absorb the extra space when the aspect ratio changes.
    /// </summary>
    public static class UILayout
    {
        public static float UniformScale(Vector2 viewport, Vector2 reference)
        {
            float sx = viewport.X / MathF.Max(1f, reference.X);
            float sy = viewport.Y / MathF.Max(1f, reference.Y);
            return MathF.Min(sx, sy);
        }

        public static void Apply(UIControl control, UIPlacement placement, Vector2 viewport, float scale)
        {
            Vector2 space = control.Parent is UIControl parent ? parent.Size : viewport;
            float x = placement.AnchorMin.X * space.X + placement.OffsetMin.X * scale;
            float y = placement.AnchorMin.Y * space.Y + placement.OffsetMin.Y * scale;
            float right = placement.AnchorMax.X * space.X + placement.OffsetMax.X * scale;
            float bottom = placement.AnchorMax.Y * space.Y + placement.OffsetMax.Y * scale;
            control.Position = new Vector2(x, y);
            control.Size = new Vector2(MathF.Max(0f, right - x), MathF.Max(0f, bottom - y));
        }
    }
}
