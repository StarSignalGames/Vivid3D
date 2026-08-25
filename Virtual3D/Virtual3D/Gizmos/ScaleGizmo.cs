using Virtual3D.World;
using Virtual3D.Draw;
using Virtual3D.Input;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System;
using System.Collections.Generic;
using Keys = OpenTK.Windowing.GraphicsLibraryFramework.Keys;

namespace VirtualEditor.Gizmos
{
    public class ScaleGizmo : GizmoBase
    {
        private const int MeshBuildVersion = 1;
        private int _builtMeshVersion = -1;

        private GraphNode? _xNode;
        private GraphNode? _yNode;
        private GraphNode? _zNode;
        private GraphNode? _uniformNode;

        private string? _activeAxis;
        private bool _isDragging;
        private Vector3 _initialScale = Vector3.One;
        private Vector2 _initialMousePos;
        private Vector2 _axisScreenDir = Vector2.UnitX;
        private Vector3 _initialPivotWorld = Vector3.Zero;
        private List<GizmoMultiTransform.PoseBaseline> _baselines = new();
        private Matrix4 _scaleBasis = Matrix4.Identity;

        public override bool IsDragging => _isDragging;

        public override bool OnMouseDown(MouseButton button, Vector2 mousePos, CameraComponent camera, Vector2 viewportSize)
        {
            if (button != MouseButton.Left || EditorGlobals.SelectedNode == null || EditorGlobals.CurrentGraph == null)
                return false;

            EnsureMeshesBuilt();
            if (RootNode == null)
                return false;

            if (!GizmoPicker.TryPickScaleAxis(mousePos, RootNode, camera, viewportSize, out string? picked))
                return false;

            _activeAxis = picked;
            _isDragging = true;
            _initialMousePos = mousePos;
            _initialScale = EditorGlobals.SelectedNode.LocalScale;
            _baselines = GizmoMultiTransform.CaptureBaselines();
            _initialPivotWorld = _baselines.Count > 0
                ? GizmoMultiTransform.CentroidWorld(_baselines)
                : EditorGlobals.SelectedNode.WorldPosition;
            _scaleBasis = RootNode.LocalRotation;
            CaptureAxisScreenDir(camera, viewportSize);
            GizmoTransformHistory.CaptureSelection("Scale");
            return true;
        }

        public override bool BlocksScenePick(Vector2 mousePos, CameraComponent camera, Vector2 viewportSize)
        {
            if (RootNode == null || EditorGlobals.SelectedNode == null)
                return false;
            return GizmoPicker.TryPickScaleAxis(
                mousePos, RootNode, camera, viewportSize, out _,
                hitRadiusPx: GizmoPicker.ScenePickBlockRadiusPx);
        }

        private void CaptureAxisScreenDir(CameraComponent camera, Vector2 viewportSize)
        {
            if (RootNode == null || _activeAxis == null)
                return;

            Vector3 origin = RootNode.WorldPosition;
            Vector3 axis = _activeAxis switch
            {
                "X" => GizmoDragMath.SafeNormalize(RootNode.WorldMatrix.Row0.Xyz, Vector3.UnitX),
                "Y" => GizmoDragMath.SafeNormalize(RootNode.WorldMatrix.Row1.Xyz, Vector3.UnitY),
                "Z" => GizmoDragMath.SafeNormalize(RootNode.WorldMatrix.Row2.Xyz, Vector3.UnitZ),
                _ => camera.Owner?.Right ?? Vector3.UnitX
            };

            Vector2 a = GizmoPicker.ProjectToScreen(origin, camera, viewportSize);
            Vector2 b = GizmoPicker.ProjectToScreen(origin + axis * Math.Max(RootNode.LocalScale.X, 0.001f), camera, viewportSize);
            _axisScreenDir = (b - a);
            if (_axisScreenDir.LengthSquared < 1f)
                _axisScreenDir = Vector2.UnitX;
            else
                _axisScreenDir = _axisScreenDir.Normalized();
        }

        public override void OnMouseMove(Vector2 mousePos, Vector2 delta, CameraComponent camera, Vector2 viewportSize)
        {
            if (!_isDragging || _activeAxis == null || EditorGlobals.SelectedNode == null)
                return;

            float drag = Vector2.Dot(mousePos - _initialMousePos, _axisScreenDir);
            float factor = Math.Max(0.001f, 1f + drag * 0.01f);
            bool uniform = _activeAxis == "XYZ"
                || GameInput.IsKeyDown(Keys.LeftShift)
                || GameInput.IsKeyDown(Keys.RightShift);

            Vector3 axisScale = Vector3.One;
            if (uniform)
                axisScale = new Vector3(factor);
            else if (_activeAxis == "X") axisScale = new Vector3(factor, 1f, 1f);
            else if (_activeAxis == "Y") axisScale = new Vector3(1f, factor, 1f);
            else if (_activeAxis == "Z") axisScale = new Vector3(1f, 1f, factor);

            if (_baselines.Count > 1)
            {
                GizmoMultiTransform.ApplyScaleFromPivot(_baselines, _initialPivotWorld, axisScale, _scaleBasis);
            }
            else
            {
                Vector3 next = new Vector3(
                    Math.Max(0.001f, _initialScale.X * axisScale.X),
                    Math.Max(0.001f, _initialScale.Y * axisScale.Y),
                    Math.Max(0.001f, _initialScale.Z * axisScale.Z));
                if (float.IsFinite(next.X) && float.IsFinite(next.Y) && float.IsFinite(next.Z))
                    EditorGlobals.SelectedNode.LocalScale = next;
                EditorGlobals.SelectedNode.Graph?.InvalidateTransformCache();
            }

            SetTranslateVisual(
                _activeAxis,
                _initialPivotWorld,
                _initialPivotWorld,
                factor - 1f,
                false);
        }

        public override void CancelDrag()
        {
            _isDragging = false;
            _activeAxis = null;
            ClearDragVisual();
        }

        public override void OnMouseUp(MouseButton button)
        {
            if (button == MouseButton.Left)
            {
                GizmoTransformHistory.Commit();
                CancelDrag();
            }
        }

        private void SyncVisual(CameraComponent camera)
        {
            EnsureMeshesBuilt();
            if (RootNode == null || EditorGlobals.SelectedNode == null)
                return;

            Position = _isDragging ? _initialPivotWorld : GizmoMultiTransform.GetLivePivotWorld();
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

            RootNode = new GraphNode { Name = "Scale Gizmo" };

            _xNode = new GraphNode { Name = "Gizmo_X" };
            _xNode.LocalRotation = Matrix4.CreateRotationZ(MathHelper.DegreesToRadians(-90));
            _xNode.AddComponent<StaticMeshComponent>().Mesh = GizmoVisualStyle.CreateScaleHandle(GizmoVisualStyle.AxisXOutline);
            RootNode.AddChild(_xNode);

            _yNode = new GraphNode { Name = "Gizmo_Y" };
            _yNode.AddComponent<StaticMeshComponent>().Mesh = GizmoVisualStyle.CreateScaleHandle(GizmoVisualStyle.AxisYOutline);
            RootNode.AddChild(_yNode);

            _zNode = new GraphNode { Name = "Gizmo_Z" };
            _zNode.LocalRotation = Matrix4.CreateRotationX(MathHelper.DegreesToRadians(90));
            _zNode.AddComponent<StaticMeshComponent>().Mesh = GizmoVisualStyle.CreateScaleHandle(GizmoVisualStyle.AxisZOutline);
            RootNode.AddChild(_zNode);

            _uniformNode = new GraphNode { Name = "Gizmo_Center" };
            _uniformNode.AddComponent<StaticMeshComponent>().Mesh = GizmoVisualStyle.CreateScaleUniformHandle();
            RootNode.AddChild(_uniformNode);

            _builtMeshVersion = MeshBuildVersion;
        }

        public override void Render(GameRenderer renderer, CameraComponent camera)
        {
            EnsureMeshesBuilt();

            if (EditorGlobals.SelectedNode != null)
            {
                SyncVisual(camera);
                if (EditorGlobals.CurrentGraph != null && RootNode != null
                    && !EditorGlobals.CurrentGraph.GizmoRoots.Contains(RootNode))
                    EditorGlobals.CurrentGraph.GizmoRoots.Add(RootNode);
            }
            else if (RootNode != null && EditorGlobals.CurrentGraph != null)
            {
                EditorGlobals.CurrentGraph.GizmoRoots.Remove(RootNode);
            }
        }
    }
}
