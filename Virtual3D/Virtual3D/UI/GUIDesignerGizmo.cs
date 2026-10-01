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
            public float Value;
            public bool IsVertical;
            public Vector2 Vertex;
        }

        private struct ActiveGuideLine
        {
            public bool IsVertical;
            public float Axis;
            public Vector2 From;
            public Vector2 To;
        }

        protected ResizeHandle _activeHandle = ResizeHandle.None;
        /// <summary>Shift+LMB window grab: move stays armed only while Shift and LMB are held.</summary>
        protected bool _shiftMoveRequiresModifiers;
        protected Vector2 _dragStartPos;
        protected Vector2 _controlStartPos;
        protected Vector2 _controlStartWorldPos;
        protected Vector2 _controlStartSize;
        private readonly List<(UIControl Control, Vector2 StartPos, Vector2 StartAbs)> _multiMovePeers = new();
        private bool _multiMoveActive;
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
        private int _snapLockXMovingVertex;
        private UIControl? _snapLockXPartner;

        private bool _hasSnapLockY;
        private float _snapLockYValue;
        private int _snapLockYMovingVertex;
        private UIControl? _snapLockYPartner;

        public GUIDesignerGizmo()
        {
            IsVisible = true;
            IsInternal = true;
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

            bool rotModHeld = IsRotationModifierDown();
            bool inGizmoArea = rotModHeld && IsMouseInGizmoBounds(target);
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
                bool shiftHeld = GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftShift)
                    || GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightShift);
                bool endDrag = GameInput.IsButtonReleased((int)MouseButton.Left)
                    || (_shiftMoveRequiresModifiers && !shiftHeld);

                if (endDrag)
                {
                    Console.WriteLine($"[Gizmo] Mouse released, unlocking. ActiveHandle: {_activeHandle}");
                    if (_activeHandle == ResizeHandle.Move && GameInput.IsButtonReleased((int)MouseButton.Left))
                    {
                        TryReparentMovedControls(target);
                    }

                    CommitTransformHistory(target);

                    GameUI.MouseLockedControl = null;
                    _activeHandle = ResizeHandle.None;
                    _shiftMoveRequiresModifiers = false;
                    _multiMoveActive = false;
                    _multiMovePeers.Clear();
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
                        ApplyTranslateStep(target);
                        ApplySmartGuides(target, isMove: true);
                        ApplyMultiMovePeers(target);
                    }
                    else if (_activeHandle is ResizeHandle.RotateX or ResizeHandle.RotateY or ResizeHandle.RotateZ)
                    {
                        ApplyTriAxisRotation(target, localMousePos);
                        ClearGuideState();
                    }
                    else
                    {
                        ApplyResizeFromMouse(target, localMousePos);
                        ApplyResizeStep(target);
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
                            // Multi-select: dragging a selected child (or under a selected peer) still moves the set.
                            if (GUIDesignerGlobals.SelectedControls.Count < 2
                                || !IsUnderMultiSelection(childAtPos))
                            {
                                Console.WriteLine($"[Gizmo] Child {childAtPos.GetType().Name} found under mouse. Passing through 'Move' click.");
                                _activeHandle = ResizeHandle.None;
                                return false;
                            }
                        }
                    }

                    BeginMoveOrResizeDrag(target, localMousePos, requireShiftHeld: false);
                    CaptureMultiMovePeers(target);
                    return true; // We consumed the click
                }
            }

            _hoveredRotationHandle = ResizeHandle.None;
            var hoverTarget = GUIDesignerGlobals.CurrentControl;
            if (IsRotationModifierDown() && hoverTarget != null && SupportsRotationHandle(hoverTarget))
                _hoveredRotationHandle = PickRotationHandle(localMouse, size);

            // In selection/editor mode, if we are NOT interacting with gizmo,
            // we should NOT consume input so other controls can be clicked/selected.
            return false;
        }

        /// <summary>
        /// True when the viewport mouse is over a resize/rotate handle of <paramref name="target"/>
        /// (not the move body). Used so multi-select drag does not steal handle clicks.
        /// </summary>
        public bool IsOverNonMoveHandle(UIControl target, Vector2 viewportLocalMouse)
        {
            if (target == null || OwnerUI == null)
                return false;
            Vector2 localMouse = GetLocalMouseHitOnPlane(target.GetWorldMatrix(), viewportLocalMouse);
            ResizeHandle handle = GetHandleAt(localMouse, target.Size, 16f);
            return handle != ResizeHandle.None && handle != ResizeHandle.Move;
        }

        /// <summary>
        /// Shift+LMB on a filled window: select/move the window even when children cover it.
        /// Drag continues only while Shift and LMB stay held.
        /// </summary>
        public void BeginForcedShiftMove(UIControl target, Vector2 viewportLocalMouse)
        {
            if (OwnerUI == null) return;
            _activeHandle = ResizeHandle.Move;
            BeginMoveOrResizeDrag(target, viewportLocalMouse, requireShiftHeld: true);
            CaptureMultiMovePeers(target);
        }

        /// <summary>
        /// Start a move drag on the primary (and any multi-selected peers) from a viewport click
        /// on one of the selected controls.
        /// </summary>
        public void BeginMultiSelectionMove(UIControl primary, Vector2 viewportLocalMouse)
        {
            if (OwnerUI == null || primary == null) return;
            _activeHandle = ResizeHandle.Move;
            BeginMoveOrResizeDrag(primary, viewportLocalMouse, requireShiftHeld: false);
            CaptureMultiMovePeers(primary);
        }

        private void CaptureMultiMovePeers(UIControl primary)
        {
            _multiMovePeers.Clear();
            _multiMoveActive = false;
            if (_activeHandle != ResizeHandle.Move)
                return;

            var selected = GUIDesignerGlobals.SelectedControls;
            if (selected.Count < 2)
                return;

            for (int i = 0; i < selected.Count; i++)
            {
                UIControl? c = selected[i];
                if (c == null || ReferenceEquals(c, primary))
                    continue;
                if (c is IDesignerBoard || c.IsInternal)
                    continue;
                // Skip descendants of primary or of another selected control — they ride along.
                if (IsDescendantOfControl(c, primary))
                    continue;
                if (HasSelectedAncestor(c, primary))
                    continue;
                if (IsDescendantOfControl(primary, c))
                    continue;

                _multiMovePeers.Add((c, c.Position, c.GetAbsolutePosition()));
            }

            _multiMoveActive = _multiMovePeers.Count > 0;
            if (_multiMoveActive)
                Console.WriteLine($"[Gizmo] Multi-move with {_multiMovePeers.Count} peer(s)");
        }

        private void ApplyMultiMovePeers(UIControl primary)
        {
            if (!_multiMoveActive || _multiMovePeers.Count == 0)
                return;

            Vector2 absDelta = primary.GetAbsolutePosition() - _controlStartWorldPos;
            for (int i = 0; i < _multiMovePeers.Count; i++)
            {
                var (control, _, startAbs) = _multiMovePeers[i];
                if (control == null)
                    continue;

                Vector2 desiredAbs = startAbs + absDelta;
                if (control.Parent is UIControl parent)
                    control.Position = desiredAbs - parent.GetChildBasePosition(control);
                else
                    control.Position = desiredAbs;
            }
        }

        private void CommitTransformHistory(UIControl target)
        {
            string member = _activeHandle switch
            {
                ResizeHandle.Move => "Move",
                ResizeHandle.RotateX => "Rotate X",
                ResizeHandle.RotateY => "Rotate Y",
                ResizeHandle.RotateZ => "Rotate Z",
                _ => "Resize"
            };

            if (_multiMoveActive && _multiMovePeers.Count > 0 && _activeHandle == ResizeHandle.Move)
            {
                var cmds = new List<Virtual3D.Core.UIControlTransformCommand>();
                bool primaryChanged = target.Position != _controlStartPos
                    || target.Size != _controlStartSize
                    || target.Rotation != _controlStartRotation
                    || target.TDRotation != _controlStartTdRotation;
                if (primaryChanged)
                {
                    cmds.Add(new Virtual3D.Core.UIControlTransformCommand(
                        target,
                        _controlStartPos, target.Position,
                        _controlStartSize, target.Size,
                        _controlStartRotation, target.Rotation,
                        _controlStartTdRotation, target.TDRotation,
                        member));
                }

                for (int i = 0; i < _multiMovePeers.Count; i++)
                {
                    var (control, startPos, _) = _multiMovePeers[i];
                    if (control == null || control.Position == startPos)
                        continue;
                    cmds.Add(new Virtual3D.Core.UIControlTransformCommand(
                        control,
                        startPos, control.Position,
                        control.Size, control.Size,
                        control.Rotation, control.Rotation,
                        control.TDRotation, control.TDRotation,
                        member));
                }

                if (cmds.Count == 1)
                    Virtual3D.Core.HistoryManager.PushExecuted(cmds[0]);
                else if (cmds.Count > 1)
                    Virtual3D.Core.HistoryManager.PushExecuted(new Virtual3D.Core.MultiUIControlTransformCommand(cmds, member));
                return;
            }

            bool changed = target.Position != _controlStartPos
                || target.Size != _controlStartSize
                || target.Rotation != _controlStartRotation
                || target.TDRotation != _controlStartTdRotation;

            if (!changed)
                return;

            Virtual3D.Core.HistoryManager.PushExecuted(new Virtual3D.Core.UIControlTransformCommand(
                target,
                _controlStartPos, target.Position,
                _controlStartSize, target.Size,
                _controlStartRotation, target.Rotation,
                _controlStartTdRotation, target.TDRotation,
                member));
        }

        private static bool IsDescendantOfControl(UIControl node, UIControl ancestor)
        {
            for (UIControl? p = node.Parent; p != null; p = p.Parent)
            {
                if (ReferenceEquals(p, ancestor))
                    return true;
            }
            return false;
        }

        private static bool HasSelectedAncestor(UIControl node, UIControl skip)
        {
            for (UIControl? p = node.Parent; p != null; p = p.Parent)
            {
                if (ReferenceEquals(p, skip))
                    continue;
                if (GUIDesignerGlobals.IsSelected(p))
                    return true;
            }
            return false;
        }

        private static bool IsUnderMultiSelection(UIControl node)
        {
            for (UIControl? p = node; p != null; p = p.Parent)
            {
                if (GUIDesignerGlobals.IsSelected(p))
                    return true;
            }
            return false;
        }

        private void BeginMoveOrResizeDrag(UIControl target, Vector2 localMousePos, bool requireShiftHeld)
        {
            if (_activeHandle == ResizeHandle.None)
                _activeHandle = ResizeHandle.Move;

            Console.WriteLine($"[Gizmo] Handle {_activeHandle} pressed at {localMousePos}. Locking mouse.");
            _dragStartPos = localMousePos;
            _controlStartPos = target.Position;
            _controlStartWorldPos = target.WorldPosition;
            _controlStartSize = target.Size;

            _controlStartLocalMatrix = target.GetLocalMatrix();
            _controlStartRotation = target.Rotation;
            _controlStartTdRotation = target.TDRotation;
            _shiftMoveRequiresModifiers = requireShiftHeld;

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
        }

        protected virtual ResizeHandle GetHandleAt(Vector2 localMouse, Vector2 size, float hs)
        {
            var target = GUIDesignerGlobals.CurrentControl;
            if (IsRotationModifierDown() && target != null && SupportsRotationHandle(target))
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

        protected static bool IsRotationModifierDown()
        {
            return GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftControl)
                || GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightControl)
                || GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftAlt)
                || GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightAlt);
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
                    td.X = _controlStartTdRotation.X + dragPx.Y * DegreesPerPixel;
                    break;

                case ResizeHandle.RotateY:
                    // Horizontal mouse motion -> yaw (Y axis). Screen-space X is inverted vs
                    // CreateRotationY so dragging right turns the control the same way it looks.
                    td.Y = _controlStartTdRotation.Y - dragPx.X * DegreesPerPixel;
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
            else if (GUIDesignerGlobals.RotateStepMode)
            {
                float step = GUIDesignerGlobals.RotateStepDegrees;
                td.X = GUIDesignerGlobals.SnapDelta(_controlStartTdRotation.X, td.X, step);
                td.Y = GUIDesignerGlobals.SnapDelta(_controlStartTdRotation.Y, td.Y, step);
                td.Z = GUIDesignerGlobals.SnapDelta(_controlStartTdRotation.Z, td.Z, step);
            }

            target.Rotation = 0f;
            target.TDRotation = td;
        }

        private void ApplyTranslateStep(UIControl target)
        {
            if (!GUIDesignerGlobals.TranslateStepMode) return;
            float step = GUIDesignerGlobals.TranslateStepPx;
            target.Position = new Vector2(
                GUIDesignerGlobals.SnapDelta(_controlStartPos.X, target.Position.X, step),
                GUIDesignerGlobals.SnapDelta(_controlStartPos.Y, target.Position.Y, step));
        }

        private void ApplyResizeStep(UIControl target)
        {
            if (!GUIDesignerGlobals.ResizeStepMode) return;
            float step = GUIDesignerGlobals.ResizeStepPx;
            target.Position = new Vector2(
                GUIDesignerGlobals.SnapDelta(_controlStartPos.X, target.Position.X, step),
                GUIDesignerGlobals.SnapDelta(_controlStartPos.Y, target.Position.Y, step));
            target.Size = new Vector2(
                Math.Max(1f, GUIDesignerGlobals.SnapDelta(_controlStartSize.X, target.Size.X, step)),
                Math.Max(1f, GUIDesignerGlobals.SnapDelta(_controlStartSize.Y, target.Size.Y, step)));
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
        /// Snap to projected vertices of sibling/parent controls (rotation-aware).
        /// Axis-aligned magenta guides pass through those corners.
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
            CollectGuideCandidates(target, _guideScratch);
            if (_guideScratch.Count == 0)
            {
                _hasSnapLockX = false;
                _hasSnapLockY = false;
                return;
            }

            if (isMove)
            {
                ApplyMoveAxisSnap(target, vertical: true);
                ApplyMoveAxisSnap(target, vertical: false);
            }
            else if (IsAxisAligned(target))
            {
                Vector2 abs = target.GetAbsolutePosition();
                Vector2 size = target.Size;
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

        private void ApplyMoveAxisSnap(UIControl target, bool vertical)
        {
            Vector2[] movingCorners = GetProjectedCorners(target);
            bool hasLock = vertical ? _hasSnapLockX : _hasSnapLockY;

            if (hasLock)
            {
                int lockedVertex = vertical ? _snapLockXMovingVertex : _snapLockYMovingVertex;
                float lockValue = vertical ? _snapLockXValue : _snapLockYValue;
                UIControl? partner = vertical ? _snapLockXPartner : _snapLockYPartner;
                lockedVertex = Math.Clamp(lockedVertex, 0, 3);
                float raw = vertical ? movingCorners[lockedVertex].X : movingCorners[lockedVertex].Y;
                if (Math.Abs(raw - lockValue) <= GuideReleasePx && partner != null)
                {
                    ApplyCanvasAxisDelta(target, vertical, lockValue - raw);
                    AddGuideLine(target, partner, lockValue, vertical);
                    return;
                }

                if (vertical) { _hasSnapLockX = false; _snapLockXPartner = null; }
                else { _hasSnapLockY = false; _snapLockYPartner = null; }
            }

            if (!TryFindBestVertexSnap(movingCorners, vertical, out int movingVertex, out float guideValue, out GuideCandidate partnerCand))
                return;

            float current = vertical ? movingCorners[movingVertex].X : movingCorners[movingVertex].Y;
            ApplyCanvasAxisDelta(target, vertical, guideValue - current);

            if (vertical)
            {
                _hasSnapLockX = true;
                _snapLockXValue = guideValue;
                _snapLockXMovingVertex = movingVertex;
                _snapLockXPartner = partnerCand.Control;
            }
            else
            {
                _hasSnapLockY = true;
                _snapLockYValue = guideValue;
                _snapLockYMovingVertex = movingVertex;
                _snapLockYPartner = partnerCand.Control;
            }

            AddGuideLine(target, partnerCand.Control, guideValue, vertical);
        }

        private bool TryFindBestVertexSnap(
            Vector2[] movingCorners,
            bool vertical,
            out int movingVertex,
            out float guideValue,
            out GuideCandidate partner)
        {
            movingVertex = 0;
            guideValue = 0f;
            partner = default;

            GetCornerBounds(movingCorners, out Vector2 moveMin, out Vector2 moveMax);
            float bestDist = float.MaxValue;
            float bestSpatial = float.MaxValue;
            bool found = false;

            for (int v = 0; v < movingCorners.Length; v++)
            {
                float edgeVal = vertical ? movingCorners[v].X : movingCorners[v].Y;
                for (int i = 0; i < _guideScratch.Count; i++)
                {
                    var cand = _guideScratch[i];
                    if (cand.IsVertical != vertical) continue;

                    float dist = Math.Abs(edgeVal - cand.Value);
                    if (dist > GuideSnapPx) continue;

                    Vector2[] pCorners = GetProjectedCorners(cand.Control);
                    GetCornerBounds(pCorners, out Vector2 pMin, out Vector2 pMax);
                    float spatial = PerpendicularBoundsDistance(moveMin, moveMax, pMin, pMax, vertical);
                    if (dist < bestDist - 0.01f
                        || (Math.Abs(dist - bestDist) <= 0.01f && spatial < bestSpatial))
                    {
                        bestDist = dist;
                        bestSpatial = spatial;
                        movingVertex = v;
                        guideValue = cand.Value;
                        partner = cand;
                        found = true;
                    }
                }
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
            float edgeVal = GetEdgeValue(abs, size, movingEdge);
            float bestDist = float.MaxValue;
            float bestSpatial = float.MaxValue;
            GuideCandidate best = default;
            bool found = false;

            GetCornerBounds(GetProjectedCorners(target), out Vector2 moveMin, out Vector2 moveMax);

            for (int i = 0; i < _guideScratch.Count; i++)
            {
                var cand = _guideScratch[i];
                if (cand.IsVertical != vertical) continue;

                float dist = Math.Abs(edgeVal - cand.Value);
                if (dist > GuideSnapPx) continue;

                Vector2[] pCorners = GetProjectedCorners(cand.Control);
                GetCornerBounds(pCorners, out Vector2 pMin, out Vector2 pMax);
                float spatial = PerpendicularBoundsDistance(moveMin, moveMax, pMin, pMax, vertical);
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
            AddGuideLine(target, best.Control, best.Value, vertical);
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

        private void AddGuideLine(UIControl moving, UIControl partner, float axis, bool vertical)
        {
            GetCornerBounds(GetProjectedCorners(moving), out Vector2 aMin, out Vector2 aMax);
            GetCornerBounds(GetProjectedCorners(partner), out Vector2 bMin, out Vector2 bMax);

            Vector2 from, to;
            if (vertical)
            {
                float y0 = Math.Min(aMin.Y, bMin.Y);
                float y1 = Math.Max(aMax.Y, bMax.Y);
                from = new Vector2(axis, y0);
                to = new Vector2(axis, y1);
            }
            else
            {
                float x0 = Math.Min(aMin.X, bMin.X);
                float x1 = Math.Max(aMax.X, bMax.X);
                from = new Vector2(x0, axis);
                to = new Vector2(x1, axis);
            }

            _activeGuideLines.Add(new ActiveGuideLine
            {
                IsVertical = vertical,
                Axis = axis,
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

        private static bool IsAxisAligned(UIControl control) =>
            control.Rotation == 0f && control.TDRotation == Vector3.Zero;

        private static Vector2 ProjectLocalToCanvas(UIControl control, Vector2 local)
        {
            Vector4 p = new Vector4(local.X, local.Y, 0f, 1f) * control.GetWorldMatrix();
            return p.W != 0f ? p.Xy / p.W : p.Xy;
        }

        private static Vector2[] GetProjectedCorners(UIControl control)
        {
            Vector2 s = control.Size;
            return new[]
            {
                ProjectLocalToCanvas(control, Vector2.Zero),
                ProjectLocalToCanvas(control, new Vector2(s.X, 0f)),
                ProjectLocalToCanvas(control, s),
                ProjectLocalToCanvas(control, new Vector2(0f, s.Y))
            };
        }

        private static void GetCornerBounds(Vector2[] corners, out Vector2 min, out Vector2 max)
        {
            min = max = corners[0];
            for (int i = 1; i < corners.Length; i++)
            {
                min = Vector2.ComponentMin(min, corners[i]);
                max = Vector2.ComponentMax(max, corners[i]);
            }
        }

        private static float PerpendicularBoundsDistance(
            Vector2 aMin, Vector2 aMax, Vector2 bMin, Vector2 bMax, bool verticalGuide)
        {
            if (verticalGuide)
            {
                if (aMax.Y < bMin.Y) return bMin.Y - aMax.Y;
                if (bMax.Y < aMin.Y) return aMin.Y - bMax.Y;
                return 0f;
            }

            if (aMax.X < bMin.X) return bMin.X - aMax.X;
            if (bMax.X < aMin.X) return aMin.X - bMax.X;
            return 0f;
        }

        private static void ApplyCanvasAxisDelta(UIControl target, bool vertical, float canvasDelta)
        {
            if (MathF.Abs(canvasDelta) < 0.0001f) return;
            Vector2 canvas = vertical ? new Vector2(canvasDelta, 0f) : new Vector2(0f, canvasDelta);
            target.Position += CanvasDeltaToParent(target, canvas);
        }

        private static Vector2 CanvasDeltaToParent(UIControl target, Vector2 canvasDelta)
        {
            Matrix4 m = target.Parent != null ? target.Parent.GetWorldMatrix() : Matrix4.Identity;
            Vector4 o = new Vector4(0f, 0f, 0f, 1f) * m;
            Vector4 x = new Vector4(1f, 0f, 0f, 1f) * m;
            Vector4 y = new Vector4(0f, 1f, 0f, 1f) * m;
            Vector2 origin = o.W != 0f ? o.Xy / o.W : o.Xy;
            Vector2 ax = (x.W != 0f ? x.Xy / x.W : x.Xy) - origin;
            Vector2 ay = (y.W != 0f ? y.Xy / y.W : y.Xy) - origin;
            float det = ax.X * ay.Y - ax.Y * ay.X;
            if (MathF.Abs(det) < 1e-6f)
                return canvasDelta;
            return new Vector2(
                (canvasDelta.X * ay.Y - canvasDelta.Y * ay.X) / det,
                (ax.X * canvasDelta.Y - ax.Y * canvasDelta.X) / det);
        }

        private void CollectGuideCandidates(UIControl moving, List<GuideCandidate> into)
        {
            UIControl? parent = moving.Parent;

            if (parent == null)
            {
                if (OwnerUI == null) return;
                for (int i = 0; i < OwnerUI.Roots.Count; i++)
                {
                    if (OwnerUI.Roots[i] is UIControl root)
                        TryAddControlGuides(root, moving, into);
                }
                return;
            }

            if (parent is not IDesignerBoard)
            {
                for (UIControl? ancestor = parent; ancestor != null && ancestor is not IDesignerBoard; ancestor = ancestor.Parent)
                    TryAddControlGuides(ancestor, moving, into);
            }

            for (int i = 0; i < parent.Children.Count; i++)
            {
                if (parent.Children[i] is UIControl sibling)
                    TryAddControlGuides(sibling, moving, into);
            }
        }

        private static void TryAddControlGuides(UIControl control, UIControl moving, List<GuideCandidate> into)
        {
            if (control == null || control == moving || !control.IsVisible) return;
            if (control is GUIDesignerGizmo || control.IsInternal) return;
            if (control is IDesignerBoard) return;
            if (IsDescendantOf(control, moving)) return;
            if (control.Size.X <= 0.5f || control.Size.Y <= 0.5f) return;

            Vector2[] corners = GetProjectedCorners(control);
            for (int i = 0; i < corners.Length; i++)
            {
                into.Add(new GuideCandidate
                {
                    Control = control,
                    Value = corners[i].X,
                    IsVertical = true,
                    Vertex = corners[i]
                });
                into.Add(new GuideCandidate
                {
                    Control = control,
                    Value = corners[i].Y,
                    IsVertical = false,
                    Vertex = corners[i]
                });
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
            TryReparentMovedControls(target);
        }

        /// <summary>
        /// On move release: reparent the primary (and multi-move peers) to the drop target under the
        /// cursor, or to the designer board / UI root when dropped on empty canvas space.
        /// </summary>
        protected void TryReparentMovedControls(UIControl primary)
        {
            if (OwnerUI == null || primary == null) return;

            var moving = new HashSet<UIControl> { primary };
            if (_multiMoveActive)
            {
                for (int i = 0; i < _multiMovePeers.Count; i++)
                {
                    UIControl? peer = _multiMovePeers[i].Control;
                    if (peer != null)
                        moving.Add(peer);
                }
            }

            Vector2 localPos = OwnerUI.LocalMousePosition;
            UIControl? hit = null;
            for (int i = OwnerUI.Roots.Count - 1; i >= 0; i--)
            {
                hit = UIControl.FindDeepestControlAt(OwnerUI.Roots[i], localPos, _ => true, exclude: null, excludeSet: moving);
                if (hit != null)
                    break;
            }

            UIControl? potentialParent = SanitizeDropParent(IGUIViewport.ResolveDropParent(hit), moving);
            Console.WriteLine($"[Gizmo] TryReparentMovedControls ({moving.Count}): drop={(potentialParent?.Name ?? "root/empty")}");

            // Primary first, then peers — preserves relative z among the moved set.
            ApplyReparentToDrop(primary, potentialParent);
            if (_multiMoveActive)
            {
                for (int i = 0; i < _multiMovePeers.Count; i++)
                {
                    UIControl? peer = _multiMovePeers[i].Control;
                    if (peer != null)
                        ApplyReparentToDrop(peer, potentialParent);
                }
            }
        }

        private static UIControl? SanitizeDropParent(UIControl? parent, HashSet<UIControl> moving)
        {
            while (parent != null)
            {
                if (moving.Contains(parent))
                {
                    parent = parent.Parent;
                    continue;
                }

                bool underMoving = false;
                for (UIControl? p = parent.Parent; p != null; p = p.Parent)
                {
                    if (moving.Contains(p))
                    {
                        underMoving = true;
                        break;
                    }
                }
                if (underMoving)
                {
                    parent = parent.Parent;
                    continue;
                }

                break;
            }

            return IGUIViewport.ResolveDropParent(parent);
        }

        private void ApplyReparentToDrop(UIControl target, UIControl? potentialParent)
        {
            if (OwnerUI == null) return;

            Vector2 targetAbsPos = target.GetAbsolutePosition();

            if (potentialParent != null)
            {
                bool isAlreadyChild = target.Parent == potentialParent;

                // Special case: ToolBar assignment to Window
                if (target is IToolBar toolBar && potentialParent is IWindow window)
                {
                    if (window.ToolBar != toolBar)
                    {
                        Console.WriteLine($"[Gizmo] Assigning {target.Name} to {window.Name}.ToolBar");

                        if (target.Parent != null) target.Parent.RemoveChild(target);
                        else OwnerUI.DetachControl(target);

                        window.ToolBar = toolBar;
                    }
                    return;
                }

                // Designer board = top of the GUI tree (empty canvas).
                if (potentialParent is IDesignerBoard)
                {
                    if (target.Parent == potentialParent)
                        return;

                    Console.WriteLine($"[Gizmo] Moving {target.Name} to DesignerBoard (top of tree)");
                    var oldParent = target.Parent;
                    DetachForReparent(target);
                    potentialParent.AddChild(target);
                    Virtual3D.Core.HistoryManager.PushExecuted(new Virtual3D.Core.ReparentCommand(OwnerUI, target, oldParent, potentialParent));
                    Vector2 basePos = potentialParent.GetChildBasePosition(target);
                    target.Position = targetAbsPos - basePos;
                    return;
                }

                if (potentialParent != target && !isAlreadyChild)
                {
                    // Don't parent under own descendant.
                    if (IsDescendantOf(potentialParent, target))
                        return;

                    Console.WriteLine($"[Gizmo] Reparenting {target.Name} to {potentialParent.Name}");

                    var oldParent = target.Parent;
                    DetachForReparent(target);

                    potentialParent.AddChild(target);
                    Virtual3D.Core.HistoryManager.PushExecuted(new Virtual3D.Core.ReparentCommand(OwnerUI, target, oldParent, potentialParent));

                    Vector2 basePos = potentialParent.GetChildBasePosition(target);
                    target.Position = targetAbsPos - basePos;
                    Console.WriteLine($"[Gizmo] Reparented {target.Name}. New LocalPos: {target.Position}. New Abs: {target.GetAbsolutePosition()} (should be {targetAbsPos})");
                }
            }
            else if (target.Parent != null)
            {
                // No hit under cursor: detach to UI root.
                Console.WriteLine($"[Gizmo] Moving {target.Name} to Root Level");
                Vector2 targetAbs = target.GetAbsolutePosition();

                var oldParent = target.Parent;
                DetachForReparent(target);

                OwnerUI.AddControl(target);
                Virtual3D.Core.HistoryManager.PushExecuted(new Virtual3D.Core.ReparentCommand(OwnerUI, target, oldParent, null));
                target.Position = targetAbs;
                Console.WriteLine($"[Gizmo] Moved {target.Name} to Root. New LocalPos: {target.Position}");
            }
        }

        private void DetachForReparent(UIControl target)
        {
            if (target is IToolBar tb && target.Parent is IWindow win && win.ToolBar == tb)
            {
                win.ToolBar = null;
            }
            else if (target.Parent != null)
            {
                target.Parent.RemoveChild(target);
            }
            else if (OwnerUI != null)
            {
                OwnerUI.DetachControl(target);
            }
        }
    }
}
