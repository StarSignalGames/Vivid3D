using Virtual3D.UI;
using Virtual3D.Draw;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.UI
{
    public class IGUIViewport : IWindow
    {
        private static readonly Vector4 DropTargetFill = new Vector4(0.25f, 0.65f, 1.0f, 0.18f);
        private static readonly Vector4 DropTargetOutline = new Vector4(0.35f, 0.75f, 1.0f, 0.95f);
        private static readonly Vector4 DragGhostFill = new Vector4(0.20f, 0.45f, 0.85f, 0.35f);
        private static readonly Vector4 DragGhostOutline = new Vector4(0.55f, 0.80f, 1.0f, 0.9f);

        private GameUI _viewportUI;
        private Draw2D? _viewportRenderer;
        private IDesignerBoard _board;
        private GUIDesignerGizmo? _gizmo;
        private UIControl? _dropTargetHighlight;
        private Tex2D? _imageDragPreview;
        private string? _imageDragPreviewPath;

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
            Title = "GUI Viewport";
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
                HandleGlobalDragEnd = false,
                HandleInputInUpdate = false // Use manual processing in ProcessInput
            };
            _viewportUI.AddControl(_board); // Add board to internal UI instead of window children
            _viewportUI.OnControlSelected = (control) => {
                GUIDesignerGlobals.CurrentControl = control;
                if (control != null)
                {
                    Console.WriteLine($"[GUIDesigner] Selection changed to: {control.GetType().Name} ({control.Name})");
                }
                else
                {
                    Console.WriteLine("[GUIDesigner] Selection cleared.");
                }
                UpdateGizmo();
                OnControlSelected?.Invoke(control);
            };

            GUIDesignerGlobals.ActiveViewport = this;
            UpdateGizmo();
        }

        public void AddControlToViewport(Type controlType, Vector2? screenPosition = null)
        {
            try
            {
                var control = Activator.CreateInstance(controlType) as UIControl;
                if (control != null)
                {
                    Vector2 globalPos = screenPosition ?? Virtual3D.Input.GameInput.MousePosition;
                    
                    // Transformation: Global -> Viewport Local (Inner RT space)
                    Vector2 viewportAbsOnScreen = GetAbsolutePosition() + new Vector2(0, ShowTitleBar ? TitleBarHeight : 0);
                    Vector2 viewportLocalPos = globalPos - viewportAbsOnScreen;
                    
                    // Bounds check: Should stay within content area
                    Vector2 contentSize = Size;
                    if (ShowTitleBar) contentSize.Y -= TitleBarHeight;
                    
                    if (viewportLocalPos.X < 0 || viewportLocalPos.Y < 0 || 
                        viewportLocalPos.X > contentSize.X || viewportLocalPos.Y > contentSize.Y)
                    {
                        Console.WriteLine("[GUIDesigner] Drop outside content area or on title bar. Ignoring.");
                        return;
                    }

                    control.Name = $"{controlType.Name}_{_viewportUI.Roots.Count}";
                    control.Size = control.DefaultSize;
                    
                    Console.WriteLine($"[GUIDesigner] Adding {controlType.Name} at Global: {globalPos}. ViewportLocal: {viewportLocalPos}");
                    
                    UIControl? parent = FindDropParentAt(viewportLocalPos, control);

                    if (parent != null)
                    {
                        if (control is IToolBar toolBar && parent is IWindow window)
                        {
                            Console.WriteLine($"[GUIDesigner] Special Case: Assigning {control.Name} to {window.Name}.ToolBar");
                            window.ToolBar = toolBar;
                        }
                        else
                        {
                            parent.AddChild(control);
                            Vector2 basePos = parent.GetChildBasePosition(control);
                            
                            if (control is IVBox && parent is IWindow targetWindow)
                            {
                                control.Position = Vector2.Zero;
                                float offset = targetWindow.GetContentOffset();
                                control.Size = new Vector2(targetWindow.Size.X - 2, targetWindow.Size.Y - offset - 1);
                                Console.WriteLine($"[GUIDesigner] Added {control.Name} as auto-filling child of {parent.Name} at {control.Position}, Size: {control.Size}");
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

                    GUIDesignerGlobals.CurrentControl = control;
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
            GUIDesignerGlobals.CurrentControl = control;
            _viewportUI.OnControlSelected?.Invoke(control);
            UpdateGizmo();
        }

        public override void OnDrop(object data)
        {
            // base.OnDrop is not called as we handle interception in ProcessInput specifically for Type drops
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);

            if (!GameUI.FocusedControlIsTextInput())
            {
                if (Virtual3D.Input.GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Delete))
                {
                    var selected = GUIDesignerGlobals.CurrentControl;
                    if (selected != null && selected.OwnerUI == _viewportUI && selected is not IDesignerBoard)
                    {
                        Virtual3D.Core.HistoryManager.Push(new Virtual3D.Core.DeleteObjectCommand(_viewportUI, selected));
                        _viewportUI.RemoveControl(selected);
                        GUIDesignerGlobals.CurrentControl = null;
                        _viewportUI.OnControlSelected?.Invoke(null);
                    }
                }

                bool shiftHeld = Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftShift)
                              || Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightShift);
                if (shiftHeld && Virtual3D.Input.GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.D))
                    DuplicateSelectedControl();
            }
            
            SyncViewportMouseSpace();
            UpdateDropTargetHighlight();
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
            
            if (!mouseInBounds && !hasInternalLock && !isMeLockedExternally) return false;

            if (Virtual3D.Input.GameInput.IsButtonPressed((int)MouseButton.Left))
            {
                Vector2 abs = GetAbsolutePosition();
                Console.WriteLine($"[IGUIViewport] Processing Input. Over:{IsMouseOver()}, AbsPos:{abs}, LocalMouse:{_viewportUI.LocalMousePosition}");
            }

            SyncBoardSize();

            object? dragDataBefore = GameUI.DragData;
            bool wasDraggingAtStart = dragDataBefore != null;
            
            if (GameUI.DragData is DragContent content && !content.IsFolder && 
                Virtual3D.Input.GameInput.IsButtonReleased((int)MouseButton.Left))
            {
                string ext = System.IO.Path.GetExtension(content.FilePath).ToLower();
                if (ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".tga" || ext == ".bmp")
                {
                    Console.WriteLine($"[IGUIViewport] Intercepting Image drop release: {content.FilePath}");
                    
                    var image = new IImage();
                    image.TexturePath = content.FilePath;
                    image.IsVisible = true;
                    image.IsEnabled = true;
                    image.Size = new Vector2(128, 128);

                    Vector2 localPos = _viewportUI.LocalMousePosition;
                    UIControl? target = FindDropParentAt(localPos, image);

                    if (target != null)
                    {
                        target.AddChild(image);
                        image.Position = localPos - target.GetChildBasePosition(image);
                    }
                    else
                    {
                        _viewportUI.AddControl(image);
                        image.Position = localPos;
                    }

                    Virtual3D.Core.HistoryManager.Push(new Virtual3D.Core.CreateObjectCommand(_viewportUI, image));

                    GUIDesignerGlobals.CurrentControl = image;
                    _viewportUI.OnControlSelected?.Invoke(image);
                    GameUI.EndDrag();
                    _dropTargetHighlight = null;
                    return true;
                }
            }

            if (wasDraggingAtStart && dragDataBefore is Type controlType && controlType.IsSubclassOf(typeof(UIControl)))
            {
                if (Virtual3D.Input.GameInput.IsButtonReleased((int)MouseButton.Left))
                {
                    Console.WriteLine($"[IGUIViewport] Intercepting Type drop release for {controlType.Name}.");
                    AddControlToViewport(controlType, Virtual3D.Input.GameInput.MousePosition);
                    GameUI.EndDrag();
                    _dropTargetHighlight = null;
                    return true;
                }
            }

            bool innerConsumed = _viewportUI.ProcessInput(false);
            bool consumed = base.ProcessInput(inputConsumed || innerConsumed);

            bool final = consumed || innerConsumed;
            if (final && !IsMouseOver() && !hasInternalLock && !isMeLockedExternally)
            {
                Console.WriteLine($"[IGUIViewport] WARNING: Consumed input while NOT mouse-over and NO lock! inner:{innerConsumed} base:{consumed}");
            }
            return final;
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
            GUIDesignerGlobals.CurrentControl = clone;
            _viewportUI.OnControlSelected?.Invoke(clone);
            Console.WriteLine($"[GUIDesigner] Duplicated {selected.Name} -> {clone.Name}");
        }

        private UIControl? FindDropParentAt(Vector2 viewportLocalPos, UIControl? exclude = null)
        {
            for (int i = _viewportUI.Roots.Count - 1; i >= 0; i--)
            {
                var found = UIControl.FindDeepestControlAt(
                    _viewportUI.Roots[i],
                    viewportLocalPos,
                    c => c.AcceptsChildren && c is not IImage,
                    exclude);
                if (found != null)
                    return found;
            }
            return null;
        }

        private void UpdateDropTargetHighlight()
        {
            _dropTargetHighlight = null;
            SyncImageDragPreviewCache();

            bool isControlType = GameUI.DragData is Type controlType && controlType.IsSubclassOf(typeof(UIControl));
            bool isImageAsset = GameUI.DragData is DragContent content
                && !content.IsFolder
                && IsImageExtension(content.Extension);
            if (!isControlType && !isImageAsset)
                return;

            Vector2 contentSize = Size;
            float title = ShowTitleBar ? TitleBarHeight : 0f;
            if (ShowTitleBar) contentSize.Y -= title;

            Vector2 local = _viewportUI.LocalMousePosition;
            if (local.X < 0 || local.Y < 0 || local.X > contentSize.X || local.Y > contentSize.Y)
                return;

            _dropTargetHighlight = FindDropParentAt(local);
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

        private void UpdateGizmo()
        {
            var selected = GUIDesignerGlobals.CurrentControl;
            
            Type gizmoType = typeof(GUIDesignerGizmo);
            if (selected is IToolBar) gizmoType = typeof(IToolBarGizmo);
            else if (selected is IImage) gizmoType = typeof(IImageGizmo);

            if (_gizmo == null || _gizmo.GetType() != gizmoType)
            {
                if (_gizmo != null)
                {
                    if (GameUI.MouseLockedControl == _gizmo) GameUI.MouseLockedControl = null;
                    _viewportUI.RemoveEditorControl(_gizmo);
                }
                
                _gizmo = Activator.CreateInstance(gizmoType) as GUIDesignerGizmo;
                if (_gizmo != null) _viewportUI.AddEditorControl(_gizmo);
                
                Console.WriteLine($"[IGUIViewport] Swapped Gizmo to {gizmoType.Name}");
            }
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

            DrawDragOverlay(renderer, font);

            renderer.PopTransform();
            renderer.PopScissor();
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

            // Highlight prospective parent (child drop target).
            if (_dropTargetHighlight != null)
            {
                Vector2 targetAbs = _dropTargetHighlight.GetAbsolutePosition();
                Vector2 targetSize = _dropTargetHighlight.Size;
                bool isBoard = _dropTargetHighlight is IDesignerBoard;

                if (!isBoard)
                {
                    renderer.DrawRect(targetAbs, targetSize, DropTargetFill, null);
                    renderer.DrawRectOutline(targetAbs, targetSize, DropTargetOutline, 2f);
                }
                else
                {
                    renderer.DrawRectOutline(targetAbs + Vector2.One, targetSize - new Vector2(2, 2),
                        new Vector4(0.4f, 0.7f, 1f, 0.35f), 1.5f);
                }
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
                    renderer.DrawRect(ghostPos, ghostSize, DragGhostFill, null);
                }
                renderer.DrawRectOutline(ghostPos, ghostSize, DragGhostOutline, 1.5f);

                Font? drawFont = font ?? GameUI.CurrentFont ?? GameUI.CurrentTheme?.Font;
                if (drawFont != null)
                {
                    string label = System.IO.Path.GetFileName(img.FilePath);
                    if (label.Length > 22) label = label[..19] + "...";
                    float scale = 0.7f;
                    Vector2 textSize = drawFont.MeasureString(label, scale);
                    Vector2 textPos = ghostPos + new Vector2(
                        Math.Max(4f, (ghostSize.X - textSize.X) * 0.5f),
                        ghostSize.Y + drawFont.Ascent * scale + 2f);
                    drawFont.DrawString(renderer, label, textPos, scale, Vector4.One);
                }
                return;
            }

            if (GameUI.DragData is Type droppedType && droppedType.IsSubclassOf(typeof(UIControl)))
            {
                Vector2 ghostSize = ResolveDefaultSize(droppedType);
                Vector2 ghostPos = local;
                renderer.DrawRect(ghostPos, ghostSize, DragGhostFill, null);
                renderer.DrawRectOutline(ghostPos, ghostSize, DragGhostOutline, 1.5f);

                Font? drawFont = font ?? GameUI.CurrentFont ?? GameUI.CurrentTheme?.Font;
                if (drawFont != null)
                {
                    string label = droppedType.Name;
                    float scale = 0.75f;
                    Vector2 textSize = drawFont.MeasureString(label, scale);
                    Vector2 textPos = ghostPos + new Vector2(
                        Math.Max(4f, (ghostSize.X - textSize.X) * 0.5f),
                        Math.Max(drawFont.Ascent * scale + 2f, ghostSize.Y * 0.5f));
                    drawFont.DrawString(renderer, label, textPos, scale, Vector4.One);
                }
            }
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
            _imageDragPreview = null;
            _imageDragPreviewPath = null;
            base.Dispose();
        }
    }
}
