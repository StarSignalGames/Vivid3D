using Virtual3D.States;
using Virtual3D.UI;
using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.IO;
using Font = Virtual3D.Draw.Font;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;
using System.IO;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using Virtual3D.Scripting;
using VirtualEditor.UI;
using VirtualEditor.Localization;
using VirtualEditor.Runtime;
using VirtualEditor.Utils;

namespace VirtualEditor.States
{
    /// <summary>
    /// A simple drop-target control that highlights when a valid drag hovers over it.
    /// </summary>
    public class DropTargetInput : TextInput
    {
        public Action<string>? OnFileDrop { get; set; }
        private bool _isDragHovering = false;

        public override void OnDragEnter(object data)
        {
            base.OnDragEnter(data);
            if (data is DragContent dc && dc.Extension == ".cs")
            {
                _isDragHovering = true;
            }
        }

        public override void OnDragLeave(object data)
        {
            base.OnDragLeave(data);
            _isDragHovering = false;
        }

        public override void OnDrop(object data)
        {
            base.OnDrop(data);
            _isDragHovering = false;
            if (data is DragContent dc && dc.Extension == ".cs")
            {
                OnFileDrop?.Invoke(dc.FilePath);
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            base.OnRender(renderer, font);

            if (_isDragHovering)
            {
                Vector2 absPos = GetAbsolutePosition();
                renderer.DrawRectOutline(absPos, Size, new Vector4(0.3f, 0.8f, 1.0f, 1.0f), 2f);
            }
        }
    }

    public class SProjectManager : State
    {
        private Draw2D? _renderer;
        private IProjectManagerMenu? _mainMenu;
        private IToolBar? _actionToolbar;
        private IWindow? _bgWindow;
        private ISplitter? _rootSplitter;
        private IContent? _content;

        private DropTargetInput? _initialStateInput;
        private IVBox? _statesListBox;
        private List<string> _additionalStates = new List<string>();
        private string _projectInfoPath = "";
        private IGamePreview? _gamePreview;
        private TextButton? _testProjectBtn;
        private TextButton? _createContentBtn;
        private TextButton? _createBuildBtn;
        private ICheckbox? _debugGameBuildCheckbox;

        public override void InitState()
        {
            base.InitState();

            // VFS is now automatically initialized via ProjectInfo.CurrentProjectPath setter

            _renderer = new Draw2D(Window.ClientSize.X, Window.ClientSize.Y);

            // Editor chrome = IBM Plex (never menufont / game UI font).
            EditorUiFonts.Initialize();

            // Setup Theme
            if (GameUI.CurrentTheme == null || GameUI.CurrentTheme.GetType() == typeof(UITheme))
            {
                string themePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "game/UI/Theme/BlueOcean");
                if (Directory.Exists(themePath))
                {
                    GameUI.CurrentTheme = new UITheme
                    {
                        ButtonMid = new Tex2D(Path.Combine(themePath, "ButtonMid.png")),
                        ButtonTextColor = Vector4.One,
                        TextColor = Vector4.One
                    };
                }
            }

            // Main Menu
            _mainMenu = new IProjectManagerMenu
            {
                Size = new Vector2(Window.ClientSize.X, 30),
                Position = Vector2.Zero,
                OnBackToEditor = () => Window.PopState(),
                OnLoadProject = () => LoadProjectFolder(),
                OnSaveProject = () => SaveProjectInfo()
            };
            // _bgWindow.MainMenu will be set in ResizeState or right after _bgWindow creation

            // Background window with title bar
            float menuHeight = 30;
            _bgWindow = new IWindow
            {
                Title = Loc.T("Project Manager"),
                Size = new Vector2(Window.ClientSize.X, Window.ClientSize.Y),
                Position = Vector2.Zero,
                ShowTitleBar = true,
                ShowCloseButton = true,
                ShowMaximizeButton = true,
                ShowMinimizeButton = true,
                IsDraggable = true,
                DragsOSWindow = true,
                IsResizable = false,
                GlassTitleBar = true,
                EnableScrollbar = false,
                BackgroundColor = new Vector4(0.12f, 0.12f, 0.12f, 1.0f)
            };
            _bgWindow.MainMenu = _mainMenu;

            // ===== Actions Toolbar =====
            _actionToolbar = new IToolBar
            {
                Size = new Vector2(_bgWindow.Size.X, 42)
            };
            _bgWindow.ToolBar = _actionToolbar;

            _testProjectBtn = new TextButton
            {
                Text = Loc.T("▶ Test Project"),
                Size = new Vector2(140, 32),
                TextScale = 0.9f,
                ShowBody = true,
                Tooltip = Loc.T("Compile states and run the initial state in a preview window")
            };
            _testProjectBtn.OnClick = () => TestProject();
            _actionToolbar.AddTool(_testProjectBtn);

            _createContentBtn = new TextButton
            {
                Text = Loc.T("🎁 Create Content Build"),
                Size = new Vector2(190, 32),
                TextScale = 0.9f,
                ShowBody = true,
                Tooltip = Loc.T("Pack all project files into a data.content binary blob and data.index")
            };
            _createContentBtn.OnClick = () => BuildContent();
            _actionToolbar.AddTool(_createContentBtn);

            _createBuildBtn = new TextButton
            {
                Text = Loc.T("🚀 Create Build"),
                Size = new Vector2(140, 32),
                TextScale = 0.9f,
                ShowBody = true,
                Tooltip = Loc.T("Export a standalone build of the game to a selected folder")
            };
            _createBuildBtn.OnClick = () => CreateBuild();
            _actionToolbar.AddTool(_createBuildBtn);

            _debugGameBuildCheckbox = new ICheckbox
            {
                Text = Loc.T("Debug build"),
                Size = new Vector2(130, 32),
                TextScale = 0.8f,
                IsChecked = false,
                Tooltip = Loc.T("Export a Debug GamePlayer (symbols, asserts, easier crash diagnosis). Release is faster and closer to shipping.")
            };
            _actionToolbar.AddTool(_debugGameBuildCheckbox);

            // Vertical splitter: top = project settings, bottom = content browser
            float contentAreaHeight = _bgWindow.Size.Y - _bgWindow.TitleBarHeight - 30 - 42;
            _rootSplitter = new ISplitter
            {
                Size = new Vector2(_bgWindow.Size.X, contentAreaHeight),
                Position = Vector2.Zero,
                Orientation = SplitterOrientation.Vertical,
                SplitPoint = contentAreaHeight - 250
            };

            // Main vertical layout for top pane to keep things organized
            var topVBox = new IVBox
            {
                Size = new Vector2(_bgWindow.Size.X, contentAreaHeight - 250),
                Position = new Vector2(0, 0),
                AutoSizeChildren = false,
                Padding = new Vector4(12, 12, 12, 12),
                Interval = 16
            };

            var sectionHeader1 = new TextLabel
            {
                Text = Loc.T("Project States Configuration"),
                Size = new Vector2(300, 24),
                TextScale = 1.0f,
                TextColor = new Vector4(0.4f, 0.6f, 1.0f, 1.0f) // Professional blue accent
            };
            topVBox.AddChild(sectionHeader1);

            // ===== Initial State Row =====
            var initialStateRow = new IHBox
            {
                Size = new Vector2(800, 36),
                AutoSizeChildren = false,
                HorizontalAlignment = HAlignment.Left,
                VerticalAlignment = VAlignment.Center,
                Interval = 12,
                Padding = new Vector4(0, 0, 0, 0)
            };

            var stateLabel = new TextLabel
            {
                Text = Loc.T("Initial State:"),
                Size = new Vector2(120, 28),
                TextScale = 0.85f,
                TextColor = new Vector4(0.9f, 0.9f, 0.9f, 1.0f)
            };
            initialStateRow.AddChild(stateLabel);

            _initialStateInput = new DropTargetInput
            {
                Text = "",
                Placeholder = Loc.T("Drop a .cs State file here, or click Set"),
                Size = new Vector2(400, 30),
                TextScale = 0.85f
            };
            _initialStateInput.OnFileDrop = (filePath) => HandleStateFileDrop(filePath, true);
            initialStateRow.AddChild(_initialStateInput);

            var setStateBtn = new TextButton
            {
                Text = Loc.T("Set Initial State"),
                Size = new Vector2(140, 30),
                TextScale = 0.85f,
                ShowBody = true,
                Tooltip = Loc.T("Browse for a .cs file that inherits from State")
            };
            setStateBtn.OnClick = () => BrowseForInitialState();
            initialStateRow.AddChild(setStateBtn);

            topVBox.AddChild(initialStateRow);

            // ===== Additional States Section =====
            var statesHeaderRow = new IHBox
            {
                Size = new Vector2(800, 36),
                AutoSizeChildren = false,
                HorizontalAlignment = HAlignment.Left,
                VerticalAlignment = VAlignment.Center,
                Interval = 12,
                Padding = new Vector4(0, 0, 0, 0)
            };

            var statesLabel = new TextLabel
            {
                Text = Loc.T("Additional States:"),
                Size = new Vector2(140, 28),
                TextScale = 0.85f,
                TextColor = new Vector4(0.9f, 0.9f, 0.9f, 1.0f)
            };
            statesHeaderRow.AddChild(statesLabel);

            var addStateBtn = new TextButton
            {
                Text = Loc.T("+ Add State"),
                Size = new Vector2(120, 30),
                TextScale = 0.85f,
                ShowBody = true,
                Tooltip = Loc.T("Browse for a .cs State file to add")
            };
            addStateBtn.OnClick = () => BrowseForAdditionalState();
            statesHeaderRow.AddChild(addStateBtn);

            topVBox.AddChild(statesHeaderRow);

            // States list (drop target area)
            _statesListBox = new StatesListDropTarget
            {
                Size = new Vector2(800, 200), // Match the row width
                AutoSizeChildren = false,
                Padding = new Vector4(8, 8, 8, 8),
                Interval = 6
            };
            ((StatesListDropTarget)_statesListBox).OnFileDrop = (filePath) => HandleStateFileDrop(filePath, false);
            topVBox.AddChild(_statesListBox);

            // --- Bottom pane: Content browser ---
            _content = new IContent();

            _rootSplitter.Control1 = topVBox;
            _rootSplitter.Control2 = _content;

            _bgWindow.AddChild(_rootSplitter);
            UI.AddControl(_bgWindow);

            // Load or create project.info
            LoadOrCreateProjectInfo();
        }

        private void LoadProjectFolder()
        {
            FolderBrowser.Show(UI, new FolderBrowserOptions
            {
                MemoryKey = "SProjectManager.LoadProject",
                Title = Loc.T("Load Project Folder"),
                Description = Loc.T("Choose the root folder of your game project"),
                InitialPath = ProjectInfo.CurrentProjectPath,
                SelectButtonText = Loc.T("Load Project"),
                HighlightProjectRoots = true,
                AutoCreateMissingProjectInfo = true,
                ClampToProjectRoot = false
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path))
                    return;

                ProjectInfo.EnsureProjectInfo(path);
                ProjectInfo.CurrentProjectPath = path;
                EditorGlobals.RefreshGameProject(path);
                EditorGlobals.SaveEditorConfig();
                LoadOrCreateProjectInfo();
                if (_bgWindow != null)
                    _bgWindow.Title = Loc.Tf("Project Manager — {0}", path);
                Notifications.Send(Loc.T("Project Loaded"), path);
            });
        }

        private void TestProject()
        {
            // Close existing preview if any
            ClosePreview();

            string initialState = _initialStateInput?.Text ?? "";
            if (string.IsNullOrWhiteSpace(initialState))
            {
                IMessageBox.Show(UI, Loc.T("No Initial State"), Loc.T("Please set an initial state before testing the project."));
                return;
            }

            // Create the preview window dimensions (window size - 100px each side)
            float previewW = Math.Max(400, Window.ClientSize.X - 200);
            float previewH = Math.Max(300, Window.ClientSize.Y - 200);
            // Match IGamePreview content area (title bar 30 + toolbar 32) so RT isn't resized on first frame.
            const float previewChrome = 30f + 32f;
            float contentH = Math.Max(1, previewH - previewChrome);

            // Create GameRunner
            var runner = new GameRunner(Window);
            runner.ClientSize = new Vector2i((int)previewW, (int)contentH);

            string projectDir = ProjectInfo.CurrentProjectPath;
            string normalizedInitial = initialState.Replace('\\', '/');
            var listedStates = new List<string> { normalizedInitial };
            listedStates.AddRange(_additionalStates.Select(s => s.Replace('\\', '/')));
            var compileList = ScriptManager.CollectGameCompileFiles(projectDir, normalizedInitial, listedStates);

            // Add any VFS-only .cs scripts that aren't already on disk (skip States that aren't listed)
            var listedSet = new System.Collections.Generic.HashSet<string>(listedStates, StringComparer.OrdinalIgnoreCase);
            foreach (string vfsFile in ResourceManager.GetVfsFiles(""))
            {
                if (!vfsFile.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    continue;
                string nf = vfsFile.Replace('\\', '/');
                if (!ScriptManager.ShouldCompileGameScript(nf))
                    continue;
                bool isState = nf.StartsWith("States/", StringComparison.OrdinalIgnoreCase)
                    || nf.Contains("/States/", StringComparison.OrdinalIgnoreCase);
                if (isState && !listedSet.Contains(nf))
                    continue;
                if (!compileList.Contains(nf))
                    compileList.Add(nf);
            }

            bool success = runner.CompileAndStart(projectDir, normalizedInitial, compileList);

            if (!success)
            {
                IMessageBox.Show(UI, Loc.T("Compilation Failed"), runner.StatusMessage);
                runner.Dispose();
                return;
            }

            _gamePreview = new IGamePreview
            {
                Size = new Vector2(previewW, previewH),
                Position = new Vector2(100, 100),
                Runner = runner,
                Renderer = _renderer,
                ShowCloseButton = true
            };
            _gamePreview.OnStopClicked = () => ClosePreview();
            UI.AllowInputDuringPlay = true;
            UI.AddControl(_gamePreview);

            if (_testProjectBtn != null)
                _testProjectBtn.IsEnabled = false;

            Console.WriteLine($"[SProjectManager] Preview started: {initialState}");
        }

        private void BuildContent()
        {
            if (string.IsNullOrEmpty(ProjectInfo.CurrentProjectPath))
            {
                Console.WriteLine("Cannot pack content: No project is currently loaded.");
                return;
            }

            // Start the background build
            System.Threading.Tasks.Task.Run(() => 
            {
                string sourceDir = ProjectInfo.CurrentProjectPath;
                string outputDir = VirtualInstall.ResolveProjectDataDirectory(ProjectInfo.CurrentProjectPath);
                
                IBuildProgressWindow? progressWindow = null;
                
                // Show UI on main thread
                UI.Post(() => {
                    progressWindow = IBuildProgressWindow.Show(UI);
                    if (_testProjectBtn != null) _testProjectBtn.IsEnabled = false;
                    if (_createContentBtn != null) _createContentBtn.IsEnabled = false;
                    if (_createBuildBtn != null) _createBuildBtn.IsEnabled = false;
                    if (_debugGameBuildCheckbox != null) _debugGameBuildCheckbox.IsEnabled = false;
                });

                try
                {
                    ContentSystem.PackDirectory(sourceDir, outputDir, (cur, tot, file) => {
                        // Update progress on main thread
                        UI.Post(() => {
                            progressWindow?.UpdateProgress(cur, tot, file);
                        });
                    });

                    Console.WriteLine($"Successfully packed project content to {outputDir}");
                    
                    // Final Success Message
                    UI.Post(() => {
                        IMessageBox.Show(UI, Loc.T("Build Complete"), Loc.Tf("Successfully packed project assets into:\n{0}", outputDir));
                    });
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Failed to pack content: {ex.Message}");
                    UI.Post(() => {
                        IMessageBox.Show(UI, Loc.T("Build Error"), Loc.Tf("Content packing failed: {0}", ex.Message));
                    });
                }
                finally
                {
                    // Clean up UI on main thread
                    UI.Post(() => {
                        if (progressWindow != null)
                        {
                            UI.RemoveControl(progressWindow);
                            progressWindow.Dispose();
                        }
                        if (_testProjectBtn != null) _testProjectBtn.IsEnabled = true;
                        if (_createContentBtn != null) _createContentBtn.IsEnabled = true;
                        if (_createBuildBtn != null) _createBuildBtn.IsEnabled = true;
                        if (_debugGameBuildCheckbox != null) _debugGameBuildCheckbox.IsEnabled = true;
                    });
                }
            });
        }

        private void CreateBuild()
        {
            if (string.IsNullOrEmpty(ProjectInfo.CurrentProjectPath))
            {
                IMessageBox.Show(UI, Loc.T("No Project"), Loc.T("Please load a project before creating a build."));
                return;
            }

            bool debugBuild = _debugGameBuildCheckbox?.IsChecked == true;
            FolderBrowser.Show(UI, new FolderBrowserOptions
            {
                MemoryKey = "SProjectManager.BuildDestination",
                Title = Loc.T("Select Build Destination"),
                Description = Loc.T("Choose the folder where the standalone build will be written"),
                InitialPath = ProjectInfo.CurrentProjectPath,
                SelectButtonText = Loc.T("Create Build"),
                HighlightProjectRoots = false,
                ClampToProjectRoot = false
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path))
                    return;
                ExecuteCreateBuild(path, debugBuild);
            });
        }

        private void ExecuteCreateBuild(string targetFolder, bool debugBuild)
        {
            System.Threading.Tasks.Task.Run(() =>
            {
                IBuildProgressWindow? progressWindow = null;

                // Show UI on main thread
                UI.Post(() =>
                {
                    progressWindow = IBuildProgressWindow.Show(UI);
                    if (_testProjectBtn != null) _testProjectBtn.IsEnabled = false;
                    if (_createContentBtn != null) _createContentBtn.IsEnabled = false;
                    if (_createBuildBtn != null) _createBuildBtn.IsEnabled = false;
                    if (_debugGameBuildCheckbox != null) _debugGameBuildCheckbox.IsEnabled = false;
                });

                try
                {
                    string editorBaseDir = AppDomain.CurrentDomain.BaseDirectory;
                    string sourceDir = ProjectInfo.CurrentProjectPath;
                    string playerConfiguration = debugBuild ? "Debug" : "Release";

                    VirtualInstall.Initialize();
                    EnsureCreateBuildTools(editorBaseDir);

                    // Step 1: Pack encrypted project content directly into the build output
                    UI.Post(() => progressWindow?.UpdateProgress(0, 100, "Packing encrypted content..."));
                    string targetDataDir = Path.Combine(targetFolder, "game", "data");
                    if (Directory.Exists(targetDataDir))
                        Directory.Delete(targetDataDir, true);
                    Directory.CreateDirectory(targetDataDir);

                    byte[] buildContentKey = ContentKeyStore.GenerateProjectKey();
                    ContentSystem.PackDirectory(sourceDir, targetDataDir, (cur, tot, file) =>
                    {
                        UI.Post(() => progressWindow?.UpdateProgress(cur, tot, $"Packing: {file}"));
                    }, ContentPackOptions.Encrypted(buildContentKey));

                    ContentKeyStore.WriteProjectContentKeyFile(targetDataDir, buildContentKey);
                    Console.WriteLine($"[CreateBuild] Wrote {ContentKeyStore.ProjectContentKeyFileName} to {targetDataDir}");

                    // Step 2: Write game.info for standalone launch from project.info (editor source of truth)
                    UI.Post(() => progressWindow?.UpdateProgress(55, 100, "Copying game configuration..."));
                    string sourceGameDir = Path.Combine(sourceDir, "game");
                    string targetGameDir = Path.Combine(targetFolder, "game");
                    Directory.CreateDirectory(targetGameDir);

                    string projectInfoPath = Path.Combine(sourceDir, "project.info");
                    string sourceGameInfo = Path.Combine(sourceGameDir, "game.info");
                    string targetGameInfo = Path.Combine(targetGameDir, "game.info");
                    if (File.Exists(projectInfoPath))
                    {
                        File.Copy(projectInfoPath, targetGameInfo, true);
                        Console.WriteLine($"[CreateBuild] Wrote game.info from project.info");
                    }
                    else if (File.Exists(sourceGameInfo))
                    {
                        File.Copy(sourceGameInfo, targetGameInfo, true);
                    }

                    // Step 3: Ensure GamePlayer binaries are up to date, then copy into the build
                    UI.Post(() => progressWindow?.UpdateProgress(60, 100, Loc.Tf("Building GamePlayer ({0})...", playerConfiguration)));
                    string targetBinDir = Path.Combine(targetFolder, "game", "bin");
                    if (Directory.Exists(targetBinDir))
                        Directory.Delete(targetBinDir, true);
                    Directory.CreateDirectory(targetBinDir);

                    string gamePlayerBin = EnsureGamePlayerTemplateBuilt(editorBaseDir, debugBuild);
                    UI.Post(() => progressWindow?.UpdateProgress(68, 100, Loc.Tf("Copying GamePlayer ({0})...", playerConfiguration)));
                    CopyDirectory(gamePlayerBin, targetBinDir);
                    Console.WriteLine($"[CreateBuild] Copied GamePlayer from {gamePlayerBin}");
                    EnsureCanonicalEngineDllInGameBin(gamePlayerBin, editorBaseDir, targetBinDir);

                    CopyPlayerNativeDependencies(editorBaseDir, targetBinDir);
                    // Real builds are Vulkan-only; ignore any editor DX12 preference copied with the template.
                    WriteGamePlayerVulkanBackendPreference(targetBinDir);
                    RemoveLoosePlayerOutputArtifacts(targetBinDir, targetGameDir);

                    // Templates may ship a stale engine.content (SPIR-V that crashes vkCreate*Pipelines).
                    // Recompile + repack from the editor tree, then overwrite the game bin pack.
                    UI.Post(() => progressWindow?.UpdateProgress(78, 100, "Refreshing engine shaders (engine.content)..."));
                    RefreshGamePlayerEngineContent(editorBaseDir, targetBinDir);
                    // Same ShadersVK tree Test Project / editor use — GamePlayer prefers this over pack.
                    CopyFreshShadersVkToGameBin(editorBaseDir, targetBinDir);

                    // Step 4: Copy StartPlayer launcher to targetFolder/
                    UI.Post(() => progressWindow?.UpdateProgress(85, 100, "Copying Launch Wrapper..."));
                    string startPlayerExe = VirtualInstall.ResolveStartPlayerExePath(editorBaseDir);
                    string projectName = Path.GetFileName(ProjectInfo.CurrentProjectPath);
                    string targetExeName = string.IsNullOrEmpty(projectName) ? "Game.exe" : projectName + ".exe";
                    string destLauncherPath = Path.Combine(targetFolder, targetExeName);
                    File.Copy(startPlayerExe, destLauncherPath, true);
                    Console.WriteLine($"[CreateBuild] Copied launcher from {startPlayerExe} to {destLauncherPath}");

                    // Step 5: Copy Settings app to targetFolder/
                    UI.Post(() => progressWindow?.UpdateProgress(92, 100, "Copying Settings App..."));
                    string settingsBin = VirtualInstall.ResolveSettingsBinPath(editorBaseDir);
                    CopySettingsFiles(settingsBin, targetFolder, strict: VirtualInstall.IsInstalledRuntime);

                    // Build Success Message
                    UI.Post(() =>
                    {
                        IMessageBox.Show(UI, Loc.T("Build Standalone Complete"),
                            Loc.Tf("Standalone {0} build exported to:\n{1}", playerConfiguration, targetFolder));
                    });
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Failed to create build: {ex.Message}");
                    UI.Post(() =>
                    {
                        IMessageBox.Show(UI, Loc.T("Build Error"), Loc.Tf("Build generation failed: {0}", ex.Message));
                    });
                }
                finally
                {
                    // Clean up UI on main thread
                    UI.Post(() =>
                    {
                        if (progressWindow != null)
                        {
                            UI.RemoveControl(progressWindow);
                            progressWindow.Dispose();
                        }
                        if (_testProjectBtn != null) _testProjectBtn.IsEnabled = true;
                        if (_createContentBtn != null) _createContentBtn.IsEnabled = true;
                        if (_createBuildBtn != null) _createBuildBtn.IsEnabled = true;
                        if (_debugGameBuildCheckbox != null) _debugGameBuildCheckbox.IsEnabled = true;
                    });
                }
            });
        }

        private static void EnsureCreateBuildTools(string editorBaseDir)
        {
            if (VirtualInstall.IsInstalledRuntime)
            {
                RequireCreateBuildInstallTools();
                return;
            }

            RequireCreateBuildDevTools(editorBaseDir);
        }

        private static void RequireCreateBuildDevTools(string editorBaseDir)
        {
            var missing = new List<string>();

            string gamePlayerBin = Path.Combine(editorBaseDir, "templates", "GamePlayer");
            if (!Directory.Exists(gamePlayerBin)
                || !File.Exists(Path.Combine(gamePlayerBin, "GamePlayer.exe")))
            {
                // Create Build can rebuild GamePlayer from source when the template is stale/missing.
                if (FindGamePlayerCsproj(editorBaseDir) == null)
                {
                    if (!Directory.Exists(gamePlayerBin))
                        missing.Add(gamePlayerBin);
                    else
                    {
                        RequireInstallFiles(gamePlayerBin, missing,
                            "GamePlayer.exe",
                            "GamePlayer.dll",
                            "Virtual3D.dll",
                            Path.Combine("data", "engine.content"),
                            Path.Combine("data", "engine.index"));
                    }
                }
            }
            else
            {
                RequireInstallFiles(gamePlayerBin, missing,
                    "GamePlayer.exe",
                    "GamePlayer.dll",
                    "Virtual3D.dll",
                    Path.Combine("data", "engine.content"),
                    Path.Combine("data", "engine.index"));
            }

            string startPlayerExe = Path.Combine(editorBaseDir, "templates", "StartPlayer", "StartPlayer.exe");
            if (!File.Exists(startPlayerExe))
                missing.Add(startPlayerExe);

            string settingsBin = Path.Combine(editorBaseDir, "templates", "Settings");
            if (!Directory.Exists(settingsBin))
            {
                missing.Add(settingsBin);
            }
            else
            {
                RequireInstallFiles(settingsBin, missing,
                    "Settings.exe",
                    "Settings.dll",
                    "Settings.runtimeconfig.json");
            }

            if (missing.Count == 0)
                return;

            throw new InvalidOperationException(
                "Create Build requires local build tool templates.\n\nMissing:\n" +
                string.Join("\n", missing.Select(path => $"  - {path}")) +
                "\n\nBuild the Virtual3D solution in Visual Studio first.");
        }

        private static void RequireCreateBuildInstallTools()
        {
            var missing = new List<string>();
            if (string.IsNullOrEmpty(VirtualInstall.InstallPath))
            {
                missing.Add($"{VirtualInstall.InstallPathEnvironmentVariable} is not set.");
            }
            else
            {
                if (!VirtualInstall.TryGetGamePlayerBinPath(out string gamePlayerBin))
                {
                    missing.Add(VirtualInstall.GamePlayerPath);
                }
                else
                {
                    RequireInstallFiles(gamePlayerBin, missing,
                        "GamePlayer.exe",
                        "GamePlayer.dll",
                        "Virtual3D.dll",
                        Path.Combine("data", "engine.content"),
                        Path.Combine("data", "engine.index"));
                }

                if (!VirtualInstall.TryGetStartPlayerExePath(out _))
                    missing.Add(Path.Combine(VirtualInstall.StartPlayerPath, "StartPlayer.exe"));

                if (!VirtualInstall.TryGetSettingsBinPath(out string settingsBin))
                {
                    missing.Add(VirtualInstall.SettingsPath);
                }
                else
                {
                    RequireInstallFiles(settingsBin, missing,
                        "Settings.exe",
                        "Settings.dll",
                        "Settings.runtimeconfig.json");
                }
            }

            if (missing.Count == 0)
                return;

            throw new InvalidOperationException(
                "Create Build requires a complete Virtual3D install under V3D_Path.\n\nMissing:\n" +
                string.Join("\n", missing.Select(path => $"  - {path}")));
        }

        private static void RequireInstallFiles(string rootDir, List<string> missing, params string[] relativePaths)
        {
            foreach (string relativePath in relativePaths)
            {
                string fullPath = Path.Combine(rootDir, relativePath);
                if (!File.Exists(fullPath))
                    missing.Add(fullPath);
            }
        }

        private static void CopySettingsFiles(string settingsBin, string targetFolder, bool strict)
        {
            Console.WriteLine($"[CreateBuild] Copying Settings from {settingsBin}");
            string[] requiredFiles = { "Settings.exe", "Settings.dll", "Settings.runtimeconfig.json" };
            foreach (string fileName in requiredFiles)
            {
                string srcPath = Path.Combine(settingsBin, fileName);
                if (!File.Exists(srcPath))
                {
                    if (strict)
                    {
                        throw new FileNotFoundException(
                            $"Create Build failed: required Settings file missing from install: {srcPath}");
                    }

                    continue;
                }

                File.Copy(srcPath, Path.Combine(targetFolder, fileName), true);
            }

            string optionalDeps = Path.Combine(settingsBin, "Settings.deps.json");
            if (File.Exists(optionalDeps))
                File.Copy(optionalDeps, Path.Combine(targetFolder, "Settings.deps.json"), true);
        }

        private static void WriteGamePlayerVulkanBackendPreference(string targetBinDir)
        {
            try
            {
                string path = Path.Combine(targetBinDir, "graphics_backend.json");
                File.WriteAllText(path, "{\n  \"Backend\": \"Vulkan\"\n}\n");
                Console.WriteLine($"[CreateBuild] Wrote Vulkan graphics_backend.json to {path}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CreateBuild] Warning: could not write graphics_backend.json: {ex.Message}");
            }
        }

        /// <summary>
        /// Dev builds: <c>dotnet build</c> GamePlayer for Debug/Release when the template is missing
        /// or older than the editor's Virtual3D.dll / GamePlayer sources. Installed runtimes copy as-is.
        /// </summary>
        private static string EnsureGamePlayerTemplateBuilt(string editorBaseDir, bool debugBuild)
        {
            string configuration = debugBuild ? "Debug" : "Release";
            string templateBin = ResolveGamePlayerTemplateBinPath(editorBaseDir, debugBuild);

            if (VirtualInstall.IsInstalledRuntime)
            {
                if (!Directory.Exists(templateBin))
                {
                    throw new DirectoryNotFoundException(
                        Loc.Tf("Create Build failed: GamePlayer install folder not found at {0}", templateBin));
                }
                return templateBin;
            }

            string? csproj = FindGamePlayerCsproj(editorBaseDir);
            if (string.IsNullOrEmpty(csproj))
            {
                if (Directory.Exists(templateBin) && File.Exists(Path.Combine(templateBin, "GamePlayer.exe")))
                {
                    Console.WriteLine("[CreateBuild] GamePlayer.csproj not found — using existing template.");
                    return templateBin;
                }

                throw new FileNotFoundException(
                    Loc.T("Create Build failed: could not find GamePlayer.csproj to rebuild the player."));
            }

            if (IsGamePlayerTemplateCurrent(templateBin, editorBaseDir, csproj))
            {
                Console.WriteLine($"[CreateBuild] GamePlayer template is up to date ({configuration}): {templateBin}");
                return templateBin;
            }

            Console.WriteLine($"[CreateBuild] Building GamePlayer ({configuration}|x64) from {csproj}...");
            var psi = new ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments = $"build \"{csproj}\" -c {configuration} -p:Platform=x64 --nologo -v:minimal",
                WorkingDirectory = Path.GetDirectoryName(csproj) ?? editorBaseDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException(Loc.T("Create Build failed: could not start dotnet build for GamePlayer."));

            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();

            if (!string.IsNullOrWhiteSpace(stdout))
                Console.WriteLine(stdout.TrimEnd());
            if (!string.IsNullOrWhiteSpace(stderr))
                Console.WriteLine(stderr.TrimEnd());

            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    Loc.Tf("Create Build failed: GamePlayer {0} build exited with code {1}.", configuration, process.ExitCode));
            }

            // csproj OutputPath is templates/GamePlayer under the matching config bin.
            string builtBin = ResolveGamePlayerTemplateBinPath(editorBaseDir, debugBuild);
            if (!File.Exists(Path.Combine(builtBin, "GamePlayer.exe")))
            {
                throw new FileNotFoundException(
                    Loc.Tf("Create Build failed: GamePlayer.exe missing after build at {0}", builtBin));
            }

            Console.WriteLine($"[CreateBuild] GamePlayer {configuration} ready at {builtBin}");
            return builtBin;
        }

        private static string ResolveGamePlayerTemplateBinPath(string editorBaseDir, bool debugBuild)
        {
            if (VirtualInstall.IsInstalledRuntime)
                return VirtualInstall.ResolveGamePlayerBinPath(editorBaseDir);

            // editorBaseDir = .../bin/{platform}/{config}/{tfm}/
            // Prefer the local templates folder when the editor config already matches the
            // requested build (avoids .../Release/Release/... when shipping from a Release editor).
            string desiredConfig = debugBuild ? "Debug" : "Release";
            string localTemplate = Path.Combine(editorBaseDir, "templates", "GamePlayer");

            var tfmDir = new DirectoryInfo(editorBaseDir);
            DirectoryInfo? configDir = tfmDir.Parent;
            DirectoryInfo? platformDir = configDir?.Parent;
            if (configDir == null || platformDir == null)
                return localTemplate;

            if (configDir.Name.Equals(desiredConfig, StringComparison.OrdinalIgnoreCase))
                return localTemplate;

            return Path.Combine(platformDir.FullName, desiredConfig, tfmDir.Name, "templates", "GamePlayer");
        }

        private static string? FindGamePlayerCsproj(string editorBaseDir)
        {
            // editorBaseDir = <repo>/Virtual3D/bin/<platform>/<config>/<tfm>/
            string? dir = editorBaseDir;
            for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
            {
                string candidate = Path.Combine(dir, "GamePlayer", "GamePlayer.csproj");
                if (File.Exists(candidate))
                    return candidate;

                // Also accept repo root when walking from Virtual3D project folder.
                string sibling = Path.Combine(dir, "..", "GamePlayer", "GamePlayer.csproj");
                try
                {
                    sibling = Path.GetFullPath(sibling);
                    if (File.Exists(sibling))
                        return sibling;
                }
                catch { /* ignore */ }

                dir = Directory.GetParent(dir)?.FullName;
            }

            return null;
        }

        private static bool IsGamePlayerTemplateCurrent(string templateBin, string editorBaseDir, string gamePlayerCsproj)
        {
            string exe = Path.Combine(templateBin, "GamePlayer.exe");
            string playerDll = Path.Combine(templateBin, "GamePlayer.dll");
            string engineDll = Path.Combine(templateBin, "Virtual3D.dll");
            if (!File.Exists(exe) || !File.Exists(playerDll) || !File.Exists(engineDll))
                return false;

            DateTime templateTime = File.GetLastWriteTimeUtc(engineDll);
            if (File.GetLastWriteTimeUtc(playerDll) > templateTime)
                templateTime = File.GetLastWriteTimeUtc(playerDll);

            // Editor engine beside us — if newer, player must rebuild to pick up fixes.
            string editorEngine = Path.Combine(editorBaseDir, "Virtual3D.dll");
            if (File.Exists(editorEngine) && File.GetLastWriteTimeUtc(editorEngine) > templateTime.AddSeconds(2))
            {
                Console.WriteLine("[CreateBuild] GamePlayer template older than editor Virtual3D.dll — rebuild required.");
                return false;
            }

            string? gamePlayerDir = Path.GetDirectoryName(gamePlayerCsproj);
            string? repoRoot = Directory.GetParent(gamePlayerDir ?? "")?.FullName;
            string engineProjDir = !string.IsNullOrEmpty(repoRoot)
                ? Path.Combine(repoRoot, "VirtualEngine")
                : "";
            string shadersDir = !string.IsNullOrEmpty(engineProjDir)
                ? Path.Combine(engineProjDir, "ShadersVK")
                : "";

            if (HasNewerSourceThan(gamePlayerDir, templateTime, "*.cs", "*.csproj")
                || HasNewerSourceThan(engineProjDir, templateTime, "*.cs", "*.csproj")
                || HasNewerSourceThan(shadersDir, templateTime, "*.frag", "*.vert", "*.comp", "*.glsl", "*.spv"))
            {
                Console.WriteLine("[CreateBuild] GamePlayer/VirtualEngine/ShadersVK newer than template — rebuild required.");
                return false;
            }

            return true;
        }

        private static bool HasNewerSourceThan(string? directory, DateTime utcCutoff, params string[] patterns)
        {
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
                return false;

            try
            {
                foreach (string pattern in patterns)
                {
                    foreach (string file in Directory.EnumerateFiles(directory, pattern, SearchOption.AllDirectories))
                    {
                        // Skip obj/bin noise.
                        if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                            || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (File.GetLastWriteTimeUtc(file) > utcCutoff.AddSeconds(2))
                            return true;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CreateBuild] Source stamp check failed ({directory}): {ex.Message}");
            }

            return false;
        }

        /// <summary>
        /// Rebuilds <c>data/engine.content</c> from current ShadersVK sources (recompiling stale SPIR-V)
        /// and copies it into the GamePlayer bin and the local templates folder.
        /// </summary>
        private static void RefreshGamePlayerEngineContent(string editorBaseDir, string targetBinDir)
        {
            Console.WriteLine("[CreateBuild] Rebuilding engine.content for game pack...");
            ContentSystem.RebuildEngineContent(editorBaseDir);

            string srcDir = Path.Combine(editorBaseDir, "data");
            string destDir = Path.Combine(targetBinDir, "data");
            Directory.CreateDirectory(destDir);

            foreach (string name in new[] { "engine.content", "engine.index" })
            {
                string src = Path.Combine(srcDir, name);
                if (!File.Exists(src))
                {
                    throw new FileNotFoundException(
                        Loc.Tf("Create Build failed: missing {0} after engine.content rebuild.", src));
                }

                string dest = Path.Combine(destDir, name);
                File.Copy(src, dest, true);
                Console.WriteLine($"[CreateBuild] Wrote fresh {name} ({new FileInfo(src).Length} bytes) -> {dest}");

                // Keep templates/GamePlayer/data in sync so the next copy is not a months-old pack.
                string templateData = Path.Combine(editorBaseDir, "templates", "GamePlayer", "data");
                try
                {
                    Directory.CreateDirectory(templateData);
                    File.Copy(src, Path.Combine(templateData, name), true);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[CreateBuild] WARNING: could not refresh template {name}: {ex.Message}");
                }
            }
        }

        private static void CopyPlayerNativeDependencies(string editorBaseDir, string targetBinDir)
        {
            // LFCAccelerator.dll imports amd_fidelityfx_vk.dll for FSR3 (see LFCAccelerator.vcxproj post-build).
            // FFmpeg natives are required by GameVideo / cinematic video playback.
            var nativeFiles = new List<string>
            {
                "LFCAccelerator.dll",
                "amd_fidelityfx_vk.dll",
            };

            if (Directory.Exists(editorBaseDir))
            {
                foreach (string pattern in new[] { "avcodec-*.dll", "avformat-*.dll", "avutil-*.dll", "avdevice-*.dll", "avfilter-*.dll", "swscale-*.dll", "swresample-*.dll", "postproc-*.dll" })
                {
                    foreach (string path in Directory.GetFiles(editorBaseDir, pattern))
                        nativeFiles.Add(Path.GetFileName(path));
                }
            }

            var copied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string fileName in nativeFiles)
            {
                if (!copied.Add(fileName))
                    continue;

                string src = Path.Combine(editorBaseDir, fileName);
                if (!File.Exists(src))
                {
                    Console.WriteLine($"[CreateBuild] Native dependency not found beside editor, skipping: {src}");
                    continue;
                }

                string dest = Path.Combine(targetBinDir, fileName);
                File.Copy(src, dest, true);
                Console.WriteLine($"[CreateBuild] Copied native dependency {fileName}");
            }
        }

        private static void RemoveLoosePlayerOutputArtifacts(string targetBinDir, string targetGameDir)
        {
            // Keep ShadersVK — GamePlayer must resolve SPIR-V the same way as Test Project
            // (output/ShadersVK with source recompile). Only strip the legacy GL Shaders folder
            // and stale shader_cache so they cannot shadow the Vulkan set.
            string legacyGlShaders = Path.Combine(targetBinDir, "Shaders");
            if (Directory.Exists(legacyGlShaders))
            {
                Directory.Delete(legacyGlShaders, true);
                Console.WriteLine($"[CreateBuild] Removed loose legacy shader folder: {legacyGlShaders}");
            }

            string shaderCacheDir = Path.Combine(targetBinDir, "shader_cache");
            if (Directory.Exists(shaderCacheDir))
            {
                Directory.Delete(shaderCacheDir, true);
                Console.WriteLine($"[CreateBuild] Removed stale shader_cache: {shaderCacheDir}");
            }

            string strayRustDll = Path.Combine(targetGameDir, "binVirtualRust.dll");
            if (File.Exists(strayRustDll))
            {
                File.Delete(strayRustDll);
                Console.WriteLine($"[CreateBuild] Removed stray {strayRustDll}");
            }

            RemoveLegacyEngineAssemblies(targetBinDir);
        }

        /// <summary>
        /// Copies the live VirtualEngine ShadersVK tree into the game bin so GamePlayer
        /// loads the same SPIR-V/sources as Test Project (not a stale editor-bin copy).
        /// </summary>
        private static void CopyFreshShadersVkToGameBin(string editorBaseDir, string targetBinDir)
        {
            // Prefer live VirtualEngine/ShadersVK (what Test Project compiles from).
            // Editor-bin ShadersVK can lag (Debug Create Builds were missing CSM road bias).
            string? src = null;
            if (Directory.Exists(Virtual3D.Draw.VulkanShaderCompiler.SHADER_DIR))
                src = Virtual3D.Draw.VulkanShaderCompiler.SHADER_DIR;
            else
            {
                string editorLocal = Path.Combine(editorBaseDir, "ShadersVK");
                if (Directory.Exists(editorLocal))
                    src = editorLocal;
            }

            if (string.IsNullOrEmpty(src) || !Directory.Exists(src))
            {
                Console.WriteLine("[CreateBuild] WARNING: no ShadersVK to copy into game bin.");
                return;
            }

            string dest = Path.Combine(targetBinDir, "ShadersVK");
            if (Directory.Exists(dest))
                Directory.Delete(dest, true);
            CopyDirectory(src, dest);
            Console.WriteLine($"[CreateBuild] Copied ShadersVK ({src}) -> {dest}");

            // Keep the GamePlayer template tree current so the next Create Build copy
            // is not months-old shader SPIR-V if RefreshEngineContent is skipped.
            string templateShaders = Path.Combine(editorBaseDir, "templates", "GamePlayer", "ShadersVK");
            try
            {
                if (Directory.Exists(templateShaders))
                    Directory.Delete(templateShaders, true);
                CopyDirectory(src, templateShaders);
                Console.WriteLine($"[CreateBuild] Synced ShadersVK -> {templateShaders}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CreateBuild] WARNING: could not refresh template ShadersVK: {ex.Message}");
            }

            // Editor output ShadersVK (Test Project / SceneView) should match the same tree.
            string editorShaders = Path.Combine(editorBaseDir, "ShadersVK");
            try
            {
                if (Directory.Exists(editorShaders))
                    Directory.Delete(editorShaders, true);
                CopyDirectory(src, editorShaders);
                Console.WriteLine($"[CreateBuild] Synced ShadersVK -> {editorShaders}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CreateBuild] WARNING: could not refresh editor ShadersVK: {ex.Message}");
            }
        }

        private static void RemoveLegacyEngineAssemblies(string targetBinDir)
        {
            string canonicalEngineDll = Path.Combine(targetBinDir, "Virtual3D.dll");
            if (!File.Exists(canonicalEngineDll))
                return;

            foreach (string legacyName in new[] { "VirtualEngine.dll", "LightFolds.dll" })
            {
                string legacyPath = Path.Combine(targetBinDir, legacyName);
                if (!File.Exists(legacyPath))
                    continue;

                File.Delete(legacyPath);
                Console.WriteLine($"[CreateBuild] Removed legacy duplicate engine assembly: {legacyPath}");
            }
        }

        /// <summary>
        /// VirtualEngine ships as <c>Virtual3D.dll</c> (<c>AssemblyName</c>). After copying the
        /// GamePlayer template, ensure the game bin has that assembly — prefer the template's
        /// (just rebuilt) copy, fall back to the editor bin, and hard-fail if still missing.
        /// </summary>
        private static void EnsureCanonicalEngineDllInGameBin(string templateBin, string editorBaseDir, string targetBinDir)
        {
            const string engineDllName = "Virtual3D.dll";
            string dest = Path.Combine(targetBinDir, engineDllName);
            string fromTemplate = Path.Combine(templateBin, engineDllName);
            string fromEditor = Path.Combine(editorBaseDir, engineDllName);

            string? bestSrc = null;
            DateTime bestTime = DateTime.MinValue;
            if (File.Exists(fromTemplate))
            {
                bestSrc = fromTemplate;
                bestTime = File.GetLastWriteTimeUtc(fromTemplate);
            }
            if (File.Exists(fromEditor))
            {
                DateTime editorTime = File.GetLastWriteTimeUtc(fromEditor);
                if (bestSrc == null || editorTime > bestTime.AddSeconds(2))
                {
                    bestSrc = fromEditor;
                    bestTime = editorTime;
                }
            }

            if (bestSrc == null)
            {
                throw new FileNotFoundException(
                    Loc.Tf(
                        "Create Build failed: {0} missing after GamePlayer copy (expected beside template or editor; VirtualEngine AssemblyName).",
                        engineDllName));
            }

            File.Copy(bestSrc, dest, true);
            Console.WriteLine(
                $"[CreateBuild] Ensured {engineDllName} in game bin from {bestSrc} ({new FileInfo(dest).Length} bytes, utc {bestTime:o})");

            // Stale/alternate assembly names must not shadow the canonical engine.
            RemoveLegacyEngineAssemblies(targetBinDir);
        }

        private static void CopyDirectory(string sourceDir, string targetDir)
        {
            Directory.CreateDirectory(targetDir);

            foreach (string file in Directory.GetFiles(sourceDir))
            {
                string targetFile = Path.Combine(targetDir, Path.GetFileName(file));
                File.Copy(file, targetFile, true);
            }

            foreach (string subDir in Directory.GetDirectories(sourceDir))
            {
                string targetSubDir = Path.Combine(targetDir, Path.GetFileName(subDir));
                CopyDirectory(subDir, targetSubDir);
            }
        }

        private void ClosePreview()
        {
            if (_gamePreview != null)
            {
                _gamePreview.Runner?.Stop();
                UI.RemoveControl(_gamePreview);
                _gamePreview.Dispose();
                _gamePreview = null;
            }

            UI.AllowInputDuringPlay = false;
            Virtual3D.Input.GameInput.SuppressHostCursorGrab = false;
            Virtual3D.Input.GameInput.SetMouseMode(Virtual3D.Input.MouseMode.GUI, Window);

            if (_testProjectBtn != null)
                _testProjectBtn.IsEnabled = true;
        }

        private void HandleStateFileDrop(string filePath, bool isInitialState)
        {
            if (ValidateStateFile(filePath))
            {
                string relativePath = GetRelativePath(filePath, ProjectInfo.CurrentProjectPath);

                if (isInitialState)
                {
                    if (_initialStateInput != null)
                    {
                        _initialStateInput.Text = relativePath;
                    }
                }
                else
                {
                    AddAdditionalState(relativePath);
                }
                SaveProjectInfo();
            }
            else
            {
                IMessageBox.Show(UI, Loc.T("Invalid State File"),
                    Loc.Tf("The selected file does not inherit from State.\n\nFile: {0}", Path.GetFileName(filePath)));
            }
        }

        private void AddAdditionalState(string relativePath)
        {
            // Don't add duplicates
            if (_additionalStates.Contains(relativePath)) return;

            _additionalStates.Add(relativePath);
            RebuildStatesList();
        }

        private void RemoveAdditionalState(string relativePath)
        {
            _additionalStates.Remove(relativePath);
            RebuildStatesList();
            SaveProjectInfo();
        }

        private void RebuildStatesList()
        {
            if (_statesListBox == null) return;
            _statesListBox.ClearChildren();

            foreach (var statePath in _additionalStates)
            {
                var row = new IHBox
                {
                    Size = new Vector2(780, 28), // Fills the container better
                    AutoSizeChildren = false,
                    HorizontalAlignment = HAlignment.Left,
                    VerticalAlignment = VAlignment.Center,
                    Interval = 10,
                    Padding = new Vector4(8, 2, 8, 2)
                };

                var label = new TextLabel
                {
                    Text = statePath,
                    Size = new Vector2(700, 24),
                    TextScale = 0.85f,
                    TextColor = new Vector4(0.85f, 0.85f, 0.85f, 1.0f) // Slightly brighter text
                };
                row.AddChild(label);

                string capturedPath = statePath; // Capture for closure
                var removeBtn = new TextButton
                {
                    Text = "✕",
                    Size = new Vector2(26, 22),
                    TextScale = 0.8f,
                    ShowBody = true,
                    Tooltip = Loc.T("Remove this state")
                };
                removeBtn.OnClick = () => RemoveAdditionalState(capturedPath);
                row.AddChild(removeBtn);

                _statesListBox.AddChild(row);
            }
        }

        private void LoadOrCreateProjectInfo()
        {
            string projectDir = ProjectInfo.CurrentProjectPath;
            _projectInfoPath = Path.Combine(projectDir, "project.info");

            // Read from disk directly for settings persistence
            string? configText = null;
            if (File.Exists(_projectInfoPath))
            {
                configText = File.ReadAllText(_projectInfoPath);
            }

            if (!string.IsNullOrEmpty(configText))
            {
                try
                {
                    string[] lines = configText.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
                    if (lines.Length > 0 && !string.IsNullOrWhiteSpace(lines[0]) && _initialStateInput != null)
                    {
                        _initialStateInput.Text = lines[0].Trim();
                    }

                    // Lines 1+ are additional states
                    _additionalStates.Clear();
                    for (int i = 1; i < lines.Length; i++)
                    {
                        string line = lines[i].Trim();
                        if (!string.IsNullOrWhiteSpace(line))
                        {
                            _additionalStates.Add(line);
                        }
                    }
                    RebuildStatesList();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Failed to parse project.info: {ex.Message}");
                }
            }
            else
            {
                try
                {
                    if (Directory.Exists(projectDir))
                    {
                        File.WriteAllText(_projectInfoPath, "");
                        Console.WriteLine($"Created project.info at: {_projectInfoPath}");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Failed to create project.info: {ex.Message}");
                }
            }
        }

        private void SaveProjectInfo()
        {
            if (string.IsNullOrEmpty(_projectInfoPath)) return;

            try
            {
                var lines = new List<string>();
                lines.Add(_initialStateInput?.Text ?? "");
                lines.AddRange(_additionalStates);
                File.WriteAllLines(_projectInfoPath, lines);
                Console.WriteLine($"Saved project.info ({lines.Count} lines)");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Failed to save project.info: {ex.Message}");
            }
        }

        private void BrowseForInitialState()
        {
            FileBrowser.Show(UI, new FileBrowserOptions
            {
                MemoryKey = "SProjectManager.InitialState",
                Title = Loc.T("Select an Initial State (.cs)"),
                Mode = FileBrowserMode.Open,
                InitialDirectory = Directory.Exists(ProjectInfo.CurrentProjectPath) ? ProjectInfo.CurrentProjectPath : null,
                Filter = "*.cs",
                FilterDisplayName = Loc.T("C# Files"),
                SelectButtonText = Loc.T("Select")
            }, path =>
            {
                if (!string.IsNullOrWhiteSpace(path))
                    HandleStateFileDrop(path, true);
            });
        }

        private void BrowseForAdditionalState()
        {
            FileBrowser.Show(UI, new FileBrowserOptions
            {
                MemoryKey = "SProjectManager.AdditionalState",
                Title = Loc.T("Select a State (.cs) to add"),
                Mode = FileBrowserMode.Open,
                InitialDirectory = Directory.Exists(ProjectInfo.CurrentProjectPath) ? ProjectInfo.CurrentProjectPath : null,
                Filter = "*.cs",
                FilterDisplayName = Loc.T("C# Files"),
                SelectButtonText = Loc.T("Select")
            }, path =>
            {
                if (!string.IsNullOrWhiteSpace(path))
                    HandleStateFileDrop(path, false);
            });
        }

        private bool ValidateStateFile(string filePath)
        {
            try
            {
                string content = File.ReadAllText(filePath);
                if (content.Contains(": State") || content.Contains(":State") ||
                    content.Contains(": GameState") || content.Contains(":GameState"))
                {
                    return true;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        private string GetRelativePath(string fullPath, string basePath)
        {
            if (!basePath.EndsWith(Path.DirectorySeparatorChar.ToString()))
                basePath += Path.DirectorySeparatorChar;

            if (fullPath.StartsWith(basePath, StringComparison.OrdinalIgnoreCase))
            {
                return fullPath.Substring(basePath.Length);
            }

            return fullPath;
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);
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

            if (_mainMenu != null)
            {
                _mainMenu.Size = new Vector2(e.Width, _mainMenu.Size.Y);
            }

            if (_bgWindow != null)
            {
                _bgWindow.Size = new Vector2(e.Width, e.Height);
                
                if (_actionToolbar != null)
                {
                    _actionToolbar.Size = new Vector2(_bgWindow.Size.X, _actionToolbar.Size.Y);
                }

                if (_rootSplitter != null)
                {
                    float contentAreaHeight = _bgWindow.Size.Y - _bgWindow.TitleBarHeight - 30 - 42;
                    _rootSplitter.Size = new Vector2(e.Width, contentAreaHeight);
                    _rootSplitter.RecalculateLayout();
                }
            }
        }

        public override void DestroyState()
        {
            ClosePreview();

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

    /// <summary>
    /// A VBox that accepts .cs file drops and highlights when dragging over it.
    /// </summary>
    public class StatesListDropTarget : IVBox
    {
        public Action<string>? OnFileDrop { get; set; }
        private bool _isDragHovering = false;

        public override void OnDragEnter(object data)
        {
            base.OnDragEnter(data);
            if (data is DragContent dc && dc.Extension == ".cs")
            {
                _isDragHovering = true;
            }
        }

        public override void OnDragLeave(object data)
        {
            base.OnDragLeave(data);
            _isDragHovering = false;
        }

        public override void OnDrop(object data)
        {
            base.OnDrop(data);
            _isDragHovering = false;
            if (data is DragContent dc && dc.Extension == ".cs")
            {
                OnFileDrop?.Invoke(dc.FilePath);
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            Vector2 absPos = GetAbsolutePosition();

            // Background
            renderer.DrawRect(absPos, Size, new Vector4(0.12f, 0.12f, 0.13f, 1.0f), null);
            
            // Border — highlight blue if dragging over or normal gray
            Vector4 borderColor = _isDragHovering 
                ? new Vector4(0.4f, 0.6f, 1.0f, 1.0f) 
                : new Vector4(0.2f, 0.2f, 0.22f, 1.0f);
            renderer.DrawRectOutline(absPos, Size, borderColor, _isDragHovering ? 2f : 1f);

            // Draw "Drop states here" hint if empty
            if (Children.Count == 0 && font != null)
            {
                string hint = "Drop .cs State files here or click + Add State";
                Vector2 textSize = font.MeasureString(hint, 0.8f);
                float x = absPos.X + (Size.X - textSize.X) * 0.5f;
                float y = absPos.Y + (Size.Y - textSize.Y) * 0.5f + font.Ascent * 0.8f;
                font.DrawString(renderer, hint, new Vector2(x, y), 0.8f, new Vector4(0.4f, 0.4f, 0.45f, 1.0f));
            }

            base.OnRender(renderer, font);
        }
    }
}
