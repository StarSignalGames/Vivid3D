using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.World;

namespace VirtualEditor.Gizmos
{
    /// <summary>
    /// Shared multi-select gizmo math: pivot at selection centroid, apply one shared
    /// transform to every transform root in the selection.
    ///
    /// Space modes for multi-select:
    ///   World — gizmo axes = world XYZ.
    ///   Local — gizmo axes = primary (last-selected) node's orientation; the group
    ///           still transforms as a rigid set around the centroid (not each node's
    ///           own local frame independently). Translate already follows the gizmo
    ///           axes; rotate orbits the group around those axes through the pivot;
    ///           scale stretches offsets in that oriented frame.
    /// </summary>
    public static class GizmoMultiTransform
    {
        public readonly struct PoseBaseline
        {
            public GraphNode Node { get; }
            public Vector3 LocalPos { get; }
            public Matrix4 LocalRot { get; }
            public Vector3 LocalScale { get; }
            public Vector3 WorldPos { get; }

            public PoseBaseline(GraphNode node)
            {
                Node = node;
                LocalPos = node.LocalPosition;
                LocalRot = node.LocalRotation;
                LocalScale = node.LocalScale;
                WorldPos = GizmoDragMath.ComposeWorldTranslation(node);
            }
        }

        public static bool IsMultiTarget => EditorGlobals.GetGizmoTransformTargets().Count > 1;

        public static List<PoseBaseline> CaptureBaselines()
        {
            var list = new List<PoseBaseline>();
            foreach (var n in EditorGlobals.GetGizmoTransformTargets())
                list.Add(new PoseBaseline(n));
            return list;
        }

        public static Vector3 CentroidWorld(IReadOnlyList<PoseBaseline> baselines)
        {
            if (baselines.Count == 0) return Vector3.Zero;
            Vector3 sum = Vector3.Zero;
            for (int i = 0; i < baselines.Count; i++)
                sum += baselines[i].WorldPos;
            return sum / baselines.Count;
        }

        public static Vector3 GetLivePivotWorld()
        {
            if (MeshEditTransform.IsArmed)
                return MeshEditTransform.GetPivotWorld();

            var targets = EditorGlobals.GetGizmoTransformTargets();
            if (targets.Count == 0) return Vector3.Zero;
            Vector3 sum = Vector3.Zero;
            foreach (var n in targets)
                sum += GizmoDragMath.ComposeWorldTranslation(n);
            return sum / targets.Count;
        }

        /// <summary>World-space gizmo axes (Local follows the mesh-edit frame or the primary node).</summary>
        public static Matrix4 GetGizmoWorldRotation()
        {
            if (EditorGlobals.SpaceMode != GizmoSpace.Local)
                return Matrix4.Identity;
            if (MeshEditTransform.IsArmed)
                return MeshEditTransform.GetLocalRotation();
            return EditorGlobals.SelectedNode?.WorldRotation ?? Matrix4.Identity;
        }

        /// <summary>Apply the same world-space translation to every captured node.</summary>
        public static void ApplyWorldTranslation(IReadOnlyList<PoseBaseline> baselines, Vector3 worldDelta)
        {
            if (MeshEditSession.IsActive)
            {
                MeshEditTransform.TryApplyTranslation(worldDelta);
                return;
            }
            if (baselines.Count == 0) return;

            for (int i = 0; i < baselines.Count; i++)
            {
                var b = baselines[i];
                SetLocalFromWorldDelta(b.Node, b.LocalPos, worldDelta);
            }

            baselines[0].Node.Graph?.InvalidateTransformCache();
        }

        /// <summary>
        /// Rotate every node around <paramref name="pivot"/> by a world-space axis angle,
        /// and apply the matching orientation delta (world post-multiply style).
        /// Used for both World multi-rotate and Local multi-rotate (axis = primary local
        /// axis expressed in world at drag start).
        /// </summary>
        public static void ApplyWorldRotationAroundPivot(
            IReadOnlyList<PoseBaseline> baselines,
            Vector3 pivot,
            Vector3 worldAxis,
            float angleRadians)
        {
            if (MeshEditSession.IsActive)
            {
                MeshEditTransform.TryApplyRotation(pivot, worldAxis, angleRadians);
                return;
            }
            if (baselines.Count == 0) return;
            worldAxis = GizmoDragMath.SafeNormalize(worldAxis, Vector3.UnitY);
            Matrix4 deltaRot = Matrix4.CreateFromAxisAngle(worldAxis, angleRadians);

            for (int i = 0; i < baselines.Count; i++)
            {
                var b = baselines[i];
                Vector3 offset = b.WorldPos - pivot;
                Vector3 rotatedOffset = Vector3.TransformVector(offset, deltaRot);
                Vector3 newWorldPos = pivot + rotatedOffset;
                SetLocalFromWorldDelta(b.Node, b.LocalPos, newWorldPos - b.WorldPos);

                if (b.Node.Parent is GraphNode parentNode)
                {
                    Matrix4 parentWorld = parentNode.WorldMatrix;
                    Matrix4 invParentWorld = Matrix4.Invert(parentWorld);
                    Matrix4 initialWorld = b.LocalRot * parentWorld;
                    Matrix4 newWorld = initialWorld * deltaRot;
                    Matrix4 newLocal = newWorld * invParentWorld;
                    b.Node.LocalRotation = Matrix4.CreateFromQuaternion(newLocal.ExtractRotation());
                }
                else
                {
                    b.Node.LocalRotation = b.LocalRot * deltaRot;
                }
            }

            baselines[0].Node.Graph?.InvalidateTransformCache();
        }

        /// <summary>
        /// Scale group layout from <paramref name="pivot"/> in the gizmo's oriented frame,
        /// and multiply each node's LocalScale by <paramref name="axisScale"/>.
        /// <paramref name="gizmoRotation"/> is Identity for World space; primary orientation for Local.
        /// </summary>
        public static void ApplyScaleFromPivot(
            IReadOnlyList<PoseBaseline> baselines,
            Vector3 pivot,
            Vector3 axisScale,
            Matrix4 gizmoRotation)
        {
            if (MeshEditSession.IsActive)
            {
                MeshEditTransform.TryApplyScale(pivot, axisScale, gizmoRotation);
                return;
            }
            if (baselines.Count == 0) return;

            Quaternion q = gizmoRotation.ExtractRotation();
            Matrix4 basis = Matrix4.CreateFromQuaternion(q);
            Matrix4 invBasis = Matrix4.CreateFromQuaternion(q.Inverted());

            for (int i = 0; i < baselines.Count; i++)
            {
                var b = baselines[i];
                Vector3 offset = b.WorldPos - pivot;
                Vector3 local = Vector3.TransformVector(offset, invBasis);
                local = new Vector3(
                    local.X * axisScale.X,
                    local.Y * axisScale.Y,
                    local.Z * axisScale.Z);
                Vector3 scaledOffset = Vector3.TransformVector(local, basis);
                SetLocalFromWorldDelta(b.Node, b.LocalPos, (pivot + scaledOffset) - b.WorldPos);

                Vector3 nextScale = new Vector3(
                    MathF.Max(0.001f, b.LocalScale.X * axisScale.X),
                    MathF.Max(0.001f, b.LocalScale.Y * axisScale.Y),
                    MathF.Max(0.001f, b.LocalScale.Z * axisScale.Z));
                if (float.IsFinite(nextScale.X) && float.IsFinite(nextScale.Y) && float.IsFinite(nextScale.Z))
                    b.Node.LocalScale = nextScale;
            }

            baselines[0].Node.Graph?.InvalidateTransformCache();
        }

        private static void SetLocalFromWorldDelta(GraphNode node, Vector3 baselineLocalPos, Vector3 worldDelta)
        {
            Vector3 nextLocal;
            if (node.Parent is GraphNode parentNode)
            {
                Matrix4 invParentWorld = Matrix4.Invert(parentNode.WorldMatrix);
                Vector3 localDelta = Vector3.TransformVector(worldDelta, invParentWorld);
                nextLocal = baselineLocalPos + localDelta;
            }
            else
            {
                nextLocal = baselineLocalPos + worldDelta;
            }

            if (float.IsFinite(nextLocal.X) && float.IsFinite(nextLocal.Y) && float.IsFinite(nextLocal.Z))
                node.LocalPosition = nextLocal;
        }
    }
}
