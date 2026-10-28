using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.UI;
using Font = Virtual3D.Draw.Font;

namespace Virtual3D.Graphs
{
    /// <summary>
    /// Polyline wire path used by <see cref="IGraphEditor"/> (cubic samples or orthogonal waypoints).
    /// </summary>
    public sealed class WirePath
    {
        public List<Vector2> Points { get; } = new();

        public Vector2 LabelPos
        {
            get
            {
                if (Points.Count == 0) return Vector2.Zero;
                if (Points.Count == 1) return Points[0];
                // Midpoint along polyline length
                float total = 0f;
                for (int i = 1; i < Points.Count; i++)
                    total += Vector2.Distance(Points[i - 1], Points[i]);
                float half = total * 0.5f;
                float acc = 0f;
                for (int i = 1; i < Points.Count; i++)
                {
                    float seg = Vector2.Distance(Points[i - 1], Points[i]);
                    if (acc + seg >= half)
                    {
                        float t = seg > 1e-4f ? (half - acc) / seg : 0f;
                        return Vector2.Lerp(Points[i - 1], Points[i], t);
                    }
                    acc += seg;
                }
                return Points[^1];
            }
        }

        public Vector2 PointAt(float t)
        {
            if (Points.Count == 0) return Vector2.Zero;
            if (Points.Count == 1) return Points[0];
            t = MathHelper.Clamp(t, 0f, 1f);
            float total = 0f;
            for (int i = 1; i < Points.Count; i++)
                total += Vector2.Distance(Points[i - 1], Points[i]);
            if (total < 1e-4f) return Points[0];
            float target = t * total;
            float acc = 0f;
            for (int i = 1; i < Points.Count; i++)
            {
                float seg = Vector2.Distance(Points[i - 1], Points[i]);
                if (acc + seg >= target)
                {
                    float u = seg > 1e-4f ? (target - acc) / seg : 0f;
                    return Vector2.Lerp(Points[i - 1], Points[i], u);
                }
                acc += seg;
            }
            return Points[^1];
        }

        public Vector2 EndDirection
        {
            get
            {
                if (Points.Count < 2) return new Vector2(1, 0);
                Vector2 d = Points[^1] - Points[^2];
                return d.LengthSquared > 1e-6f ? d.Normalized() : new Vector2(1, 0);
            }
        }
    }

    /// <summary>
    /// Per-domain look for <see cref="IGraphEditor"/> — Logic/Material keep bezier;
    /// State machines plug in orthogonal routing + themed chrome.
    /// </summary>
    public interface IGraphVisualStyle
    {
        Vector4 CanvasBackground { get; }
        float WireParallelSpacing { get; }
        bool WireObstacleAvoidance { get; }

        void DrawBackground(Draw2D renderer, Vector2 canvasSize, Vector2 viewOffset);

        WirePath Route(
            Vector2 start,
            Vector2 end,
            GraphEdgeRouter.PinSide startSide,
            GraphEdgeRouter.PinSide endSide,
            int parallelIndex,
            int parallelCount,
            IReadOnlyList<(Vector2 Min, Vector2 Max)>? obstacles);

        void DrawWire(
            Draw2D renderer,
            WirePath path,
            Vector4 color,
            float thickness,
            bool selected,
            bool flowArrow,
            bool dashed = false);

        void DrawWireLabel(Draw2D renderer, Font font, WirePath path, string label, Vector4? accent = null);

        /// <summary>Optional full custom node chrome. Return true if drawn (skips default INodeControl body).</summary>
        bool TryDrawNode(INodeControl node, Draw2D renderer, Font? font);
    }
}
