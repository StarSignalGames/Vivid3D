using Virtual3D.World;
using Virtual3D.Draw;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System;
using System.Collections.Generic;

namespace VirtualEditor.Gizmos
{
    public class TranslateGizmo : GizmoBase
    {
        private static Vector4 InnerFill => GizmoVisualStyle.InnerFill;
        private static Vector4 AxisXOutline => GizmoVisualStyle.AxisXOutline;
        private static Vector4 AxisYOutline => GizmoVisualStyle.AxisYOutline;
        private static Vector4 AxisZOutline => GizmoVisualStyle.AxisZOutline;

        /// <summary>Bump when mesh layout changes so existing sessions rebuild geometry.</summary>
        private const int MeshBuildVersion = 4;
        private int _builtMeshVersion = -1;

        private GraphNode? _xNode;
        private GraphNode? _yNode;
        private GraphNode? _zNode;
        private GraphNode? _xyNode;
        private GraphNode? _yzNode;
        private GraphNode? _xzNode;
        private Mesh? _xMesh;
        private Mesh? _yMesh;
        private Mesh? _zMesh;
        private Mesh? _xyMesh;
        private Mesh? _yzMesh;
        private Mesh? _xzMesh;

        private string? _activeAxis = null; // "X", "Y", "Z", "XY", "YZ", or "XZ"
        private Vector3 _initialNodePos = Vector3.Zero;
        private Vector3 _initialWorldNodePos = Vector3.Zero;
        private Vector3 _initialPivotWorld = Vector3.Zero;
        private List<GizmoMultiTransform.PoseBaseline> _baselines = new();
        /// <summary>Frozen camera-facing plane normal for the whole drag (axis or plane translate).</summary>
        private Vector3 _dragPlaneNormal = Vector3.UnitY;
        /// <summary>Signed axis distance (or unused for plane) at mouse-down.</summary>
        private float _initialAxisDistance = 0f;
        private Vector3 _initialPlaneHit = Vector3.Zero;
        private Vector3 _lastGoodWorldDelta = Vector3.Zero;
        private bool _isDragging = false;
        private Vector2 _initialMousePos = Vector2.Zero;

        public override bool IsDragging => _isDragging;

        public override bool OnMouseDown(MouseButton button, Vector2 mousePos, CameraComponent camera, Vector2 viewportSize)
        {
            if (button != MouseButton.Left || EditorGlobals.SelectedNode == null || RootNode == null || EditorGlobals.CurrentGraph == null)
            {
                return false;
            }

            // Pick against the last presented gizmo pose. Do not UpdateWorldTransform
            // here — that races an in-flight Vulkan record (0xC0000409).
            if (RootNode == null)
                EnsureMeshesBuilt();
            if (RootNode == null)
                return false;

            // Mesh raycast against arrow / plane geometry — must be over the axis, not near it.
            if (!GizmoPicker.TryPickGizmoHandle(mousePos, RootNode, camera, viewportSize, out string? handle, out _)
                || !GizmoPicker.TryMapTranslateHandle(handle, out string pickedAxis))
                return false;

            _activeAxis = pickedAxis;
            _isDragging = true;
            _initialMousePos = mousePos;
            CaptureTranslateBaseline(mousePos, camera, viewportSize);
            GizmoTransformHistory.CaptureSelection("Move");
            UpdateHandleVisibility();
            return true;
        }

        public override bool BlocksScenePick(Vector2 mousePos, CameraComponent camera, Vector2 viewportSize)
        {
            if (RootNode == null || EditorGlobals.SelectedNode == null)
                return false;
            return GizmoPicker.TryPickGizmoHandle(mousePos, RootNode, camera, viewportSize, out string? handle, out _)
                && GizmoPicker.TryMapTranslateHandle(handle, out _);
        }

        private void SyncVisual(CameraComponent camera)
        {
            EnsureMeshesBuilt();
            if (RootNode == null || EditorGlobals.SelectedNode == null)
                return;

            Position = _isDragging
                ? _initialPivotWorld + _lastGoodWorldDelta
                : GizmoMultiTransform.GetLivePivotWorld();
            Vector3 cameraPos = camera.Owner?.WorldPosition ?? Vector3.Zero;
            float distance = Math.Max((Position - cameraPos).Length, 1e-3f);
            RootNode.LocalScale = new Vector3(distance * 0.264f);
            RootNode.LocalPosition = Position;
            RootNode.LocalRotation = EditorGlobals.SpaceMode == GizmoSpace.Local
                ? EditorGlobals.SelectedNode.WorldRotation
                : Matrix4.Identity;
            // Live WorldMatrix is baked on the present-thread 3D kick, not here.
        }

        public override void ReanchorDrag(Vector2 mousePos, CameraComponent camera, Vector2 viewportSize)
        {
            if (!_isDragging || _activeAxis == null || EditorGlobals.SelectedNode == null || RootNode == null)
                return;

            // Keep the frozen drag plane; only re-baseline distances so re-entry doesn't jump/flip.
            _baselines = GizmoMultiTransform.CaptureBaselines();
            _initialNodePos = EditorGlobals.SelectedNode.LocalPosition;
            _initialPivotWorld = _baselines.Count > 0
                ? GizmoMultiTransform.CentroidWorld(_baselines)
                : GizmoDragMath.ComposeWorldTranslation(EditorGlobals.SelectedNode);
            _initialWorldNodePos = _initialPivotWorld;
            _lastGoodWorldDelta = Vector3.Zero;
            _initialMousePos = mousePos;

            Vector3 axisX = GizmoDragMath.SafeNormalize(RootNode.WorldMatrix.Row0.Xyz, Vector3.UnitX);
            Vector3 axisY = GizmoDragMath.SafeNormalize(RootNode.WorldMatrix.Row1.Xyz, Vector3.UnitY);
            Vector3 axisZ = GizmoDragMath.SafeNormalize(RootNode.WorldMatrix.Row2.Xyz, Vector3.UnitZ);

            if (_activeAxis.Length == 2)
            {
                if (GizmoDragMath.TryGetPointOnPlane(mousePos, _initialWorldNodePos, _dragPlaneNormal, camera, viewportSize, out Vector3 hit))
                    _initialPlaneHit = hit;
                else
                    _initialPlaneHit = _initialWorldNodePos;
            }
            else
            {
                Vector3 targetAxis = _activeAxis == "X" ? axisX : (_activeAxis == "Y" ? axisY : axisZ);
                if (!GizmoDragMath.TryGetAxisDragDistance(
                        mousePos, targetAxis, _initialWorldNodePos, _dragPlaneNormal, camera, viewportSize, out _initialAxisDistance))
                    _initialAxisDistance = 0f;
            }
        }

        private void CaptureTranslateBaseline(Vector2 mousePos, CameraComponent camera, Vector2 viewportSize)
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

            Vector3 axisX = GizmoDragMath.SafeNormalize(RootNode.WorldMatrix.Row0.Xyz, Vector3.UnitX);
            Vector3 axisY = GizmoDragMath.SafeNormalize(RootNode.WorldMatrix.Row1.Xyz, Vector3.UnitY);
            Vector3 axisZ = GizmoDragMath.SafeNormalize(RootNode.WorldMatrix.Row2.Xyz, Vector3.UnitZ);
            Vector3 cameraPos = camera.Owner?.WorldPosition ?? Vector3.Zero;

            if (_activeAxis.Length == 2)
            {
                _dragPlaneNormal = _activeAxis == "XY" ? axisZ : (_activeAxis == "YZ" ? axisX : axisY);
                if (GizmoDragMath.TryGetPointOnPlane(mousePos, _initialWorldNodePos, _dragPlaneNormal, camera, viewportSize, out Vector3 hit))
                    _initialPlaneHit = hit;
                else
                    _initialPlaneHit = _initialWorldNodePos;
            }
            else
            {
                Vector3 targetAxis = _activeAxis == "X" ? axisX : (_activeAxis == "Y" ? axisY : axisZ);
                _dragPlaneNormal = GizmoDragMath.GetCameraFacingAxisPlaneNormal(targetAxis, _initialWorldNodePos, cameraPos);
                if (!GizmoDragMath.TryGetAxisDragDistance(
                        mousePos, targetAxis, _initialWorldNodePos, _dragPlaneNormal, camera, viewportSize, out _initialAxisDistance))
                    _initialAxisDistance = 0f;
            }
        }

        public override void OnMouseMove(Vector2 mousePos, Vector2 delta, CameraComponent camera, Vector2 viewportSize)
        {
            if (!_isDragging || _activeAxis == null || EditorGlobals.SelectedNode == null || RootNode == null)
            {
                return;
            }

            Vector3 axisX = GizmoDragMath.SafeNormalize(RootNode.WorldMatrix.Row0.Xyz, Vector3.UnitX);
            Vector3 axisY = GizmoDragMath.SafeNormalize(RootNode.WorldMatrix.Row1.Xyz, Vector3.UnitY);
            Vector3 axisZ = GizmoDragMath.SafeNormalize(RootNode.WorldMatrix.Row2.Xyz, Vector3.UnitZ);
            Vector3 worldDelta = _lastGoodWorldDelta;

            if (_activeAxis.Length == 2)
            {
                if (GizmoDragMath.TryGetPointOnPlane(mousePos, _initialWorldNodePos, _dragPlaneNormal, camera, viewportSize, out Vector3 pHit))
                    worldDelta = pHit - _initialPlaneHit;
            }
            else
            {
                Vector3 targetAxis = _activeAxis == "X" ? axisX : (_activeAxis == "Y" ? axisY : axisZ);
                if (GizmoDragMath.TryGetAxisDragDistance(
                        mousePos, targetAxis, _initialWorldNodePos, _dragPlaneNormal, camera, viewportSize, out float along))
                {
                    worldDelta = targetAxis * (along - _initialAxisDistance);
                }
            }

            _lastGoodWorldDelta = worldDelta;

            if (GizmoGlobals.TranslateStepMode)
            {
                if (_activeAxis.Length == 2)
                {
                    Vector3 planeU = _activeAxis == "XY" ? axisX : (_activeAxis == "YZ" ? axisY : axisX);
                    Vector3 planeV = _activeAxis == "XY" ? axisY : (_activeAxis == "YZ" ? axisZ : axisZ);
                    worldDelta = GizmoSnap.SnapPlaneDelta(worldDelta, planeU, planeV, GizmoGlobals.TranslateStepDegrees);
                }
                else
                {
                    Vector3 targetAxis = _activeAxis == "X" ? axisX : (_activeAxis == "Y" ? axisY : axisZ);
                    worldDelta = GizmoSnap.SnapAxisDelta(worldDelta, targetAxis, GizmoGlobals.TranslateStepDegrees);
                }
            }

            const float maxDelta = 1e4f;
            float deltaLenSq = worldDelta.LengthSquared;
            if (!float.IsFinite(deltaLenSq))
                worldDelta = Vector3.Zero;
            else if (deltaLenSq > maxDelta * maxDelta)
                worldDelta *= maxDelta / MathF.Sqrt(deltaLenSq);

            if (_baselines.Count > 0)
                GizmoMultiTransform.ApplyWorldTranslation(_baselines, worldDelta);
            else if (EditorGlobals.SelectedNode.Parent is GraphNode parentNode)
            {
                Matrix4 invParentWorld = Matrix4.Invert(parentNode.WorldMatrix);
                Vector3 localDelta = Vector3.TransformVector(worldDelta, invParentWorld);
                Vector3 next = _initialNodePos + localDelta;
                if (float.IsFinite(next.X) && float.IsFinite(next.Y) && float.IsFinite(next.Z))
                    EditorGlobals.SelectedNode.LocalPosition = next;
            }
            else
            {
                Vector3 next = _initialNodePos + worldDelta;
                if (float.IsFinite(next.X) && float.IsFinite(next.Y) && float.IsFinite(next.Z))
                    EditorGlobals.SelectedNode.LocalPosition = next;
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

        public override void CancelDrag()
        {
            _isDragging = false;
            _activeAxis = null;
            ClearDragVisual();
            UpdateHandleVisibility();
        }

        public override void OnMouseUp(MouseButton button)
        {
            if (button == MouseButton.Left)
            {
                GizmoTransformHistory.Commit();
                CancelDrag();
            }
        }

        private static void TransformVertex(Vector3 localPos, Vector3 localNormal, string planeType, out Vector3 worldPos, out Vector3 worldNormal)
        {
            worldPos = localPos;
            worldNormal = localNormal;
            if (planeType == "YZ")
            {
                // YZ plane (locked on X)
                worldPos = new Vector3(localPos.Z, localPos.Y, localPos.X);
                worldNormal = new Vector3(localNormal.Z, localNormal.Y, localNormal.X);
            }
            else if (planeType == "XZ")
            {
                // XZ plane (locked on Y)
                worldPos = new Vector3(localPos.X, localPos.Z, localPos.Y);
                worldNormal = new Vector3(localNormal.X, localNormal.Z, localNormal.Y);
            }
        }

        private Mesh CreatePlaneHelperMesh(Vector4 borderColor, string planeType)
        {
            List<Vertex> vertices = new List<Vertex>();
            List<uint> indices = new List<uint>();

            float min = GizmoPicker.PlaneCornerMin;
            float max = GizmoPicker.PlaneCornerMax;
            float borderThickness = 0.0045f;
            float inset = 0.0055f;

            Vector3 p0 = new Vector3(min, min, 0);
            Vector3 p1 = new Vector3(max, min, 0);
            Vector3 p2 = new Vector3(max, max, 0);
            Vector3 p3 = new Vector3(min, max, 0);

            Vector3 i0 = new Vector3(min + inset, min + inset, 0);
            Vector3 i1 = new Vector3(max - inset, min + inset, 0);
            Vector3 i2 = new Vector3(max - inset, max - inset, 0);
            Vector3 i3 = new Vector3(min + inset, max - inset, 0);

            AddPlaneQuad(i0, i1, i2, i3, InnerFill, planeType, vertices, indices);
            AddSegmentHelperStatic(p0, p1, borderThickness, borderColor, planeType, vertices, indices);
            AddSegmentHelperStatic(p1, p2, borderThickness, borderColor, planeType, vertices, indices);
            AddSegmentHelperStatic(p2, p3, borderThickness, borderColor, planeType, vertices, indices);
            AddSegmentHelperStatic(p3, p0, borderThickness, borderColor, planeType, vertices, indices);

            return new Mesh(vertices.ToArray(), indices.ToArray());
        }

        private Mesh CreateArrowMesh(Vector4 outlineColor) =>
            GizmoVisualStyle.CreateTranslateArrow(outlineColor);

        private static void AddPlaneQuad(
            Vector3 p0,
            Vector3 p1,
            Vector3 p2,
            Vector3 p3,
            Vector4 color,
            string planeType,
            List<Vertex> vertices,
            List<uint> indices)
        {
            TransformVertex(p0, Vector3.UnitZ, planeType, out Vector3 w0, out Vector3 n0);
            TransformVertex(p1, Vector3.UnitZ, planeType, out Vector3 w1, out Vector3 n1);
            TransformVertex(p2, Vector3.UnitZ, planeType, out Vector3 w2, out Vector3 n2);
            TransformVertex(p3, Vector3.UnitZ, planeType, out Vector3 w3, out Vector3 n3);

            uint baseIdx = (uint)vertices.Count;
            indices.Add(baseIdx); indices.Add(baseIdx + 1); indices.Add(baseIdx + 2);
            indices.Add(baseIdx); indices.Add(baseIdx + 2); indices.Add(baseIdx + 3);
            vertices.Add(new Vertex(w0, n0, Vector2.Zero, Vector3.UnitX, color));
            vertices.Add(new Vertex(w1, n1, Vector2.Zero, Vector3.UnitX, color));
            vertices.Add(new Vertex(w2, n2, Vector2.Zero, Vector3.UnitX, color));
            vertices.Add(new Vertex(w3, n3, Vector2.Zero, Vector3.UnitX, color));

            baseIdx = (uint)vertices.Count;
            indices.Add(baseIdx); indices.Add(baseIdx + 2); indices.Add(baseIdx + 1);
            indices.Add(baseIdx); indices.Add(baseIdx + 3); indices.Add(baseIdx + 2);
            vertices.Add(new Vertex(w0, -n0, Vector2.Zero, Vector3.UnitX, color));
            vertices.Add(new Vertex(w1, -n1, Vector2.Zero, Vector3.UnitX, color));
            vertices.Add(new Vertex(w2, -n2, Vector2.Zero, Vector3.UnitX, color));
            vertices.Add(new Vertex(w3, -n3, Vector2.Zero, Vector3.UnitX, color));
        }

        private static void AddSegmentHelperStatic(
            Vector3 a,
            Vector3 b,
            float thickness,
            Vector4 color,
            string? planeType,
            List<Vertex> vertices,
            List<uint> indices)
        {
            if (planeType != null)
            {
                TransformVertex(a, Vector3.UnitZ, planeType, out a, out _);
                TransformVertex(b, Vector3.UnitZ, planeType, out b, out _);
            }

            GizmoVisualStyle.AddSegment(a, b, thickness, color, vertices, indices);
        }

        private void EnsureMeshesBuilt()
        {
            if (RootNode != null && _builtMeshVersion == MeshBuildVersion)
                return;

            if (RootNode != null && EditorGlobals.CurrentGraph?.GizmoRoots.Contains(RootNode) == true)
                EditorGlobals.CurrentGraph.GizmoRoots.Remove(RootNode);

            RootNode = new GraphNode { Name = "Translation Gizmo" };

            _xMesh = CreateArrowMesh(AxisXOutline);
            _yMesh = CreateArrowMesh(AxisYOutline);
            _zMesh = CreateArrowMesh(AxisZOutline);
            _xyMesh = CreatePlaneHelperMesh(AxisZOutline, "XY");
            _yzMesh = CreatePlaneHelperMesh(AxisXOutline, "YZ");
            _xzMesh = CreatePlaneHelperMesh(AxisYOutline, "XZ");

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

            _xyNode = new GraphNode { Name = "Gizmo_XY" };
            _xyNode.AddComponent<StaticMeshComponent>().Mesh = _xyMesh;
            RootNode.AddChild(_xyNode);

            _yzNode = new GraphNode { Name = "Gizmo_YZ" };
            _yzNode.AddComponent<StaticMeshComponent>().Mesh = _yzMesh;
            RootNode.AddChild(_yzNode);

            _xzNode = new GraphNode { Name = "Gizmo_XZ" };
            _xzNode.AddComponent<StaticMeshComponent>().Mesh = _xzMesh;
            RootNode.AddChild(_xzNode);

            _builtMeshVersion = MeshBuildVersion;
            UpdateHandleVisibility();
        }

        private void UpdateHandleVisibility()
        {
            bool show = !_isDragging;
            SetNodeVisible(_xNode, show);
            SetNodeVisible(_yNode, show);
            SetNodeVisible(_zNode, show);
            SetNodeVisible(_xyNode, show);
            SetNodeVisible(_yzNode, show);
            SetNodeVisible(_xzNode, show);
        }

        private static void SetNodeVisible(GraphNode? node, bool visible)
        {
            var mesh = node?.GetComponent<StaticMeshComponent>();
            if (mesh != null)
                mesh.IsVisible = visible;
        }

        public override void Render(GameRenderer renderer, CameraComponent camera)
        {
            EnsureMeshesBuilt();

            if (EditorGlobals.SelectedNode != null)
            {
                SyncVisual(camera);
                UpdateHandleVisibility();

                if (EditorGlobals.CurrentGraph != null && !EditorGlobals.CurrentGraph.GizmoRoots.Contains(RootNode))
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
