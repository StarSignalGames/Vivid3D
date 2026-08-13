using Virtual3D.World;
using OpenTK.Mathematics;
using System;

namespace VirtualEditor.Gizmos
{
    /// <summary>
    /// Screen-space gizmo hit testing. Projects handles to the viewport and picks the
    /// closest axis within a pixel tolerance — the same approach used by Unity Handles,
    /// Blender gizmo.test_select, and Our Machinery's gizmo repair notes.
    /// </summary>
    public static class GizmoPicker
    {
        public const float VisualThickness = 0.016f;

        /// <summary>Thin shaft used by the translate gizmo mesh (picking is screen-space).</summary>
        public const float TranslateShaftThickness = 0.009f;

        public const float PlaneCornerMin = 0.22f;
        public const float PlaneCornerMax = 0.38f;

        public const float AxisHitRadiusPx = 14f;
        public const float RingHitRadiusPx = 12f;
        public const float PlaneHitRadiusPx = 16f;

        public static Vector2 ProjectToScreen(Vector3 worldPos, CameraComponent camera, Vector2 viewportSize)
        {
            Matrix4 view = camera.GetViewMatrix();
            Matrix4 proj = camera.GetProjectionMatrix();
            Vector4 clip = new Vector4(worldPos, 1.0f) * view * proj;
            if (clip.W <= 0f) return Vector2.Zero;
            Vector3 ndc = clip.Xyz / clip.W;
            return new Vector2(
                (ndc.X + 1f) * 0.5f * viewportSize.X,
                (1f - ndc.Y) * 0.5f * viewportSize.Y);
        }

        public static float DistancePointToSegment2D(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float lenSq = ab.LengthSquared;
            if (lenSq < 1e-6f)
                return (p - a).Length;

            float t = Math.Clamp(Vector2.Dot(p - a, ab) / lenSq, 0f, 1f);
            Vector2 closest = a + ab * t;
            return (p - closest).Length;
        }

        public static bool TryPickTranslateAxis(
            Vector2 mousePos,
            GraphNode rootNode,
            CameraComponent camera,
            Vector2 viewportSize,
            float axisLengthScale,
            bool includePlanes,
            out string? axis)
        {
            axis = null;
            Vector3 origin = rootNode.WorldPosition;
            float scale = rootNode.LocalScale.X;
            float axisLength = scale * axisLengthScale;

            Vector3 axisX = rootNode.WorldMatrix.Row0.Xyz.Normalized();
            Vector3 axisY = rootNode.WorldMatrix.Row1.Xyz.Normalized();
            Vector3 axisZ = rootNode.WorldMatrix.Row2.Xyz.Normalized();

            string? bestAxis = null;
            float bestDist = AxisHitRadiusPx;

            void TestLine(string name, Vector3 dir, float length)
            {
                Vector2 a = ProjectToScreen(origin, camera, viewportSize);
                Vector2 b = ProjectToScreen(origin + dir * length, camera, viewportSize);
                if (a == Vector2.Zero || b == Vector2.Zero) return;

                float d = DistancePointToSegment2D(mousePos, a, b);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestAxis = name;
                }
            }

            TestLine("X", axisX, axisLength);
            TestLine("Y", axisY, axisLength);
            TestLine("Z", axisZ, axisLength);

            if (includePlanes)
            {
                float planeDist = PlaneHitRadiusPx;
                string? bestPlane = null;

                void TestPlane(string name, Vector3 cornerA, Vector3 cornerB, Vector3 cornerC)
                {
                    Vector2 sa = ProjectToScreen(origin + cornerA * scale, camera, viewportSize);
                    Vector2 sb = ProjectToScreen(origin + cornerB * scale, camera, viewportSize);
                    Vector2 sc = ProjectToScreen(origin + cornerC * scale, camera, viewportSize);
                    if (sa == Vector2.Zero || sb == Vector2.Zero || sc == Vector2.Zero) return;

                    float d1 = DistancePointToSegment2D(mousePos, sa, sb);
                    float d2 = DistancePointToSegment2D(mousePos, sb, sc);
                    float d = Math.Min(d1, d2);
                    if (d < planeDist)
                    {
                        planeDist = d;
                        bestPlane = name;
                    }
                }

                const float min = PlaneCornerMin;
                const float max = PlaneCornerMax;
                TestPlane("XY", new Vector3(min, min, 0), new Vector3(max, min, 0), new Vector3(max, max, 0));
                TestPlane("YZ", new Vector3(0, min, min), new Vector3(0, max, min), new Vector3(0, max, max));
                TestPlane("XZ", new Vector3(min, 0, min), new Vector3(max, 0, min), new Vector3(max, 0, max));

                if (bestPlane != null && (bestAxis == null || planeDist <= bestDist))
                {
                    axis = bestPlane;
                    return true;
                }
            }

            axis = bestAxis;
            return bestAxis != null;
        }

        public static bool TryPickRotateAxis(
            Vector2 mousePos,
            GraphNode rootNode,
            CameraComponent camera,
            Vector2 viewportSize,
            float radiusScale,
            float arcRadians,
            out string? axis,
            int arcLineSegments = 0)
        {
            axis = null;
            Vector3 center = rootNode.WorldPosition;
            float radius = Math.Max(rootNode.LocalScale.X * radiusScale, 0.001f);

            Vector3 uX = rootNode.WorldMatrix.Row1.Xyz.Normalized();
            Vector3 vX = rootNode.WorldMatrix.Row2.Xyz.Normalized();
            Vector3 uY = rootNode.WorldMatrix.Row0.Xyz.Normalized();
            Vector3 vY = rootNode.WorldMatrix.Row2.Xyz.Normalized();
            Vector3 uZ = rootNode.WorldMatrix.Row0.Xyz.Normalized();
            Vector3 vZ = rootNode.WorldMatrix.Row1.Xyz.Normalized();

            string? bestAxis = null;
            float bestDist = RingHitRadiusPx;
            int segments = arcLineSegments > 0
                ? arcLineSegments
                : Math.Max(4, (int)(MathF.Abs(arcRadians) / (MathF.PI * 2f) * GizmoVisualStyle.OmniIdleArcRingSegments));

            void TestRing(string name, Vector3 u, Vector3 v)
            {
                if (segments < 2) return;

                Vector3 prevPoint = center + u * radius;
                Vector2 prevScreen = ProjectToScreen(prevPoint, camera, viewportSize);

                for (int i = 1; i <= segments; i++)
                {
                    float theta = arcRadians * i / segments;
                    Vector3 point = center + (u * MathF.Cos(theta) + v * MathF.Sin(theta)) * radius;
                    Vector2 screen = ProjectToScreen(point, camera, viewportSize);
                    if (prevScreen == Vector2.Zero || screen == Vector2.Zero)
                    {
                        prevScreen = screen;
                        continue;
                    }

                    float d = DistancePointToSegment2D(mousePos, prevScreen, screen);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        bestAxis = name;
                    }

                    prevScreen = screen;
                }
            }

            TestRing("X", uX, vX);
            TestRing("Y", uY, vY);
            TestRing("Z", uZ, vZ);

            axis = bestAxis;
            return bestAxis != null;
        }
    }
}
