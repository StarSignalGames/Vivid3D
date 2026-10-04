using System;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Core;
using Virtual3D.World;

namespace VirtualEditor.Gizmos
{
    /// <summary>
    /// Face-center resize handles for <see cref="CollisionBoxNode"/>. Runs alongside the
    /// active translate/rotate/scale gizmo and only consumes input when a face handle is hit.
    /// </summary>
    public static class CollisionBoxResizeHandles
    {
        private const float HandleHitRadiusPx = 14f;
        private const float HandleDrawRadius = 0.07f;

        private static int _activeFace = -1;
        private static Vector3 _initialHalfExtents;
        private static Vector3 _initialLocalPos;
        private static float _initialAxisDistance;
        private static Vector3 _dragAxis = Vector3.UnitX;
        private static Vector3 _dragPlaneNormal = Vector3.UnitY;
        private static Vector3 _faceStartWorld = Vector3.Zero;
        private static bool _dragging;

        public static bool IsDragging => _dragging;

        public static void CancelDrag()
        {
            _dragging = false;
            _activeFace = -1;
        }

        public static void DrawSelectionHandles(CollisionBoxNode box)
        {
            Span<Vector3> faces = stackalloc Vector3[6];
            box.GetFaceCenters(faces);
            var color = new Vector4(1f, 0.85f, 0.2f, 1f);
            var active = new Vector4(1f, 0.45f, 0.1f, 1f);
            for (int i = 0; i < 6; i++)
            {
                var c = (_dragging && _activeFace == i) ? active : color;
                DebugDraw.Sphere(faces[i], HandleDrawRadius, c);
            }
        }

        public static bool BlocksScenePick(Vector2 mousePos, CameraComponent camera, Vector2 viewportSize)
        {
            return EditorGlobals.SelectedNode is CollisionBoxNode box
                && TryPickFace(box, mousePos, camera, viewportSize, out _);
        }

        public static bool OnMouseDown(MouseButton button, Vector2 mousePos, CameraComponent camera, Vector2 viewportSize)
        {
            if (button != MouseButton.Left)
                return false;
            if (EditorGlobals.SelectedNode is not CollisionBoxNode box)
                return false;
            if (!TryPickFace(box, mousePos, camera, viewportSize, out int face))
                return false;

            Span<Vector3> normals = stackalloc Vector3[6];
            Span<Vector3> centers = stackalloc Vector3[6];
            box.GetFaceNormals(normals);
            box.GetFaceCenters(centers);

            _activeFace = face;
            _dragging = true;
            _initialHalfExtents = box.HalfExtents;
            _initialLocalPos = box.LocalPosition;
            _dragAxis = normals[face];
            _faceStartWorld = centers[face];
            Vector3 camPos = camera.Owner?.WorldPosition ?? Vector3.Zero;
            _dragPlaneNormal = GizmoDragMath.GetCameraFacingAxisPlaneNormal(_dragAxis, _faceStartWorld, camPos);
            if (!GizmoDragMath.TryGetAxisDragDistance(
                    mousePos, _dragAxis, _faceStartWorld, _dragPlaneNormal, camera, viewportSize, out _initialAxisDistance))
                _initialAxisDistance = 0f;
            return true;
        }

        public static void OnMouseMove(Vector2 mousePos, CameraComponent camera, Vector2 viewportSize)
        {
            if (!_dragging || _activeFace < 0)
                return;
            if (EditorGlobals.SelectedNode is not CollisionBoxNode box)
                return;

            if (!GizmoDragMath.TryGetAxisDragDistance(
                    mousePos, _dragAxis, _faceStartWorld, _dragPlaneNormal, camera, viewportSize, out float dist))
                return;

            float delta = dist - _initialAxisDistance;
            box.HalfExtents = _initialHalfExtents;
            box.LocalPosition = _initialLocalPos;
            box.UpdateWorldTransform(box.Parent is GraphNode p ? p.WorldMatrix : Matrix4.Identity);
            box.ResizeFace(_activeFace, delta);
            box.UpdateWorldTransform(box.Parent is GraphNode parent ? parent.WorldMatrix : Matrix4.Identity);
        }

        public static void OnMouseUp(MouseButton button)
        {
            if (button != MouseButton.Left || !_dragging)
                return;

            if (EditorGlobals.SelectedNode is CollisionBoxNode box)
            {
                Vector3 newHe = box.HalfExtents;
                Vector3 newPos = box.LocalPosition;
                bool heChanged = (newHe - _initialHalfExtents).LengthSquared > 1e-10f;
                bool posChanged = (newPos - _initialLocalPos).LengthSquared > 1e-10f;
                if (heChanged || posChanged)
                {
                    HistoryManager.PushExecuted(new CollisionBoxResizeCommand(
                        box, _initialHalfExtents, _initialLocalPos, newHe, newPos));
                }
            }

            CancelDrag();
        }

        public static void ReanchorDrag(Vector2 mousePos, CameraComponent camera, Vector2 viewportSize)
        {
            if (!_dragging || EditorGlobals.SelectedNode is not CollisionBoxNode box)
                return;

            Span<Vector3> centers = stackalloc Vector3[6];
            box.GetFaceCenters(centers);
            _faceStartWorld = centers[_activeFace];
            _initialHalfExtents = box.HalfExtents;
            _initialLocalPos = box.LocalPosition;
            if (!GizmoDragMath.TryGetAxisDragDistance(
                    mousePos, _dragAxis, _faceStartWorld, _dragPlaneNormal, camera, viewportSize, out _initialAxisDistance))
                _initialAxisDistance = 0f;
        }

        private static bool TryPickFace(
            CollisionBoxNode box,
            Vector2 mousePos,
            CameraComponent camera,
            Vector2 viewportSize,
            out int faceIndex)
        {
            faceIndex = -1;
            Span<Vector3> faces = stackalloc Vector3[6];
            box.GetFaceCenters(faces);

            float best = HandleHitRadiusPx;
            for (int i = 0; i < 6; i++)
            {
                if (!GizmoPicker.TryProjectToScreen(faces[i], camera, viewportSize, out Vector2 screen))
                    continue;
                float d = (screen - mousePos).Length;
                if (d < best)
                {
                    best = d;
                    faceIndex = i;
                }
            }
            return faceIndex >= 0;
        }
    }

    /// <summary>Undoable half-extents + position change from face resize.</summary>
    public sealed class CollisionBoxResizeCommand : ICommand
    {
        private readonly CollisionBoxNode _node;
        private readonly Vector3 _oldHe;
        private readonly Vector3 _oldPos;
        private readonly Vector3 _newHe;
        private readonly Vector3 _newPos;

        public string Description => "Resize Collision Box";

        public CollisionBoxResizeCommand(
            CollisionBoxNode node,
            Vector3 oldHe,
            Vector3 oldPos,
            Vector3 newHe,
            Vector3 newPos)
        {
            _node = node;
            _oldHe = oldHe;
            _oldPos = oldPos;
            _newHe = newHe;
            _newPos = newPos;
        }

        public void Execute() => Apply(_newHe, _newPos);

        public void Undo() => Apply(_oldHe, _oldPos);

        private void Apply(Vector3 he, Vector3 pos)
        {
            _node.HalfExtents = he;
            _node.LocalPosition = pos;
            _node.UpdateWorldTransform(_node.Parent is GraphNode p ? p.WorldMatrix : Matrix4.Identity);
            _node.Graph?.InvalidateTransformCache();
            if (_node.Graph != null)
                _node.Graph.IsDirty = true;
        }
    }
}
