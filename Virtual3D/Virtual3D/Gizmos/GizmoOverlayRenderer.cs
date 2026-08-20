using Virtual3D.World;
using Virtual3D.Draw;
using OpenTK.Mathematics;
using System;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.Gizmos
{
    /// <summary>
    /// UE-style in-viewport transform feedback: swept arcs, axis lines, and floating values — no HUD panels.
    /// </summary>
    public static class GizmoOverlayRenderer
    {
        private static readonly Vector4 LabelColor = new Vector4(1f, 1f, 1f, 1f);
        /// <summary>Displacement arrow while translating — not axis-colored (Y guides are already green).</summary>
        public static readonly Vector4 TranslateDeltaColor = new Vector4(0.86f, 0.86f, 0.90f, 1f);

        public static Vector4 AxisColor(string axisLabel)
        {
            if (axisLabel.StartsWith("X", StringComparison.Ordinal))
                return new Vector4(1.0f, 0.25f, 0.25f, 1f);
            if (axisLabel.StartsWith("Y", StringComparison.Ordinal))
                return new Vector4(0.25f, 1.0f, 0.35f, 1f);
            if (axisLabel.StartsWith("Z", StringComparison.Ordinal))
                return new Vector4(0.3f, 0.55f, 1.0f, 1f);
            return new Vector4(0.95f, 0.85f, 0.2f, 1f);
        }

        public static void Draw(
            Draw2D renderer,
            Font? font,
            CameraComponent camera,
            Vector2 viewportSize,
            float titleHeight,
            GizmoDragVisual visual)
        {
            if (!visual.IsActive || visual.Kind == GizmoDragKind.None)
                return;

            if (visual.Kind == GizmoDragKind.Translate)
                DrawTranslate(renderer, font, camera, viewportSize, titleHeight, visual);
            else if (visual.Kind == GizmoDragKind.Rotate)
                DrawRotate(renderer, font, camera, viewportSize, titleHeight, visual);
        }

        private static void DrawTranslate(
            Draw2D renderer,
            Font? font,
            CameraComponent camera,
            Vector2 viewportSize,
            float titleHeight,
            GizmoDragVisual visual)
        {
            Vector2 start = Project(visual.WorldStart, camera, viewportSize, titleHeight);
            Vector2 end = Project(visual.WorldEnd, camera, viewportSize, titleHeight);
            if (start == Vector2.Zero || end == Vector2.Zero) return;

            Vector4 core = visual.Color;
            Vector4 glow = core with { W = 0.35f };

            DrawThickLine(renderer, start, end, glow, 7f);
            DrawThickLine(renderer, start, end, core, 2.5f);
            DrawAxisTick(renderer, start, end, core with { W = 0.55f }, 7f);
            DrawAxisTick(renderer, end, start, core, 9f);
            DrawArrowHead(renderer, start, end, core);

            if (visual.StepMode)
            {
                Vector3 delta = visual.WorldEnd - visual.WorldStart;
                float len = delta.Length;
                if (len > 1e-4f && GizmoGlobals.TranslateStepDegrees > 0f)
                {
                    Vector3 dir = delta / len;
                    int tickCount = (int)MathF.Floor(len / GizmoGlobals.TranslateStepDegrees);
                    for (int i = 1; i <= tickCount; i++)
                    {
                        Vector3 worldTick = visual.WorldStart + dir * (GizmoGlobals.TranslateStepDegrees * i);
                        Vector2 tickScreen = Project(worldTick, camera, viewportSize, titleHeight);
                        if (tickScreen != Vector2.Zero)
                            DrawAxisTick(renderer, tickScreen, end - start, core with { W = 0.7f }, 5f);
                    }
                }
            }

            Vector2 mid = (start + end) * 0.5f;
            Vector2 lineDir = end - start;
            if (lineDir.LengthSquared > 1e-4f)
            {
                Vector2 normal = new Vector2(-lineDir.Y, lineDir.X).Normalized();
                mid += normal * 14f;
            }

            DrawFloatingLabel(renderer, font, mid, visual.ValueText, LabelColor);
        }

        private static void DrawRotate(
            Draw2D renderer,
            Font? font,
            CameraComponent camera,
            Vector2 viewportSize,
            float titleHeight,
            GizmoDragVisual visual)
        {
            if (visual.ArcRadius <= 0f) return;

            Vector3 center = visual.WorldStart;
            Vector3 u = visual.ArcBasisU.Normalized();
            Vector3 v = visual.ArcBasisV.Normalized();
            float radius = visual.ArcRadius;
            float angle = visual.Value;

            float labelAngle = MathF.Abs(angle) > 1e-4f ? angle * 0.5f : 0f;
            Vector3 labelWorld = center + (u * MathF.Cos(labelAngle) + v * MathF.Sin(labelAngle)) * (radius * 0.93f * 1.08f);
            Vector2 labelPos = Project(labelWorld, camera, viewportSize, titleHeight);
            if (labelPos == Vector2.Zero)
            {
                Vector2 startScreen = Project(center + u * radius, camera, viewportSize, titleHeight);
                if (startScreen != Vector2.Zero)
                    labelPos = startScreen + new Vector2(12f, -12f);
            }

            DrawFloatingLabel(renderer, font, labelPos, visual.ValueText, LabelColor);
        }

        private static void DrawWorldArc(
            Draw2D renderer,
            CameraComponent camera,
            Vector2 viewportSize,
            float titleHeight,
            Vector3 center,
            Vector3 u,
            Vector3 v,
            float radius,
            float startAngle,
            float endAngle,
            Vector4 color,
            float thickness,
            int segments)
        {
            if (segments < 2 || MathF.Abs(endAngle - startAngle) < 1e-5f) return;

            Vector2 prev = Vector2.Zero;
            bool hasPrev = false;

            for (int i = 0; i <= segments; i++)
            {
                float t = startAngle + (endAngle - startAngle) * i / segments;
                Vector3 point = center + (u * MathF.Cos(t) + v * MathF.Sin(t)) * radius;
                Vector2 screen = Project(point, camera, viewportSize, titleHeight);
                if (screen == Vector2.Zero) continue;

                if (hasPrev)
                    DrawThickLine(renderer, prev, screen, color, thickness);

                prev = screen;
                hasPrev = true;
            }
        }

        private static void DrawFloatingLabel(Draw2D renderer, Font? font, Vector2 pos, string text, Vector4 color)
        {
            if (font == null || string.IsNullOrEmpty(text)) return;

            const float scale = 1.3f;
            Vector2 size = font.MeasureString(text, scale);
            pos -= new Vector2(size.X * 0.5f, size.Y * 0.5f);

            Vector4 shadow = new Vector4(0f, 0f, 0f, 0.9f);
            font.DrawString(renderer, text, pos + new Vector2(1.5f, 1.5f), scale, shadow);
            font.DrawString(renderer, text, pos, scale, color);
        }

        private static void DrawAxisTick(Draw2D renderer, Vector2 at, Vector2 along, Vector4 color, float halfLength)
        {
            if (along.LengthSquared < 1e-4f) return;
            Vector2 tangent = along.Normalized();
            Vector2 normal = new Vector2(-tangent.Y, tangent.X);
            DrawThickLine(renderer, at - normal * halfLength, at + normal * halfLength, color, 1.5f);
        }

        private static void DrawArrowHead(Draw2D renderer, Vector2 from, Vector2 to, Vector4 color)
        {
            Vector2 dir = to - from;
            if (dir.LengthSquared < 1e-4f) return;
            dir = dir.Normalized();
            Vector2 wing = new Vector2(-dir.Y, dir.X);
            Vector2 tip = to;
            Vector2 basePoint = tip - dir * 10f;
            DrawThickLine(renderer, tip, basePoint + wing * 5f, color, 2f);
            DrawThickLine(renderer, tip, basePoint - wing * 5f, color, 2f);
        }

        private static void DrawEndpoint(Draw2D renderer, Vector2 center, Vector4 color, float radius)
        {
            renderer.DrawRect(center - new Vector2(radius), new Vector2(radius * 2f), color with { W = color.W * 0.35f }, null);
            renderer.DrawRect(center - new Vector2(radius * 0.55f), new Vector2(radius * 1.1f), color, null);
        }

        private static void DrawThickLine(Draw2D renderer, Vector2 a, Vector2 b, Vector4 color, float thickness)
        {
            Vector2 dir = b - a;
            if (dir.LengthSquared < 1e-4f) return;
            renderer.DrawLine(a, b, color, thickness);
        }

        private static Vector2 Project(Vector3 worldPos, CameraComponent camera, Vector2 viewportSize, float titleHeight)
        {
            Vector2 screen = GizmoPicker.ProjectToScreen(worldPos, camera, viewportSize);
            if (screen == Vector2.Zero) return Vector2.Zero;
            return screen + new Vector2(0, titleHeight);
        }
    }
}
