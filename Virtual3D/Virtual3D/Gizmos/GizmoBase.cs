using Virtual3D.World;
using Virtual3D.Draw;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace VirtualEditor.Gizmos
{
    public abstract class GizmoBase
    {
        public Vector3 Position { get; set; } = Vector3.Zero;
        public GraphNode? RootNode { get; protected set; }
        public abstract bool IsDragging { get; }
        public GizmoDragVisual DragVisual { get; protected set; }

        protected void ClearDragVisual()
        {
            DragVisual = GizmoDragVisual.Inactive;
        }

        public virtual void CancelDrag()
        {
            ClearDragVisual();
        }

        /// <summary>Per-frame tick. Align animation and similar live gizmo work run here.</summary>
        public virtual void Update(float dt)
        {
        }

        protected void SetTranslateVisual(
            string axisLabel,
            Vector3 worldStart,
            Vector3 worldEnd,
            float deltaDistance,
            bool stepMode)
        {
            DragVisual = new GizmoDragVisual
            {
                IsActive = true,
                Kind = GizmoDragKind.Translate,
                AxisLabel = axisLabel,
                WorldStart = worldStart,
                WorldEnd = worldEnd,
                AxisDirection = (worldEnd - worldStart).LengthSquared > 1e-8f
                    ? (worldEnd - worldStart).Normalized()
                    : Vector3.UnitY,
                Value = deltaDistance,
                DisplayValue = deltaDistance,
                ValueText = $"{deltaDistance:+0.##;-0.##;0}",
                Color = GizmoOverlayRenderer.TranslateDeltaColor,
                StepMode = stepMode
            };
        }

        protected void SetRotateVisual(
            string axisLabel,
            Vector3 worldCenter,
            Vector3 axisDirection,
            Vector3 arcBasisU,
            Vector3 arcBasisV,
            Vector3 referenceArcBasisU,
            Vector3 referenceArcBasisV,
            float referenceArcSpan,
            float arcRadius,
            float angleRadians,
            bool stepMode)
        {
            float degrees = MathHelper.RadiansToDegrees(angleRadians);
            DragVisual = new GizmoDragVisual
            {
                IsActive = true,
                Kind = GizmoDragKind.Rotate,
                AxisLabel = axisLabel,
                WorldStart = worldCenter,
                AxisDirection = axisDirection,
                ArcBasisU = arcBasisU,
                ArcBasisV = arcBasisV,
                ReferenceArcBasisU = referenceArcBasisU,
                ReferenceArcBasisV = referenceArcBasisV,
                ReferenceArcSpan = referenceArcSpan,
                ArcRadius = arcRadius,
                Value = angleRadians,
                DisplayValue = degrees,
                ValueText = $"{degrees:+0.#;-0.#;0}°",
                Color = GizmoOverlayRenderer.AxisColor(axisLabel),
                StepMode = stepMode
            };
        }

        /// <summary>
        /// Orients the forward indicator with the selected object's live rotation while the
        /// gizmo root may stay frozen during rotate drags.
        /// Row-vector convention: childWorldRot = childLocalRot * parentWorldRot.
        /// </summary>
        protected static void SyncForwardIndicator(GraphNode? forwardNode, Matrix4 rootLocalRotation)
        {
            if (forwardNode == null || EditorGlobals.SelectedNode == null)
                return;

            if (MeshEditTransform.IsArmed)
            {
                forwardNode.LocalRotation = Matrix4.Identity;
                return;
            }

            Matrix4 objectWorldRot = EditorGlobals.SelectedNode.WorldRotation;
            Matrix4 offset = objectWorldRot * Matrix4.Invert(rootLocalRotation);
            forwardNode.LocalRotation = Matrix4.CreateFromQuaternion(offset.ExtractRotation());
        }

        public abstract bool OnMouseDown(MouseButton button, Vector2 mousePos, CameraComponent camera, Vector2 viewportSize);
        public abstract void OnMouseMove(Vector2 mousePos, Vector2 delta, CameraComponent camera, Vector2 viewportSize);
        public abstract void OnMouseUp(MouseButton button);
        public abstract void Render(GameRenderer renderer, CameraComponent camera);

        /// <summary>
        /// True when the pointer is over this gizmo's handles. Scene mesh pick must not
        /// run — that both selects the object behind the gizmo and races the GPU.
        /// </summary>
        public virtual bool BlocksScenePick(Vector2 mousePos, CameraComponent camera, Vector2 viewportSize)
            => false;

        /// <summary>
        /// After the cursor left the 3D viewport mid-drag and returned, re-capture the
        /// drag baseline at the current mouse so the node does not jump.
        /// </summary>
        public virtual void ReanchorDrag(Vector2 mousePos, CameraComponent camera, Vector2 viewportSize)
        {
        }
    }
}
