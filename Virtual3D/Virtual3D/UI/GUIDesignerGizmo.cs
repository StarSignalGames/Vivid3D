using Virtual3D.UI;
using Virtual3D.Draw;
using Virtual3D.Input;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System;
using System.Collections.Generic;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.UI
{
    public class GUIDesignerGizmo : UIControl
    {
        protected enum ResizeHandle { None, TopLeft, Top, TopRight, Right, BottomRight, Bottom, BottomLeft, Left, Move, RotateX, RotateY, RotateZ }
        private enum GuideEdge { Left, Right, Top, Bottom }

        private struct GuideCandidate
        {
            public UIControl Control;
            public GuideEdge Edge;
            public float Value;
            public bool IsVertical; // true = X axis (left/right), false = Y axis (top/bottom)
            public Vector2 AbsPos;
            public Vector2 Size;
        }

        private struct ActiveGuideLine
        {
            public bool IsVertical;
            public float Axis;
            public Vector2 From;
            public Vector2 To;
        }

        protected ResizeHandle _activeHandle = ResizeHandle.None;
        protected Vector2 _dragStartPos;
        protected Vector2 _controlStartPos;
        protected Vector2 _controlStartWorldPos;
        protected Vector2 _controlStartSize;
        protected Matrix4 _controlStartLocalMatrix;
        protected Vector2 _parentDragStartPos;
        protected Vector2 _localAnchor;
        protected Vector2 _anchorParent;
        protected float _controlStartRotation;
        protected Vector3 _controlStartTdRotation;
        protected Vector2 _rotateCenterParent;
        protected Vector2 _rotateDragStartMouseParent;
        protected float _rotateDragStartTangentAngle;
        protected ResizeHandle _hoveredRotationHandle = ResizeHandle.None;
        private float _rotationGizmoAlpha;
        private UIControl? _rotationFadeTarget;
        private const int ResizeSolveIterations = 20;
        private const float RotRingRadius = 22f;
        private const float RotRingThin = 7f;
        private const float RotHitTolerance = 9f;
        /// <summary>Degrees of rotation per pixel of mouse drag (linear, axis-consistent).</summary>
        private const float DegreesPerPixel = 0.2f;
        private const float RotGizmoFadeSpeed = 8f;
        /// <summary>Engage snap when an edge is within this many pixels of a guide.</summary>
        private const float GuideSnapPx = 8f;
        /// <summary>Stay snapped until the raw (unsnapped) edge drifts past this distance.</summary>
        private const float GuideReleasePx = 14f;
        private static readonly Vector4 RotColorX = new(1f, 0.35f, 0.35f, 0.95f);
        private static readonly Vector4 RotColorY = new(0.35f, 0.95f, 0.4f, 0.95f);
        private static readonly Vector4 RotColorZ = new(0.4f, 0.65f, 1f, 0.95f);
        private static readonly Vector4 GuideLineColor = new(1f, 0.3f, 0.75f, 0.95f);

        private readonly List<ActiveGuideLine> _activeGuideLines = new();
        private readonly List<GuideCandidate> _guideScratch = new();

        private bool _hasSnapLockX;
        private float _snapLockXValue;
        private GuideEdge _snapLockXMovingEdge;
        private UIControl? _snapLockXPartner;
        private GuideEdge _snapLockXPartnerEdge;

        private bool _hasSnapLockY;
        private float _snapLockYValue;
        private GuideEdge _snapLockYMovingEdge;
        private UIControl? _snapLockYPartner;
        private GuideEdge _snapLockYPartnerEdge;

        public GUIDesignerGizmo()
        {
            IsVisible = true;
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);

            var target = GUIDesignerGlobals.CurrentControl;
            if (target == null || OwnerUI == null || target.OwnerUI != OwnerUI || !SupportsRotationHandle(target))
            {
                _rotationGizmoAlpha = 0f;
                _rotationFadeTarget = null;
                return;
            }

            if (target != _rotationFadeTarget)
            {
                _rotationFadeTarget = target;
                _rotationGizmoAlpha = 0f;
            }

            bool ctrlHeld = Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftControl);
            bool inGizmoArea = ctrlHeld && IsMouseInGizmoBounds(target);
            bool keepVisible = GameUI.MouseLockedControl == this
                && _activeHandle is ResizeHandle.RotateX or ResizeHandle.RotateY or ResizeHandle.RotateZ;
            float targetAlpha = (inGizmoArea || keepVisible) ? 1f : 0f;

            float dt = Math.Max(0f, (float)args.Time);
            float step = RotGizmoFadeSpeed * dt;
            if (_rotationGizmoAlpha < targetAlpha)
                _rotationGizmoAlpha = Math.Min(targetAlpha, _rotationGizmoAlpha + step);
            else
                _rotationGizmoAlpha = Math.Max(targetAlpha, _rotationGizmoAlpha - step);
        }

        protected Vector2 GetViewportLocalMouse()
        {
            if (GUIDesignerGlobals.ActiveViewport is IGUIViewport vp)
            {
                float yOff = vp.ShowTitleBar ? vp.TitleBarHeight : 0;
                return GameInput.MousePosition - (vp.GetAbsolutePosition() + new Vector2(0, yOff));
            }
            return OwnerUI?.LocalMousePosition ?? GameInput.MousePosition;
        }

        /// <summary>Full selection gizmo rect (control + resize-handle margin), in control-local space.</summary>
        protected bool IsMouseInGizmoBounds(UIControl target)
        {
            Vector2 localMouse = GetLocalMouseHitOnPlane(target.GetWorldMatrix(), GetViewportLocalMouse());
            Vector2 size = target.Size;
            float pad = 14f;
            return localMouse.X >= -pad && localMouse.X <= size.X + pad
                && localMouse.Y >= -pad && localMouse.Y <= size.Y + pad;
        }

        protected static Vector4 WithAlpha(Vector4 color, float alpha) =>
            new(color.X, color.Y, color.Z, color.W * alpha);

        public override void OnRender(Draw2D renderer, Virtual3D.Draw.Font? font)
        {
            var target = GUIDesignerGlobals.CurrentControl;
            if (target == null || target.OwnerUI != this.OwnerUI) return;

            Vector2 size = target.Size;

            renderer.PushTransform(target.GetWorldMatrix());

            // Draw orange outline
            renderer.DrawRectOutline(Vector2.Zero, size, new Vector4(1, 0.5f, 0, 1), 2f);

            // Draw handles
            float hs = 8f; // handle size
            DrawHandle(renderer, new Vector2(-hs/2, -hs/2), hs); // TL
            DrawHandle(renderer, new Vector2(size.X/2 - hs/2, -hs/2), hs); // T
            DrawHandle(renderer, new Vector2(size.X - hs/2, -hs/2), hs); // TR
            DrawHandle(renderer, new Vector2(size.X - hs/2, size.Y/2 - hs/2), hs); // R
            DrawHandle(renderer, new Vector2(size.X - hs/2, size.Y - hs/2), hs); // BR
            DrawHandle(renderer, new Vector2(size.X/2 - hs/2, size.Y - hs/2), hs); // B
            DrawHandle(renderer, new Vector2(-hs/2, size.Y - hs/2), hs); // BL
            DrawHandle(renderer, new Vector2(-hs/2, size.Y/2 - hs/2), hs); // L

            if (SupportsRotationHandle(target))
            {
                DrawTriAxisRotationGizmo(renderer, font, size);
            }

            renderer.PopTransform();

            DrawActiveGuideLines(renderer);
        }

        private void DrawActiveGuideLines(Draw2D renderer)
        {
            if (_activeGuideLines.Count == 0) return;

            foreach (var guide in _activeGuideLines)
            {
                if (guide.IsVertical)
                {
                    float y0 = Math.Min(guide.From.Y, guide.To.Y);
                    float y1 = Math.Max(guide.From.Y, guide.To.Y);
                    // Span between the two controls along the shared X.
                    renderer.DrawRect(new Vector2(guide.Axis, y0), new Vector2(1.5f, Math.Max(1f, y1 - y0)), GuideLineColor, null);
                }
                else
                {
                    float x0 = Math.Min(guide.From.X, guide.To.X);
                    float x1 = Math.Max(guide.From.X, guide.To.X);
                    renderer.DrawRect(new Vector2(x0, guide.Axis), new Vector2(Math.Max(1f, x1 - x0), 1.5f), GuideLineColor, null);
                }
            }
        }

        private void ClearGuideState()
        {
            _activeGuideLines.Clear();
            _hasSnapLockX = false;
            _hasSnapLockY = false;
            _snapLockXPartner = null;
            _snapLockYPartner = null;
        }

        protected virtual bool SupportsRotationHandle(UIControl target)
        {
            return target is not IToolBar && target is not IDesignerBoard;
        }

        protected Vector2 GetRotationGizmoCenter(Vector2 size) => size * 0.5f;

        protected float GetRotationRingRadius(Vector2 size)
        {
            float fit = Math.Min(size.X, size.Y) * 0.42f;
            return Math.Clamp(fit, 16f, RotRingRadius);
        }

        protected void DrawTriAxisRotationGizmo(Draw2D renderer, Font? font, Vector2 size)
        {
            if (_rotationGizmoAlpha < 0.02f) return;

            float a = _rotationGizmoAlpha;
            Vector2 center = GetRotationGizmoCenter(size);
            float r = GetRotationRingRadius(size);
            float thin = RotRingThin;

            bool hiX = _activeHandle == ResizeHandle.RotateX || _hoveredRotationHandle == ResizeHandle.RotateX;
            bool hiY = _activeHandle == ResizeHandle.RotateY || _hoveredRotationHandle == ResizeHandle.RotateY;
            bool hiZ = _activeHandle == ResizeHandle.RotateZ || _hoveredRotationHandle == ResizeHandle.RotateZ;

            float thick = 2f;
            float thickHi = 3f;

            // X = vertical ellipse (rotate around local X), Y = horizontal, Z = in-plane circle
            DrawEllipseOutline(renderer, center, thin, r, WithAlpha(Brighten(RotColorX, hiX), a), hiX ? thickHi : thick);
            DrawEllipseOutline(renderer, center, r, thin, WithAlpha(Brighten(RotColorY, hiY), a), hiY ? thickHi : thick);
            DrawCircleOutline(renderer, center, r, WithAlpha(Brighten(RotColorZ, hiZ), a), hiZ ? thickHi : thick);

            if (font != null)
            {
                float labelSize = 0.55f;
                font.DrawString(renderer, "X", center + new Vector2(thin + 6f, -4f), labelSize, WithAlpha(RotColorX, a));
                font.DrawString(renderer, "Y", center + new Vector2(r + 4f, -4f), labelSize, WithAlpha(RotColorY, a));
                font.DrawString(renderer, "Z", center + new Vector2(-4f, -r - 10f), labelSize, WithAlpha(RotColorZ, a));
            }
        }

        protected static Vector4 Brighten(Vector4 c, bool highlight)
        {
            if (!highlight) return c;
            return new Vector4(Math.Min(1f, c.X + 0.25f), Math.Min(1f, c.Y + 0.25f), Math.Min(1f, c.Z + 0.25f), 1f);
        }

        protected void DrawCircleOutline(Draw2D renderer, Vector2 center, float radius, Vector4 color, float thickness)
        {
            renderer.DrawCircleOutline(center, radius, color, thickness, 40);
        }

        protected void DrawEllipseOutline(Draw2D renderer, Vector2 center, float rx, float ry, Vector4 color, float thickness)
        {
            const int segments = 48;
            Vector2 prev = center + new Vector2(rx, 0f);
            for (int i = 1; i <= segments; i++)
            {
                float t = i / (float)segments * MathF.PI * 2f;
                Vector2 next = center + new Vector2(MathF.Cos(t) * rx, MathF.Sin(t) * ry);
                renderer.DrawLine(prev, next, color, thickness);
                prev = next;
            }
        }

        protected float DistanceToEllipse(Vector2 point, Vector2 center, float rx, float ry)
        {
            if (rx < 1e-3f || ry < 1e-3f) return float.MaxValue;
            Vector2 d = point - center;
            float norm = (d.X * d.X) / (rx * rx) + (d.Y * d.Y) / (ry * ry);
            float radial = MathF.Sqrt(norm);
            return MathF.Abs(radial - 1f) * MathF.Min(rx, ry);
        }

        protected ResizeHandle PickRotationHandle(Vector2 localMouse, Vector2 size)
        {
            Vector2 center = GetRotationGizmoCenter(size);
            float r = GetRotationRingRadius(size);
            float thin = RotRingThin;

            float dX = DistanceToEllipse(localMouse, center, thin, r);
            float dY = DistanceToEllipse(localMouse, center, r, thin);
            float dZ = MathF.Abs((localMouse - center).Length - r);

            if (dX > RotHitTolerance && dY > RotHitTolerance && dZ > RotHitTolerance)
                return ResizeHandle.None;

            if (dX <= dY && dX <= dZ) return ResizeHandle.RotateX;
            if (dY <= dZ) return ResizeHandle.RotateY;
            return ResizeHandle.RotateZ;
        }

        protected void DrawHandle(Draw2D renderer, Vector2 pos, float size)
        {
            renderer.DrawRect(pos, new Vector2(size, size), new Vector4(1, 1, 1, 1), null);
            renderer.DrawRectOutline(pos, new Vector2(size, size), new Vector4(0, 0, 0, 1), 1f);
        }

        public override bool ProcessInput(bool inputConsumed = false)
        {
            if (inputConsumed) return false;
            
            var target = GUIDesignerGlobals.CurrentControl;
            if (target == null || OwnerUI == null || target.OwnerUI != this.OwnerUI) return false;

            Vector2 localMousePos = OwnerUI.LocalMousePosition;

            Vector2 localMouse = GetLocalMouseHitOnPlane(target.GetWorldMatrix(), localMousePos);
            
            Vector2 size = target.Size;
            float hs = 16f; // generous hit area for handles

            if (GameUI.MouseLockedControl == this)
                {
                if (GameInput.IsButtonReleased((int)MouseButton.Left))
                {
                    Console.WriteLine($"[Gizmo] Mouse released, unlocking. ActiveHandle: {_activeHandle}");
                    if (_activeHandle == ResizeHandle.Move)
                    {
                        TryReparent(target);
                    }

                    bool changed = target.Position != _controlStartPos
                        || target.Size != _controlStartSize
                        || target.Rotation != _controlStartRotation
                        || target.TDRotation != _controlStartTdRotation;

                    if (changed)
                    {
                        string member = _activeHandle switch
                        {
                            ResizeHandle.Move => "Move",
                            ResizeHandle.RotateX => "Rotate X",
                            ResizeHandle.RotateY => "Rotate Y",
                            ResizeHandle.RotateZ => "Rotate Z",
                            _ => "Resize"
                        };
                        Virtual3D.Core.HistoryManager.Push(new Virtual3D.Core.UIControlTransformCommand(
                            target,
                            _controlStartPos, target.Position,
                            _controlStartSize, target.Size,
                            _controlStartRotation, target.Rotation,
                            _controlStartTdRotation, target.TDRotation,
                            member));
                    }

                    GameUI.MouseLockedControl = null;
                    _activeHandle = ResizeHandle.None;
                    ClearGuideState();
                }
                else
                {
                    if (_activeHandle == ResizeHandle.Move)
                    {
                        Matrix4 parentWorldM = target.Parent != null ? target.Parent.GetWorldMatrix() : Matrix4.Identity;
                        Vector2 currentParentMouse = GetLocalMouseHitOnPlane(parentWorldM, localMousePos);
                        Vector2 parentDelta = currentParentMouse - _parentDragStartPos;
                        target.Position = _controlStartPos + parentDelta;
                        ApplySmartGuides(target, isMove: true);
                    }
                    else if (_activeHandle is ResizeHandle.RotateX or ResizeHandle.RotateY or ResizeHandle.RotateZ)
                    {
                        ApplyTriAxisRotation(target, localMousePos);
                        ClearGuideState();
                    }
                    else
                    {
                        ApplyResizeFromMouse(target, localMousePos);
                        ApplySmartGuides(target, isMove: false);
                    }
                }
                return true;
            }

            if (GameInput.IsButtonPressed((int)MouseButton.Left))
            {
                _activeHandle = GetHandleAt(localMouse, size, hs);
                if (_activeHandle != ResizeHandle.None)
                {
                    if (_activeHandle == ResizeHandle.Move)
                    {
                        // Check if there's a child of the target under the mouse (in viewport-local space).
                        var childAtPos = UIControl.FindDeepestControlAt(target, localMousePos, (c) => c != target && c.IsVisible);
                        if (childAtPos != null)
                        {
                            Console.WriteLine($"[Gizmo] Child {childAtPos.GetType().Name} found under mouse. Passing through 'Move' click.");
                            _activeHandle = ResizeHandle.None;
                            return false;
                        }
                    }

                    Console.WriteLine($"[Gizmo] Handle {_activeHandle} pressed at {localMousePos}. Locking mouse.");
                    _dragStartPos = localMousePos;
                    _controlStartPos = target.Position;
                    _controlStartWorldPos = target.WorldPosition;
                    _controlStartSize = target.Size;

                    _controlStartLocalMatrix = target.GetLocalMatrix();
                    _controlStartRotation = target.Rotation;
                    _controlStartTdRotation = target.TDRotation;

                    Matrix4 parentWorldM = target.Parent != null ? target.Parent.GetWorldMatrix() : Matrix4.Identity;
                    _parentDragStartPos = GetLocalMouseHitOnPlane(parentWorldM, localMousePos);

                    if (_activeHandle is ResizeHandle.RotateX or ResizeHandle.RotateY or ResizeHandle.RotateZ)
                    {
                        ConsolidateRotationToTd(target);
                        _controlStartTdRotation = target.TDRotation;
                        _controlStartRotation = 0f;
                        Vector2 centerLocal = _controlStartSize * 0.5f;
                        _rotateCenterParent = LocalPointToParentAtStart(centerLocal);
                        BeginRotationDrag();
                    }
                    else
                    {
                        _localAnchor = GetLocalAnchorForHandle(_activeHandle, _controlStartSize);
                        Vector4 anchorParent4 = new Vector4(_localAnchor.X, _localAnchor.Y, 0, 1) * _controlStartLocalMatrix;
                        _anchorParent = anchorParent4.W != 0.0f ? anchorParent4.Xy / anchorParent4.W : anchorParent4.Xy;
                    }

                    GameUI.MouseLockedControl = this;
                    ClearGuideState();
                    return true; // We consumed the click
                }
            }

            _hoveredRotationHandle = ResizeHandle.None;
            var hoverTarget = GUIDesignerGlobals.CurrentControl;
            bool ctrlHeld = Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftControl);
            if (ctrlHeld && hoverTarget != null && SupportsRotationHandle(hoverTarget))
                _hoveredRotationHandle = PickRotationHandle(localMouse, size);

            // In selection/editor mode, if we are NOT interacting with gizmo,
            // we should NOT consume input so other controls can be clicked/selected.
            return false;
        }

        protected virtual ResizeHandle GetHandleAt(Vector2 localMouse, Vector2 size, float hs)
        {
            var target = GUIDesignerGlobals.CurrentControl;
            bool ctrlHeld = Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftControl);
            if (ctrlHeld && target != null && SupportsRotationHandle(target))
            {
                ResizeHandle rot = PickRotationHandle(localMouse, size);
                if (rot != ResizeHandle.None) return rot;
            }

            if (CheckHandle(localMouse, new Vector2(-hs/2, -hs/2), hs)) return ResizeHandle.TopLeft;
            if (CheckHandle(localMouse, new Vector2(size.X/2 - hs/2, -hs/2), hs)) return ResizeHandle.Top;
            if (CheckHandle(localMouse, new Vector2(size.X - hs/2, -hs/2), hs)) return ResizeHandle.TopRight;
            if (CheckHandle(localMouse, new Vector2(size.X - hs/2, size.Y/2 - hs/2), hs)) return ResizeHandle.Right;
            if (CheckHandle(localMouse, new Vector2(size.X - hs/2, size.Y - hs/2), hs)) return ResizeHandle.BottomRight;
            if (CheckHandle(localMouse, new Vector2(size.X/2 - hs/2, size.Y - hs/2), hs)) return ResizeHandle.Bottom;
            if (CheckHandle(localMouse, new Vector2(-hs/2, size.Y - hs/2), hs)) return ResizeHandle.BottomLeft;
            if (CheckHandle(localMouse, new Vector2(-hs/2, size.Y/2 - hs/2), hs)) return ResizeHandle.Left;

            // Check move (body) - only if not near outer margins to ensure pixel perfect handle isolation
            float margin = hs / 2f;
            if (localMouse.X >= margin && localMouse.X <= size.X - margin &&
                localMouse.Y >= margin && localMouse.Y <= size.Y - margin)
                return ResizeHandle.Move;

            return ResizeHandle.None;
        }

        protected bool CheckHandle(Vector2 mousePos, Vector2 handlePos, float hs)
        {
            return mousePos.X >= handlePos.X && mousePos.X <= handlePos.X + hs &&
                   mousePos.Y >= handlePos.Y && mousePos.Y <= handlePos.Y + hs;
        }

        protected Vector2 LocalPointToParentAtStart(Vector2 localPoint)
        {
            Vector4 p = new Vector4(localPoint.X, localPoint.Y, 0f, 1f) * _controlStartLocalMatrix;
            return p.W != 0f ? p.Xy / p.W : p.Xy;
        }

        protected static void ConsolidateRotationToTd(UIControl target)
        {
            if (Math.Abs(target.Rotation) > 0.001f)
            {
                target.TDRotation = new Vector3(target.TDRotation.X, target.TDRotation.Y, target.TDRotation.Z + target.Rotation);
                target.Rotation = 0f;
            }
        }

        protected void BeginRotationDrag()
        {
            var target = GUIDesignerGlobals.CurrentControl;
            Matrix4 parentWorldM = target?.Parent != null ? target.Parent.GetWorldMatrix() : Matrix4.Identity;
            _rotateDragStartMouseParent = GetLocalMouseHitOnPlane(parentWorldM, OwnerUI!.LocalMousePosition);

            Vector2 fromCenter = _rotateDragStartMouseParent - _rotateCenterParent;
            _rotateDragStartTangentAngle = MathF.Atan2(fromCenter.Y, fromCenter.X);
        }

        protected void ApplyTriAxisRotation(UIControl target, Vector2 localMousePos)
        {
            Matrix4 parentWorldM = target.Parent != null ? target.Parent.GetWorldMatrix() : Matrix4.Identity;
            Vector2 mouseParent = GetLocalMouseHitOnPlane(parentWorldM, localMousePos);
            Vector2 dragPx = mouseParent - _rotateDragStartMouseParent;

            Vector3 td = _controlStartTdRotation;

            switch (_activeHandle)
            {
                case ResizeHandle.RotateX:
                    // Vertical mouse motion -> pitch (X axis); 1 px always = DegreesPerPixel
                    td.X = _controlStartTdRotation.X - dragPx.Y * DegreesPerPixel;
                    break;

                case ResizeHandle.RotateY:
                    // Horizontal mouse motion -> yaw (Y axis)
                    td.Y = _controlStartTdRotation.Y + dragPx.X * DegreesPerPixel;
                    break;

                case ResizeHandle.RotateZ:
                    // Tangential component along blue ring at drag start (linear px -> degrees)
                    float sin = MathF.Sin(_rotateDragStartTangentAngle);
                    float cos = MathF.Cos(_rotateDragStartTangentAngle);
                    float tangentialPx = -dragPx.X * sin + dragPx.Y * cos;
                    td.Z = _controlStartTdRotation.Z + tangentialPx * DegreesPerPixel;
                    break;
            }

            if (GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftShift)
                || GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightShift))
            {
                td.X = MathF.Round(td.X / 15f) * 15f;
                td.Y = MathF.Round(td.Y / 15f) * 15f;
                td.Z = MathF.Round(td.Z / 15f) * 15f;
            }

            target.Rotation = 0f;
            target.TDRotation = td;
        }

        protected Matrix4 BuildLocalMatrix(UIControl target, Vector2 size, Vector2 position)
        {
            Vector2 center = size * 0.5f;
            if (target.Rotation != 0 || target.TDRotation != Vector3.Zero)
            {
                Matrix4 m = Matrix4.CreateTranslation(-center.X, -center.Y, 0);
                if (target.Rotation != 0)
                    m *= Matrix4.CreateRotationZ(MathHelper.DegreesToRadians(target.Rotation));
                if (target.TDRotation != Vector3.Zero)
                {
                    m *= Matrix4.CreateRotationX(MathHelper.DegreesToRadians(target.TDRotation.X));
                    m *= Matrix4.CreateRotationY(MathHelper.DegreesToRadians(target.TDRotation.Y));
                    m *= Matrix4.CreateRotationZ(MathHelper.DegreesToRadians(target.TDRotation.Z));
                }
                Matrix4 perspective = Matrix4.Identity;
                perspective.M34 = 1.0f / (Virtual3D.Core.GameManager.Renderer?.PerspectiveDepth ?? 1000.0f);
                m *= perspective;
                m *= Matrix4.CreateTranslation(position.X + center.X, position.Y + center.Y, 0);
                return m;
            }
            return Matrix4.CreateTranslation(position.X, position.Y, 0);
        }

        protected Vector2 LocalPointToParentWithState(UIControl target, Vector2 localPoint, Vector2 size, Vector2 position)
        {
            Vector4 p = new Vector4(localPoint.X, localPoint.Y, 0f, 1f) * BuildLocalMatrix(target, size, position);
            return p.W != 0f ? p.Xy / p.W : p.Xy;
        }

        /// <summary>Parent-space position of the dragged handle for a candidate size (fixed anchor pinned at <see cref="_anchorParent"/>).</summary>
        protected Vector2 GetDragHandleInParent(UIControl target, float w, float h)
        {
            Vector2 size = new Vector2(w, h);
            Vector2 fixedLocal = GetLocalAnchorForHandle(_activeHandle, size);
            Vector2 position = ComputePositionFromAnchor(target, size, fixedLocal, _anchorParent);
            Vector2 dragLocal = GetDraggedHandleLocal(_activeHandle, size);
            return LocalPointToParentWithState(target, dragLocal, size, position);
        }

        protected void ApplyResizeFromMouse(UIControl target, Vector2 localMousePos)
        {
            Matrix4 parentWorldM = target.Parent != null ? target.Parent.GetWorldMatrix() : Matrix4.Identity;
            Vector2 mouseParent = GetLocalMouseHitOnPlane(parentWorldM, localMousePos);

            bool affectsW = _activeHandle is ResizeHandle.Left or ResizeHandle.Right
                or ResizeHandle.TopLeft or ResizeHandle.TopRight
                or ResizeHandle.BottomLeft or ResizeHandle.BottomRight;
            bool affectsH = _activeHandle is ResizeHandle.Top or ResizeHandle.Bottom
                or ResizeHandle.TopLeft or ResizeHandle.TopRight
                or ResizeHandle.BottomLeft or ResizeHandle.BottomRight;

            float w = target.Size.X;
            float h = target.Size.Y;

            if (target.Rotation == 0 && target.TDRotation == Vector3.Zero)
            {
                SolveSizeAxisAligned(mouseParent, affectsW, affectsH, ref w, ref h);
            }
            else if (affectsW && affectsH)
            {
                SolveSizeForMouse2D(target, mouseParent, ref w, ref h);
            }
            else if (affectsW)
            {
                h = _controlStartSize.Y;
                w = SolveSizeForMouse1D(target, mouseParent, w, h, solveWidth: true);
            }
            else if (affectsH)
            {
                w = _controlStartSize.X;
                h = SolveSizeForMouse1D(target, mouseParent, w, h, solveWidth: false);
            }

            w = Math.Max(1f, w);
            h = Math.Max(1f, h);

            Vector2 newSize = new Vector2(w, h);
            target.Size = newSize;
            target.Position = ComputePositionFromAnchor(target, newSize, GetLocalAnchorForHandle(_activeHandle, newSize), _anchorParent);
        }

        /// <summary>
        /// Exact inverse for unrotated controls: dragParent = _anchorParent + (dragLocal - fixedLocal).
        /// </summary>
        protected void SolveSizeAxisAligned(Vector2 mouseParent, bool affectsW, bool affectsH, ref float w, ref float h)
        {
            if (affectsW && affectsH)
            {
                switch (_activeHandle)
                {
                    case ResizeHandle.BottomRight:
                        w = mouseParent.X - _anchorParent.X;
                        h = mouseParent.Y - _anchorParent.Y;
                        break;
                    case ResizeHandle.TopLeft:
                        w = _anchorParent.X - mouseParent.X;
                        h = _anchorParent.Y - mouseParent.Y;
                        break;
                    case ResizeHandle.TopRight:
                        w = mouseParent.X - _anchorParent.X;
                        h = _anchorParent.Y - mouseParent.Y;
                        break;
                    case ResizeHandle.BottomLeft:
                        w = _anchorParent.X - mouseParent.X;
                        h = mouseParent.Y - _anchorParent.Y;
                        break;
                }
            }
            else if (affectsW)
            {
                h = _controlStartSize.Y;
                w = _activeHandle is ResizeHandle.Left or ResizeHandle.TopLeft or ResizeHandle.BottomLeft
                    ? _anchorParent.X - mouseParent.X
                    : mouseParent.X - _anchorParent.X;
            }
            else if (affectsH)
            {
                w = _controlStartSize.X;
                h = _activeHandle is ResizeHandle.Top or ResizeHandle.TopLeft or ResizeHandle.TopRight
                    ? _anchorParent.Y - mouseParent.Y
                    : mouseParent.Y - _anchorParent.Y;
            }
        }

        /// <summary>Find width or height so the dragged handle lies exactly on <paramref name="mouseParent"/>.</summary>
        protected float SolveSizeForMouse1D(UIControl target, Vector2 mouseParent, float w, float h, bool solveWidth)
        {
            for (int i = 0; i < ResizeSolveIterations; i++)
            {
                Vector2 dragParent = GetDragHandleInParent(target, w, h);
                Vector2 err = mouseParent - dragParent;
                if (err.LengthSquared < 1e-6f) break;

                float eps = solveWidth ? Math.Max(0.5f, w * 0.001f) : Math.Max(0.5f, h * 0.001f);
                Vector2 dragPlus = solveWidth
                    ? GetDragHandleInParent(target, w + eps, h)
                    : GetDragHandleInParent(target, w, h + eps);

                Vector2 deriv = (dragPlus - dragParent) / eps;
                float derivLenSq = deriv.LengthSquared;
                if (derivLenSq < 1e-10f) break;

                float step = Vector2.Dot(err, deriv) / derivLenSq;
                if (solveWidth) w += step;
                else h += step;

                w = Math.Max(1f, w);
                h = Math.Max(1f, h);
            }
            return solveWidth ? w : h;
        }

        protected void SolveSizeForMouse2D(UIControl target, Vector2 mouseParent, ref float w, ref float h)
        {
            for (int i = 0; i < ResizeSolveIterations; i++)
            {
                Vector2 dragParent = GetDragHandleInParent(target, w, h);
                Vector2 err = mouseParent - dragParent;
                if (err.LengthSquared < 1e-6f) break;

                float epsW = Math.Max(0.5f, w * 0.001f);
                float epsH = Math.Max(0.5f, h * 0.001f);
                Vector2 dDw = (GetDragHandleInParent(target, w + epsW, h) - dragParent) / epsW;
                Vector2 dDh = (GetDragHandleInParent(target, w, h + epsH) - dragParent) / epsH;

                float det = dDw.X * dDh.Y - dDw.Y * dDh.X;
                if (Math.Abs(det) < 1e-10f) break;

                w += (err.X * dDh.Y - err.Y * dDh.X) / det;
                h += (-err.X * dDw.Y + err.Y * dDw.X) / det;
                w = Math.Max(1f, w);
                h = Math.Max(1f, h);
            }
        }

        protected Vector2 GetDraggedHandleLocal(ResizeHandle handle, Vector2 size)
        {
            switch (handle)
            {
                case ResizeHandle.Left: return new Vector2(0f, size.Y / 2f);
                case ResizeHandle.Right: return new Vector2(size.X, size.Y / 2f);
                case ResizeHandle.Top: return new Vector2(size.X / 2f, 0f);
                case ResizeHandle.Bottom: return new Vector2(size.X / 2f, size.Y);
                case ResizeHandle.TopLeft: return Vector2.Zero;
                case ResizeHandle.TopRight: return new Vector2(size.X, 0f);
                case ResizeHandle.BottomLeft: return new Vector2(0f, size.Y);
                case ResizeHandle.BottomRight: return new Vector2(size.X, size.Y);
                default: return Vector2.Zero;
            }
        }

        /// <summary>
        /// Maps viewport-local mouse position into a control's local layout space (0,0 = top-left).
        /// Same perspective-correct inverse as <see cref="UIControl.UpdateLocalMouseHit"/>.
        /// </summary>
        protected Vector2 GetLocalMouseHitOnPlane(Matrix4 worldMatrix, Vector2 mousePos)
        {
            Matrix4 m = worldMatrix;
            float Sx = mousePos.X;
            float Sy = mousePos.Y;

            float a = m.M11 - Sx * m.M14;
            float b = m.M21 - Sx * m.M24;
            float e = Sx * m.M44 - m.M41;

            float c = m.M12 - Sy * m.M14;
            float d = m.M22 - Sy * m.M24;
            float f = Sy * m.M44 - m.M42;

            float det = a * d - b * c;
            if (Math.Abs(det) < 1e-6)
            {
                return new Vector2(-1000, -1000);
            }

            return new Vector2((e * d - b * f) / det, (a * f - e * c) / det);
        }

        protected Matrix4 GetRotPerspMatrix(UIControl target)
        {
            Matrix4 m = Matrix4.Identity;
            if (target.Rotation != 0)
                m *= Matrix4.CreateRotationZ(MathHelper.DegreesToRadians(target.Rotation));
                
            if (target.TDRotation != Vector3.Zero)
            {
                 m *= Matrix4.CreateRotationX(MathHelper.DegreesToRadians(target.TDRotation.X));
                 m *= Matrix4.CreateRotationY(MathHelper.DegreesToRadians(target.TDRotation.Y));
                 m *= Matrix4.CreateRotationZ(MathHelper.DegreesToRadians(target.TDRotation.Z));
            }

            Matrix4 perspective = Matrix4.Identity;
            perspective.M34 = 1.0f / (Virtual3D.Core.GameManager.Renderer?.PerspectiveDepth ?? 1000.0f);
            m *= perspective;
            return m;
        }

        protected Vector2 ComputePositionFromAnchor(UIControl target, Vector2 size, Vector2 localAnchor, Vector2 anchorParent)
        {
            if (target.Rotation == 0 && target.TDRotation == Vector3.Zero)
            {
                return anchorParent - localAnchor;
            }

            Matrix4 rotPersp = GetRotPerspMatrix(target);
            Vector2 center = size * 0.5f;
            Vector4 rotated4 = new Vector4(localAnchor.X - center.X, localAnchor.Y - center.Y, 0, 1) * rotPersp;
            Vector2 rotated = rotated4.W != 0.0f ? rotated4.Xy / rotated4.W : rotated4.Xy;
            return anchorParent - rotated - center;
        }

        protected Vector2 GetLocalAnchorForHandle(ResizeHandle handle, Vector2 startSize)
        {
            switch (handle)
            {
                case ResizeHandle.Left:
                    return new Vector2(startSize.X, startSize.Y / 2f);
                case ResizeHandle.Right:
                    return new Vector2(0f, startSize.Y / 2f);
                case ResizeHandle.Top:
                    return new Vector2(startSize.X / 2f, startSize.Y);
                case ResizeHandle.Bottom:
                    return new Vector2(startSize.X / 2f, 0f);
                case ResizeHandle.TopLeft:
                    return new Vector2(startSize.X, startSize.Y);
                case ResizeHandle.TopRight:
                    return new Vector2(0f, startSize.Y);
                case ResizeHandle.BottomLeft:
                    return new Vector2(startSize.X, 0f);
                case ResizeHandle.BottomRight:
                    return new Vector2(0f, 0f);
                default:
                    return Vector2.Zero;
            }
        }

        protected virtual void ApplyTransform(UIControl target, Vector2 delta)
        {
            switch (_activeHandle)
            {
                case ResizeHandle.Move:
                    target.Position = _controlStartPos + delta;
                    break;
                case ResizeHandle.Right:
                    target.Size = new Vector2(Math.Max(1, _controlStartSize.X + delta.X), _controlStartSize.Y);
                    break;
                case ResizeHandle.Left:
                    float newW = Math.Max(1, _controlStartSize.X - delta.X);
                    float actualDeltaX = _controlStartSize.X - newW;
                    target.Position = new Vector2(_controlStartPos.X + actualDeltaX, _controlStartPos.Y);
                    target.Size = new Vector2(newW, _controlStartSize.Y);
                    break;
                case ResizeHandle.Bottom:
                    target.Size = new Vector2(_controlStartSize.X, Math.Max(1, _controlStartSize.Y + delta.Y));
                    break;
                case ResizeHandle.Top:
                    float newH = Math.Max(1, _controlStartSize.Y - delta.Y);
                    float actualDeltaY = _controlStartSize.Y - newH;
                    target.Position = new Vector2(_controlStartPos.X, _controlStartPos.Y + actualDeltaY);
                    target.Size = new Vector2(_controlStartSize.X, newH);
                    break;
                case ResizeHandle.BottomRight:
                    target.Size = new Vector2(Math.Max(1, _controlStartSize.X + delta.X), Math.Max(1, _controlStartSize.Y + delta.Y));
                    break;
                case ResizeHandle.TopLeft:
                    float nW = Math.Max(1, _controlStartSize.X - delta.X);
                    float nH = Math.Max(1, _controlStartSize.Y - delta.Y);
                    target.Position = new Vector2(_controlStartPos.X + (_controlStartSize.X - nW), _controlStartPos.Y + (_controlStartSize.Y - nH));
                    target.Size = new Vector2(nW, nH);
                    break;
                case ResizeHandle.TopRight:
                    float nW2 = Math.Max(1, _controlStartSize.X + delta.X);
                    float nH2 = Math.Max(1, _controlStartSize.Y - delta.Y);
                    target.Position = new Vector2(_controlStartPos.X, _controlStartPos.Y + (_controlStartSize.Y - nH2));
                    target.Size = new Vector2(nW2, nH2);
                    break;
                case ResizeHandle.BottomLeft:
                    float nW3 = Math.Max(1, _controlStartSize.X - delta.X);
                    float nH3 = Math.Max(1, _controlStartSize.Y + delta.Y);
                    target.Position = new Vector2(_controlStartPos.X + (_controlStartSize.X - nW3), _controlStartPos.Y);
                    target.Size = new Vector2(nW3, nH3);
                    break;
            }

            // Removed redundant check from ApplyTransform as it's now handled in ProcessInput
        }

        /// <summary>
        /// Snap moving/resized edges to nearby control edges (L/R/T/B), with hysteresis release
        /// and guide lines drawn to the closest matching control.
        /// </summary>
        private void ApplySmartGuides(UIControl target, bool isMove)
        {
            _activeGuideLines.Clear();
            if (OwnerUI == null) return;

            bool affectL = isMove || _activeHandle is ResizeHandle.Left or ResizeHandle.TopLeft or ResizeHandle.BottomLeft;
            bool affectR = isMove || _activeHandle is ResizeHandle.Right or ResizeHandle.TopRight or ResizeHandle.BottomRight;
            bool affectT = isMove || _activeHandle is ResizeHandle.Top or ResizeHandle.TopLeft or ResizeHandle.TopRight;
            bool affectB = isMove || _activeHandle is ResizeHandle.Bottom or ResizeHandle.BottomLeft or ResizeHandle.BottomRight;

            if (!affectL && !affectR && !affectT && !affectB)
                return;

            _guideScratch.Clear();
            CollectGuideCandidates(OwnerUI, target, _guideScratch);
            if (_guideScratch.Count == 0)
            {
                _hasSnapLockX = false;
                _hasSnapLockY = false;
                return;
            }

            Vector2 abs = target.GetAbsolutePosition();
            Vector2 size = target.Size;

            if (isMove)
            {
                ApplyMoveAxisSnap(target, ref abs, size, vertical: true, affectL, affectR);
                abs = target.GetAbsolutePosition();
                size = target.Size;
                ApplyMoveAxisSnap(target, ref abs, size, vertical: false, affectT, affectB);
            }
            else
            {
                ApplyResizeEdgeSnap(target, ref abs, ref size, GuideEdge.Left, affectL);
                abs = target.GetAbsolutePosition();
                size = target.Size;
                ApplyResizeEdgeSnap(target, ref abs, ref size, GuideEdge.Right, affectR);
                abs = target.GetAbsolutePosition();
                size = target.Size;
                ApplyResizeEdgeSnap(target, ref abs, ref size, GuideEdge.Top, affectT);
                abs = target.GetAbsolutePosition();
                size = target.Size;
                ApplyResizeEdgeSnap(target, ref abs, ref size, GuideEdge.Bottom, affectB);
            }
        }

        private void ApplyMoveAxisSnap(
            UIControl target,
            ref Vector2 abs,
            Vector2 size,
            bool vertical,
            bool affectPrimary,
            bool affectSecondary)
        {
            GuideEdge primaryEdge = vertical ? GuideEdge.Left : GuideEdge.Top;
            GuideEdge secondaryEdge = vertical ? GuideEdge.Right : GuideEdge.Bottom;
            bool hasLock = vertical ? _hasSnapLockX : _hasSnapLockY;

            // Hysteresis: stay locked until raw edge drifts past release distance.
            if (hasLock)
            {
                GuideEdge lockedEdge = vertical ? _snapLockXMovingEdge : _snapLockYMovingEdge;
                float lockValue = vertical ? _snapLockXValue : _snapLockYValue;
                UIControl? partner = vertical ? _snapLockXPartner : _snapLockYPartner;
                GuideEdge partnerEdge = vertical ? _snapLockXPartnerEdge : _snapLockYPartnerEdge;

                float rawEdge = GetEdgeValue(abs, size, lockedEdge);
                if (Math.Abs(rawEdge - lockValue) <= GuideReleasePx && partner != null)
                {
                    float delta = lockValue - rawEdge;
                    if (vertical)
                        target.Position = new Vector2(target.Position.X + delta, target.Position.Y);
                    else
                        target.Position = new Vector2(target.Position.X, target.Position.Y + delta);

                    abs = target.GetAbsolutePosition();
                    AddGuideLine(abs, size, lockedEdge, partner, partnerEdge, vertical);
                    return;
                }

                if (vertical) { _hasSnapLockX = false; _snapLockXPartner = null; }
                else { _hasSnapLockY = false; _snapLockYPartner = null; }
            }

            if (!TryFindBestMoveSnap(abs, size, vertical, affectPrimary, primaryEdge, affectSecondary, secondaryEdge,
                    out GuideEdge movingEdge, out float guideValue, out GuideCandidate partnerCand, out float bestDelta))
                return;

            if (vertical)
            {
                target.Position = new Vector2(target.Position.X + bestDelta, target.Position.Y);
                _hasSnapLockX = true;
                _snapLockXValue = guideValue;
                _snapLockXMovingEdge = movingEdge;
                _snapLockXPartner = partnerCand.Control;
                _snapLockXPartnerEdge = partnerCand.Edge;
            }
            else
            {
                target.Position = new Vector2(target.Position.X, target.Position.Y + bestDelta);
                _hasSnapLockY = true;
                _snapLockYValue = guideValue;
                _snapLockYMovingEdge = movingEdge;
                _snapLockYPartner = partnerCand.Control;
                _snapLockYPartnerEdge = partnerCand.Edge;
            }

            abs = target.GetAbsolutePosition();
            AddGuideLine(abs, size, movingEdge, partnerCand.Control, partnerCand.Edge, vertical);
        }

        private bool TryFindBestMoveSnap(
            Vector2 abs,
            Vector2 size,
            bool vertical,
            bool affectPrimary,
            GuideEdge primaryEdge,
            bool affectSecondary,
            GuideEdge secondaryEdge,
            out GuideEdge movingEdge,
            out float guideValue,
            out GuideCandidate partner,
            out float bestDelta)
        {
            movingEdge = primaryEdge;
            guideValue = 0f;
            partner = default;
            bestDelta = 0f;

            float bestEdgeDist = float.MaxValue;
            float bestSpatial = float.MaxValue;
            bool found = false;

            GuideEdge bestMovingEdge = primaryEdge;
            float bestGuideValue = 0f;
            GuideCandidate bestPartner = default;
            float bestD = 0f;

            for (int pass = 0; pass < 2; pass++)
            {
                GuideEdge edge = pass == 0 ? primaryEdge : secondaryEdge;
                bool enabled = pass == 0 ? affectPrimary : affectSecondary;
                if (!enabled) continue;

                float edgeVal = GetEdgeValue(abs, size, edge);
                for (int i = 0; i < _guideScratch.Count; i++)
                {
                    var cand = _guideScratch[i];
                    if (cand.IsVertical != vertical) continue;

                    float dist = Math.Abs(edgeVal - cand.Value);
                    if (dist > GuideSnapPx) continue;

                    float spatial = PerpendicularDistance(abs, size, cand.AbsPos, cand.Size, vertical);
                    if (dist < bestEdgeDist - 0.01f
                        || (Math.Abs(dist - bestEdgeDist) <= 0.01f && spatial < bestSpatial))
                    {
                        bestEdgeDist = dist;
                        bestSpatial = spatial;
                        bestMovingEdge = edge;
                        bestGuideValue = cand.Value;
                        bestPartner = cand;
                        bestD = cand.Value - edgeVal;
                        found = true;
                    }
                }
            }

            if (found)
            {
                movingEdge = bestMovingEdge;
                guideValue = bestGuideValue;
                partner = bestPartner;
                bestDelta = bestD;
            }

            return found;
        }

        private void ApplyResizeEdgeSnap(
            UIControl target,
            ref Vector2 abs,
            ref Vector2 size,
            GuideEdge movingEdge,
            bool enabled)
        {
            if (!enabled) return;

            bool vertical = movingEdge is GuideEdge.Left or GuideEdge.Right;
            bool hasLock = vertical ? _hasSnapLockX : _hasSnapLockY;
            GuideEdge lockMovingEdge = vertical ? _snapLockXMovingEdge : _snapLockYMovingEdge;

            // Only keep hysteresis lock if it matches this moving edge.
            if (hasLock && lockMovingEdge == movingEdge)
            {
                float lockValue = vertical ? _snapLockXValue : _snapLockYValue;
                UIControl? partner = vertical ? _snapLockXPartner : _snapLockYPartner;
                GuideEdge partnerEdge = vertical ? _snapLockXPartnerEdge : _snapLockYPartnerEdge;
                float rawEdge = GetEdgeValue(abs, size, movingEdge);

                if (Math.Abs(rawEdge - lockValue) <= GuideReleasePx && partner != null)
                {
                    ApplyResizeToEdge(target, ref abs, ref size, movingEdge, lockValue);
                    AddGuideLine(abs, size, movingEdge, partner, partnerEdge, vertical);
                    return;
                }

                if (vertical) { _hasSnapLockX = false; _snapLockXPartner = null; }
                else { _hasSnapLockY = false; _snapLockYPartner = null; }
            }
            else if (hasLock && lockMovingEdge != movingEdge && vertical == (lockMovingEdge is GuideEdge.Left or GuideEdge.Right))
            {
                // Different edge on same axis is handled by its own call; don't clear here.
            }

            float edgeVal = GetEdgeValue(abs, size, movingEdge);
            float bestDist = float.MaxValue;
            float bestSpatial = float.MaxValue;
            GuideCandidate best = default;
            bool found = false;

            for (int i = 0; i < _guideScratch.Count; i++)
            {
                var cand = _guideScratch[i];
                if (cand.IsVertical != vertical) continue;

                float dist = Math.Abs(edgeVal - cand.Value);
                if (dist > GuideSnapPx) continue;

                float spatial = PerpendicularDistance(abs, size, cand.AbsPos, cand.Size, vertical);
                if (dist < bestDist - 0.01f
                    || (Math.Abs(dist - bestDist) <= 0.01f && spatial < bestSpatial))
                {
                    bestDist = dist;
                    bestSpatial = spatial;
                    best = cand;
                    found = true;
                }
            }

            if (!found) return;

            ApplyResizeToEdge(target, ref abs, ref size, movingEdge, best.Value);

            if (vertical)
            {
                _hasSnapLockX = true;
                _snapLockXValue = best.Value;
                _snapLockXMovingEdge = movingEdge;
                _snapLockXPartner = best.Control;
                _snapLockXPartnerEdge = best.Edge;
            }
            else
            {
                _hasSnapLockY = true;
                _snapLockYValue = best.Value;
                _snapLockYMovingEdge = movingEdge;
                _snapLockYPartner = best.Control;
                _snapLockYPartnerEdge = best.Edge;
            }

            AddGuideLine(abs, size, movingEdge, best.Control, best.Edge, vertical);
        }

        private void ApplyResizeToEdge(
            UIControl target,
            ref Vector2 abs,
            ref Vector2 size,
            GuideEdge movingEdge,
            float guideValue)
        {
            switch (movingEdge)
            {
                case GuideEdge.Left:
                {
                    float right = abs.X + size.X;
                    float newW = Math.Max(1f, right - guideValue);
                    float dx = (right - newW) - abs.X;
                    target.Position = new Vector2(target.Position.X + dx, target.Position.Y);
                    target.Size = new Vector2(newW, size.Y);
                    break;
                }
                case GuideEdge.Right:
                {
                    float newW = Math.Max(1f, guideValue - abs.X);
                    target.Size = new Vector2(newW, size.Y);
                    break;
                }
                case GuideEdge.Top:
                {
                    float bottom = abs.Y + size.Y;
                    float newH = Math.Max(1f, bottom - guideValue);
                    float dy = (bottom - newH) - abs.Y;
                    target.Position = new Vector2(target.Position.X, target.Position.Y + dy);
                    target.Size = new Vector2(size.X, newH);
                    break;
                }
                case GuideEdge.Bottom:
                {
                    float newH = Math.Max(1f, guideValue - abs.Y);
                    target.Size = new Vector2(size.X, newH);
                    break;
                }
            }

            abs = target.GetAbsolutePosition();
            size = target.Size;
        }

        private void AddGuideLine(
            Vector2 movingAbs,
            Vector2 movingSize,
            GuideEdge movingEdge,
            UIControl partner,
            GuideEdge partnerEdge,
            bool vertical)
        {
            Vector2 pAbs = partner.GetAbsolutePosition();
            Vector2 pSize = partner.Size;

            Vector2 from = GetEdgeMidpoint(movingAbs, movingSize, movingEdge);
            Vector2 to = GetEdgeMidpoint(pAbs, pSize, partnerEdge);

            // Span the full overlapping range so the guide visually bridges both controls.
            if (vertical)
            {
                float y0 = Math.Min(movingAbs.Y, pAbs.Y);
                float y1 = Math.Max(movingAbs.Y + movingSize.Y, pAbs.Y + pSize.Y);
                float x = GetEdgeValue(movingAbs, movingSize, movingEdge);
                from = new Vector2(x, y0);
                to = new Vector2(x, y1);
            }
            else
            {
                float x0 = Math.Min(movingAbs.X, pAbs.X);
                float x1 = Math.Max(movingAbs.X + movingSize.X, pAbs.X + pSize.X);
                float y = GetEdgeValue(movingAbs, movingSize, movingEdge);
                from = new Vector2(x0, y);
                to = new Vector2(x1, y);
            }

            _activeGuideLines.Add(new ActiveGuideLine
            {
                IsVertical = vertical,
                Axis = vertical ? from.X : from.Y,
                From = from,
                To = to
            });
        }

        private static float GetEdgeValue(Vector2 abs, Vector2 size, GuideEdge edge) => edge switch
        {
            GuideEdge.Left => abs.X,
            GuideEdge.Right => abs.X + size.X,
            GuideEdge.Top => abs.Y,
            GuideEdge.Bottom => abs.Y + size.Y,
            _ => abs.X
        };

        private static Vector2 GetEdgeMidpoint(Vector2 abs, Vector2 size, GuideEdge edge) => edge switch
        {
            GuideEdge.Left => new Vector2(abs.X, abs.Y + size.Y * 0.5f),
            GuideEdge.Right => new Vector2(abs.X + size.X, abs.Y + size.Y * 0.5f),
            GuideEdge.Top => new Vector2(abs.X + size.X * 0.5f, abs.Y),
            GuideEdge.Bottom => new Vector2(abs.X + size.X * 0.5f, abs.Y + size.Y),
            _ => abs
        };

        /// <summary>
        /// Distance along the axis perpendicular to the guide (Y for vertical/X guides, X for horizontal/Y guides).
        /// Overlapping rects score 0 so they win closeness ties.
        /// </summary>
        private static float PerpendicularDistance(
            Vector2 aPos, Vector2 aSize,
            Vector2 bPos, Vector2 bSize,
            bool verticalGuide)
        {
            if (verticalGuide)
            {
                float a0 = aPos.Y, a1 = aPos.Y + aSize.Y;
                float b0 = bPos.Y, b1 = bPos.Y + bSize.Y;
                if (a1 < b0) return b0 - a1;
                if (b1 < a0) return a0 - b1;
                return 0f;
            }
            else
            {
                float a0 = aPos.X, a1 = aPos.X + aSize.X;
                float b0 = bPos.X, b1 = bPos.X + bSize.X;
                if (a1 < b0) return b0 - a1;
                if (b1 < a0) return a0 - b1;
                return 0f;
            }
        }

        private void CollectGuideCandidates(GameUI ui, UIControl moving, List<GuideCandidate> into)
        {
            for (int i = 0; i < ui.Roots.Count; i++)
                CollectGuideCandidatesRecursive(ui.Roots[i], moving, into);
        }

        private void CollectGuideCandidatesRecursive(UIControl control, UIControl moving, List<GuideCandidate> into)
        {
            if (control == null || !control.IsVisible) return;
            if (control == moving) return;
            if (IsDescendantOf(control, moving)) return; // moving with parent
            if (control is GUIDesignerGizmo || control.IsInternal) return;

            // Board is the canvas — skip its edges (everything overlaps it) but still walk children.
            bool skipSelfEdges = control is IDesignerBoard;

            if (!skipSelfEdges)
            {
                Vector2 abs = control.GetAbsolutePosition();
                Vector2 size = control.Size;
                if (size.X > 0.5f && size.Y > 0.5f)
                {
                    into.Add(new GuideCandidate { Control = control, Edge = GuideEdge.Left, Value = abs.X, IsVertical = true, AbsPos = abs, Size = size });
                    into.Add(new GuideCandidate { Control = control, Edge = GuideEdge.Right, Value = abs.X + size.X, IsVertical = true, AbsPos = abs, Size = size });
                    into.Add(new GuideCandidate { Control = control, Edge = GuideEdge.Top, Value = abs.Y, IsVertical = false, AbsPos = abs, Size = size });
                    into.Add(new GuideCandidate { Control = control, Edge = GuideEdge.Bottom, Value = abs.Y + size.Y, IsVertical = false, AbsPos = abs, Size = size });
                }
            }

            for (int i = 0; i < control.Children.Count; i++)
            {
                if (control.Children[i] is UIControl child)
                    CollectGuideCandidatesRecursive(child, moving, into);
            }
        }

        private static bool IsDescendantOf(UIControl node, UIControl ancestor)
        {
            for (UIControl? p = node.Parent; p != null; p = p.Parent)
            {
                if (p == ancestor) return true;
            }
            return false;
        }

        protected void TryReparent(UIControl target)
        {
            if (OwnerUI == null) return;

            Vector2 localPos = OwnerUI.LocalMousePosition;
            Vector2 targetAbsPos = target.GetAbsolutePosition(); // Relative to Viewport Origin
            Console.WriteLine($"[Gizmo] TryReparent for {target.Name}. LocalMouse: {localPos}, TargetAbs: {targetAbsPos}");

            // Find potential parent (Top-most control that AcceptsChildren at local position)
            UIControl? potentialParent = null;

            // Search in Roots (usually contains Board, and other root-level controls)
            // We search in reverse Z-order (top-most first)
            for (int i = OwnerUI.Roots.Count - 1; i >= 0; i--)
            {
                var root = OwnerUI.Roots[i];
                var found = UIControl.FindDeepestControlAt(root, localPos, (c) => c.AcceptsChildren, target);
                if (found != null)
                {
                    potentialParent = found;
                    break;
                }
            }

            if (potentialParent != null)
            {
                bool isAlreadyChild = target.Parent == potentialParent;
                
                // Special case: ToolBar assignment to Window
                if (target is IToolBar toolBar && potentialParent is IWindow window)
                {
                    if (window.ToolBar != toolBar)
                    {
                        Console.WriteLine($"[Gizmo] Assigning {target.Name} to {window.Name}.ToolBar");
                        
                        // Unparent from current parent (could be a regular parent or another window's ToolBar setter)
                        if (target.Parent != null) target.Parent.RemoveChild(target);
                        else OwnerUI.RemoveControl(target);
                        
                        // Assigning to window.ToolBar handles the AddChild internally in IWindow.ToolBar setter
                        window.ToolBar = toolBar;
                    }
                    return;
                }

                if (potentialParent != target && isAlreadyChild == false)
                {
                    Console.WriteLine($"[Gizmo] Reparenting {target.Name} to {potentialParent.Name}");
                    
                    var oldParent = target.Parent;
                    Virtual3D.Core.HistoryManager.Push(new Virtual3D.Core.ReparentCommand(OwnerUI, target, oldParent, potentialParent));

                    // Reparent
                    if (target.Parent != null) target.Parent.RemoveChild(target);
                    else OwnerUI.RemoveControl(target);

                    potentialParent.AddChild(target);
                    
                    // Preserve position (All in Viewport-Local space)
                    Vector2 basePos = potentialParent.GetChildBasePosition(target);
                    target.Position = targetAbsPos - basePos;
                    Console.WriteLine($"[Gizmo] Reparented {target.Name}. New LocalPos: {target.Position}. New Abs: {target.GetAbsolutePosition()} (should be {targetAbsPos})");
                }
            }
            else if (target.Parent != null)
            {
                // Move back to root level if dropped on nothing/empty space
                Console.WriteLine($"[Gizmo] Moving {target.Name} to Root Level");
                Vector2 targetAbs = target.GetAbsolutePosition();
                
                var oldParent = target.Parent;
                Virtual3D.Core.HistoryManager.Push(new Virtual3D.Core.ReparentCommand(OwnerUI, target, oldParent, null));

                // If it was a ToolBar in a Window, the setter handles removal from hierarchy
                if (target is IToolBar tb && target.Parent is IWindow win && win.ToolBar == tb)
                {
                    win.ToolBar = null;
                }
                else
                {
                    target.Parent.RemoveChild(target);
                }

                OwnerUI.AddControl(target);
                target.Position = targetAbs; // Remains relative to viewport origin
                Console.WriteLine($"[Gizmo] Moved {target.Name} to Root. New LocalPos: {target.Position}");
            }
        }
    }
}
