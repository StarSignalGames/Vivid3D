using Virtual3D.World;
using Virtual3D.Draw;
using Virtual3D.Core;
using VirtualEditor;
using OpenTK.Mathematics;
using System;
using System.Collections.Generic;

namespace VirtualEditor.Gizmos
{
    /// <summary>
    /// Gizmo handle hit testing. Prefers mesh raycasts against rendered handle
    /// geometry, then a modest screen-space proximity fallback so thin shafts /
    /// rings stay usable without enlarging the drawn mesh.
    /// </summary>
    public static class GizmoPicker
    {
        public const float VisualThickness = 0.016f;

        /// <summary>Thin shaft used by the translate gizmo mesh (picking is mesh + screen pad).</summary>
        public const float TranslateShaftThickness = 0.009f;

        public const float PlaneCornerMin = 0.22f;
        public const float PlaneCornerMax = 0.38f;

        /// <summary>Screen-space pad around shafts / tips (px). Kept modest so nearby scene picks still win.</summary>
        public const float AxisHitRadiusPx = 12f;
        public const float RingHitRadiusPx = 12f;
        public const float PlaneHitRadiusPx = 12f;
        public const float TipHitRadiusPx = 14f;
        public const float ScenePickBlockRadiusPx = 14f;

        private const float ArrowTipLocalY = 1.0f;
        private const int RingFallbackSegments = 32;

        public static bool TryProjectToScreen(Vector3 worldPos, CameraComponent camera, Vector2 viewportSize, out Vector2 screen)
        {
            screen = default;
            Matrix4 view = camera.GetViewMatrix();
            Matrix4 proj = camera.GetProjectionMatrix();
            Vector4 clip = new Vector4(worldPos, 1.0f) * view * proj;
            if (clip.W <= 1e-5f)
                return false;
            Vector3 ndc = clip.Xyz / clip.W;
            screen = new Vector2(
                (ndc.X + 1f) * 0.5f * viewportSize.X,
                (1f - ndc.Y) * 0.5f * viewportSize.Y);
            return true;
        }

        public static Vector2 ProjectToScreen(Vector3 worldPos, CameraComponent camera, Vector2 viewportSize)
        {
            if (TryProjectToScreen(worldPos, camera, viewportSize, out Vector2 screen))
                return screen;
            return Vector2.Zero;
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

        /// <summary>
        /// Raycast against visible gizmo handle meshes under <paramref name="rootNode"/>.
        /// Falls back to a small screen-space pad when the mesh ray misses.
        /// Returns the closest hit's node name (e.g. "Gizmo_X", "Gizmo_RotY", "Gizmo_XY").
        /// </summary>
        public static bool TryPickGizmoHandle(
            Vector2 mousePos,
            GraphNode rootNode,
            CameraComponent camera,
            Vector2 viewportSize,
            out string? handleName,
            out GraphNode? handleNode)
        {
            handleName = null;
            handleNode = null;

            if (ProjectInfo.CurrentRunMode == RunMode.Playing)
                return false;

            if (!GameGraph.TryScreenToWorldRay(camera, mousePos, viewportSize, out Vector3 rayStart, out Vector3 rayEnd))
                return false;

            GameGraph? graph = EditorGlobals.CurrentGraph;
            if (graph == null)
                return false;

            Vector3 dir = rayEnd - rayStart;
            float maxDist = dir.Length;
            if (maxDist < 1e-8f)
                return false;
            dir /= maxDist;

            float bestDist = maxDist;
            GraphNode? bestNode = null;

            var comps = new List<NodeComponent>(16);
            CollectGizmoMeshComponents(rootNode, comps);
            var pick = graph.ScenePick;

            for (int i = 0; i < comps.Count; i++)
            {
                NodeComponent comp = comps[i];
                if (!comp.IsVisible || !comp.IsEnabled || comp.Owner == null)
                    continue;

                Mesh? mesh = comp is StaticMeshComponent sm ? sm.Mesh
                    : comp is SkeletalMeshComponent sk ? sk.Mesh
                    : null;
                if (mesh == null)
                    continue;

                string name = comp.Owner.Name;
                if (name is "Gizmo_Forward")
                    continue;

                var worldAABB = mesh.LocalAABB.Transform(comp.Owner.WorldMatrix);
                if (!GameMaths.RayAABBIntersect(rayStart, dir, worldAABB, out float tMin)
                    || tMin >= bestDist)
                    continue;

                RayCastHit hit = pick.PickSpecificMesh(mesh, comp.Owner.WorldMatrix, rayStart, rayEnd);
                if (!hit.Hit || hit.Distance >= bestDist)
                    continue;

                bestDist = hit.Distance;
                bestNode = comp.Owner;
            }

            if (bestNode != null)
            {
                handleNode = bestNode;
                handleName = bestNode.Name;
                return true;
            }

            // Mesh miss: modest screen-space pad so thin shafts / rings are less finicky.
            return TryPickGizmoHandleScreenSpace(mousePos, rootNode, camera, viewportSize, out handleName, out handleNode);
        }

        private static bool TryPickGizmoHandleScreenSpace(
            Vector2 mousePos,
            GraphNode rootNode,
            CameraComponent camera,
            Vector2 viewportSize,
            out string? handleName,
            out GraphNode? handleNode)
        {
            handleName = null;
            handleNode = null;

            float bestScore = float.MaxValue;
            GraphNode? best = null;

            void Consider(GraphNode node, float score, float maxRadius)
            {
                if (score >= maxRadius || score >= bestScore)
                    return;
                bestScore = score;
                best = node;
            }

            foreach (var childObj in rootNode.Children)
            {
                if (childObj is not GraphNode child)
                    continue;
                if (!GraphNode.IsEffectivelyVisible(child))
                    continue;

                var mesh = child.GetComponent<StaticMeshComponent>();
                if (mesh == null || !mesh.IsVisible || !mesh.IsEnabled)
                    continue;

                string name = child.Name;
                if (name is "Gizmo_Forward")
                    continue;

                switch (name)
                {
                    case "Gizmo_X":
                    case "Gizmo_Y":
                    case "Gizmo_Z":
                    {
                        // Arrow shaft is local +Y on the handle node.
                        Vector3 origin = rootNode.WorldPosition;
                        Vector3 tipLocal = new Vector3(0f, ArrowTipLocalY, 0f);
                        Vector3 tip = Vector3.TransformPosition(tipLocal, child.WorldMatrix);
                        if (TryProjectToScreen(origin, camera, viewportSize, out Vector2 a)
                            && TryProjectToScreen(tip, camera, viewportSize, out Vector2 b))
                        {
                            Consider(child, DistancePointToSegment2D(mousePos, a, b), AxisHitRadiusPx);
                        }
                        break;
                    }
                    case "Gizmo_XY":
                    case "Gizmo_YZ":
                    case "Gizmo_XZ":
                    {
                        Consider(child, ScreenDistanceToPlaneHandle(mousePos, child, camera, viewportSize), PlaneHitRadiusPx);
                        break;
                    }
                    case "Gizmo_RotX":
                    case "Gizmo_RotY":
                    case "Gizmo_RotZ":
                    {
                        Vector3 axis = name switch
                        {
                            "Gizmo_RotX" => GizmoDragMath.SafeNormalize(rootNode.WorldMatrix.Row0.Xyz, Vector3.UnitX),
                            "Gizmo_RotY" => GizmoDragMath.SafeNormalize(rootNode.WorldMatrix.Row1.Xyz, Vector3.UnitY),
                            _ => GizmoDragMath.SafeNormalize(rootNode.WorldMatrix.Row2.Xyz, Vector3.UnitZ)
                        };
                        float radius = Math.Max(rootNode.LocalScale.X * GizmoVisualStyle.RingRadius, 0.001f);
                        Consider(child,
                            ScreenDistanceToRing(mousePos, rootNode.WorldPosition, axis, radius, camera, viewportSize),
                            RingHitRadiusPx);
                        break;
                    }
                    case "Gizmo_Center":
                    {
                        if (TryProjectToScreen(child.WorldPosition, camera, viewportSize, out Vector2 c))
                            Consider(child, (mousePos - c).Length, TipHitRadiusPx);
                        break;
                    }
                    case "Gizmo_XP":
                    case "Gizmo_XN":
                    case "Gizmo_YP":
                    case "Gizmo_YN":
                    case "Gizmo_ZP":
                    case "Gizmo_ZN":
                    {
                        if (TryProjectToScreen(child.WorldPosition, camera, viewportSize, out Vector2 tip))
                            Consider(child, (mousePos - tip).Length, TipHitRadiusPx);
                        break;
                    }
                    default:
                    {
                        // Generic: padded screen AABB of the mesh.
                        if (mesh.Mesh != null)
                        {
                            float d = ScreenDistanceToWorldAabb(mousePos, mesh.Mesh.LocalAABB.Transform(child.WorldMatrix), camera, viewportSize);
                            Consider(child, d, AxisHitRadiusPx);
                        }
                        break;
                    }
                }
            }

            if (best == null)
                return false;

            handleNode = best;
            handleName = best.Name;
            return true;
        }

        private static float ScreenDistanceToPlaneHandle(
            Vector2 mousePos,
            GraphNode planeNode,
            CameraComponent camera,
            Vector2 viewportSize)
        {
            float min = PlaneCornerMin;
            float max = PlaneCornerMax;
            // Plane meshes live in the handle's local XY after TransformVertex; use AABB of the
            // rendered mesh when available — more robust across XY/YZ/XZ orientations.
            var sm = planeNode.GetComponent<StaticMeshComponent>();
            if (sm?.Mesh != null)
            {
                var aabb = sm.Mesh.LocalAABB.Transform(planeNode.WorldMatrix);
                return ScreenDistanceToWorldAabb(mousePos, aabb, camera, viewportSize);
            }

            Vector3 c0 = Vector3.TransformPosition(new Vector3(min, min, 0), planeNode.WorldMatrix);
            Vector3 c1 = Vector3.TransformPosition(new Vector3(max, max, 0), planeNode.WorldMatrix);
            if (!TryProjectToScreen((c0 + c1) * 0.5f, camera, viewportSize, out Vector2 mid))
                return float.MaxValue;
            return (mousePos - mid).Length;
        }

        private static float ScreenDistanceToWorldAabb(
            Vector2 mousePos,
            BoundingBox worldAabb,
            CameraComponent camera,
            Vector2 viewportSize)
        {
            Vector3 mn = worldAabb.Min;
            Vector3 mx = worldAabb.Max;
            Span<Vector3> corners = stackalloc Vector3[8]
            {
                new(mn.X, mn.Y, mn.Z), new(mx.X, mn.Y, mn.Z),
                new(mn.X, mx.Y, mn.Z), new(mx.X, mx.Y, mn.Z),
                new(mn.X, mn.Y, mx.Z), new(mx.X, mn.Y, mx.Z),
                new(mn.X, mx.Y, mx.Z), new(mx.X, mx.Y, mx.Z)
            };

            float minX = float.MaxValue, minY = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue;
            int projected = 0;
            for (int i = 0; i < 8; i++)
            {
                if (!TryProjectToScreen(corners[i], camera, viewportSize, out Vector2 s))
                    continue;
                projected++;
                minX = MathF.Min(minX, s.X);
                minY = MathF.Min(minY, s.Y);
                maxX = MathF.Max(maxX, s.X);
                maxY = MathF.Max(maxY, s.Y);
            }

            if (projected == 0)
                return float.MaxValue;

            // Distance to inflated screen rect (0 = inside).
            float dx = mousePos.X < minX ? minX - mousePos.X : (mousePos.X > maxX ? mousePos.X - maxX : 0f);
            float dy = mousePos.Y < minY ? minY - mousePos.Y : (mousePos.Y > maxY ? mousePos.Y - maxY : 0f);
            return MathF.Sqrt(dx * dx + dy * dy);
        }

        private static float ScreenDistanceToRing(
            Vector2 mousePos,
            Vector3 center,
            Vector3 axis,
            float radius,
            CameraComponent camera,
            Vector2 viewportSize)
        {
            axis = GizmoDragMath.SafeNormalize(axis, Vector3.UnitY);
            Vector3 u = Vector3.Cross(axis, MathF.Abs(Vector3.Dot(axis, Vector3.UnitY)) > 0.9f ? Vector3.UnitX : Vector3.UnitY);
            if (u.LengthSquared < 1e-8f)
                u = Vector3.UnitX;
            u.Normalize();
            Vector3 v = Vector3.Cross(axis, u).Normalized();

            float best = float.MaxValue;
            Vector2? prev = null;
            for (int i = 0; i <= RingFallbackSegments; i++)
            {
                float ang = (i % RingFallbackSegments) * (MathF.Tau / RingFallbackSegments);
                Vector3 world = center + (u * MathF.Cos(ang) + v * MathF.Sin(ang)) * radius;
                if (!TryProjectToScreen(world, camera, viewportSize, out Vector2 s))
                {
                    prev = null;
                    continue;
                }

                if (prev.HasValue)
                    best = MathF.Min(best, DistancePointToSegment2D(mousePos, prev.Value, s));
                prev = s;
            }

            return best;
        }

        /// <summary>Maps a gizmo child node name to a translate / plane axis label.</summary>
        public static bool TryMapTranslateHandle(string? handleName, out string axis)
        {
            axis = handleName switch
            {
                "Gizmo_X" => "X",
                "Gizmo_Y" => "Y",
                "Gizmo_Z" => "Z",
                "Gizmo_XY" => "XY",
                "Gizmo_YZ" => "YZ",
                "Gizmo_XZ" => "XZ",
                _ => string.Empty
            };
            return axis.Length > 0;
        }

        /// <summary>Maps a gizmo child node name to an align-axis label (e.g. "Y-").</summary>
        public static bool TryMapAlignHandle(string? handleName, out string axis)
        {
            axis = handleName switch
            {
                "Gizmo_XP" => "X+",
                "Gizmo_XN" => "X-",
                "Gizmo_YP" => "Y+",
                "Gizmo_YN" => "Y-",
                "Gizmo_ZP" => "Z+",
                "Gizmo_ZN" => "Z-",
                _ => string.Empty
            };
            return axis.Length > 0;
        }

        /// <summary>Maps a gizmo child node name to a rotate axis label.</summary>
        public static bool TryMapRotateHandle(string? handleName, out string axis)
        {
            axis = handleName switch
            {
                "Gizmo_RotX" => "X",
                "Gizmo_RotY" => "Y",
                "Gizmo_RotZ" => "Z",
                _ => string.Empty
            };
            return axis.Length > 0;
        }

        public static bool TryPickTranslateAxis(
            Vector2 mousePos,
            GraphNode rootNode,
            CameraComponent camera,
            Vector2 viewportSize,
            float axisLengthScale,
            bool includePlanes,
            out string? axis,
            float hitRadiusPx = AxisHitRadiusPx)
        {
            _ = axisLengthScale;
            _ = hitRadiusPx;

            axis = null;
            if (!TryPickGizmoHandle(mousePos, rootNode, camera, viewportSize, out string? handle, out _))
                return false;

            if (!TryMapTranslateHandle(handle, out string mapped))
                return false;

            if (!includePlanes && mapped.Length == 2)
                return false;

            axis = mapped;
            return true;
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
            _ = radiusScale;
            _ = arcRadians;
            _ = arcLineSegments;

            axis = null;
            if (!TryPickGizmoHandle(mousePos, rootNode, camera, viewportSize, out string? handle, out _))
                return false;

            if (!TryMapRotateHandle(handle, out string mapped))
                return false;

            axis = mapped;
            return true;
        }

        public static bool TryPickScaleAxis(
            Vector2 mousePos,
            GraphNode rootNode,
            CameraComponent camera,
            Vector2 viewportSize,
            out string? axis,
            float hitRadiusPx = AxisHitRadiusPx)
        {
            axis = null;
            if (TryPickGizmoHandle(mousePos, rootNode, camera, viewportSize, out string? handle, out _))
            {
                if (handle == "Gizmo_Center")
                {
                    axis = "XYZ";
                    return true;
                }

                if (TryMapTranslateHandle(handle, out string mapped) && mapped.Length == 1)
                {
                    axis = mapped;
                    return true;
                }
            }

            // Tip / shaft fallback for scale handles that share translate naming.
            Vector3 origin = rootNode.WorldPosition;
            float scale = rootNode.LocalScale.X;
            float axisLength = scale * 1.0f;

            Vector3 axisX = GizmoDragMath.SafeNormalize(rootNode.WorldMatrix.Row0.Xyz, Vector3.UnitX);
            Vector3 axisY = GizmoDragMath.SafeNormalize(rootNode.WorldMatrix.Row1.Xyz, Vector3.UnitY);
            Vector3 axisZ = GizmoDragMath.SafeNormalize(rootNode.WorldMatrix.Row2.Xyz, Vector3.UnitZ);

            if (TryProjectToScreen(origin, camera, viewportSize, out Vector2 originScreen)
                && (mousePos - originScreen).Length < TipHitRadiusPx)
            {
                axis = "XYZ";
                return true;
            }

            string? bestAxis = null;
            float bestDist = hitRadiusPx;

            void TestTip(string name, Vector3 dir)
            {
                if (!TryProjectToScreen(origin + dir * axisLength, camera, viewportSize, out Vector2 tip))
                    return;
                float d = (mousePos - tip).Length;
                if (d < bestDist)
                {
                    bestDist = d;
                    bestAxis = name;
                }
            }

            TestTip("X", axisX);
            TestTip("Y", axisY);
            TestTip("Z", axisZ);

            // Also allow clicking along the shaft segment (not just the tip).
            void TestShaft(string name, Vector3 dir)
            {
                if (!TryProjectToScreen(origin, camera, viewportSize, out Vector2 a))
                    return;
                if (!TryProjectToScreen(origin + dir * axisLength, camera, viewportSize, out Vector2 b))
                    return;
                float d = DistancePointToSegment2D(mousePos, a, b);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestAxis = name;
                }
            }

            TestShaft("X", axisX);
            TestShaft("Y", axisY);
            TestShaft("Z", axisZ);

            axis = bestAxis;
            return bestAxis != null;
        }

        private static void CollectGizmoMeshComponents(GraphNode node, List<NodeComponent> dst)
        {
            if (!GraphNode.IsEffectivelyVisible(node))
                return;

            foreach (var component in node.Components)
            {
                if (component.IsEnabled
                    && (component is StaticMeshComponent || component is SkeletalMeshComponent))
                {
                    dst.Add(component);
                }
            }

            foreach (var child in node.Children)
            {
                if (child is GraphNode childNode)
                    CollectGizmoMeshComponents(childNode, dst);
            }
        }
    }
}
