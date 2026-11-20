using Vivid3D.States;
using Vivid3D.UI;
using Vivid3D.Draw;
using Vivid3D.Core;
using Vivid3D.World;
using Vivid3D.AI;
using Vivid3D.Audio;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using OpenTK.Graphics.OpenGL4;
using Vivid3D.Vulkan;
using Vivid3D.Input;
using VirtualEditor.UI;
using VirtualEditor.Gizmos;
using VirtualEditor.Navigation;
using VirtualEditor;
using VirtualEditor.EditorPlugins;
using VirtualEditor.Docs;
using VirtualEditor.Utils;
using VirtualEditor.Localization;
using VirtualEditor.Modifiers;
using Font = Vivid3D.Draw.Font;
using Keys = OpenTK.Windowing.GraphicsLibraryFramework.Keys;

namespace VirtualEditor.States
{
    public class S3DEditor : State
    {
        private Draw2D? _uiRenderer;
        
        // Dock manager and timing

        private WindowDockManager? _dockManager;
        private float _totalTime = 0.0f;

        // Workspace panel instances
        private IContent? _contentBrowser;
        private ISceneGraph? _sceneGraphWindow;
        private IProperties? _propertiesWindow;
        private SceneView? _sceneViewWindow;
        private ILightmapperDialog? _lightmapperDialog;
        private ICSGToolsDialog? _csgToolsDialog;
        private ISceneOptimizerDialog? _sceneOptimizerDialog;
        private IBlendSpaceEditor? _blendSpaceEditor;
        private IConversationEditor? _conversationEditor;
        private IEventEditor? _eventEditor;
        private IStateEditor? _stateEditor;
        private ICinematicEditor? _cinematicEditor;
        private INavigationDialog? _navigationDialog;
        private IPhysicsDialog? _physicsDialog;
        private ISettingsWindow? _settingsWindow;
        private IConsoleWindow? _consoleWindow;
        private IInternetRadioWindow? _radioWindow;
        private INesPlayerWindow?     _nesPlayerWindow;
        private IMediaPlayerWindow?   _mediaPlayerWindow;
        private IAIChatWindow?        _aiChatWindow;
        private VirtualEditor.UI.ITerrainTools? _terrainToolsWindow;
        private VirtualEditor.UI.IDecalEditor? _decalEditorWindow;
        private IMenuItem? _renderWireframeItem;
        private IMenuItem? _renderShadedItem;
        private IMenuItem? _renderTexturedItem;
        private IMenuItem? _renderNormalCheckItem;
        private IVerticalMenu? _fileMenu;
        private IMenuItem? _recoverySceneMenuItem;
        private float _recoveryIdleSeconds;

        // Chrome UI
        private const float StatusBarHeight = IEditorStatusBar.DefaultHeight;

        private IMainMenu? _mainMenu;
        private IToolBar? _toolBar;
        private IEditorStatusBar? _statusBar;
        private ToolCluster? _transformGroup;
        private ToolCluster? _modeGroup;
        private ToolCluster? _snapGroup;
        private ToolCluster? _cameraGroup;
        private ToolCluster? _overloadGroup;
        private ToolDivider? _overloadDivider;
        private ISelector? _overloadSelector;
        private List<CameraOverload> _cameraOverloads = new();
        private bool _overloadGroupAttached;
        private ToolCluster? _playbackGroup;
        private IButton? _btnOmni;
        private IButton? _btnTranslate;
        private IButton? _btnRotate;
        private IButton? _btnScale;
        private IButton? _btnAlign;
        private IButton? _btnTranslateStep;
        private IButton? _btnRotateStep;
        private IGizmoStepPopup? _activeStepPopup;
        private EnumSelector? _spaceSelector;
        private EnumSelector? _editorModeSelector;
        private EnumSelector? _selectModeSelector;
        private IButton? _btnPlay;
        private IButton? _btnPause;
        private IButton? _btnStop;
        private EnumSelector? _playDisplaySelector;
        private ISelector? _cameraSelector;
        private string? _toolbarThemeName;
        private List<CameraComponent> _cachedCameras = new List<CameraComponent>();
        private int _cameraListStructureVersion = int.MinValue;
        private EditorPluginManager? _editorPluginManager;
        private EditorTabGroup? _sceneViewTabGroup;
        private EditorTabGroup? _fullPlayHostGroup;
        private EditorTabGroup? _bottomTabGroup;
        private ContentDrawer? _contentDrawer;
        private float _bottomPinnedSplit;
        private bool _bottomHeightAnimating;
        private float _bottomAnimTargetH;
        private bool _fullPlayActive;
        private bool _sceneLoadBusy;
        private bool _triedRestoreLastScene;
        private volatile bool _sceneLoadCancelled;
        private volatile bool _editorDestroying;
        private bool _projectAuditBusy;

        /// <summary>Full scene JSON captured at StartPlay; recalled on StopPlay.</summary>
        private string? _playRestoreJson;
        private NavigationSerializer.NavigationData? _playNavSnapshot;
        private bool _playNavPreview;
        private string? _playSelectedNodeName;
        private bool _playRestoreWasDirty;

        public override void InitState()
        {
            ProjectInfo.Mode = EngineMode.Editor;
            GameManager.ProjectPath = ProjectInfo.CurrentProjectPath;
            if (string.IsNullOrEmpty(GameManager.ProjectPath))
            {
                GameManager.ProjectPath = @"c:\gameprojects\yproject";
            }

            base.InitState();
            // Defensive: Host must exist before SetupChrome / EnsureShellTitleBar.
            UI.Host = Window;

            EnsureUiFonts();

            // Initialize and compile scripts
            string scriptsDir = ProjectInfo.CurrentProjectPath;
            if (string.IsNullOrEmpty(scriptsDir))
            {
                scriptsDir = GameManager.ProjectPath;
            }
            // Compile IEditorWindow plugins (Code/Editor, EditorWindows) with game scripts so
            // project menus like NegPlus → Quest Editor appear; GamePlayer keeps them excluded.
            Vivid3D.Scripting.ScriptManager.Instance.IncludeEditorScripts = true;
            Vivid3D.Scripting.ScriptManager.Instance.Init(scriptsDir);
            Vivid3D.Scripting.ScriptManager.Instance.OnScriptsReloaded += OnScriptsReloaded;
            try
            {
                VirtualEngine.Resonance.ResonanceSession.Current.BindProject(scriptsDir);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[S3DEditor] Resonance BindProject failed: {ex.Message}");
            }

            int fbW = Window.FramebufferSize.X;
            int fbH = Window.FramebufferSize.Y;

            _uiRenderer = new Draw2D(fbW, fbH);
            HdrDisplay.OnPresentModeChanged -= OnHdrPresentModeChanged;
            HdrDisplay.OnPresentModeChanged += OnHdrPresentModeChanged;
            // Apply global HDR from editor_config (may recreate swapchain to scRGB/HDR10).
            HdrDisplay.Apply(recreateSwapchain: HdrDisplay.Enable);

            Vivid3D.Draw.VulkanRasterManager.GetGridMesh = EditorGlobals.GetViewportGridMesh;
            Vivid3D.Draw.VulkanRasterManager.GetSceneNotesMesh = SceneNotes.GetViewportMesh;
            Vivid3D.Draw.VulkanRasterManager.GetCollisionBoxOverlayMesh = CollisionBoxOverlay.GetCapturedMesh;
            Vivid3D.Draw.VulkanRasterManager.CaptureCollisionBoxOverlay = CollisionBoxOverlay.CaptureForFrame;
            Vivid3D.Draw.VulkanRasterManager.GetMeshEditOverlayWireMesh = MeshEditOverlay.GetCapturedWireMesh;
            Vivid3D.Draw.VulkanRasterManager.GetMeshEditOverlayPointMesh = MeshEditOverlay.GetCapturedPointMesh;
            Vivid3D.Draw.VulkanRasterManager.GetMeshEditOverlaySelectLineMesh = MeshEditOverlay.GetCapturedSelectLineMesh;
            Vivid3D.Draw.VulkanRasterManager.GetMeshEditOverlaySelectPointMesh = MeshEditOverlay.GetCapturedSelectPointMesh;
            Vivid3D.Draw.VulkanRasterManager.GetMeshEditOverlaySelectSolidMesh = MeshEditOverlay.GetCapturedSelectSolidMesh;
            Vivid3D.Draw.VulkanRasterManager.CaptureMeshEditOverlay = MeshEditOverlay.CaptureForFrame;

            MemoryPressure.Exhausted -= OnMemoryExhausted;
            MemoryPressure.Exhausted += OnMemoryExhausted;

            EngineSettings.Changed -= OnEngineSettingsChanged;
            EngineSettings.Changed += OnEngineSettingsChanged;

            // 2. Scene Graph Setup
            // Scene graph initialization and IBL setup moved to SceneView



            // 4. Setup Main Menu & Toolbar
            SetupChrome();
            EditorGlobals.ViewportRenderModeChanged -= SyncRenderModeMenuChecks;
            EditorGlobals.ViewportRenderModeChanged += SyncRenderModeMenuChecks;
            LoadEditorPlugins();
            RefreshCameraOverloads();

            // 5. Setup Window Dock Manager (leave bottom strip for status bar)
            _dockManager = new WindowDockManager
            {
                Size = new Vector2(Window.ClientSize.X, DockContentHeight()),
                Position = new Vector2(0, 60f),
                LeftWidth = 80f,
                RightWidth = 340f,
                TopHeight = 180f,
                BottomHeight = 200f
            };
            UI.Dock = _dockManager;
            ApplyChromeLayout();
            WindowDockManager.AfterLayoutApplied += OnDockLayoutApplied;

            // Instantiate/get panels
            if (GlobalWindows.ContentBrowser == null)
                GlobalWindows.ContentBrowser = new IContent { GlassTitleBar = false, GlassContent = false };
            if (GlobalWindows.SceneGraph == null)
                GlobalWindows.SceneGraph = new ISceneGraph { GlassTitleBar = false, GlassContent = false };
            if (GlobalWindows.Properties == null)
                GlobalWindows.Properties = new IProperties { GlassTitleBar = false, GlassContent = false };
            if (GlobalWindows.SceneView == null)
                GlobalWindows.SceneView = new SceneView { GlassTitleBar = false, GlassContent = false };
            if (GlobalWindows.ConsoleWindow == null)
                GlobalWindows.ConsoleWindow = new IConsoleWindow { GlassTitleBar = false, GlassContent = false };

            _contentBrowser = GlobalWindows.ContentBrowser;
            _contentBrowser.OnOpenScene = LoadSceneFromPath;
            _contentBrowser.OnOpenStateMachine = path => OpenStateEditor(path);
            _sceneGraphWindow = GlobalWindows.SceneGraph;
            _propertiesWindow = GlobalWindows.Properties;
            _sceneViewWindow = GlobalWindows.SceneView;
            if (_sceneViewWindow != null)
                _sceneViewWindow.ShowToolOverlay = true;
            // FPS/VRAM draws inside Scene View (bottom-left); skip the window chrome overlay.
            if (Window is LightWindow lightWindow)
                lightWindow.ShowFpsOverlay = false;
            _consoleWindow = GlobalWindows.ConsoleWindow;
            _consoleWindow.RegisterEditorConsole();

            EditorConsole.WriteLine("Editor starting...", 0.75f, 0.82f, 0.95f);

            NavigationEditor.OnSceneGraphChanged = RebuildRendererAfterNavChange;
            ResourceManager.OnNavigationLoaded = (graph, data) => NavigationEditor.ApplyLoadedNavigation(graph, data);

            // Make sure they are visible when starting
            _contentBrowser.IsVisible = true;
            _sceneGraphWindow.IsVisible = true;
            _propertiesWindow.IsVisible = true;
            _sceneViewWindow.IsVisible = true;
            _consoleWindow.IsVisible = true;

            // Viewport takes the left; Scene Graph + Properties stack on the right
            // so the 3D view has a continuous, wider frame.
            var centerGroup = new EditorTabGroup();
            centerGroup.AddWindow(_sceneViewWindow);
            _sceneViewTabGroup = centerGroup;

            var graphGroup = new EditorTabGroup();
            graphGroup.AddWindow(_sceneGraphWindow);

            var propsGroup = new EditorTabGroup();
            propsGroup.AddWindow(_propertiesWindow);

            var rightSplit = new ISplitter
            {
                Orientation = SplitterOrientation.Vertical,
                SplitPoint = 0.38f,
                MinChildSize = 50f
            };
            rightSplit.Control1 = graphGroup;
            rightSplit.Control2 = propsGroup;

            var upperSplit = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                SplitPoint = 0.78f,
                MinChildSize = 50f
            };
            upperSplit.Control1 = centerGroup;
            upperSplit.Control2 = rightSplit;

            // Bottom strip: Content + Console sit as tabs. Click peeks a drawer; double-click pins.
            var bottomGroup = new EditorTabGroup { AutoHideBottom = true };
            bottomGroup.AddWindow(_contentBrowser);
            bottomGroup.AddWindow(_consoleWindow, activate: false);
            _bottomTabGroup = bottomGroup;

            // Root split: split between Upper part and Bottom part (vertical split)
            var rootSplit = new ISplitter
            {
                Orientation = SplitterOrientation.Vertical,
                SplitPoint = 0.7f,
                MinChildSize = 24f,
                Control2FixedHeight = EditorTabGroup.TabBarHeight
            };
            rootSplit.Control1 = upperSplit;
            rootSplit.Control2 = bottomGroup;

            _dockManager.RootNode = rootSplit;

            _contentDrawer = new ContentDrawer();
            _contentDrawer.OnClosed = OnBottomDrawerClosed;
            UI.AddOverlay(_contentDrawer);
            ConfigureBottomAutoHide();

            EditorConsole.WriteLine("Editor ready.", 0.45f, 0.95f, 0.55f);
            // Keep off: per-frame skinned SSBO→CPU readback tanks FPS on dense viewmodels
            // (fpsPistol). EditorPick uses CPU bone matrices on click instead.
            VulkanRTManager.EnableSkeletalPickGpuReadback = false;

            // After dock/chrome exist — Init compile failures must MessageBox here, not mid-setup.
            Vivid3D.Scripting.ScriptManager.Instance.EnsureCompileErrorVisible();

            RegisterDocsCaptureTargets();
        }

        private static void EnsureUiFonts()
        {
            // Editor chrome = IBM Plex (never menufont — that is the game / GUI-designer canvas font).
            EditorUiFonts.Initialize();

            if (GameUI.NarrationFont == null)
            {
                string gameFontPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "game/UI/gamefont.ttf");
                if (File.Exists(gameFontPath))
                    GameUI.NarrationFont = new Font(gameFontPath, 24);
            }

            if (GameUI.CurrentFont == null)
                Console.WriteLine("[S3DEditor] WARNING: Editor UI font not loaded (IBM Plex / Inter missing). Text will not render.");
        }

        private void RegisterDocsCaptureTargets()
        {
            if (!DocsCaptureSession.IsActive)
                return;

            var targets = new S3DEditorCaptureTargets
            {
                UI = UI,
                MainMenu = _mainMenu,
                ToolBar = _toolBar,
                TransformGroup = _transformGroup,
                ModeGroup = _modeGroup,
                SnapGroup = _snapGroup,
                CameraGroup = _cameraGroup,
                PlaybackGroup = _playbackGroup,
                SceneView = _sceneViewWindow,
                SceneGraph = _sceneGraphWindow,
                Properties = _propertiesWindow,
                ContentBrowser = _contentBrowser,
                Console = _consoleWindow
            };

            targets.Dialogs.Add(new DocsDialogCapture
            {
                Id = "dialog-render-settings",
                EnsureVisible = DocsEnsureRenderSettings,
                AfterCapture = () => DocsHideDialog(_settingsWindow)
            });
            targets.Dialogs.Add(new DocsDialogCapture
            {
                Id = "dialog-lightmapper",
                EnsureVisible = DocsEnsureLightmapper,
                AfterCapture = () => DocsHideDialog(_lightmapperDialog)
            });
            targets.Dialogs.Add(new DocsDialogCapture
            {
                Id = "dialog-csg-tools",
                EnsureVisible = DocsEnsureCsgTools,
                AfterCapture = () => DocsHideDialog(_csgToolsDialog)
            });
            targets.Dialogs.Add(new DocsDialogCapture
            {
                Id = "dialog-blend-space",
                EnsureVisible = DocsEnsureBlendSpace,
                AfterCapture = () => DocsHideDialog(_blendSpaceEditor)
            });
            targets.Dialogs.Add(new DocsDialogCapture
            {
                Id = "dialog-navigation",
                EnsureVisible = DocsEnsureNavigation,
                AfterCapture = () => DocsHideDialog(_navigationDialog)
            });
            targets.Dialogs.Add(new DocsDialogCapture
            {
                Id = "dialog-terrain-tools",
                EnsureVisible = DocsEnsureTerrainTools,
                AfterCapture = () =>
                {
                    if (_terrainToolsWindow != null)
                    {
                        _terrainToolsWindow.IsVisible = false;
                        _terrainToolsWindow.IsEnabled = false;
                    }
                    SetEditorMode(EditorMode.Scene);
                }
            });
            targets.Dialogs.Add(new DocsDialogCapture
            {
                Id = "dialog-terrain-flat",
                EnsureVisible = DocsEnsureTerrainFlat,
                AfterCapture = () => DocsRemoveDialog(ref _docsTerrainFlat)
            });
            targets.Dialogs.Add(new DocsDialogCapture
            {
                Id = "dialog-terrain-heightmap",
                EnsureVisible = DocsEnsureTerrainHeightMap,
                AfterCapture = () => DocsRemoveDialog(ref _docsTerrainHeightMap)
            });
            targets.Dialogs.Add(new DocsDialogCapture
            {
                Id = "dialog-terrain-noise",
                EnsureVisible = DocsEnsureTerrainNoise,
                AfterCapture = () => DocsRemoveDialog(ref _docsTerrainNoise)
            });
            targets.Dialogs.Add(new DocsDialogCapture
            {
                Id = "dialog-internet-radio",
                EnsureVisible = DocsEnsureInternetRadio,
                AfterCapture = () => DocsHideDialog(_radioWindow)
            });
            targets.Dialogs.Add(new DocsDialogCapture
            {
                Id = "dialog-nes-player",
                EnsureVisible = DocsEnsureNesPlayer,
                AfterCapture = () => DocsHideDialog(_nesPlayerWindow)
            });
            targets.Dialogs.Add(new DocsDialogCapture
            {
                Id = "dialog-media-player",
                EnsureVisible = DocsEnsureMediaPlayer,
                AfterCapture = () => DocsHideDialog(_mediaPlayerWindow)
            });

            targets.PrepareSceneForDocs = () =>
            {
                // Tutorials capture iterates tutorial-shots.json itself.
                if (string.Equals(DocsCaptureSession.Options?.ToolId, "tutorials", StringComparison.OrdinalIgnoreCase))
                    return;
                SeedDocsDemoScene();
            };

            DocsCaptureSession.RegisterTargets(targets);
        }

        /// <summary>
        /// Populates a small grounded scene and selects a mesh so docs screenshots
        /// show hierarchy + filled Properties (not an empty inspector).
        /// </summary>
        private void SeedDocsDemoScene()
        {
            if (EditorGlobals.CurrentGraph == null)
                return;

            // Avoid stacking if capture is re-run into a dirty graph.
            bool alreadySeeded = EditorGlobals.CurrentGraph.Roots.Any(r =>
                string.Equals(r.Name, "Cube", StringComparison.OrdinalIgnoreCase)
                || string.Equals(r.Name, "DocsFloor", StringComparison.OrdinalIgnoreCase));
            if (alreadySeeded)
            {
                var existingCube = EditorGlobals.CurrentGraph.Roots.FirstOrDefault(r =>
                    string.Equals(r.Name, "Cube", StringComparison.OrdinalIgnoreCase));
                if (existingCube != null)
                {
                    EditorGlobals.PropertyTargetPinned = false;
                    EditorGlobals.SetSelection(existingCube, existingCube, false);
                }
                return;
            }

            Console.WriteLine("[DocsCapture] Seeding demo scene (floor, cube, sphere, light)...");

            var floor = PrefabGen.CreatePlane(8.0f);
            floor.Name = "DocsFloor";
            floor.LocalPosition = Vector3.Zero;
            floor.LocalScale = new Vector3(4f, 1f, 4f);
            EditorGlobals.CurrentGraph.AddRoot(floor);

            var cube = PrefabGen.CreateCube(1.0f);
            cube.Name = "Cube";
            cube.LocalPosition = new Vector3(0f, 0.5f, 0f);
            cube.AddTag("demo");
            EditorGlobals.CurrentGraph.AddRoot(cube);

            var sphere = PrefabGen.CreateSphere(0.5f);
            sphere.Name = "Sphere";
            sphere.LocalPosition = new Vector3(2.2f, 0.5f, -0.5f);
            EditorGlobals.CurrentGraph.AddRoot(sphere);

            var lightNode = new GraphNode { Name = "Point Light" };
            lightNode.LocalPosition = new Vector3(1.5f, 3.5f, 2.5f);
            var lightComp = lightNode.AddComponent<GameLight3D>();
            lightComp.Type = Light3DType.Point;
            lightComp.Intensity = 6.0f;
            lightComp.Range = 25.0f;
            lightComp.CastShadows = false;
            EditorGlobals.CurrentGraph.AddRoot(lightNode);

            _sceneViewWindow?.GameRenderer?.InvalidateCache();
            _sceneViewWindow?.GameRenderer?.Bake(EditorGlobals.CurrentGraph);

            EditorGlobals.PropertyTargetPinned = false;
            EditorGlobals.SetSelection(cube, cube, false);

            if (EditorGlobals.EditorCamera?.Owner != null)
            {
                // Place the editor camera so the demo meshes are framed in Scene View.
                EditorGlobals.EditorCamera.Owner.LocalPosition = new Vector3(4.5f, 3.2f, 5.5f);
                EditorGlobals.EditorCameraYaw = MathHelper.DegreesToRadians(35f);
                EditorGlobals.EditorCameraPitch = MathHelper.DegreesToRadians(-25f);
            }

            Console.WriteLine("[DocsCapture] Selected Cube for Properties panel.");
        }

        /// <summary>
        /// Seeds Orb Arena + custom V3D props for Tutorials screenshots.
        /// </summary>
        private void SeedTutorialsScene()
        {
            if (EditorGlobals.CurrentGraph == null)
                return;

            bool alreadySeeded = EditorGlobals.CurrentGraph.Roots.Any(r =>
                string.Equals(r.Name, "ArenaFloor", StringComparison.OrdinalIgnoreCase)
                || string.Equals(r.Name, "Player", StringComparison.OrdinalIgnoreCase));
            if (alreadySeeded)
            {
                var existingPlayer = EditorGlobals.CurrentGraph.Roots.FirstOrDefault(r =>
                    string.Equals(r.Name, "Player", StringComparison.OrdinalIgnoreCase));
                if (existingPlayer != null)
                {
                    EditorGlobals.PropertyTargetPinned = false;
                    EditorGlobals.SetSelection(existingPlayer, existingPlayer, false);
                }
                return;
            }

            Console.WriteLine("[DocsCapture] Seeding Tutorials Orb Arena scene...");

            var floor = PrefabGen.CreatePlane(10.0f);
            floor.Name = "ArenaFloor";
            floor.LocalPosition = Vector3.Zero;
            floor.LocalScale = new Vector3(5f, 1f, 5f);
            EditorGlobals.CurrentGraph.AddRoot(floor);

            var player = PrefabGen.CreateCube(0.9f);
            player.Name = "Player";
            player.LocalPosition = new Vector3(0f, 0.45f, 2.5f);
            player.AddTag("player");
            EditorGlobals.CurrentGraph.AddRoot(player);

            TryAddTutorialV3d("assets/tutorials/models/crystal.v3d", "CrystalA", new Vector3(-2.2f, 0f, -1.0f), "orb");
            TryAddTutorialV3d("assets/tutorials/models/crystal.v3d", "CrystalB", new Vector3(2.4f, 0f, -0.5f), "orb");
            TryAddTutorialV3d("assets/tutorials/models/prism.v3d", "Prism", new Vector3(0.2f, 0f, -2.5f), "orb");
            TryAddTutorialV3d("assets/tutorials/models/hazard_spike.v3d", "SpikeA", new Vector3(-1.2f, 0f, 1.0f), "hazard");
            TryAddTutorialV3d("assets/tutorials/models/hazard_spike.v3d", "SpikeB", new Vector3(1.6f, 0f, 0.2f), "hazard");

            var lightNode = new GraphNode { Name = "Arena Light" };
            lightNode.LocalPosition = new Vector3(2f, 5f, 3f);
            var lightComp = lightNode.AddComponent<GameLight3D>();
            lightComp.Type = Light3DType.Point;
            lightComp.Intensity = 8.0f;
            lightComp.Range = 35.0f;
            lightComp.CastShadows = false;
            EditorGlobals.CurrentGraph.AddRoot(lightNode);

            _sceneViewWindow?.GameRenderer?.InvalidateCache();
            _sceneViewWindow?.GameRenderer?.Bake(EditorGlobals.CurrentGraph);

            EditorGlobals.PropertyTargetPinned = false;
            EditorGlobals.SetSelection(player, player, false);

            if (EditorGlobals.EditorCamera?.Owner != null)
            {
                EditorGlobals.EditorCamera.Owner.LocalPosition = new Vector3(6.5f, 4.5f, 7.5f);
                EditorGlobals.EditorCameraYaw = MathHelper.DegreesToRadians(40f);
                EditorGlobals.EditorCameraPitch = MathHelper.DegreesToRadians(-28f);
            }

            Console.WriteLine("[DocsCapture] Tutorials arena seeded; Player selected.");
        }

        private void TryAddTutorialV3d(string relativePath, string name, Vector3 position, string tag)
        {
            if (EditorGlobals.CurrentGraph == null)
                return;

            try
            {
                var loaded = ResourceManager.LoadV3d(relativePath);
                GraphNode? root = loaded?.PrimaryNode ?? loaded?.Roots.FirstOrDefault();
                if (root == null)
                {
                    Console.WriteLine($"[DocsCapture] V3D missing or empty: {relativePath}");
                    return;
                }

                // Primary may already be in Roots; clone identity onto graph once.
                root.Name = name;
                root.LocalPosition = position;
                root.AddTag(tag);
                if (!EditorGlobals.CurrentGraph.Roots.Contains(root))
                    EditorGlobals.CurrentGraph.AddRoot(root);
                foreach (var extra in loaded!.Roots)
                {
                    if (!ReferenceEquals(extra, root) && !EditorGlobals.CurrentGraph.Roots.Contains(extra))
                        EditorGlobals.CurrentGraph.AddRoot(extra);
                }
                Console.WriteLine($"[DocsCapture] Added V3D '{name}' from {relativePath}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DocsCapture] V3D load failed ({relativePath}): {ex.Message}");
            }
        }

        private ITerrainFlatDialog? _docsTerrainFlat;
        private ITerrainHeightMapDialog? _docsTerrainHeightMap;
        private ITerrainNoiseDialog? _docsTerrainNoise;

        private void DocsRemoveDialog<T>(ref T? window) where T : IWindow
        {
            if (window == null) return;
            window.IsVisible = false;
            window.IsEnabled = false;
            UI.RemoveControl(window);
            window = null;
        }

        private static void DocsHideDialog(IWindow? window)
        {
            if (window == null) return;
            window.IsVisible = false;
            window.IsEnabled = false;
        }

        private IWindow? DocsEnsureRenderSettings()
        {
            OpenSettings(SettingsPage.Render, toggle: false);
            return _settingsWindow;
        }

        private IWindow? DocsEnsureLightmapper()
        {
            if (_lightmapperDialog == null)
            {
                _lightmapperDialog = new ILightmapperDialog();
                _lightmapperDialog.Position = new Vector2(Window.ClientSize.X / 2f - 150f, Window.ClientSize.Y / 2f - 100f);
                UI.AddControl(_lightmapperDialog);
            }
            _lightmapperDialog.IsVisible = true;
            _lightmapperDialog.IsEnabled = true;
            return _lightmapperDialog;
        }

        private IWindow? DocsEnsureCsgTools()
        {
            if (_csgToolsDialog == null)
            {
                _csgToolsDialog = new ICSGToolsDialog();
                _csgToolsDialog.Position = new Vector2(Window.ClientSize.X / 2f - 235f, Window.ClientSize.Y / 2f - 145f);
                UI.AddControl(_csgToolsDialog);
            }
            _csgToolsDialog.IsVisible = true;
            _csgToolsDialog.IsEnabled = true;
            return _csgToolsDialog;
        }

        private IWindow? DocsEnsureBlendSpace()
        {
            if (_blendSpaceEditor == null)
            {
                _blendSpaceEditor = new IBlendSpaceEditor();
                _blendSpaceEditor.Position = new Vector2(Window.ClientSize.X / 2f - 480f, Window.ClientSize.Y / 2f - 320f);
                _blendSpaceEditor.ShowCloseButton = true;
                UI.AddControl(_blendSpaceEditor);
            }
            _blendSpaceEditor.IsVisible = true;
            _blendSpaceEditor.IsEnabled = true;
            return _blendSpaceEditor;
        }

        private IWindow? DocsEnsureNavigation()
        {
            if (_navigationDialog == null)
            {
                _navigationDialog = new INavigationDialog();
                _navigationDialog.Position = new Vector2(Window.ClientSize.X / 2f - 245f, Window.ClientSize.Y / 2f - 210f);
                UI.AddControl(_navigationDialog);
            }
            _navigationDialog.IsVisible = true;
            _navigationDialog.IsEnabled = true;
            return _navigationDialog;
        }

        private IWindow? DocsEnsureTerrainTools()
        {
            EnsureTerrainToolsWindow();
            if (_terrainToolsWindow == null) return null;
            _terrainToolsWindow.IsVisible = true;
            _terrainToolsWindow.IsEnabled = true;
            SetEditorMode(EditorMode.Terrain);
            return _terrainToolsWindow;
        }

        private IWindow? DocsEnsureTerrainFlat()
        {
            if (_docsTerrainFlat == null)
            {
                _docsTerrainFlat = new ITerrainFlatDialog();
                _docsTerrainFlat.Position = new Vector2(
                    Window.ClientSize.X / 2f - _docsTerrainFlat.Size.X / 2f,
                    Window.ClientSize.Y / 2f - _docsTerrainFlat.Size.Y / 2f);
                UI.AddControl(_docsTerrainFlat);
            }
            _docsTerrainFlat.IsVisible = true;
            _docsTerrainFlat.IsEnabled = true;
            return _docsTerrainFlat;
        }

        private IWindow? DocsEnsureTerrainHeightMap()
        {
            if (_docsTerrainHeightMap == null)
            {
                _docsTerrainHeightMap = new ITerrainHeightMapDialog();
                _docsTerrainHeightMap.Position = new Vector2(
                    Window.ClientSize.X / 2f - _docsTerrainHeightMap.Size.X / 2f,
                    Window.ClientSize.Y / 2f - _docsTerrainHeightMap.Size.Y / 2f);
                UI.AddControl(_docsTerrainHeightMap);
            }
            _docsTerrainHeightMap.IsVisible = true;
            _docsTerrainHeightMap.IsEnabled = true;
            return _docsTerrainHeightMap;
        }

        private IWindow? DocsEnsureTerrainNoise()
        {
            if (_docsTerrainNoise == null)
            {
                _docsTerrainNoise = new ITerrainNoiseDialog();
                _docsTerrainNoise.Position = new Vector2(
                    Window.ClientSize.X / 2f - _docsTerrainNoise.Size.X / 2f,
                    Window.ClientSize.Y / 2f - _docsTerrainNoise.Size.Y / 2f);
                UI.AddControl(_docsTerrainNoise);
            }
            _docsTerrainNoise.IsVisible = true;
            _docsTerrainNoise.IsEnabled = true;
            return _docsTerrainNoise;
        }

        private IWindow? DocsEnsureInternetRadio()
        {
            if (_radioWindow == null)
                _radioWindow = new IInternetRadioWindow();
            ShowWindow(_radioWindow);
            return _radioWindow;
        }

        private IWindow? DocsEnsureNesPlayer()
        {
            if (_nesPlayerWindow == null)
                _nesPlayerWindow = new INesPlayerWindow();
            ShowWindow(_nesPlayerWindow);
            return _nesPlayerWindow;
        }

        private IWindow? DocsEnsureMediaPlayer()
        {
            if (_mediaPlayerWindow == null)
                _mediaPlayerWindow = new IMediaPlayerWindow();
            ShowWindow(_mediaPlayerWindow);
            return _mediaPlayerWindow;
        }

        private void ShowWindow(Vivid3D.UI.IWindow? window)
        {
            if (window == null) return;

            window.IsVisible = true;
            window.IsEnabled = true;
            
            if (window.Parent == null && !UI.Roots.Contains(window) && !UI.EditorRoots.Contains(window))
            {
                Vivid3D.UI.GameUI.EnsureFullyUndocked(window);
                window.IsVisible = true;
                window.IsEnabled = true;
                window.Size = window.DefaultSize;
                if (Window != null)
                {
                    window.Position = new Vector2(
                        (Window.ClientSize.X - window.Size.X) / 2f,
                        (Window.ClientSize.Y - window.Size.Y) / 2f
                    );
                }
                UI.AddControl(window);
            }
            else
            {
                var parent = window.Parent;
                var bottom = ResolveBottomTabGroup();
                if (bottom != null && bottom.Windows.Contains(window))
                {
                    int index = bottom.Windows.IndexOf(window);
                    if (index >= 0)
                        bottom.ActiveTabIndex = index;
                    if (bottom.IsPinned(window))
                        PeekBottomTab(null);
                    else
                        PeekBottomTab(window);
                    return;
                }

                if (parent is Vivid3D.UI.EditorTabGroup tabGroup)
                {
                    int index = tabGroup.Windows.IndexOf(window);
                    if (index >= 0)
                    {
                        if (tabGroup.AutoHideBottom)
                        {
                            tabGroup.ActiveTabIndex = index;
                            if (tabGroup.IsPinned(window))
                                PeekBottomTab(null);
                            else
                                PeekBottomTab(window);
                        }
                        else
                        {
                            tabGroup.ActiveTabIndex = index;
                        }
                    }
                }
                else if (parent is Vivid3D.UI.IWindow hostWindow)
                {
                    int index = hostWindow.DockedEntries.IndexOf(window);
                    if (index >= 0)
                    {
                        hostWindow.ActiveDockIndex = index;
                    }
                }
                else
                {
                    // Already floating — raise above other tools (Quest / Event / plugins).
                    BringFloatingRootToFront(window);
                }
            }
        }

        private void ToggleContentDrawer()
        {
            PeekBottomTab(_contentBrowser);
        }

        private void PeekBottomTab(IWindow? window)
        {
            var bottom = ResolveBottomTabGroup();
            if (_contentDrawer == null || UI == null)
                return;

            if (window == null)
            {
                if (_contentDrawer.IsOpen)
                    _contentDrawer.Close();
                return;
            }

            if (bottom != null && bottom.IsPinned(window))
            {
                int idx = bottom.Windows.IndexOf(window);
                if (idx >= 0)
                    bottom.ActiveTabIndex = idx;
                if (_contentDrawer.IsOpen)
                    _contentDrawer.Close();
                return;
            }

            if (_contentDrawer.IsOpen && _contentDrawer.Hosted == window)
            {
                _contentDrawer.Close();
                return;
            }

            if (_contentDrawer.Hosted != null && _contentDrawer.Hosted != window)
            {
                var prev = _contentDrawer.Hosted;
                _contentDrawer.Detach();
                bottom?.ReclaimFromPeek(prev);
            }

            bottom?.ReleaseChildForPeek(window);
            if (bottom != null)
            {
                int idx = bottom.Windows.IndexOf(window);
                if (idx >= 0)
                    bottom.ActiveTabIndex = idx;
            }

            _contentDrawer.Attach(window);
            _contentDrawer.Open();
            SyncContentChip();
        }

        private void OnBottomDrawerClosed()
        {
            var hosted = _contentDrawer?.Hosted;
            _contentDrawer?.Detach();
            if (hosted != null)
                ResolveBottomTabGroup()?.ReclaimFromPeek(hosted);
            SyncContentChip();
        }

        private void OnBottomPinChanged()
        {
            var hosted = _contentDrawer?.Hosted;
            if (hosted != null)
            {
                _contentDrawer?.Detach();
                _contentDrawer?.CloseImmediate();
                ResolveBottomTabGroup()?.ReclaimFromPeek(hosted);
            }
            BeginBottomPinnedHeightAnim();
            SyncContentChip();
        }

        private void CancelBottomPinnedHeightAnim()
        {
            _bottomHeightAnimating = false;
            ISplitter.LayoutAnimating = false;
        }

        private static float MeasureControl2Height(ISplitter split)
        {
            if (split.Control2 != null && split.Control2.Size.Y > 0.5f)
                return split.Control2.Size.Y;
            if (split.Control2FixedHeight is float fh)
                return fh;
            return EditorTabGroup.TabBarHeight;
        }

        private float TargetPinnedControl2Height(ISplitter split)
        {
            float total = Math.Max(1f, split.Size.Y);
            float sp = _bottomPinnedSplit > 0.05f && _bottomPinnedSplit < 0.98f ? _bottomPinnedSplit : 0.70f;
            const float pane = 6f;
            return Math.Max(EditorTabGroup.TabBarHeight + 48f, total * (1f - sp) - pane);
        }

        private void BeginBottomPinnedHeightAnim()
        {
            var bottom = ResolveBottomTabGroup();
            if (bottom == null || _dockManager == null)
                return;

            if (bottom.Parent is not ISplitter split || split.Control2 != bottom)
            {
                ApplyBottomPinnedLayout();
                return;
            }

            bool wantPinned = bottom.HasPinned;
            if (!wantPinned && split.Control2FixedHeight == null)
                _bottomPinnedSplit = split.SplitPoint;

            float from = MeasureControl2Height(split);
            float to = wantPinned ? TargetPinnedControl2Height(split) : EditorTabGroup.TabBarHeight;

            if (!UIAnim.Enabled || Math.Abs(from - to) < 0.5f)
            {
                ApplyBottomPinnedLayout();
                return;
            }

            _bottomHeightAnimating = true;
            _bottomAnimTargetH = to;
            ISplitter.LayoutAnimating = true;
            split.MinChildSize = 24f;
            split.Control2FixedHeight = from;
            _dockManager.FlagLayoutDirty();
        }

        private void TickBottomPinnedHeightAnim(float dt)
        {
            if (!_bottomHeightAnimating)
                return;

            var bottom = ResolveBottomTabGroup();
            if (bottom?.Parent is not ISplitter split || split.Control2 != bottom)
            {
                CancelBottomPinnedHeightAnim();
                ApplyBottomPinnedLayout();
                return;
            }

            float cur = split.Control2FixedHeight ?? MeasureControl2Height(split);
            float next = UIAnim.Approach(cur, _bottomAnimTargetH, dt, UIAnim.Medium);
            if (Math.Abs(next - _bottomAnimTargetH) < 0.5f)
            {
                split.Control2FixedHeight = _bottomAnimTargetH;
                FinishBottomPinnedHeightAnim();
                return;
            }

            split.Control2FixedHeight = next;
        }

        private void FinishBottomPinnedHeightAnim()
        {
            _bottomHeightAnimating = false;
            // Keep LayoutAnimating through the final SplitPoint / fixed-height swap
            // so Scene View stretch-blits until the dock settles.
            ApplyBottomPinnedLayoutCore();
            ISplitter.LayoutAnimating = false;
        }

        private void ApplyBottomPinnedLayout()
        {
            CancelBottomPinnedHeightAnim();
            ApplyBottomPinnedLayoutCore();
        }

        private void ApplyBottomPinnedLayoutCore()
        {
            var bottom = ResolveBottomTabGroup();
            if (bottom == null || _dockManager == null)
                return;

            ISplitter? split = bottom.Parent as ISplitter;
            if (split == null || split.Control2 != bottom)
                return;

            split.MinChildSize = 24f;
            if (bottom.HasPinned)
            {
                if (split.Control2FixedHeight != null)
                    split.Control2FixedHeight = null;
                float sp = _bottomPinnedSplit > 0.05f && _bottomPinnedSplit < 0.98f ? _bottomPinnedSplit : 0.70f;
                split.SplitPoint = sp;
            }
            else
            {
                if (split.Control2FixedHeight == null)
                    _bottomPinnedSplit = split.SplitPoint;
                split.Control2FixedHeight = EditorTabGroup.TabBarHeight;
            }
            _dockManager.FlagLayoutDirty();
        }

        /// <summary>
        /// Layout restore used to construct a second Content Browser / Console and then
        /// add the live ones as well. Keep the editor's instance of each.
        /// </summary>
        private static void CollapseToCanonical(EditorTabGroup group, IWindow? canonical)
        {
            if (canonical == null)
                return;
            Type type = canonical.GetType();
            foreach (var extra in group.Windows.Where(w => w.GetType() == type && !ReferenceEquals(w, canonical)).ToList())
            {
                group.RemoveWindow(extra);
                extra.IsVisible = false;
                extra.IsEnabled = false;
            }
        }

        private void ConfigureBottomAutoHide()
        {
            var bottom = ResolveBottomTabGroup();
            if (bottom == null)
                return;

            _bottomTabGroup = bottom;
            bottom.AutoHideBottom = true;
            bottom.PeekRequested = PeekBottomTab;
            bottom.PinChanged = OnBottomPinChanged;

            CollapseToCanonical(bottom, _contentBrowser);
            CollapseToCanonical(bottom, _consoleWindow);

            if (_contentBrowser != null && !bottom.Windows.Contains(_contentBrowser))
                bottom.AddWindow(_contentBrowser, activate: false);
            if (_consoleWindow != null && !bottom.Windows.Contains(_consoleWindow))
                bottom.AddWindow(_consoleWindow, activate: false);

            ApplyBottomPinnedLayout();
        }

        private void SyncContentChip()
        {
            if (_statusBar == null)
                return;
            _statusBar.ContentDrawerOpen = _contentDrawer != null && _contentDrawer.IsOpen
                && _contentDrawer.Hosted == _contentBrowser;
        }

        /// <summary>
        /// Move a floating root to the end of Roots/EditorRoots so it paints and receives input on top.
        /// </summary>
        private void BringFloatingRootToFront(Vivid3D.UI.IWindow window)
        {
            if (window == null || UI == null)
                return;

            if (UI.Roots.Contains(window))
            {
                UI.Roots.Remove(window);
                UI.Roots.Add(window);
            }
            else if (UI.EditorRoots.Contains(window))
            {
                UI.EditorRoots.Remove(window);
                UI.EditorRoots.Add(window);
            }

            window.IsVisible = true;
            window.IsEnabled = true;
            window.ExternalOverlayHost = null;
        }

        private void LoadEditorPlugins()
        {
            if (_mainMenu == null)
                return;

            _editorPluginManager ??= new EditorPluginManager();
            _editorPluginManager.DiscoverPlugins();
            _editorPluginManager.RegisterMenuItems(_mainMenu, ShowWindow);

            var resonance = VirtualEngine.Resonance.ResonanceSession.Current;
            resonance.Reloaded -= OnResonanceEditorModsReloaded;
            resonance.Reloaded += OnResonanceEditorModsReloaded;
        }

        /// <summary>
        /// Rediscover project <see cref="CameraOverload"/> classes and show/hide the toolbar drop-down
        /// ("Normal" + one entry per overload). Keeps the active overload across script recompiles.
        /// </summary>
        private void RefreshCameraOverloads()
        {
            if (_toolBar == null)
                return;

            string? activeType = _sceneViewWindow?.ActiveCameraOverload?.GetType().FullName;
            _sceneViewWindow?.SetCameraOverload(null);

            _cameraOverloads = CameraOverload.Discover(Vivid3D.Scripting.ScriptManager.Instance.CurrentAssembly);

            if (_cameraOverloads.Count == 0)
            {
                if (_overloadGroupAttached && _overloadGroup != null)
                {
                    _toolBar.RemoveChild(_overloadGroup);
                    if (_overloadDivider != null)
                        _toolBar.RemoveChild(_overloadDivider);
                    _overloadGroupAttached = false;
                    _toolBar.Relayout();
                }
                return;
            }

            if (_overloadGroup == null)
            {
                _overloadGroup = new ToolCluster(Loc.T("Overload"));
                _overloadDivider = new ToolDivider();
                _overloadSelector = new ISelector
                {
                    Label = Loc.T("Camera"),
                    Icon = ProceduralIcons.Camera128,
                    Size = new Vector2(200, 24),
                    Tooltip = Loc.T("Camera overload: replaces the editor camera movement (Normal = default fly camera)")
                };
                _overloadSelector.OnSelectedIndexChanged = idx =>
                {
                    CameraOverload? o = idx >= 1 && idx <= _cameraOverloads.Count ? _cameraOverloads[idx - 1] : null;
                    _sceneViewWindow?.SetCameraOverload(o);
                };
                _overloadGroup.AddControl(_overloadSelector);
            }

            var items = new List<string> { "Normal" };
            foreach (var o in _cameraOverloads)
                items.Add(o.DisplayName);
            _overloadSelector!.Items = items;

            int sel = 0;
            if (activeType != null)
            {
                int i = _cameraOverloads.FindIndex(o => o.GetType().FullName == activeType);
                if (i >= 0)
                    sel = i + 1;
            }
            _overloadSelector.SelectedIndex = sel;

            if (!_overloadGroupAttached)
            {
                _toolBar.AddTool(_overloadDivider!, row: 1);
                _toolBar.AddTool(_overloadGroup, row: 1);
                _overloadGroupAttached = true;
            }
            else
            {
                _toolBar.Relayout();
            }

            if (sel > 0)
                _sceneViewWindow?.SetCameraOverload(_cameraOverloads[sel - 1]);
        }

        /// <summary>Select the overload saved in a scene (full type name); null or unknown = Normal.</summary>
        private void ApplySceneCameraOverload(string? typeName)
        {
            if (_overloadSelector == null || _cameraOverloads.Count == 0)
            {
                // Project has no overloads: stay Normal but remember the scene's choice for re-save.
                Vivid3D.Core.SceneSerializer.CurrentEditorCameraOverload = typeName;
                return;
            }

            int i = typeName == null ? -1 : _cameraOverloads.FindIndex(o => o.GetType().FullName == typeName);
            _overloadSelector.SelectedIndex = i + 1;
            _sceneViewWindow?.SetCameraOverload(i >= 0 ? _cameraOverloads[i] : null);
            Vivid3D.Core.SceneSerializer.CurrentEditorCameraOverload = i >= 0 ? typeName : null;
        }

        private void OnResonanceEditorModsReloaded()
        {
            if (_mainMenu == null || _editorPluginManager == null)
                return;
            _editorPluginManager.Refresh(_mainMenu, ShowWindow);
        }

        private void SetupChrome()
        {
            // --- Main Menu ---
            var fileMenu = new IVerticalMenu();
            _fileMenu = fileMenu;
            fileMenu.AddItem(new IMenuItem { Text = Loc.T("New 3D Scene"), Icon = ProceduralIcons.New, OnClick = () => ConfirmIfUnsaved(NewScene) });
            fileMenu.AddItem(new IMenuItem { Text = Loc.T("Open 3D Scene"), Icon = ProceduralIcons.Load, OnClick = () => ConfirmIfUnsaved(LoadScene) });

            var recentMenu = new IVerticalMenu();
            recentMenu.OnOpening = () => RebuildRecentScenesMenu(recentMenu);
            fileMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Load Recent"),
                Icon = ProceduralIcons.Load,
                SubMenu = recentMenu
            });

            var recoveryMenu = new IVerticalMenu();
            recoveryMenu.OnOpening = () => RebuildRecoveryScenesMenu(recoveryMenu);
            _recoverySceneMenuItem = new IMenuItem
            {
                Text = Loc.T("Recovery Scene"),
                Icon = ProceduralIcons.Load,
                SubMenu = recoveryMenu
            };
            fileMenu.OnOpening = RefreshRecoverySceneMenuVisibility;

            fileMenu.AddItem(new IMenuItem { Text = Loc.T("Save 3D Scene"), Icon = ProceduralIcons.Save, OnClick = () => SaveScene(), ShortcutText = "Ctrl+S" });
            fileMenu.AddItem(new IMenuItem { Text = Loc.T("Save 3D Scene As..."), Icon = ProceduralIcons.Save, OnClick = () => SaveSceneAs() });
            fileMenu.AddItem(new IMenuItem { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem { Text = Loc.T("Exit Editor"), Icon = ProceduralIcons.Exit, OnClick = () => ConfirmIfUnsaved(ExitEditor) });
            var fileTab = new IMenuItem(Loc.T("File"), null) { SubMenu = fileMenu };

            var editMenu = new IVerticalMenu();
            editMenu.AddItem(new IMenuItem { Text = Loc.T("Undo"), OnClick = () => HistoryManager.Undo(), ShortcutText = "Ctrl+Z" });
            editMenu.AddItem(new IMenuItem { Text = Loc.T("Redo"), OnClick = () => HistoryManager.Redo(), ShortcutText = "Ctrl+Y" });
            editMenu.AddItem(new IMenuItem { IsSeparator = true });
            editMenu.AddItem(new IMenuItem { Text = Loc.T("Cut"), OnClick = () => { EditorNodeCommands.CopySelectedNode(); EditorNodeCommands.DeleteSelectedNode(); }, ShortcutText = "Ctrl+X" });
            editMenu.AddItem(new IMenuItem { Text = Loc.T("Copy"), OnClick = () => EditorNodeCommands.CopySelectedNode(), ShortcutText = "Ctrl+C" });
            editMenu.AddItem(new IMenuItem { Text = Loc.T("Paste"), OnClick = () => EditorNodeCommands.PasteNode(), ShortcutText = "Ctrl+V" });
            editMenu.AddItem(new IMenuItem { Text = Loc.T("Duplicate"), OnClick = () => EditorNodeCommands.DuplicateSelectedNode(), ShortcutText = "Ctrl+D" });
            editMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Merge Selected Nodes"),
                OnClick = () => EditorNodeCommands.MergeSelectedNodes()
            });
            editMenu.AddItem(new IMenuItem { IsSeparator = true });
            editMenu.AddItem(new IMenuItem { Text = Loc.T("Delete"), OnClick = () => EditorNodeCommands.DeleteSelectedNode(), ShortcutText = "Del" });
            editMenu.AddItem(new IMenuItem { IsSeparator = true });
            editMenu.AddItem(new IMenuItem { Text = Loc.T("Clear notes"), OnClick = () => SceneNotes.ClearWithUndo() });
            var editTab = new IMenuItem(Loc.T("Edit"), null) { SubMenu = editMenu };

            // --- Windows Menu ---
            var windowsMenu = new IVerticalMenu();
            windowsMenu.AddItem(new IMenuItem { Text = Loc.T("Scene View"),        Icon = ProceduralIcons.SceneView,  Tooltip = Loc.T("Show Scene View"),        OnClick = () => ShowWindow(_sceneViewWindow) });
            windowsMenu.AddItem(new IMenuItem { Text = Loc.T("Scene Graph"),       Icon = ProceduralIcons.SceneGraph, Tooltip = Loc.T("Show Scene Graph"),       OnClick = () => ShowWindow(_sceneGraphWindow) });
            windowsMenu.AddItem(new IMenuItem { Text = Loc.T("Mesh Editor"), Icon = ProceduralIcons.Window, Tooltip = Loc.T("Show Mesh Editor"), OnClick = () =>
            {
                if (EditorGlobals.CurrentEditorMode != EditorMode.MeshEdit)
                    SetEditorMode(EditorMode.MeshEdit);
                ShowWindow(_propertiesWindow);
            }});
            windowsMenu.AddItem(new IMenuItem { Text = Loc.T("Content Browser"),   Icon = ProceduralIcons.Window,     Tooltip = Loc.T("Content drawer (Ctrl+Space); double-click tab to dock"),   OnClick = ToggleContentDrawer });
            windowsMenu.AddItem(new IMenuItem { Text = Loc.T("Console Output"),    Icon = ProceduralIcons.Window,     Tooltip = Loc.T("Console drawer; double-click tab to dock"),    OnClick = () => ShowWindow(_consoleWindow) });
            var windowsTab = new IMenuItem(Loc.T("Windows"), null) { SubMenu = windowsMenu };

            var viewMenu = new IVerticalMenu();
            viewMenu.OnOpening = () =>
            {
                // Refresh checks from Scene View render dropdown / editor_config.
                foreach (var item in viewMenu.Children.OfType<IMenuItem>())
                {
                    if (item.Text == Loc.T("Show Grid"))
                        item.IsChecked = EditorGlobals.ShowViewportGrid;
                    else if (item.Text == Loc.T("Cameras"))
                        item.IsChecked = EditorGlobals.ShowViewportCameraIcons;
                    else if (item.Text == Loc.T("Lights"))
                        item.IsChecked = EditorGlobals.ShowViewportLightIcons;
                    else if (item.Text == Loc.T("Sounds"))
                        item.IsChecked = EditorGlobals.ShowViewportSoundIcons;
                    else if (item.Text == Loc.T("Empty Nodes"))
                        item.IsChecked = EditorGlobals.ShowViewportEmptyNodeIcons;
                    else if (item.Text == Loc.T("Particle FX"))
                        item.IsChecked = EditorGlobals.ShowViewportParticleFxIcons;
                    else if (item.Text == Loc.T("FPS / VRAM"))
                        item.IsChecked = EditorGlobals.ShowViewportFpsOverlay;
                }
            };
            viewMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Show Grid"),
                IsCheckable = true,
                IsChecked = EditorGlobals.ShowViewportGrid,
                OnToggle = val =>
                {
                    EditorGlobals.ShowViewportGrid = val;
                    EditorGlobals.SaveEditorConfig();
                    _sceneViewWindow?.RequestViewportRefresh();
                }
            });
            viewMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("FPS / VRAM"),
                IsCheckable = true,
                IsChecked = EditorGlobals.ShowViewportFpsOverlay,
                OnToggle = val =>
                {
                    EditorGlobals.ShowViewportFpsOverlay = val;
                    EditorGlobals.SaveEditorConfig();
                    _sceneViewWindow?.RequestViewportRefresh();
                }
            });
            viewMenu.AddSeparator();
            viewMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Cameras"),
                Icon = ProceduralIcons.Camera128,
                IsCheckable = true,
                IsChecked = EditorGlobals.ShowViewportCameraIcons,
                OnToggle = v =>
                {
                    EditorGlobals.ShowViewportCameraIcons = v;
                    EditorGlobals.SaveEditorConfig();
                    _sceneViewWindow?.RequestViewportRefresh();
                }
            });
            viewMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Lights"),
                Icon = ProceduralIcons.Light128,
                IsCheckable = true,
                IsChecked = EditorGlobals.ShowViewportLightIcons,
                OnToggle = v =>
                {
                    EditorGlobals.ShowViewportLightIcons = v;
                    EditorGlobals.SaveEditorConfig();
                    _sceneViewWindow?.RequestViewportRefresh();
                }
            });
            viewMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Sounds"),
                Icon = ProceduralIcons.Audio128,
                IsCheckable = true,
                IsChecked = EditorGlobals.ShowViewportSoundIcons,
                OnToggle = v =>
                {
                    EditorGlobals.ShowViewportSoundIcons = v;
                    EditorGlobals.SaveEditorConfig();
                    _sceneViewWindow?.RequestViewportRefresh();
                }
            });
            viewMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Empty Nodes"),
                Icon = ProceduralIcons.Node128,
                IsCheckable = true,
                IsChecked = EditorGlobals.ShowViewportEmptyNodeIcons,
                OnToggle = v =>
                {
                    EditorGlobals.ShowViewportEmptyNodeIcons = v;
                    EditorGlobals.SaveEditorConfig();
                    _sceneViewWindow?.RequestViewportRefresh();
                }
            });
            viewMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Particle FX"),
                Icon = ProceduralIcons.PFX32,
                IsCheckable = true,
                IsChecked = EditorGlobals.ShowViewportParticleFxIcons,
                OnToggle = v =>
                {
                    EditorGlobals.ShowViewportParticleFxIcons = v;
                    EditorGlobals.SaveEditorConfig();
                    _sceneViewWindow?.RequestViewportRefresh();
                }
            });
            var viewTab = new IMenuItem(Loc.T("View"), null) { SubMenu = viewMenu };

            var renderMenu = new IVerticalMenu();
            _renderWireframeItem = new IMenuItem
            {
                Text = Loc.T("Wireframe"),
                IsCheckable = true,
                IsChecked = EditorGlobals.ViewportRenderMode == ViewportRenderMode.Wireframe,
                OnToggle = _ => SetViewportRenderMode(ViewportRenderMode.Wireframe)
            };
            _renderShadedItem = new IMenuItem
            {
                Text = Loc.T("Shaded"),
                IsCheckable = true,
                IsChecked = EditorGlobals.ViewportRenderMode == ViewportRenderMode.Shaded,
                OnToggle = _ => SetViewportRenderMode(ViewportRenderMode.Shaded)
            };
            _renderTexturedItem = new IMenuItem
            {
                Text = Loc.T("Textured + Lit"),
                IsCheckable = true,
                IsChecked = EditorGlobals.ViewportRenderMode == ViewportRenderMode.TexturedLit,
                OnToggle = _ => SetViewportRenderMode(ViewportRenderMode.TexturedLit)
            };
            _renderNormalCheckItem = new IMenuItem
            {
                Text = Loc.T("Normal check"),
                IsCheckable = true,
                IsChecked = EditorGlobals.ViewportRenderMode == ViewportRenderMode.NormalCheck,
                OnToggle = _ => SetViewportRenderMode(ViewportRenderMode.NormalCheck)
            };
            renderMenu.AddItem(_renderWireframeItem);
            renderMenu.AddItem(_renderShadedItem);
            renderMenu.AddItem(_renderTexturedItem);
            renderMenu.AddItem(_renderNormalCheckItem);
            var renderTab = new IMenuItem(Loc.T("Render"), null) { SubMenu = renderMenu };

            // --- Tools Menu ---
            var toolsMenu = new IVerticalMenu();
            toolsMenu.AddItem(new IMenuItem { Text = Loc.T("Settings"), Icon = ProceduralIcons.Settings, OnClick = () => OpenSettings(SettingsPage.Render) });
            toolsMenu.AddItem(new IMenuItem { IsSeparator = true });
            toolsMenu.AddItem(new IMenuItem { Text = Loc.T("Lightmapper"), Icon = ProceduralIcons.Lightmapper, OnClick = () => OpenLightmapper() });
            toolsMenu.AddItem(new IMenuItem { Text = Loc.T("CSG Tools"), Icon = ProceduralIcons.Node, OnClick = () => OpenCsgTools() });
            toolsMenu.AddItem(new IMenuItem { Text = Loc.T("Scene Optimizer"), Icon = ProceduralIcons.Settings, OnClick = () => OpenSceneOptimizer() });
            toolsMenu.AddItem(new IMenuItem { Text = Loc.T("Blend Space Editor"), Icon = ProceduralIcons.Cinematic, OnClick = () => OpenBlendSpaceEditor() });
            toolsMenu.AddItem(new IMenuItem { Text = Loc.T("Navigation"), Icon = ProceduralIcons.Physics, OnClick = () => OpenNavigation() });
            toolsMenu.AddItem(new IMenuItem { Text = Loc.T("Physics"), Icon = ProceduralIcons.Physics, OnClick = () => OpenPhysics() });
            toolsMenu.AddItem(new IMenuItem { IsSeparator = true });
            toolsMenu.AddItem(new IMenuItem { Text = Loc.T("Terrain Tools"), Icon = ProceduralIcons.Node, OnClick = () => OpenTerrainTools() });
            toolsMenu.AddItem(new IMenuItem { Text = Loc.T("Decal Editor"), Icon = ProceduralIcons.Node, OnClick = () => OpenDecalEditor() });
            toolsMenu.AddItem(new IMenuItem { IsSeparator = true });
            toolsMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Capture Perf Sample (5s)"),
                Icon = ProceduralIcons.Settings,
                ShortcutText = "F8",
                Tooltip = Loc.T("Record FPS + GC rates for 5 seconds into editor_perf_sample.txt (F8 also works in fullscreen Play)"),
                OnClick = () => StartEditorPerfSample()
            });
            toolsMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Capture Profiler Baseline (5s)"),
                Icon = ProceduralIcons.Settings,
                ShortcutText = "F9",
                Tooltip = Loc.T("Record CPU frame breakdown for 5 seconds into editor_profiler_sample.txt (F9 also works in fullscreen Play)"),
                OnClick = () => StartEditorProfilerCapture()
            });
            var toolsTab = new IMenuItem(Loc.T("Tools"), null) { SubMenu = toolsMenu };

            // --- Editors Menu ---
            var editorsMenu = new IVerticalMenu();
            editorsMenu.AddItem(new IMenuItem { Text = Loc.T("Conversation Editor"), Icon = ProceduralIcons.Conversation, Tooltip = Loc.T("Open the Conversation Editor tool"), OnClick = () => OpenConversationEditor() });
            editorsMenu.AddItem(new IMenuItem { Text = Loc.T("Event Editor"), Icon = ProceduralIcons.Event, Tooltip = Loc.T("Open the Event Editor tool"), OnClick = () => OpenEventEditor() });
            editorsMenu.AddItem(new IMenuItem { Text = Loc.T("State Editor"), Icon = ProceduralIcons.LogicGraph32, Tooltip = Loc.T("Hierarchical AI state machines (.stm)"), OnClick = () => OpenStateEditor() });
            editorsMenu.AddItem(new IMenuItem { Text = Loc.T("Cinematic Editor"), Icon = ProceduralIcons.Cinematic, Tooltip = Loc.T("Open the Cinematic Editor tool"), OnClick = () => OpenCinematicEditor() });
            var editorsTab = new IMenuItem(Loc.T("Editors"), null) { SubMenu = editorsMenu };

            // --- Create Menu ---
            var createMenu = new IVerticalMenu();
            createMenu.AddItem(new IMenuItem { Text = Loc.T("Transform Node"), Icon = ProceduralIcons.Node, OnClick = () => CreateTransformNode() });
            createMenu.AddItem(new IMenuItem { Text = Loc.T("Camera"), OnClick = () => CreateCameraNode() });
            createMenu.AddItem(new IMenuItem { Text = Loc.T("FPS Controller"), OnClick = () => CreateFPSControllerNode() });
            createMenu.AddItem(new IMenuItem { Text = Loc.T("3D Sound"), OnClick = () => CreateSoundNode() });
            
            // Add Light Submenu (Point, Directional, Spot)
            var lightMenu = new IVerticalMenu();
            lightMenu.AddItem(new IMenuItem { Text = Loc.T("Point Light"), OnClick = () => CreateLightNode(Light3DType.Point) });
            lightMenu.AddItem(new IMenuItem { Text = Loc.T("Directional Light"), OnClick = () => CreateLightNode(Light3DType.Directional) });
            lightMenu.AddItem(new IMenuItem { Text = Loc.T("Spot Light"), OnClick = () => CreateLightNode(Light3DType.Spot) });
            createMenu.AddItem(new IMenuItem(Loc.T("Add Light"), null) { SubMenu = lightMenu });

            // Add Primitive Submenu (Cube, Sphere, Plane, Torus, Capsule, Pyramid)
            var primitiveMenu = new IVerticalMenu();
            primitiveMenu.AddItem(new IMenuItem { Text = Loc.T("Cube"), OnClick = () => CreatePrimitiveNode("Cube") });
            primitiveMenu.AddItem(new IMenuItem { Text = Loc.T("Sphere"), OnClick = () => CreatePrimitiveNode("Sphere") });
            primitiveMenu.AddItem(new IMenuItem { Text = Loc.T("Plane"), OnClick = () => CreatePrimitiveNode("Plane") });
            primitiveMenu.AddItem(new IMenuItem { Text = Loc.T("Grid"), OnClick = () => CreatePrimitiveNode("Grid") });
            primitiveMenu.AddItem(new IMenuItem { Text = Loc.T("Torus"), OnClick = () => CreatePrimitiveNode("Torus") });
            primitiveMenu.AddItem(new IMenuItem { Text = Loc.T("Capsule"), OnClick = () => CreatePrimitiveNode("Capsule") });
            primitiveMenu.AddItem(new IMenuItem { Text = Loc.T("Pyramid"), OnClick = () => CreatePrimitiveNode("Pyramid") });
            createMenu.AddItem(new IMenuItem(Loc.T("Add Primitive"), null) { SubMenu = primitiveMenu });

            // Collisions Submenu (Box)
            var collisionsMenu = new IVerticalMenu();
            collisionsMenu.AddItem(new IMenuItem { Text = Loc.T("Box"), OnClick = () => CreateCollisionBoxNode() });
            createMenu.AddItem(new IMenuItem(Loc.T("Collisions"), null) { SubMenu = collisionsMenu });

            // Water Submenu (Water Plane)
            var waterMenu = new IVerticalMenu();
            waterMenu.AddItem(new IMenuItem { Text = Loc.T("Water Plane"), OnClick = () => CreateWaterPlaneNode() });
            createMenu.AddItem(new IMenuItem(Loc.T("Water"), null) { SubMenu = waterMenu });

            // Add Terrain Submenu (Flat, Height Map, Noise)
            var terrainMenu = new IVerticalMenu();
            terrainMenu.AddItem(new IMenuItem { Text = Loc.T("Flat Terrain"),  OnClick = () => OpenFlatTerrainDialog() });
            terrainMenu.AddItem(new IMenuItem { Text = Loc.T("Height Map"),    OnClick = () => OpenHeightMapTerrainDialog() });
            terrainMenu.AddItem(new IMenuItem { Text = Loc.T("Noise"),         OnClick = () => OpenNoiseTerrainDialog() });
            createMenu.AddItem(new IMenuItem(Loc.T("Add Terrain"), null) { SubMenu = terrainMenu });

            var createTab = new IMenuItem(Loc.T("Create"), null) { SubMenu = createMenu };

            var transformMenu = new IVerticalMenu();
            transformMenu.AddItem(new IMenuItem { Text = Loc.T("Reset Transform"), OnClick = () => EditorNodeCommands.ResetSelectedNodeRotation() });

            var nodeMenu = new IVerticalMenu();
            nodeMenu.AddItem(new IMenuItem(Loc.T("Transform"), null) { SubMenu = transformMenu });
            nodeMenu.AddItem(new IMenuItem { IsSeparator = true });
            nodeMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Align Node To Camera"),
                OnClick = () => EditorNodeCommands.AlignSelectedNodeToEditorCamera(GlobalWindows.SceneView)
            });
            nodeMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Align Camera To Node"),
                OnClick = () => EditorNodeCommands.AlignEditorCameraToSelectedNode(GlobalWindows.SceneView)
            });
            nodeMenu.AddItem(new IMenuItem { IsSeparator = true });
            nodeMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Duplicate Node"),
                OnClick = () => EditorNodeCommands.DuplicateSelectedNode(),
                ShortcutText = "Ctrl+D"
            });
            nodeMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Delete Node"),
                OnClick = () => EditorNodeCommands.DeleteSelectedNode()
            });
            var nodeTab = new IMenuItem(Loc.T("Node"), null) { SubMenu = nodeMenu };

            var aiMenu = new IVerticalMenu();
            aiMenu.AddItem(new IMenuItem { Text = Loc.T("Chat"), Icon = ProceduralIcons.Conversation, Tooltip = Loc.T("Open the AI Chat window"), OnClick = () => OpenAIChat() });
            var aiTab = new IMenuItem(Loc.T("AI"), null) { SubMenu = aiMenu };

            var funMenu = new IVerticalMenu();
            funMenu.AddItem(new IMenuItem { Text = Loc.T("Internet Radio"), Icon = ProceduralIcons.Window, OnClick = () => OpenInternetRadio() });
            funMenu.AddItem(new IMenuItem { Text = Loc.T("Nes Player"),     Icon = ProceduralIcons.Window, OnClick = () => OpenNesPlayer() });
            funMenu.AddItem(new IMenuItem { Text = Loc.T("Media Player"),   Icon = ProceduralIcons.Play, OnClick = () => OpenMediaPlayer() });
            var funTab = new IMenuItem(Loc.T("Fun"), null) { SubMenu = funMenu };

            var auditMenu = new IVerticalMenu();
            auditMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Project Audit..."),
                Icon = ProceduralIcons.Save,
                Tooltip = Loc.T("Export an MX audit of every scene, node, component, and mesh preview"),
                OnClick = SaveProjectAudit
            });
            auditMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Save Memory Trace..."),
                Icon = ProceduralIcons.Save,
                Tooltip = Loc.T("Write loaded textures/models and sizes to a text file"),
                OnClick = SaveMemoryTrace
            });
            var auditTab = new IMenuItem(Loc.T("Audit"), null) { SubMenu = auditMenu };

            var modifiersMenu = new IVerticalMenu();
            modifiersMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Array"),
                Tooltip = Loc.T("Array-duplicate the selected node as instances"),
                OnClick = StartArrayModifier
            });
            modifiersMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Bevel"),
                Tooltip = Loc.T("Bevel edges of the selected mesh (Width / Segments)"),
                OnClick = StartBevelModifier
            });
            var modifiersTab = new IMenuItem(Loc.T("Modifiers"), null) { SubMenu = modifiersMenu };

            var meshMenu = new IVerticalMenu();
            meshMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Flip Normals"),
                Tooltip = Loc.T("Negate every vertex normal on the selected mesh"),
                OnClick = FlipSelectedMeshNormals
            });
            var meshTab = new IMenuItem(Loc.T("Mesh"), null) { SubMenu = meshMenu };

            _mainMenu = new IMainMenu();
            _mainMenu.Size = new Vector2(Window.ClientSize.X, 24);
            _mainMenu.AddItem(fileTab);
            _mainMenu.AddItem(editTab);
            _mainMenu.AddItem(createTab);
            _mainMenu.AddItem(nodeTab);
            _mainMenu.AddItem(meshTab);
            _mainMenu.AddItem(modifiersTab);
            _mainMenu.AddItem(viewTab);
            _mainMenu.AddItem(renderTab);
            _mainMenu.AddItem(windowsTab);
            _mainMenu.AddItem(toolsTab);
            _mainMenu.AddItem(editorsTab);
            _mainMenu.AddItem(aiTab);
            _mainMenu.AddItem(funTab);
            _mainMenu.AddItem(auditTab);
            UI.MainMenu = _mainMenu;


            // --- ToolBar (row 0: centered Playback; row 1: Transform | Mode | Snap | Camera) ---
            _toolBar = new IToolBar { PaddingLeft = 8f, PaddingRight = 8f, Interval = 8f, CollapseOverflow = true, AllowEdgeDock = true };
            _toolBar.SetDockEdge((ToolBarDockEdge)EditorGlobals.ToolBarDock, notify: false);
            _toolBar.DockEdgeChanged = () =>
            {
                EditorGlobals.ToolBarDock = (int)_toolBar.DockEdge;
                EditorGlobals.SaveEditorConfig();
                ApplyChromeLayout();
            };
            _toolBar.FloatingChanged = ApplyChromeLayout;
            _toolBar.Size = new Vector2(Window.ClientSize.X, IToolBar.RowHeight);
            _toolBar.Position = new Vector2(0, 24);

            var playbackGroup = new ToolCluster(Loc.T("Playback"))
            {
                HorizontalAnchor = UIAnchorX.Center
            };
            _playbackGroup = playbackGroup;
            _btnPlay = new IButton
            {
                Icon = ProceduralIcons.Play32,
                IconOnly = true,
                Size = new Vector2(28, 26),
                TintIcon = false,
                Tooltip = Loc.T("Play Scene"),
                OnClick = StartPlay
            };
            playbackGroup.AddControl(_btnPlay);

            _btnPause = new IButton
            {
                Icon = ProceduralIcons.Pause32,
                IconOnly = true,
                Size = new Vector2(28, 26),
                TintIcon = false,
                Tooltip = Loc.T("Pause / Resume (F1)"),
                OnClick = TogglePausePlay
            };
            playbackGroup.AddControl(_btnPause);

            _btnStop = new IButton
            {
                Icon = ProceduralIcons.Stop32,
                IconOnly = true,
                Size = new Vector2(28, 26),
                TintIcon = false,
                Tooltip = Loc.T("Stop Scene"),
                OnClick = StopPlay
            };
            playbackGroup.AddControl(_btnStop);

            _playDisplaySelector = new EnumSelector(typeof(PlayDisplayMode))
            {
                Size = new Vector2(90, 24),
                Icon = ProceduralIcons.Window32,
                ShowTypePrefix = false,
                SelectedValue = EditorGlobals.PreferredPlayDisplayMode,
                Tooltip = Loc.T("Play display (Full / Editor)")
            };
            _playDisplaySelector.OnValueChanged = _ =>
            {
                if (_playDisplaySelector.SelectedValue is PlayDisplayMode mode)
                {
                    EditorGlobals.PreferredPlayDisplayMode = mode;
                    EditorGlobals.SaveEditorConfig();
                }
            };
            playbackGroup.AddControl(_playDisplaySelector);
            _toolBar.AddTool(playbackGroup, row: 0);

            var transformGroup = new ToolCluster(Loc.T("Transform"));
            _transformGroup = transformGroup;
            _btnOmni = new IButton
            {
                Icon = ProceduralIcons.Omni32,
                IconOnly = true,
                Size = new Vector2(28, 26),
                TintIcon = false,
                Tooltip = Loc.T("Omni Gizmo (Move, Rotate, Scale)"),
                OnClick = () => EditorGlobals.EditMode = ObjectEditMode.Omni
            };
            transformGroup.AddControl(_btnOmni);

            _btnTranslate = new IButton
            {
                Icon = ProceduralIcons.Translate32,
                IconOnly = true,
                Size = new Vector2(28, 26),
                TintIcon = false,
                Tooltip = Loc.T("Translate Gizmo"),
                OnClick = () => EditorGlobals.EditMode = ObjectEditMode.Translate
            };
            transformGroup.AddControl(_btnTranslate);

            _btnRotate = new IButton
            {
                Icon = ProceduralIcons.Rotate32,
                IconOnly = true,
                Size = new Vector2(28, 26),
                TintIcon = false,
                Tooltip = Loc.T("Rotate Gizmo"),
                OnClick = () => EditorGlobals.EditMode = ObjectEditMode.Rotate
            };
            transformGroup.AddControl(_btnRotate);

            _btnScale = new IButton
            {
                Icon = ProceduralIcons.Scale32,
                IconOnly = true,
                Size = new Vector2(28, 26),
                TintIcon = false,
                Tooltip = Loc.T("Scale Gizmo"),
                OnClick = () => EditorGlobals.EditMode = ObjectEditMode.Scale
            };
            transformGroup.AddControl(_btnScale);

            _btnAlign = new IButton
            {
                Icon = ProceduralIcons.Align32,
                IconOnly = true,
                Size = new Vector2(28, 26),
                TintIcon = false,
                Tooltip = Loc.T("Align Gizmo (snap bounds to surface). Right-click for options."),
                OnClick = () => EditorGlobals.EditMode = ObjectEditMode.Align,
                OnRightClick = () => IAlignGizmoPopup.ShowBelow(UI, _btnAlign!)
            };
            transformGroup.AddControl(_btnAlign);
            _toolBar.AddTool(transformGroup, row: 1);

            _toolBar.AddTool(new ToolDivider(), row: 1);

            var modeGroup = new ToolCluster(Loc.T("Mode"));
            _modeGroup = modeGroup;
            _editorModeSelector = new EnumSelector(typeof(EditorMode))
            {
                Size = new Vector2(160, 24),
                Icon = ProceduralIcons.SceneView,
                SelectedValue = EditorGlobals.CurrentEditorMode,
                Tooltip = Loc.T("Editor Mode (Scene / Terrain / Scene Draw / Decal Painter / Mesh Edit)"),
                OnValueChanged = (val) =>
                {
                    if (val is EditorMode mode)
                        SetEditorMode(mode);
                }
            };
            modeGroup.AddControl(_editorModeSelector);

            _spaceSelector = new EnumSelector(typeof(GizmoSpace))
            {
                Size = new Vector2(140, 24),
                Icon = ProceduralIcons.Translate32,
                SelectedValue = EditorGlobals.SpaceMode,
                Tooltip = Loc.T("Gizmo Space (Local / World)"),
                OnValueChanged = (val) =>
                {
                    if (val is GizmoSpace space)
                    {
                        EditorGlobals.SpaceMode = space;
                        EditorGlobals.GizmoSpace = space;
                    }
                }
            };
            modeGroup.AddControl(_spaceSelector);

            _selectModeSelector = new EnumSelector(typeof(SelectMode))
            {
                Size = new Vector2(140, 24),
                Icon = ProceduralIcons.Node32,
                SelectedValue = SelectMode.Node,
                Tooltip = Loc.T("Selection Mode"),
                OnValueChanged = (val) =>
                {
                    if (val is SelectMode mode)
                    {
                        EditorGlobals.CurrentSelectMode = mode;
                        EditorGlobals.PropertyTargetPinned = false;
                        if (EditorGlobals.SelectedNode != null)
                            EditorGlobals.PropertyTarget = EditorGlobals.SelectedNode;
                    }
                }
            };
            EditorGlobals.CurrentSelectMode = SelectMode.Node;
            modeGroup.AddControl(_selectModeSelector);
            _toolBar.AddTool(modeGroup, row: 1);

            _toolBar.AddTool(new ToolDivider(), row: 1);

            var snapGroup = new ToolCluster(Loc.T("Snap"));
            _snapGroup = snapGroup;
            _btnTranslateStep = new IButton
            {
                Icon = ProceduralIcons.TranslateStep32,
                IconOnly = true,
                Size = new Vector2(28, 26),
                TintIcon = false,
                Tooltip = Loc.T("Translate step snap"),
                OnClick = () =>
                {
                    GizmoGlobals.TranslateStepMode = !GizmoGlobals.TranslateStepMode;
                    UpdateToolbarHighlights();
                },
                OnRightClick = () => ShowGizmoStepPopup(_btnTranslateStep!, isRotation: false)
            };
            snapGroup.AddControl(_btnTranslateStep);

            _btnRotateStep = new IButton
            {
                Icon = ProceduralIcons.RotateStep32,
                IconOnly = true,
                Size = new Vector2(28, 26),
                TintIcon = false,
                Tooltip = Loc.T("Rotate step snap"),
                OnClick = () =>
                {
                    GizmoGlobals.RotateStepMode = !GizmoGlobals.RotateStepMode;
                    UpdateToolbarHighlights();
                },
                OnRightClick = () => ShowGizmoStepPopup(_btnRotateStep!, isRotation: true)
            };
            snapGroup.AddControl(_btnRotateStep);
            _toolBar.AddTool(snapGroup, row: 1);

            _toolBar.AddTool(new ToolDivider(), row: 1);

            var cameraGroup = new ToolCluster(Loc.T("Camera"));
            _cameraGroup = cameraGroup;
            _cameraSelector = new ISelector
            {
                Label = Loc.T("Game Cam"),
                Icon = ProceduralIcons.Camera128,
                Size = new Vector2(200, 24),
                Items = new List<string> { "None" },
                SelectedIndex = 0,
                Tooltip = Loc.T("Active Game Camera")
            };
            _cameraSelector.OnSelectedIndexChanged = (idx) =>
            {
                UpdateActiveGameCameraFromSelection(idx);
            };
            cameraGroup.AddControl(_cameraSelector);
            _toolBar.AddTool(cameraGroup, row: 1);

            UI.ToolBar = _toolBar;
            // Second row grows MeasureDockSpan — refresh dock under the taller bar.
            ApplyChromeLayout();

            _statusBar = new IEditorStatusBar
            {
                Size = new Vector2(Window.ClientSize.X, StatusBarHeight),
                Position = new Vector2(0, Window.ClientSize.Y - StatusBarHeight)
            };
            UI.StatusBar = _statusBar;
            _statusBar.OnToggleContentDrawer = ToggleContentDrawer;

            ProjectInfo.CurrentRunMode = RunMode.Stopped;
        }

        private float DockContentHeight()
        {
            if (_dockManager != null && _dockManager.Size.Y > 1f)
                return _dockManager.Size.Y;
            float chrome = (Window.UseCustomShellChrome ? IEditorShellTitleBar.BarHeight : 0f) + 24f + IToolBar.RowHeight;
            return Math.Max(0f, Window.ClientSize.Y - chrome - StatusBarHeight);
        }

        /// <summary>Place the menu, toolbar, dock, and status bar from the toolbar's dock edge.</summary>
        private void ApplyChromeLayout()
        {
            float w = Window.ClientSize.X;
            float h = Window.ClientSize.Y;
            const float menuH = 24f;
            float titleH = 0f;
            if (UI != null && Window.UseCustomShellChrome)
            {
                UI.EnsureShellTitleBar();
                if (UI.ShellTitleBar != null)
                {
                    titleH = IEditorShellTitleBar.BarHeight;
                    UI.ShellTitleBar.IsVisible = true;
                    UI.ShellTitleBar.Position = Vector2.Zero;
                    UI.ShellTitleBar.Size = new Vector2(w, titleH);
                }
            }

            if (_mainMenu != null)
            {
                _mainMenu.Position = new Vector2(0f, titleH);
                _mainMenu.Size = new Vector2(w, menuH);
            }

            if (_statusBar != null)
            {
                _statusBar.Size = new Vector2(w, StatusBarHeight);
                _statusBar.Position = new Vector2(0f, h - StatusBarHeight);
            }

            float bodyTop = titleH + menuH;
            float bodyH = Math.Max(0f, h - bodyTop - StatusBarHeight);
            float dockX = 0f, dockY = bodyTop, dockW = w, dockH = bodyH;

            if (_toolBar != null && _toolBar.IsVisible && !_toolBar.IsFloating)
            {
                float thick = _toolBar.MeasureDockSpan();
                switch (_toolBar.DockEdge)
                {
                    case ToolBarDockEdge.Left:
                        _toolBar.Position = new Vector2(0f, bodyTop);
                        _toolBar.Size = new Vector2(thick, bodyH);
                        dockX = thick;
                        dockW = Math.Max(0f, w - thick);
                        break;
                    case ToolBarDockEdge.Right:
                        _toolBar.Position = new Vector2(w - thick, bodyTop);
                        _toolBar.Size = new Vector2(thick, bodyH);
                        dockW = Math.Max(0f, w - thick);
                        break;
                    case ToolBarDockEdge.Bottom:
                        _toolBar.Position = new Vector2(0f, h - StatusBarHeight - thick);
                        _toolBar.Size = new Vector2(w, thick);
                        dockH = Math.Max(0f, bodyH - thick);
                        break;
                    default:
                        _toolBar.Position = new Vector2(0f, bodyTop);
                        _toolBar.Size = new Vector2(w, thick);
                        dockY = bodyTop + thick;
                        dockH = Math.Max(0f, bodyH - thick);
                        break;
                }
            }

            if (_dockManager != null && _dockManager.IsVisible)
            {
                _dockManager.Position = new Vector2(dockX, dockY);
                _dockManager.Size = new Vector2(dockW, dockH);
                _dockManager.RecalculateLayout();
            }
        }

        private void TryRestoreLastScene()
        {
            if (_triedRestoreLastScene || _sceneLoadBusy)
                return;
            if (EditorGlobals.CurrentGraph == null || _sceneViewWindow == null)
                return;

            _triedRestoreLastScene = true;

            if (EditorGlobals.SkipNextSceneRestore)
            {
                EditorGlobals.SkipNextSceneRestore = false;
                EditorGlobals.CurrentScenePath = null;
                HistoryManager.Clear();
                HistoryManager.MarkSaved();
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[S3DEditor] Run With New Scene: skipping last-scene restore.");

                // MCP open_editor(scene=<path>): open that specific scene instead of a blank one.
                if (EditorGlobals.GridOnNextStart)
                {
                    EditorGlobals.GridOnNextStart = false;
                    EditorGlobals.ShowViewportGrid = true; // new scenes start with the floor reference grid visible
                }

                string? startScene = EditorGlobals.OpenSceneOnStart;
                EditorGlobals.OpenSceneOnStart = null;
                if (!string.IsNullOrWhiteSpace(startScene))
                    LoadSceneFromPath(startScene);
                return;
            }

            // Per-project: only the scene remembered for the currently open project.
            string? path = EditorGlobals.GetLastScenePathForCurrentProject();
            if (string.IsNullOrWhiteSpace(path))
                return;

            try
            {
                path = Path.GetFullPath(path);
            }
            catch
            {
                return;
            }

            if (!File.Exists(path))
            {
                Console.WriteLine($"[S3DEditor] Last scene missing, skip restore: {path}");
                return;
            }

            // Docs / tool captures start from an empty graph unless they open a scene themselves.
            if (DocsCaptureSession.IsActive)
                return;

            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[S3DEditor] Restoring last scene: {path}");
            LoadSceneFromPath(path);
        }

        private void ConfirmIfUnsaved(Action proceed)
        {
            if (!HistoryManager.IsModified)
            {
                proceed();
                return;
            }

            IUnsavedChangesDialog.Show(UI, Loc.T("This scene has unsaved changes. Save before continuing?"), choice =>
            {
                if (choice == UnsavedChangesChoice.Cancel)
                    return;
                if (choice == UnsavedChangesChoice.Save)
                {
                    SaveScene(() => proceed());
                    return;
                }
                proceed();
            });
        }

        private void NewScene()
        {
            if (EditorGlobals.CurrentGraph == null)
                return;

            var graph = EditorGlobals.CurrentGraph;

            EditorGlobals.CurrentGizmo?.CancelDrag();
            graph.GizmoRoots.Clear();
            EditorGlobals.ActiveTerrain = null;

            NavigationEditor.Clear(graph);
            graph.Influences.Clear();
            graph.SetDebugNavPath(null);

            ParticleFXNode.UnbindAllInGraph(graph);
            graph.Roots.Clear();
            graph.InvalidateBVH();
            graph.InvalidatePickStructure();

            // Tools → Scene Settings (StartEvent, HUD, load UI, folders, etc.) must not
            // carry over from the previous scene — New Scene is a blank graph.
            graph.ResetSceneSettings();

            // Drop previous scene's PBR sky / clouds / fog / HDR so New Scene is neutral.
            GameRenderer.ResetSceneRenderSettingsToDefaults();
            GameRenderer.ReleaseSceneGpuResources();
            ResourceManager.ClearModelCache();
            ResourceManager.PurgeSceneTextureCache();
            // Force IBL restart — NotifySceneEnvironmentChanged can early-out when both
            // scenes resolve to the same empty/fallback HDR path and leave a PBR probe imprint.
            _sceneViewWindow?.RequestEnvironmentHdrReload();

            // Re-add camera from active scene view window if it exists
            if (_sceneViewWindow?.EditorCameraNode != null)
            {
                _sceneViewWindow.EditorCameraNode.FolderName = "";
                graph.AddRoot(_sceneViewWindow.EditorCameraNode);
            }

            EditorGlobals.ClearSelection();
            EditorGlobals.CurrentScenePath = null;
            EditorGlobals.RememberOpenScene(null);
            SceneNotes.Reset();
            HistoryManager.Clear();
            HistoryManager.MarkSaved();

            graph.IsDirty = true;
            graph.StructureDirty = true;

            // Properties panel may still be pinned to this graph (Scene Settings).
            if (ReferenceEquals(EditorGlobals.PropertyTarget, graph))
                GlobalWindows.Properties?.ForceRefresh();

            GameRenderer.InvalidateAllCaches();
            _sceneViewWindow?.GameRenderer?.Bake(graph);
        }

        private void SaveScene(Action? afterSave = null)
        {
            if (!string.IsNullOrWhiteSpace(EditorGlobals.CurrentScenePath))
            {
                if (WriteSceneToPath(EditorGlobals.CurrentScenePath))
                    afterSave?.Invoke();
                return;
            }

            SaveSceneAs(afterSave);
        }

        private void SaveSceneAs(Action? afterSave = null)
        {
            if (EditorGlobals.CurrentGraph == null) return;

            string? initialDir = GameManager.ProjectPath;
            string? initialName = "Untitled.scene";
            if (!string.IsNullOrWhiteSpace(EditorGlobals.CurrentScenePath))
            {
                string physical = Vivid3D.Core.ResourceManager.ResolveWritablePath(EditorGlobals.CurrentScenePath);
                initialDir = Path.GetDirectoryName(physical) ?? GameManager.ProjectPath;
                initialName = Path.GetFileName(physical);
            }

            FileBrowser.Show(UI, new FileBrowserOptions
            {
                MemoryKey = "S3DEditor.SaveScene",
                Title = Loc.T("Save 3D Scene"),
                Description = Loc.T("Choose a folder and file name for the scene."),
                Mode = FileBrowserMode.Save,
                InitialDirectory = initialDir,
                InitialFileName = initialName,
                Filter = "*.scene",
                FilterDisplayName = Loc.T("3D Scene Files"),
                SelectButtonText = Loc.T("Save")
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path) || EditorGlobals.CurrentGraph == null)
                    return;

                if (WriteSceneToPath(path))
                    afterSave?.Invoke();
            });
        }

        private bool WriteSceneToPath(string path)
        {
            if (EditorGlobals.CurrentGraph == null || string.IsNullOrWhiteSpace(path))
                return false;

            string absolutePath = Vivid3D.Core.ResourceManager.ResolveWritablePath(path);
            try
            {
                Vivid3D.Core.SceneSerializer.SaveScene(
                    EditorGlobals.CurrentGraph,
                    absolutePath,
                    EditorGlobals.ActiveGameCamera,
                    _sceneViewWindow?.EditorCameraNode,
                    EditorGlobals.EditorCameraYaw,
                    EditorGlobals.EditorCameraPitch,
                    NavigationEditor.Settings);
                EditorGlobals.CurrentScenePath = Vivid3D.Core.ResourceManager.NormalizePath(absolutePath);
                SceneNotes.SaveSidecar(absolutePath);
                HistoryManager.MarkSaved();
                RecentScenes.Remember(absolutePath);
                EditorGlobals.RememberOpenScene(absolutePath);
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[S3DEditor] Scene saved: {absolutePath}");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[S3DEditor] Save failed: {ex.Message}");
                Notifications.Send(Loc.T("Save Failed"), ex.Message);
                return false;
            }
        }

        private void LoadScene()
        {
            if (EditorGlobals.CurrentGraph == null) return;

            string? initialDir = GameManager.ProjectPath;
            string? initialName = null;
            if (!string.IsNullOrWhiteSpace(EditorGlobals.CurrentScenePath))
            {
                string physical = Vivid3D.Core.ResourceManager.ResolveWritablePath(EditorGlobals.CurrentScenePath);
                initialDir = Path.GetDirectoryName(physical) ?? GameManager.ProjectPath;
                initialName = Path.GetFileName(physical);
            }

            FileBrowser.Show(UI, new FileBrowserOptions
            {
                MemoryKey = "S3DEditor.OpenScene",
                Title = Loc.T("Open 3D Scene"),
                Description = Loc.T("Browse to a .scene file, then click Open."),
                Mode = FileBrowserMode.Open,
                InitialDirectory = initialDir,
                InitialFileName = initialName,
                Filter = "*.scene",
                FilterDisplayName = Loc.T("3D Scene Files"),
                SelectButtonText = Loc.T("Open")
            }, path =>
            {
                if (!string.IsNullOrWhiteSpace(path))
                    LoadSceneFromPath(path);
            });
        }

        private void LoadSceneFromPath(string path)
        {
            if (_sceneLoadBusy || _editorDestroying || EditorGlobals.CurrentGraph == null || string.IsNullOrEmpty(path))
                return;

            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[S3DEditor] LoadSceneFromPath: {path}");
            var ui = UI;
            var graph = EditorGlobals.CurrentGraph;
            var renderer = _sceneViewWindow?.GameRenderer;
            int mainThreadId = Environment.CurrentManagedThreadId;

            _sceneLoadBusy = true;
            _sceneLoadCancelled = false;
            EditorGlobals.IsSceneLoading = true;
            EditorGlobals.ActiveTerrain = null;
            SceneNotes.Reset();

            // Stop any in-flight IBL bake before ReleaseSceneGpuResources / mesh import.
            _sceneViewWindow?.RequestEnvironmentHdrReload();

            // Model/texture purge runs inside LoadSceneFromJson after roots are cleared and
            // ReleaseSceneGpuResources — do not dispose caches while the old graph is still live.
            Vivid3D.IO.V3dSceneLoader.ClearFileAssetsCache();
            // Do not set CurrentScenePath until load succeeds — a failed open used to leave the
            // title on the new file while the graph stayed on the previous scene (and Save could
            // overwrite the new path with the old hierarchy).
            string? previousScenePath = EditorGlobals.CurrentScenePath;

            string displayName = Vivid3D.Core.ResourceManager.ResolveSceneDisplayName(path);
            string loadingStatus = $"Loading {displayName}";
            var loadWindow = ISceneLoadWindow.Show(ui, displayName);
            loadWindow.Report(0.01f, loadingStatus);

            void RunOnMain(Action action)
            {
                if (_sceneLoadCancelled || _editorDestroying)
                    throw new OperationCanceledException("S3DEditor scene load cancelled.");

                if (Environment.CurrentManagedThreadId == mainThreadId)
                {
                    action();
                    return;
                }

                var done = new ManualResetEventSlim(false);
                Exception? error = null;
                int posted = 0;
                ui.Post(() =>
                {
                    try
                    {
                        if (_sceneLoadCancelled || _editorDestroying)
                            error = new OperationCanceledException("S3DEditor scene load cancelled.");
                        else
                            action();
                    }
                    catch (Exception ex) { error = ex; }
                    finally
                    {
                        Interlocked.Exchange(ref posted, 1);
                        try { done.Set(); } catch { /* disposed after cancel */ }
                    }
                });
                try
                {
                    // Exit can stop pumping Update — poll cancel so we do not deadlock forever.
                    while (!done.Wait(50))
                    {
                        if (_sceneLoadCancelled || _editorDestroying)
                            throw new OperationCanceledException("S3DEditor scene load cancelled.");
                    }
                    if (error != null)
                        throw new InvalidOperationException(error.Message, error);
                }
                finally
                {
                    // Do not dispose until the Post ran (FlushPostedActions during DestroyState).
                    for (int i = 0; i < 400 && Volatile.Read(ref posted) == 0; i++)
                        Thread.Sleep(10);
                    done.Dispose();
                }
            }

            int jobId = EngineJobProgress.Start("Scene Load", Loc.T("Loading…"));
            System.Threading.Tasks.Task.Run(() =>
            {
                SceneSerializer.LoadSceneResult? result = null;
                Exception? loadError = null;
                try
                {
                    if (_sceneLoadCancelled || _editorDestroying)
                        throw new OperationCanceledException("S3DEditor scene load cancelled.");

                    result = Vivid3D.Core.ResourceManager.LoadScene(
                        graph,
                        path,
                        renderer,
                        new SceneSerializer.SceneLoadOptions
                        {
                            OnProgress = (fraction, status) =>
                            {
                                if (_sceneLoadCancelled || _editorDestroying)
                                    throw new OperationCanceledException("S3DEditor scene load cancelled.");
                                EngineJobProgress.Report(jobId, fraction, status);
                                loadWindow.Report(fraction, loadingStatus);
                            },
                            RunOnMainThread = RunOnMain
                        });
                    EngineJobProgress.Finish(jobId, failed: false, status: "Done");
                }
                catch (OperationCanceledException)
                {
                    loadError = null;
                    result = null;
                    EngineJobProgress.Finish(jobId, failed: true, status: "Cancelled");
                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[S3DEditor] Scene load cancelled: {path}");
                }
                catch (Exception ex)
                {
                    loadError = ex;
                    Console.WriteLine($"[S3DEditor] Scene load failed: {ex.Message}");
                    EngineJobProgress.Finish(jobId, failed: true, status: ex.Message);
                }

                ui.Post(() =>
                {
                    try
                    {
                        if (!_editorDestroying && result != null)
                            ApplyLoadedSceneResult(result, path);
                        else if (!_editorDestroying)
                        {
                            EditorGlobals.CurrentScenePath = previousScenePath;
                            if (loadError != null)
                                Console.WriteLine($"[S3DEditor] Scene load error retained: {loadError.Message}");
                        }
                    }
                    finally
                    {
                        EditorGlobals.IsSceneLoading = false;
                        _sceneLoadBusy = false;
                        try { ui.RemoveControl(loadWindow); } catch { }
                    }
                });
            });
        }

        private void ApplyLoadedSceneResult(SceneSerializer.LoadSceneResult result, string path)
        {
            if (_editorDestroying || _sceneViewWindow == null)
                return;

            if (_sceneViewWindow.EditorCameraNode != null)
            {
                if (result.EditorCameraPosition.HasValue)
                {
                    _sceneViewWindow.EditorCameraNode.LocalPosition = result.EditorCameraPosition.Value;
                }
                EditorGlobals.EditorCameraYaw = result.EditorCameraYaw;
                EditorGlobals.EditorCameraPitch = result.EditorCameraPitch;
                _sceneViewWindow.EditorCameraNode.LocalRotation =
                    Matrix4.CreateRotationX(result.EditorCameraPitch) *
                    Matrix4.CreateRotationY(result.EditorCameraYaw);
            }
                ApplySceneCameraOverload(result.EditorCameraOverload);

            EditorGlobals.ActiveGameCamera = null;
            if (!string.IsNullOrEmpty(result.ActiveGameCameraNodeName) && EditorGlobals.CurrentGraph != null)
            {
                EditorGlobals.ActiveGameCamera = FindCameraByNameInGraph(EditorGlobals.CurrentGraph, result.ActiveGameCameraNodeName);
            }

            EditorGlobals.CurrentScenePath = Vivid3D.Core.ResourceManager.NormalizePath(path);
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[S3DEditor] Opened scene: {path}");
            SceneNotes.LoadSidecar(path);
            _sceneViewWindow?.NotifySceneEnvironmentChanged();
            HistoryManager.Clear();
            HistoryManager.MarkSaved();
            RecentScenes.Remember(path);
            EditorGlobals.RememberOpenScene(path);
        }

        private void RebuildRecentScenesMenu(IVerticalMenu menu)
        {
            menu.ClearItems();
            var paths = RecentScenes.GetPaths();
            if (paths.Count == 0)
            {
                menu.AddItem(new IMenuItem
                {
                    Text = Loc.T("(No recent scenes)"),
                    IsEnabled = false
                });
                return;
            }

            foreach (string path in paths)
            {
                string captured = path;
                string name = Path.GetFileName(captured);
                if (string.IsNullOrEmpty(name))
                    name = captured;

                bool exists = File.Exists(captured);
                menu.AddItem(new IMenuItem
                {
                    Text = exists ? name : name + " " + Loc.T("(missing)"),
                    Tooltip = captured,
                    Icon = ProceduralIcons.Load,
                    IsEnabled = exists,
                    OnClick = () =>
                    {
                        if (!File.Exists(captured))
                        {
                            RecentScenes.Remove(captured);
                            Notifications.Send(Loc.T("Load Recent"), Loc.T("Scene file no longer exists."));
                            return;
                        }
                        ConfirmIfUnsaved(() => LoadSceneFromPath(captured));
                    }
                });
            }

            menu.AddSeparator();
            menu.AddItem(new IMenuItem
            {
                Text = Loc.T("Clear Recent"),
                OnClick = () => RecentScenes.Clear()
            });
        }

        private void RefreshRecoverySceneMenuVisibility()
        {
            if (_fileMenu == null || _recoverySceneMenuItem == null)
                return;

            bool hasAny = SceneRecovery.HasAny();
            bool attached = false;
            foreach (var child in _fileMenu.Children)
            {
                if (ReferenceEquals(child, _recoverySceneMenuItem))
                {
                    attached = true;
                    break;
                }
            }

            if (hasAny && !attached)
            {
                _fileMenu.AddItem(_recoverySceneMenuItem);
                // Keep it under Load Recent: New, Open, Load Recent, Recovery Scene, ...
                // UIChildList is a read-only view — reorder via GameObject.Children.
                var kids = ((GameObject)_fileMenu).Children;
                int idx = kids.IndexOf(_recoverySceneMenuItem);
                if (idx >= 0)
                {
                    kids.RemoveAt(idx);
                    kids.Insert(Math.Min(3, kids.Count), _recoverySceneMenuItem);
                }
            }
            else if (!hasAny && attached)
            {
                _fileMenu.RemoveItem(_recoverySceneMenuItem);
            }
        }

        private void RebuildRecoveryScenesMenu(IVerticalMenu menu)
        {
            menu.ClearItems();
            var items = SceneRecovery.GetItems();
            if (items.Count == 0)
            {
                menu.AddItem(new IMenuItem
                {
                    Text = Loc.T("(No recovery scenes)"),
                    IsEnabled = false
                });
                return;
            }

            foreach (var item in items)
            {
                var captured = item;
                bool exists = File.Exists(captured.Path);
                menu.AddItem(new IMenuItem
                {
                    Text = exists ? captured.DisplayName : captured.DisplayName + " " + Loc.T("(missing)"),
                    Tooltip = captured.Path,
                    Icon = ProceduralIcons.Load,
                    IsEnabled = exists,
                    OnClick = () =>
                    {
                        if (!File.Exists(captured.Path))
                        {
                            SceneRecovery.Remove(captured.Path);
                            Notifications.Send(Loc.T("Recovery Scene"), Loc.T("Scene file no longer exists."));
                            RefreshRecoverySceneMenuVisibility();
                            return;
                        }
                        ConfirmIfUnsaved(() => LoadSceneFromPath(captured.Path));
                    }
                });
            }
        }

        private void TickRecoveryAutosave(float dt)
        {
            if (ProjectInfo.IsPlaySession
                || ProjectInfo.Mode != EngineMode.Editor
                || EditorGlobals.IsSceneLoading
                || _sceneLoadBusy
                || _editorDestroying
                || EditorGlobals.CurrentGraph == null
                || string.IsNullOrWhiteSpace(ProjectInfo.CurrentProjectPath)
                || !HistoryManager.IsModified)
            {
                _recoveryIdleSeconds = 0f;
                return;
            }

            if (HasRecoveryUserInput())
            {
                _recoveryIdleSeconds = 0f;
                return;
            }

            _recoveryIdleSeconds += dt;
            if (_recoveryIdleSeconds < SceneRecovery.IdleSeconds)
                return;

            _recoveryIdleSeconds = 0f;
            try
            {
                string? path = SceneRecovery.WriteSnapshot(
                    EditorGlobals.CurrentGraph,
                    EditorGlobals.ActiveGameCamera,
                    _sceneViewWindow?.EditorCameraNode,
                    EditorGlobals.EditorCameraYaw,
                    EditorGlobals.EditorCameraPitch,
                    NavigationEditor.Settings);
                if (path != null)
                    RefreshRecoverySceneMenuVisibility();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[S3DEditor] Recovery save failed: {ex.Message}");
            }
        }

        private static bool HasRecoveryUserInput()
        {
            if (MathF.Abs(GameInput.MouseDeltaX) > 0.01f || MathF.Abs(GameInput.MouseDeltaY) > 0.01f)
                return true;
            if (MathF.Abs(GameInput.ScreenMouseDeltaX) > 0.01f || MathF.Abs(GameInput.ScreenMouseDeltaY) > 0.01f)
                return true;
            if (GameInput.MouseScrollDelta.LengthSquared > 1e-6f)
                return true;
            if (GameInput.TypedChars.Count > 0)
                return true;

            for (int i = 0; i < GameInput.MouseButtons.Length; i++)
            {
                if (GameInput.MouseButtons[i])
                    return true;
            }

            for (int i = 0; i < GameInput.Keys.Length; i++)
            {
                if (GameInput.Keys[i])
                    return true;
            }

            return false;
        }

        private CameraComponent? FindCameraByNameInGraph(GameGraph graph, string name)
        {
            foreach (var root in graph.Roots)
            {
                var cam = FindCameraInNodeByName(root, name);
                if (cam != null) return cam;
            }
            return null;
        }

        private CameraComponent? FindCameraInNodeByName(GraphNode node, string name)
        {
            if (node.Name == name)
            {
                var cam = node.GetComponent<CameraComponent>();
                if (cam != null) return cam;
            }
            foreach (var child in node.Children.OfType<GraphNode>())
            {
                var cam = FindCameraInNodeByName(child, name);
                if (cam != null) return cam;
            }
            return null;
        }

        private void ExitEditor()
        {
            if (ProjectInfo.IsPlaySession)
                StopPlay();

            Window.PopState();
            Window.PushState(new SEditorMain());
        }

        private PlayDisplayMode GetPlayDisplayMode()
        {
            if (_playDisplaySelector?.SelectedValue is PlayDisplayMode mode)
                return mode;
            return EditorGlobals.PreferredPlayDisplayMode;
        }

        // ---- MCP bridge entry points: main thread only; they reuse the same paths as the toolbar/menu. ----
        public void McpStartPlay() => StartPlay();
        public void McpStopPlay() => StopPlay();
        public void McpTogglePause() => TogglePausePlay();
        public void McpNewScene()
        {
            NewScene();
            EditorGlobals.ShowViewportGrid = true; // new scenes start with the floor reference grid visible
        }
        public bool McpSceneBusy => _sceneLoadBusy;

        /// <summary>Saves to <paramref name="path"/>, or to the current scene path when null. Returns false if neither exists or the write failed.</summary>
        public bool McpSaveScene(string? path)
        {
            string? target = string.IsNullOrWhiteSpace(path) ? EditorGlobals.CurrentScenePath : path;
            return !string.IsNullOrWhiteSpace(target) && WriteSceneToPath(target);
        }

        /// <summary>Starts an (asynchronous) scene load. Poll <see cref="McpSceneBusy"/> for completion.</summary>
        public bool McpLoadScene(string path)
        {
            if (_sceneLoadBusy || _editorDestroying || string.IsNullOrWhiteSpace(path))
                return false;
            LoadSceneFromPath(path);
            return true;
        }

        private void StartPlay()
        {
            if (ProjectInfo.CurrentRunMode == RunMode.Playing)
                return;

            if (ProjectInfo.CurrentRunMode == RunMode.Paused)
            {
                ResumePlay();
                return;
            }

            if (EditorGlobals.CurrentGraph == null)
                return;

            // Suspend + drain before Play resize/chrome — clicking Play during BLAS quarantine
            // TraceRays + fullscreen RT recreate was DeviceLost.
            try { VulkanRTManager.Current?.SuspendTraceForReload(); }
            catch { /* ignore */ }
            DrainGpuBeforePlayRestore();

            CapturePlayRestorePoint();

            // Don't let cine-editor Preview Camera leave the audio listener stuck on the editor cam.
            EditorGlobals.CinematicPreviewCameraActive = false;
            GameManager.AudioListenerCameraOverride = null;
            // Timeline audio scrub must not suppress GameCine music for the whole play session.
            GameCine.IsAudioScrubbing = false;

            ProjectInfo.CurrentRunMode = RunMode.Playing;
            // Bind GPU particles before OnInit/Begin so scripted PlayOnce has a system.
            _sceneViewWindow?.BindParticleFxForPlay();

            // Expand / mount HUD BEFORE Graph.Play so StartEvent → StartConversation can AddUI.
            if (GetPlayDisplayMode() == PlayDisplayMode.Full)
                EnterFullPlayChrome();

            // Profiling is opt-in (Shift+Tab game profile / diagnostics). Auto-enabling it on
            // Play biased FPS downward vs edit and spammed play_profile.txt.
            _sceneViewWindow?.OnEditorPlayStarted();
            EditorGlobals.CurrentGraph.Play();

            // Hold TraceRays until post-resize BLAS/RT targets settle (same as StopPlay).
            try { VulkanRTManager.Current?.BeginPostReloadRtHold(); }
            catch { /* ignore */ }

            UpdateToolbarHighlights();
        }

        /// <summary>Freeze the running game without restoring the editor snapshot.</summary>
        private void PausePlay()
        {
            if (ProjectInfo.CurrentRunMode != RunMode.Playing)
                return;

            ProjectInfo.CurrentRunMode = RunMode.Paused;
            EditorGlobals.CurrentGraph?.Pause();
            if (GameManager.ActiveCinematic?.State == CinePlaybackState.Playing)
                GameManager.ActiveCinematic.Pause();
            SpatialAudio.PauseAllPlaying();
            GameManager.StateHost?.ThemeMusic.Pause();
            UpdateToolbarHighlights();
        }

        private void ResumePlay()
        {
            if (ProjectInfo.CurrentRunMode != RunMode.Paused)
                return;

            ProjectInfo.CurrentRunMode = RunMode.Playing;
            EditorGlobals.CurrentGraph?.Resume();
            if (GameManager.ActiveCinematic?.State == CinePlaybackState.Paused)
                GameManager.ActiveCinematic.Play();
            SpatialAudio.ResumeAllPausedByGame();
            GameManager.StateHost?.ThemeMusic.Resume();
            UpdateToolbarHighlights();
        }

        private void TogglePausePlay()
        {
            if (ProjectInfo.CurrentRunMode == RunMode.Playing)
                PausePlay();
            else if (ProjectInfo.CurrentRunMode == RunMode.Paused)
                ResumePlay();
        }

        /// <summary>
        /// Bounded fence waits for Shift+Esc / StartPlay. ulong.MaxValue hung until AMD TDR
        /// when a play-frame fence never signaled (VSM/FSR/RT).
        /// </summary>
        private const ulong PlayTransitionFenceTimeoutNs = 1_500_000_000UL;

        private void StopPlay()
        {
            if (_fullPlayActive)
                ExitFullPlayChrome();

            if (ProjectInfo.CurrentRunMode == RunMode.Stopped)
                return;

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var step = System.Diagnostics.Stopwatch.StartNew();
            ProjectInfo.CurrentRunMode = RunMode.Stopped;

            // Suspend TraceRays + cancel FSR; light fence drain only (no DeviceWaitIdle —
            // that hung Shift+Esc until TDR when VSM/RT were busy).
            try { VulkanRTManager.Current?.SuspendTraceForReload(); }
            catch { /* ignore */ }
            RemovePlaySpawnedProjectiles();
            DrainGpuBeforePlayRestore(forceDeviceIdle: false);
            global::Vivid3D.Core.EngineDiagnostics.PrintEditor($"[StopPlayTiming] GPU drain: {step.ElapsedMilliseconds} ms"); step.Restart();

            EditorGlobals.CinematicPreviewCameraActive = false;
            GameManager.AudioListenerCameraOverride = null;
            // The reload below discards these nodes, so skip the full RestoreState/transform walk.
            EditorGlobals.CurrentGraph?.StopForSceneReload();

            // Soft restore: reload graph from snapshot but keep mesh/BLAS/texture GPU caches.
            // Full ReleaseSceneGpuResources on NYBridge was the multi-second pause + TDR.
            ApplyPlayRestorePoint();
            global::Vivid3D.Core.EngineDiagnostics.PrintEditor($"[StopPlayTiming] scene reload: {step.ElapsedMilliseconds} ms"); step.Restart();

            try { VulkanRTManager.Current?.BeginPostReloadRtHold(); }
            catch { /* ignore */ }

            _sceneViewWindow?.OnEditorPlayStopped();
            global::Vivid3D.Core.EngineDiagnostics.PrintEditor($"[StopPlayTiming] OnEditorPlayStopped (bake): {step.ElapsedMilliseconds} ms"); step.Restart();
            GlobalWindows.Properties?.ForceRefresh();
            UpdateToolbarHighlights();
            global::Vivid3D.Core.EngineDiagnostics.PrintEditor($"[StopPlayTiming] total StopPlay: {sw.ElapsedMilliseconds} ms");
        }

        private void DrainGpuBeforePlayRestore(bool forceDeviceIdle = true)
        {
            try
            {
                var renderer = (_sceneViewWindow?.GameRenderer ?? GlobalWindows.SceneView?.GameRenderer) as GameRenderer;
                try { renderer?.CancelFsrLifecycle(); }
                catch { /* ignore */ }

                try { renderer?.Wait(TimeSpan.FromMilliseconds(1500)); }
                catch (Exception ex)
                {
                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[S3DEditor] Play drain Wait: {ex.Message}");
                }

                try
                {
                    if (renderer?.RasterManager is VulkanRasterManager vrm)
                    {
                        if (!vrm.WaitForFrameGpuComplete(0, PlayTransitionFenceTimeoutNs))
                            global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[S3DEditor] Play drain: raster fence 0 timed out");
                        if (!vrm.WaitForFrameGpuComplete(1, PlayTransitionFenceTimeoutNs))
                            global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[S3DEditor] Play drain: raster fence 1 timed out");
                    }
                }
                catch { /* ignore */ }

                var rt = VulkanRTManager.Current;
                if (rt != null)
                {
                    GameRenderer.WaitForRenderTasksUsingRt(rt);
                    try { GameRenderer.WaitForUpscalersUsingRt(rt); }
                    catch { /* ignore */ }
                    if (!rt.DrainForSceneReload(forceDeviceIdle: forceDeviceIdle))
                    {
                        global::Vivid3D.Core.EngineDiagnostics.LogVerbose(
                            "[S3DEditor] Play drain: RT still busy" +
                            (forceDeviceIdle ? " after force idle — restore may skip AS teardown." : "."));
                    }
                }
            }
            catch (Exception ex)
            {
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[S3DEditor] Play GPU drain: {ex.Message}");
            }
        }

        /// <summary>Drop play-only projectile roots before StopPlay reload (less TLAS churn / AS race).</summary>
        private static void RemovePlaySpawnedProjectiles()
        {
            var graph = EditorGlobals.CurrentGraph;
            if (graph == null)
                return;

            for (int i = graph.Roots.Count - 1; i >= 0; i--)
            {
                var root = graph.Roots[i];
                if (root?.Name == null)
                    continue;
                if (!root.Name.StartsWith("Projectile_Shot", StringComparison.Ordinal))
                    continue;
                try { graph.RemoveRoot(root); }
                catch { /* ignore */ }
            }
        }

        /// <summary>
        /// Snapshot the entire scene (nodes, components, interactions, render settings, …)
        /// before Play mutates anything. Recalled by <see cref="ApplyPlayRestorePoint"/>.
        /// </summary>
        private void CapturePlayRestorePoint()
        {
            var graph = EditorGlobals.CurrentGraph;
            if (graph == null)
            {
                ClearPlayRestorePoint();
                return;
            }

            _playRestoreWasDirty = graph.IsDirty;
            _playSelectedNodeName = EditorGlobals.SelectedObject is GraphNode gn ? gn.Name : null;
            _playNavPreview = NavigationEditor.PreviewNav;
            _playNavSnapshot = graph.NavMesh != null && graph.NavMesh.Vertices.Count > 0
                ? NavigationSerializer.FromGraph(graph, NavigationEditor.Settings)
                : null;

            try
            {
                _playRestoreJson = SceneSerializer.SaveSceneToString(
                    graph,
                    EditorGlobals.ActiveGameCamera,
                    _sceneViewWindow?.EditorCameraNode,
                    EditorGlobals.EditorCameraYaw,
                    EditorGlobals.EditorCameraPitch,
                    GetCurrentNavigationPath());
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[S3DEditor] Play restore point captured ({_playRestoreJson.Length} chars).");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[S3DEditor] Failed to capture play restore point: {ex.Message}");
                ClearPlayRestorePoint();
            }
        }

        /// <summary>
        /// Reload the graph from the StartPlay snapshot and restore editor camera / selection / nav.
        /// </summary>
        private void ApplyPlayRestorePoint()
        {
            var graph = EditorGlobals.CurrentGraph;
            if (graph == null || string.IsNullOrEmpty(_playRestoreJson))
            {
                ClearPlayRestorePoint();
                return;
            }

            string? selectedName = _playSelectedNodeName;
            var navSnapshot = _playNavSnapshot;
            bool previewNav = _playNavPreview;
            bool wasDirty = _playRestoreWasDirty;
            string json = _playRestoreJson;

            try
            {
                EditorGlobals.ActiveTerrain = null;
                EditorGlobals.PropertyTargetPinned = false;
                EditorGlobals.PropertyTarget = null;

                var result = SceneSerializer.LoadSceneFromJson(
                    graph,
                    json,
                    _sceneViewWindow?.GameRenderer,
                    EditorGlobals.CurrentScenePath ?? "",
                    new SceneSerializer.SceneLoadOptions { PreserveGpuResources = true });

                if (result != null)
                {
                    if (_sceneViewWindow?.EditorCameraNode != null)
                    {
                        if (result.EditorCameraPosition.HasValue)
                            _sceneViewWindow.EditorCameraNode.LocalPosition = result.EditorCameraPosition.Value;

                        EditorGlobals.EditorCameraYaw = result.EditorCameraYaw;
                        EditorGlobals.EditorCameraPitch = result.EditorCameraPitch;
                        _sceneViewWindow.EditorCameraNode.LocalRotation =
                            Matrix4.CreateRotationX(result.EditorCameraPitch) *
                            Matrix4.CreateRotationY(result.EditorCameraYaw);
                    }
                ApplySceneCameraOverload(result.EditorCameraOverload);

                    EditorGlobals.ActiveGameCamera = null;
                    if (!string.IsNullOrEmpty(result.ActiveGameCameraNodeName))
                    {
                        EditorGlobals.ActiveGameCamera = FindCameraByNameInGraph(
                            graph, result.ActiveGameCameraNodeName);
                    }
                }

                RestoreNavigationAfterSceneReload(navSnapshot, previewNav);
                RestoreSelectionByName(selectedName);

                // Scene matches pre-play authored state — don't leave a false dirty from Stop/reload.
                graph.IsDirty = wasDirty;

                global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[S3DEditor] Play restore point applied.");
                _sceneViewWindow?.NotifySceneEnvironmentChanged();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[S3DEditor] Failed to apply play restore point: {ex.Message}");
            }
            finally
            {
                ClearPlayRestorePoint();
            }
        }

        private void ClearPlayRestorePoint()
        {
            _playRestoreJson = null;
            _playNavSnapshot = null;
            _playSelectedNodeName = null;
            _playNavPreview = false;
            _playRestoreWasDirty = false;
        }

        private void RestoreSelectionByName(string? selectedName)
        {
            if (EditorGlobals.CurrentGraph == null)
                return;

            if (string.IsNullOrEmpty(selectedName))
            {
                EditorGlobals.SelectedNode = null;
                EditorGlobals.SelectedObject = null;
                return;
            }

            GraphNode? newSelected = null;
            foreach (var root in EditorGlobals.CurrentGraph.Roots)
            {
                newSelected = FindNodeOrChildByName(root, selectedName);
                if (newSelected != null) break;
            }

            if (newSelected != null)
            {
                EditorGlobals.SelectedNode = newSelected;
                EditorGlobals.SelectedObject = newSelected;
            }
            else
            {
                EditorGlobals.SelectedNode = null;
                EditorGlobals.SelectedObject = null;
            }
        }

        private void EnterFullPlayChrome()
        {
            if (_fullPlayActive || _sceneViewWindow == null)
                return;

            _fullPlayActive = true;
            _fullPlayHostGroup = _sceneViewWindow.Parent as EditorTabGroup ?? _sceneViewTabGroup;

            if (_mainMenu != null) _mainMenu.IsVisible = false;
            if (_toolBar != null) _toolBar.IsVisible = false;
            if (_statusBar != null) _statusBar.IsVisible = false;
            if (_dockManager != null) _dockManager.IsVisible = false;

            if (_fullPlayHostGroup != null && _fullPlayHostGroup.Windows.Contains(_sceneViewWindow))
                _fullPlayHostGroup.RemoveWindow(_sceneViewWindow);
            else
                GameUI.RemoveFromParent(_sceneViewWindow);

            _sceneViewWindow.ShowTitleBar = false;
            _sceneViewWindow.IsTabbed = true; // suppress floating window chrome while fullscreen
            _sceneViewWindow.IsDraggable = false;
            _sceneViewWindow.IsResizable = false;
            _sceneViewWindow.IsInternal = true;
            _sceneViewWindow.ShowShadow = false;
            UI.AddEditorControl(_sceneViewWindow);
            UI.LayoutShellContent(_sceneViewWindow, Window.ClientSize.X, Window.ClientSize.Y);
        }

        private void ExitFullPlayChrome()
        {
            if (!_fullPlayActive || _sceneViewWindow == null)
                return;

            _fullPlayActive = false;

            // Detach without disposing (RemoveEditorControl would Dispose).
            UI.EditorRoots.Remove(_sceneViewWindow);
            UI.NotifyControlReparented(_sceneViewWindow);

            var host = _fullPlayHostGroup ?? _sceneViewTabGroup;
            _fullPlayHostGroup = null;

            if (host != null)
            {
                host.AddWindow(_sceneViewWindow);
            }
            else
            {
                _sceneViewWindow.ShowTitleBar = false;
                _sceneViewWindow.IsTabbed = true;
                _sceneViewWindow.IsInternal = true;
            }

            _sceneViewWindow.ShowShadow = true;

            if (_mainMenu != null) _mainMenu.IsVisible = true;
            if (_toolBar != null) _toolBar.IsVisible = true;
            if (_statusBar != null)
            {
                _statusBar.IsVisible = true;
                _statusBar.Size = new Vector2(Window.ClientSize.X, StatusBarHeight);
                _statusBar.Position = new Vector2(0, Window.ClientSize.Y - StatusBarHeight);
            }
            if (_dockManager != null)
                _dockManager.IsVisible = true;
            ApplyChromeLayout();
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);

            TryRestoreLastScene();

            float dt = (float)args.Time;
            TickBottomPinnedHeightAnim(dt);

            HandleSceneHotkeys();

            if (EditorGlobals.CurrentEditorMode == EditorMode.MeshEdit)
            {
                if (!MeshEditSession.IsTargetValid())
                    SetEditorMode(EditorMode.Scene);
                else
                    MeshEditSession.Tick();
            }

            // Update ScriptManager to process file system watcher compile events
            Vivid3D.Scripting.ScriptManager.Instance.Update();
            // Resonance .mod / .rl hot-reload
            VirtualEngine.Resonance.ResonanceSession.Current.Update();

            _totalTime += dt;

            // Shift+Esc stops PIE — plain Esc is reserved for the in-game pause / system menu.
            if (ProjectInfo.IsPlaySession
                && GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Escape)
                && (GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftShift)
                    || GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightShift)))
            {
                StopPlay();
            }

            if (ProjectInfo.IsPlaySession
                && GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.F1))
            {
                TogglePausePlay();
            }

            // F1 = pause in play; F8 = GC/FPS sample; F9 = profiler baseline (fullscreen Play OK).
            if (GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.F8))
            {
                StartEditorPerfSample(quiet: ProjectInfo.IsPlaySession);
            }
            if (GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.F9))
            {
                StartEditorProfilerCapture(quiet: ProjectInfo.IsPlaySession);
            }

            _sceneViewWindow?.UpdatePlayInputContext();

            // Paused: still render, but GameGraph.Update early-outs so simulation freezes.
            // A camera turn does not need a full graph walk; the viewport commits the editor camera itself.
            // RMB look only rotates the camera. The graph walk catches up on release.
            bool skipGraphForNavigation = !ProjectInfo.IsPlaySession
                && (Vivid3D.Draw.GameRenderer.EditorViewportNavigating
                    || Vivid3D.Draw.GameRenderer.EditorCameraLooking);
            if (!skipGraphForNavigation)
            {
                EditorGlobals.CurrentGraph?.BeginSimulationFrame();
                EditorGlobals.CurrentGraph?.Update(GameManager.ScaledDeltaTime(dt));
            }

            // Center-pick after sim + post-interaction WorldMatrix refresh (crate lids, etc.).
            if (ProjectInfo.CurrentRunMode == RunMode.Playing)
            {
                NodeInteractionSystem.UpdateCenterPick(allowClickInput: true);
            }

            // Play/paused: SceneView Render runs UpdateAnimationMatrices before BakeToECS.
            // Doing it here too walked the whole graph a second time every play frame.
            if (!ProjectInfo.IsPlaySession && !skipGraphForNavigation)
            {
                EditorGlobals.CurrentGraph?.UpdateAnimationMatrices();
            }

            UpdateToolbarHighlights();
            SyncContentChip();

            if (DocsCaptureSession.IsActive)
            {
                DocsCaptureSession.Tick(() => Window?.Close());
            }

            TickRecoveryAutosave(dt);
        }

        private void UpdateToolbarHighlights()
        {
            if (_btnOmni != null) _btnOmni.IsSelected = (EditorGlobals.EditMode == ObjectEditMode.Omni);
            if (_btnTranslate != null) _btnTranslate.IsSelected = (EditorGlobals.EditMode == ObjectEditMode.Translate);
            if (_btnRotate != null) _btnRotate.IsSelected = (EditorGlobals.EditMode == ObjectEditMode.Rotate);
            if (_btnScale != null) _btnScale.IsSelected = (EditorGlobals.EditMode == ObjectEditMode.Scale);
            if (_btnAlign != null) _btnAlign.IsSelected = (EditorGlobals.EditMode == ObjectEditMode.Align);
            if (_spaceSelector != null) _spaceSelector.SelectedValue = EditorGlobals.SpaceMode;
            if (_editorModeSelector != null) _editorModeSelector.SelectedValue = EditorGlobals.CurrentEditorMode;
            if (_selectModeSelector != null) _selectModeSelector.SelectedValue = EditorGlobals.CurrentSelectMode;
            if (_btnTranslateStep != null) _btnTranslateStep.IsSelected = GizmoGlobals.TranslateStepMode;
            if (_btnRotateStep != null) _btnRotateStep.IsSelected = GizmoGlobals.RotateStepMode;
            if (_btnTranslateStep != null)
                _btnTranslateStep.Tooltip = Loc.Tf("Translate step snap ({0})", GizmoGlobals.TranslateStepDegrees);
            if (_btnRotateStep != null)
                _btnRotateStep.Tooltip = Loc.Tf("Rotate step snap ({0}°)", GizmoGlobals.RotateStepDegrees);
            if (_btnPlay != null) _btnPlay.IsSelected = (ProjectInfo.CurrentRunMode == RunMode.Playing);
            if (_btnPause != null) _btnPause.IsSelected = (ProjectInfo.CurrentRunMode == RunMode.Paused);
            if (_btnStop != null) _btnStop.IsSelected = (ProjectInfo.CurrentRunMode == RunMode.Stopped);

            string themeName = GameUI.CurrentTheme?.Name ?? "Default";
            if (_toolbarThemeName != themeName)
            {
                _toolbarThemeName = themeName;
                ProceduralIcons.InvalidateTransportIcons();
                if (_btnPlay != null) _btnPlay.Icon = ProceduralIcons.Play32;
                if (_btnPause != null) _btnPause.Icon = ProceduralIcons.Pause32;
                if (_btnStop != null) _btnStop.Icon = ProceduralIcons.Stop32;
            }

            UpdateCameraSelector();
        }

        private void HandleSceneHotkeys()
        {
            if (ProjectInfo.IsPlaySession)
                return;

            // Del: allow with Properties NumberInput focused; block only real text editors.
            if (GameInput.IsKeyPressed(Keys.Delete))
            {
                if (EditorHotkeys.IsTypingText())
                    return;
                EditorNodeCommands.DeleteSelectedNode();
                return;
            }

            if (EditorHotkeys.IsTyping())
                return;

            // V toggles the scene-graph visibility scan. Ctrl+V stays paste.
            if (!EditorHotkeys.ControlDown && GameInput.IsKeyPressed(Keys.V))
            {
                _sceneGraphWindow?.ToggleVisScan();
                return;
            }

            if (!EditorHotkeys.ControlDown)
                return;

            if (GameInput.IsKeyPressed(Keys.S))
            {
                SaveScene();
                return;
            }
            if (GameInput.IsKeyPressed(Keys.D))
            {
                EditorNodeCommands.DuplicateSelectedNode();
                return;
            }
            if (GameInput.IsKeyPressed(Keys.C))
            {
                EditorNodeCommands.CopySelectedNode();
                return;
            }
            if (GameInput.IsKeyPressed(Keys.X))
            {
                EditorNodeCommands.CopySelectedNode();
                EditorNodeCommands.DeleteSelectedNode();
                return;
            }
            if (GameInput.IsKeyPressed(Keys.V))
            {
                EditorNodeCommands.PasteNode();
                return;
            }
            if (GameInput.IsKeyPressed(Keys.Space))
            {
                ToggleContentDrawer();
            }
        }

        private void ShowGizmoStepPopup(UIControl anchor, bool isRotation)
        {
            _activeStepPopup?.Close();
            _activeStepPopup = null;

            float current = isRotation ? GizmoGlobals.RotateStepDegrees : GizmoGlobals.TranslateStepDegrees;
            var popup = new IGizmoStepPopup(
                isRotation ? "Rotation snap (°)" : "Translation snap",
                current,
                isRotation);

            popup.OnClosed = () =>
            {
                if (_activeStepPopup == popup)
                    _activeStepPopup = null;
            };
            popup.OnApply = step =>
            {
                if (isRotation)
                    GizmoGlobals.RotateStepDegrees = step;
                else
                    GizmoGlobals.TranslateStepDegrees = step;
                UpdateToolbarHighlights();
            };

            Vector2 anchorPos = anchor.GetAbsolutePosition();
            popup.Position = anchorPos + new Vector2(-80f, anchor.Size.Y + 4f);

            float maxX = UI.Size.X - popup.Size.X - 8f;
            float maxY = UI.Size.Y - popup.Size.Y - 8f;
            popup.Position = new Vector2(
                Math.Clamp(popup.Position.X, 8f, Math.Max(8f, maxX)),
                Math.Clamp(popup.Position.Y, 8f, Math.Max(8f, maxY)));

            _activeStepPopup = popup;
            UI.AddOverlay(popup);
        }

        private void CreateTransformNode()
        {
            if (EditorGlobals.CurrentGraph == null) return;

            int index = 1;
            foreach (var root in EditorGlobals.CurrentGraph.Roots)
                index += CountTransformNodes(root);

            var node = new TransformNode
            {
                Name = index == 1 ? "Transform" : $"Transform {index}",
                LocalPosition = GetSpawnPosition(false)
            };
            EditorNodeCommands.AddCreatedNode(node);
        }

        private static int CountTransformNodes(GraphNode node)
        {
            int count = node is TransformNode ? 1 : 0;
            foreach (var child in node.Children)
            {
                if (child is GraphNode graphChild)
                    count += CountTransformNodes(graphChild);
            }
            return count;
        }

        private void CreateCameraNode()
        {
            if (EditorGlobals.CurrentGraph == null) return;
            
            // Count cameras to give a unique name
            var currentCameras = new List<CameraComponent>();
            FindCamerasInGraph(EditorGlobals.CurrentGraph, currentCameras);
            int index = currentCameras.Count + 1;

            var camNode = new GraphNode { Name = $"Camera {index}" };
            
            if (EditorGlobals.EditorCamera?.Owner != null)
            {
                camNode.LocalPosition = EditorGlobals.EditorCamera.Owner.WorldPosition + EditorGlobals.EditorCamera.Owner.Forward * 5.0f;
                camNode.LocalRotation = EditorGlobals.EditorCamera.Owner.LocalRotation;
            }
            else
            {
                camNode.LocalPosition = new Vector3(0, 2, 5);
            }

            camNode.AddComponent<CameraComponent>();
            EditorNodeCommands.AddCreatedNode(camNode);
        }

        private void CreateSoundNode()
        {
            if (EditorGlobals.CurrentGraph == null) return;

            var soundNode = new SoundNode
            {
                Name = "Sound",
                LocalPosition = GetSpawnPosition(false)
            };
            EditorNodeCommands.AddCreatedNode(soundNode);
        }

        private void CreateFPSControllerNode()
        {
            if (EditorGlobals.CurrentGraph == null) return;

            int index = 1;
            foreach (var root in EditorGlobals.CurrentGraph.Roots)
            {
                if (root is FPSController)
                    index++;
            }

            var fps = PrefabGen.CreateFPSController();
            fps.Name = index == 1 ? "FPS Controller" : $"FPS Controller {index}";

            Vector3 spawn = GetSpawnPosition(true);
            spawn.Y = fps.CapsuleHalfHeight;
            fps.LocalPosition = spawn;
            EditorNodeCommands.AddCreatedNode(fps);

            // Do not steal ActiveGameCamera from the scene cine camera (Camera 1, etc.).
            // Pick the FPS camera in the toolbar when gameplay should own the view.
            UpdateCameraSelector();
        }

        private void CreateCollisionBoxNode()
        {
            if (EditorGlobals.CurrentGraph == null) return;

            int index = 1;
            foreach (var root in EditorGlobals.CurrentGraph.Roots)
            {
                if (root is CollisionBoxNode)
                    index++;
            }

            var box = PrefabGen.CreateCollisionBox(1.0f);
            box.Name = index == 1 ? "Collision Box" : $"Collision Box {index}";
            Vector3 spawn = GetSpawnPosition(true);
            spawn.Y = box.HalfExtents.Y;
            box.LocalPosition = spawn;
            EditorNodeCommands.AddCreatedNode(box);
        }

        private void CreateWaterPlaneNode()
        {
            if (EditorGlobals.CurrentGraph == null) return;

            int index = 1;
            foreach (var root in EditorGlobals.CurrentGraph.Roots)
            {
                if (root.GetComponent<WaterComponent>() != null)
                    index++;
            }

            var water = PrefabGen.CreateWaterPlane();
            water.Name = index == 1 ? "Water Plane" : $"Water Plane {index}";
            Vector3 spawn = GetSpawnPosition(true);
            spawn.Y = 0f;
            water.LocalPosition = spawn;
            EditorNodeCommands.AddCreatedNode(water);
        }

        private Vector3 GetSpawnPosition(bool projectToGround)
        {
            if (EditorGlobals.EditorCamera?.Owner != null)
            {
                Vector3 pos = EditorGlobals.EditorCamera.Owner.WorldPosition + EditorGlobals.EditorCamera.Owner.Forward * 5.0f;
                if (projectToGround)
                {
                    pos.Y = 0f;
                }
                return pos;
            }
            return projectToGround ? new Vector3(0, 0, 0) : new Vector3(0, 2, 0);
        }

        private void CreateLightNode(Light3DType type)
        {
            if (EditorGlobals.CurrentGraph == null) return;

            var lightNode = new GraphNode { Name = $"{type} Light" };
            lightNode.LocalPosition = GetSpawnPosition(false);
            if (EditorGlobals.EditorCamera?.Owner != null)
            {
                lightNode.LocalRotation = EditorGlobals.EditorCamera.Owner.LocalRotation;
            }

            var lightComp = lightNode.AddComponent<GameLight3D>();
            lightComp.Type = type;
            lightComp.Intensity = 5.0f;
            lightComp.Range = 20.0f;
            lightComp.EnableVolumetric = false;
            // Temporary ODO stabilization: editor-created lights start shadowless so the
            // main ODO vis/resolve path can be inspected without entering the shadow path.
            lightComp.CastShadows = false;

            if (type == Light3DType.Spot)
            {
                lightComp.Intensity = 8.0f;
                lightComp.Range = 25.0f;
                lightComp.InnerAngle = 20.0f;  // Visible cone with smooth falloff
                lightComp.OuterAngle = 30.0f;
            }
            else if (type == Light3DType.Directional)
            {
                lightComp.Intensity = 1.5f;
                lightComp.Range = 1000.0f;
                // Tilt the directional light downward slightly so it lights the scene on creation
                lightNode.LocalRotation = OpenTK.Mathematics.Matrix4.CreateRotationX(
                    OpenTK.Mathematics.MathHelper.DegreesToRadians(-45f));
            }

            EditorNodeCommands.AddCreatedNode(lightNode);
        }

        private void CreatePrimitiveNode(string type)
        {
            if (EditorGlobals.CurrentGraph == null) return;

            GraphNode? primNode = null;
            if (type == "Cube") primNode = PrefabGen.CreateCube(1.0f);
            else if (type == "Sphere") primNode = PrefabGen.CreateSphere(0.5f);
            else if (type == "Plane") primNode = PrefabGen.CreatePlane(1.0f);
            else if (type == "Grid") primNode = PrefabGen.CreateGrid();
            else if (type == "Torus") primNode = PrefabGen.CreateTorus(0.8f, 0.2f);
            else if (type == "Capsule") primNode = PrefabGen.CreateCapsule(0.3f, 1.0f);
            else if (type == "Pyramid") primNode = PrefabGen.CreatePyramid(1.0f, 1.0f);

            if (primNode == null) return;

            primNode.LocalPosition = GetSpawnPosition(true);
            EditorNodeCommands.AddCreatedNode(primNode);
        }

        // -----------------------------------------------------------------------
        // Terrain creation

        private void OpenFlatTerrainDialog()
        {
            if (EditorGlobals.CurrentGraph == null) return;
            var dlg = new ITerrainFlatDialog();
            dlg.Position = new Vector2(Window.ClientSize.X / 2 - dlg.Size.X / 2,
                                       Window.ClientSize.Y / 2 - dlg.Size.Y / 2);
            dlg.OnCreate = (resX, resZ, worldW, worldD, heightScale) =>
                PlaceTerrainNode(new TerrainData(resX, resZ, worldW, worldD) { HeightScale = heightScale });
            UI.AddControl(dlg);
        }

        private void OpenHeightMapTerrainDialog()
        {
            if (EditorGlobals.CurrentGraph == null) return;
            var dlg = new ITerrainHeightMapDialog();
            dlg.Position = new Vector2(Window.ClientSize.X / 2 - dlg.Size.X / 2,
                                       Window.ClientSize.Y / 2 - dlg.Size.Y / 2);
            dlg.OnCreate = (srcData, srcW, srcH, worldW, worldD, heightScale, quality, smooth) =>
            {
                int res = TerrainData.TerrainHeightmapSettings.GridResolution(quality);
                var terrain = new TerrainData(res, res, worldW, worldD) { HeightScale = heightScale };
                terrain.LoadHeightmapData(srcData, srcW, srcH, quality, smooth);
                PlaceTerrainNode(terrain);
            };
            UI.AddControl(dlg);
        }

        private void OpenNoiseTerrainDialog()
        {
            if (EditorGlobals.CurrentGraph == null) return;
            var dlg = new ITerrainNoiseDialog();
            dlg.Position = new Vector2(Window.ClientSize.X / 2 - dlg.Size.X / 2,
                                       Window.ClientSize.Y / 2 - dlg.Size.Y / 2);
            dlg.OnCreate = (resX, resZ, worldW, worldD, heightScale, noiseSettings) =>
            {
                var terrain = new TerrainData(resX, resZ, worldW, worldD) { HeightScale = heightScale };
                terrain.ApplyNoise(noiseSettings);
                PlaceTerrainNode(terrain);
            };
            UI.AddControl(dlg);
        }

        /// <summary>
        /// Adds a constructed <see cref="TerrainData"/> node to the scene, selects it,
        /// and triggers a GPU bake.  Shadows cast and are received automatically because
        /// the terrain uses <see cref="MaterialTerrain"/> and ERenderable.CastShadows defaults to true.
        /// </summary>
        private void PlaceTerrainNode(TerrainData terrain)
        {
            terrain.Name = "Terrain";
            terrain.LocalPosition = Vector3.Zero;
            EditorNodeCommands.AddCreatedNode(terrain);
        }

        private void UpdateCameraSelector()
        {
            if (_cameraSelector == null || EditorGlobals.CurrentGraph == null) return;

            int structure = EditorGlobals.CurrentGraph.StructureVersion;
            if (structure != _cameraListStructureVersion)
            {
                var currentCameras = new List<CameraComponent>();
                FindCamerasInGraph(EditorGlobals.CurrentGraph, currentCameras);
                _cachedCameras = currentCameras;
                _cameraListStructureVersion = structure;
                var items = new List<string> { "None" };
                foreach (var cam in _cachedCameras)
                    items.Add(cam.Owner?.Name ?? "Unnamed Camera");
                _cameraSelector.Items = items;
            }

            // Update selected index to reflect EditorGlobals.ActiveGameCamera
            if (EditorGlobals.ActiveGameCamera == null)
            {
                _cameraSelector.SelectedIndex = 0;
            }
            else
            {
                int index = _cachedCameras.IndexOf(EditorGlobals.ActiveGameCamera);
                _cameraSelector.SelectedIndex = index >= 0 ? index + 1 : 0;
            }
        }

        private void FindCamerasInGraph(GameGraph graph, List<CameraComponent> list)
        {
            foreach (var root in graph.Roots)
            {
                if (root.Name == "Editor Camera" || root.IsEditorTransient) continue;
                FindCamerasInNode(root, list);
            }
        }

        private void FindCamerasInNode(GraphNode node, List<CameraComponent> list)
        {
            var cam = node.GetComponent<CameraComponent>();
            if (cam != null)
            {
                list.Add(cam);
            }
            foreach (var child in node.Children.OfType<GraphNode>())
            {
                FindCamerasInNode(child, list);
            }
        }

        private void UpdateActiveGameCameraFromSelection(int idx)
        {
            if (idx <= 0 || idx - 1 >= _cachedCameras.Count)
            {
                EditorGlobals.ActiveGameCamera = null;
            }
            else
            {
                EditorGlobals.ActiveGameCamera = _cachedCameras[idx - 1];
            }
        }

        public override void RenderState(FrameEventArgs args)
        {
            _uiRenderer?.Clear(new Vector4(0.04f, 0.04f, 0.05f, 1.0f));



            if (_uiRenderer != null)
            {
                // Editor GUI frames feed the GUI profiler (the play HUD and game UI have their own hooks).
                if (!_guiProfileDiagPrinted)
                {
                    _guiProfileDiagPrinted = true;
                    bool rlOn = ResonanceLang.Runtime.RlProfiling.Enabled;
                    bool setOn = global::Vivid3D.Core.EngineSettings.GuiProfileEnabled;
                    bool loaded = global::Vivid3D.Core.EngineSettings.Current != null;
                    bool profOn = global::Vivid3D.Core.GuiFrameProfiler.Enabled;
                    Console.WriteLine("[GuiProfile] editor diag: profiler=" + rlOn + " setting=" + setOn + " settingsLoaded=" + loaded + " enabled=" + profOn);
                }
                global::Vivid3D.Core.GuiFrameProfiler.BeginFrame();
                long guiT0 = System.Diagnostics.Stopwatch.GetTimestamp();
                _uiRenderer.Begin();

                // Draw header panel area (hidden during Full play)
                if (!_fullPlayActive)
                {
                    _uiRenderer.DrawRect(Vector2.Zero, new Vector2(Window.ClientSize.X, 60), new Vector4(0.08f, 0.08f, 0.1f, 1.0f), null);
                    _uiRenderer.DrawLine(new Vector2(0, 59), new Vector2(Window.ClientSize.X, 59), new Vector4(0.2f, 0.2f, 0.25f, 0.6f));
                }

                UI.Render(_uiRenderer);
                _uiRenderer.End();
                global::Vivid3D.Core.GuiFrameProfiler.NoteUi(
                    System.Diagnostics.Stopwatch.GetTimestamp() - guiT0,
                    global::Vivid3D.Draw.Draw2D.LastFrameFlushCount,
                    false);
                global::Vivid3D.Core.GuiFrameProfiler.EndFrame();
            }
        }

        private bool _guiProfileDiagPrinted;

        private void OnHdrPresentModeChanged()
        {
            try
            {
                _uiRenderer?.RecreateSwapchainPipelines();
                VulkanRTManager.Current?.EnsurePresentTargetFormat();
            }
            catch (Exception ex)
            {
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[S3DEditor] HDR present mode change: {ex.Message}");
            }
        }

        public override void ResizeState(ResizeEventArgs e)
        {
            base.ResizeState(e);
            GameManager.ScreenSize = new Vector2(e.Width, e.Height);
            _uiRenderer?.Resize(e.Width, e.Height);

            if (_fullPlayActive && _sceneViewWindow != null)
            {
                UI.LayoutShellContent(_sceneViewWindow, e.Width, e.Height);
                return;
            }

            ApplyChromeLayout();
        }

        private GraphNode? FindNodeOrChildByName(GraphNode parent, string name)
        {
            if (parent.Name == name) return parent;
            foreach (var child in parent.Children.OfType<GraphNode>())
            {
                var found = FindNodeOrChildByName(child, name);
                if (found != null) return found;
            }
            return null;
        }

        private void OnMemoryExhausted(string detail)
        {
            GameUI? ui = UI ?? GameManager.CurrentUI;
            if (ui == null)
            {
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[S3DEditor] Out of memory and no UI — closing.");
                Window.Close();
                return;
            }

            IMemoryExhaustedDialog.Show(ui, detail, choice =>
            {
                if (choice == MemoryExhaustedChoice.SaveAndExit)
                {
                    SaveScene(() => Window.Close());
                    return;
                }
                if (choice == MemoryExhaustedChoice.Exit)
                {
                    Window.Close();
                    return;
                }
                MemoryPressure.ResetPromptGuard();
            });
        }

        private void OnScriptsReloaded()
        {
            if (_mainMenu != null && _editorPluginManager != null)
                _editorPluginManager.Refresh(_mainMenu, ShowWindow);
            RefreshCameraOverloads();

            if (EditorGlobals.CurrentGraph == null) return;

            bool wasPlaying = ProjectInfo.IsPlaySession
                || EditorGlobals.CurrentGraph.State == GraphState.Playing
                || EditorGlobals.CurrentGraph.State == GraphState.Paused;

            global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[S3DEditor] Scripts recompiled. Reloading scene graph to update type references...");

            string? selectedName = EditorGlobals.SelectedObject is GraphNode gn ? gn.Name : null;
            var navSnapshot = EditorGlobals.CurrentGraph.NavMesh != null && EditorGlobals.CurrentGraph.NavMesh.Vertices.Count > 0
                ? NavigationSerializer.FromGraph(EditorGlobals.CurrentGraph, NavigationEditor.Settings)
                : null;
            bool previewNav = NavigationEditor.PreviewNav;

            try
            {
                if (wasPlaying)
                    EditorGlobals.CurrentGraph.Stop();

                // Save scene to an in-memory JSON string
                string json = Vivid3D.Core.SceneSerializer.SaveSceneToString(
                    EditorGlobals.CurrentGraph,
                    EditorGlobals.ActiveGameCamera,
                    _sceneViewWindow?.EditorCameraNode,
                    EditorGlobals.EditorCameraYaw,
                    EditorGlobals.EditorCameraPitch,
                    GetCurrentNavigationPath());

                // Load scene from the JSON string (re-instantiates everything under the new assembly types)
                var result = Vivid3D.Core.SceneSerializer.LoadSceneFromJson(
                    EditorGlobals.CurrentGraph,
                    json,
                    _sceneViewWindow?.GameRenderer,
                    EditorGlobals.CurrentScenePath ?? "");

                if (result != null)
                {
                    if (_sceneViewWindow?.EditorCameraNode != null)
                    {
                        if (result.EditorCameraPosition.HasValue)
                        {
                            _sceneViewWindow.EditorCameraNode.LocalPosition = result.EditorCameraPosition.Value;
                        }
                        EditorGlobals.EditorCameraYaw = result.EditorCameraYaw;
                        EditorGlobals.EditorCameraPitch = result.EditorCameraPitch;
                        _sceneViewWindow.EditorCameraNode.LocalRotation = 
                            Matrix4.CreateRotationX(result.EditorCameraPitch) * 
                            Matrix4.CreateRotationY(result.EditorCameraYaw);
                    }
                ApplySceneCameraOverload(result.EditorCameraOverload);

                    EditorGlobals.ActiveGameCamera = null;
                    if (!string.IsNullOrEmpty(result.ActiveGameCameraNodeName))
                    {
                        EditorGlobals.ActiveGameCamera = FindCameraByNameInGraph(EditorGlobals.CurrentGraph, result.ActiveGameCameraNodeName);
                    }
                }

                RestoreNavigationAfterSceneReload(navSnapshot, previewNav);

                // Restore selection if possible
                RestoreSelectionByName(selectedName);

                if (wasPlaying)
                {
                    ProjectInfo.CurrentRunMode = RunMode.Playing;
                    _sceneViewWindow?.BindParticleFxForPlay();
                    _sceneViewWindow?.OnEditorPlayStarted();
                    EditorGlobals.CurrentGraph.Play();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[S3DEditor] Error during scene reload after compilation: {ex.Message}");
            }
        }

        public override void DestroyState()
        {
            _editorDestroying = true;
            _sceneLoadCancelled = true;
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[S3DEditor] DestroyState begin");

            // Persist last open scene before tearing down (covers quit while still in S3DEditor).
            try
            {
                if (!string.IsNullOrWhiteSpace(EditorGlobals.CurrentScenePath))
                    EditorGlobals.RememberOpenScene(EditorGlobals.CurrentScenePath);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[S3DEditor] RememberOpenScene on exit failed: {ex.Message}");
            }

            // Unblock any in-flight LoadScene RunOnMain waits and drain completion posts.
            WaitForSceneLoadToSettle();
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[S3DEditor] DestroyState: scene load settled");

            MemoryPressure.Exhausted -= OnMemoryExhausted;
            EngineSettings.Changed -= OnEngineSettingsChanged;
            Vivid3D.Scripting.ScriptManager.Instance.OnScriptsReloaded -= OnScriptsReloaded;

            if (_fullPlayActive || ProjectInfo.IsPlaySession)
                StopPlay();
            else if (EditorGlobals.CurrentGraph?.State == GraphState.Playing
                     || EditorGlobals.CurrentGraph?.State == GraphState.Paused)
                EditorGlobals.CurrentGraph.Stop();

            try { EditorGlobals.ClearSelection(); } catch { }

            // Drain SceneView frames + drop present/env hooks before any graph/GPU teardown.
            try { _sceneViewWindow?.BeginEditorTeardown(); }
            catch (Exception ex) { global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[S3DEditor] BeginEditorTeardown: {ex.Message}"); }

            // Stop rain loop + clear scene render statics before GPU teardown (otherwise
            // OpenAL keeps looping and leftover EnvironmentHdrPath sticks the next session).
            try { Vivid3D.Audio.RainWeatherAudio.Stop(); } catch { }
            try { GameRenderer.ResetSceneRenderSettingsToDefaults(); } catch { }
            EditorGlobals.IsSceneLoading = false;

            // Clear graph + GPU scene caches before undock/dispose (same order as New Scene).
            // Do not RequestEnvironmentHdrReload here — that rebinds descriptors and can LoadTexture.
            try
            {
                var graph = EditorGlobals.CurrentGraph;
                if (graph != null)
                {
                    ParticleFXNode.UnbindAllInGraph(graph);
                    graph.GizmoRoots.Clear();
                    graph.Roots.Clear();
                }
            }
            catch (Exception ex)
            {
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[S3DEditor] Graph clear on exit: {ex.Message}");
            }

            try { GameRenderer.ReleaseSceneGpuResources(); }
            catch (Exception ex)
            {
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[S3DEditor] ReleaseSceneGpuResources: {ex.Message}");
            }
            try
            {
                ResourceManager.ClearModelCache();
                ResourceManager.PurgeSceneTextureCache();
            }
            catch (Exception ex)
            {
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[S3DEditor] cache purge on exit: {ex.Message}");
            }

            if (_contentBrowser != null) { Vivid3D.UI.GameUI.EnsureFullyUndocked(_contentBrowser); }
            if (_sceneGraphWindow != null) { Vivid3D.UI.GameUI.EnsureFullyUndocked(_sceneGraphWindow); }
            if (_propertiesWindow != null) { Vivid3D.UI.GameUI.EnsureFullyUndocked(_propertiesWindow); }
            if (_sceneViewWindow != null) { Vivid3D.UI.GameUI.EnsureFullyUndocked(_sceneViewWindow); }
            if (_lightmapperDialog != null) { Vivid3D.UI.GameUI.EnsureFullyUndocked(_lightmapperDialog); }
            if (_csgToolsDialog != null) { Vivid3D.UI.GameUI.EnsureFullyUndocked(_csgToolsDialog); }
            if (_sceneOptimizerDialog != null) { Vivid3D.UI.GameUI.EnsureFullyUndocked(_sceneOptimizerDialog); }
            if (_blendSpaceEditor != null) { Vivid3D.UI.GameUI.EnsureFullyUndocked(_blendSpaceEditor); }
            if (_conversationEditor != null) { Vivid3D.UI.GameUI.EnsureFullyUndocked(_conversationEditor); }
            if (_eventEditor != null) { Vivid3D.UI.GameUI.EnsureFullyUndocked(_eventEditor); }
            if (_stateEditor != null) { Vivid3D.UI.GameUI.EnsureFullyUndocked(_stateEditor); }
            if (_cinematicEditor != null) { Vivid3D.UI.GameUI.EnsureFullyUndocked(_cinematicEditor); }
            if (_consoleWindow != null) { _consoleWindow.Unregister(); Vivid3D.UI.GameUI.EnsureFullyUndocked(_consoleWindow); }

            // Drain in-flight SceneView work before device idle / dispose.
            try { GlobalWindows.SceneView?.GameRenderer?.Wait(); } catch { }

            try { VulkanEngine.Context?.SafeDeviceWaitIdle(); }
            catch (Exception ex)
            {
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[S3DEditor] SafeDeviceWaitIdle: {ex.Message}");
            }

            EditorGlobals.CurrentGraph = null;

            // Tear down scene GPU resources before the UI renderer (shared Vulkan device).
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[S3DEditor] DestroyState: disposing SceneView");
            try { GlobalWindows.SceneView?.Dispose(); } catch (Exception ex)
            {
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[S3DEditor] SceneView dispose: {ex.Message}");
            }
            GlobalWindows.SceneView = null;
            GlobalWindows.SceneGraph = null;
            GlobalWindows.Properties = null;
            GlobalWindows.ContentBrowser = null;
            GlobalWindows.ConsoleWindow = null;

            if (_sceneViewWindow != null)
                _sceneViewWindow.ShowToolOverlay = false;
            _sceneViewWindow = null;
            _sceneGraphWindow = null;
            _propertiesWindow = null;
            _contentBrowser = null;
            _consoleWindow = null;
            _lightmapperDialog = null;
            _csgToolsDialog = null;
            _sceneOptimizerDialog = null;
            _blendSpaceEditor = null;
            _conversationEditor = null;
            _eventEditor = null;
            _stateEditor = null;
            _cinematicEditor = null;

            _uiRenderer?.Dispose();
            _uiRenderer = null;
            HdrDisplay.OnPresentModeChanged -= OnHdrPresentModeChanged;

            if (UI.Dock == _dockManager)
            {
                UI.Dock = null;
            }

            WindowDockManager.AfterLayoutApplied -= OnDockLayoutApplied;

            if (_dockManager != null)
            {
                _dockManager.Dispose();
                _dockManager = null;
            }

            if (UI.MainMenu == _mainMenu) UI.MainMenu = null;
            if (UI.ToolBar == _toolBar) UI.ToolBar = null;
            if (UI.StatusBar == _statusBar) UI.StatusBar = null;
            _statusBar = null;
            _bottomTabGroup = null;
            if (_contentDrawer != null)
            {
                _contentDrawer.Detach();
                UI.Overlays.Remove(_contentDrawer);
                _contentDrawer = null;
            }

            NavigationEditor.ResetAll();
            NavigationEditor.OnSceneGraphChanged = null;
            MeshEditSession.End();
            MeshEditOverlay.Reset();
            MeshEditingProperties.Unpin();

            global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[S3DEditor] DestroyState done");
            base.DestroyState();
        }

        /// <summary>
        /// Cancel an in-flight async scene load and pump <see cref="GameUI.Post"/> until it settles,
        /// so Exit Editor cannot deadlock on RunOnMain Wait or dispose mid-callback.
        /// </summary>
        private void WaitForSceneLoadToSettle()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            const int timeoutMs = 8000;
            while (_sceneLoadBusy && sw.ElapsedMilliseconds < timeoutMs)
            {
                try { UI?.FlushPostedActions(); }
                catch { }
                Thread.Sleep(10);
            }

            try { UI?.FlushPostedActions(); }
            catch { }

            if (_sceneLoadBusy)
            {
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[S3DEditor] Scene load still busy after cancel timeout — continuing teardown.");
                _sceneLoadBusy = false;
                EditorGlobals.IsSceneLoading = false;
            }
        }

        private void OpenLightmapper()
        {
            if (_lightmapperDialog == null)
            {
                _lightmapperDialog = new ILightmapperDialog();
                _lightmapperDialog.Position = new Vector2(Window.ClientSize.X / 2 - 150, Window.ClientSize.Y / 2 - 100);
                _lightmapperDialog.OnCreate = (quality, useGI) =>
                {
                    // Detailed bake start (incl. density) is logged from ILightmapperDialog.
                };
                UI.AddControl(_lightmapperDialog);
            }
            else
            {
                _lightmapperDialog.IsVisible = !_lightmapperDialog.IsVisible;
                _lightmapperDialog.IsEnabled = _lightmapperDialog.IsVisible;
            }
        }

        private void OpenCsgTools()
        {
            if (_csgToolsDialog == null)
            {
                _csgToolsDialog = new ICSGToolsDialog();
                _csgToolsDialog.Position = new Vector2(Window.ClientSize.X / 2 - 235, Window.ClientSize.Y / 2 - 145);
                _csgToolsDialog.OnProcess = (_, _, _) =>
                {
                    _sceneViewWindow?.GameRenderer?.InvalidateCache();
                    _sceneViewWindow?.GameRenderer?.Bake(EditorGlobals.CurrentGraph);
                };
                UI.AddControl(_csgToolsDialog);
            }
            else
            {
                _csgToolsDialog.IsVisible = !_csgToolsDialog.IsVisible;
                _csgToolsDialog.IsEnabled = _csgToolsDialog.IsVisible;
            }
        }

        private void OpenSceneOptimizer()
        {
            if (_sceneOptimizerDialog == null)
            {
                _sceneOptimizerDialog = new ISceneOptimizerDialog();
                _sceneOptimizerDialog.Position = new Vector2(
                    Window.ClientSize.X / 2 - _sceneOptimizerDialog.Size.X / 2,
                    Window.ClientSize.Y / 2 - _sceneOptimizerDialog.Size.Y / 2);
                _sceneOptimizerDialog.OnSceneOptimized = () =>
                {
                    _sceneViewWindow?.GameRenderer?.InvalidateCache();
                    _sceneViewWindow?.GameRenderer?.Bake(EditorGlobals.CurrentGraph);
                };
                UI.AddControl(_sceneOptimizerDialog);
            }
            else
            {
                _sceneOptimizerDialog.IsVisible = !_sceneOptimizerDialog.IsVisible;
                _sceneOptimizerDialog.IsEnabled = _sceneOptimizerDialog.IsVisible;
            }
        }

        private static void RestoreNavigationAfterSceneReload(
            NavigationSerializer.NavigationData? navSnapshot,
            bool previewNav)
        {
            var graph = EditorGlobals.CurrentGraph;
            if (graph == null || navSnapshot == null || navSnapshot.Vertices.Count == 0)
                return;

            if (graph.NavMesh != null && graph.NavMesh.Vertices.Count > 0)
                return;

            NavigationSerializer.ApplyToGraph(graph, navSnapshot);
            navSnapshot.BakeSettings.ApplyTo(NavigationEditor.Settings);
            NavigationEditor.SetPreviewNav(graph, previewNav);
        }

        private static string? GetCurrentNavigationPath()
        {
            if (string.IsNullOrEmpty(EditorGlobals.CurrentScenePath))
                return null;

            return Vivid3D.Core.ResourceManager.GetNavigationRelativePath(EditorGlobals.CurrentScenePath);
        }

        private void RebuildRendererAfterNavChange()
        {
            if (EditorGlobals.CurrentGraph == null || _sceneViewWindow == null)
                return;

            _sceneViewWindow.GameRenderer?.InvalidateCache();
            // Immediate ECS sync so the overlay can appear this frame…
            _sceneViewWindow.GameRenderer?.SyncFromGraph(EditorGlobals.CurrentGraph);
            // …and a deferred full Bake for GPU mesh upload when the frame is idle.
            _sceneViewWindow.RequestDeferredBake(EditorGlobals.CurrentGraph);
        }

        private void OnEngineSettingsChanged()
        {
            // Settings are already saved by EngineSettings setters for future loads.
            // AA / GamePlayer resolution are applied inside EngineSettings.NotifyChanged.
            // SettingsMenu Apply owns the chunked rebuild + progress bar — skip the sync path.
            if (!EngineSettings.SuppressTextureRebuildOnChanged)
            {
                ResourceManager.RebuildQualityScaledTextures(EditorGlobals.CurrentGraph);
                if (ProjectInfo.CurrentRunMode == RunMode.Playing
                    && CurrentScene.Graph != null
                    && !ReferenceEquals(CurrentScene.Graph, EditorGlobals.CurrentGraph))
                {
                    ResourceManager.RebuildQualityScaledTextures(CurrentScene.Graph);
                }
            }

            var graph = EditorGlobals.CurrentGraph;
            if (graph != null)
            {
                var rt = VulkanRTManager.Current;
                if (rt != null)
                {
                    foreach (var root in graph.Roots)
                        PrewarmNodeMaterials(root, rt);
                }

                _sceneViewWindow?.GameRenderer?.InvalidateCache();
                _sceneViewWindow?.GameRenderer?.Bake(graph);
            }

            EditorConsole.WriteLine(
                $"Engine settings → Tex={EngineSettings.Current.TextureQuality}, " +
                $"Shader={EngineSettings.Current.ShaderQuality}, " +
                $"Shadow={EngineSettings.Current.ShadowQuality}, " +
                $"3D AA={EngineSettings.FormatAntiAliasing(EngineSettings.Current.SceneAntiAliasing)}, " +
                $"GUI AA={EngineSettings.FormatAntiAliasing(EngineSettings.Current.GuiAntiAliasing)}; textures rebuilt.",
                0.55f, 0.85f, 1f);
        }

        private static void PrewarmNodeMaterials(GraphNode node, VulkanRTManager rt)
        {
            foreach (var comp in node.Components)
            {
                if (comp is StaticMeshComponent sm)
                {
                    if (sm.Material is MaterialPBR pbr)
                    {
                        rt.GetOrImportTexture(pbr.AlbedoMap);
                        rt.GetOrImportTexture(pbr.NormalMap);
                        rt.GetOrImportTexture(pbr.MetallicMap);
                        rt.GetOrImportTexture(pbr.RoughnessMap);
                        rt.GetOrImportTexture(pbr.AOMap);
                        rt.GetOrImportTexture(pbr.EmissiveMap);
                        rt.GetOrImportTexture(pbr.HeightMap);
                        rt.GetOrImportTexture(pbr.LightmapMap);
                    }
                    else if (sm.Material is MaterialSimple simple)
                    {
                        rt.GetOrImportTexture(simple.DiffuseTexture);
                        rt.GetOrImportTexture(simple.NormalMap);
                    }
                }
                else if (comp is SkeletalMeshComponent sk && sk.Material is MaterialPBR skPbr)
                {
                    rt.GetOrImportTexture(skPbr.AlbedoMap);
                    rt.GetOrImportTexture(skPbr.NormalMap);
                    rt.GetOrImportTexture(skPbr.MetallicMap);
                    rt.GetOrImportTexture(skPbr.RoughnessMap);
                    rt.GetOrImportTexture(skPbr.AOMap);
                    rt.GetOrImportTexture(skPbr.EmissiveMap);
                    rt.GetOrImportTexture(skPbr.HeightMap);
                    rt.GetOrImportTexture(skPbr.LightmapMap);
                }
            }

            foreach (var child in node.Children.OfType<GraphNode>())
                PrewarmNodeMaterials(child, rt);
        }

        private void OpenSettings(SettingsPage page, bool toggle = true)
        {
            bool created = false;
            if (_settingsWindow == null)
            {
                _settingsWindow = new ISettingsWindow();
                _settingsWindow.Position = new Vector2(Window.ClientSize.X / 2f - 430f, Window.ClientSize.Y / 2f - 280f);
                UI.AddControl(_settingsWindow);
                created = true;
            }
            if (!created && toggle && _settingsWindow.IsVisible && _settingsWindow.ActivePage == page)
            {
                _settingsWindow.IsVisible = false;
                _settingsWindow.IsEnabled = false;
                return;
            }
            _settingsWindow.Show(page);
        }

        private void OpenRenderSettings() => OpenSettings(SettingsPage.Render);

        private void StartArrayModifier()
        {
            var node = EditorNodeCommands.GetSelectedSceneNode();
            if (node == null || node is SceneFolderNode)
                return;

            var modifier = new ArrayModifier(node);
            ModifierSession.Begin(modifier);
            ShowWindow(_propertiesWindow);
        }

        private void StartBevelModifier()
        {
            var node = EditorNodeCommands.GetSelectedSceneNode();
            if (node == null || node is SceneFolderNode)
                return;

            if (node.GetComponent<StaticMeshComponent>()?.Mesh == null)
            {
                Console.WriteLine("[Bevel] Selected node has no static mesh.");
                return;
            }

            var modifier = new BevelModifier(node);
            if (!modifier.CaptureBaseFromSource())
            {
                Console.WriteLine("[Bevel] Could not capture base mesh.");
                return;
            }

            ModifierSession.Begin(modifier);
            ShowWindow(_propertiesWindow);
        }

        /// <summary>Mesh → Flip Normals: negate every packed vertex normal on the selected mesh.</summary>
        private void FlipSelectedMeshNormals()
        {
            var node = EditorNodeCommands.GetSelectedSceneNode();
            if (node == null || node is SceneFolderNode)
            {
                Console.WriteLine("[Mesh] Flip Normals: select a mesh node first.");
                return;
            }

            NodeComponent? comp = (NodeComponent?)node.GetComponent<StaticMeshComponent>()
                ?? node.GetComponent<SkeletalMeshComponent>();
            Mesh? mesh = comp switch
            {
                StaticMeshComponent sm => sm.Mesh,
                SkeletalMeshComponent sk => sk.Mesh,
                _ => null
            };
            if (comp == null || mesh?.Vertices == null || mesh.Vertices.Length == 0)
            {
                Console.WriteLine("[Mesh] Flip Normals: selected node has no mesh.");
                return;
            }

            Mesh working = mesh;
            Mesh? previous = null;
            var graph = EditorGlobals.CurrentGraph;
            if (graph != null && CountSceneMeshUsers(graph, mesh) > 1)
            {
                previous = mesh;
                var vertsClone = (Vertex[])mesh.Vertices.Clone();
                var idxClone = mesh.Indices != null ? (uint[])mesh.Indices.Clone() : Array.Empty<uint>();
                working = new Mesh(vertsClone, idxClone);
                if (comp is StaticMeshComponent smAssign)
                {
                    smAssign.Mesh = working;
                    smAssign.EntityID = -1;
                }
                else if (comp is SkeletalMeshComponent skAssign)
                {
                    skAssign.Mesh = working;
                    skAssign.EntityID = -1;
                }
            }

            Vertex[] oldVerts = (Vertex[])working.Vertices.Clone();
            Vertex[] newVerts = (Vertex[])working.Vertices.Clone();
            for (int i = 0; i < newVerts.Length; i++)
            {
                Vector3 n = Vertex.UnpackNormal(newVerts[i].PackedNormal);
                newVerts[i].PackedNormal = Vertex.PackNormal(-n);
            }

            working.ReplaceGeometry(newVerts, working.Indices ?? Array.Empty<uint>());
            MeshEditTransform.NotifyMeshGpu(working);
            if (comp.Owner != null)
                comp.Owner.HasMoved = true;

            HistoryManager.PushExecuted(new MeshEditGeomCommand(
                comp, previous, working, oldVerts, newVerts, "Flip Normals"));
            Console.WriteLine($"[Mesh] Flip Normals: flipped {newVerts.Length} vertex normal(s) on '{node.Name}'.");
        }

        private static int CountSceneMeshUsers(GameGraph graph, Mesh mesh)
        {
            int n = 0;
            foreach (GraphNode root in graph.Roots)
                CountSceneMeshUsers(root, mesh, ref n);
            return n;
        }

        private static void CountSceneMeshUsers(GraphNode node, Mesh mesh, ref int n)
        {
            foreach (var c in node.Components)
            {
                if (c is StaticMeshComponent sm && ReferenceEquals(sm.Mesh, mesh))
                    n++;
                else if (c is SkeletalMeshComponent sk && ReferenceEquals(sk.Mesh, mesh))
                    n++;
            }

            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                    CountSceneMeshUsers(gn, mesh, ref n);
            }
        }


        private void OpenNavigation()
        {
            var graph = EditorGlobals.CurrentGraph;
            // Upgrade legacy overlays and refresh preview whenever the tool opens with nav data.
            NavigationEditor.EnsureVulkanDebugOverlay(graph);
            if (graph?.NavMesh != null && graph.NavMesh.Vertices.Count > 0)
            {
                if (!NavigationEditor.PreviewNav)
                    NavigationEditor.SetPreviewNav(graph, true);
                else
                    NavigationEditor.RebuildDebugOverlay(graph);
            }

            if (_navigationDialog == null)
            {
                _navigationDialog = new INavigationDialog();
                _navigationDialog.Position = new Vector2(
                    Window.ClientSize.X / 2f - _navigationDialog.Size.X / 2f,
                    Window.ClientSize.Y / 2f - _navigationDialog.Size.Y / 2f);
                UI.AddControl(_navigationDialog);
            }
            else
            {
                _navigationDialog.IsVisible = !_navigationDialog.IsVisible;
                _navigationDialog.IsEnabled = _navigationDialog.IsVisible;
                if (_navigationDialog.IsVisible)
                    _navigationDialog.PullSettingsFromEditor();
            }
        }

        private void OpenPhysics()
        {
            if (_physicsDialog == null)
            {
                _physicsDialog = new IPhysicsDialog();
                _physicsDialog.Position = new Vector2(
                    Window.ClientSize.X / 2f - _physicsDialog.Size.X / 2f,
                    Window.ClientSize.Y / 2f - _physicsDialog.Size.Y / 2f);
                UI.AddControl(_physicsDialog);
            }
            else
            {
                _physicsDialog.IsVisible = !_physicsDialog.IsVisible;
                _physicsDialog.IsEnabled = _physicsDialog.IsVisible;
            }
        }

        private void OpenTerrainTools()
        {
            EnsureTerrainToolsWindow();
            _terrainToolsWindow!.IsVisible = !_terrainToolsWindow.IsVisible;
            _terrainToolsWindow.IsEnabled  = _terrainToolsWindow.IsVisible;

            // Keep editor mode in sync with window visibility
            SetEditorMode(_terrainToolsWindow.IsVisible ? EditorMode.Terrain : EditorMode.Scene);
        }

        private void OpenDecalEditor()
        {
            EnsureDecalEditorWindow();
            _decalEditorWindow!.IsVisible = !_decalEditorWindow.IsVisible;
            _decalEditorWindow.IsEnabled = _decalEditorWindow.IsVisible;
            SetEditorMode(_decalEditorWindow.IsVisible ? EditorMode.DecalPainter : EditorMode.Scene);
        }

        /// <param name="quiet">
        /// When true (fullscreen Play), skip modal dialogs — report still writes to disk and opens when done.
        /// </param>
        private void StartEditorPerfSample(bool quiet = false)
        {
            GameUI? ui = UI ?? GameManager.CurrentUI;
            if (EditorPerfSample.IsRunning)
            {
                if (!quiet && ui != null)
                    IMessageBox.Show(ui, Loc.T("Perf Sample"), Loc.T("A capture is already running — wait for it to finish."));
                Console.WriteLine("[EditorPerfSample] Already running — wait for finish.");
                return;
            }

            EditorPerfSample.OnCompleted = (title, body) =>
            {
                try
                {
                    if (!quiet)
                    {
                        GameUI? boxUi = UI ?? GameManager.CurrentUI;
                        if (boxUi != null)
                            IMessageBox.Show(boxUi, Loc.T(title), body);
                    }
                }
                catch { /* ignore */ }
                EditorPerfSample.OpenLastReport();
            };

            if (!EditorPerfSample.Start(EditorPerfSample.DefaultDurationSeconds))
            {
                if (!quiet && ui != null)
                    IMessageBox.Show(ui, Loc.T("Perf Sample"), Loc.T("Could not start capture."));
                return;
            }

            if (!quiet && ui != null)
            {
                IMessageBox.Show(ui, Loc.T("Perf Sample"),
                    Loc.T("Capturing for 5 seconds.\nKeep Properties + Scene Graph open; idle or gentle orbit is fine.\nA report will open when done."));
            }
            else
            {
                Console.WriteLine("[EditorPerfSample] Capturing 5s (Play/fullscreen) — report opens when done.");
            }
        }

        /// <param name="quiet">Skip modals in fullscreen Play; report still opens when done.</param>
        private void StartEditorProfilerCapture(bool quiet = false)
        {
            GameUI? ui = UI ?? GameManager.CurrentUI;
            if (EditorProfilerCapture.IsRunning)
            {
                if (!quiet && ui != null)
                    IMessageBox.Show(ui, Loc.T("Profiler Capture"), Loc.T("A capture is already running — wait for it to finish."));
                Console.WriteLine("[EditorProfilerCapture] Already running — wait for finish.");
                return;
            }

            EditorProfilerCapture.OnCompleted = (title, body) =>
            {
                try
                {
                    if (!quiet)
                    {
                        GameUI? boxUi = UI ?? GameManager.CurrentUI;
                        if (boxUi != null)
                            IMessageBox.Show(boxUi, Loc.T(title), body);
                    }
                }
                catch { /* ignore */ }
                EditorProfilerCapture.OpenLastReport();
            };

            if (!EditorProfilerCapture.Start(EditorProfilerCapture.DefaultDurationSeconds))
            {
                if (!quiet && ui != null)
                    IMessageBox.Show(ui, Loc.T("Profiler Capture"), Loc.T("Could not start capture."));
                return;
            }

            if (!quiet && ui != null)
            {
                IMessageBox.Show(ui, Loc.T("Profiler Capture"),
                    Loc.T("Capturing CPU frame breakdown for 5 seconds.\nA report will open when done."));
            }
            else
            {
                Console.WriteLine("[EditorProfilerCapture] Capturing 5s (Play/fullscreen) — report opens when done.");
            }
        }

        private void OnDockLayoutApplied()
        {
            _terrainToolsWindow = VirtualEditor.UI.ITerrainTools.GetOrCreate();
            if (EditorGlobals.CurrentEditorMode == EditorMode.DecalPainter)
                _decalEditorWindow = VirtualEditor.UI.IDecalEditor.GetOrCreate();

            if (EditorGlobals.CurrentEditorMode == EditorMode.Terrain)
            {
                if (EditorGlobals.ActiveTerrain == null && EditorGlobals.CurrentGraph != null)
                    EditorGlobals.ActiveTerrain = FindFirstTerrain(EditorGlobals.CurrentGraph);
                _terrainToolsWindow.RefreshLayers();
            }

            UpdateToolbarHighlights();
            ConfigureBottomAutoHide();
        }

        private void EnsureTerrainToolsWindow()
        {
            _terrainToolsWindow = VirtualEditor.UI.ITerrainTools.GetOrCreate();

            // Only add to the root UI when the window is not already parented/docked
            // somewhere. Using a flag here would fail: the docking system re-parents the
            // window without notifying us, so the flag would stay true and the window
            // would never be re-added. Mirroring the ShowWindow() pattern is correct.
            if (_terrainToolsWindow.Parent == null
                && !UI.Roots.Contains(_terrainToolsWindow)
                && !UI.EditorRoots.Contains(_terrainToolsWindow))
            {
                _terrainToolsWindow.Position = new Vector2(Window.ClientSize.X - 330, 80);
                UI.AddControl(_terrainToolsWindow);
            }
        }

        private void EnsureDecalEditorWindow()
        {
            _decalEditorWindow = VirtualEditor.UI.IDecalEditor.GetOrCreate();
            if (_decalEditorWindow.Parent == null
                && !UI.Roots.Contains(_decalEditorWindow)
                && !UI.EditorRoots.Contains(_decalEditorWindow))
            {
                _decalEditorWindow.Position = new Vector2(Window.ClientSize.X - 330, 80);
                UI.AddControl(_decalEditorWindow);
            }
        }

        /// <summary>
        /// Central place to switch EditorMode.  Updates <see cref="EditorGlobals.CurrentEditorMode"/>,
        /// resolves the active terrain, syncs the toolbar selector and opens the tools window.
        /// </summary>
        private void SetEditorMode(EditorMode mode)
        {
            EditorMode previous = EditorGlobals.CurrentEditorMode;
            if (mode == EditorMode.MeshEdit)
            {
                if (!MeshEditSession.IsActive)
                {
                    if (!MeshEditSession.Begin(EditorGlobals.SelectedNode))
                    {
                        EditorConsole.WriteLine(Loc.T("Select a node with a mesh to enter Mesh Edit."), 1f, 0.55f, 0.3f);
                        if (_editorModeSelector != null)
                            _editorModeSelector.SelectedValue = previous;
                        return;
                    }
                }
            }
            else if (previous == EditorMode.MeshEdit)
            {
                MeshEditSession.End();
                MeshEditOverlay.Reset();
                MeshEditingProperties.Unpin();
            }

            EditorGlobals.CurrentEditorMode = mode;

            // Keep the toolbar selector in sync
            if (_editorModeSelector != null)
                _editorModeSelector.SelectedValue = mode;

            if (mode == EditorMode.Terrain)
            {
                // Resolve first terrain in scene if none set
                if (EditorGlobals.ActiveTerrain == null && EditorGlobals.CurrentGraph != null)
                    EditorGlobals.ActiveTerrain = FindFirstTerrain(EditorGlobals.CurrentGraph);

                // Open + refresh the tools window
                EnsureTerrainToolsWindow();
                _terrainToolsWindow!.IsVisible = true;
                _terrainToolsWindow.IsEnabled  = true;
                _terrainToolsWindow.RefreshLayers();

                if (_decalEditorWindow != null)
                {
                    _decalEditorWindow.IsVisible = false;
                    _decalEditorWindow.IsEnabled = false;
                }
            }
            else if (mode == EditorMode.DecalPainter)
            {
                EnsureDecalEditorWindow();
                _decalEditorWindow!.IsVisible = true;
                _decalEditorWindow.IsEnabled = true;
                _decalEditorWindow.RefreshFromGlobals();

                if (_terrainToolsWindow != null)
                {
                    _terrainToolsWindow.IsVisible = false;
                    _terrainToolsWindow.IsEnabled = false;
                }
                EditorGlobals.ActiveTerrain = null;

                if (EditorGlobals.CurrentGizmo?.RootNode != null && EditorGlobals.CurrentGraph != null)
                    EditorGlobals.CurrentGraph.GizmoRoots.Remove(EditorGlobals.CurrentGizmo.RootNode);
                EditorGlobals.CurrentGizmo = null;
            }
            else if (mode == EditorMode.MeshEdit)
            {
                if (_terrainToolsWindow != null)
                {
                    _terrainToolsWindow.IsVisible = false;
                    _terrainToolsWindow.IsEnabled = false;
                }
                if (_decalEditorWindow != null)
                {
                    _decalEditorWindow.IsVisible = false;
                    _decalEditorWindow.IsEnabled = false;
                }
                EditorGlobals.ActiveTerrain = null;

                if (EditorGlobals.CurrentGizmo?.RootNode != null && EditorGlobals.CurrentGraph != null)
                    EditorGlobals.CurrentGraph.GizmoRoots.Remove(EditorGlobals.CurrentGizmo.RootNode);
                EditorGlobals.CurrentGizmo = null;

                MeshEditingProperties.Pin();
                ShowWindow(_propertiesWindow);
            }
            else
            {
                // Scene / SceneDraw — hide tools windows, clear active terrain
                if (_terrainToolsWindow != null)
                {
                    _terrainToolsWindow.IsVisible = false;
                    _terrainToolsWindow.IsEnabled  = false;
                }
                if (_decalEditorWindow != null)
                {
                    _decalEditorWindow.IsVisible = false;
                    _decalEditorWindow.IsEnabled = false;
                }
                EditorGlobals.ActiveTerrain = null;

                // Remove the old gizmo's scene node BEFORE nulling the reference.
                // If we null first, UpdateActiveGizmo() can't find the old RootNode to
                // remove it, so it ends up with two gizmo nodes in GizmoRoots (the
                // orphaned old one + the newly created one), causing the visible duplicate.
                if (mode != EditorMode.SceneDraw
                    && EditorGlobals.CurrentGizmo?.RootNode != null
                    && EditorGlobals.CurrentGraph != null)
                    EditorGlobals.CurrentGraph.GizmoRoots.Remove(EditorGlobals.CurrentGizmo.RootNode);
                if (mode != EditorMode.SceneDraw)
                    EditorGlobals.CurrentGizmo = null;
            }
        }

        private static Vivid3D.World.TerrainData? FindFirstTerrain(Vivid3D.World.GameGraph graph)
        {
            foreach (var root in graph.Roots)
            {
                var t = FindTerrainInNode(root);
                if (t != null) return t;
            }
            return null;
        }

        private static Vivid3D.World.TerrainData? FindTerrainInNode(Vivid3D.World.GraphNode node)
        {
            var comp = node.GetComponent<Vivid3D.World.StaticMeshComponent>();
            if (comp?.Material is Vivid3D.Draw.MaterialTerrain mt) return mt.Terrain;
            foreach (var child in node.Children)
            {
                if (child is Vivid3D.World.GraphNode gn)
                {
                    var t = FindTerrainInNode(gn);
                    if (t != null) return t;
                }
            }
            return null;
        }

        private void OpenBlendSpaceEditor()
        {
            if (_blendSpaceEditor == null)
            {
                _blendSpaceEditor = new IBlendSpaceEditor();
                _blendSpaceEditor.Position = new Vector2(Window.ClientSize.X / 2 - 480, Window.ClientSize.Y / 2 - 320);
                _blendSpaceEditor.ShowCloseButton = true;
                _blendSpaceEditor.OnClose = () =>
                {
                    if (_blendSpaceEditor == null) return;
                    _blendSpaceEditor.IsVisible = false;
                    _blendSpaceEditor.IsEnabled = false;
                    _blendSpaceEditor.ReleasePreviewGpu();
                };
                UI.AddControl(_blendSpaceEditor);
            }
            else
            {
                bool show = !_blendSpaceEditor.IsVisible;
                _blendSpaceEditor.IsVisible = show;
                _blendSpaceEditor.IsEnabled = show;
                // Keep GPU resources on hide — ReleasePreviewGpu only on OnClose.
            }
        }

        private void OpenConversationEditor()
        {
            // Reuse an instance already in the UI (e.g. opened from Cinematic keyframes)
            // so menu open raises that window instead of stacking a second one underneath.
            _conversationEditor ??= UI.Roots.OfType<IConversationEditor>().FirstOrDefault()
                ?? UI.EditorRoots.OfType<IConversationEditor>().FirstOrDefault();

            if (_conversationEditor == null)
            {
                _conversationEditor = new IConversationEditor { ShowCloseButton = true };
            }

            // Always show + raise — do not toggle (toggle hid the editor when it was already open under others).
            ShowWindow(_conversationEditor);
            BringFloatingRootToFront(_conversationEditor);
        }

        private void OpenStateEditor(string? path = null)
        {
            _stateEditor ??= UI.Roots.OfType<IStateEditor>().FirstOrDefault()
                ?? UI.EditorRoots.OfType<IStateEditor>().FirstOrDefault();

            if (_stateEditor == null)
            {
                _stateEditor = new IStateEditor
                {
                    ShowCloseButton = true,
                    Position = new Vector2(Window.ClientSize.X / 2f - 550f, Window.ClientSize.Y / 2f - 360f),
                    OnClose = () =>
                    {
                        if (_stateEditor == null) return;
                        _stateEditor.IsVisible = false;
                        _stateEditor.IsEnabled = false;
                    }
                };
            }

            if (!string.IsNullOrWhiteSpace(path))
                _stateEditor.LoadFromPath(path);

            // Live highlight: first StateMachineComponent on the selected GameNode (if any).
            TryBindStateEditorDebug();

            ShowWindow(_stateEditor);
            BringFloatingRootToFront(_stateEditor);
        }

        private void TryBindStateEditorDebug()
        {
            if (_stateEditor == null) return;
            StateMachineInstance? inst = null;
            var target = EditorGlobals.PropertyTarget as GraphNode
                ?? EditorGlobals.PropertyTarget as GameNode;
            if (target != null)
            {
                var comp = target.GetComponent<StateMachineComponent>();
                inst = comp?.Instance;
            }
            _stateEditor.BindDebugInstance(inst);
        }

        private void OpenEventEditor()
        {
            _eventEditor ??= UI.Roots.OfType<IEventEditor>().FirstOrDefault()
                ?? UI.EditorRoots.OfType<IEventEditor>().FirstOrDefault();

            if (_eventEditor == null)
            {
                _eventEditor = new IEventEditor { ShowCloseButton = true };
            }

            ShowWindow(_eventEditor);
            BringFloatingRootToFront(_eventEditor);
        }

        private void SetViewportRenderMode(ViewportRenderMode mode)
        {
            EditorGlobals.SetViewportRenderMode(mode);
            SyncRenderModeMenuChecks();
        }

        private void SyncRenderModeMenuChecks()
        {
            var mode = EditorGlobals.ViewportRenderMode;
            if (_renderWireframeItem != null)
                _renderWireframeItem.IsChecked = mode == ViewportRenderMode.Wireframe;
            if (_renderShadedItem != null)
                _renderShadedItem.IsChecked = mode == ViewportRenderMode.Shaded;
            if (_renderTexturedItem != null)
                _renderTexturedItem.IsChecked = mode == ViewportRenderMode.TexturedLit;
            if (_renderNormalCheckItem != null)
                _renderNormalCheckItem.IsChecked = mode == ViewportRenderMode.NormalCheck;
        }

        /// <summary>Scene View render dropdown → Tools/Render Settings.</summary>
        public void OpenRenderSettingsPublic() => OpenRenderSettings();

        private void OpenCinematicEditor()
        {
            try
            {
                if (_cinematicEditor == null)
                {
                    _cinematicEditor = new ICinematicEditor();
                    _cinematicEditor.ShowCloseButton = true;
                }

                // Layout restore rebuilds the dock tree, so the Init-time _bottomTabGroup
                // reference can be orphaned — always resolve the live bottom pane.
                EditorTabGroup? bottom = ResolveBottomTabGroup();
                if (bottom != null)
                {
                    if (!bottom.Windows.Contains(_cinematicEditor))
                        bottom.AddWindow(_cinematicEditor, activate: false);
                    _cinematicEditor.IsVisible = true;
                    _cinematicEditor.IsEnabled = true;
                    PeekBottomTab(_cinematicEditor);
                    return;
                }

                ShowWindow(_cinematicEditor);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[S3DEditor] OpenCinematicEditor failed: {ex}");
                EditorConsole.WriteLine($"Cinematic Editor failed to open: {ex.Message}", 1f, 0.35f, 0.35f);
            }
        }

        /// <summary>
        /// Finds the dock tab group that currently hosts Content Browser / Console
        /// (the bottom pane), refreshing <see cref="_bottomTabGroup"/> after layout loads.
        /// </summary>
        private EditorTabGroup? ResolveBottomTabGroup()
        {
            if (_dockManager?.RootNode == null)
                return _bottomTabGroup;

            if (_contentBrowser != null)
            {
                var g = FindTabGroupContaining(_dockManager.RootNode, _contentBrowser);
                if (g != null)
                {
                    _bottomTabGroup = g;
                    return g;
                }
            }

            if (_consoleWindow != null)
            {
                var g = FindTabGroupContaining(_dockManager.RootNode, _consoleWindow);
                if (g != null)
                {
                    _bottomTabGroup = g;
                    return g;
                }
            }

            if (_dockManager.RootNode is ISplitter root
                && root.Orientation == SplitterOrientation.Vertical
                && root.Control2 is EditorTabGroup bottom)
            {
                _bottomTabGroup = bottom;
                return bottom;
            }

            return _bottomTabGroup;
        }

        private static EditorTabGroup? FindTabGroupContaining(UIControl? node, IWindow window)
        {
            if (node is EditorTabGroup group && group.Windows.Contains(window))
                return group;

            if (node is ISplitter splitter)
                return FindTabGroupContaining(splitter.Control1, window)
                    ?? FindTabGroupContaining(splitter.Control2, window);

            return null;
        }

        private void OpenAIChat()
        {
            if (_aiChatWindow == null)
                _aiChatWindow = new IAIChatWindow();
            ShowWindow(_aiChatWindow);
            _aiChatWindow.EnsureModelsLoaded();
        }

        private void SaveProjectAudit()
        {
            if (_projectAuditBusy)
            {
                Notifications.Send(Loc.T("Project Audit"), Loc.T("A project audit export is already running."));
                return;
            }

            string initialDir = GameManager.ProjectPath;
            if (string.IsNullOrWhiteSpace(initialDir) || !Directory.Exists(initialDir))
                initialDir = AppDomain.CurrentDomain.BaseDirectory;

            FileBrowser.Show(UI, new FileBrowserOptions
            {
                MemoryKey = "S3DEditor.ProjectAudit",
                Title = Loc.T("Save Project Audit"),
                Description = Loc.T("Choose where to save the project audit Media JSON (.mx)."),
                Mode = FileBrowserMode.Save,
                InitialDirectory = initialDir,
                InitialFileName = $"project-audit-{DateTime.Now:yyyyMMdd-HHmmss}.mx",
                Filter = "*.mx",
                FilterDisplayName = Loc.T("MX Documents"),
                SelectButtonText = Loc.T("Save")
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path))
                    return;
                if (_projectAuditBusy)
                    return;

                string full = path;
                if (!full.EndsWith(".mx", StringComparison.OrdinalIgnoreCase))
                    full += ".mx";
                string projectRoot = GameManager.ProjectPath;
                if (string.IsNullOrWhiteSpace(projectRoot))
                    projectRoot = ProjectInfo.CurrentProjectPath;

                var ui = UI;
                if (ui == null)
                    return;

                int gpuThreadId = Environment.CurrentManagedThreadId;
                _projectAuditBusy = true;
                EditorGlobals.IsSceneLoading = true;

                var progressWindow = ISceneLoadWindow.Show(
                    ui,
                    sceneName: "",
                    windowTitle: Loc.T("Exporting Project Audit"),
                    initialStatus: Loc.T("Preparing project audit..."));
                progressWindow.Report(0.01f, Loc.T("Preparing project audit..."));

                void RunOnMain(Action action)
                {
                    if (Environment.CurrentManagedThreadId == gpuThreadId)
                    {
                        action();
                        return;
                    }

                    using var done = new ManualResetEventSlim(false);
                    Exception? error = null;
                    ui.Post(() =>
                    {
                        try { action(); }
                        catch (Exception ex) { error = ex; }
                        finally { done.Set(); }
                    });
                    done.Wait();
                    if (error != null)
                        throw new InvalidOperationException(error.Message, error);
                }

                int jobId = EngineJobProgress.Start("Project Audit", Loc.T("Preparing project audit..."));
                System.Threading.Tasks.Task.Run(() =>
                {
                    Exception? exportError = null;
                    try
                    {
                        using (VirtualEditor.Audit.AuditMeshPreviewCapture.BeginSession(RunOnMain, gpuThreadId))
                        {
                            ProjectAuditWriter.WriteMxToFile(full, projectRoot, new ProjectAuditWriter.AuditExportOptions
                            {
                                RunOnMainThread = RunOnMain,
                                OnProgress = (fraction, status) =>
                                {
                                    EngineJobProgress.Report(jobId, fraction, status);
                                    progressWindow.Report(fraction, status);
                                }
                            });
                        }
                        EngineJobProgress.Finish(jobId, failed: false, status: "Done");
                    }
                    catch (Exception ex)
                    {
                        exportError = ex;
                        Console.WriteLine($"[S3DEditor] Project audit failed: {ex}");
                        EngineJobProgress.Finish(jobId, failed: true, status: ex.Message);
                    }

                    ui.Post(() =>
                    {
                        try
                        {
                            ui.RemoveControl(progressWindow);
                            if (exportError != null)
                            {
                                Notifications.Send(Loc.T("Save Failed"), exportError.Message);
                                IMessageBox.Show(ui, Loc.T("Save Failed"), exportError.ToString());
                            }
                            else
                            {
                                Notifications.Send(Loc.T("Project Audit Saved"), full);
                            }
                        }
                        finally
                        {
                            EditorGlobals.IsSceneLoading = false;
                            _projectAuditBusy = false;
                        }
                    });
                });
            });
        }

        private void SaveMemoryTrace()
        {
            string initialDir = GameManager.ProjectPath;
            if (string.IsNullOrWhiteSpace(initialDir) || !Directory.Exists(initialDir))
                initialDir = AppDomain.CurrentDomain.BaseDirectory;

            FileBrowser.Show(UI, new FileBrowserOptions
            {
                MemoryKey = "S3DEditor.SaveMemoryTrace",
                Title = Loc.T("Save Memory Trace"),
                Description = Loc.T("Choose where to save the texture/model memory trace."),
                Mode = FileBrowserMode.Save,
                InitialDirectory = initialDir,
                InitialFileName = $"memory-trace-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
                Filter = "*.txt",
                FilterDisplayName = Loc.T("Text Files"),
                SelectButtonText = Loc.T("Save")
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path))
                    return;

                try
                {
                    string full = path;
                    if (!full.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                        full += ".txt";
                    ResourceLoadTrace.WriteToFile(full);
                    Notifications.Send(Loc.T("Memory Trace Saved"), full);
                }
                catch (Exception ex)
                {
                    Notifications.Send(Loc.T("Save Failed"), ex.Message);
                }
            });
        }

        private void OpenInternetRadio()
        {
            if (_radioWindow == null)
            {
                _radioWindow = new IInternetRadioWindow();
            }
            ShowWindow(_radioWindow);
        }

        private void OpenNesPlayer()
        {
            if (_nesPlayerWindow == null)
            {
                _nesPlayerWindow = new INesPlayerWindow();
            }
            ShowWindow(_nesPlayerWindow);
        }

        private void OpenMediaPlayer()
        {
            if (_mediaPlayerWindow == null)
            {
                _mediaPlayerWindow = new IMediaPlayerWindow();
            }
            ShowWindow(_mediaPlayerWindow);
        }
    }
}
