using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.UI;
using Font = Virtual3D.Draw.Font;

namespace Virtual3D.Graphs
{
    /// <summary>Bezier wires + solid canvas — Logic / Material / Post default.</summary>
    public sealed class DefaultGraphVisualStyle : IGraphVisualStyle
    {
        public static readonly DefaultGraphVisualStyle Instance = new();

        public Vector4 CanvasBackground { get; set; } = new(0.2f, 0.2f, 0.25f, 1f);
        public float WireParallelSpacing { get; set; } = 18f;
        public bool WireObstacleAvoidance { get; set; } = true;

        public void DrawBackground(Draw2D renderer, Vector2 canvasSize, Vector2 viewOffset)
        {
            renderer.DrawRect(Vector2.Zero, canvasSize, CanvasBackground, null);
        }

        public WirePath Route(
            Vector2 start,
            Vector2 end,
            GraphEdgeRouter.PinSide startSide,
            GraphEdgeRouter.PinSide endSide,
            int parallelIndex,
            int parallelCount,
            IReadOnlyList<(Vector2 Min, Vector2 Max)>? obstacles)
        {
            var cubic = GraphEdgeRouter.Compute(
                start, end, startSide, endSide,
                parallelIndex, parallelCount,
                WireParallelSpacing,
                obstacles: WireObstacleAvoidance ? obstacles : null);

            var path = new WirePath();
            const int segments = 28;
            for (int i = 0; i <= segments; i++)
                path.Points.Add(cubic.PointAt(i / (float)segments));
            return path;
        }

        public void DrawWire(Draw2D renderer, WirePath path, Vector4 color, float thickness, bool selected, bool flowArrow, bool dashed = false)
        {
            if (path.Points.Count < 2) return;
            float t = selected ? thickness + 1.5f : thickness;
            Vector4 col = selected ? new Vector4(1f, 0.85f, 0.25f, 1f) : color;
            if (dashed)
                StateGraphVisualStyle.DrawDashedPolyline(renderer, path.Points, col, t);
            else
            {
                for (int i = 1; i < path.Points.Count; i++)
                    renderer.DrawLine(path.Points[i - 1], path.Points[i], col, t);
            }

            if (flowArrow)
                DrawArrow(renderer, path.Points[^1], path.EndDirection, col, t);
        }

        public void DrawWireLabel(Draw2D renderer, Font font, WirePath path, string label, Vector4? accent = null)
        {
            Vector2 mid = path.LabelPos;
            float scale = 0.65f;
            Vector2 size = font.MeasureString(label, scale);
            Vector2 pos = mid - size * 0.5f;
            renderer.DrawRect(pos - new Vector2(4, 2), size + new Vector2(8, 4), new Vector4(0.08f, 0.08f, 0.1f, 0.85f), null);
            Vector4 text = accent ?? new Vector4(0.85f, 0.88f, 0.92f, 1f);
            font.DrawString(renderer, label, pos + new Vector2(0, font.Ascent * scale), scale, text);
        }

        public bool TryDrawNode(INodeControl node, Draw2D renderer, Font? font) => false;

        internal static void DrawArrow(Draw2D renderer, Vector2 tipAt, Vector2 dir, Vector4 color, float thickness)
        {
            float arrowSize = 8f;
            Vector2 tip = tipAt - dir * 9f;
            Vector2 perp = new Vector2(-dir.Y, dir.X);
            Vector2 p1 = tip - dir * arrowSize + perp * (arrowSize * 0.6f);
            Vector2 p2 = tip - dir * arrowSize - perp * (arrowSize * 0.6f);
            renderer.DrawLine(tip, p1, color, thickness + 0.5f);
            renderer.DrawLine(tip, p2, color, thickness + 0.5f);
        }
    }
}
