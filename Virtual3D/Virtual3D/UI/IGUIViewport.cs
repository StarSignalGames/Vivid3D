using Virtual3D.UI;
using Virtual3D.Draw;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System;
using System.Collections.Generic;
using Font = Virtual3D.Draw.Font;
using VirtualEditor;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    public class IGUIViewport : IWindow
    {
        private static readonly Vector4 DropTargetFill = new Vector4(0.25f, 0.65f, 1.0f, 0.18f);
        private static readonly Vector4 DropTargetOutline = new Vector4(0.35f, 0.75f, 1.0f, 0.95f);
        private static readonly Vector4 MarqueeFill = new Vector4(0.35f, 0.55f, 0.95f, 0.18f);
        private static readonly Vector4 MarqueeBorder = new Vector4(0.45f, 0.70f, 1.0f, 0.95f);
        private static readonly Vector4 MultiSelectOutline = new Vector4(1f, 0.55f, 0.15f, 0.85f);

        private GameUI _viewportUI;
        private Draw2D? _viewportRenderer;
        private IDesignerBoard _board;
        private GUIDesignerGizmo? _gizmo;
        private IVBoxGizmo? _vboxGizmo;
        private AncestorOutlineGizmo? _windowGizmo;
        private UIControl? _dropTargetHighlight;
        private Tex2D? _imageDragPreview;
        private string? _imageDragPreviewPath;
        private bool _paletteDragArmed;
        private bool _pendingGizmoRefresh;
        private bool _pendingGizmoForceRecreate;
        private object? _designerFontGraph;
        private bool _designerFontLoadFailed;

        private bool _marqueeArmed;
        private bool _marqueeActive;
        private Vector2 _marqueeStart;
        private Vector2 _marqueeEnd;

        public GameUI ViewportUI => _viewportUI;
        public Action<UIControl?>? OnControlSelected { get; set; }

        /// <summary>
        /// Designer board size — the GUI canvas space saved as <c>ReferenceResolution</c>
        /// and used as the source when scaling HUDs to the game output size.
        /// </summary>
        public Vector2 CanvasSize
        {
            get
            {
                SyncBoardSize();
                return _board.Size;
            }
        }

        public IGUIViewport()
        {
            Title = Loc.T("GUI Viewport");
            Size = new Vector2(800, 600);
            ShowTitleBar = true;
            BackgroundColor = new Vector4(0.05f, 0.05f, 0.05f, 1.0f);

            _board = new IDesignerBoard();
            _board.OnControlDropped = (type, pos) => {
                AddControlToViewport(type, pos);
            };
            
            _viewportUI = new GameUI
            {
                RenderDragVisual = false,
                IsEditorMode = true,
                UseGameChrome = true,
                HandleGlobalDragEnd = false,
                HandleInputInUpdate = false, // Use manual processing in ProcessInput
                HandleGlobalUndoRedo = false // Host editor GameUI already handles Ctrl+Z/Y
            };
            SceneGuiSettings.ApplyForDesigner(EditorGlobals.CurrentGraph);
            _designerFontGraph = EditorGlobals.CurrentGraph;
            _designerFontLoadFailed = GameUI.PlayFont == null;
            // Keep editor chrome on IBM Plex — ApplyForDesigner only sets PlayFont.
            EditorUiFonts.ApplyForCurrentLanguage();
            _viewportUI.AddControl(_board); // Add board to internal UI instead of window children
            _viewportUI.OnControlSelected = (control) => {
                // Clicking a member of an existing multi-selection must not collapse to one control.
                if (control != null
                    && GUIDesignerGlobals.SelectedControls.Count > 1
                    && GUIDesignerGlobals.IsSelected(control))
                {
                    GUIDesignerGlobals.SetSelection(GUIDesignerGlobals.SelectedControls, control);
                }
                else
                {
                    GUIDesignerGlobals.SetSelection(control);
                }
                _viewportUI.EditorSelectedControl = GUIDesignerGlobals.CurrentControl;
                if (control != null)
                {
                    Console.WriteLine($"[GUIDesigner] Selection changed to: {control.GetType().Name} ({control.Name})");
                }
                else
                {
                    Console.WriteLine("[GUIDesigner] Selection cleared.");
                }
                RequestGizmoRefresh(forceRecreate: false);
                OnControlSelected?.Invoke(GUIDesignerGlobals.CurrentControl);
            };

            GUIDesignerGlobals.ActiveViewport = this;
            Virtual3D.Core.HistoryManager.OnHistoryChanged += OnDesignerHistoryChanged;
            UpdateGizmo();
        }

        private void EnsureDesignerGameFont()
        {
            var graph = EditorGlobals.CurrentGraph;
            bool graphChanged = !ReferenceEquals(_designerFontGraph, graph);
            if (GameUI.PlayFont != null && !graphChanged)
                return;
            if (!graphChanged && _designerFontLoadFailed)
                return;

            SceneGuiSettings.ApplyForDesigner(graph);
            _designerFontGraph = graph;
            _designerFontLoadFailed = GameUI.PlayFont == null;
            // Keep editor chrome on IBM Plex — ApplyForDesigner only sets PlayFont.
            EditorUiFonts.ApplyForCurrentLanguage();
        }

        public void AddControlToViewport(Type controlType, Vector2? screenPosition = null, UIControl? preferredParent = null)
        {
            try
            {
                var control = Activator.CreateInstance(controlType) as UIControl;
                if (control != null)
                {
                    Vector2 globalPos = screenPosition ?? Virtual3D.Input.GameInput.MousePosition;
                    Vector2 viewportLocalPos = _viewportUI.LocalMousePosition;
                    if (screenPosition != null)
                    {
                        Vector2 viewportAbsOnScreen = GetAbsolutePosition() + new Vector2(0, ShowTitleBar ? TitleBarHeight : 0);
                        viewportLocalPos = globalPos - viewportAbsOnScreen;
                    }
                    
                    control.Name = $"{controlType.Name}_{_viewportUI.Roots.Count}";
                    control.Size = control.DefaultSize;

                    UIControl? parent = (preferredParent != null && preferredParent.OwnerUI == _viewportUI)
                        ? preferredParent
                        : FindDropParentAt(viewportLocalPos, control);
                    if (parent == null && IsMouseOverCanvas())
                        parent = _board;

                    Vector2 contentSize = Size;
                    if (ShowTitleBar) contentSize.Y -= TitleBarHeight;
                    bool outsideCanvas = viewportLocalPos.X < 0 || viewportLocalPos.Y < 0 ||
                                         viewportLocalPos.X > contentSize.X || viewportLocalPos.Y > contentSize.Y;
                    if (parent == null && outsideCanvas)
                    {
                        Console.WriteLine("[GUIDesigner] Drop outside content area or on title bar. Ignoring.");
                        return;
                    }

                    Console.WriteLine($"[GUIDesigner] Adding {controlType.Name} at ViewportLocal: {viewportLocalPos} parent={parent?.Name ?? "root"}");

                    if (parent != null)
                    {
                        if (control is IToolBar toolBar && parent is IWindow window)
                        {
                            Console.WriteLine($"[GUIDesigner] Special Case: Assigning {control.Name} to {window.Name}.ToolBar");
                            window.ToolBar = toolBar;
                        }
                        else if (parent is IVBox or IHBox)
                        {
                            AddChildAtLayoutIndex(parent, control, viewportLocalPos);
                            Console.WriteLine($"[GUIDesigner] Added {control.Name} as layout child of {parent.Name}");
                        }
                        else
                        {
                            parent.AddChild(control);
                            Vector2 basePos = parent.GetChildBasePosition(control);
                            
                            if (control is IVBox && parent is IWindow targetWindow)
                            {
                                control.Position = Vector2.Zero;
                                float offset = targetWindow.GetContentOffset();
                                control.Size = new Vector2(
                                    Math.Max(1f, targetWindow.Size.X - 2),
                                    Math.Max(1f, targetWindow.Size.Y - offset - targetWindow.FooterHeight));
                                Console.WriteLine($"[GUIDesigner] Added {control.Name} as auto-filling child of {parent.Name} at {control.Position}, Size: {control.Size}");
                            }
                            else if (parent.HitTestAt(viewportLocalPos, out Vector2 localInParent))
                            {
                                control.Position = localInParent;
                                Console.WriteLine($"[GUIDesigner] Added {control.Name} as child of {parent.Name} at {control.Position}");
                            }
                            else
                            {
                                control.Position = viewportLocalPos - basePos;
                                Console.WriteLine($"[GUIDesigner] Added {control.Name} as child of {parent.Name} at {control.Position}");
                            }
                        }
                    }
                    else
                    {
                        control.Position = viewportLocalPos;
                        _viewportUI.AddControl(control);
                        Console.WriteLine($"[GUIDesigner] Added {control.Name} as root at {control.Position}");
                    }

                    Virtual3D.Core.HistoryManager.Push(new Virtual3D.Core.CreateObjectCommand(_viewportUI, control));

                    _viewportUI.OnControlSelected?.Invoke(control);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GUIDesigner] Error adding control: {ex.Message}");
            }
        }

        public void SetSelectedControl(UIControl? control)
        {
            GUIDesignerGlobals.SetSelection(control);
            _viewportUI.EditorSelectedControl = control;
            _viewportUI.OnControlSelected?.Invoke(control!);
        }

        public void SetSelectedControls(IReadOnlyList<UIControl> controls, UIControl? primary = null)
        {
            GUIDesignerGlobals.SetSelection(controls, primary);
            _viewportUI.EditorSelectedControl = GUIDesignerGlobals.CurrentControl;
            OnControlSelected?.Invoke(GUIDesignerGlobals.CurrentControl);
            RequestGizmoRefresh(forceRecreate: true);
        }

        public override void OnDrop(object data)
        {
            // base.OnDrop is not called as we handle interception in ProcessInput specifically for Type drops
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);

            // Flush gizmo rebuilds after ProcessInput so we never Dispose the active gizmo
            // while GUIDesignerGizmo.ProcessInput is still on the stack (history / reparent).
            FlushPendingGizmoRefresh();
            EnsureDesignerGameFont();

            if (!GameUI.FocusedControlIsTextInput())
            {
                if (Virtual3D.Input.GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Delete))
                {
                    TryDeleteSelection();
                }

                bool shiftHeld = Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftShift)
                              || Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightShift);
                if (shiftHeld && Virtual3D.Input.GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.D))
                    DuplicateSelectedControl();
            }
            
            SyncViewportMouseSpace();
            UpdateDropTargetHighlight();
            TryCompletePaletteDrop();
            _viewportUI.Update(args); // Update internal roots (animations, layout, but NOT input)
        }

        public override bool ProcessInput(bool inputConsumed = false)
        {
            if (!IsVisible || !IsEnabled) return false;
            UpdateLocalMouseHit();

            SyncViewportMouseSpace();
            UpdateGizmo();
            UpdateDropTargetHighlight();
            
            bool hasInternalLock = GameUI.MouseLockedControl != null && GameUI.MouseLockedControl.OwnerUI == _viewportUI;
            bool isMeLockedExternally = GameUI.MouseLockedControl == this;
            bool mouseInBounds = LocalMouseHit.X >= 0 && LocalMouseHit.X <= Size.X &&
                                  LocalMouseHit.Y >= 0 && LocalMouseHit.Y <= Size.Y;
            
            bool paletteDrag = (GameUI.DragData is Type dragType && dragType.IsSubclassOf(typeof(UIControl)))
                || (GameUI.DragData is DragContent dragContent && !dragContent.IsFolder && IsImageExtension(dragContent.Extension));
            if (!mouseInBounds && !hasInternalLock && !isMeLockedExternally && !paletteDrag) return false;

            if (Virtual3D.Input.GameInput.IsButtonPressed((int)MouseButton.Left))
            {
                Vector2 abs = GetAbsolutePosition();
                Console.WriteLine($"[IGUIViewport] Processing Input. Over:{IsMouseOver()}, AbsPos:{abs}, LocalMouse:{_viewportUI.LocalMousePosition}");
            }

            SyncBoardSize();

            if (TryCompletePaletteDrop())
                return true;

            if (UpdateCtrlMarquee())
                return true;

            // Shift+LMB on a filled window: select the host window and start moving it
            // immediately (children would otherwise steal the click).
            if (TryBeginShiftWindowMove())
                return true;

            if (TryBeginMultiSelectDrag())
                return true;

            if (TryBeginCtrlMarquee())
                return true;

            bool innerConsumed;
            if (paletteDrag)
            {
                // Keep routing input so hover/press clears, but mark it consumed so
                // existing IButtons do not light up under the drop preview.
                _viewportUI.ProcessInput(true);
                innerConsumed = mouseInBounds;
            }
            else
            {
                innerConsumed = _viewportUI.ProcessInput(false);
            }
            bool consumed = base.ProcessInput(inputConsumed || innerConsumed);

            bool final = consumed || innerConsumed;
            if (final && !IsMouseOver() && !hasInternalLock && !isMeLockedExternally)
            {
                Console.WriteLine($"[IGUIViewport] WARNING: Consumed input while NOT mouse-over and NO lock! inner:{innerConsumed} base:{consumed}");
            }
            return final;
        }

        private bool TryBeginShiftWindowMove()
        {
            bool shiftHeld = Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftShift)
                          || Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightShift);
            if (!shiftHeld)
                return false;
            if (!Virtual3D.Input.GameInput.IsButtonPressed((int)MouseButton.Left))
                return false;
            if (GameUI.DragData != null)
                return false;
            if (GameUI.MouseLockedControl != null && GameUI.MouseLockedControl.OwnerUI == _viewportUI)
                return false;

            Vector2 local = _viewportUI.LocalMousePosition;
            UIControl? hit = null;
            for (int i = _viewportUI.Roots.Count - 1; i >= 0; i--)
            {
                hit = UIControl.FindDeepestControlAt(_viewportUI.Roots[i], local, _ => true);
                if (hit != null)
                    break;
            }
            if (hit == null)
                return false;

            IWindow? window = FindHostWindow(hit);
            if (window == null)
                return false;

            SetSelectedControl(window);
            UpdateGizmo(forceRecreate: true);
            if (_gizmo == null)
                return true;

            _gizmo.BeginForcedShiftMove(window, local);
            Console.WriteLine($"[GUIDesigner] Shift+LMB grab window {window.Name}");
            return true;
        }

        /// <summary>
        /// With 2+ selected controls, LMB on any of them (or their descendants) starts a group move
        /// instead of collapsing the selection to the clicked control.
        /// </summary>
        private bool TryBeginMultiSelectDrag()
        {
            if (GUIDesignerGlobals.SelectedControls.Count < 2)
                return false;
            if (!Virtual3D.Input.GameInput.IsButtonPressed((int)MouseButton.Left))
                return false;
            if (GameUI.DragData != null)
                return false;
            if (GameUI.MouseLockedControl != null)
                return false;

            bool ctrlHeld = Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftControl)
                         || Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightControl);
            if (ctrlHeld)
                return false;

            bool shiftHeld = Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftShift)
                          || Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightShift);
            if (shiftHeld)
                return false;

            Vector2 local = _viewportUI.LocalMousePosition;

            UIControl? hit = null;
            for (int i = _viewportUI.Roots.Count - 1; i >= 0; i--)
            {
                hit = UIControl.FindDeepestControlAt(_viewportUI.Roots[i], local, c => c.IsVisible && !c.IsInternal);
                if (hit != null)
                    break;
            }
            if (hit == null || hit is IDesignerBoard)
                return false;

            UIControl? dragRoot = null;
            for (UIControl? p = hit; p != null; p = p.Parent)
            {
                if (GUIDesignerGlobals.IsSelected(p))
                {
                    dragRoot = p;
                    break;
                }
            }
            if (dragRoot == null)
                return false;

            // Snapshot before any selection mutation / gizmo swap.
            var peers = new List<UIControl>(GUIDesignerGlobals.SelectedControls);

            // Promote clicked selection member to primary so the gizmo follows it.
            if (!ReferenceEquals(GUIDesignerGlobals.CurrentControl, dragRoot))
            {
                SetSelectedControls(peers, dragRoot);
                UpdateGizmo(forceRecreate: true);
            }
            else
            {
                UpdateGizmo(forceRecreate: false);
            }

            if (_gizmo == null)
                return true;

            // Leave resize/rotate handles to the gizmo.
            if (_gizmo.IsOverNonMoveHandle(dragRoot, local))
                return false;

            _gizmo.BeginMultiSelectionMove(dragRoot, local);
            Console.WriteLine($"[GUIDesigner] Multi-select drag from {dragRoot.Name} ({peers.Count} selected)");
            return true;
        }

        private bool TryBeginCtrlMarquee()
        {
            bool ctrlHeld = Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftControl)
                         || Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightControl);
            if (!ctrlHeld)
                return false;
            if (!Virtual3D.Input.GameInput.IsButtonPressed((int)MouseButton.Left))
                return false;
            if (GameUI.DragData != null)
                return false;
            if (GameUI.MouseLockedControl != null)
                return false;

            // Don't steal Ctrl+LMB from gizmo rotation / resize handles.
            Vector2 local = _viewportUI.LocalMousePosition;
            for (int i = _viewportUI.EditorRoots.Count - 1; i >= 0; i--)
            {
                UIControl root = _viewportUI.EditorRoots[i];
                if (root.IsVisible && root.HitTestGeometryAt(local, out _))
                    return false;
            }

            _marqueeArmed = true;
            _marqueeActive = false;
            _marqueeStart = local;
            _marqueeEnd = local;
            GameUI.MouseLockedControl = this;
            Console.WriteLine("[GUIDesigner] Ctrl marquee armed");
            return true;
        }

        /// <summary>Drive an in-progress Ctrl marquee. Returns true while the gesture owns input.</summary>
        private bool UpdateCtrlMarquee()
        {
            if (!_marqueeArmed && !_marqueeActive)
                return false;

            Vector2 local = _viewportUI.LocalMousePosition;
            bool lmbDown = Virtual3D.Input.GameInput.IsButtonDown((int)MouseButton.Left);

            if (!lmbDown)
            {
                if (_marqueeActive)
                    ApplyMarqueeSelection();
                EndCtrlMarquee();
                return true;
            }

            _marqueeEnd = local;
            if (!_marqueeActive && Vector2.Distance(_marqueeStart, _marqueeEnd) > 5f)
                _marqueeActive = true;

            if (GameUI.MouseLockedControl != this)
                GameUI.MouseLockedControl = this;
            return true;
        }

        private void EndCtrlMarquee()
        {
            _marqueeArmed = false;
            _marqueeActive = false;
            _marqueeStart = Vector2.Zero;
            _marqueeEnd = Vector2.Zero;
            if (GameUI.MouseLockedControl == this)
                GameUI.MouseLockedControl = null;
        }

        private void ApplyMarqueeSelection()
        {
            Vector2 min = new(
                MathF.Min(_marqueeStart.X, _marqueeEnd.X),
                MathF.Min(_marqueeStart.Y, _marqueeEnd.Y));
            Vector2 max = new(
                MathF.Max(_marqueeStart.X, _marqueeEnd.X),
                MathF.Max(_marqueeStart.Y, _marqueeEnd.Y));

            var hits = new List<UIControl>();
            foreach (var root in _viewportUI.Roots)
                CollectFullyContainedEditable(root, min, max, hits);

            // Prefer a deep leaf as primary so the gizmo targets content, not a host window.
            hits.Sort((a, b) => GetHierarchyDepth(b).CompareTo(GetHierarchyDepth(a)));
            UIControl? primary = hits.Count > 0 ? hits[0] : null;
            SetSelectedControls(hits, primary);
            Console.WriteLine($"[GUIDesigner] Ctrl marquee selected {hits.Count} control(s)");
        }

        private static int GetHierarchyDepth(UIControl control)
        {
            int depth = 0;
            for (UIControl? p = control.Parent; p != null; p = p.Parent)
                depth++;
            return depth;
        }

        private static void CollectFullyContainedEditable(
            UIControl control, Vector2 marqueeMin, Vector2 marqueeMax, List<UIControl> results)
        {
            if (!control.IsVisible)
                return;

            if (control is not IDesignerBoard
                && !control.IsInternal
                && control is not GUIDesignerGizmo
                && control.CanBeEdited
                && IsControlFullyInsideMarquee(control, marqueeMin, marqueeMax))
            {
                results.Add(control);
            }

            var children = control.Children;
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] is UIControl child)
                    CollectFullyContainedEditable(child, marqueeMin, marqueeMax, results);
            }
        }

        /// <summary>
        /// True when every corner of the control's local Size rect (through its world matrix)
        /// lies inside the axis-aligned marquee in viewport-UI space.
        /// </summary>
        private static bool IsControlFullyInsideMarquee(UIControl control, Vector2 marqueeMin, Vector2 marqueeMax)
        {
            if (control.Size.X <= 0.5f || control.Size.Y <= 0.5f)
                return false;

            Matrix4 m = control.GetWorldMatrix();
            Vector2 c0 = new(0f, 0f);
            Vector2 c1 = new(control.Size.X, 0f);
            Vector2 c2 = new(control.Size.X, control.Size.Y);
            Vector2 c3 = new(0f, control.Size.Y);

            if (!IsWorldCornerInsideMarquee(c0, m, marqueeMin, marqueeMax)
                || !IsWorldCornerInsideMarquee(c1, m, marqueeMin, marqueeMax)
                || !IsWorldCornerInsideMarquee(c2, m, marqueeMin, marqueeMax)
                || !IsWorldCornerInsideMarquee(c3, m, marqueeMin, marqueeMax))
                return false;

            return true;
        }

        private static bool IsWorldCornerInsideMarquee(
            Vector2 localCorner, Matrix4 worldMatrix, Vector2 marqueeMin, Vector2 marqueeMax)
        {
            Vector4 transformed = new Vector4(localCorner.X, localCorner.Y, 0f, 1f) * worldMatrix;
            float w = MathF.Abs(transformed.W) > 1e-5f ? transformed.W : 1f;
            float x = transformed.X / w;
            float y = transformed.Y / w;
            return x >= marqueeMin.X && y >= marqueeMin.Y && x <= marqueeMax.X && y <= marqueeMax.Y;
        }

        private void DuplicateSelectedControl()
        {
            var selected = GUIDesignerGlobals.CurrentControl;
            if (selected == null || selected.OwnerUI != _viewportUI || selected is IDesignerBoard)
                return;

            var clone = UISerializer.CloneControl(selected);
            if (clone == null)
            {
                Console.WriteLine($"[GUIDesigner] Failed to duplicate {selected.Name}");
                return;
            }

            clone.Name = $"{selected.GetType().Name}_{Guid.NewGuid().ToString("N")[..6]}";
            clone.Position = selected.Position + new Vector2(5f, 5f);

            if (selected.Parent is UIControl parent)
            {
                parent.AddChild(clone);
            }
            else
            {
                _viewportUI.AddControl(clone);
            }

            Virtual3D.Core.HistoryManager.Push(new Virtual3D.Core.CreateObjectCommand(_viewportUI, clone));
            _viewportUI.OnControlSelected?.Invoke(clone);
            Console.WriteLine($"[GUIDesigner] Duplicated {selected.Name} -> {clone.Name}");
        }

        private UIControl? FindDropParentAt(Vector2 viewportLocalPos, UIControl? exclude = null)
        {
            UIControl? hit = null;
            for (int i = _viewportUI.Roots.Count - 1; i >= 0; i--)
            {
                hit = UIControl.FindDeepestControlAt(
                    _viewportUI.Roots[i],
                    viewportLocalPos,
                    c => true,
                    exclude);
                if (hit != null)
                    break;
            }

            return ResolveDropParent(hit);
        }

        /// <summary>
        /// Designer parenting: layout boxes keep collecting children even after the first
        /// child fills the box (AutoSize). Cosmetic backdrops and internal chrome are skipped.
        /// Containers that <see cref="UIControl.AcceptsChildren"/> (window, image, box) win
        /// over leaf controls like TextButton.
        /// </summary>
        public static UIControl? ResolveDropParent(UIControl? hit)
        {
            if (hit == null) return null;

            UIControl? layoutBox = null;
            UIControl? container = null;
            UIControl? leaf = null;

            for (UIControl? p = hit; p != null; p = p.Parent)
            {
                if (p.IsInternal || p.IsCosmeticBackdrop)
                    continue;

                leaf ??= p;
                if (p is IVBox or IHBox)
                {
                    layoutBox = p;
                    break;
                }
                if (container == null && p.AcceptsChildren)
                    container = p;
            }

            return layoutBox ?? container ?? leaf;
        }

        private static int CountVisibleUiChildren(UIControl parent)
        {
            int n = 0;
            foreach (var child in parent.Children)
            {
                if (child is UIControl ui && ui.IsVisible)
                    n++;
            }
            return n;
        }

        private static int ResolveLayoutInsertIndex(UIControl parent, Vector2 localInParent)
        {
            int n = CountVisibleUiChildren(parent);
            if (n <= 0) return 0;

            if (parent is IVBox vbox)
            {
                float inner = Math.Max(1f, vbox.Size.Y - vbox.Padding.Y - vbox.Padding.W);
                float t = (localInParent.Y - vbox.Padding.Y) / inner;
                return Math.Clamp((int)MathF.Floor(t * (n + 1)), 0, n);
            }

            if (parent is IHBox hbox)
            {
                float inner = Math.Max(1f, hbox.Size.X - hbox.Padding.X - hbox.Padding.Z);
                float t = (localInParent.X - hbox.Padding.X) / inner;
                return Math.Clamp((int)MathF.Floor(t * (n + 1)), 0, n);
            }

            return n;
        }

        private static void AddChildAtLayoutIndex(UIControl parent, UIControl child, Vector2 viewportLocal)
        {
            int index = CountVisibleUiChildren(parent);
            if (parent.HitTestAt(viewportLocal, out Vector2 localInParent))
                index = ResolveLayoutInsertIndex(parent, localInParent);

            parent.AddChild(child);
            var list = ((Virtual3D.World.GameObject)parent).Children;
            int last = list.Count - 1;
            if (index >= 0 && index < last)
            {
                list.RemoveAt(last);
                list.Insert(index, child);
            }

            if (parent is IVBox vbox) vbox.RecalculateLayout();
            else if (parent is IHBox hbox) hbox.RecalculateLayout();
        }

        private bool TryGetLayoutDropSlot(UIControl parent, Vector2 viewportLocal, Vector2 defaultSize, out Vector2 slotPos, out Vector2 slotSize)
        {
            slotPos = Vector2.Zero;
            slotSize = parent.Size;
            if (parent is not IVBox and not IHBox)
                return false;

            if (!parent.HitTestAt(viewportLocal, out Vector2 localInParent))
                localInParent = parent.Size * 0.5f;

            int n = CountVisibleUiChildren(parent);
            int index = ResolveLayoutInsertIndex(parent, localInParent);

            if (parent is IVBox vbox)
            {
                float padL = vbox.Padding.X;
                float padT = vbox.Padding.Y;
                float padR = vbox.Padding.Z;
                float padB = vbox.Padding.W;
                float interval = vbox.Interval;
                float innerW = Math.Max(1f, vbox.Size.X - padL - padR);

                if (vbox.AutoSizeChildren)
                {
                    float availableH = Math.Max(0f, vbox.Size.Y - padT - padB - n * interval);
                    float h = Math.Max(1f, availableH / (n + 1));
                    float w = vbox.StretchWidth ? innerW : Math.Max(1f, defaultSize.X);
                    slotPos = new Vector2(padL, padT + index * (h + interval));
                    slotSize = new Vector2(w, h);
                }
                else
                {
                    float y = padT;
                    int i = 0;
                    foreach (var child in vbox.Children)
                    {
                        if (child is not UIControl ui || !ui.IsVisible) continue;
                        if (i == index) break;
                        y += ui.Size.Y + interval;
                        i++;
                    }
                    slotPos = new Vector2(padL, y);
                    slotSize = new Vector2(vbox.StretchWidth ? innerW : Math.Max(1f, defaultSize.X), Math.Max(1f, defaultSize.Y));
                }
                return true;
            }

            var hbox = (IHBox)parent;
            float hPadL = hbox.Padding.X;
            float hPadT = hbox.Padding.Y;
            float hPadR = hbox.Padding.Z;
            float hPadB = hbox.Padding.W;
            float hInterval = hbox.Interval;
            float innerH = Math.Max(1f, hbox.Size.Y - hPadT - hPadB);

            if (hbox.AutoSizeChildren)
            {
                float availableW = Math.Max(0f, hbox.Size.X - hPadL - hPadR - n * hInterval);
                float w = Math.Max(1f, availableW / (n + 1));
                slotPos = new Vector2(hPadL + index * (w + hInterval), hPadT);
                slotSize = new Vector2(w, innerH);
            }
            else
            {
                float x = hPadL;
                int i = 0;
                foreach (var child in hbox.Children)
                {
                    if (child is not UIControl ui || !ui.IsVisible) continue;
                    if (i == index) break;
                    x += ui.Size.X + hInterval;
                    i++;
                }
                slotPos = new Vector2(x, hPadT);
                slotSize = new Vector2(Math.Max(1f, defaultSize.X), innerH);
            }
            return true;
        }

        private void UpdateDropTargetHighlight()
        {
            SyncImageDragPreviewCache();

            bool isControlType = GameUI.DragData is Type controlType && controlType.IsSubclassOf(typeof(UIControl));
            bool isImageAsset = GameUI.DragData is DragContent content
                && !content.IsFolder
                && IsImageExtension(content.Extension);
            if (!isControlType && !isImageAsset)
            {
                _dropTargetHighlight = null;
                return;
            }

            if (!IsMouseOverCanvas())
            {
                _dropTargetHighlight = null;
                return;
            }

            Vector2 local = _viewportUI.LocalMousePosition;
            _dropTargetHighlight = FindDropParentAt(local);
        }

        private static bool IsPaletteDragData()
        {
            if (GameUI.DragData is Type controlType && controlType.IsSubclassOf(typeof(UIControl)))
                return true;
            return GameUI.DragData is DragContent content
                && !content.IsFolder
                && IsImageExtension(content.Extension);
        }

        private bool IsMouseOverCanvas()
        {
            Vector2 local = _viewportUI.LocalMousePosition;
            Vector2 contentSize = Size;
            if (ShowTitleBar) contentSize.Y -= TitleBarHeight;
            const float slop = 6f;
            return local.X >= -slop && local.Y >= -slop
                && local.X <= contentSize.X + slop && local.Y <= contentSize.Y + slop;
        }

        private bool TryCompletePaletteDrop()
        {
            if (!IsPaletteDragData())
            {
                _paletteDragArmed = false;
                return false;
            }

            if (Virtual3D.Input.GameInput.IsButtonDown((int)MouseButton.Left))
            {
                _paletteDragArmed = true;
                return false;
            }

            if (!_paletteDragArmed)
                return false;

            _paletteDragArmed = false;
            if (!IsMouseOverCanvas() || GameUI.DragData == null)
                return false;

            if (GameUI.DragData is Type controlType && controlType.IsSubclassOf(typeof(UIControl)))
            {
                Console.WriteLine($"[IGUIViewport] Completing Type drop for {controlType.Name}.");
                AddControlToViewport(controlType, preferredParent: _dropTargetHighlight);
                GameUI.EndDrag();
                _dropTargetHighlight = null;
                return true;
            }

            if (GameUI.DragData is DragContent content && !content.IsFolder && IsImageExtension(content.Extension))
            {
                Console.WriteLine($"[IGUIViewport] Completing Image drop: {content.FilePath}");

                var image = new IImage
                {
                    TexturePath = content.FilePath,
                    IsVisible = true,
                    IsEnabled = true,
                    Size = new Vector2(128, 128)
                };

                Vector2 localPos = _viewportUI.LocalMousePosition;
                UIControl? target = _dropTargetHighlight ?? FindDropParentAt(localPos, image);

                if (target != null)
                {
                    if (target is IVBox or IHBox)
                    {
                        AddChildAtLayoutIndex(target, image, localPos);
                    }
                    else if (target.HitTestAt(localPos, out Vector2 localInParent))
                    {
                        target.AddChild(image);
                        image.Position = localInParent;
                    }
                    else
                    {
                        target.AddChild(image);
                        image.Position = localPos - target.GetChildBasePosition(image);
                    }
                }
                else
                {
                    _viewportUI.AddControl(image);
                    image.Position = localPos;
                }

                Virtual3D.Core.HistoryManager.Push(new Virtual3D.Core.CreateObjectCommand(_viewportUI, image));
                _viewportUI.OnControlSelected?.Invoke(image);
                GameUI.EndDrag();
                _dropTargetHighlight = null;
                return true;
            }

            return false;
        }

        private void SyncImageDragPreviewCache()
        {
            if (GameUI.DragData is not DragContent content || content.IsFolder || !IsImageExtension(content.Extension))
            {
                _imageDragPreview = null;
                _imageDragPreviewPath = null;
                return;
            }

            if (_imageDragPreviewPath == content.FilePath && _imageDragPreview != null)
                return;

            _imageDragPreviewPath = content.FilePath;
            _imageDragPreview = null;
            try
            {
                // Prefer project-relative path; fall back to absolute if needed.
                string path = content.FilePath;
                _imageDragPreview = Virtual3D.Core.ResourceManager.LoadTexture(path, forGuiPreview: true);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[IGUIViewport] Image drag preview load failed: {ex.Message}");
                _imageDragPreview = null;
            }
        }

        private static bool IsImageExtension(string? ext)
        {
            if (string.IsNullOrEmpty(ext)) return false;
            string e = ext.StartsWith('.') ? ext.ToLowerInvariant() : "." + ext.ToLowerInvariant();
            return e is ".png" or ".jpg" or ".jpeg" or ".tga" or ".bmp" or ".webp";
        }

        private Vector2 GetViewportContentOrigin() =>
            GetAbsolutePosition() + new Vector2(0, ShowTitleBar ? TitleBarHeight : 0);

        private void SyncViewportMouseSpace()
        {
            Vector2 origin = GetViewportContentOrigin();
            _viewportUI.ScreenOffset = origin;
            _viewportUI.LocalMousePosition = Virtual3D.Input.GameInput.MousePosition - origin;
        }

        private void SyncBoardSize()
        {
            float offset = ShowTitleBar ? TitleBarHeight : 0;
            _board.Size = new Vector2(Math.Max(1f, Size.X - 2), Math.Max(1f, Size.Y - offset - 2));
            _board.Position = Vector2.Zero;
        }

        public bool TryDeleteSelection()
        {
            var snapshot = new List<UIControl>(GUIDesignerGlobals.SelectedControls);
            if (snapshot.Count == 0 && GUIDesignerGlobals.CurrentControl != null)
                snapshot.Add(GUIDesignerGlobals.CurrentControl);

            // Delete deepest first so parents aren't removed before children in the same batch.
            snapshot.Sort((a, b) => GetHierarchyDepth(b).CompareTo(GetHierarchyDepth(a)));

            bool any = false;
            UIControl? nextPrimary = null;
            foreach (var c in snapshot)
            {
                if (c == null || c is IDesignerBoard || c.IsInternal)
                    continue;
                if (c.OwnerUI != _viewportUI)
                    continue;
                if (!IsInViewportTree(c))
                    continue;

                UIControl? parent = c.Parent;
                Virtual3D.Core.HistoryManager.Push(new Virtual3D.Core.DeleteObjectCommand(_viewportUI, c));
                any = true;

                if (nextPrimary == null)
                {
                    nextPrimary = parent;
                    while (nextPrimary != null && (nextPrimary.IsInternal || nextPrimary is IDesignerBoard || snapshot.Contains(nextPrimary)))
                        nextPrimary = nextPrimary.Parent;
                }
            }

            if (!any)
                return false;

            GUIDesignerGlobals.SetSelection(nextPrimary);
            _viewportUI.EditorSelectedControl = nextPrimary;
            OnControlSelected?.Invoke(nextPrimary);
            RequestGizmoRefresh(forceRecreate: true);
            return true;
        }

        public bool TryDeleteControl(UIControl? control)
        {
            if (control == null || control is IDesignerBoard || control.IsInternal)
                return false;
            if (control.OwnerUI != _viewportUI)
                return false;

            Virtual3D.Core.HistoryManager.Push(new Virtual3D.Core.DeleteObjectCommand(_viewportUI, control));

            UIControl? parent = control.Parent;
            UIControl? next = GUIDesignerGlobals.CurrentControl;
            if (next == control || (next != null && IsDescendantOf(next, control)) || GUIDesignerGlobals.IsSelected(control))
            {
                next = parent;
                while (next != null && (next.IsInternal || next is IDesignerBoard))
                    next = next.Parent;
            }

            GUIDesignerGlobals.SetSelection(next);
            _viewportUI.EditorSelectedControl = next;
            OnControlSelected?.Invoke(next);
            RequestGizmoRefresh(forceRecreate: true);
            return true;
        }

        public static IVBox? FindOwningVBox(UIControl? control)
        {
            if (control is IVBox box) return box;
            for (UIControl? p = control?.Parent; p != null; p = p.Parent)
            {
                if (p is IVBox vbox) return vbox;
            }
            return null;
        }

        public static IWindow? FindHostWindow(UIControl? control)
        {
            for (UIControl? p = control; p != null; p = p.Parent)
            {
                if (p.IsInternal || p.IsCosmeticBackdrop)
                    continue;
                if (p is IWindow window)
                    return window;
            }
            return null;
        }

        private static bool IsDescendantOf(UIControl node, UIControl ancestor)
        {
            for (UIControl? p = node.Parent; p != null; p = p.Parent)
            {
                if (p == ancestor) return true;
            }
            return false;
        }

        private void OnDesignerHistoryChanged()
        {
            var selected = GUIDesignerGlobals.CurrentControl;
            if (selected != null && selected is not IDesignerBoard)
            {
                if (IsInViewportTree(selected))
                {
                    // OwnerUI can be briefly wrong after reparent; repair instead of clearing.
                    if (selected.OwnerUI != _viewportUI)
                        selected.OwnerUI = _viewportUI;
                }
                else if (selected.OwnerUI != _viewportUI)
                {
                    // Truly orphaned — clear selection without tearing down the gizmo mid-input.
                    GUIDesignerGlobals.ClearSelection();
                    OnControlSelected?.Invoke(null);
                }
            }

            RequestGizmoRefresh(forceRecreate: true);
        }

        private bool IsInViewportTree(UIControl control)
        {
            for (UIControl? p = control; p != null; p = p.Parent)
            {
                if (_viewportUI.Roots.Contains(p))
                    return true;
            }
            return _viewportUI.Roots.Contains(control);
        }

        private void RequestGizmoRefresh(bool forceRecreate)
        {
            if (IsGizmoInputLocked())
            {
                _pendingGizmoRefresh = true;
                _pendingGizmoForceRecreate |= forceRecreate;
                return;
            }

            UpdateGizmo(forceRecreate);
        }

        private void FlushPendingGizmoRefresh()
        {
            if (!_pendingGizmoRefresh) return;
            if (IsGizmoInputLocked()) return;

            bool force = _pendingGizmoForceRecreate;
            _pendingGizmoRefresh = false;
            _pendingGizmoForceRecreate = false;
            UpdateGizmo(force);
        }

        private bool IsGizmoInputLocked()
        {
            var locked = GameUI.MouseLockedControl;
            return locked != null
                && (ReferenceEquals(locked, _gizmo)
                    || ReferenceEquals(locked, _vboxGizmo)
                    || ReferenceEquals(locked, _windowGizmo)
                    || locked is GUIDesignerGizmo);
        }

        private void UpdateGizmo(bool forceRecreate = false)
        {
            var selected = GUIDesignerGlobals.CurrentControl;
            
            Type gizmoType = typeof(GUIDesignerGizmo);
            if (selected is IToolBar) gizmoType = typeof(IToolBarGizmo);
            else if (selected is IImage) gizmoType = typeof(IImageGizmo);
            else if (selected is IBlurBG) gizmoType = typeof(IBlurBGGizmo);
            else if (selected is IVBox) gizmoType = typeof(IVBoxGizmo);

            bool gizmoDead = _gizmo != null && _gizmo.OwnerUI != _viewportUI;
            if (_gizmo == null || _gizmo.GetType() != gizmoType || forceRecreate || gizmoDead)
            {
                DetachEditorGizmo(_gizmo);
                _gizmo = Activator.CreateInstance(gizmoType) as GUIDesignerGizmo;
                if (_gizmo != null) _viewportUI.AddEditorControl(_gizmo);
                
                Console.WriteLine($"[IGUIViewport] Swapped Gizmo to {gizmoType.Name}");
            }

            IVBox? owningBox = FindOwningVBox(selected);
            bool needVboxOverlay = owningBox != null && selected != owningBox;
            if (!needVboxOverlay)
            {
                DetachEditorGizmo(_vboxGizmo);
                _vboxGizmo = null;
            }
            else if (_vboxGizmo == null || _vboxGizmo.OwnerUI != _viewportUI || forceRecreate)
            {
                DetachEditorGizmo(_vboxGizmo);
                _vboxGizmo = new IVBoxGizmo { BoundTarget = owningBox };
                _viewportUI.AddEditorControl(_vboxGizmo);
            }
            else
            {
                _vboxGizmo.BoundTarget = owningBox;
            }

            IWindow? hostWindow = owningBox != null ? FindHostWindow(owningBox) : null;
            bool needWindowOverlay = hostWindow != null && selected != hostWindow;
            if (!needWindowOverlay)
            {
                DetachEditorGizmo(_windowGizmo);
                _windowGizmo = null;
            }
            else if (_windowGizmo == null || _windowGizmo.OwnerUI != _viewportUI || forceRecreate)
            {
                DetachEditorGizmo(_windowGizmo);
                _windowGizmo = new AncestorOutlineGizmo { BoundTarget = hostWindow };
                _viewportUI.AddEditorControl(_windowGizmo);
            }
            else
            {
                _windowGizmo.BoundTarget = hostWindow;
            }
        }

        private void DetachEditorGizmo(GUIDesignerGizmo? gizmo)
        {
            if (gizmo == null) return;
            if (GameUI.MouseLockedControl == gizmo) GameUI.MouseLockedControl = null;
            if (gizmo.OwnerUI == _viewportUI)
                _viewportUI.RemoveEditorControl(gizmo);
            else
                _viewportUI.EditorRoots.Remove(gizmo);
        }

        public override void OnRender(Draw2D renderer, Virtual3D.Draw.Font? font)
        {
            Vector2 viewportSize = Size;
            float yPos = ShowTitleBar ? TitleBarHeight : 0;
            if (ShowTitleBar) viewportSize.Y -= TitleBarHeight;

            SyncViewportMouseSpace();

            base.OnRender(renderer, font);

            renderer.DrawRect(new Vector2(0, yPos), viewportSize, BackgroundColor, null);

            renderer.PushScissor(new Vector2(0, yPos), viewportSize);
            renderer.PushTransform(Matrix4.CreateTranslation(0, yPos, 0));

            _viewportUI.Render(renderer);

            DrawMultiSelectOutlines(renderer);
            DrawMarqueeOverlay(renderer);
            DrawDragOverlay(renderer, font);

            renderer.PopTransform();
            renderer.PopScissor();
        }

        private void DrawMarqueeOverlay(Draw2D renderer)
        {
            if (!_marqueeActive)
                return;

            Vector2 min = new(
                MathF.Min(_marqueeStart.X, _marqueeEnd.X),
                MathF.Min(_marqueeStart.Y, _marqueeEnd.Y));
            Vector2 size = new(
                MathF.Abs(_marqueeEnd.X - _marqueeStart.X),
                MathF.Abs(_marqueeEnd.Y - _marqueeStart.Y));
            if (size.X < 1f && size.Y < 1f)
                return;

            var theme = GameUI.CurrentTheme;
            Vector4 fill = theme?.TimelineMarqueeFillColor ?? MarqueeFill;
            Vector4 border = theme?.TimelineMarqueeBorderColor ?? MarqueeBorder;
            renderer.DrawRect(min, size, fill, null);
            renderer.DrawRectOutline(min, size, border, 1.5f);
        }

        private void DrawMultiSelectOutlines(Draw2D renderer)
        {
            var selected = GUIDesignerGlobals.SelectedControls;
            if (selected.Count <= 1)
                return;

            UIControl? primary = GUIDesignerGlobals.CurrentControl;
            for (int i = 0; i < selected.Count; i++)
            {
                UIControl control = selected[i];
                if (control == null || ReferenceEquals(control, primary))
                    continue;
                if (!control.IsVisible || control.Size.X < 1f || control.Size.Y < 1f)
                    continue;

                // Axis-aligned outline in viewport space (gizmo already marks the primary).
                Vector2 pos = control.GetAbsolutePosition();
                renderer.DrawRectOutline(pos, control.Size, MultiSelectOutline, 1.5f);
            }
        }

        private void DrawDragOverlay(Draw2D renderer, Font? font)
        {
            Vector2 contentSize = Size;
            if (ShowTitleBar) contentSize.Y -= TitleBarHeight;
            Vector2 local = _viewportUI.LocalMousePosition;
            if (local.X < 0 || local.Y < 0 || local.X > contentSize.X || local.Y > contentSize.Y)
                return;

            bool isControlType = GameUI.DragData is Type controlType && controlType.IsSubclassOf(typeof(UIControl));
            bool isImageAsset = GameUI.DragData is DragContent dragContent
                && !dragContent.IsFolder
                && IsImageExtension(dragContent.Extension);

            if (!isControlType && !isImageAsset)
                return;

            Vector2 defaultGhost = isControlType && GameUI.DragData is Type droppedPreviewType
                ? ResolveDefaultSize(droppedPreviewType)
                : new Vector2(128, 128);

            bool drewLayoutSlot = false;
            if (_dropTargetHighlight != null)
            {
                bool isBoard = _dropTargetHighlight is IDesignerBoard;
                bool isLayoutBox = _dropTargetHighlight is IVBox or IHBox;
                renderer.PushTransform(_dropTargetHighlight.GetWorldMatrix());
                if (isBoard)
                {
                    Vector2 boardSize = _dropTargetHighlight.Size;
                    renderer.DrawRectOutline(Vector2.One, boardSize - new Vector2(2, 2),
                        new Vector4(0.4f, 0.7f, 1f, 0.35f), 1.5f);
                }
                else if (isLayoutBox)
                {
                    renderer.DrawRectOutline(Vector2.Zero, _dropTargetHighlight.Size, DropTargetOutline, 1.5f);
                    if (TryGetLayoutDropSlot(_dropTargetHighlight, local, defaultGhost, out Vector2 slotPos, out Vector2 slotSize))
                    {
                        renderer.DrawRect(slotPos, slotSize, DropTargetFill, null);
                        renderer.DrawRectOutline(slotPos, slotSize, DropTargetOutline, 2f);
                        DrawGhostLabel(renderer, font, isControlType && GameUI.DragData is Type t ? t.Name : "Image", slotPos, slotSize);
                        drewLayoutSlot = true;
                    }
                }
                else
                {
                    renderer.DrawRect(Vector2.Zero, _dropTargetHighlight.Size, DropTargetFill, null);
                    renderer.DrawRectOutline(Vector2.Zero, _dropTargetHighlight.Size, DropTargetOutline, 2f);
                }
                renderer.PopTransform();
            }

            if (drewLayoutSlot)
            {
                GameUI.SuppressInCanvasDragVisual = true;
                return;
            }

            if (isImageAsset && GameUI.DragData is DragContent img)
            {
                Vector2 ghostSize = new Vector2(128, 128);
                Vector2 ghostPos = local;
                if (_imageDragPreview != null)
                {
                    renderer.DrawRect(ghostPos, ghostSize, new Vector4(1, 1, 1, 0.85f), _imageDragPreview);
                }
                else
                {
                    renderer.DrawRect(ghostPos, ghostSize, DropTargetFill, null);
                }
                renderer.DrawRectOutline(ghostPos, ghostSize, DropTargetOutline, 1.5f);
                GameUI.SuppressInCanvasDragVisual = true;

                Font? drawFont = font ?? GameUI.CurrentFont ?? GameUI.CurrentTheme?.Font;
                if (drawFont != null)
                {
                    string label = System.IO.Path.GetFileName(img.FilePath);
                    if (label.Length > 22) label = label[..19] + "...";
                    DrawGhostLabel(renderer, drawFont, label, ghostPos, ghostSize);
                }
                return;
            }

            if (GameUI.DragData is Type droppedType && droppedType.IsSubclassOf(typeof(UIControl)))
            {
                Vector2 ghostSize = ResolveDefaultSize(droppedType);
                Vector2 ghostPos = local;
                renderer.DrawRect(ghostPos, ghostSize, DropTargetFill, null);
                renderer.DrawRectOutline(ghostPos, ghostSize, DropTargetOutline, 1.5f);
                GameUI.SuppressInCanvasDragVisual = true;
                DrawGhostLabel(renderer, font, droppedType.Name, ghostPos, ghostSize);
            }
        }

        private static void DrawGhostLabel(Draw2D renderer, Font? font, string label, Vector2 ghostPos, Vector2 ghostSize)
        {
            Font? drawFont = font ?? GameUI.CurrentFont ?? GameUI.CurrentTheme?.Font;
            if (drawFont == null) return;

            float scale = 0.75f;
            Vector2 textSize = drawFont.MeasureString(label, scale);
            Vector2 textPos = ghostPos + new Vector2(
                Math.Max(4f, (ghostSize.X - textSize.X) * 0.5f),
                Math.Max(drawFont.Ascent * scale + 2f, (ghostSize.Y - textSize.Y) * 0.5f));
            drawFont.DrawString(renderer, label, textPos, scale, Vector4.One);
        }

        private static Vector2 ResolveDefaultSize(Type controlType)
        {
            try
            {
                if (Activator.CreateInstance(controlType) is UIControl temp)
                    return temp.DefaultSize.X > 0 && temp.DefaultSize.Y > 0
                        ? temp.DefaultSize
                        : new Vector2(100, 40);
            }
            catch { }

            return new Vector2(100, 40);
        }

        public override void Dispose()
        {
            Virtual3D.Core.HistoryManager.OnHistoryChanged -= OnDesignerHistoryChanged;
            DetachEditorGizmo(_gizmo);
            DetachEditorGizmo(_vboxGizmo);
            DetachEditorGizmo(_windowGizmo);
            _gizmo = null;
            _vboxGizmo = null;
            _windowGizmo = null;
            _imageDragPreview = null;
            _imageDragPreviewPath = null;
            base.Dispose();
        }
    }
}
