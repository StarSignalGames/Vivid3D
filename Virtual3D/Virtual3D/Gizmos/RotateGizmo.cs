using Virtual3D.World;
using Virtual3D.Draw;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System;
using System.Collections.Generic;

namespace VirtualEditor.Gizmos
{
    /// <summary>
    /// Rotation gizmo.
    ///
    /// Design principles:
    ///   • The click position on the ring is COMPLETELY IGNORED.
    ///     Clicking anywhere on a ring just selects the axis (X, Y, or Z).
    ///
    ///   • On mouse-down we compute _sensitivityVec once:
    ///       the 2D screen vector representing the mouse direction and magnitude
    ///       that produces exactly +1 radian of positive rotation.
    ///
    ///   • On every mouse-move:
    ///       angle = dot(totalMouseDelta, _sensitivityVec) / |_sensitivityVec|²
    ///     This is a pure linear mapping – no arc-tracking, no position-following,
    ///     no circular paths.  Drag consistently in one direction → consistent rotation.
    ///
    ///   OpenTK uses row-vector convention (v' = v * M):
    ///     LOCAL  → LocalRot = deltaRot * _initialNodeRot  (pre-multiply  = local-axis)
    ///     WORLD  → LocalRot = _initialNodeRot * deltaRot  (post-multiply = world-axis)
    /// </summary>
    public class RotateGizmo : GizmoBase
    {
        // ── Node / Mesh refs ──────────────────────────────────────────────────
        private GraphNode? _xNode;
        private GraphNode? _yNode;
        private GraphNode? _zNode;
        private Mesh? _xMesh;
        private Mesh? _yMesh;
        private Mesh? _zMesh;

        // ── Drag state ────────────────────────────────────────────────────────
        private string?  _activeAxis         = null;
        private string?  _previousActiveAxis = null;
        private bool     _isDragging         = false;
        private Matrix4  _initialNodeRot     = Matrix4.Identity;
        private Vector2  _initialMousePos    = Vector2.Zero;

        public override bool IsDragging => _isDragging;

        /// <summary>
        /// 2D screen vector for exactly +1 radian of positive rotation.
        /// Computed once on mouse-down from the ring's geometric best-point.
        /// angle = dot(totalDelta, _sensitivityVec) / |_sensitivityVec|²
        /// </summary>
        private Vector2  _sensitivityVec = Vector2.Zero;
        private Vector3  _dragRotAxis = Vector3.UnitY;
        private Vector3  _dragArcBasisU = Vector3.UnitX;
        private Vector3  _dragArcBasisV = Vector3.UnitZ;
        private float    _dragArcRadius = 1f;
        private float    _dragStartAngleLocal = 0f;
        private Matrix4  _dragGizmoRotation = Matrix4.Identity;

        // ─────────────────────────────────────────────────────────────────────
        // Helpers
        // ─────────────────────────────────────────────────────────────────────

        private Vector2 ProjectToScreen(Vector3 worldPos, CameraComponent camera,
                                         Vector2 viewportSize)
        {
            Matrix4 view = camera.GetViewMatrix();
            Matrix4 proj = camera.GetProjectionMatrix();
            Vector4 clip = new Vector4(worldPos, 1.0f) * view * proj;
            if (clip.W <= 0f) return Vector2.Zero;
            Vector3 ndc = clip.Xyz / clip.W;
            return new Vector2((ndc.X + 1f) * 0.5f * viewportSize.X,
                               (1f - ndc.Y) * 0.5f * viewportSize.Y);
        }

        private void ReorderNodes()
        {
            if (RootNode == null) return;
            string? target = _activeAxis ?? _previousActiveAxis;
            if (string.IsNullOrEmpty(target)) return;

            GraphNode? node = target == "X" ? _xNode
                            : target == "Y" ? _yNode
                            : _zNode;

            if (node != null && RootNode.Children.Contains(node))
            {
                RootNode.Children.Remove(node);
                RootNode.Children.Add(node);
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // Mouse events
        // ─────────────────────────────────────────────────────────────────────

        public override bool OnMouseDown(MouseButton button, Vector2 mousePos,
                                          CameraComponent camera, Vector2 viewportSize)
        {
            if (button != MouseButton.Left
                || EditorGlobals.SelectedNode == null
                || RootNode == null
                || EditorGlobals.CurrentGraph == null)
                return false;

            // Mesh raycast against ring geometry — must be over the ring, not near it.
            if (!GizmoPicker.TryPickGizmoHandle(mousePos, RootNode, camera, viewportSize, out string? handle, out _)
                || !GizmoPicker.TryMapRotateHandle(handle, out string pickedAxis))
                return false;

            _activeAxis         = pickedAxis;
            _previousActiveAxis = _activeAxis;
            _isDragging         = true;
            CaptureRotateBaseline(mousePos, camera, viewportSize);
            GizmoTransformHistory.Capture(EditorGlobals.SelectedNode, "Rotate");
            return true;
        }

        public override bool BlocksScenePick(Vector2 mousePos, CameraComponent camera, Vector2 viewportSize)
        {
            if (RootNode == null || EditorGlobals.SelectedNode == null)
                return false;
            return GizmoPicker.TryPickGizmoHandle(mousePos, RootNode, camera, viewportSize, out string? handle, out _)
                && GizmoPicker.TryMapRotateHandle(handle, out _);
        }

        public override void ReanchorDrag(Vector2 mousePos, CameraComponent camera, Vector2 viewportSize)
        {
            if (!_isDragging || _activeAxis == null || EditorGlobals.SelectedNode == null || RootNode == null)
                return;
            // Preserve _sensitivityVec / drag axis — only reset mouse origin and current pose.
            // Recomputing sensitivity on re-entry was flipping the active drag direction.
            _initialMousePos = mousePos;
            _initialNodeRot = EditorGlobals.SelectedNode.LocalRotation;
            _dragGizmoRotation = RootNode.LocalRotation;
        }

        private void CaptureRotateBaseline(Vector2 mousePos, CameraComponent camera, Vector2 viewportSize)
        {
            if (_activeAxis == null || EditorGlobals.SelectedNode == null || RootNode == null)
                return;

            _initialMousePos    = mousePos;
            _initialNodeRot     = EditorGlobals.SelectedNode.LocalRotation;
            _dragGizmoRotation  = RootNode.LocalRotation;

            // ── Rotation axis in world space ──────────────────────────────────
            //
            // World mode: axis is always a world cardinal unit vector.
            //
            // Local mode: we need the world-space direction of the node's local
            //   X, Y, or Z axis.  In OpenTK's row-vector convention (v' = v*M),
            //   the local X direction in world space is Row0 of WorldMatrix,
            //   which equals TransformNormal(UnitX, WorldMatrix).
            //   (Column0 ≠ Row0 for non-identity rotations – using Column0 here
            //    would give a negated / wrong axis and flip the rotation direction.)
            Vector3 rotAxis;
            if (EditorGlobals.SpaceMode == GizmoSpace.Local)
            {
                // TransformNormal applies the upper-3×3 of mat without translation,
                // and for UnitX it returns Row0.Xyz – the world-space local X axis.
                rotAxis = _activeAxis == "X"
                    ? Vector3.TransformNormal(Vector3.UnitX, RootNode.WorldMatrix).Normalized()
                    : _activeAxis == "Y"
                    ? Vector3.TransformNormal(Vector3.UnitY, RootNode.WorldMatrix).Normalized()
                    : Vector3.TransformNormal(Vector3.UnitZ, RootNode.WorldMatrix).Normalized();
            }
            else
            {
                rotAxis = _activeAxis == "X" ? Vector3.UnitX
                        : _activeAxis == "Y" ? Vector3.UnitY
                        : Vector3.UnitZ;
            }

            // ── Compute _sensitivityVec (best-point screen tangent) ────────────
            //
            // We want the 2D screen vector such that, when the mouse moves along
            // it by |_sensitivityVec| pixels, the rotation angle changes by 1 rad.
            //
            // The best geometric point on the ring to sample is the one whose 3D
            // tangent is most perpendicular to the view direction – i.e. where the
            // ring "moves fastest" on screen.  Sampling here avoids the degenerate
            // tangent that occurs at the ring's visible endpoints when it is edge-on
            // (at those points the tangent points into/out of the screen → zero
            // screen projection).
            //
            // Derivation of bestDir:
            //   tangent(θ) = Cross(rotAxis, r(θ))
            //   |screen_tangent| is maximised when tangent ⊥ camForward.
            //   Cross(rotAxis, r) ⊥ camForward  →  r ∥ camForward⊥rotAxis
            //   bestDir = normalise(camToGizmo - rotAxis*(rotAxis·camToGizmo))
            //           = camToGizmo projected onto the rotation plane, normalised.
            //
            // Then:
            //   bestPoint  = gizmoCenter + bestDir * gizmoRadius
            //   tangent3D  = Cross(rotAxis, bestDir)          (CCW, right-hand rule)
            //   arc-length for 1 radian = gizmoRadius world-units along tangent3D
            //
            // Projecting that world displacement to screen gives _sensitivityVec.

            Vector3 gizmoCenter = RootNode.WorldPosition;
            Vector3 cameraPos   = camera.Owner?.WorldPosition ?? Vector3.Zero;
            Vector3 camToGizmo  = gizmoCenter - cameraPos;
            if (camToGizmo.LengthSquared < 1e-6f) camToGizmo = -Vector3.UnitZ;
            camToGizmo = camToGizmo.Normalized();

            // Project camToGizmo onto the rotation plane (remove component along rotAxis)
            Vector3 bestDir = camToGizmo - rotAxis * Vector3.Dot(rotAxis, camToGizmo);
            if (bestDir.LengthSquared < 1e-4f)
            {
                // Camera is looking almost exactly along the rotation axis.
                // Any on-plane direction works; pick an arbitrary perpendicular.
                bestDir = Vector3.Cross(rotAxis, Vector3.UnitX);
                if (bestDir.LengthSquared < 1e-4f)
                    bestDir = Vector3.Cross(rotAxis, Vector3.UnitY);
            }
            bestDir = bestDir.Normalized();

            // Ring midline radius in world space  (local midline ≈ 0.82 × scale)
            float radius = Math.Max(RootNode.LocalScale.X * 0.82f, 0.001f);

            _dragRotAxis = rotAxis;
            _dragArcRadius = radius;
            GizmoDragMath.GetRingDragBasis(
                mousePos,
                gizmoCenter,
                rotAxis,
                bestDir,
                camera,
                viewportSize,
                out _dragArcBasisU,
                out _dragArcBasisV);

            Vector3 bestPoint = gizmoCenter + _dragArcBasisU * radius;
            Vector3 tangent3D = _dragArcBasisV;

            // Project: displacing gizmoRadius world-units along tangent = 1 radian of arc
            Vector2 screenBase = ProjectToScreen(bestPoint,
                                                  camera, viewportSize);
            Vector2 screenTip  = ProjectToScreen(bestPoint + tangent3D * radius,
                                                  camera, viewportSize);
            _sensitivityVec = screenTip - screenBase;

            // Fallback: camera exactly along rotation axis (ring fully face-on)
            // Use 100 px/rad horizontal drag – arbitrary but consistent.
            if (_sensitivityVec.LengthSquared < 1.0f)
                _sensitivityVec = Vector2.UnitX * 100.0f;

            GraphNode? activeRing = GetActiveRingNode();
            if (activeRing != null)
            {
                Matrix4 invRing = Matrix4.Invert(activeRing.WorldMatrix);
                Vector3 localU = Vector3.TransformNormal(_dragArcBasisU, invRing).Normalized();
                _dragStartAngleLocal = MathF.Atan2(localU.Y, localU.X);
            }

            ReorderNodes();
            UpdateRingVisibility();
            UpdateActiveRingMesh(0f);
        }

        public override void OnMouseMove(Vector2 mousePos, Vector2 delta,
                                          CameraComponent camera, Vector2 viewportSize)
        {
            if (!_isDragging || _activeAxis == null
                || EditorGlobals.SelectedNode == null || RootNode == null)
                return;

            // ── Angle from total mouse displacement ───────────────────────────
            //
            // Project the total mouse displacement since drag-start onto _sensitivityVec.
            //
            // dot(totalDelta, _sensitivityVec) / |_sensitivityVec|²
            //   = scalar projection of totalDelta onto _sensitivityVec direction
            //   = (component of totalDelta along _sensitivityVec) / |_sensitivityVec|
            //   = pixels moved in the sensitivity direction  ÷  pixels-per-radian
            //   = angle in radians
            //
            // This is purely linear – no position-tracking, no arc-following.
            Vector2 totalDelta = mousePos - _initialMousePos;
            float sensLenSq = _sensitivityVec.LengthSquared;
            if (sensLenSq < 1e-4f)
                return;
            float angle = Vector2.Dot(totalDelta, _sensitivityVec) / sensLenSq;

            if (GizmoGlobals.RotateStepMode)
                angle = GizmoSnap.SnapRotationRadians(angle, GizmoGlobals.RotateStepDegrees);

            // ── Apply rotation ────────────────────────────────────────────────
            //
            // OpenTK row-vector convention (v' = v * M):
            //
            //   LOCAL mode  – rotate around the node's own local axis:
            //     v_world = v_local * LocalRot
            //     Applying deltaRot in local space means pre-multiplying:
            //       LocalRot_new = deltaRot * LocalRot_old
            //
            //   WORLD mode  – rotate around a world cardinal axis:
            //     World-space rotation is a post-multiplication:
            //       WorldRot_new = WorldRot_old * deltaRot
            //     For no-parent node (WorldRot = LocalRot):
            //       LocalRot_new = _initialNodeRot * deltaRot
            //     With parent  (WorldRot = LocalRot * ParentWorldRot):
            //       LocalRot_new = _initialNodeRot * parentWorld * deltaRot * inv(parentWorld)
            if (EditorGlobals.SpaceMode == GizmoSpace.Local)
            {
                Vector3 localAxis = _activeAxis == "X" ? Vector3.UnitX
                                  : _activeAxis == "Y" ? Vector3.UnitY
                                  : Vector3.UnitZ;
                Matrix4 deltaRot = Matrix4.CreateFromAxisAngle(localAxis, angle);

                // PRE-multiply: local-axis rotation in row-vector convention
                EditorGlobals.SelectedNode.LocalRotation = deltaRot * _initialNodeRot;
            }
            else
            {
                Vector3 worldAxis = _activeAxis == "X" ? Vector3.UnitX
                                  : _activeAxis == "Y" ? Vector3.UnitY
                                  : Vector3.UnitZ;
                Matrix4 deltaRot = Matrix4.CreateFromAxisAngle(worldAxis, angle);

                if (EditorGlobals.SelectedNode.Parent is GraphNode parentNode)
                {
                    // Convert world-space delta into parent-local space.
                    // WorldRot = LocalRot * ParentWorldRot  (row-vector)
                    // WorldRot_new = WorldRot_old * deltaRot
                    // LocalRot_new = WorldRot_new * inv(ParentWorldRot)
                    //              = _initialNodeRot * parentWorld * deltaRot * invParentWorld
                    Matrix4 parentWorld    = parentNode.WorldMatrix;
                    Matrix4 invParentWorld = Matrix4.Invert(parentWorld);
                    Matrix4 initialWorld   = _initialNodeRot * parentWorld;
                    Matrix4 newWorld       = initialWorld * deltaRot;
                    Matrix4 newLocal       = newWorld * invParentWorld;
                    EditorGlobals.SelectedNode.LocalRotation =
                        Matrix4.CreateFromQuaternion(newLocal.ExtractRotation());
                }
                else
                {
                    // POST-multiply: world-axis rotation in row-vector convention
                    EditorGlobals.SelectedNode.LocalRotation = _initialNodeRot * deltaRot;
                }
            }

            // Keep gizmo position in sync; orientation stays frozen until mouse-up.
            // World matrices are baked on the present-thread 3D kick — do not
            // UpdateWorldTransform here (races overlapped Vulkan record).
            RootNode.LocalRotation = _dragGizmoRotation;
            SyncForwardIndicator(_forwardNode, RootNode.LocalRotation);
            RootNode.LocalPosition = GizmoDragMath.ComposeWorldTranslation(EditorGlobals.SelectedNode);

            _dragArcRadius = Math.Max(RootNode.LocalScale.X * 0.82f, 0.001f);

            GizmoDragMath.GetRotateReferenceArc(_activeAxis!, RootNode, out Vector3 refU, out Vector3 refV);
            SetRotateVisual(
                _activeAxis!,
                GizmoDragMath.ComposeWorldTranslation(EditorGlobals.SelectedNode),
                _dragRotAxis,
                _dragArcBasisU,
                _dragArcBasisV,
                refU,
                refV,
                0f,
                _dragArcRadius,
                angle,
                GizmoGlobals.RotateStepMode);

            UpdateRingVisibility();
            UpdateActiveRingMesh(angle);
        }

        public override void CancelDrag()
        {
            _isDragging = false;
            _activeAxis = null;
            ClearDragVisual();
            RestoreDefaultRingMeshes();
            UpdateRingVisibility();
        }

        public override void OnMouseUp(MouseButton button)
        {
            if (button == MouseButton.Left)
            {
                GizmoTransformHistory.Commit();
                CancelDrag();
            }
        }

        private void UpdateRingVisibility()
        {
            if (_xNode == null || _yNode == null || _zNode == null) return;

            bool collapse = _isDragging && _activeAxis != null;
            SetRingVisible(_xNode, !collapse || _activeAxis == "X");
            SetRingVisible(_yNode, !collapse || _activeAxis == "Y");
            SetRingVisible(_zNode, !collapse || _activeAxis == "Z");
        }

        private static void SetRingVisible(GraphNode node, bool visible)
        {
            var mesh = node.GetComponent<StaticMeshComponent>();
            if (mesh != null)
                mesh.IsVisible = visible;
        }

        private GraphNode? GetActiveRingNode() =>
            _activeAxis == "X" ? _xNode
            : _activeAxis == "Y" ? _yNode
            : _activeAxis == "Z" ? _zNode
            : null;

        private void UpdateActiveRingMesh(float angleRad)
        {
            if (!_isDragging || _activeAxis == null) return;

            GraphNode? node = GetActiveRingNode();
            if (node == null) return;

            var comp = node.GetComponent<StaticMeshComponent>();
            if (comp == null) return;

            Vector4 outline = _activeAxis == "X" ? GizmoVisualStyle.AxisXOutline
                            : _activeAxis == "Y" ? GizmoVisualStyle.AxisYOutline
                            : GizmoVisualStyle.AxisZOutline;
            float notchStep = GizmoVisualStyle.GetRotateNotchStepDegrees(GizmoGlobals.RotateStepMode);
            float sweepAngle = GizmoDragMath.GetRingMeshSweepAngle(_activeAxis, angleRad);
            Mesh newMesh = GizmoVisualStyle.CreateInteractiveRing(
                outline, _dragStartAngleLocal, sweepAngle, notchStep);

            ReplaceRingMesh(comp, newMesh);
        }

        private void RestoreDefaultRingMeshes()
        {
            RestoreRingMesh(_xNode, ref _xMesh, GizmoVisualStyle.AxisXOutline);
            RestoreRingMesh(_yNode, ref _yMesh, GizmoVisualStyle.AxisYOutline);
            RestoreRingMesh(_zNode, ref _zMesh, GizmoVisualStyle.AxisZOutline);
        }

        private void RestoreRingMesh(GraphNode? node, ref Mesh? meshRef, Vector4 outlineColor)
        {
            if (node == null) return;

            var comp = node.GetComponent<StaticMeshComponent>();
            if (comp == null) return;

            if (meshRef == null)
                meshRef = GizmoVisualStyle.CreateIdleRing(outlineColor);

            ReplaceRingMesh(comp, meshRef);
        }

        private void ReplaceRingMesh(StaticMeshComponent comp, Mesh newMesh)
        {
            Mesh? old = comp.Mesh;
            comp.Mesh = newMesh;
            if (old != null && old != newMesh && old.IsInteractive)
            {
                System.Console.WriteLine($"[RotateGizmo] Disposing interactive old mesh {old.GetHashCode()}");
                old.Dispose();
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // Render / Setup
        // ─────────────────────────────────────────────────────────────────────

        private const int MeshBuildVersion = 5;
        private int _builtMeshVersion = -1;

        private GraphNode? _forwardNode;
        private Mesh? _forwardMesh;

        private void EnsureMeshesBuilt()
        {
            if (RootNode != null && _builtMeshVersion == MeshBuildVersion)
                return;

            if (RootNode != null && EditorGlobals.CurrentGraph?.GizmoRoots.Contains(RootNode) == true)
                EditorGlobals.CurrentGraph.GizmoRoots.Remove(RootNode);

            RootNode = new GraphNode { Name = "Rotation Gizmo" };

            _xMesh = GizmoVisualStyle.CreateIdleRing(GizmoVisualStyle.AxisXOutline);
            _yMesh = GizmoVisualStyle.CreateIdleRing(GizmoVisualStyle.AxisYOutline);
            _zMesh = GizmoVisualStyle.CreateIdleRing(GizmoVisualStyle.AxisZOutline);
            _forwardMesh = GizmoVisualStyle.CreateForwardIndicator();

            _xNode = new GraphNode { Name = "Gizmo_RotX" };
            _xNode.LocalRotation = Matrix4.CreateRotationY(MathHelper.DegreesToRadians(90));
            _xNode.AddComponent<StaticMeshComponent>().Mesh = _xMesh;
            RootNode.AddChild(_xNode);

            _yNode = new GraphNode { Name = "Gizmo_RotY" };
            _yNode.LocalRotation = Matrix4.CreateRotationX(MathHelper.DegreesToRadians(90));
            _yNode.AddComponent<StaticMeshComponent>().Mesh = _yMesh;
            RootNode.AddChild(_yNode);

            _zNode = new GraphNode { Name = "Gizmo_RotZ" };
            _zNode.AddComponent<StaticMeshComponent>().Mesh = _zMesh;
            RootNode.AddChild(_zNode);

            _forwardNode = new GraphNode { Name = "Gizmo_Forward" };
            _forwardNode.AddComponent<StaticMeshComponent>().Mesh = _forwardMesh;
            RootNode.AddChild(_forwardNode);

            _builtMeshVersion = MeshBuildVersion;
        }

        public override void Render(GameRenderer renderer, CameraComponent camera)
        {
            EnsureMeshesBuilt();

            if (EditorGlobals.SelectedNode != null)
            {
                Position = _isDragging
                    ? GizmoDragMath.ComposeWorldTranslation(EditorGlobals.SelectedNode)
                    : EditorGlobals.SelectedNode.WorldPosition;

                Vector3 cameraPos   = camera.Owner?.WorldPosition ?? Vector3.Zero;
                float   distance    = (Position - cameraPos).Length;
                float   scaleFactor = distance * 0.264f;

                RootNode.LocalScale    = new Vector3(scaleFactor);
                RootNode.LocalPosition = Position;
                RootNode.LocalRotation = _isDragging
                    ? _dragGizmoRotation
                    : EditorGlobals.SpaceMode == GizmoSpace.Local
                        ? EditorGlobals.SelectedNode.WorldRotation
                        : Matrix4.Identity;

                SyncForwardIndicator(_forwardNode, RootNode.LocalRotation);

                if (!_isDragging)
                    RootNode.UpdateWorldTransform(Matrix4.Identity);
                ReorderNodes();
                UpdateRingVisibility();

                if (EditorGlobals.CurrentGraph != null
                    && !EditorGlobals.CurrentGraph.GizmoRoots.Contains(RootNode))
                    EditorGlobals.CurrentGraph.GizmoRoots.Add(RootNode);
            }
            else
            {
                RootNode.LocalScale = Vector3.One;
                if (EditorGlobals.CurrentGraph != null
                    && EditorGlobals.CurrentGraph.GizmoRoots.Contains(RootNode))
                    EditorGlobals.CurrentGraph.GizmoRoots.Remove(RootNode);
            }
        }
    }
}
