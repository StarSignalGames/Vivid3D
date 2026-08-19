using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Draw;

namespace VirtualEditor.Gizmos
{
    /// <summary>Shared outer-outline / inner-fill styling for editor gizmos.</summary>
    public static class GizmoVisualStyle
    {
        public static readonly Vector4 InnerFill = new(0.55f, 0.78f, 1.00f, 0.50f);

        public static readonly Vector4 AxisXOutline = new(0.96f, 0.26f, 0.22f, 1.0f);
        public static readonly Vector4 AxisYOutline = new(0.26f, 0.92f, 0.30f, 1.0f);
        public static readonly Vector4 AxisZOutline = new(0.24f, 0.50f, 0.96f, 1.0f);

        public const float OuterThickness = 0.014f;
        public const float InnerThickness = 0.009f;
        public const float IdleOuterThickness = OuterThickness * 1.25f;
        public const float IdleInnerThickness = InnerThickness * 1.25f;
        public const float InteractiveOuterThickness = OuterThickness * 2f * 1.25f;
        public const float InteractiveInnerThickness = InnerThickness * 2f * 1.25f;
        public const float DefaultRotateNotchDegrees = 5f;
        public const float RingRadius = 0.82f;
        /// <summary>Omni idle rotate arc radius — meets axis cubes at head start.</summary>
        public const float OmniIdleRingRadius = 0.70f;
        public const float OmniIdleArcRadians = MathF.PI * 0.5f;
        public const int OmniIdleArcRingSegments = 64;
        public const float OmniArcMarkerRadius = 0.035f;
        public const float OmniAxisCubeHalfSize = 0.022f;
        public static readonly Vector4 OmniCenterColor = new(0.70f, 0.70f, 0.70f, 1.0f);

        /// <summary>Local forward (-Z) indicator for lights and oriented objects.</summary>
        public static readonly Vector4 ForwardOutlineColor = new(1.00f, 0.90f, 0.15f, 1.0f);
        public const float ForwardIndicatorLength = 0.92f;
        public const float ForwardOuterThickness = 0.024f;
        public const float ForwardInnerThickness = 0.015f;

        public static float GetRotateNotchStepDegrees(bool stepMode) =>
            stepMode && GizmoGlobals.RotateStepDegrees > 0f
                ? GizmoGlobals.RotateStepDegrees
                : DefaultRotateNotchDegrees;

        /// <summary>
        /// Ring used while dragging: dim full loop, bright swept segment, and degree notches.
        /// </summary>
        public static Mesh CreateInteractiveRing(
            Vector4 outlineColor,
            float sweepStartRad,
            float sweepRad,
            float notchStepDeg,
            float radius = RingRadius,
            int ringSegments = 64)
        {
            var vertices = new List<Vertex>();
            var indices = new List<uint>();

            Vector4 dimOutline = outlineColor with { W = 0.32f };
            Vector4 dimInner = InnerFill with { W = 0.18f };
            Vector4 brightInner = InnerFill with { W = 0.62f };
            Vector4 notchColor = outlineColor with { W = 0.85f };
            Vector4 pointerColor = outlineColor with { W = 1.0f };

            AppendRingLoop(vertices, indices, radius, ringSegments, InteractiveOuterThickness, dimOutline);
            AppendRingLoop(vertices, indices, radius, ringSegments, InteractiveInnerThickness, dimInner);

            if (MathF.Abs(sweepRad) > 1e-4f)
            {
                float sweepEnd = sweepStartRad + sweepRad;
                AppendRingArc(vertices, indices, radius, ringSegments, sweepStartRad, sweepEnd, InteractiveOuterThickness * 1.12f, outlineColor);
                AppendRingArc(vertices, indices, radius, ringSegments, sweepStartRad, sweepEnd, InteractiveInnerThickness * 1.05f, brightInner);
                AppendRingNotchLine(vertices, indices, radius, sweepEnd, InteractiveInnerThickness * 0.325f, pointerColor);
            }

            AppendRotationNotches(vertices, indices, radius, notchStepDeg, sweepStartRad, notchColor);

            var mesh = new Mesh(vertices.ToArray(), indices.ToArray());
            mesh.IsInteractive = true;
            return mesh;
        }

        private static Vector3 RingPoint(float radius, float angleRad) =>
            new Vector3(MathF.Cos(angleRad) * radius, MathF.Sin(angleRad) * radius, 0);

        private static void AppendRingArc(
            List<Vertex> vertices,
            List<uint> indices,
            float radius,
            int ringSegments,
            float startRad,
            float endRad,
            float thickness,
            Vector4 color)
        {
            float span = endRad - startRad;
            if (MathF.Abs(span) < 1e-5f) return;

            int segs = Math.Max(4, (int)(MathF.Abs(span) / (MathF.PI * 2f) * ringSegments));
            Vector3 prev = RingPoint(radius, startRad);
            for (int i = 1; i <= segs; i++)
            {
                float t = (float)i / segs;
                float angle = startRad + span * t;
                Vector3 p = RingPoint(radius, angle);
                AddSegment(prev, p, thickness, color, vertices, indices);
                prev = p;
            }
        }

        private static void AppendRotationNotches(
            List<Vertex> vertices,
            List<uint> indices,
            float radius,
            float notchStepDeg,
            float notchOriginRad,
            Vector4 color)
        {
            if (notchStepDeg <= 1e-3f) return;

            float stepRad = MathHelper.DegreesToRadians(notchStepDeg);
            int count = Math.Max(2, (int)MathF.Round(360f / notchStepDeg));
            float lineThickness = InteractiveInnerThickness * 0.225f;

            // Snap/visual ticks are spaced from drag start: ±step, ±2*step, … (not at 0).
            for (int i = 1; i < count; i++)
            {
                float angle = notchOriginRad + i * stepRad;
                AppendRingNotchLine(vertices, indices, radius, angle, lineThickness, color);
            }
        }

        /// <summary>Radial tick from the inner to outer edge of the interactive ring band.</summary>
        private static void AppendRingNotchLine(
            List<Vertex> vertices,
            List<uint> indices,
            float radius,
            float angleRad,
            float lineThickness,
            Vector4 color)
        {
            float innerR = radius - InteractiveOuterThickness;
            float outerR = radius + InteractiveOuterThickness;
            Vector3 dir = RingPoint(1f, angleRad);
            AddSegment(
                dir * innerR,
                dir * outerR,
                lineThickness,
                color,
                vertices,
                indices);
        }

        public static void AddSegment(
            Vector3 a,
            Vector3 b,
            float thickness,
            Vector4 color,
            List<Vertex> vertices,
            List<uint> indices)
        {
            Vector3 dir = b - a;
            float len = dir.Length;
            if (len < 0.0001f) return;
            dir.Normalize();

            Vector3 u = Math.Abs(dir.X) < 0.9f
                ? Vector3.Cross(dir, Vector3.UnitX).Normalized()
                : Vector3.Cross(dir, Vector3.UnitY).Normalized();
            Vector3 v = Vector3.Cross(dir, u).Normalized();

            float r = thickness;
            Vector3[] pos =
            {
                a - u * r - v * r,
                a + u * r - v * r,
                a + u * r + v * r,
                a - u * r + v * r,
                b - u * r - v * r,
                b + u * r - v * r,
                b + u * r + v * r,
                b - u * r + v * r
            };

            int[][] faces =
            {
                new[] { 0, 1, 5, 4 },
                new[] { 1, 2, 6, 5 },
                new[] { 2, 3, 7, 6 },
                new[] { 3, 0, 4, 7 },
                new[] { 3, 2, 1, 0 },
                new[] { 4, 5, 6, 7 }
            };

            Vector3[] faceNormals =
            {
                -v,
                u,
                v,
                -u,
                -dir,
                dir
            };

            for (int f = 0; f < 6; f++)
            {
                uint baseIdx = (uint)vertices.Count;
                Vector3 n = faceNormals[f];
                indices.Add(baseIdx); indices.Add(baseIdx + 1); indices.Add(baseIdx + 2);
                indices.Add(baseIdx); indices.Add(baseIdx + 2); indices.Add(baseIdx + 3);

                vertices.Add(new Vertex(pos[faces[f][0]], n, Vector2.Zero, Vector3.UnitX, color));
                vertices.Add(new Vertex(pos[faces[f][1]], n, Vector2.Zero, Vector3.UnitX, color));
                vertices.Add(new Vertex(pos[faces[f][2]], n, Vector2.Zero, Vector3.UnitX, color));
                vertices.Add(new Vertex(pos[faces[f][3]], n, Vector2.Zero, Vector3.UnitX, color));
            }
        }

        /// <summary>Full ring with opaque outer rail and translucent inner core.</summary>
        public static Mesh CreateRing(Vector4 outlineColor, float radius = RingRadius, int segments = 64)
        {
            var vertices = new List<Vertex>();
            var indices = new List<uint>();

            AppendRingLoop(vertices, indices, radius, segments, OuterThickness, outlineColor);
            AppendRingLoop(vertices, indices, radius, segments, InnerThickness, InnerFill);

            return new Mesh(vertices.ToArray(), indices.ToArray());
        }

        /// <summary>Idle rotate gizmo ring — same radius as drag ring, 25% wider band.</summary>
        public static Mesh CreateIdleRing(Vector4 outlineColor, float radius = RingRadius, int segments = 64)
        {
            var vertices = new List<Vertex>();
            var indices = new List<uint>();

            AppendRingLoop(vertices, indices, radius, segments, IdleOuterThickness, outlineColor);
            AppendRingLoop(vertices, indices, radius, segments, IdleInnerThickness, InnerFill);

            return new Mesh(vertices.ToArray(), indices.ToArray());
        }

        /// <summary>Omni idle rotate handle: smooth quarter arc between adjacent axis cubes.</summary>
        public static Mesh CreateOmniIdleQuarterRing(Vector4 outlineColor, string plane)
        {
            var vertices = new List<Vertex>();
            var indices = new List<uint>();
            float radius = OmniIdleRingRadius;

            AppendPlanarRingArc(vertices, indices, plane, radius, OmniIdleArcRingSegments, 0f, OmniIdleArcRadians, IdleOuterThickness, outlineColor);
            AppendPlanarRingArc(vertices, indices, plane, radius, OmniIdleArcRingSegments, 0f, OmniIdleArcRadians, IdleInnerThickness, InnerFill);

            Vector3 mid = OmniArcPoint(radius, OmniIdleArcRadians * 0.5f, plane);
            AppendLowPolySphere(mid, OmniArcMarkerRadius, outlineColor, vertices, indices);

            return new Mesh(vertices.ToArray(), indices.ToArray());
        }

        private static Vector3 OmniArcPoint(float radius, float angleRad, string plane)
        {
            float c = MathF.Cos(angleRad);
            float s = MathF.Sin(angleRad);
            return plane switch
            {
                "XY" => new Vector3(c * radius, s * radius, 0),
                "YZ" => new Vector3(0, c * radius, s * radius),
                "XZ" => new Vector3(c * radius, 0, s * radius),
                _ => new Vector3(c * radius, s * radius, 0)
            };
        }

        private static void AppendPlanarRingArc(
            List<Vertex> vertices,
            List<uint> indices,
            string plane,
            float radius,
            int ringSegments,
            float startRad,
            float endRad,
            float thickness,
            Vector4 color)
        {
            float span = endRad - startRad;
            if (MathF.Abs(span) < 1e-5f) return;

            int segs = Math.Max(4, (int)(MathF.Abs(span) / (MathF.PI * 2f) * ringSegments));
            Vector3 prev = OmniArcPoint(radius, startRad, plane);
            for (int i = 1; i <= segs; i++)
            {
                float t = (float)i / segs;
                float angle = startRad + span * t;
                Vector3 p = OmniArcPoint(radius, angle, plane);
                AddSegment(prev, p, thickness, color, vertices, indices);
                prev = p;
            }
        }

        /// <summary>Translate arrow with axis cube at head start (omni layout).</summary>
        public static Mesh CreateOmniTranslateArrow(Vector4 outlineColor)
        {
            var vertices = new List<Vertex>();
            var indices = new List<uint>();

            Vector3 shaftStart = Vector3.Zero;
            Vector3 shaftEnd = new Vector3(0, TranslateHeadStart, 0);

            AddSegment(shaftStart, shaftEnd, OuterThickness, outlineColor, vertices, indices);
            AppendPyramid(BuildTranslatePyramid(TranslateHeadStart, TranslateHeadEnd, TranslateHeadOuterRadius), outlineColor, vertices, indices);

            AddSegment(shaftStart, shaftEnd, InnerThickness, InnerFill, vertices, indices);
            AppendPyramid(BuildTranslatePyramid(TranslateHeadStart + 0.02f, TranslateHeadEnd - 0.03f, TranslateHeadInnerRadius), InnerFill, vertices, indices);

            AppendSolidCube(new Vector3(0, TranslateHeadStart, 0), OmniAxisCubeHalfSize, outlineColor, vertices, indices);

            return new Mesh(vertices.ToArray(), indices.ToArray());
        }

        public static Mesh CreateOmniCenterSphere() =>
            CreateLowPolySphereMesh(Vector3.Zero, OmniArcMarkerRadius, OmniCenterColor);

        /// <summary>Thick dual-layer line from gizmo centre along local -Z (object forward).</summary>
        public static Mesh CreateForwardIndicator()
        {
            var vertices = new List<Vertex>();
            var indices = new List<uint>();

            Vector3 start = Vector3.Zero;
            Vector3 end = new Vector3(0f, 0f, -ForwardIndicatorLength);

            AddSegment(start, end, ForwardOuterThickness, ForwardOutlineColor, vertices, indices);
            AddSegment(start, end, ForwardInnerThickness, InnerFill, vertices, indices);

            return new Mesh(vertices.ToArray(), indices.ToArray());
        }

        public static Mesh CreateScaleHandle(Vector4 outlineColor)
        {
            var vertices = new List<Vertex>();
            var indices = new List<uint>();

            Vector3 shaftStart = Vector3.Zero;
            Vector3 shaftEnd = new Vector3(0, TranslateHeadStart, 0);
            AddSegment(shaftStart, shaftEnd, OuterThickness, outlineColor, vertices, indices);
            AddSegment(shaftStart, shaftEnd, InnerThickness, InnerFill, vertices, indices);
            AppendSolidCube(new Vector3(0, TranslateHeadEnd, 0), OmniAxisCubeHalfSize * 1.65f, outlineColor, vertices, indices);
            return new Mesh(vertices.ToArray(), indices.ToArray());
        }

        public static Mesh CreateScaleUniformHandle()
        {
            var vertices = new List<Vertex>();
            var indices = new List<uint>();
            AppendSolidCube(Vector3.Zero, OmniAxisCubeHalfSize * 1.9f, OmniCenterColor, vertices, indices);
            return new Mesh(vertices.ToArray(), indices.ToArray());
        }

        public static Mesh CreateLowPolySphereMesh(Vector3 center, float radius, Vector4 color)
        {
            var vertices = new List<Vertex>();
            var indices = new List<uint>();
            AppendLowPolySphere(center, radius, color, vertices, indices);
            return new Mesh(vertices.ToArray(), indices.ToArray());
        }

        private static void AppendSolidCube(
            Vector3 center,
            float halfSize,
            Vector4 color,
            List<Vertex> vertices,
            List<uint> indices)
        {
            Vector3[] pos =
            {
                center + new Vector3(-halfSize, -halfSize, -halfSize),
                center + new Vector3(halfSize, -halfSize, -halfSize),
                center + new Vector3(halfSize, -halfSize, halfSize),
                center + new Vector3(-halfSize, -halfSize, halfSize),
                center + new Vector3(-halfSize, halfSize, -halfSize),
                center + new Vector3(halfSize, halfSize, -halfSize),
                center + new Vector3(halfSize, halfSize, halfSize),
                center + new Vector3(-halfSize, halfSize, halfSize)
            };

            int[][] faces =
            {
                new[] { 0, 1, 5, 4 },
                new[] { 1, 2, 6, 5 },
                new[] { 2, 3, 7, 6 },
                new[] { 3, 0, 4, 7 },
                new[] { 3, 2, 1, 0 },
                new[] { 4, 5, 6, 7 }
            };

            Vector3[] normals =
            {
                new Vector3(0, 0, -1),
                new Vector3(1, 0, 0),
                new Vector3(0, 0, 1),
                new Vector3(-1, 0, 0),
                new Vector3(0, -1, 0),
                new Vector3(0, 1, 0)
            };

            for (int f = 0; f < 6; f++)
            {
                uint baseIdx = (uint)vertices.Count;
                Vector3 n = normals[f];
                indices.Add(baseIdx); indices.Add(baseIdx + 1); indices.Add(baseIdx + 2);
                indices.Add(baseIdx); indices.Add(baseIdx + 2); indices.Add(baseIdx + 3);
                for (int i = 0; i < 4; i++)
                    vertices.Add(new Vertex(pos[faces[f][i]], n, Vector2.Zero, Vector3.UnitX, color));
            }
        }

        private static void AppendLowPolySphere(
            Vector3 center,
            float radius,
            Vector4 color,
            List<Vertex> vertices,
            List<uint> indices)
        {
            uint baseIdx = (uint)vertices.Count;

            Vector3 v0 = center + Vector3.UnitY * radius;
            Vector3 v1 = center - Vector3.UnitY * radius;
            Vector3 v2 = center + Vector3.UnitX * radius;
            Vector3 v3 = center - Vector3.UnitX * radius;
            Vector3 v4 = center + Vector3.UnitZ * radius;
            Vector3 v5 = center - Vector3.UnitZ * radius;

            vertices.Add(new Vertex(v0, Vector3.UnitY, Vector2.Zero, Vector3.UnitX, color));
            vertices.Add(new Vertex(v1, -Vector3.UnitY, Vector2.Zero, Vector3.UnitX, color));
            vertices.Add(new Vertex(v2, Vector3.UnitX, Vector2.Zero, Vector3.UnitX, color));
            vertices.Add(new Vertex(v3, -Vector3.UnitX, Vector2.Zero, Vector3.UnitX, color));
            vertices.Add(new Vertex(v4, Vector3.UnitZ, Vector2.Zero, Vector3.UnitX, color));
            vertices.Add(new Vertex(v5, -Vector3.UnitZ, Vector2.Zero, Vector3.UnitX, color));

            void AddFace(uint a, uint b, uint c)
            {
                indices.Add(baseIdx + a);
                indices.Add(baseIdx + b);
                indices.Add(baseIdx + c);
            }

            AddFace(0, 2, 4);
            AddFace(0, 4, 3);
            AddFace(0, 3, 5);
            AddFace(0, 5, 2);
            AddFace(1, 4, 2);
            AddFace(1, 3, 4);
            AddFace(1, 5, 3);
            AddFace(1, 2, 5);
        }

        private const float TranslateHeadStart = 0.70f;
        private const float TranslateHeadEnd = 1.0f;
        private const float TranslateHeadOuterRadius = 0.026f;
        private const float TranslateHeadInnerRadius = 0.016f;

        /// <summary>Dual-layer translate axis arrow (+Y local shaft).</summary>
        public static Mesh CreateTranslateArrow(Vector4 outlineColor)
        {
            var vertices = new List<Vertex>();
            var indices = new List<uint>();

            Vector3 shaftStart = Vector3.Zero;
            Vector3 shaftEnd = new Vector3(0, TranslateHeadStart, 0);

            AddSegment(shaftStart, shaftEnd, OuterThickness, outlineColor, vertices, indices);
            AppendPyramid(BuildTranslatePyramid(TranslateHeadStart, TranslateHeadEnd, TranslateHeadOuterRadius), outlineColor, vertices, indices);

            AddSegment(shaftStart, shaftEnd, InnerThickness, InnerFill, vertices, indices);
            AppendPyramid(BuildTranslatePyramid(TranslateHeadStart + 0.02f, TranslateHeadEnd - 0.03f, TranslateHeadInnerRadius), InnerFill, vertices, indices);

            return new Mesh(vertices.ToArray(), indices.ToArray());
        }

        private static Vector3[] BuildTranslatePyramid(float baseY, float tipY, float radius) =>
            new[]
            {
                new Vector3(-radius, baseY, -radius),
                new Vector3(radius, baseY, -radius),
                new Vector3(radius, baseY, radius),
                new Vector3(-radius, baseY, radius),
                new Vector3(0, tipY, 0)
            };

        private static void AppendPyramid(Vector3[] points, Vector4 color, List<Vertex> vertices, List<uint> indices)
        {
            if (points.Length < 5) return;

            Vector3 tip = points[4];
            for (int i = 0; i < 4; i++)
            {
                Vector3 a = points[i];
                Vector3 b = points[(i + 1) % 4];
                Vector3 n = Vector3.Cross(b - a, tip - a).Normalized();
                if (n.LengthSquared < 1e-6f) continue;

                uint baseIdx = (uint)vertices.Count;
                indices.Add(baseIdx); indices.Add(baseIdx + 1); indices.Add(baseIdx + 2);
                vertices.Add(new Vertex(a, n, Vector2.Zero, Vector3.UnitX, color));
                vertices.Add(new Vertex(b, n, Vector2.Zero, Vector3.UnitX, color));
                vertices.Add(new Vertex(tip, n, Vector2.Zero, Vector3.UnitX, color));
            }

            Vector3 baseNormal = -Vector3.UnitY;
            uint bIdx = (uint)vertices.Count;
            indices.Add(bIdx); indices.Add(bIdx + 1); indices.Add(bIdx + 2);
            indices.Add(bIdx); indices.Add(bIdx + 2); indices.Add(bIdx + 3);
            for (int i = 0; i < 4; i++)
                vertices.Add(new Vertex(points[i], baseNormal, Vector2.Zero, Vector3.UnitX, color));
        }

        private static void AppendRingLoop(
            List<Vertex> vertices,
            List<uint> indices,
            float radius,
            int segments,
            float thickness,
            Vector4 color)
        {
            Vector3 prev = new Vector3(radius, 0, 0);
            for (int i = 1; i <= segments; i++)
            {
                float theta = (float)(i * 2.0 * Math.PI / segments);
                Vector3 p = new Vector3(MathF.Cos(theta) * radius, MathF.Sin(theta) * radius, 0);
                AddSegment(prev, p, thickness, color, vertices, indices);
                prev = p;
            }
        }
    }
}
