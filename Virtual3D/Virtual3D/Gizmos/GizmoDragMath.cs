using Virtual3D.World;
using OpenTK.Mathematics;
using System;

namespace VirtualEditor.Gizmos
{
    /// <summary>
    /// Stable gizmo drag math used by modern editors (Maya / Max / tinygizmo style):
    /// axis translation intersects a camera-facing plane that contains the axis, then
    /// projects onto the axis. Avoids skew-line closest-point singularities that explode
    /// when the mouse ray grazes near the viewport edge.
    /// </summary>
    public static class GizmoDragMath
    {
        /// <summary>NDC clamp for mouse rays. Raised during off-viewport gizmo drags.</summary>
        public static float RayNdcClamp { get; set; } = 1.05f;

        public static Vector3 SafeNormalize(Vector3 v, Vector3 fallback)
        {
            float lenSq = v.LengthSquared;
            if (lenSq < 1e-12f || float.IsNaN(lenSq) || float.IsInfinity(lenSq))
                return fallback;
            return v * (1f / MathF.Sqrt(lenSq));
        }

        public static (Vector3 origin, Vector3 direction) GetMouseRay(
            Vector2 mousePos,
            CameraComponent camera,
            Vector2 viewportSize)
        {
            float x = (2.0f * mousePos.X) / Math.Max(viewportSize.X, 1f) - 1.0f;
            float y = 1.0f - (2.0f * mousePos.Y) / Math.Max(viewportSize.Y, 1f);

            // Clamp NDC so off-edge / extreme coords don't produce wild rays.
            float clamp = Math.Max(RayNdcClamp, 1.0f);
            x = Math.Clamp(x, -clamp, clamp);
            y = Math.Clamp(y, -clamp, clamp);

            Matrix4 view = camera.GetViewMatrix();
            Matrix4 proj = camera.GetProjectionMatrix();
            Matrix4 invVP = Matrix4.Invert(view * proj);

            Vector4 nearNdc = new Vector4(x, y, -1.0f, 1.0f);
            Vector4 farNdc = new Vector4(x, y, 1.0f, 1.0f);

            Vector4 nearWorld = nearNdc * invVP;
            Vector4 farWorld = farNdc * invVP;

            Vector3 rayStart = nearWorld.Xyz / nearWorld.W;
            Vector3 rayEnd = farWorld.Xyz / farWorld.W;
            Vector3 rayDir = SafeNormalize(rayEnd - rayStart, Vector3.UnitZ);

            return (rayStart, rayDir);
        }

        public static bool TryGetPointOnPlane(
            Vector2 mousePos,
            Vector3 planePoint,
            Vector3 planeNormal,
            CameraComponent camera,
            Vector2 viewportSize,
            out Vector3 hitPoint)
        {
            hitPoint = planePoint;
            if (planeNormal.LengthSquared < 1e-12f)
                return false;

            planeNormal.Normalize();
            var (rayStart, rayDir) = GetMouseRay(mousePos, camera, viewportSize);
            float denom = Vector3.Dot(rayDir, planeNormal);
            if (MathF.Abs(denom) < 1e-4f)
                return false;

            float t = Vector3.Dot(planePoint - rayStart, planeNormal) / denom;
            float far = Math.Max(camera.FarPlane, 10f);
            if (t < camera.NearPlane * 0.5f || t > far * 1.5f)
                return false;

            hitPoint = rayStart + rayDir * t;
            if (!float.IsFinite(hitPoint.X) || !float.IsFinite(hitPoint.Y) || !float.IsFinite(hitPoint.Z))
                return false;
            Vector3 camPos = camera.Owner?.WorldPosition ?? rayStart;
            float maxFromPivot = Math.Max(500f, (planePoint - camPos).Length * 8f);
            if ((hitPoint - planePoint).LengthSquared > maxFromPivot * maxFromPivot)
                return false;
            return true;
        }

        /// <summary>
        /// Plane that contains <paramref name="axis"/> and faces the camera as much as possible
        /// (tinygizmo / Maya axis translation plane).
        /// </summary>
        public static Vector3 GetCameraFacingAxisPlaneNormal(Vector3 axis, Vector3 pivot, Vector3 cameraPos)
        {
            axis = SafeNormalize(axis, Vector3.UnitY);
            Vector3 toCam = cameraPos - pivot;
            Vector3 view = SafeNormalize(toCam, Vector3.UnitZ);

            // View-aligned axis (typical editor Z/blue) makes Cross(axis, toCam) vanish
            // and the drag plane becomes numeric garbage → huge deltas → native abort.
            Vector3 reference = view;
            if (MathF.Abs(Vector3.Dot(axis, view)) > 0.96f)
                reference = MathF.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;

            Vector3 planeTangent = Vector3.Cross(axis, reference);
            if (planeTangent.LengthSquared < 1e-8f)
            {
                planeTangent = Vector3.Cross(axis, Vector3.UnitY);
                if (planeTangent.LengthSquared < 1e-8f)
                    planeTangent = Vector3.Cross(axis, Vector3.UnitX);
            }

            Vector3 planeNormal = Vector3.Cross(axis, planeTangent);
            return SafeNormalize(planeNormal, Vector3.UnitY);
        }

        /// <summary>
        /// Intersect mouse ray with a frozen camera-facing plane, then project onto the axis.
        /// Returns the signed distance along the axis from <paramref name="pivot"/>.
        /// </summary>
        public static bool TryGetAxisDragDistance(
            Vector2 mousePos,
            Vector3 axis,
            Vector3 pivot,
            Vector3 planeNormal,
            CameraComponent camera,
            Vector2 viewportSize,
            out float distanceAlongAxis)
        {
            distanceAlongAxis = 0f;
            if (!TryGetPointOnPlane(mousePos, pivot, planeNormal, camera, viewportSize, out Vector3 hit))
                return false;

            if (axis.LengthSquared < 1e-12f)
                return false;
            axis.Normalize();
            distanceAlongAxis = Vector3.Dot(hit - pivot, axis);
            return true;
        }

        /// <summary>
        /// Ring drag start direction from the cursor hit on the rotation plane.
        /// </summary>
        public static void GetRingDragBasis(
            Vector2 mousePos,
            Vector3 center,
            Vector3 rotAxis,
            Vector3 fallbackDirection,
            CameraComponent camera,
            Vector2 viewportSize,
            out Vector3 basisU,
            out Vector3 basisV)
        {
            if (!TryGetPointOnPlane(mousePos, center, rotAxis, camera, viewportSize, out Vector3 hitPoint))
                hitPoint = center + fallbackDirection;

            Vector3 onPlane = hitPoint - center;
            onPlane -= rotAxis * Vector3.Dot(onPlane, rotAxis);

            if (onPlane.LengthSquared < 1e-6f)
            {
                onPlane = fallbackDirection;
                onPlane -= rotAxis * Vector3.Dot(onPlane, rotAxis);
            }

            if (onPlane.LengthSquared < 1e-6f)
                onPlane = Vector3.Cross(rotAxis, Vector3.UnitX);
            if (onPlane.LengthSquared < 1e-6f)
                onPlane = Vector3.Cross(rotAxis, Vector3.UnitY);

            basisU = onPlane.Normalized();
            basisV = Vector3.Cross(rotAxis, basisU).Normalized();
        }

        public static void GetRotateReferenceArc(
            string axis,
            GraphNode rootNode,
            out Vector3 basisU,
            out Vector3 basisV)
        {
            if (axis == "X")
            {
                basisU = rootNode.WorldMatrix.Row1.Xyz.Normalized();
                basisV = rootNode.WorldMatrix.Row2.Xyz.Normalized();
            }
            else if (axis == "Y")
            {
                basisU = rootNode.WorldMatrix.Row0.Xyz.Normalized();
                basisV = rootNode.WorldMatrix.Row2.Xyz.Normalized();
            }
            else
            {
                basisU = rootNode.WorldMatrix.Row0.Xyz.Normalized();
                basisV = rootNode.WorldMatrix.Row1.Xyz.Normalized();
            }
        }

        /// <summary>
        /// Ring meshes live in each ring node's local XY plane. The Y ring node uses X+90°,
        /// which flips parametric winding vs world-space rotation around +Y.
        /// </summary>
        public static float GetRingMeshSweepAngle(string axis, float rotationAngleRad) =>
            axis == "Y" ? -rotationAngleRad : rotationAngleRad;

        /// <summary>
        /// World translation from local TRS and the parent's last baked WorldMatrix.
        /// Does not write WorldMatrix (gizmo drags must not mutate the graph while
        /// overlapped Vulkan is recording).
        /// </summary>
        public static Vector3 ComposeWorldTranslation(GraphNode node)
        {
            Matrix4 world = node.LocalMatrix;
            if (node.Parent is GraphNode parent)
                world = world * parent.WorldMatrix;
            return world.ExtractTranslation();
        }

        /// <summary>
        /// Rebuild world matrices from the node up through its parent chain.
        /// Do not call UpdateWorldTransform(Identity) on a child node directly.
        /// </summary>
        public static void SyncWorldTransform(GraphNode node)
        {
            if (node.Parent is GraphNode parent)
            {
                SyncWorldTransform(parent);
                node.UpdateWorldTransform(parent.WorldMatrix);
            }
            else
            {
                node.UpdateWorldTransform(Matrix4.Identity);
            }
        }

        public static void BuildTranslateVisualEndpoints(
            Vector3 initialWorldPos,
            Vector3 currentWorldPos,
            string axisLabel,
            Vector3 axisX,
            Vector3 axisY,
            Vector3 axisZ,
            out Vector3 worldStart,
            out Vector3 worldEnd,
            out float moveDistance)
        {
            Vector3 actualDelta = currentWorldPos - initialWorldPos;
            worldStart = initialWorldPos;

            if (axisLabel.Length == 2)
            {
                worldEnd = initialWorldPos + actualDelta;
                moveDistance = actualDelta.Length;
                return;
            }

            Vector3 axis = axisLabel == "X" ? axisX : (axisLabel == "Y" ? axisY : axisZ);
            moveDistance = Vector3.Dot(actualDelta, axis);
            worldEnd = initialWorldPos + axis * moveDistance;
        }
    }
}
