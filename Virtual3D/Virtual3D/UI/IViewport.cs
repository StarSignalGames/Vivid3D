using Virtual3D.UI;
using Virtual3D.Draw;
using Font = Virtual3D.Draw.Font;
using Virtual3D.World;
using Virtual3D.Core;
using Virtual3D.Input;
using OpenTK.Mathematics;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System.IO;
using System;
using VirtualEditor.States;
using System.Collections.Generic;
using System.Linq;

namespace VirtualEditor.UI
{
    public class IViewport : IWindow
    {
        public EditMode CurrentMode { get; set; } = EditMode.SingleTile;
        private RenderTarget2D? _rt;
        private Tex2D? _gridTexture;
        private Tex2D? _lightIcon;
        private Shader? _cineShader;
        public bool CinematicRendering { get; set; } = true;
        private Font? _gameFont;
        
        public GameMap? Map { get; set; }
        public GameCamera? Camera { get; set; }
        public bool AllowEditing { get; set; } = true;
        public bool AllowTileEditing { get; set; } = true;
        public bool ShowGrid { get; set; } = true;

        private bool _isPanning;
        private Vector2 _lastMousePos;
        private bool _isRotating;
        private float _lastMouseX;
        private GameMap.SelectedTile? _lineStart;
        private bool _isPainting;

        private bool _isDraggingGizmo;
        private Vector2 _gizmoDragStart;
        private Vector2 _initialGizmoPos;
        private float _initialGizmoRot;
        private float _initialGizmoScale;
        private string _activeGizmoAxis = ""; // "X" or "Y"
        private List<(int x, int y, int z, GameTile? oldTile, GameTile? newTile)> _currentStrokeChanges = new List<(int x, int y, int z, GameTile? oldTile, GameTile? newTile)>();

        private Vector2? _cameraTargetPos;
        private bool _isDropTarget;
        
        private float _fps;
        private float _fpsTimer;
        private int _frameCount;

        public Action<GameObject>? OnObjectDropped;
        public Action<int, int, int>? OnRequestPaste;

        public void CenterCameraOn(Vector2 worldPos)
        {
            _cameraTargetPos = worldPos;
        }

        public IViewport()
        {
            Title = "Viewport";
            ShowTitleBar = true;
            IsDraggable = false;
            IsResizable = false;
            BackgroundColor = new Vector4(0, 0, 0, 0); // Transparent to allow scene blit to be the "background"
            GlassContent = false;
            GlassTitleBar = false;
            ShowShadow = false; // Prevents shadowing the viewport scene when rendered as an overlay

            string gridPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor/grid.png");
            if (File.Exists(gridPath))
            {
                _gridTexture = new Tex2D(gridPath);
            }

            string lightIconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor/light_icon.png");
            if (File.Exists(lightIconPath))
            {
                _lightIcon = new Tex2D(lightIconPath);
            }

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string cineVert = Path.Combine(baseDir, "Shaders/MapCine.vert");
            string cineFrag = Path.Combine(baseDir, "Shaders/MapCine.frag");
            if (File.Exists(cineVert) && File.Exists(cineFrag))
            {
                _cineShader = new Shader(cineVert, cineFrag);
            }


            // Replace inherited _scrollContainer with a custom one that doesn't intercept input unless a child is hit
            base.RemoveChild(this._scrollContainer);
            this._scrollContainer = new OverlayContainer { ClipsContent = false, IsInternal = true, CanBeEdited = false };
            this._scrollContainer.SetContent(this._contentRoot);
            base.AddChild(this._scrollContainer);

            // Ensure scroll container is visible and enabled to act as an overlay layer
            this._scrollContainer.IsEnabled = true;
            this._scrollContainer.IsVisible = true;
        }

        private class OverlayContainer : IScrollContainer
        {
            public override bool ProcessInput(bool inputConsumed = false)
            {
                // We want to process input for children (overlays), but we don't want to BE the consumption point
                // if only the container itself is hit (which covers the entire viewport).
                
                bool anyChildConsumed = false;
                
                // Process children in reverse order (top-most first)
                for (int i = base.Children.Count - 1; i >= 0; i--)
                {
                    if (base.Children[i] is UIControl uiChild)
                    {
                        // Special handling for ContentRoot: 
                        // It should NOT automatically consume input unless one of ITS children did.
                        if (uiChild == Content)
                        {
                            // Manually process ContentRoot's children to see if they consume it
                            // Passing the existing 'inputConsumed || anyChildConsumed' down
                            for (int j = uiChild.Children.Count - 1; j >= 0; j--)
                            {
                                if (uiChild.Children[j].ProcessInput(inputConsumed || anyChildConsumed))
                                {
                                    anyChildConsumed = true;
                                }
                            }
                        }
                        else
                        {
                            // Standard children (like scrollbars) handle their own consumption
                            if (uiChild.ProcessInput(inputConsumed || anyChildConsumed))
                            {
                                anyChildConsumed = true;
                            }
                        }
                    }
                }

                // We return true ONLY if a child (overlay or scrollbar) consumed it. 
                // This allows IViewport's base logic (in IWindow/UIControl) to receive 
                // the event if NO overlay was hit.
                return anyChildConsumed;
            }
        }

        private void RecordTileChange(int x, int y, int z, GameTile? oldTile, GameTile? newTile)
        {
            if (Map == null) return;
            // Check if already in this stroke
            if (_currentStrokeChanges.Any(c => c.x == x && c.y == y && c.z == z)) return;
            _currentStrokeChanges.Add((x, y, z, oldTile, newTile));
        }

        private void OnViewportTileChanged(int x, int y, int z, GameTile? oldTile, GameTile? newTile)
        {
            RecordTileChange(x, y, z, oldTile, newTile);
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);

            if (GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Delete))
            {
                if (EditorGlobals.SelectedObject != null && Map != null && AllowEditing)
                {
                    HistoryManager.Push(new DeleteObjectCommand(Map, EditorGlobals.SelectedObject));
                    EditorGlobals.SelectedObject = null;
                }
            }

            _fpsTimer += (float)args.Time;
            _frameCount++;
            if (_fpsTimer >= 0.5f)
            {
                _fps = _frameCount / _fpsTimer;
                _fpsTimer = 0;
                _frameCount = 0;
            }

            if (_cameraTargetPos.HasValue && Camera != null)
            {
                Vector2 diff = _cameraTargetPos.Value - Camera.Position;
                float dist = diff.Length;
                if (dist < 1.0f)
                {
                    Camera.Position = _cameraTargetPos.Value;
                    _cameraTargetPos = null;
                }
                else
                {
                    Camera.Position += diff * (float)args.Time * 10.0f;
                }
            }
        }

        public Vector2 GetCenterWorldPos()
        {
            return Camera?.Position ?? Vector2.Zero;
        }

        public override void OnMouseDown(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton button)
        {
            base.OnMouseDown(button);
            if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Right)
            {
                if (ProjectInfo.CurrentRunMode == RunMode.Playing) return;
                _isPanning = true;
                _lastMousePos = LocalMouseHit;
            }
            else if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Middle)
            {
                if (ProjectInfo.CurrentRunMode == RunMode.Playing) return;
                _isRotating = true;
                _lastMouseX = LocalMouseHit.X;
            }
            else if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left)
            {
                if (!AllowEditing) return;
                
                if (Map != null && Camera != null)
                {
                    Vector2 localMouse = LocalMouseHit;
                    Vector2 viewportSize = Size;
                    float contentY = 0;
                    if (ShowTitleBar)
                    {
                        contentY = TitleBarHeight;
                        viewportSize.Y -= TitleBarHeight;
                    }

                    // Check if click is actually in the viewport's content area
                    if (localMouse.X < 0 || localMouse.X > viewportSize.X ||
                        localMouse.Y < contentY || localMouse.Y > viewportSize.Y + contentY)
                    {
                        return;
                    }

                    if (EditorGlobals.SelectedObject != null)
                    {
                        if (CheckGizmoClick(localMouse, out string axis))
                        {
                            if (axis == "TestFX" && EditorGlobals.SelectedObject is ParticleEmitter emitter)
                            {
                                bool isTesting = emitter.IsPlaying || emitter.Particles.Count > 0;
                                void ToggleEmitterRecursive(Virtual3D.World.GameObject obj, bool play)
                                {
                                    if (obj is ParticleEmitter childEmitter)
                                    {
                                        if (play)
                                        {
                                            childEmitter.OnInit();
                                            childEmitter.IsPlaying = true;
                                        }
                                        else
                                        {
                                            childEmitter.Reset();
                                            childEmitter.IsPlaying = false;
                                        }
                                    }
                                    foreach (var child in obj.Children)
                                    {
                                        ToggleEmitterRecursive(child, play);
                                    }
                                }
                                
                                bool nextPlayState = !isTesting;
                                ToggleEmitterRecursive(emitter, nextPlayState);

                                // If stopping, clean up any transient objects spawned during the test
                                if (!nextPlayState && Map != null)
                                {
                                    foreach (var transient in Map.GameTimeObjects.ToList()) // Use ToList to avoid concurrent modification
                                    {
                                        if (transient is ParticleEmitter pe) Map.ParticleEmitters.Remove(pe);
                                        else Map.Objects.Remove(transient);
                                    }
                                    Map.GameTimeObjects.Clear();
                                }
                                return;
                            }
                            _isDraggingGizmo = true;
                            _activeGizmoAxis = axis;
                            _gizmoDragStart = localMouse;

                            if (EditorGlobals.SelectedObject != null)
                            {
                                _initialGizmoPos = EditorGlobals.SelectedObject.WorldPosition;
                                _initialGizmoRot = EditorGlobals.SelectedObject.WorldRotation;
                                if (EditorGlobals.SelectedObject is GameLight l && l.Type == LightType.Spot) _initialGizmoRot = l.Direction;
                                _initialGizmoScale = (EditorGlobals.SelectedObject is GameLight light) ? light.Range : EditorGlobals.SelectedObject.Scale;
                            }
                            return;
                        }
                    }
                    
                    // CLEAR SELECTION BY DEFAULT BEFORE CHECKING HIT
                    EditorGlobals.SelectedObject = null;
                    EditorGlobals.PropertyTarget = null;
                    
                    _currentStrokeChanges.Clear();
                    if (Map != null) Map.OnTileChanged += OnViewportTileChanged;

                    // Pass Vector2.Zero for viewportPos since localMouse is already relative to the viewport
                    var tile = Map.GetSelectedTileAt(localMouse - new Vector2(0, contentY), Camera, Vector2.Zero, viewportSize);
                    if (tile.HasValue)
                    {
                        if (tile.Value.Object != null)
                        {
                            EditorGlobals.SelectedObject = tile.Value.Object;
                            _isPainting = false;
                            Map.SelectedTiles.Clear();
                            return;
                        }

                        if (AllowTileEditing)
                        {
                            Map.SelectedTiles.Clear();
                            Map.SelectedTiles.Add(tile.Value);
                            _isPainting = true;
                            
                            // Set property target for tile
                            EditorGlobals.PropertyTarget = Map.GetTile(tile.Value.X, tile.Value.Y, tile.Value.Z);

                            if (CurrentMode == EditMode.SingleTile)
                            {
                                Map.SetTile(tile.Value.X, tile.Value.Y, tile.Value.Z, EditorGlobals.ActiveEditTile);
                            }
                            else if (CurrentMode == EditMode.SmartFill)
                            {
                                Map.SmartFill(tile.Value.X, tile.Value.Y, tile.Value.Z, EditorGlobals.ActiveEditTile);
                                _isPainting = false;
                            }
                            else if (CurrentMode == EditMode.Fill)
                            {
                                Map.Fill(tile.Value.X, tile.Value.Y, tile.Value.Z, EditorGlobals.ActiveEditTile);
                                _isPainting = false;
                            }
                            else
                            {
                                // Modes like Line, Rect, Select use _lineStart
                                _lineStart = tile.Value;
                            }
                        }
                    }
                    else
                    {
                        Map.SelectedTiles.Clear();
                    }
                }
            }
        }

        private bool CheckGizmoClick(Vector2 localMouse, out string axis)
        {
            axis = "";
            if (EditorGlobals.SelectedObject == null || Camera == null) return false;

            Vector2 viewportSize = Size;
            float contentY = 0;
            if (ShowTitleBar) contentY = TitleBarHeight;
            viewportSize.Y -= contentY;

            Vector2 viewCenter = new Vector2(viewportSize.X * 0.5f, viewportSize.Y * 0.5f);
            
            float relX = (EditorGlobals.SelectedObject.WorldPosition.X - Camera.Position.X) * Camera.Scale;
            float relY = (EditorGlobals.SelectedObject.WorldPosition.Y - Camera.Position.Y) * Camera.Scale;
            
            // Gizmo position is purely local to the Viewport content area
            Vector2 p = viewCenter + GameMaths.RotateVec2(new Vector2(relX, relY), Camera.Rotation);
            
            // Adjust localMouse to be relative to the content area (after title bar)
            Vector2 contentMouse = localMouse - new Vector2(0, contentY);

            float gizmoLen = 50.0f;
            float hitBox = 15.0f;

            float baseAngle = 0; // Default for Camera space
            if (EditorGlobals.GizmoSpace == GizmoSpace.World)
                baseAngle = Camera.Rotation;
            else if (EditorGlobals.GizmoSpace == GizmoSpace.Local && EditorGlobals.SelectedObject != null)
                baseAngle = Camera.Rotation + MathHelper.DegreesToRadians(EditorGlobals.SelectedObject.WorldRotation);

            Vector2 dirX = GameMaths.RotateVec2(new Vector2(1, 0), baseAngle);
            Vector2 dirY = GameMaths.RotateVec2(new Vector2(0, -1), baseAngle);

            if (EditorGlobals.EditMode == ObjectEditMode.Translate)
            {
                // X Arrow
                Vector2 arrowX = p + dirX * gizmoLen;
                if (GameMaths.DistanceToLineSegment(contentMouse, p, arrowX) < hitBox) { axis = "X"; return true; }

                // Y Arrow
                Vector2 arrowY = p + dirY * gizmoLen;
                if (GameMaths.DistanceToLineSegment(contentMouse, p, arrowY) < hitBox) { axis = "Y"; return true; }
            }
            else if (EditorGlobals.EditMode == ObjectEditMode.Scale && EditorGlobals.SelectedObject is GameLight light)
            {
                // Scale X (Range)
                Vector2 handleX = p + dirX * gizmoLen;
                if (GameMaths.DistanceToLineSegment(contentMouse, p, handleX) < hitBox) { axis = "X"; return true; }

                // Scale Y (SpotAngle - only for SpotLight)
                if (light.Type == LightType.Spot)
                {
                    Vector2 handleY = p + dirY * gizmoLen;
                    if (GameMaths.DistanceToLineSegment(contentMouse, p, handleY) < hitBox) { axis = "Y"; return true; }
                }
            }
            else if (EditorGlobals.EditMode == ObjectEditMode.Rotate)
            {
                float worldRot = EditorGlobals.SelectedObject.WorldRotation;
                if (EditorGlobals.SelectedObject is GameLight l && l.Type == LightType.Spot) worldRot = l.WorldDirection;

                float radDir = MathHelper.DegreesToRadians(worldRot);
                Vector2 rotHandle = p + GameMaths.RotateVec2(new Vector2((float)Math.Cos(radDir), (float)Math.Sin(radDir)) * (gizmoLen + 10), Camera.Rotation);
                if (Vector2.Distance(contentMouse, rotHandle) < hitBox) { _activeGizmoAxis = "R"; return true; }
            }

            if (EditorGlobals.SelectedObject is ParticleEmitter)
            {
                Vector2 btnPos = p + new Vector2(30, -30);
                if (contentMouse.X >= btnPos.X && contentMouse.X <= btnPos.X + 60 &&
                    contentMouse.Y >= btnPos.Y && contentMouse.Y <= btnPos.Y + 24)
                {
                    axis = "TestFX";
                    return true;
                }
            }

            return false;
        }

        public override void OnMouseUp(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton button)
        {
            base.OnMouseUp(button);
            if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Right)
            {
                _isPanning = false;
            }
            else if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Middle)
            {
                _isRotating = false;
            }
            else if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left)
            {
                if (_isDraggingGizmo && EditorGlobals.SelectedObject != null)
                {
                    Vector2 newPos = EditorGlobals.SelectedObject.WorldPosition;
                    float newRot = EditorGlobals.SelectedObject.WorldRotation;
                    if (EditorGlobals.SelectedObject is GameLight l && l.Type == LightType.Spot) newRot = l.Direction;
                    float newScale = (EditorGlobals.SelectedObject is GameLight light) ? light.Range : EditorGlobals.SelectedObject.Scale;

                    if (newPos != _initialGizmoPos || newRot != _initialGizmoRot || newScale != _initialGizmoScale)
                    {
                        HistoryManager.Push(new TransformCommand(EditorGlobals.SelectedObject, _initialGizmoPos, newPos, _initialGizmoRot, newRot, _initialGizmoScale, newScale, EditorGlobals.EditMode.ToString()));
                    }
                    _isDraggingGizmo = false;
                    _activeGizmoAxis = "";
                    return;
                }

                if (_lineStart.HasValue && Map != null)
                {
                    if (CurrentMode != EditMode.Select)
                    {
                        Map.ApplyTiles(Map.SelectedTiles, EditorGlobals.ActiveEditTile);
                    }
                }

                if (_currentStrokeChanges.Count > 0 && Map != null)
                {
                    HistoryManager.Push(new MapTileChangeCommand(Map, new List<(int x, int y, int z, GameTile? oldTile, GameTile? newTile)>(_currentStrokeChanges)));
                    _currentStrokeChanges.Clear();
                }

                if (Map != null) Map.OnTileChanged -= OnViewportTileChanged;

                _lineStart = null;
                _isPainting = false;
            }
        }

        public override void OnDoubleClick(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton button)
        {
            base.OnDoubleClick(button);
            if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left)
            {
                if (EditorGlobals.SelectedObject != null)
                {
                    CenterCameraOn(EditorGlobals.SelectedObject.WorldPosition);
                }
            }
        }

        public override void OnMouseMove(Vector2 position)
        {
            base.OnMouseMove(position);
            
            // Use LocalMouseHit for all internal logic to ensure 3D-aware delta calculations
            Vector2 localPos = LocalMouseHit;

            if (_isDraggingGizmo && AllowEditing && EditorGlobals.SelectedObject != null && Camera != null)
            {
                Vector2 mouseDelta = localPos - _gizmoDragStart;
                _gizmoDragStart = localPos;

                float gizmoRotation = 0; // Default for Camera space
                if (EditorGlobals.GizmoSpace == GizmoSpace.World)
                    gizmoRotation = Camera.Rotation;
                else if (EditorGlobals.GizmoSpace == GizmoSpace.Local && EditorGlobals.SelectedObject != null)
                    gizmoRotation = Camera.Rotation + MathHelper.DegreesToRadians(EditorGlobals.SelectedObject.WorldRotation);

                Vector2 dirX = GameMaths.RotateVec2(new Vector2(1, 0), gizmoRotation);
                Vector2 dirY = GameMaths.RotateVec2(new Vector2(0, -1), gizmoRotation);

                float projX = Vector2.Dot(mouseDelta, dirX);
                float projY = Vector2.Dot(mouseDelta, dirY);

                float worldUnitsX = projX / Camera.Scale;
                float worldUnitsY = projY / Camera.Scale;

                if (EditorGlobals.EditMode == ObjectEditMode.Translate)
                {
                    Vector2 axisX_world = GameMaths.RotateVec2(new Vector2(1, 0), gizmoRotation - Camera.Rotation);
                    Vector2 axisY_world = GameMaths.RotateVec2(new Vector2(0, 1), gizmoRotation - Camera.Rotation);

                    if (_activeGizmoAxis == "X") EditorGlobals.SelectedObject.WorldPosition += axisX_world * worldUnitsX;
                    if (_activeGizmoAxis == "Y") EditorGlobals.SelectedObject.WorldPosition -= axisY_world * worldUnitsY;
                }
                else if (EditorGlobals.EditMode == ObjectEditMode.Scale && EditorGlobals.SelectedObject is GameLight light)
                {
                    if (_activeGizmoAxis == "X") light.Range = Math.Max(0, light.Range + worldUnitsX);
                    if (_activeGizmoAxis == "Y" && light.Type == LightType.Spot) light.SpotAngle = Math.Clamp(light.SpotAngle - worldUnitsY, 1.0f, 179.0f);
                }
                else if (EditorGlobals.EditMode == ObjectEditMode.Rotate)
                {
                    Vector2 viewportSize = Size;
                    float contentY = 0;
                    if (ShowTitleBar) contentY = TitleBarHeight;
                    viewportSize.Y -= contentY;
                    Vector2 viewCenter = new Vector2(viewportSize.X * 0.5f, viewportSize.Y * 0.5f);
                    
                    float rel_x = (EditorGlobals.SelectedObject.WorldPosition.X - Camera.Position.X) * Camera.Scale;
                    float rel_y = (EditorGlobals.SelectedObject.WorldPosition.Y - Camera.Position.Y) * Camera.Scale;
                    
                    // Object position in local content space
                    Vector2 objLocalPos = viewCenter + GameMaths.RotateVec2(new Vector2(rel_x, rel_y), Camera.Rotation);
                    
                    Vector2 contentMouse = localPos - new Vector2(0, contentY);
                    Vector2 toMouse = contentMouse - objLocalPos;
                    Vector2 worldToMouse = GameMaths.RotateVec2(toMouse, -Camera.Rotation);
                    float targetAngle = (float)Math.Atan2(worldToMouse.Y, worldToMouse.X);
                    
                    if (EditorGlobals.SelectedObject is GameLight spotLight && spotLight.Type == LightType.Spot)
                    {
                        spotLight.Direction = MathHelper.RadiansToDegrees(targetAngle) - spotLight.WorldRotation;
                    }
                    else
                    {
                        // Set local rotation based on parent
                        float worldDeg = MathHelper.RadiansToDegrees(targetAngle);
                        float parentWorldRot = EditorGlobals.SelectedObject.Parent?.WorldRotation ?? 0;
                        EditorGlobals.SelectedObject.Rotation = worldDeg - parentWorldRot;
                    }
                }
                return;
            }

            if (_isPanning && Camera != null)
            {
                _cameraTargetPos = null;
                Vector2 delta = localPos - _lastMousePos;
                Vector2 rotatedDelta = GameMaths.RotateVec2(delta, -Camera.Rotation);
                Camera.Position -= rotatedDelta / Camera.Scale;
                _lastMousePos = localPos;
            }

            if (_isRotating && Camera != null)
            {
                float deltaX = localPos.X - _lastMouseX;
                Camera.Rotation += deltaX * 0.01f;
                _lastMouseX = localPos.X;
            }

            if (Map != null && Camera != null)
            {
                float contentY = 0;
                if (ShowTitleBar) contentY = TitleBarHeight;
                Vector2 viewportSize = Size - new Vector2(0, contentY);

                if (localPos.X >= 0 && localPos.Y >= contentY && localPos.X <= viewportSize.X && localPos.Y <= viewportSize.Y + contentY)
                {
                    // Check for gizmo hover
                    if (AllowEditing && EditorGlobals.SelectedObject != null && CheckGizmoClick(localPos, out _))
                    {
                        if (!_lineStart.HasValue && CurrentMode != EditMode.Select)
                        {
                            Map.SelectedTiles.Clear();
                        }
                        return;
                    }

                    if (_lineStart.HasValue)
                    {
                        var currentTile = Map.GetSelectedTileAt(localPos - new Vector2(0, contentY), Camera, Vector2.Zero, viewportSize);
                        if (currentTile.HasValue)
                        {
                            Map.SelectedTiles.Clear();
                            if (CurrentMode == EditMode.Line)
                                Map.SelectedTiles.AddRange(Map.GetLineList(_lineStart.Value.X, _lineStart.Value.Y, currentTile.Value.X, currentTile.Value.Y));
                            else if (CurrentMode == EditMode.Rect)
                                Map.SelectedTiles.AddRange(Map.GetRectList(_lineStart.Value.X, _lineStart.Value.Y, currentTile.Value.X, currentTile.Value.Y, false));
                            else if (CurrentMode == EditMode.FilledRect)
                                Map.SelectedTiles.AddRange(Map.GetRectList(_lineStart.Value.X, _lineStart.Value.Y, currentTile.Value.X, currentTile.Value.Y, true));
                            else if (CurrentMode == EditMode.Circle)
                                Map.SelectedTiles.AddRange(Map.GetCircleList(_lineStart.Value.X, _lineStart.Value.Y, currentTile.Value.X, currentTile.Value.Y, false));
                            else if (CurrentMode == EditMode.FilledCircle)
                                Map.SelectedTiles.AddRange(Map.GetCircleList(_lineStart.Value.X, _lineStart.Value.Y, currentTile.Value.X, currentTile.Value.Y, true));
                            else if (CurrentMode == EditMode.Select)
                                Map.SelectedTiles.AddRange(Map.GetRectList(_lineStart.Value.X, _lineStart.Value.Y, currentTile.Value.X, currentTile.Value.Y, true));
                        }
                    }
                    else if (AllowEditing && AllowTileEditing && CurrentMode != EditMode.Select)
                    {
                        if (CurrentMode == EditMode.SingleTile && _isPainting)
                        {
                            var currentTile = Map.GetSelectedTileAt(localPos - new Vector2(0, contentY), Camera, Vector2.Zero, viewportSize);
                            if (currentTile.HasValue)
                            {
                                Map.SetTile(currentTile.Value.X, currentTile.Value.Y, currentTile.Value.Z, EditorGlobals.ActiveEditTile);
                                Map.SelectSingleTile(localPos - new Vector2(0, contentY), Camera, Vector2.Zero, viewportSize);
                            }
                        }
                        else if (!_isPainting) // Only do hover selection if not mid-drag of something else
                        {
                            Map.SelectSingleTile(localPos - new Vector2(0, contentY), Camera, Vector2.Zero, viewportSize);
                        }
                    }
                }
                else
                {
                    if (!_lineStart.HasValue && CurrentMode != EditMode.Select)
                    {
                        Map.SelectedTiles.Clear();
                    }
                }
            }
        }

        public override bool OnMouseWheel(Vector2 offset)
        {
            base.OnMouseWheel(offset);
            if (ProjectInfo.CurrentRunMode == RunMode.Playing) return false;

            if (Camera != null)
            {
                MouseWheelConsumed = true;
                float zoomFactor = 1.1f;

                // 1. Get local mouse position relative to viewport content center
                float contentY = 0;
                if (ShowTitleBar) contentY = TitleBarHeight;
                Vector2 viewportSize = Size - new Vector2(0, contentY);
                Vector2 viewCenter = new Vector2(viewportSize.X * 0.5f, viewportSize.Y * 0.5f);
                
                Vector2 localMouseRel = LocalMouseHit - new Vector2(0, contentY) - viewCenter;

                // 2. Convert local mouse pos to world pos (before zoom)
                Vector2 mouseWorldBefore = Camera.Position + GameMaths.RotateVec2(localMouseRel, -Camera.Rotation) / Camera.Scale;

                // 3. Apply Zoom
                if (offset.Y > 0) Camera.Scale *= zoomFactor;
                else if (offset.Y < 0) Camera.Scale /= zoomFactor;
                
                // Clamp scale
                Camera.Scale = Math.Clamp(Camera.Scale, 0.1f, 10.0f);
                float newScale = Camera.Scale;

                // 4. Adjust camera position so the world point remains under the mouse
                Camera.Position = mouseWorldBefore - GameMaths.RotateVec2(localMouseRel, -Camera.Rotation) / newScale;
                return true;
            }
            return false;
        }

        public bool ForceNoLighting { get; set; }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            // 1. Manage RenderTarget size
            Vector2 viewportSize = Size;
            if (ShowTitleBar)
            {
                viewportSize.Y -= TitleBarHeight;
            }

            if (viewportSize.X > 0 && viewportSize.Y > 0)
            {
                if (_rt == null || (int)viewportSize.X != _rt.Width || (int)viewportSize.Y != _rt.Height)
                {
                    _rt?.Dispose();
                    _rt = new RenderTarget2D((int)viewportSize.X, (int)viewportSize.Y);
                    
                    // Sync Post-Processing resolution
                    if (Map != null) Map.PostProcesses.Resize((int)viewportSize.X, (int)viewportSize.Y);
                }
            }

            // 2. Render Scene (ALWAYS, so it can act as the background for guest windows)
            if (_rt != null && Map != null && Camera != null)
            {
                bool hasLights = Map.HasAnyLight();
                bool ppActive = CinematicRendering && !ForceNoLighting && hasLights && Map.PostProcesses.GetAll().Any(p => p.Enabled);
                RenderTarget2D? captureBuffer = ppActive ? Map.PostProcesses.CaptureTarget : null;

                if (captureBuffer != null)
                {
                    renderer.PushRenderTarget(captureBuffer);
                    GL.ClearColor(0, 0, 0, 1);
                    GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
                }
                else
                {
                    renderer.PushRenderTarget(_rt);
                    GL.ClearColor(0.05f, 0.05f, 0.05f, 1.0f);
                    GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
                }
                
                // --- Isolate Map Pass (Flush Initial UI first) ---
                renderer.Flush();
                var prevShader = renderer.ActiveShader;
                
                if (CinematicRendering && _cineShader != null && !ForceNoLighting && hasLights)
                {
                    Map.RenderCinematic(renderer, Camera, viewportSize, _cineShader);
                }
                else
                {
                    Map.RenderNoLighting(renderer, Camera, viewportSize);
                }
                
                renderer.Flush(); // Flush map quads into current RT
                renderer.PopRenderTarget();

                // Apply Post-Processing if active
                if (ppActive && captureBuffer != null)
                {
                    // Render effects from captureBuffer into _rt
                    Map.PostProcesses.ApplyAll(renderer, captureBuffer, _rt, (maskRenderer, tag) => {
                        Vector2 viewCenter = new Vector2(viewportSize.X * 0.5f, viewportSize.Y * 0.5f);
                        if (tag == "Sprites_Full") {
                            Map.RenderSpritesMask(maskRenderer, Camera, viewCenter, null);
                        } else if (tag == "Sprites_Selected" && Virtual3D.Core.ProjectInfo.CurrentRunMode != Virtual3D.Core.RunMode.Playing) {
                            Map.RenderSpritesMask(maskRenderer, Camera, viewCenter, EditorGlobals.SelectedObject);
                        }
                    });
                }

                // Render Overlays into _rt
                renderer.PushRenderTarget(_rt);
                renderer.SetShader(renderer.DefaultShader);

                if (Virtual3D.Core.ProjectInfo.CurrentRunMode != Virtual3D.Core.RunMode.Playing)
                {
                    if (ShowGrid && _gridTexture != null)
                    {
                        GameTile? preview = (CurrentMode != EditMode.Select) ? EditorGlobals.ActiveEditTile : null;
                        Map.RenderEditGrid(renderer, Camera, _gridTexture, viewportSize, preview);
                    }

                    // Render Specific Editor Icons
                    if (ProjectInfo.Mode == EngineMode.Editor && AllowEditing)
                    {
                        Vector2 viewCenter = new Vector2(viewportSize.X * 0.5f, viewportSize.Y * 0.5f);
                        RenderEditorIconsRecursive(Map.Objects, renderer, Camera, viewCenter, 32 * Camera.Scale);
                        RenderEditorIconsRecursive(Map.ParticleEmitters, renderer, Camera, viewCenter, 32 * Camera.Scale);
                    }

                    // Render Selected Object Gizmos
                    if (AllowEditing && EditorGlobals.SelectedObject != null)
                    {
                        Vector2 viewCenter = new Vector2(viewportSize.X * 0.5f, viewportSize.Y * 0.5f);
                        float relX = (EditorGlobals.SelectedObject.WorldPosition.X - Camera.Position.X) * Camera.Scale;
                        float relY = (EditorGlobals.SelectedObject.WorldPosition.Y - Camera.Position.Y) * Camera.Scale;
                        Vector2 p = viewCenter + GameMaths.RotateVec2(new Vector2(relX, relY), Camera.Rotation);

                        if (EditorGlobals.SelectedObject is GameLight light)
                        {
                            renderer.DrawCircleOutline(p, light.Range * Camera.Scale * EditorGlobals.SelectedObject.WorldScale, new Vector4(1, 1, 0, 0.5f), 2.0f);
                            if (light.Type == LightType.Spot)
                            {
                                float radDir = MathHelper.DegreesToRadians(light.WorldDirection);
                                float halfAngle = MathHelper.DegreesToRadians(light.SpotAngle * 0.5f);
                                Vector2 dirLeft = new Vector2((float)Math.Cos(radDir - halfAngle), (float)Math.Sin(radDir - halfAngle));
                                Vector2 dirRight = new Vector2((float)Math.Cos(radDir + halfAngle), (float)Math.Sin(radDir + halfAngle));
                                Vector2 pLeft = p + GameMaths.RotateVec2(dirLeft * light.Range * Camera.Scale, Camera.Rotation);
                                Vector2 pRight = p + GameMaths.RotateVec2(dirRight * light.Range * Camera.Scale, Camera.Rotation);
                                renderer.DrawLine(p, pLeft, new Vector4(1, 1, 0, 0.8f), 2.0f);
                                renderer.DrawLine(p, pRight, new Vector4(1, 1, 0, 0.8f), 2.0f);

                                int segments = 10;
                                Vector2 prevArc = pLeft;
                                for (int i = 1; i <= segments; i++)
                                {
                                    float t = (float)i / segments;
                                    float currentAngle = radDir - halfAngle + (halfAngle * 2.0f * t);
                                    Vector2 arcDir = new Vector2((float)Math.Cos(currentAngle), (float)Math.Sin(currentAngle));
                                    Vector2 pArc = p + GameMaths.RotateVec2(arcDir * light.Range * Camera.Scale, Camera.Rotation);
                                    renderer.DrawLine(prevArc, pArc, new Vector4(1, 1, 0, 0.8f), 2.0f);
                                    prevArc = pArc;
                                }
                            }
                        }

                        float gizmoLen = 50.0f;
                        float baseAngle = 0; // Default for Camera space
                        if (EditorGlobals.GizmoSpace == GizmoSpace.World)
                            baseAngle = Camera.Rotation;
                        else if (EditorGlobals.GizmoSpace == GizmoSpace.Local && EditorGlobals.SelectedObject != null)
                            baseAngle = Camera.Rotation + MathHelper.DegreesToRadians(EditorGlobals.SelectedObject.WorldRotation);

                        Vector2 dirX = GameMaths.RotateVec2(new Vector2(1, 0), baseAngle);
                        Vector2 dirY = GameMaths.RotateVec2(new Vector2(0, -1), baseAngle);

                        if (EditorGlobals.EditMode == ObjectEditMode.Translate)
                        {
                            Vector2 arrowX = p + dirX * gizmoLen;
                            Vector2 arrowY = p + dirY * gizmoLen;
                            renderer.DrawLine(p, arrowX, new Vector4(1, 0, 0, 1), 3.0f);
                            renderer.DrawLine(p, arrowY, new Vector4(0, 1, 0, 1), 3.0f);
                            renderer.DrawRect(arrowX - new Vector2(5, 5), new Vector2(10, 10), new Vector4(1, 0, 0, 1), null);
                            renderer.DrawRect(arrowY - new Vector2(5, 5), new Vector2(10, 10), new Vector4(0, 1, 0, 1), null);
                        }
                        else if (EditorGlobals.EditMode == ObjectEditMode.Scale && EditorGlobals.SelectedObject is GameLight sLight)
                        {
                            Vector2 handleX = p + dirX * gizmoLen;
                            renderer.DrawLine(p, handleX, new Vector4(1, 0, 1, 1), 3.0f);
                            renderer.DrawRect(handleX - new Vector2(5, 5), new Vector2(10, 10), new Vector4(1, 0, 1, 1), null);

                            if (sLight.Type == LightType.Spot)
                            {
                                Vector2 handleY = p + dirY * gizmoLen;
                                renderer.DrawLine(p, handleY, new Vector4(0, 1, 1, 1), 3.0f);
                                renderer.DrawRect(handleY - new Vector2(5, 5), new Vector2(10, 10), new Vector4(0, 1, 1, 1), null);
                            }
                        }
                        else if (EditorGlobals.EditMode == ObjectEditMode.Rotate)
                        {
                            float worldRot = EditorGlobals.SelectedObject.WorldRotation;
                            if (EditorGlobals.SelectedObject is GameLight l && l.Type == LightType.Spot) worldRot = l.WorldDirection;
                            float radDir = MathHelper.DegreesToRadians(worldRot);
                            Vector2 rotHandle = p + GameMaths.RotateVec2(new Vector2((float)Math.Cos(radDir), (float)Math.Sin(radDir)) * (gizmoLen + 10), Camera.Rotation);
                            renderer.DrawLine(p, rotHandle, new Vector4(1, 1, 0, 1), 3.0f);
                            renderer.DrawCircleOutline(rotHandle, 8.0f, new Vector4(1, 1, 0, 1), 2.0f);
                        }

                        if (EditorGlobals.SelectedObject is ParticleEmitter emitter)
                        {
                            Vector2 btnPos = p + new Vector2(30, -30);
                            bool isTesting = emitter.IsPlaying || emitter.Particles.Count > 0;
                            Vector4 bgColor = isTesting ? new Vector4(0.8f, 0.2f, 0.2f, 1.0f) : new Vector4(0.2f, 0.6f, 0.2f, 1.0f);
                            Vector4 outlineColor = isTesting ? new Vector4(1.0f, 0.4f, 0.4f, 1.0f) : new Vector4(0.4f, 0.8f, 0.4f, 1.0f);
                            string btnText = isTesting ? "Stop FX" : "Test FX";
                            renderer.DrawRect(btnPos, new Vector2(60, 24), bgColor, null);
                            renderer.DrawRectOutline(btnPos, new Vector2(60, 24), outlineColor, 1.0f);
                            if (font != null)
                            {
                                float textY = btnPos.Y + 12 - (font.Height * 0.7f * 0.5f) + (font.Ascent * 0.7f);
                                font.DrawString(renderer, btnText, new Vector2(btnPos.X + 6, textY), 0.7f, Vector4.One);
                            }
                        }
                    }

                    if (Map.DebugPhysics)
                    {
                        Map.RenderPhysics(renderer, Camera, viewportSize);
                    }
                }

                renderer.Flush();
                renderer.PopRenderTarget();
                
                // Restore previous UI shader state
                renderer.SetShader(prevShader);
            }

            // 3. Render Viewport Texture (as background)
            Vector2 localPos = Vector2.Zero;
            Vector2 localSize = Size;
            if (ShowTitleBar)
            {
                localPos.Y += TitleBarHeight;
                localSize.Y -= TitleBarHeight;
            }

            if (_rt != null)
            {
                renderer.Flush();
                renderer.PushScissor(localPos, localSize);
                renderer.DrawRect(localPos, localSize, Vector4.One, _rt, new Vector2(0, 1), new Vector2(1, 0), BlendMode.Solid);
                renderer.Flush();
                renderer.PopScissor();

                if (_isDropTarget)
                {
                    renderer.DrawRectOutline(localPos, localSize, new Vector4(1, 1, 0, 1), 3.0f);
                }
            }

            // 4. Render Window Furniture, Title Bar, and Overlays (Children in _scrollContainer)
            base.OnRender(renderer, font);

            // 5. Draw Video then Narration overlays (Force top of all UI, even guest windows)
            renderer.Flush();
            renderer.PushScissor(Vector2.Zero, Size); // Force local clipping only to the viewport area
            renderer.Flush();

            if (CineVideoTrack.HasActiveOverlay)
            {
                float titleH = ShowTitleBar && !IsTabbed && !IsDockedGuest ? TitleBarHeight : 0f;
                Vector2 videoPos = new Vector2(0, titleH);
                Vector2 videoSize = new Vector2(Size.X, Math.Max(1f, Size.Y - titleH));
                renderer.PushScissor(videoPos, videoSize);
                renderer.Flush();
                CineVideoTrack.RenderActiveOverlay(renderer, videoPos, videoSize);
                renderer.PopScissor();
            }

            if (CineScreenColorTrack.HasActiveOverlay)
            {
                float titleH = ShowTitleBar && !IsTabbed && !IsDockedGuest ? TitleBarHeight : 0f;
                Vector2 washPos = new Vector2(0, titleH);
                Vector2 washSize = new Vector2(Size.X, Math.Max(1f, Size.Y - titleH));
                CineScreenColorTrack.RenderActiveOverlay(renderer, washPos, washSize);
            }

            if (CineTextTrack.HasActiveOverlay)
            {
                float titleH = ShowTitleBar && !IsTabbed && !IsDockedGuest ? TitleBarHeight : 0f;
                Vector2 textSize = new Vector2(Size.X, Math.Max(1f, Size.Y - titleH));
                CineTextTrack.RenderActiveOverlay(renderer, textSize);
            }
            
            if (Map != null)
            {
                GameMap.RenderNarration(renderer, Size);
            }
            
            renderer.PopScissor();

            // 6. Draw FPS Counter (on top of everything)
            DrawFPS(renderer, font);
        }

        private void TryLoadGameFont()
        {
            try
            {
                // Check multiple possible locations for the font
                List<string> possiblePaths = new List<string> {
                    Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "game/UI/gamefont.ttf"),
                    Path.Combine(Directory.GetCurrentDirectory(), "game/UI/gamefont.ttf"),
                    Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "../../../game/UI/gamefont.ttf"), // Dev fallback
                    Path.Combine(Directory.GetCurrentDirectory(), "YEditor/bin/x64/Debug/net10.0-windows10.0.19041.0/game/UI/gamefont.ttf") // Hard fallback for specific IDE paths
                };

                // Aggressive parent search (up to 5 levels)
                string curDir = AppDomain.CurrentDomain.BaseDirectory;
                for (int i = 0; i < 5; i++)
                {
                    possiblePaths.Add(Path.Combine(curDir, "game/UI/gamefont.ttf"));
                    curDir = Path.GetDirectoryName(curDir) ?? "";
                    if (string.IsNullOrEmpty(curDir)) break;
                }

                foreach (string p in possiblePaths)
                {
                    if (string.IsNullOrEmpty(p)) continue;
                    string fullPath = Path.GetFullPath(p).Replace('/', '\\');
                    if (File.Exists(fullPath))
                    {
                        _gameFont = new Font(fullPath, 48.0f);
                        Console.WriteLine($"[IViewport] Successfully loaded game font from: {fullPath}");
                        return;
                    }
                }
                
                Console.WriteLine("[IViewport] WARNING: Could not find gamefont.ttf in any searched location.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[IViewport] Failed to load game font: {ex.Message}");
            }
        }

        protected void DrawFPS(Draw2D renderer, Font? font)
        {
            if (font == null) return;
            
            renderer.Flush();
            Vector2 localPos = Vector2.Zero;
            if (ShowTitleBar) localPos.Y += TitleBarHeight;
            font.DrawString(renderer, $"FPS: {(int)Math.Round(_fps)}", localPos + new Vector2(10, 10), 0.8f, Vector4.One);
            renderer.Flush();
        }

        public override void OnDragEnter(object data)
        {
            base.OnDragEnter(data);
            if (data is Virtual3D.UI.DragContent dragContent)
            {
                string ext = dragContent.Extension;
                if (ext == ".cs" || ext == ".emitter" || ext == ".pfx" || ext == ".obj" ||
                    ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".tga" || ext == ".bmp")
                {
                    _isDropTarget = true;
                }
            }
        }

        public override void OnDragLeave(object data)
        {
            base.OnDragLeave(data);
            _isDropTarget = false;
        }

        public override void OnDrop(object data)
        {
            base.OnDrop(data);
            _isDropTarget = false;
            
            if (data is Virtual3D.UI.DragContent dragContent && Map != null && Camera != null)
            {
                // Convert screen coordinates to world coordinates
                Vector2 viewportPos = GetAbsolutePosition();
                Vector2 viewportSize = Size;
                if (ShowTitleBar)
                {
                    viewportPos.Y += TitleBarHeight;
                    viewportSize.Y -= TitleBarHeight;
                }
                Vector2 viewCenter = new Vector2(viewportSize.X * 0.5f, viewportSize.Y * 0.5f);
                Vector2 localMouse = GameInput.MousePosition - viewportPos - viewCenter;
                Vector2 worldPos = GameMaths.RotateVec2(localMouse, -Camera.Rotation) / Camera.Scale + Camera.Position;

                string ext = dragContent.Extension;

                if (ext == ".cs")
                {
                    string scriptName = Path.GetFileNameWithoutExtension(dragContent.FilePath);
                    var scriptInstance = Virtual3D.Scripting.ScriptManager.Instance.InstantiateScript(scriptName);
                    if (scriptInstance != null)
                    {
                        scriptInstance.Name = GameObject.GetUniqueName(scriptName, Map.GetAllObjectNames());
                        scriptInstance.Position = worldPos;
                        scriptInstance.OnInit();
                        if (scriptInstance is GameSprite sprite) sprite.LoadAnimations();
                        Map.Objects.Add(scriptInstance);
                        HistoryManager.Push(new CreateObjectCommand(Map, scriptInstance));
                        EditorGlobals.SelectedObject = scriptInstance;
                        OnObjectDropped?.Invoke(scriptInstance);
                        Console.WriteLine($"Dropped Script {scriptName} at {worldPos}");
                    }
                }
                else if (ext == ".emitter")
                {
                    string emitterType = dragContent.Text;
                    ParticleEmitter? emitter = null;
                    if (emitterType == "Standard2DEmitter") emitter = new Standard2DEmitter();
                    else if (emitterType == "EnergyBurstEmitter") emitter = new EnergyBurstEmitter();
                    else if (emitterType == "VortexEmitter") emitter = new VortexEmitter();
                    else if (emitterType == "ShockwaveEmitter") emitter = new ShockwaveEmitter();
                    else if (emitterType == "AdvancedFireEmitter") emitter = new AdvancedFireEmitter();
                    else if (emitterType == "TrailEmitter") emitter = new TrailEmitter();

                    if (emitter != null)
                    {
                        emitter.Position = worldPos;
                        emitter.Name = emitterType;
                        emitter.OnInit();
                        emitter.IgnoreAutoDestroy = true;
                        Map.ParticleEmitters.Add(emitter);
                        HistoryManager.Push(new CreateObjectCommand(Map, emitter));
                        Console.WriteLine($"Dropped Emitter {emitterType} at {worldPos}");
                    }
                }
                else if (ext == ".pfx")
                {
                    string relativePath = dragContent.FilePath;
                    if (relativePath.StartsWith(ProjectInfo.CurrentProjectPath, StringComparison.OrdinalIgnoreCase))
                    {
                        relativePath = Path.GetRelativePath(ProjectInfo.CurrentProjectPath, relativePath);
                    }

                    var emitter = ParticleEmitter.CreateFromPFX(relativePath);
                    if (emitter != null)
                    {
                        emitter.Name = Path.GetFileNameWithoutExtension(dragContent.FilePath);
                        emitter.Position = worldPos;
                        emitter.OnInit();
                        emitter.IgnoreAutoDestroy = true;
                        Map.ParticleEmitters.Add(emitter);
                        HistoryManager.Push(new CreateObjectCommand(Map, emitter));
                        EditorGlobals.SelectedObject = emitter;
                        OnObjectDropped?.Invoke(emitter);
                        Console.WriteLine($"Dropped FX {relativePath} at {worldPos}");
                    }
                }
                else if (ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".tga" || ext == ".bmp")
                {
                    string fileName = Path.GetFileName(dragContent.FilePath);
                    string nameNoExt = Path.GetFileNameWithoutExtension(dragContent.FilePath);
                    
                    var sprite = new GameSprite();
                    sprite.Name = GameObject.GetUniqueName(nameNoExt, Map.GetAllObjectNames());
                    sprite.WorldPosition = worldPos;
                    
                    // Normalize the path for persistence (relative to project)
                    string relPath = dragContent.FilePath;
                    if (relPath.StartsWith(ProjectInfo.CurrentProjectPath, StringComparison.OrdinalIgnoreCase))
                    {
                        relPath = Path.GetRelativePath(ProjectInfo.CurrentProjectPath, relPath).Replace('\\', '/');
                    }
                    
                    sprite.BaseSpritePath = relPath;
                    sprite.LoadAnimations();
                    
                    Map.Objects.Add(sprite);
                    HistoryManager.Push(new CreateObjectCommand(Map, sprite));
                    EditorGlobals.SelectedObject = sprite;
                    OnObjectDropped?.Invoke(sprite);
                    
                    Console.WriteLine($"Dropped Sprite {fileName} at {worldPos}");
                }
                else if (ext == ".obj")
                {
                    var prefab = Virtual3D.Core.PrefabManager.InstantiatePrefab(dragContent.FilePath);
                    if (prefab != null)
                    {
                        prefab.Position = worldPos;
                        prefab.Name = GameObject.GetUniqueName(prefab.Name, Map.GetAllObjectNames());
                        
                        if (prefab is ParticleEmitter emitter)
                        {
                            Map.ParticleEmitters.Add(emitter);
                        }
                        else
                        {
                            Map.Objects.Add(prefab);
                        }
                        
                        HistoryManager.Push(new CreateObjectCommand(Map, prefab));
                        EditorGlobals.SelectedObject = prefab;
                        OnObjectDropped?.Invoke(prefab);
                        
                        Console.WriteLine($"Dropped Prefab {Path.GetFileName(dragContent.FilePath)} at {worldPos}");
                    }
                }
            }
        }

        public override void Dispose()
        {
            _rt?.Dispose();
            _gridTexture?.Dispose();
            base.Dispose();
        }
        private void RenderEditorIconsRecursive(System.Collections.Generic.IEnumerable<GameObject> objects, Draw2D renderer, GameCamera camera, Vector2 viewCenter, float iconSize)
        {
            foreach (var obj in objects)
            {
                bool isSelected = (EditorGlobals.SelectedObject == obj);
                obj.RenderEditor(renderer, camera, viewCenter, iconSize, isSelected);
                
                RenderEditorIconsRecursive(obj.Children, renderer, camera, viewCenter, iconSize);
            }
        }
    }
}
