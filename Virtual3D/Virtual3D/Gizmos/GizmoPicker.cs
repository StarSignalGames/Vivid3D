using Virtual3D.World;
using Virtual3D.Draw;
using Virtual3D.Core;
using OpenTK.Mathematics;
using System;
using System.Collections.Generic;

namespace VirtualEditor.Gizmos
{
    /// <summary>
    /// Gizmo handle hit testing. Axis activation uses mesh raycasts against the
    /// rendered handle geometry so LMB only fires when the cursor is over the axis
    /// (not a padded screen-space halo).
    /// </summary>
    public static class GizmoPicker
    {
        public const float VisualThickness = 0.016f;

        /// <summary>Thin shaft used by the translate gizmo mesh (picking is mesh-based).</summary>
        public const float TranslateShaftThickness = 0.009f;

        public const float PlaneCornerMin = 0.22f;
        public const float PlaneCornerMax = 0.38f;

        /// <summary>Legacy screen-space radii kept for scale-tip fallbacks only.</summary>
        public const float AxisHitRadiusPx = 6f;
        public const float RingHitRadiusPx = 6f;
        public const float PlaneHitRadiusPx = 6f;
        public const float ScenePickBlockRadiusPx = 8f;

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

            if (!GameGraph.TryScreenToWorldRay(camera, mousePos, viewportSize, out Vector3 rayStart, out Vector3 rayEnd))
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

            // Gizmo overlays use CPU mesh pick; scene picking keeps AllowCpuMeshPick false (OpenCL).
            bool prevCpu = MeshPickUtility.AllowCpuMeshPick;
            MeshPickUtility.AllowCpuMeshPick = true;
            try
            {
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

                    // Skip decorative indicators that must not steal axis activation.
                    string name = comp.Owner.Name;
                    if (name is "Gizmo_Forward")
                        continue;

                    var worldAABB = mesh.LocalAABB.Transform(comp.Owner.WorldMatrix);
                    if (!GameMaths.RayAABBIntersect(rayStart, dir, worldAABB, out float tMin)
                        || tMin >= bestDist)
                        continue;

                    RayCastHit hit = MeshPickUtility.IntersectComponent(comp, rayStart, dir, bestDist);
                    if (!hit.Hit || hit.Distance >= bestDist)
                        continue;

                    bestDist = hit.Distance;
                    bestNode = hit.HitNode ?? comp.Owner;
                }
            }
            finally
            {
                MeshPickUtility.AllowCpuMeshPick = prevCpu;
            }

            if (bestNode == null)
                return false;

            handleNode = bestNode;
            handleName = bestNode.Name;
            return true;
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
            // Mesh raycast is authoritative; screen-space params are unused.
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
                && (mousePos - originScreen).Length < hitRadiusPx)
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
