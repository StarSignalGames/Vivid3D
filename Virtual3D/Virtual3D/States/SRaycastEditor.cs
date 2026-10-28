using Virtual3D.States;
using Virtual3D.UI;
using Virtual3D.Draw;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;
using Virtual3D.World;
using Virtual3D.Scripting;
using Virtual3D.Core;
using Virtual3D.Input;
using VirtualEditor.UI;
using Virtual3D.Draw.Raycast;
using System;
using System.IO;
using System.Linq;

namespace VirtualEditor.States
{
    public class SRaycastEditor : State
    {
        private Draw2D? _renderer;
        private UI.IRaycastEditorMainMenu? _mainMenu;
        private IWindow? _bgWindow;
        private ISplitter? _rootSplitter;
        private ISplitter? _topSplitter;
        private ISplitter? _viewportSplitter;

        private IRaycastViewport? _viewport;
        private IMapGraph? _mapGraph;
        private IProperties? _properties;
        private IContent? _content;
        
        private GameMap? _map;
        private GameCamera? _camera;

        private RCRenderer? _rcRenderer;
        private byte[]? _rcBuffer;
        private Tex2D? _rcOutputTex;

        private int _renderWidth = 640;
        private int _renderHeight = 480;
        private bool _useGPU = true;
        private IWindow? _configWindow;

        public SRaycastEditor()
        {
        }

        private void RebuildRenderer()
        {
            if (_rcRenderer is IDisposable disp) disp.Dispose();

            if (_useGPU)
                _rcRenderer = new OCRCRenderer(_renderWidth, _renderHeight);
            else
                _rcRenderer = new MTRCRenderer(_renderWidth, _renderHeight);

            if (_map != null) _rcRenderer.SetMap(_map);

            _rcBuffer = new byte[_renderWidth * _renderHeight * 4];
            
            if (_rcOutputTex == null || _rcOutputTex.Width != _renderWidth || _rcOutputTex.Height != _renderHeight)
            {
                _rcOutputTex = new Tex2D(_renderWidth, _renderHeight, null);
                if (_viewport != null) _viewport.RaycastTexture = _rcOutputTex;
            }

            Console.WriteLine($"Rebuilt renderer: {(_useGPU ? "GPU" : "CPU")} @ {_renderWidth}x{_renderHeight}");
        }

        private Vector2 _rcCamPos;
        private float _rcCamRot;
        private bool _isRMBDown;
        private Vector2 _lastMousePos;

        public override void InitState()
        {
            base.InitState();
            GameUI.ClearStatics();
            _renderer = new Draw2D(Window.ClientSize.X, Window.ClientSize.Y);

            _mainMenu = new UI.IRaycastEditorMainMenu
            {
                Size = new Vector2(Window.ClientSize.X, 30),
                Position = Vector2.Zero,
                OnBackToEditor = () => { Window.PopState(); Window.PushState(new SEditorMain()); },
                OnSetTestMap = () => SelectTestMap(),
                OnConfigure = () => { Console.WriteLine("OnConfigure triggered!"); if (_configWindow != null) _configWindow.IsVisible = !_configWindow.IsVisible; }
            };

            _bgWindow = new IWindow
            {
                Title = "Raycast Editor",
                Size = new Vector2(Window.ClientSize.X, Window.ClientSize.Y),
                Position = Vector2.Zero,
                ShowTitleBar = true,
                ShowCloseButton = true,
                ShowMaximizeButton = true,
                ShowMinimizeButton = true,
                DragsOSWindow = true,
                IsDraggable = true,
                IsResizable = false,
                EnableScrollbar = false,
                BackgroundColor = new Vector4(0.08f, 0.08f, 0.1f, 1.0f)
            };
            _bgWindow.MainMenu = _mainMenu;
            UI.LayoutShellContent(_bgWindow, Window.ClientSize.X, Window.ClientSize.Y);

            // Configure Window
            _configWindow = new IWindow
            {
                Title = "Raycaster Configuration",
                Size = new Vector2(300, 250),
                Position = new Vector2(Window.ClientSize.X / 2 - 150, Window.ClientSize.Y / 2 - 125),
                IsVisible = false,
                ShowCloseButton = true,
                BackgroundColor = new Vector4(0.15f, 0.15f, 0.18f, 0.95f)
            };
            _configWindow.OnUpdateAction = (args) => {
                float offset = _configWindow.GetContentOffset();
                if (_configWindow.Children.Count > 0 && _configWindow.Children[0] is UIControl content)
                {
                    content.Size = new Vector2(_configWindow.Size.X - 2, _configWindow.Size.Y - offset - 1);
                }
            };
            
            var configVBox = new IVBox { Padding = new Vector4(10, 10, 10, 10), Interval = 10, AutoSizeChildren = false, Size = new Vector2(280, 200) };
            
            configVBox.AddChild(new TextLabel { Text = "Resolution", TextScale = 0.9f });
            var resHBox = new IHBox { Interval = 10, AutoSizeChildren = false, Size = new Vector2(260, 25) };
            var wInput = new NumberInput { Text = _renderWidth.ToString(), Size = new Vector2(80, 24), Placeholder = "Width", Min = 64, Max = 4096 };
            wInput.OnTextChanged = (t) => { if (float.TryParse(t, out float val)) _renderWidth = (int)val; };
            var hInput = new NumberInput { Text = _renderHeight.ToString(), Size = new Vector2(80, 24), Placeholder = "Height", Min = 64, Max = 4096 };
            hInput.OnTextChanged = (t) => { if (float.TryParse(t, out float val)) _renderHeight = (int)val; };
            resHBox.AddChild(wInput);
            resHBox.AddChild(new TextLabel { Text = "x", Size = new Vector2(10, 24) });
            resHBox.AddChild(hInput);
            configVBox.AddChild(resHBox);

            configVBox.AddChild(new TextLabel { Text = "Renderer Type", TextScale = 0.9f });
            var typeHBox = new IHBox { Interval = 10, AutoSizeChildren = false, Size = new Vector2(260, 30) };
            var gpuBtn = new TextButton { Text = "GPU", Size = new Vector2(80, 24), ShowBody = true };
            var cpuBtn = new TextButton { Text = "CPU", Size = new Vector2(80, 24), ShowBody = true };
            gpuBtn.OnClick = () => { _useGPU = true; gpuBtn.BackgroundColor = new Vector4(0.3f, 0.5f, 0.3f, 1); cpuBtn.BackgroundColor = new Vector4(0.2f, 0.2f, 0.2f, 1); };
            cpuBtn.OnClick = () => { _useGPU = false; cpuBtn.BackgroundColor = new Vector4(0.3f, 0.5f, 0.3f, 1); gpuBtn.BackgroundColor = new Vector4(0.2f, 0.2f, 0.2f, 1); };
            
            // Set initial button colors
            gpuBtn.BackgroundColor = _useGPU ? new Vector4(0.3f, 0.5f, 0.3f, 1) : new Vector4(0.2f, 0.2f, 0.2f, 1);
            cpuBtn.BackgroundColor = !_useGPU ? new Vector4(0.3f, 0.5f, 0.3f, 1) : new Vector4(0.2f, 0.2f, 0.2f, 1);

            typeHBox.AddChild(gpuBtn);
            typeHBox.AddChild(cpuBtn);
            configVBox.AddChild(typeHBox);

            var rebuildHBox = new IHBox { Size = new Vector2(260, 40), HorizontalAlignment = HAlignment.Center };
            var rebuildBtn = new TextButton { Text = "REBUILD", Size = new Vector2(180, 30), ShowBody = true, BackgroundColor = new Vector4(0.2f, 0.4f, 0.6f, 1) };
            rebuildBtn.OnClick = () => RebuildRenderer();
            rebuildHBox.AddChild(rebuildBtn);
            configVBox.AddChild(rebuildHBox);

            _configWindow.AddChild(configVBox);

            float contentY = _bgWindow.GetContentOffset() - 30;
            float availableHeight = _bgWindow.Size.Y - contentY;

            // Root Splitter (Vertical): Top vs Bottom (Content)
            _rootSplitter = new ISplitter
            {
                Size = new Vector2(_bgWindow.Size.X, availableHeight),
                Position = Vector2.Zero,
                Orientation = SplitterOrientation.Vertical,
                SplitPoint = availableHeight - 200
            };

            // Top Splitter (Horizontal): Left (Map Graph) vs Right (Viewport/Properties)
            _topSplitter = new ISplitter
            {
                Size = new Vector2(_rootSplitter.Size.X, _rootSplitter.SplitPoint),
                Position = Vector2.Zero,
                Orientation = SplitterOrientation.Horizontal,
                SplitPoint = 250
            };

            // Viewport Splitter (Horizontal): Center (Viewport) vs Right (Properties)
            _viewportSplitter = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                SplitPoint = _topSplitter.Size.X - 250 - 380 
            };

            _viewport = new IRaycastViewport();
            _mapGraph = new IMapGraph();
            _mapGraph.TreeView.OnItemSelected = (obj) => {
                EditorGlobals.SelectedObject = obj;
            };
            _mapGraph.TreeView.OnItemDoubleClicked = (obj) => {
                if (_viewport != null) _viewport.CenterCameraOn(obj.WorldPosition);
            };
            
            _properties = new IProperties();
            _content = new IContent();

            // Nesting the layout
            _viewportSplitter.Control1 = _viewport;
            _viewportSplitter.Control2 = _properties;

            _topSplitter.Control1 = _mapGraph;
            _topSplitter.Control2 = _viewportSplitter;

            _rootSplitter.Control1 = _topSplitter;
            _rootSplitter.Control2 = _content;

            _bgWindow.AddChild(_rootSplitter);
            UI.AddControl(_bgWindow);
            UI.AddControl(_configWindow);

            // Initialize Raycaster
            RebuildRenderer();

            // Initialize Scripting
            string scriptsDir = Virtual3D.Core.ProjectInfo.CurrentProjectPath;
            ScriptManager.Instance.Init(scriptsDir);
        }

        private void SelectTestMap()
        {
            string? initialDir = Directory.Exists(ProjectInfo.CurrentProjectPath)
                ? Path.Combine(ProjectInfo.CurrentProjectPath, "maps")
                : null;

            FileBrowser.Show(UI, new FileBrowserOptions
            {
                MemoryKey = "SRaycastEditor.SelectTestMap",
                Title = "Select Test Map",
                Mode = FileBrowserMode.Open,
                InitialDirectory = initialDir,
                Filter = "*.map",
                FilterDisplayName = "Map Files",
                SelectButtonText = "Open"
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path))
                    return;

                _map = new GameMap(1, 1, 1); // Temporary dummy map
                _camera = new GameCamera();
                _map.Load(path, _camera);

                if (_rcRenderer != null) _rcRenderer.SetMap(_map);
                if (_mapGraph != null)
                {
                    var roots = _map.Objects.Concat<GameObject>(_map.ParticleEmitters);
                    _mapGraph.TreeView.SetRoots(roots);
                }

                _rcCamPos = _camera.Position;
                _rcCamRot = _camera.Rotation;
                Console.WriteLine($"Loaded test map: {path}");
            });
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);

            // Handle Camera Rotation (RMB + Drag)
            if (GameInput.IsButtonDown((int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Right))
            {
                if (!_isRMBDown)
                {
                    _isRMBDown = true;
                    _lastMousePos = GameInput.MousePosition;
                }
                else
                {
                    Vector2 delta = GameInput.MousePosition - _lastMousePos;
                    _rcCamRot += delta.X * 0.005f; // Rotation speed
                    _lastMousePos = GameInput.MousePosition;
                }
            }
            else
            {
                _isRMBDown = false;
            }

            // Handle Camera Movement (WASD)
            if (_map != null)
            {
                float moveSpeed = 150.0f * (float)args.Time;
                Vector2 forward = new Vector2((float)Math.Cos(_rcCamRot), (float)Math.Sin(_rcCamRot));
                Vector2 right = new Vector2((float)Math.Cos(_rcCamRot + MathHelper.PiOver2), (float)Math.Sin(_rcCamRot + MathHelper.PiOver2));
                
                Vector2 moveDir = Vector2.Zero;
                if (GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.W)) moveDir += forward;
                if (GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.S)) moveDir -= forward;
                if (GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.A)) moveDir -= right;
                if (GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.D)) moveDir += right;

                if (moveDir.LengthSquared > 0)
                {
                    moveDir.Normalize();
                    Vector2 newPos = _rcCamPos + moveDir * moveSpeed;
                    
                    // Simple collision detection (check map bounds and colliders)
                    int mapX = (int)(newPos.X / _map.TileWidth);
                    int mapY = (int)(newPos.Y / _map.TileHeight);
                    
                    if (mapX >= 0 && mapX < _map.Width && mapY >= 0 && mapY < _map.Height)
                    {
                        var tile = _map.GetTile(mapX, mapY, 1);
                        if (tile == null || !tile.HasCollider) tile = _map.GetTile(mapX, mapY, 0);
                        
                        // Only move if the tile is empty/not a collider
                        if (tile == null || !tile.HasCollider)
                        {
                            _rcCamPos = newPos;
                        }
                    }
                }
            }

            // Update Raycaster
            if (_map != null && _rcRenderer != null && _rcBuffer != null && _rcOutputTex != null)
            {
                var lights = _map.GetLights().Select(l => new LightSnapshot {
                    Position = l.WorldPosition,
                    Z = l.Z,
                    Color = new Vector4(l.Color.X, l.Color.Y, l.Color.Z, 1.0f),
                    Intensity = l.Intensity,
                    Range = l.Range,
                    Type = l.Type,
                    Direction = l.WorldDirection,
                    SpotAngle = l.SpotAngle
                }).ToList();

                _rcRenderer.Render(_rcCamPos, _rcCamRot, _rcBuffer, lights);
                _rcOutputTex.Update(_rcBuffer);
            }
        }

        public override void RenderState(FrameEventArgs args)
        {
            base.RenderState(args);
            if (_renderer != null)
            {
                _renderer.Begin();
                UI.Render(_renderer);
                _renderer.End();
            }
        }

        public override void ResizeState(ResizeEventArgs e)
        {
            base.ResizeState(e);
            GameManager.ScreenSize = new Vector2(e.Width, e.Height);
            _renderer?.Resize(e.Width, e.Height);
            if (_bgWindow != null)
            {
                UI.LayoutShellContent(_bgWindow, e.Width, e.Height);
                if (_rootSplitter != null)
                {
                    float contentY = _bgWindow.GetContentOffset() - 30;
                    _rootSplitter.Size = new Vector2(_bgWindow.Size.X, _bgWindow.Size.Y - contentY);
                }
            }
        }

        public override void DestroyState()
        {
            _map?.Stop();
            if (GameManager.CurrentMap == _map)
                GameManager.CurrentMap = null;

            _rcRenderer?.Dispose();
            _rcRenderer = null;
            _rcOutputTex?.Dispose();
            _rcOutputTex = null;

            _renderer?.Dispose();
            _renderer = null;

            if (_bgWindow != null)
            {
                UI.RemoveControl(_bgWindow);
                _bgWindow = null;
            }

            base.DestroyState();
        }
    }
}
