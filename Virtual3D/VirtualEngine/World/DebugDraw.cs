using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>
    /// Frame-lived 3D debug primitives. Age via <see cref="Tick"/>; draw with
    /// <see cref="RenderOverlay"/> (projects to screen using the active camera).
    /// </summary>
    public static class DebugDraw
    {
        public enum PrimKind { Line, Ray, Sphere, Box, OrientedBox, Axes, Capsule }

        public struct Prim
        {
            public PrimKind Kind;
            public Vector3 A;
            public Vector3 B;
            public Vector4 Color;
            public float Radius;
            public float Remaining;
            /// <summary>For <see cref="PrimKind.Capsule"/>: cylinder half-height (excluding caps).</summary>
            public float HalfHeight;
            /// <summary>For <see cref="PrimKind.Capsule"/> / <see cref="PrimKind.OrientedBox"/>: orientation.</summary>
            public Quaternion Rotation;
        }

        private static readonly List<Prim> Prims = new();
        private static readonly object Gate = new();
        /// <summary>One-frame prims are only cleared in <see cref="EndFrame"/> after overlay draw.
        /// Inactive / tabbed-away Scene Views skip render — without this flag they pile up until untab.</summary>
        private static bool _overlayRenderedSinceTick;
        private const int MaxPrims = 512;

        public static void Line(Vector3 from, Vector3 to, Vector4? color = null, float duration = 0f) =>
            Add(new Prim { Kind = PrimKind.Line, A = from, B = to, Color = color ?? Vector4.One, Remaining = duration });

        public static void Ray(Vector3 origin, Vector3 direction, float length, Vector4? color = null, float duration = 0f)
        {
            Vector3 dir = direction.LengthSquared > 1e-12f ? direction.Normalized() : Vector3.UnitZ;
            Line(origin, origin + dir * length, color, duration);
        }

        public static void Sphere(Vector3 center, float radius, Vector4? color = null, float duration = 0f) =>
            Add(new Prim
            {
                Kind = PrimKind.Sphere,
                A = center,
                Radius = MathF.Max(0.01f, radius),
                Color = color ?? new Vector4(0.2f, 0.9f, 1f, 1f),
                Remaining = duration
            });

        public static void Box(Vector3 center, Vector3 halfExtents, Vector4? color = null, float duration = 0f) =>
            Add(new Prim
            {
                Kind = PrimKind.Box,
                A = center,
                B = halfExtents,
                Color = color ?? new Vector4(1f, 0.85f, 0.2f, 1f),
                Remaining = duration
            });

        /// <summary>Wireframe box oriented by <paramref name="rotation"/> (half-extents in local space).</summary>
        public static void OrientedBox(Vector3 center, Quaternion rotation, Vector3 halfExtents, Vector4? color = null, float duration = 0f) =>
            Add(new Prim
            {
                Kind = PrimKind.OrientedBox,
                A = center,
                B = halfExtents,
                Rotation = rotation,
                Color = color ?? new Vector4(0.25f, 0.95f, 0.45f, 1f),
                Remaining = duration
            });

        public static void Axes(Vector3 origin, float size = 1f, float duration = 0f) =>
            Add(new Prim { Kind = PrimKind.Axes, A = origin, Radius = size, Remaining = duration, Color = Vector4.One });

        /// <summary>
        /// Wireframe capsule (Y-up in local space). <paramref name="halfHeight"/> is the cylinder half-length
        /// excluding the hemisphere caps (matches Jolt <c>CapsuleShapeSettings</c>).
        /// </summary>
        public static void Capsule(Vector3 center, Quaternion rotation, float radius, float halfHeight, Vector4? color = null, float duration = 0f) =>
            Add(new Prim
            {
                Kind = PrimKind.Capsule,
                A = center,
                Radius = MathF.Max(0.01f, radius),
                HalfHeight = MathF.Max(0f, halfHeight),
                Rotation = rotation,
                Color = color ?? new Vector4(0.2f, 0.9f, 1f, 1f),
                Remaining = duration
            });

        public static void Clear()
        {
            lock (Gate) Prims.Clear();
        }

        public static void Tick(float dt)
        {
            lock (Gate)
            {
                // Scene View hidden (inactive dock tab): never reached RenderOverlay/EndFrame.
                // Drop one-frame prims so untabbing cannot flood Draw2D (command buffer overflow).
                if (!_overlayRenderedSinceTick)
                {
                    for (int i = Prims.Count - 1; i >= 0; i--)
                    {
                        if (Prims[i].Remaining <= 0f)
                            Prims.RemoveAt(i);
                    }
                }
                _overlayRenderedSinceTick = false;

                if (dt <= 0f) return;
                for (int i = Prims.Count - 1; i >= 0; i--)
                {
                    var p = Prims[i];
                    if (p.Remaining <= 0f)
                        continue; // one-frame: cleared after RenderOverlay (or above if no draw)
                    p.Remaining -= dt;
                    if (p.Remaining <= 0f)
                        Prims.RemoveAt(i);
                    else
                        Prims[i] = p;
                }
            }
        }

        /// <summary>Removes one-frame primitives (duration 0). Call after <see cref="RenderOverlay"/>.</summary>
        public static void EndFrame()
        {
            lock (Gate)
            {
                for (int i = Prims.Count - 1; i >= 0; i--)
                {
                    if (Prims[i].Remaining <= 0f)
                        Prims.RemoveAt(i);
                }
            }
        }

        public static void RenderOverlay(Draw2D renderer, CameraComponent? camera, Vector2 viewportSize)
        {
            if (renderer == null || camera?.Owner == null || viewportSize.X < 1f || viewportSize.Y < 1f)
                return;

            Matrix4 view = camera.GetViewMatrix();
            Matrix4 proj = camera.GetProjectionMatrix();
            Matrix4 vp = view * proj;

            List<Prim> snapshot;
            lock (Gate)
            {
                snapshot = new List<Prim>(Prims);
                _overlayRenderedSinceTick = true;
            }

            foreach (var p in snapshot)
            {
                switch (p.Kind)
                {
                    case PrimKind.Line:
                        DrawWorldLine(renderer, vp, viewportSize, p.A, p.B, p.Color);
                        break;
                    case PrimKind.Ray:
                        DrawWorldLine(renderer, vp, viewportSize, p.A, p.B, p.Color);
                        break;
                    case PrimKind.Sphere:
                        DrawSphereApprox(renderer, vp, viewportSize, p.A, p.Radius, p.Color);
                        break;
                    case PrimKind.Box:
                        DrawBox(renderer, vp, viewportSize, p.A, p.B, p.Color);
                        break;
                    case PrimKind.OrientedBox:
                        DrawOrientedBox(renderer, vp, viewportSize, p.A, p.Rotation, p.B, p.Color);
                        break;
                    case PrimKind.Axes:
                        DrawWorldLine(renderer, vp, viewportSize, p.A, p.A + Vector3.UnitX * p.Radius, new Vector4(1, 0.2f, 0.2f, 1));
                        DrawWorldLine(renderer, vp, viewportSize, p.A, p.A + Vector3.UnitY * p.Radius, new Vector4(0.2f, 1, 0.2f, 1));
                        DrawWorldLine(renderer, vp, viewportSize, p.A, p.A + Vector3.UnitZ * p.Radius, new Vector4(0.2f, 0.4f, 1, 1));
                        break;
                    case PrimKind.Capsule:
                        DrawCapsule(renderer, vp, viewportSize, p.A, p.Rotation, p.Radius, p.HalfHeight, p.Color);
                        break;
                }
            }

            EndFrame();
        }

        private static void Add(Prim p)
        {
            lock (Gate)
            {
                if (Prims.Count >= MaxPrims)
                {
                    int drop = 0;
                    for (int i = 0; i < Prims.Count; i++)
                    {
                        if (Prims[i].Remaining <= 0f)
                        {
                            drop = i;
                            break;
                        }
                    }
                    Prims.RemoveAt(drop);
                }
                Prims.Add(p);
            }
        }

        private static void DrawSphereApprox(Draw2D r, Matrix4 vp, Vector2 vpSize, Vector3 c, float radius, Vector4 color)
        {
            const int segments = 16;
            for (int axis = 0; axis < 3; axis++)
            {
                Vector3 prev = default;
                bool hasPrev = false;
                for (int i = 0; i <= segments; i++)
                {
                    float a = i / (float)segments * MathF.Tau;
                    Vector3 local = axis switch
                    {
                        0 => new Vector3(0, MathF.Cos(a), MathF.Sin(a)),
                        1 => new Vector3(MathF.Cos(a), 0, MathF.Sin(a)),
                        _ => new Vector3(MathF.Cos(a), MathF.Sin(a), 0)
                    };
                    Vector3 p = c + local * radius;
                    if (hasPrev) DrawWorldLine(r, vp, vpSize, prev, p, color);
                    prev = p;
                    hasPrev = true;
                }
            }
        }

        private static void DrawBox(Draw2D r, Matrix4 vp, Vector2 vpSize, Vector3 center, Vector3 he, Vector4 color)
        {
            Vector3[] corners = new Vector3[8];
            int i = 0;
            for (int x = -1; x <= 1; x += 2)
            for (int y = -1; y <= 1; y += 2)
            for (int z = -1; z <= 1; z += 2)
                corners[i++] = center + new Vector3(x * he.X, y * he.Y, z * he.Z);

            void Edge(int a, int b) => DrawWorldLine(r, vp, vpSize, corners[a], corners[b], color);
            Edge(0, 1); Edge(1, 3); Edge(3, 2); Edge(2, 0);
            Edge(4, 5); Edge(5, 7); Edge(7, 6); Edge(6, 4);
            Edge(0, 4); Edge(1, 5); Edge(2, 6); Edge(3, 7);
        }

        private static void DrawOrientedBox(
            Draw2D r, Matrix4 vp, Vector2 vpSize, Vector3 center, Quaternion rotation, Vector3 he, Vector4 color)
        {
            Vector3[] corners = new Vector3[8];
            int i = 0;
            for (int x = -1; x <= 1; x += 2)
            for (int y = -1; y <= 1; y += 2)
            for (int z = -1; z <= 1; z += 2)
            {
                Vector3 local = new Vector3(x * he.X, y * he.Y, z * he.Z);
                corners[i++] = center + Vector3.Transform(local, rotation);
            }

            void Edge(int a, int b) => DrawWorldLine(r, vp, vpSize, corners[a], corners[b], color);
            Edge(0, 1); Edge(1, 3); Edge(3, 2); Edge(2, 0);
            Edge(4, 5); Edge(5, 7); Edge(7, 6); Edge(6, 4);
            Edge(0, 4); Edge(1, 5); Edge(2, 6); Edge(3, 7);
        }

        private static void DrawCapsule(Draw2D r, Matrix4 vp, Vector2 vpSize, Vector3 center, Quaternion rotation, float radius, float halfHeight, Vector4 color)
        {
            const int segments = 16;
            Vector3 Transform(Vector3 local) => center + Vector3.Transform(local, rotation);

            // Top / bottom rings at sphere centers
            Vector3 top = new Vector3(0, halfHeight, 0);
            Vector3 bot = new Vector3(0, -halfHeight, 0);
            DrawRing(r, vp, vpSize, Transform, top, radius, segments, color);
            DrawRing(r, vp, vpSize, Transform, bot, radius, segments, color);

            // Vertical meridians
            for (int i = 0; i < 4; i++)
            {
                float a = i / 4f * MathF.Tau;
                float cx = MathF.Cos(a) * radius;
                float cz = MathF.Sin(a) * radius;
                DrawWorldLine(r, vp, vpSize, Transform(bot + new Vector3(cx, 0, cz)), Transform(top + new Vector3(cx, 0, cz)), color);

                // Hemisphere arcs
                Vector3 prevTop = default, prevBot = default;
                for (int s = 0; s <= segments / 2; s++)
                {
                    float phi = s / (float)(segments / 2) * MathF.PI * 0.5f;
                    Vector3 t = top + new Vector3(cx * MathF.Cos(phi), radius * MathF.Sin(phi), cz * MathF.Cos(phi));
                    Vector3 b = bot + new Vector3(cx * MathF.Cos(phi), -radius * MathF.Sin(phi), cz * MathF.Cos(phi));
                    if (s > 0)
                    {
                        DrawWorldLine(r, vp, vpSize, Transform(prevTop), Transform(t), color);
                        DrawWorldLine(r, vp, vpSize, Transform(prevBot), Transform(b), color);
                    }
                    prevTop = t;
                    prevBot = b;
                }
            }
        }

        private static void DrawRing(Draw2D r, Matrix4 vp, Vector2 vpSize, Func<Vector3, Vector3> xform, Vector3 localCenter, float radius, int segments, Vector4 color)
        {
            Vector3 prev = default;
            for (int i = 0; i <= segments; i++)
            {
                float a = i / (float)segments * MathF.Tau;
                Vector3 p = localCenter + new Vector3(MathF.Cos(a) * radius, 0, MathF.Sin(a) * radius);
                if (i > 0)
                    DrawWorldLine(r, vp, vpSize, xform(prev), xform(p), color);
                prev = p;
            }
        }

        private static void DrawWorldLine(Draw2D renderer, Matrix4 vp, Vector2 viewport, Vector3 a, Vector3 b, Vector4 color)
        {
            if (!Project(vp, viewport, a, out Vector2 sa) || !Project(vp, viewport, b, out Vector2 sb))
                return;
            renderer.DrawLine(sa, sb, color, 1.5f);
        }

        private static bool Project(Matrix4 vp, Vector2 viewport, Vector3 world, out Vector2 screen)
        {
            Vector4 clip = new Vector4(world, 1f) * vp;
            screen = default;
            if (clip.W <= 1e-5f) return false;
            Vector3 ndc = clip.Xyz / clip.W;
            if (ndc.Z < -1f || ndc.Z > 1f) return false;
            screen = new Vector2(
                (ndc.X * 0.5f + 0.5f) * viewport.X,
                (1f - (ndc.Y * 0.5f + 0.5f)) * viewport.Y);
            return true;
        }
    }
}
