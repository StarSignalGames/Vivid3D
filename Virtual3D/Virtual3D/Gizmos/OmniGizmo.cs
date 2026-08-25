using Virtual3D.World;
using Virtual3D.Draw;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System;
using System.Collections.Generic;

namespace VirtualEditor.Gizmos
{
    /// <summary>
    /// Combined translate + rotate gizmo using the same meshes and drag behavior as the dedicated tools.
    /// </summary>
    public class OmniGizmo : GizmoBase
    {
        private const int MeshBuildVersion = 8;

        private GraphNode? _xNode;
        private GraphNode? _yNode;
        private GraphNode? _zNode;
        private GraphNode? _rotXNode;
        private GraphNode? _rotYNode;
        private GraphNode? _rotZNode;
        private GraphNode? _centerNode;
        private GraphNode? _forwardNode;

        private Mesh? _xMesh;
        private Mesh? _yMesh;
        private Mesh? _zMesh;
        private Mesh? _rotXMesh;
        private Mesh? _rotYMesh;
        private Mesh? _rotZMesh;
        private Mesh? _centerMesh;
        private Mesh? _forwardMesh;
        private int _builtMeshVersion = -1;

        private string? _activeAction;
        private string? _activeAxis;
        private string? _previousActiveAxis;
        private bool _isDragging;

        private Vector3 _initialNodePos = Vector3.Zero;
        private Vector3 _initialWorldNodePos = Vector3.Zero;
        private Vector3 _initialPivotWorld = Vector3.Zero;
        private List<GizmoMultiTransform.PoseBaseline> _baselines = new();
        private Vector3 _dragPlaneNormal = Vector3.UnitY;
        private float _initialAxisDistance;
        private Vector3 _lastGoodWorldDelta = Vector3.Zero;

        private Matrix4 _initialNodeRot = Matrix4.Identity;
        private Vector2 _initialMousePos = Vector2.Zero;
        private Vector2 _sensitivityVec = Vector2.Zero;
        private Vector3 _dragRotAxis = Vector3.UnitY;
        private Vector3 _dragArcBasisU = Vector3.UnitX;
        private Vector3 _dragArcBasisV = Vector3.UnitZ;
        private float _dragArcRadius = 1f;
        private float _dragStartAngleLocal;
        private Matrix4 _dragGizmoRotation = Matrix4.Identity;

        public override bool IsDragging => _isDragging;

        private Vector2 ProjectToScreen(Vector3 worldPos, CameraComponent camera, Vector2 viewportSize)
        {
            Matrix4 view = camera.GetViewMatrix();
            Matrix4 proj = camera.GetProjectionMatrix();
            Vector4 clip = new Vector4(worldPos, 1.0f) * view * proj;
            if (clip.W <= 0f) return Vector2.Zero;
            Vector3 ndc = clip.Xyz / clip.W;
            return new Vector2((ndc.X + 1f) * 0.5f * viewportSize.X,
                               (1f - ndc.Y) * 0.5f * viewportSize.Y);
        }

        private Vector3 GetRotateAxisWorld()
        {
            if (EditorGlobals.SpaceMode == GizmoSpace.Local)
            {
                return _activeAxis == "X"
                    ? Vector3.TransformNormal(Vector3.UnitX, RootNode!.WorldMatrix).Normalized()
                    : _activeAxis == "Y"
                    ? Vector3.TransformNormal(Vector3.UnitY, RootNode!.WorldMatrix).Normalized()
                    : Vector3.TransformNormal(Vector3.UnitZ, RootNode!.WorldMatrix).Normalized();
            }

            return _activeAxis == "X" ? Vector3.UnitX
                : _activeAxis == "Y" ? Vector3.UnitY
                : Vector3.UnitZ;
        }

        private void BeginRotateDrag(
            Vector2 mousePos,
            Vector3 rotAxis,
            Vector3 gizmoCenter,
            Vector3 cameraPos,
            CameraComponent camera,
            Vector2 viewportSize)
        {
            Vector3 camToGizmo = gizmoCenter - cameraPos;
            if (camToGizmo.LengthSquared < 1e-6f) camToGizmo = -Vector3.UnitZ;
            camToGizmo = camToGizmo.Normalized();

            Vector3 bestDir = camToGizmo - rotAxis * Vector3.Dot(rotAxis, camToGizmo);
            if (bestDir.LengthSquared < 1e-4f)
            {
                bestDir = Vector3.Cross(rotAxis, Vector3.UnitX);
                if (bestDir.LengthSquared < 1e-4f)
                    bestDir = Vector3.Cross(rotAxis, Vector3.UnitY);
            }
            bestDir = bestDir.Normalized();

            _dragRotAxis = rotAxis;
            _dragArcRadius = Math.Max(RootNode!.LocalScale.X * GizmoVisualStyle.RingRadius, 0.001f);
            GizmoDragMath.GetRingDragBasis(
                mousePos,
                gizmoCenter,
                rotAxis,
                bestDir,
                camera,
                viewportSize,
                out _dragArcBasisU,
                out _dragArcBasisV);

            Vector3 bestPoint = gizmoCenter + _dragArcBasisU * _dragArcRadius;
            Vector3 tangent3D = _dragArcBasisV;
            Vector2 screenBase = ProjectToScreen(bestPoint, camera, viewportSize);
            Vector2 screenTip = ProjectToScreen(bestPoint + tangent3D * _dragArcRadius, camera, viewportSize);
            _sensitivityVec = screenTip - screenBase;
            if (_sensitivityVec.LengthSquared < 1.0f)
                _sensitivityVec = Vector2.UnitX * 100.0f;
        }

        private static string GetRingPlane(string axis) =>
            axis == "X" ? "YZ" : axis == "Y" ? "XZ" : "XY";

        private static void ApplyRotateGizmoNodeRotation(GraphNode node, string axis)
        {
            node.LocalRotation = axis switch
            {
                "X" => Matrix4.CreateRotationY(MathHelper.DegreesToRadians(90)),
                "Y" => Matrix4.CreateRotationX(MathHelper.DegreesToRadians(90)),
                _ => Matrix4.Identity
            };
        }

        private void ResetRingNodeRotations()
        {
            if (_rotXNode != null) _rotXNode.LocalRotation = Matrix4.Identity;
            if (_rotYNode != null) _rotYNode.LocalRotation = Matrix4.Identity;
            if (_rotZNode != null) _rotZNode.LocalRotation = Matrix4.Identity;
        }

        private void BeginRotateDragSession(Vector2 mousePos, CameraComponent camera, Vector2 viewportSize)
        {
            GraphNode? activeRing = GetActiveRingNode();
            if (activeRing != null)
            {
                ApplyRotateGizmoNodeRotation(activeRing, _activeAxis!);
                RootNode!.UpdateWorldTransform(Matrix4.Identity);
            }

            Vector3 rotAxis = GetRotateAxisWorld();
            Vector3 cameraPos = camera.Owner?.WorldPosition ?? Vector3.Zero;
            BeginRotateDrag(mousePos, rotAxis, RootNode!.WorldPosition, cameraPos, camera, viewportSize);

            if (activeRing != null)
            {
                Matrix4 invRing = Matrix4.Invert(activeRing.WorldMatrix);
                Vector3 localU = Vector3.TransformNormal(_dragArcBasisU, invRing).Normalized();
                _dragStartAngleLocal = MathF.Atan2(localU.Y, localU.X);
            }

            ReorderRingNodes();
            UpdateGizmoVisibility();
            UpdateActiveRingMesh(0f);
        }

        public override bool OnMouseDown(MouseButton button, Vector2 mousePos, CameraComponent camera, Vector2 viewportSize)
        {
            if (button != MouseButton.Left || EditorGlobals.SelectedNode == null || RootNode == null || EditorGlobals.CurrentGraph == null)
                return false;

            // Single mesh raycast — activate only when the cursor is over a handle.
            if (!GizmoPicker.TryPickGizmoHandle(mousePos, RootNode, camera, viewportSize, out string? handle, out _))
                return false;

            if (GizmoPicker.TryMapTranslateHandle(handle, out string translateAxis) && translateAxis.Length == 1)
            {
                _activeAction = "Translate";
                _activeAxis = translateAxis;
                _isDragging = true;
                CaptureOmniTranslateBaseline(mousePos, camera, viewportSize);
                GizmoTransformHistory.CaptureSelection("Move");
                UpdateGizmoVisibility();
                return true;
            }

            if (GizmoPicker.TryMapRotateHandle(handle, out string rotateAxis))
            {
                _activeAction = "Rotate";
                _activeAxis = rotateAxis;
                _previousActiveAxis = rotateAxis;
                _isDragging = true;
                _initialMousePos = mousePos;
                _initialNodeRot = EditorGlobals.SelectedNode.LocalRotation;
                _baselines = GizmoMultiTransform.CaptureBaselines();
                _initialPivotWorld = _baselines.Count > 0
                    ? GizmoMultiTransform.CentroidWorld(_baselines)
                    : GizmoDragMath.ComposeWorldTranslation(EditorGlobals.SelectedNode);
                _dragGizmoRotation = RootNode.LocalRotation;

                BeginRotateDragSession(mousePos, camera, viewportSize);
                GizmoTransformHistory.CaptureSelection("Rotate");
                return true;
            }

            return false;
        }

        public override bool BlocksScenePick(Vector2 mousePos, CameraComponent camera, Vector2 viewportSize)
        {
            if (RootNode == null || EditorGlobals.SelectedNode == null)
                return false;
            if (!GizmoPicker.TryPickGizmoHandle(mousePos, RootNode, camera, viewportSize, out string? handle, out _))
                return false;
            return (GizmoPicker.TryMapTranslateHandle(handle, out string t) && t.Length == 1)
                || GizmoPicker.TryMapRotateHandle(handle, out _);
        }

        private void CaptureOmniTranslateBaseline(Vector2 mousePos, CameraComponent camera, Vector2 viewportSize)
        {
            if (_activeAxis == null || EditorGlobals.SelectedNode == null || RootNode == null)
                return;

            _baselines = GizmoMultiTransform.CaptureBaselines();
            _initialNodePos = EditorGlobals.SelectedNode.LocalPosition;
            _initialPivotWorld = _baselines.Count > 0
                ? GizmoMultiTransform.CentroidWorld(_baselines)
                : GizmoDragMath.ComposeWorldTranslation(EditorGlobals.SelectedNode);
            _initialWorldNodePos = _initialPivotWorld;
            _lastGoodWorldDelta = Vector3.Zero;

            Vector3 axisX = RootNode.WorldMatrix.Row0.Xyz.Normalized();
            Vector3 axisY = RootNode.WorldMatrix.Row1.Xyz.Normalized();
            Vector3 axisZ = RootNode.WorldMatrix.Row2.Xyz.Normalized();
            Vector3 targetAxis = _activeAxis == "X" ? axisX : (_activeAxis == "Y" ? axisY : axisZ);
            Vector3 cameraPos = camera.Owner?.WorldPosition ?? Vector3.Zero;
            _dragPlaneNormal = GizmoDragMath.GetCameraFacingAxisPlaneNormal(targetAxis, _initialWorldNodePos, cameraPos);
            if (!GizmoDragMath.TryGetAxisDragDistance(
                    mousePos, targetAxis, _initialWorldNodePos, _dragPlaneNormal, camera, viewportSize, out _initialAxisDistance))
                _initialAxisDistance = 0f;
        }

        public override void OnMouseMove(Vector2 mousePos, Vector2 delta, CameraComponent camera, Vector2 viewportSize)
        {
            if (!_isDragging || _activeAxis == null || EditorGlobals.SelectedNode == null || RootNode == null)
                return;

            if (_activeAction == "Translate")
            {
                Vector3 axisX = RootNode.WorldMatrix.Row0.Xyz.Normalized();
                Vector3 axisY = RootNode.WorldMatrix.Row1.Xyz.Normalized();
                Vector3 axisZ = RootNode.WorldMatrix.Row2.Xyz.Normalized();
                Vector3 targetAxis = _activeAxis == "X" ? axisX : (_activeAxis == "Y" ? axisY : axisZ);
                Vector3 worldDelta = _lastGoodWorldDelta;

                if (GizmoDragMath.TryGetAxisDragDistance(
                        mousePos, targetAxis, _initialWorldNodePos, _dragPlaneNormal, camera, viewportSize, out float along))
                {
                    worldDelta = targetAxis * (along - _initialAxisDistance);
                    _lastGoodWorldDelta = worldDelta;
                }

                if (GizmoGlobals.TranslateStepMode)
                    worldDelta = GizmoSnap.SnapAxisDelta(worldDelta, targetAxis, GizmoGlobals.TranslateStepDegrees);

                if (_baselines.Count > 0)
                    GizmoMultiTransform.ApplyWorldTranslation(_baselines, worldDelta);
                else if (EditorGlobals.SelectedNode.Parent is GraphNode parentNode)
                {
                    Matrix4 invParentWorld = Matrix4.Invert(parentNode.WorldMatrix);
                    Vector3 localDelta = Vector3.TransformVector(worldDelta, invParentWorld);
                    EditorGlobals.SelectedNode.LocalPosition = _initialNodePos + localDelta;
                }
                else
                {
                    EditorGlobals.SelectedNode.LocalPosition = _initialNodePos + worldDelta;
                }

                Vector3 worldPos = _initialPivotWorld + worldDelta;
                Position = worldPos;
                RootNode.LocalPosition = worldPos;

                GizmoDragMath.BuildTranslateVisualEndpoints(
                    _initialPivotWorld,
                    worldPos,
                    _activeAxis,
                    axisX,
                    axisY,
                    axisZ,
                    out Vector3 visualStart,
                    out Vector3 visualEnd,
                    out float moveDistance);
                SetTranslateVisual(
                    _activeAxis,
                    visualStart,
                    visualEnd,
                    moveDistance,
                    GizmoGlobals.TranslateStepMode);
            }
            else if (_activeAction == "Rotate")
            {
                Vector2 totalDelta = mousePos - _initialMousePos;
                float sensLenSq = _sensitivityVec.LengthSquared;
                if (sensLenSq < 1e-6f)
                    return;
                float angle = Vector2.Dot(totalDelta, _sensitivityVec) / sensLenSq;

                if (GizmoGlobals.RotateStepMode)
                    angle = GizmoSnap.SnapRotationRadians(angle, GizmoGlobals.RotateStepDegrees);

                // Multi-select: orbit group around centroid on the active gizmo axis
                // (world cardinal or primary-local — already in _dragRotAxis).
                if (_baselines.Count > 1)
                {
                    GizmoMultiTransform.ApplyWorldRotationAroundPivot(
                        _baselines, _initialPivotWorld, _dragRotAxis, angle);
                }
                else if (EditorGlobals.SpaceMode == GizmoSpace.Local)
                {
                    Vector3 localAxis = _activeAxis == "X" ? Vector3.UnitX
                                      : _activeAxis == "Y" ? Vector3.UnitY
                                      : Vector3.UnitZ;
                    Matrix4 deltaRot = Matrix4.CreateFromAxisAngle(localAxis, angle);
                    EditorGlobals.SelectedNode.LocalRotation = deltaRot * _initialNodeRot;
                }
                else
                {
                    Vector3 worldAxis = _activeAxis == "X" ? Vector3.UnitX
                                      : _activeAxis == "Y" ? Vector3.UnitY
                                      : Vector3.UnitZ;

                    if (EditorGlobals.SelectedNode.Parent is GraphNode parentNode)
                    {
                        Matrix4 deltaRot = Matrix4.CreateFromAxisAngle(worldAxis, angle);
                        Matrix4 parentWorld = parentNode.WorldMatrix;
                        Matrix4 invParentWorld = Matrix4.Invert(parentWorld);
                        Matrix4 initialWorld = _initialNodeRot * parentWorld;
                        Matrix4 newWorld = initialWorld * deltaRot;
                        Matrix4 newLocal = newWorld * invParentWorld;
                        EditorGlobals.SelectedNode.LocalRotation =
                            Matrix4.CreateFromQuaternion(newLocal.ExtractRotation());
                    }
                    else
                    {
                        Matrix4 deltaRot = Matrix4.CreateFromAxisAngle(worldAxis, angle);
                        EditorGlobals.SelectedNode.LocalRotation = _initialNodeRot * deltaRot;
                    }
                }

                RootNode.LocalRotation = _dragGizmoRotation;
                SyncForwardIndicator(_forwardNode, RootNode.LocalRotation);
                RootNode.LocalPosition = _baselines.Count > 1
                    ? _initialPivotWorld
                    : GizmoDragMath.ComposeWorldTranslation(EditorGlobals.SelectedNode);

                _dragArcRadius = Math.Max(RootNode.LocalScale.X * GizmoVisualStyle.RingRadius, 0.001f);

                GizmoDragMath.GetRotateReferenceArc(_activeAxis!, RootNode, out Vector3 refU, out Vector3 refV);
                SetRotateVisual(
                    _activeAxis!,
                    RootNode.LocalPosition,
                    _dragRotAxis,
                    _dragArcBasisU,
                    _dragArcBasisV,
                    refU,
                    refV,
                    0f,
                    _dragArcRadius,
                    angle,
                    GizmoGlobals.RotateStepMode);

                UpdateGizmoVisibility();
                UpdateActiveRingMesh(angle);
            }
        }

        public override void CancelDrag()
        {
            _isDragging = false;
            _activeAxis = null;
            _activeAction = null;
            ClearDragVisual();
            ResetRingNodeRotations();
            RestoreDefaultRingMeshes();
            UpdateGizmoVisibility();
        }

        public override void ReanchorDrag(Vector2 mousePos, CameraComponent camera, Vector2 viewportSize)
        {
            if (!_isDragging || _activeAxis == null || EditorGlobals.SelectedNode == null || RootNode == null)
                return;

            if (_activeAction == "Translate")
            {
            // Keep the frozen drag plane; only re-baseline distances so re-entry doesn't jump/flip.
                _baselines = GizmoMultiTransform.CaptureBaselines();
                _initialNodePos = EditorGlobals.SelectedNode.LocalPosition;
                _initialPivotWorld = _baselines.Count > 0
                    ? GizmoMultiTransform.CentroidWorld(_baselines)
                    : GizmoDragMath.ComposeWorldTranslation(EditorGlobals.SelectedNode);
                _initialWorldNodePos = _initialPivotWorld;
                _lastGoodWorldDelta = Vector3.Zero;

                Vector3 axisX = RootNode.WorldMatrix.Row0.Xyz.Normalized();
                Vector3 axisY = RootNode.WorldMatrix.Row1.Xyz.Normalized();
                Vector3 axisZ = RootNode.WorldMatrix.Row2.Xyz.Normalized();
                Vector3 targetAxis = _activeAxis == "X" ? axisX : (_activeAxis == "Y" ? axisY : axisZ);
                if (!GizmoDragMath.TryGetAxisDragDistance(
                        mousePos, targetAxis, _initialWorldNodePos, _dragPlaneNormal, camera, viewportSize, out _initialAxisDistance))
                    _initialAxisDistance = 0f;
            }
            else if (_activeAction == "Rotate")
            {
                // Preserve _sensitivityVec / axis — only reset the mouse origin and current pose.
                _initialMousePos = mousePos;
                _initialNodeRot = EditorGlobals.SelectedNode.LocalRotation;
                _baselines = GizmoMultiTransform.CaptureBaselines();
                _initialPivotWorld = _baselines.Count > 0
                    ? GizmoMultiTransform.CentroidWorld(_baselines)
                    : GizmoDragMath.ComposeWorldTranslation(EditorGlobals.SelectedNode);
                _dragGizmoRotation = RootNode.LocalRotation;
            }
        }

        public override void OnMouseUp(MouseButton button)
        {
            if (button == MouseButton.Left)
            {
                GizmoTransformHistory.Commit();
                CancelDrag();
            }
        }

        private void ReorderRingNodes()
        {
            if (RootNode == null) return;
            string? target = _activeAxis ?? _previousActiveAxis;
            if (string.IsNullOrEmpty(target)) return;

            GraphNode? node = target == "X" ? _rotXNode
                            : target == "Y" ? _rotYNode
                            : _rotZNode;

            if (node != null && RootNode.Children.Contains(node))
            {
                RootNode.Children.Remove(node);
                RootNode.Children.Add(node);
            }
        }

        private void UpdateGizmoVisibility()
        {
            if (_xNode == null || _yNode == null || _zNode == null
                || _rotXNode == null || _rotYNode == null || _rotZNode == null
                || _centerNode == null)
                return;

            bool translating = _isDragging && _activeAction == "Translate";
            bool rotating = _isDragging && _activeAction == "Rotate" && _activeAxis != null;

            SetNodeVisible(_xNode, !translating && !rotating);
            SetNodeVisible(_yNode, !translating && !rotating);
            SetNodeVisible(_zNode, !translating && !rotating);
            SetNodeVisible(_centerNode, !translating && !rotating);
            SetNodeVisible(_forwardNode, !translating && !rotating);

            if (rotating)
            {
                SetNodeVisible(_rotXNode, _activeAxis == "X");
                SetNodeVisible(_rotYNode, _activeAxis == "Y");
                SetNodeVisible(_rotZNode, _activeAxis == "Z");
            }
            else
            {
                SetNodeVisible(_rotXNode, !translating);
                SetNodeVisible(_rotYNode, !translating);
                SetNodeVisible(_rotZNode, !translating);
            }
        }

        private static void SetNodeVisible(GraphNode? node, bool visible)
        {
            var mesh = node?.GetComponent<StaticMeshComponent>();
            if (mesh != null)
                mesh.IsVisible = visible;
        }

        private GraphNode? GetActiveRingNode() =>
            _activeAxis == "X" ? _rotXNode
            : _activeAxis == "Y" ? _rotYNode
            : _activeAxis == "Z" ? _rotZNode
            : null;

        private void UpdateActiveRingMesh(float angleRad)
        {
            if (!_isDragging || _activeAction != "Rotate" || _activeAxis == null) return;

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
            RestoreRingMesh(_rotXNode, ref _rotXMesh, GizmoVisualStyle.AxisXOutline, "YZ");
            RestoreRingMesh(_rotYNode, ref _rotYMesh, GizmoVisualStyle.AxisYOutline, "XZ");
            RestoreRingMesh(_rotZNode, ref _rotZMesh, GizmoVisualStyle.AxisZOutline, "XY");
        }

        private void RestoreRingMesh(GraphNode? node, ref Mesh? meshRef, Vector4 outlineColor, string plane)
        {
            if (node == null) return;

            var comp = node.GetComponent<StaticMeshComponent>();
            if (comp == null) return;

            if (meshRef == null)
                meshRef = GizmoVisualStyle.CreateOmniIdleQuarterRing(outlineColor, plane);

            ReplaceRingMesh(comp, meshRef);
        }

        private void ReplaceRingMesh(StaticMeshComponent comp, Mesh newMesh)
        {
            Mesh? old = comp.Mesh;
            comp.Mesh = newMesh;
            if (old != null && old != newMesh && old.IsInteractive)
            {
                System.Console.WriteLine($"[OmniGizmo] Disposing interactive old mesh {old.GetHashCode()}");
                old.Dispose();
            }
        }

        private void EnsureMeshesBuilt()
        {
            if (RootNode != null && _builtMeshVersion == MeshBuildVersion)
                return;

            if (RootNode != null && EditorGlobals.CurrentGraph?.GizmoRoots.Contains(RootNode) == true)
                EditorGlobals.CurrentGraph.GizmoRoots.Remove(RootNode);

            RootNode = new GraphNode { Name = "Omni Gizmo" };

            _xMesh = GizmoVisualStyle.CreateOmniTranslateArrow(GizmoVisualStyle.AxisXOutline);
            _yMesh = GizmoVisualStyle.CreateOmniTranslateArrow(GizmoVisualStyle.AxisYOutline);
            _zMesh = GizmoVisualStyle.CreateOmniTranslateArrow(GizmoVisualStyle.AxisZOutline);

            _rotXMesh = GizmoVisualStyle.CreateOmniIdleQuarterRing(GizmoVisualStyle.AxisXOutline, "YZ");
            _rotYMesh = GizmoVisualStyle.CreateOmniIdleQuarterRing(GizmoVisualStyle.AxisYOutline, "XZ");
            _rotZMesh = GizmoVisualStyle.CreateOmniIdleQuarterRing(GizmoVisualStyle.AxisZOutline, "XY");

            _centerMesh = GizmoVisualStyle.CreateOmniCenterSphere();
            _forwardMesh = GizmoVisualStyle.CreateForwardIndicator();

            _xNode = new GraphNode { Name = "Gizmo_X" };
            _xNode.LocalRotation = Matrix4.CreateRotationZ(MathHelper.DegreesToRadians(-90));
            _xNode.AddComponent<StaticMeshComponent>().Mesh = _xMesh;
            RootNode.AddChild(_xNode);

            _yNode = new GraphNode { Name = "Gizmo_Y" };
            _yNode.AddComponent<StaticMeshComponent>().Mesh = _yMesh;
            RootNode.AddChild(_yNode);

            _zNode = new GraphNode { Name = "Gizmo_Z" };
            _zNode.LocalRotation = Matrix4.CreateRotationX(MathHelper.DegreesToRadians(90));
            _zNode.AddComponent<StaticMeshComponent>().Mesh = _zMesh;
            RootNode.AddChild(_zNode);

            _rotXNode = new GraphNode { Name = "Gizmo_RotX" };
            _rotXNode.AddComponent<StaticMeshComponent>().Mesh = _rotXMesh;
            RootNode.AddChild(_rotXNode);

            _rotYNode = new GraphNode { Name = "Gizmo_RotY" };
            _rotYNode.AddComponent<StaticMeshComponent>().Mesh = _rotYMesh;
            RootNode.AddChild(_rotYNode);

            _rotZNode = new GraphNode { Name = "Gizmo_RotZ" };
            _rotZNode.AddComponent<StaticMeshComponent>().Mesh = _rotZMesh;
            RootNode.AddChild(_rotZNode);

            _centerNode = new GraphNode { Name = "Gizmo_Center" };
            _centerNode.AddComponent<StaticMeshComponent>().Mesh = _centerMesh;
            RootNode.AddChild(_centerNode);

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
                    ? (_baselines.Count > 1
                        ? (_activeAction == "Translate" ? _initialPivotWorld + _lastGoodWorldDelta : _initialPivotWorld)
                        : GizmoDragMath.ComposeWorldTranslation(EditorGlobals.SelectedNode))
                    : GizmoMultiTransform.GetLivePivotWorld();
                Vector3 cameraPos = camera.Owner?.WorldPosition ?? Vector3.Zero;
                float distance = (Position - cameraPos).Length;
                float scaleFactor = distance * 0.264f;
                RootNode.LocalScale = new Vector3(scaleFactor);
                RootNode.LocalPosition = Position;

                RootNode.LocalRotation = _isDragging && _activeAction == "Rotate"
                    ? _dragGizmoRotation
                    : EditorGlobals.SpaceMode == GizmoSpace.Local
                        ? EditorGlobals.SelectedNode.WorldRotation
                        : Matrix4.Identity;

                SyncForwardIndicator(_forwardNode, RootNode.LocalRotation);

                if (!_isDragging)
                    RootNode.UpdateWorldTransform(Matrix4.Identity);
                ReorderRingNodes();
                UpdateGizmoVisibility();

                if (EditorGlobals.CurrentGraph != null && !EditorGlobals.CurrentGraph.GizmoRoots.Contains(RootNode))
                    EditorGlobals.CurrentGraph.GizmoRoots.Add(RootNode);
            }
            else
            {
                RootNode.LocalScale = Vector3.One;
                if (EditorGlobals.CurrentGraph != null && EditorGlobals.CurrentGraph.GizmoRoots.Contains(RootNode))
                    EditorGlobals.CurrentGraph.GizmoRoots.Remove(RootNode);
            }
        }
    }
}
