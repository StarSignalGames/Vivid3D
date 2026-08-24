using Virtual3D.World;
using Virtual3D.Draw;
using Virtual3D.Core;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace VirtualEditor.Gizmos
{
    /// <summary>
    /// Click-to-align gizmo: six axis arrows. Clicking an arrow raycasts in that
    /// direction and moves the selected node so the bounding-box face in that
    /// direction sits on the hit (e.g. Y- places the box bottom on the floor).
    /// </summary>
    public class AlignGizmo : GizmoBase
    {
        private const int MeshBuildVersion = 1;
        private const float RayLength = 1e5f;
        private const float RayEpsilon = 1e-3f;
        private const int SmartAlignRingSamples = 8;
        private const float SmartAlignRadius = 0.1f;
        private const float SmartAlignMaxHitDistance = 0.2f;
        private const float SmartAlignMinNormalDot = 0.2f;
        private const float AlignDurationSeconds = 0.25f;

        private int _builtMeshVersion = -1;
        private GraphNode? _xpNode;
        private GraphNode? _xnNode;
        private GraphNode? _ypNode;
        private GraphNode? _ynNode;
        private GraphNode? _zpNode;
        private GraphNode? _znNode;

        private bool _animating;
        private GraphNode? _animNode;
        private Vector3 _animStartPos;
        private Vector3 _animEndPos;
        private Quaternion _animStartRot;
        private Quaternion _animEndRot;
        private Matrix4 _animStartRotMat;
        private Matrix4 _animEndRotMat;
        private double _animStartStamp;

        public override bool IsDragging => false;

        public override bool OnMouseDown(MouseButton button, Vector2 mousePos, CameraComponent camera, Vector2 viewportSize)
        {
            if (EditorGlobals.SelectedNode == null || RootNode == null || EditorGlobals.CurrentGraph == null)
                return false;

            if (!GizmoPicker.TryPickGizmoHandle(mousePos, RootNode, camera, viewportSize, out string? handle, out _)
                || !GizmoPicker.TryMapAlignHandle(handle, out string pickedAxis))
                return false;

            if (button != MouseButton.Left)
                return false;

            TryAlign(pickedAxis, camera);
            return true;
        }

        public override bool BlocksScenePick(Vector2 mousePos, CameraComponent camera, Vector2 viewportSize)
        {
            if (RootNode == null || EditorGlobals.SelectedNode == null)
                return false;
            return GizmoPicker.TryPickGizmoHandle(mousePos, RootNode, camera, viewportSize, out string? handle, out _)
                && GizmoPicker.TryMapAlignHandle(handle, out _);
        }

        public override void OnMouseMove(Vector2 mousePos, Vector2 delta, CameraComponent camera, Vector2 viewportSize)
        {
        }

        public override void OnMouseUp(MouseButton button)
        {
        }

        public override void Update(float dt)
        {
            TickAlignAnimation();
        }

        public override void CancelDrag()
        {
            FinishAlignAnimation(commit: true);
            base.CancelDrag();
        }

        private void TryAlign(string axisLabel, CameraComponent camera)
        {
            GraphNode? selected = EditorGlobals.SelectedNode;
            GameGraph? graph = EditorGlobals.CurrentGraph;
            if (selected == null || graph == null || RootNode == null)
                return;

            Vector3 axisX = GizmoDragMath.SafeNormalize(RootNode.WorldMatrix.Row0.Xyz, Vector3.UnitX);
            Vector3 axisY = GizmoDragMath.SafeNormalize(RootNode.WorldMatrix.Row1.Xyz, Vector3.UnitY);
            Vector3 axisZ = GizmoDragMath.SafeNormalize(RootNode.WorldMatrix.Row2.Xyz, Vector3.UnitZ);
            Vector3 dir = axisLabel switch
            {
                "X+" => axisX,
                "X-" => -axisX,
                "Y+" => axisY,
                "Y-" => -axisY,
                "Z+" => axisZ,
                "Z-" => -axisZ,
                _ => Vector3.Zero
            };
            if (dir.LengthSquared < 1e-8f)
                return;
            dir.Normalize();

            Vector3 origin = GizmoDragMath.ComposeWorldTranslation(selected);
            float supportAlong = Vector3.Dot(origin, dir);
            if (TryCollectMeshWorldBounds(selected, out BoundingBox bounds))
                supportAlong = SupportAlong(bounds, dir);

            Vector3 originOnAxis = origin + dir * (supportAlong - Vector3.Dot(origin, dir));
            Vector3 rayStart = originOnAxis + dir * RayEpsilon;

            var ignore = new HashSet<GraphNode> { selected };
            ignore.Add(RootNode);
            if (camera.Owner != null)
                ignore.Add(camera.Owner);

            if (!TryRaycastAlignHit(graph, rayStart, dir, ignore, out Vector3 hitPos, out Vector3 hitNormal))
                return;

            if (GizmoGlobals.AlignToNormal && GizmoGlobals.SmartAlign)
                hitNormal = SampleSmartAlignNormal(graph, rayStart, dir, ignore, hitPos, hitNormal);

            // Finish any in-flight align first so a second click starts from the seated pose.
            if (_animating)
                FinishAlignAnimation(commit: true);

            Vector3 startPos = selected.LocalPosition;
            Matrix4 startRotMat = selected.LocalRotation;
            Quaternion startRot = Quaternion.Normalize(startRotMat.ExtractRotation());

            ApplyAlignTarget(selected, dir, hitPos, hitNormal);

            Vector3 endPos = selected.LocalPosition;
            Matrix4 endRotMat = selected.LocalRotation;
            Quaternion endRot = Quaternion.Normalize(endRotMat.ExtractRotation());
            // Pick the quaternion hemisphere closest to the start so slerp never takes the long way.
            endRot = ShortestHemisphere(startRot, endRot);
            float rotDot = QuaternionDot(startRot, endRot);

            bool moved = (endPos - startPos).LengthSquared > 1e-12f
                || rotDot < 0.9999f;
            if (!moved)
            {
                selected.LocalPosition = startPos;
                selected.LocalRotation = startRotMat;
                GizmoDragMath.SyncWorldTransform(selected);
                return;
            }

            selected.LocalPosition = startPos;
            selected.LocalRotation = startRotMat;
            GizmoDragMath.SyncWorldTransform(selected);

            GizmoTransformHistory.Capture(selected, "Align");

            _animNode = selected;
            _animStartPos = startPos;
            _animEndPos = endPos;
            _animStartRot = startRot;
            _animEndRot = endRot;
            _animStartRotMat = startRotMat;
            _animEndRotMat = Matrix4.CreateFromQuaternion(endRot);
            _animStartStamp = NowSeconds();
            _animating = true;

            Vector3 worldPos = GizmoDragMath.ComposeWorldTranslation(selected);
            Position = worldPos;
            RootNode.LocalPosition = worldPos;
        }

        private static void ApplyAlignTarget(GraphNode selected, Vector3 dir, Vector3 hitPos, Vector3 hitNormal)
        {
            bool alignToNormal = GizmoGlobals.AlignToNormal && hitNormal.LengthSquared > 1e-8f;
            if (alignToNormal)
            {
                AlignLocalYToWorldNormal(selected, hitNormal);
                GizmoDragMath.SyncWorldTransform(selected);
            }

            // Stay on the original align axis (Y- stays at the same XZ). Sliding along
            // the normal would shove the object sideways on a slope.
            float deltaAlong;
            if (alignToNormal)
            {
                Vector3 n = GizmoDragMath.SafeNormalize(hitNormal, Vector3.UnitY);
                float denom = Vector3.Dot(dir, n);
                if (MathF.Abs(denom) < 1e-6f || !TryGetObbSupportAlong(selected, -n, out float supportIntoSurface))
                    deltaAlong = 0f;
                else
                {
                    // Seat the OBB on the hit plane: min(dot(p, n)) = dot(hit, n).
                    float minAlongN = -supportIntoSurface;
                    deltaAlong = (Vector3.Dot(hitPos, n) - minAlongN) / denom;
                }
            }
            else
            {
                float supportAfter = Vector3.Dot(GizmoDragMath.ComposeWorldTranslation(selected), dir);
                if (TryGetObbSupportAlong(selected, dir, out float obbSupport))
                    supportAfter = obbSupport;
                deltaAlong = Vector3.Dot(hitPos, dir) - supportAfter;
            }

            if (MathF.Abs(deltaAlong) < 1e-6f)
                return;

            Vector3 worldDelta = dir * deltaAlong;
            if (selected.Parent is GraphNode parentNode)
            {
                Matrix4 invParentWorld = Matrix4.Invert(parentNode.WorldMatrix);
                Vector3 localDelta = Vector3.TransformVector(worldDelta, invParentWorld);
                Vector3 next = selected.LocalPosition + localDelta;
                if (float.IsFinite(next.X) && float.IsFinite(next.Y) && float.IsFinite(next.Z))
                    selected.LocalPosition = next;
            }
            else
            {
                Vector3 next = selected.LocalPosition + worldDelta;
                if (float.IsFinite(next.X) && float.IsFinite(next.Y) && float.IsFinite(next.Z))
                    selected.LocalPosition = next;
            }
        }

        private static double NowSeconds() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

        private static float QuaternionDot(Quaternion a, Quaternion b) =>
            a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W;

        /// <summary>Returns <paramref name="to"/> or -<paramref name="to"/> so the path from <paramref name="from"/> is ≤ 180°.</summary>
        private static Quaternion ShortestHemisphere(Quaternion from, Quaternion to)
        {
            if (QuaternionDot(from, to) < 0f)
                return new Quaternion(-to.X, -to.Y, -to.Z, -to.W);
            return to;
        }

        private static Quaternion ShortestSlerp(Quaternion from, Quaternion to, float t)
        {
            to = ShortestHemisphere(from, to);
            return Quaternion.Slerp(from, to, t);
        }

        private void TickAlignAnimation()
        {
            if (!_animating || _animNode == null)
                return;

            float t = (float)((NowSeconds() - _animStartStamp) / AlignDurationSeconds);
            if (t >= 1f)
            {
                ApplyAnimPose(_animNode, 1f);
                FinishAlignAnimation(commit: true);
                return;
            }

            ApplyAnimPose(_animNode, Math.Clamp(t, 0f, 1f));
        }

        private void ApplyAnimPose(GraphNode node, float t)
        {
            if (t >= 1f)
            {
                node.LocalPosition = _animEndPos;
                node.LocalRotation = _animEndRotMat;
            }
            else if (t <= 0f)
            {
                node.LocalPosition = _animStartPos;
                node.LocalRotation = _animStartRotMat;
            }
            else
            {
                node.LocalPosition = Vector3.Lerp(_animStartPos, _animEndPos, t);
                node.LocalRotation = Matrix4.CreateFromQuaternion(
                    ShortestSlerp(_animStartRot, _animEndRot, t));
            }

            GizmoDragMath.SyncWorldTransform(node);
            node.Graph?.InvalidateTransformCache();
        }

        private void FinishAlignAnimation(bool commit)
        {
            if (!_animating)
                return;

            if (_animNode != null)
                ApplyAnimPose(_animNode, 1f);

            _animating = false;
            _animNode = null;
            if (commit)
                GizmoTransformHistory.Commit();
        }

        private static bool TryRaycastAlignHit(
            GameGraph graph,
            Vector3 rayStart,
            Vector3 dir,
            HashSet<GraphNode> ignore,
            out Vector3 hitPos,
            out Vector3 hitNormal)
        {
            hitPos = default;
            hitNormal = default;
            float traveled = 0f;
            const int maxPasses = 32;

            for (int pass = 0; pass < maxPasses; pass++)
            {
                float remaining = RayLength - traveled;
                if (remaining <= RayEpsilon)
                    return false;

                Vector3 start = rayStart + dir * traveled;
                RayCastHit hit = graph.RayCast(
                    start,
                    start + dir * remaining,
                    onlyGizmos: false,
                    ignoreNodes: ignore,
                    ignoreSubtrees: true,
                    query: RayCastQuery.EditorPick);

                if (!hit.Hit)
                    return false;

                if (hit.HitNode != null
                    && (IsAlignIgnoredNode(hit.HitNode) || hit.HitNode.Name == "Editor Camera"))
                {
                    ignore.Add(hit.HitNode);
                    continue;
                }

                if (hit.BackFacing)
                {
                    traveled += hit.Distance + RayEpsilon;
                    continue;
                }

                hitPos = hit.Position;
                hitNormal = hit.Normal;
                return float.IsFinite(hitPos.X) && float.IsFinite(hitPos.Y) && float.IsFinite(hitPos.Z);
            }

            return false;
        }

        /// <summary>
        /// Ring-samples extra raycasts around the first hit and averages similar normals
        /// so a slightly bumpy surface still yields a stable align direction.
        /// Position still uses the original center hit.
        /// </summary>
        private static Vector3 SampleSmartAlignNormal(
            GameGraph graph,
            Vector3 rayStart,
            Vector3 dir,
            HashSet<GraphNode> ignore,
            Vector3 centerHitPos,
            Vector3 centerNormal)
        {
            Vector3 n0 = GizmoDragMath.SafeNormalize(centerNormal, Vector3.UnitY);
            Vector3 accumulated = n0;

            Vector3 tangent = Vector3.Cross(dir, MathF.Abs(dir.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
            tangent = GizmoDragMath.SafeNormalize(tangent, Vector3.UnitX);
            Vector3 bitangent = GizmoDragMath.SafeNormalize(Vector3.Cross(dir, tangent), Vector3.UnitZ);
            tangent = GizmoDragMath.SafeNormalize(Vector3.Cross(bitangent, dir), tangent);

            for (int i = 0; i < SmartAlignRingSamples; i++)
            {
                float ang = (i / (float)SmartAlignRingSamples) * MathF.PI * 2f;
                Vector3 offset = (tangent * MathF.Cos(ang) + bitangent * MathF.Sin(ang)) * SmartAlignRadius;
                var rayIgnore = new HashSet<GraphNode>(ignore);
                if (!TryRaycastAlignHit(graph, rayStart + offset, dir, rayIgnore, out Vector3 extraPos, out Vector3 extraNormal))
                    continue;

                extraNormal = GizmoDragMath.SafeNormalize(extraNormal, n0);
                if (Vector3.Dot(extraNormal, n0) < SmartAlignMinNormalDot)
                    continue;
                if ((extraPos - centerHitPos).LengthSquared > SmartAlignMaxHitDistance * SmartAlignMaxHitDistance)
                    continue;

                accumulated += extraNormal;
            }

            if (accumulated.LengthSquared < 1e-8f)
                return n0;
            accumulated.Normalize();
            return accumulated;
        }

        /// <summary>
        /// Rotates the node in world space so local +Y matches <paramref name="worldNormal"/>,
        /// keeping twist around Y as stable as a from-to rotation allows.
        /// </summary>
        private static void AlignLocalYToWorldNormal(GraphNode node, Vector3 worldNormal)
        {
            Vector3 targetY = GizmoDragMath.SafeNormalize(worldNormal, Vector3.UnitY);
            Vector3 currentY = GizmoDragMath.SafeNormalize(node.WorldMatrix.Row1.Xyz, Vector3.UnitY);
            float dot = Vector3.Dot(currentY, targetY);
            if (dot > 0.9999f)
                return;

            Vector3 axis;
            float angle;
            if (dot < -0.9999f)
            {
                axis = Vector3.Cross(currentY, Vector3.UnitX);
                if (axis.LengthSquared < 1e-8f)
                    axis = Vector3.Cross(currentY, Vector3.UnitZ);
                axis = GizmoDragMath.SafeNormalize(axis, Vector3.UnitZ);
                angle = MathF.PI;
            }
            else
            {
                axis = GizmoDragMath.SafeNormalize(Vector3.Cross(currentY, targetY), Vector3.UnitZ);
                angle = MathF.Acos(MathHelper.Clamp(dot, -1f, 1f));
            }

            Matrix4 delta = Matrix4.CreateFromAxisAngle(axis, angle);
            if (node.Parent is GraphNode parentNode)
            {
                Matrix4 parentWorld = parentNode.WorldMatrix;
                Matrix4 invParentWorld = Matrix4.Invert(parentWorld);
                Matrix4 newWorld = node.LocalRotation * parentWorld * delta;
                Matrix4 newLocal = newWorld * invParentWorld;
                node.LocalRotation = Matrix4.CreateFromQuaternion(newLocal.ExtractRotation());
            }
            else
            {
                node.LocalRotation = node.LocalRotation * delta;
            }
        }

        private static bool IsAlignIgnoredNode(GraphNode node)
        {
            return node.Name is "Align Gizmo"
                or "Gizmo_XP" or "Gizmo_XN"
                or "Gizmo_YP" or "Gizmo_YN"
                or "Gizmo_ZP" or "Gizmo_ZN"
                or "Gizmo_X" or "Gizmo_Y" or "Gizmo_Z"
                or "Gizmo_XY" or "Gizmo_YZ" or "Gizmo_XZ"
                or "Gizmo_RotX" or "Gizmo_RotY" or "Gizmo_RotZ"
                or "Gizmo_Center"
                or "Translation Gizmo" or "Rotation Gizmo" or "Omni Gizmo" or "Scale Gizmo";
        }

        private static float SupportAlong(BoundingBox bounds, Vector3 dir)
        {
            Vector3[] corners = bounds.GetCorners();
            float best = Vector3.Dot(corners[0], dir);
            for (int i = 1; i < corners.Length; i++)
            {
                float d = Vector3.Dot(corners[i], dir);
                if (d > best)
                    best = d;
            }
            return best;
        }

        /// <summary>
        /// Support of mesh local AABBs treated as OBBs (8 transformed corners), not the
        /// enclosing world AABB — required so a rotated box seats on a slope.
        /// </summary>
        private static bool TryGetObbSupportAlong(GraphNode node, Vector3 dir, out float support)
        {
            support = float.NegativeInfinity;
            bool any = false;
            CollectObbSupportRecursive(node, dir, ref support, ref any);
            return any;
        }

        private static void CollectObbSupportRecursive(GraphNode node, Vector3 dir, ref float support, ref bool any)
        {
            foreach (var comp in node.Components)
            {
                Mesh? mesh = comp switch
                {
                    StaticMeshComponent sm => sm.Mesh,
                    SkeletalMeshComponent sk => sk.Mesh,
                    _ => null
                };
                if (mesh == null)
                    continue;

                Matrix4 world = comp.Owner?.WorldMatrix ?? node.WorldMatrix;
                Vector3[] corners = mesh.LocalAABB.GetCorners();
                for (int i = 0; i < corners.Length; i++)
                {
                    Vector3 p = Vector3.TransformPosition(corners[i], world);
                    float d = Vector3.Dot(p, dir);
                    if (!any || d > support)
                        support = d;
                    any = true;
                }
            }

            foreach (var child in node.Children.OfType<GraphNode>())
                CollectObbSupportRecursive(child, dir, ref support, ref any);
        }

        private static bool TryCollectMeshWorldBounds(GraphNode node, out BoundingBox bounds)
        {
            bounds = default;
            bool any = false;
            CollectMeshWorldBoundsRecursive(node, ref bounds, ref any);
            return any;
        }

        private static void CollectMeshWorldBoundsRecursive(GraphNode node, ref BoundingBox bounds, ref bool any)
        {
            foreach (var comp in node.Components)
            {
                Mesh? mesh = comp switch
                {
                    StaticMeshComponent sm => sm.Mesh,
                    SkeletalMeshComponent sk => sk.Mesh,
                    _ => null
                };
                if (mesh == null)
                    continue;

                Matrix4 world = comp.Owner?.WorldMatrix ?? node.WorldMatrix;
                BoundingBox worldBox = mesh.LocalAABB.Transform(world);
                if (!any)
                {
                    bounds = worldBox;
                    any = true;
                }
                else
                {
                    bounds.Merge(worldBox);
                }
            }

            foreach (var child in node.Children.OfType<GraphNode>())
                CollectMeshWorldBoundsRecursive(child, ref bounds, ref any);
        }

        private void SyncVisual(CameraComponent camera)
        {
            EnsureMeshesBuilt();
            if (RootNode == null || EditorGlobals.SelectedNode == null)
                return;

            Position = EditorGlobals.SelectedNode.WorldPosition;
            Vector3 cameraPos = camera.Owner?.WorldPosition ?? Vector3.Zero;
            float distance = Math.Max((Position - cameraPos).Length, 1e-3f);
            RootNode.LocalScale = new Vector3(distance * 0.264f);
            RootNode.LocalPosition = Position;
            RootNode.LocalRotation = EditorGlobals.SpaceMode == GizmoSpace.Local
                ? EditorGlobals.SelectedNode.WorldRotation
                : Matrix4.Identity;
        }

        private void EnsureMeshesBuilt()
        {
            if (RootNode != null && _builtMeshVersion == MeshBuildVersion)
                return;

            if (RootNode != null && EditorGlobals.CurrentGraph?.GizmoRoots.Contains(RootNode) == true)
                EditorGlobals.CurrentGraph.GizmoRoots.Remove(RootNode);

            RootNode = new GraphNode { Name = "Align Gizmo" };

            Mesh xMesh = GizmoVisualStyle.CreateTranslateArrow(GizmoVisualStyle.AxisXOutline);
            Mesh yMesh = GizmoVisualStyle.CreateTranslateArrow(GizmoVisualStyle.AxisYOutline);
            Mesh zMesh = GizmoVisualStyle.CreateTranslateArrow(GizmoVisualStyle.AxisZOutline);

            _xpNode = AddArrow("Gizmo_XP", xMesh, Matrix4.CreateRotationZ(MathHelper.DegreesToRadians(-90)));
            _xnNode = AddArrow("Gizmo_XN", xMesh, Matrix4.CreateRotationZ(MathHelper.DegreesToRadians(90)));
            _ypNode = AddArrow("Gizmo_YP", yMesh, Matrix4.Identity);
            _ynNode = AddArrow("Gizmo_YN", yMesh, Matrix4.CreateRotationX(MathHelper.DegreesToRadians(180)));
            _zpNode = AddArrow("Gizmo_ZP", zMesh, Matrix4.CreateRotationX(MathHelper.DegreesToRadians(90)));
            _znNode = AddArrow("Gizmo_ZN", zMesh, Matrix4.CreateRotationX(MathHelper.DegreesToRadians(-90)));

            _builtMeshVersion = MeshBuildVersion;
        }

        private GraphNode AddArrow(string name, Mesh mesh, Matrix4 localRotation)
        {
            var node = new GraphNode { Name = name };
            node.LocalRotation = localRotation;
            node.AddComponent<StaticMeshComponent>().Mesh = mesh;
            RootNode!.AddChild(node);
            return node;
        }

        public override void Render(GameRenderer renderer, CameraComponent camera)
        {
            TickAlignAnimation();
            EnsureMeshesBuilt();

            if (EditorGlobals.SelectedNode != null)
            {
                SyncVisual(camera);

                if (EditorGlobals.CurrentGraph != null && RootNode != null
                    && !EditorGlobals.CurrentGraph.GizmoRoots.Contains(RootNode))
                    EditorGlobals.CurrentGraph.GizmoRoots.Add(RootNode);
            }
            else if (RootNode != null)
            {
                RootNode.LocalScale = Vector3.One;
                if (EditorGlobals.CurrentGraph != null && EditorGlobals.CurrentGraph.GizmoRoots.Contains(RootNode))
                    EditorGlobals.CurrentGraph.GizmoRoots.Remove(RootNode);
            }
        }
    }
}
