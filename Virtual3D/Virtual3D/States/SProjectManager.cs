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
        /// <summary>When set, only matching extensions accept a drop (e.g. ".cs"). Null = any file.</summary>
        public Func<string, bool>? AcceptExtension { get; set; }
        private bool _isDragHovering = false;

        private static bool Accepts(DragContent dc, Func<string, bool>? filter)
        {
            if (filter != null)
                return filter(dc.Extension);
            return !string.IsNullOrEmpty(dc.FilePath);
        }

        public override void OnDragEnter(object data)
        {
            base.OnDragEnter(data);
            if (data is DragContent dc && Accepts(dc, AcceptExtension))
                _isDragHovering = true;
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
            if (data is DragContent dc && Accepts(dc, AcceptExtension))
                OnFileDrop?.Invoke(dc.FilePath);
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            base.OnRender(renderer, font);

            if (_isDragHovering)
            {
                UITheme? theme = GameUI.CurrentTheme;
                Vector4 accent = theme?.HubAccentColor ?? new Vector4(0.35f, 0.55f, 0.95f, 1f);
                renderer.DrawRectOutline(Vector2.Zero, Size, accent, 2f);
            }
        }
    }

    public class SProjectManager : State
    {
        private Draw2D? _renderer;
        private IProjectManagerMenu? _mainMenu;
        private IWindow? _bgWindow;
        private ProjectManagerHome? _home;

        private DropTargetInput? _initialStateInput;
        private string _projectInfoPath = "";
        private IGamePreview? _gamePreview;
        private IButton? _testProjectBtn;
        private IButton? _createContentBtn;
        private IButton? _createBuildBtn;
        private IButton? _rebuildBuildBtn;
        private ICheckbox? _debugGameBuildCheckbox;
        private ICheckbox? _compressBuildCheckbox;
        private ICheckbox? _encryptBuildCheckbox;
        private ICheckbox? _embedIconCheckbox;

        public override void InitState()
        {
            base.InitState();

            // VFS is now automatically initialized via ProjectInfo.CurrentProjectPath setter

            Virtual3D.Scripting.ScriptRuntimeErrors.OnEditorTestFailure = (title, body) =>
            {
                ClosePreview();
                if (UI != null)
                    IMessageBox.Show(UI, title, body);
            };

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
                EnableScrollbar = false
            };
            _bgWindow.MainMenu = _mainMenu;
            UI.LayoutShellContent(_bgWindow, Window.ClientSize.X, Window.ClientSize.Y);

            _home = new ProjectManagerHome();
            _initialStateInput = _home.StartupInput;
            _initialStateInput.AcceptExtension = ext => ext == ".cs" || ext == ".rl";
            _initialStateInput.OnFileDrop = filePath => HandleStateFileDrop(filePath, true);
            _home.OnBrowseStartup = () => BrowseForInitialState();
            _home.OnBrowseSplash = () => BrowseForBrandingImage(isSplash: true);
            _home.OnBrowseIcon = () => BrowseForBrandingImage(isSplash: false);
            _home.OnBrowseIntroVideo = () => BrowseForIntroVideo();
            _home.OnBrowseGameCursor = () => BrowseForGameCursor();
            _home.OnClearSplash = () => SetBrandingPath(isSplash: true, null);
            _home.OnClearIcon = () => SetBrandingPath(isSplash: false, null);
            _home.OnClearIntroVideo = () => SetIntroVideoPath(null);
            _home.OnClearGameCursor = () => SetGameCursorPath(null);
            _home.OnBrandingChanged = () => SaveProjectBranding();
            _home.OnPackOptionsChanged = () => SaveProjectPackOptions();
            _home.OnTestProject = () => TestProject();
            _home.OnCreateContent = () => BuildContent();
            _home.OnCreateBuild = () => CreateBuild();
            _home.OnRebuildBuild = () => RebuildBuild();
            _home.SplashPathInput.OnFileDrop = path => HandleBrandingImageDrop(path, true);
            _home.IconPathInput.OnFileDrop = path => HandleBrandingImageDrop(path, false);
            _home.IntroVideoPathInput.OnFileDrop = path => HandleIntroVideoDrop(path);
            _home.GameCursorPathInput.OnFileDrop = path => HandleGameCursorDrop(path);
            _testProjectBtn = _home.TestProjectButton;
            _createContentBtn = _home.CreateContentButton;
            _createBuildBtn = _home.CreateBuildButton;
            _rebuildBuildBtn = _home.RebuildBuildButton;
            _debugGameBuildCheckbox = _home.DebugBuildCheckbox;
            _compressBuildCheckbox = _home.CompressBuildCheckbox;
            _encryptBuildCheckbox = _home.EncryptBuildCheckbox;
            _embedIconCheckbox = _home.EmbedIconCheckbox;
            _bgWindow.AddChild(_home);
            LayoutHome();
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
            bool success;
            if (normalizedInitial.EndsWith(".rl", StringComparison.OrdinalIgnoreCase))
            {
                // Resonance state: no Roslyn compile, the runner hosts the .rl class directly.
                success = runner.StartResonanceState(projectDir, normalizedInitial);
            }
            else
            {
                var compileList = ScriptManager.CollectGameCompileFiles(
                    projectDir, normalizedInitial, new[] { normalizedInitial });

                // Add any VFS-only .cs scripts that aren't already on disk (include all States —
                // GetState transitions need every state in the compiled assembly).
                foreach (string vfsFile in ResourceManager.GetVfsFiles(""))
                {
                    if (!vfsFile.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                        continue;
                    string nf = vfsFile.Replace('\\', '/');
                    if (!ScriptManager.ShouldCompileGameScript(nf))
                        continue;
                    if (!compileList.Contains(nf))
                        compileList.Add(nf);
                }

                success = runner.CompileAndStart(projectDir, normalizedInitial, compileList);
            }

            if (!success)
            {
                Virtual3D.Scripting.ScriptRuntimeErrors.Present(
                    Loc.T("Compilation Failed"),
                    runner.StatusMessage);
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
                    SetBuildActionsEnabled(false);
                });

                try
                {
                    ContentPackOptions packOptions = ResolveProjectPackOptions(outputDir, reuseExistingKey: true);
                    string packLabel = DescribePackOptions(packOptions);
                    ContentSystem.PackDirectory(sourceDir, outputDir, (cur, tot, file) => {
                        // Update progress on main thread
                        UI.Post(() => {
                            progressWindow?.UpdateProgress(cur, tot, $"{packLabel}: {file}");
                        });
                    }, packOptions);
                    FinalizeProjectContentKey(outputDir, packOptions);

                    Console.WriteLine($"Successfully packed project content to {outputDir} ({packLabel})");
                    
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
                        SetBuildActionsEnabled(true);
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
                    SetBuildActionsEnabled(false);
                });

                try
                {
                    string editorBaseDir = AppDomain.CurrentDomain.BaseDirectory;
                    string sourceDir = ProjectInfo.CurrentProjectPath;
                    string playerConfiguration = debugBuild ? "Debug" : "Release";

                    VirtualInstall.Initialize();
                    EnsureCreateBuildTools(editorBaseDir);

                    // Step 1: Pack project content into the build output (compress/encrypt from Project Manager)
                    string targetDataDir = Path.Combine(targetFolder, "game", "data");
                    if (Directory.Exists(targetDataDir))
                        Directory.Delete(targetDataDir, true);
                    Directory.CreateDirectory(targetDataDir);

                    ContentPackOptions packOptions = ResolveProjectPackOptions(targetDataDir, reuseExistingKey: false);
                    string packLabel = DescribePackOptions(packOptions);
                    UI.Post(() => progressWindow?.UpdateProgress(0, 100, $"Packing ({packLabel})..."));
                    ContentSystem.PackDirectory(sourceDir, targetDataDir, (cur, tot, file) =>
                    {
                        UI.Post(() => progressWindow?.UpdateProgress(cur, tot, $"{packLabel}: {file}"));
                    }, packOptions);
                    FinalizeProjectContentKey(targetDataDir, packOptions);
                    Console.WriteLine($"[CreateBuild] Packed content ({packLabel}) -> {targetDataDir}");

                    // Step 2: Write game.info for standalone launch from project.info (editor source of truth)
                    UI.Post(() => progressWindow?.UpdateProgress(55, 100, "Copying game configuration..."));
                    SyncBuildGameMetadata(sourceDir, targetFolder);

                    // Step 3–5: GamePlayer / launcher / Settings + icons
                    SyncBuildRuntimeBinaries(
                        editorBaseDir,
                        targetFolder,
                        debugBuild,
                        wipeBinFirst: true,
                        progress: msg => UI.Post(() => progressWindow?.UpdateProgress(70, 100, msg)));

                    ProjectSettings.ApplyLastBuildFolder(targetFolder);
                    BrowserPathMemory.Set("SProjectManager.BuildDestination", targetFolder);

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
                        SetBuildActionsEnabled(true);
                    });
                }
            });
        }

        /// <summary>
        /// Incremental update of the last Create Build folder: rebuild only changed content
        /// pack entries, sync branding/settings, and refresh GamePlayer / launcher / Settings
        /// (always refresh runtime when staleness cannot be determined cheaply).
        /// </summary>
        private void RebuildBuild()
        {
            if (string.IsNullOrEmpty(ProjectInfo.CurrentProjectPath))
            {
                IMessageBox.Show(UI, Loc.T("No Project"), Loc.T("Please load a project before rebuilding a build."));
                return;
            }

            string? buildFolder = ResolveLastBuildFolder();
            if (string.IsNullOrEmpty(buildFolder))
            {
                IMessageBox.Show(UI, Loc.T("No Build Found"),
                    Loc.T("No previous Create Build folder found. Run Create Build once, then use Rebuild."));
                return;
            }

            string dataDir = Path.Combine(buildFolder, "game", "data");
            string contentPath = Path.Combine(dataDir, "data.content");
            string indexPath = Path.Combine(dataDir, "data.index");
            if (!File.Exists(contentPath) || !File.Exists(indexPath))
            {
                IMessageBox.Show(UI, Loc.T("No Build Found"),
                    Loc.Tf("The last build folder is missing a content pack:\n{0}\n\nRun Create Build first.", buildFolder));
                return;
            }

            bool debugBuild = _debugGameBuildCheckbox?.IsChecked == true;

            System.Threading.Tasks.Task.Run(() =>
            {
                IBuildProgressWindow? progressWindow = null;
                UI.Post(() =>
                {
                    progressWindow = IBuildProgressWindow.Show(UI);
                    SetBuildActionsEnabled(false);
                });

                try
                {
                    string editorBaseDir = AppDomain.CurrentDomain.BaseDirectory;
                    string sourceDir = ProjectInfo.CurrentProjectPath;
                    VirtualInstall.Initialize();
                    EnsureCreateBuildTools(editorBaseDir);
                    Directory.CreateDirectory(dataDir);

                    ContentPackOptions packOptions = ResolveProjectPackOptions(dataDir, reuseExistingKey: true);
                    string packLabel = DescribePackOptions(packOptions);
                    UI.Post(() => progressWindow?.UpdateProgress(0, 80, Loc.Tf("Rebuild pack ({0})...", packLabel)));

                    ContentSystem.IncrementalPackResult result = ContentSystem.PackDirectoryIncremental(
                        sourceDir,
                        dataDir,
                        (cur, tot, file) =>
                        {
                            UI.Post(() => progressWindow?.UpdateProgress(cur, tot, $"{packLabel}: {file}"));
                        },
                        packOptions);
                    FinalizeProjectContentKey(dataDir, packOptions);

                    UI.Post(() => progressWindow?.UpdateProgress(82, 100, Loc.T("Syncing branding & settings...")));
                    SyncBuildGameMetadata(sourceDir, buildFolder);

                    // Runtime: refresh GamePlayer / launcher / Settings when stale, otherwise always
                    // (template vs build tree is hard to prove current — safer to re-copy).
                    SyncBuildRuntimeBinaries(
                        editorBaseDir,
                        buildFolder,
                        debugBuild,
                        wipeBinFirst: true,
                        progress: msg => UI.Post(() => progressWindow?.UpdateProgress(90, 100, msg)));

                    ProjectSettings.ApplyLastBuildFolder(buildFolder);
                    BrowserPathMemory.Set("SProjectManager.BuildDestination", buildFolder);

                    string packSummary = result.FellBackToFull
                        ? Loc.Tf("Full re-pack (incompatible or missing prior pack). {0} files.", result.Total)
                        : Loc.Tf("Content: kept {0}, patched {1} in place (total {2}).",
                            result.Reused, result.Rebuilt, result.Total);
                    string summary = Loc.Tf("{0}\nRuntime (GamePlayer / launcher / Settings) refreshed.\n{1}",
                        packSummary, buildFolder);

                    Console.WriteLine($"[RebuildBuild] {summary.Replace('\n', ' ')}");
                    UI.Post(() =>
                    {
                        IMessageBox.Show(UI, Loc.T("Rebuild Complete"), summary);
                    });
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Failed to rebuild: {ex.Message}");
                    UI.Post(() =>
                    {
                        IMessageBox.Show(UI, Loc.T("Rebuild Error"), Loc.Tf("Rebuild failed: {0}", ex.Message));
                    });
                }
                finally
                {
                    UI.Post(() =>
                    {
                        if (progressWindow != null)
                        {
                            UI.RemoveControl(progressWindow);
                            progressWindow.Dispose();
                        }
                        SetBuildActionsEnabled(true);
                    });
                }
            });
        }

        /// <summary>
        /// Copies GamePlayer bin, launcher, Settings, engine.content / ShadersVK, and embeds build icons.
        /// <paramref name="wipeBinFirst"/> deletes <c>game/bin</c> before copy (Create Build / Rebuild).
        /// </summary>
        private static void SyncBuildRuntimeBinaries(
            string editorBaseDir,
            string targetFolder,
            bool debugBuild,
            bool wipeBinFirst,
            Action<string>? progress = null)
        {
            string playerConfiguration = debugBuild ? "Debug" : "Release";
            string targetGameDir = Path.Combine(targetFolder, "game");
            string targetBinDir = Path.Combine(targetGameDir, "bin");
            Directory.CreateDirectory(targetGameDir);

            progress?.Invoke(Loc.Tf("Building GamePlayer ({0})...", playerConfiguration));
            if (wipeBinFirst && Directory.Exists(targetBinDir))
                Directory.Delete(targetBinDir, true);
            Directory.CreateDirectory(targetBinDir);

            string gamePlayerBin = EnsureGamePlayerTemplateBuilt(editorBaseDir, debugBuild);
            progress?.Invoke(Loc.Tf("Copying GamePlayer ({0})...", playerConfiguration));
            CopyDirectory(gamePlayerBin, targetBinDir);
            Console.WriteLine($"[CreateBuild] Copied GamePlayer from {gamePlayerBin}");
            EnsureCanonicalEngineDllInGameBin(gamePlayerBin, editorBaseDir, targetBinDir);

            CopyPlayerNativeDependencies(editorBaseDir, targetBinDir);
            WriteGamePlayerVulkanBackendPreference(targetBinDir);
            RemoveLoosePlayerOutputArtifacts(targetBinDir, targetGameDir);

            progress?.Invoke(Loc.T("Refreshing engine shaders (engine.content)..."));
            RefreshGamePlayerEngineContent(editorBaseDir, targetBinDir);
            CopyFreshShadersVkToGameBin(editorBaseDir, targetBinDir);

            progress?.Invoke(Loc.T("Copying Launch Wrapper..."));
            string startPlayerExe = VirtualInstall.ResolveStartPlayerExePath(editorBaseDir);
            string projectName = Path.GetFileName(ProjectInfo.CurrentProjectPath);
            string targetExeName = string.IsNullOrEmpty(projectName) ? "Game.exe" : projectName + ".exe";
            string destLauncherPath = Path.Combine(targetFolder, targetExeName);
            File.Copy(startPlayerExe, destLauncherPath, true);
            Console.WriteLine($"[CreateBuild] Copied launcher from {startPlayerExe} to {destLauncherPath}");

            progress?.Invoke(Loc.T("Copying Settings App..."));
            string settingsBin = VirtualInstall.ResolveSettingsBinPath(editorBaseDir);
            CopySettingsFiles(settingsBin, targetFolder, strict: VirtualInstall.IsInstalledRuntime);

            string gamePlayerExe = Path.Combine(targetBinDir, "GamePlayer.exe");
            string settingsExe = Path.Combine(targetFolder, "Settings.exe");
            if (!File.Exists(settingsExe))
            {
                throw new FileNotFoundException(
                    "Create Build failed: Settings.exe was not copied into the build folder. " +
                    "Build the Settings project / install templates, then retry.",
                    settingsExe);
            }

            bool embedBuildIcon = ProjectSettings.Current.EmbedBuildIcon;
            string? buildIconIco = ProjectBuildBranding.TryCreateBuildIconIco(
                ProjectInfo.CurrentProjectPath ?? "",
                targetFolder,
                embedIntoExe: embedBuildIcon);
            ApplyBuildIconsToExes(
                buildIconIco,
                embedBuildIcon,
                targetFolder,
                destLauncherPath,
                gamePlayerExe,
                settingsExe);
        }

        private static string? ResolveLastBuildFolder()
        {
            string? fromSettings = ProjectSettings.Current.LastBuildFolder;
            if (!string.IsNullOrWhiteSpace(fromSettings) && Directory.Exists(fromSettings))
                return Path.GetFullPath(fromSettings);

            string? fromMemory = BrowserPathMemory.Get("SProjectManager.BuildDestination");
            if (!string.IsNullOrWhiteSpace(fromMemory) && Directory.Exists(fromMemory))
                return Path.GetFullPath(fromMemory);

            return null;
        }

        /// <summary>Copy game.info / project.settings / engineSettings / branding into a build folder.</summary>
        private static void SyncBuildGameMetadata(string sourceDir, string buildRootFolder)
        {
            string sourceGameDir = Path.Combine(sourceDir, "game");
            string targetGameDir = Path.Combine(buildRootFolder, "game");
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

            string sourceSettings = Path.Combine(sourceDir, ProjectSettings.FileName);
            string targetSettings = Path.Combine(targetGameDir, ProjectSettings.FileName);
            if (File.Exists(sourceSettings))
                File.Copy(sourceSettings, targetSettings, true);

            string sourceEngineSettings = Path.Combine(sourceDir, EngineSettings.FileName);
            string targetEngineSettings = Path.Combine(targetGameDir, EngineSettings.FileName);
            if (File.Exists(sourceEngineSettings))
                File.Copy(sourceEngineSettings, targetEngineSettings, true);
            else
                EngineSettings.Save(targetGameDir);

            ProjectBuildBranding.ApplyToBuildFolder(sourceDir, buildRootFolder);
        }

        private void SetBuildActionsEnabled(bool enabled)
        {
            if (_testProjectBtn != null) _testProjectBtn.IsEnabled = enabled;
            if (_createContentBtn != null) _createContentBtn.IsEnabled = enabled;
            if (_createBuildBtn != null) _createBuildBtn.IsEnabled = enabled;
            if (_rebuildBuildBtn != null) _rebuildBuildBtn.IsEnabled = enabled;
            if (_debugGameBuildCheckbox != null) _debugGameBuildCheckbox.IsEnabled = enabled;
            if (_compressBuildCheckbox != null) _compressBuildCheckbox.IsEnabled = enabled;
            if (_encryptBuildCheckbox != null) _encryptBuildCheckbox.IsEnabled = enabled;
            if (_embedIconCheckbox != null) _embedIconCheckbox.IsEnabled = enabled;
        }

        /// <summary>
        /// Builds pack options from Project Manager / project.settings.json.
        /// When encrypting, reuses an existing project.contentkey if requested (Create Content).
        /// </summary>
        private ContentPackOptions ResolveProjectPackOptions(string outputDataDir, bool reuseExistingKey)
        {
            bool compress = _compressBuildCheckbox?.IsChecked
                ?? ProjectSettings.Current.CompressBuild;
            bool encrypt = _encryptBuildCheckbox?.IsChecked
                ?? ProjectSettings.Current.EncryptBuild;

            byte[]? key = null;
            if (encrypt)
            {
                string keyPath = Path.Combine(outputDataDir, ContentKeyStore.ProjectContentKeyFileName);
                if (reuseExistingKey
                    && ContentKeyStore.TryLoadProjectContentKeyFile(keyPath, out byte[]? existing)
                    && existing != null)
                {
                    key = existing;
                }
                else
                {
                    key = ContentKeyStore.GenerateProjectKey();
                }
            }

            return ContentPackOptions.Create(compress, encrypt, key);
        }

        private static void FinalizeProjectContentKey(string outputDataDir, ContentPackOptions options)
        {
            string keyPath = Path.Combine(outputDataDir, ContentKeyStore.ProjectContentKeyFileName);
            if (options.Encrypt && options.EncryptionKey != null)
            {
                ContentKeyStore.WriteProjectContentKeyFile(outputDataDir, options.EncryptionKey);
                ContentKeyStore.SetProjectContentKey(options.EncryptionKey);
                Console.WriteLine($"[Pack] Wrote {ContentKeyStore.ProjectContentKeyFileName} to {outputDataDir}");
            }
            else if (File.Exists(keyPath))
            {
                try
                {
                    File.Delete(keyPath);
                    Console.WriteLine($"[Pack] Removed unused {ContentKeyStore.ProjectContentKeyFileName}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Pack] Could not remove {ContentKeyStore.ProjectContentKeyFileName}: {ex.Message}");
                }
            }
        }

        private static string DescribePackOptions(ContentPackOptions options)
        {
            string c = options.Compress ? "compress" : "no-compress";
            string e = options.Encrypt ? "encrypt" : "no-encrypt";
            return $"{c}, {e}";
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
                    // Settings.exe is required for Create Build (same project icon is embedded into it).
                    if (strict || string.Equals(fileName, "Settings.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new FileNotFoundException(
                            $"Create Build failed: required Settings file missing from install: {srcPath}");
                    }

                    continue;
                }

                string destPath = Path.Combine(targetFolder, fileName);
                File.Copy(srcPath, destPath, true);
                try
                {
                    FileAttributes attrs = File.GetAttributes(destPath);
                    if ((attrs & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(destPath, attrs & ~FileAttributes.ReadOnly);
                }
                catch
                {
                    // Best-effort so icon embed can update the PE.
                }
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
            Virtual3D.Input.GameInput.PlayViewportSize = OpenTK.Mathematics.Vector2.Zero;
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
                        _initialStateInput.Text = relativePath;
                    RefreshIncludedStates();
                }
                SaveProjectInfo();
            }
            else
            {
                IMessageBox.Show(UI, Loc.T("Invalid State File"),
                    Loc.Tf("The selected file does not inherit from State.\n\nFile: {0}", Path.GetFileName(filePath)));
            }
        }

        private void RefreshIncludedStates()
        {
            _home?.SetIncludedStates(_initialStateInput?.Text ?? "", DiscoverStateScripts());
        }

        private List<string> DiscoverStateScripts()
        {
            var found = new List<string>();
            string projectDir = ProjectInfo.CurrentProjectPath;
            if (string.IsNullOrWhiteSpace(projectDir) || !Directory.Exists(projectDir))
                return found;

            foreach (string pattern in new[] { "*.cs", "*.rl" })
            {
                foreach (string file in Directory.GetFiles(projectDir, pattern, SearchOption.AllDirectories))
                {
                    string lower = file.Replace('/', '\\').ToLowerInvariant();
                    if (lower.Contains("\\bin\\") || lower.Contains("\\obj\\") || lower.Contains("\\.git\\"))
                        continue;
                    if (!ValidateStateFile(file))
                        continue;
                    found.Add(GetRelativePath(file, projectDir).Replace('\\', '/'));
                }
            }

            found.Sort(StringComparer.OrdinalIgnoreCase);
            return found;
        }

        private void LayoutHome()
        {
            if (_bgWindow == null || _home == null)
                return;
            // Home lives in the window content root (below title + menu).
            float top = _bgWindow.GetContentOffset();
            _home.Position = Vector2.Zero;
            _home.Size = new Vector2(_bgWindow.Size.X, Math.Max(0f, _bgWindow.Size.Y - top));
        }

        private void RefreshBrandingFromSettings()
        {
            _home?.SetBranding(
                ProjectSettings.Current.SplashImagePath ?? "",
                ProjectSettings.Current.BuildIconPath ?? "",
                ProjectSettings.Current.ProductDisplayName ?? "",
                ProjectSettings.Current.IntroVideoPath ?? "",
                ProjectSettings.Current.GameCursorPath ?? "");
            _home?.SetPackOptions(
                ProjectSettings.Current.CompressBuild,
                ProjectSettings.Current.EncryptBuild,
                ProjectSettings.Current.EmbedBuildIcon);
        }

        private void SaveProjectBranding()
        {
            if (_home == null)
                return;
            _home.GetBranding(out string splash, out string icon, out string product, out string intro, out string cursor);
            ProjectSettings.ApplyBranding(splash, icon, product, intro, cursor);
        }

        private void SaveProjectPackOptions()
        {
            if (_home == null)
                return;
            _home.GetPackOptions(out bool compress, out bool encrypt, out bool embedIcon);
            ProjectSettings.ApplyPackOptions(compress, encrypt, embedIcon);
        }

        private void SetIntroVideoPath(string? relativeOrNull)
        {
            _home!.IntroVideoPathInput.Text = relativeOrNull ?? "";
            SaveProjectBranding();
        }

        private void SetGameCursorPath(string? relativeOrNull)
        {
            _home!.GameCursorPathInput.Text = relativeOrNull ?? "";
            SaveProjectBranding();
        }

        private void HandleIntroVideoDrop(string filePath)
        {
            string ext = Path.GetExtension(filePath);
            if (!ProjectIntroVideoPlayer.IsVideoExtension(ext))
            {
                IMessageBox.Show(UI, Loc.T("Invalid Video"), Loc.T("Use a supported video file (mp4, webm, mov, mkv, avi)."));
                return;
            }

            string relative = GetRelativePath(filePath, ProjectInfo.CurrentProjectPath).Replace('\\', '/');
            SetIntroVideoPath(relative);
        }

        private void HandleGameCursorDrop(string filePath)
        {
            string ext = Path.GetExtension(filePath);
            if (!ProjectBuildBranding.IsGameCursorExtension(ext))
            {
                IMessageBox.Show(UI, Loc.T("Invalid Cursor"), Loc.T("Use BMP, PNG, JPG/JPEG, or ANI for the game cursor."));
                return;
            }

            string relative = GetRelativePath(filePath, ProjectInfo.CurrentProjectPath).Replace('\\', '/');
            SetGameCursorPath(relative);
        }

        private void BrowseForGameCursor()
        {
            FileBrowser.Show(UI, new FileBrowserOptions
            {
                MemoryKey = "SProjectManager.GameCursor",
                Title = Loc.T("Select Game Cursor"),
                Mode = FileBrowserMode.Open,
                InitialDirectory = Directory.Exists(ProjectInfo.CurrentProjectPath) ? ProjectInfo.CurrentProjectPath : null,
                Filter = "*.bmp;*.png;*.jpg;*.jpeg;*.ani",
                FilterDisplayName = Loc.T("Cursor Files"),
                SelectButtonText = Loc.T("Select")
            }, path =>
            {
                if (!string.IsNullOrWhiteSpace(path))
                    HandleGameCursorDrop(path);
            });
        }

        private void BrowseForIntroVideo()
        {
            FileBrowser.Show(UI, new FileBrowserOptions
            {
                MemoryKey = "SProjectManager.IntroVideo",
                Title = Loc.T("Select Company / Team Video"),
                Mode = FileBrowserMode.Open,
                InitialDirectory = Directory.Exists(ProjectInfo.CurrentProjectPath) ? ProjectInfo.CurrentProjectPath : null,
                Filter = "*.mp4;*.webm;*.mov;*.mkv;*.avi;*.m4v",
                FilterDisplayName = Loc.T("Video Files"),
                SelectButtonText = Loc.T("Select")
            }, path =>
            {
                if (!string.IsNullOrWhiteSpace(path))
                    HandleIntroVideoDrop(path);
            });
        }

        private void SetBrandingPath(bool isSplash, string? relativeOrNull)
        {
            if (isSplash)
                _home!.SplashPathInput.Text = relativeOrNull ?? "";
            else
                _home!.IconPathInput.Text = relativeOrNull ?? "";
            _home.RefreshBrandingPreviews();
            SaveProjectBranding();
        }

        private void HandleBrandingImageDrop(string filePath, bool isSplash)
        {
            string ext = Path.GetExtension(filePath);
            if (!ProjectBuildBranding.IsImageExtension(ext))
            {
                IMessageBox.Show(UI, Loc.T("Invalid Image"), Loc.T("Use a PNG or JPEG image file."));
                return;
            }

            string relative = GetRelativePath(filePath, ProjectInfo.CurrentProjectPath).Replace('\\', '/');
            SetBrandingPath(isSplash, relative);
        }

        private void BrowseForBrandingImage(bool isSplash)
        {
            FileBrowser.Show(UI, new FileBrowserOptions
            {
                MemoryKey = isSplash ? "SProjectManager.Splash" : "SProjectManager.Icon",
                Title = isSplash ? Loc.T("Select Splash Image") : Loc.T("Select Build Icon"),
                Mode = FileBrowserMode.Open,
                InitialDirectory = Directory.Exists(ProjectInfo.CurrentProjectPath) ? ProjectInfo.CurrentProjectPath : null,
                Filter = "*.png;*.jpg;*.jpeg;*.webp;*.bmp",
                FilterDisplayName = Loc.T("Image Files"),
                SelectButtonText = Loc.T("Select")
            }, path =>
            {
                if (!string.IsNullOrWhiteSpace(path))
                    HandleBrandingImageDrop(path, isSplash);
            });
        }

        /// <summary>
        /// Embeds the build icon into launcher / GamePlayer / Settings when requested.
        /// On successful embed, removes any loose <c>gameicon.ico</c> from the build folder.
        /// </summary>
        private static void ApplyBuildIconsToExes(
            string? icoPath,
            bool embedIntoExe,
            string buildRoot,
            string launcherExe,
            string gamePlayerExe,
            string settingsExe)
        {
            if (string.IsNullOrEmpty(icoPath) || !File.Exists(icoPath))
            {
                if (embedIntoExe)
                    ProjectBuildBranding.TryDeleteLooseBuildIconFiles(buildRoot);
                return;
            }

            if (!embedIntoExe)
            {
                Console.WriteLine($"[CreateBuild] Embed icon off — left loose {ProjectBuildBranding.BuildIconFileName} in build folder.");
                return;
            }

            bool launcherOk = TryEmbedIconIntoExe(icoPath, launcherExe);
            bool gamePlayerOk = File.Exists(gamePlayerExe) && TryEmbedIconIntoExe(icoPath, gamePlayerExe);
            bool settingsOk = File.Exists(settingsExe) && TryEmbedIconIntoExe(icoPath, settingsExe);

            if (!File.Exists(settingsExe))
                Console.WriteLine($"[CreateBuild] WARNING: Settings.exe missing — icon not applied ({settingsExe})");
            else if (!settingsOk)
                Console.WriteLine($"[CreateBuild] WARNING: failed to embed icon into Settings.exe ({settingsExe})");
            else
                Console.WriteLine($"[CreateBuild] Settings.exe icon matches launcher/GamePlayer.");

            // Always remove loose copies when embed was requested — icon lives in the PE resources.
            ProjectBuildBranding.TryDeleteLooseBuildIconFiles(buildRoot);

            // Temp ICO used for embed-only builds.
            try
            {
                string full = Path.GetFullPath(icoPath);
                string buildFull = Path.GetFullPath(buildRoot);
                if (!full.StartsWith(buildFull, StringComparison.OrdinalIgnoreCase) && File.Exists(icoPath))
                    File.Delete(icoPath);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CreateBuild] Temp icon cleanup: {ex.Message}");
            }

            if (!launcherOk && !gamePlayerOk && !settingsOk)
                Console.WriteLine("[CreateBuild] WARNING: could not embed icon into any EXE (see earlier log).");
        }

        private static bool TryEmbedIconIntoExe(string icoPath, string exePath)
        {
            if (!File.Exists(exePath))
                return false;

            try
            {
                FileAttributes attrs = File.GetAttributes(exePath);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(exePath, attrs & ~FileAttributes.ReadOnly);
            }
            catch
            {
                // Best-effort before PE resource update.
            }

            if (ProjectBuildBranding.TryApplyWindowsExeIcon(exePath, icoPath))
            {
                Console.WriteLine($"[CreateBuild] Embedded icon in EXE: {exePath}");
                return true;
            }

            string rcedit = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools", "rcedit.exe");
            if (!File.Exists(rcedit))
            {
                Console.WriteLine($"[CreateBuild] Icon embed failed for {exePath} (injector + no rcedit).");
                return false;
            }

            try
            {
                var psi = new ProcessStartInfo(rcedit, $"\"{exePath}\" --set-icon \"{icoPath}\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using Process? proc = Process.Start(psi);
                proc?.WaitForExit(8000);
                bool ok = proc != null && proc.ExitCode == 0;
                Console.WriteLine($"[CreateBuild] rcedit icon on {Path.GetFileName(exePath)} exit={proc?.ExitCode}");
                return ok;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CreateBuild] rcedit icon embed failed ({exePath}): {ex.Message}");
                return false;
            }
        }

        private void LoadOrCreateProjectInfo()
        {
            string projectDir = ProjectInfo.CurrentProjectPath;
            _projectInfoPath = Path.Combine(projectDir, "project.info");
            ProjectSettings.Load(projectDir);
            RefreshBrandingFromSettings();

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
                        _initialStateInput.Text = lines[0].Trim();
                    RefreshIncludedStates();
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
                RefreshIncludedStates();
            }
        }

        private void SaveProjectInfo()
        {
            if (string.IsNullOrEmpty(_projectInfoPath)) return;

            try
            {
                var lines = new List<string> { _initialStateInput?.Text?.Trim() ?? "" };
                File.WriteAllLines(_projectInfoPath, lines);
                SaveProjectBranding();
                Console.WriteLine($"Saved project.info ({lines[0]})");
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
                Title = Loc.T("Select an Initial State (.cs or .rl)"),
                Mode = FileBrowserMode.Open,
                InitialDirectory = Directory.Exists(ProjectInfo.CurrentProjectPath) ? ProjectInfo.CurrentProjectPath : null,
                Filter = "*.cs;*.rl",
                FilterDisplayName = Loc.T("State Files (*.cs, *.rl)"),
                SelectButtonText = Loc.T("Select")
            }, path =>
            {
                if (!string.IsNullOrWhiteSpace(path))
                    HandleStateFileDrop(path, true);
            });
        }

        private bool ValidateStateFile(string filePath)
        {
            try
            {
                string content = File.ReadAllText(filePath);
                if (filePath.EndsWith(".rl", StringComparison.OrdinalIgnoreCase))
                {
                    // Resonance states: `class Name < C[State]` or `< C[GameState]` (also plain `< State`).
                    return content.Contains("C[State]") || content.Contains("C[GameState]") ||
                           content.Contains("< State") || content.Contains("< GameState");
                }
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
            LayoutHome();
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
                UI.LayoutShellContent(_bgWindow, e.Width, e.Height);
                LayoutHome();
            }
        }

        public override void DestroyState()
        {
            ClosePreview();
            Virtual3D.Scripting.ScriptRuntimeErrors.OnEditorTestFailure = null;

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
    /// Project Manager home: startup state, branding, build actions, and auto-included states.
    /// </summary>
    public sealed class ProjectManagerHome : UIControl
    {
        private readonly IScrollContainer _pageScroll;
        private readonly UIControl _pageContent;

        private readonly TextLabel _actionsTitle;
        private readonly IButton _testProjectBtn;
        private readonly IButton _createContentBtn;
        private readonly IButton _createBuildBtn;
        private readonly IButton _rebuildBuildBtn;
        private readonly ICheckbox _debugBuildCheckbox;
        private readonly ICheckbox _compressBuildCheckbox;
        private readonly ICheckbox _encryptBuildCheckbox;
        private readonly ICheckbox _embedIconCheckbox;

        private readonly TextLabel _startupTitle;
        private readonly TextLabel _startupHint;
        private readonly IButton _browseStartupBtn;

        private readonly TextLabel _brandingTitle;
        private readonly TextLabel _brandingHint;
        private readonly TextLabel _productLabel;
        private readonly TextInput _productNameInput;
        private readonly TextLabel _splashLabel;
        private readonly IButton _browseSplashBtn;
        private readonly IButton _clearSplashBtn;
        private readonly TextLabel _iconLabel;
        private readonly IButton _browseIconBtn;
        private readonly IButton _clearIconBtn;
        private readonly IImage _iconPreview;
        private readonly IImage _splashPreview;
        private readonly IImage _cursorPreview;
        private readonly TextLabel _introVideoLabel;
        private readonly IButton _browseIntroBtn;
        private readonly IButton _clearIntroBtn;
        private readonly TextLabel _gameCursorLabel;
        private readonly IButton _browseGameCursorBtn;
        private readonly IButton _clearGameCursorBtn;
        private AniCursorImporter.Clip? _cursorAniClip;
        private string? _cursorPreviewKey;
        private int _cursorAniStep;
        private double _cursorAniElapsed;

        private readonly TextLabel _includedTitle;
        private readonly TextLabel _includedHint;
        private readonly IScrollContainer _statesScroll;
        private readonly UIControl _listHost;

        private string _startup = "";
        private IReadOnlyList<string> _states = Array.Empty<string>();
        private float _listWidth = -1f;
        private float _cardX, _cardY, _leftPanelW, _cardH;
        private float _heroX, _heroY, _heroW, _heroH;
        private float _pageContentHeight;
        private readonly TextLabel _splashHeroCaption;

        public DropTargetInput StartupInput { get; }
        public DropTargetInput SplashPathInput { get; }
        public DropTargetInput IconPathInput { get; }
        public DropTargetInput IntroVideoPathInput { get; }
        public DropTargetInput GameCursorPathInput { get; }

        public IButton TestProjectButton => _testProjectBtn;
        public IButton CreateContentButton => _createContentBtn;
        public IButton CreateBuildButton => _createBuildBtn;
        public IButton RebuildBuildButton => _rebuildBuildBtn;
        public ICheckbox DebugBuildCheckbox => _debugBuildCheckbox;
        public ICheckbox CompressBuildCheckbox => _compressBuildCheckbox;
        public ICheckbox EncryptBuildCheckbox => _encryptBuildCheckbox;
        public ICheckbox EmbedIconCheckbox => _embedIconCheckbox;

        public Action? OnBrowseStartup { get; set; }
        public Action? OnBrowseSplash { get; set; }
        public Action? OnBrowseIcon { get; set; }
        public Action? OnBrowseIntroVideo { get; set; }
        public Action? OnBrowseGameCursor { get; set; }
        public Action? OnClearSplash { get; set; }
        public Action? OnClearIcon { get; set; }
        public Action? OnClearIntroVideo { get; set; }
        public Action? OnClearGameCursor { get; set; }
        public Action? OnBrandingChanged { get; set; }
        public Action? OnPackOptionsChanged { get; set; }
        public Action? OnTestProject { get; set; }
        public Action? OnCreateContent { get; set; }
        public Action? OnCreateBuild { get; set; }
        public Action? OnRebuildBuild { get; set; }

        public ProjectManagerHome()
        {
            AcceptsChildren = true;
            CanBeEdited = false;

            UITheme? theme = GameUI.CurrentTheme;
            Vector4 titleColor = theme?.PropListHeaderTextColor ?? Vector4.One;
            Vector4 hint = theme?.HintTextColor ?? new Vector4(0.65f, 0.68f, 0.72f, 1f);
            Vector4 border = theme?.WindowBorderColor ?? new Vector4(0.45f, 0.48f, 0.55f, 0.55f);

            _pageContent = new UIControl { Name = "ProjectManagerPage", AcceptsChildren = true, CanBeEdited = false };
            _pageScroll = new IScrollContainer
            {
                Name = "ProjectManagerScroll",
                AllowScrolling = true,
                ScrollSpeed = 40f,
                CanBeEdited = false
            };
            _pageScroll.Content = _pageContent;
            AddChild(_pageScroll);

            _actionsTitle = SectionTitle(Loc.T("Build & test"), titleColor);
            _testProjectBtn = ActionButton(Loc.T("Test Project"), Loc.T("Compile and run the startup state in a preview window"));
            _testProjectBtn.OnClick = () => OnTestProject?.Invoke();
            _createContentBtn = ActionButton(Loc.T("Create Content"), Loc.T("Pack project files into data.content"));
            _createContentBtn.OnClick = () => OnCreateContent?.Invoke();
            _createBuildBtn = ActionButton(Loc.T("Create Build"), Loc.T("Export a standalone game folder"));
            _createBuildBtn.OnClick = () => OnCreateBuild?.Invoke();
            _rebuildBuildBtn = ActionButton(
                Loc.T("Rebuild"),
                Loc.T("Update the last Create Build: incremental data.content, then refresh GamePlayer / launcher / Settings / branding."));
            _rebuildBuildBtn.OnClick = () => OnRebuildBuild?.Invoke();
            _debugBuildCheckbox = new ICheckbox
            {
                Text = Loc.T("Debug build"),
                TextScale = 0.82f,
                IsChecked = false,
                Tooltip = Loc.T("Export Debug GamePlayer (symbols, easier diagnosis). Release is closer to shipping.")
            };
            _compressBuildCheckbox = new ICheckbox
            {
                Text = Loc.T("Compress build"),
                TextScale = 0.82f,
                IsChecked = true,
                Tooltip = Loc.T("Zlib-compress packed assets for Create Content and Create Build (skips already-compressed media).")
            };
            _compressBuildCheckbox.OnValueChanged = _ => OnPackOptionsChanged?.Invoke();
            _encryptBuildCheckbox = new ICheckbox
            {
                Text = Loc.T("Encrypt build"),
                TextScale = 0.82f,
                IsChecked = true,
                Tooltip = Loc.T("Encrypt packed assets for Create Content and Create Build. Writes project.contentkey beside data.content.")
            };
            _encryptBuildCheckbox.OnValueChanged = _ => OnPackOptionsChanged?.Invoke();
            _embedIconCheckbox = new ICheckbox
            {
                Text = Loc.T("Embed icon in EXE"),
                TextScale = 0.82f,
                IsChecked = true,
                Tooltip = Loc.T("Embed Build Icon into launcher, GamePlayer, and Settings.exe. No loose gameicon.ico is left in the build.")
            };
            _embedIconCheckbox.OnValueChanged = _ => OnPackOptionsChanged?.Invoke();

            _startupTitle = SectionTitle(Loc.T("Startup state"), titleColor);
            _startupHint = HintLabel(
                Loc.T("The entry State when the game runs. Every other State script in the project is compiled automatically."),
                hint);
            StartupInput = new DropTargetInput
            {
                Placeholder = Loc.T("Drop a State script (.cs)"),
                TextScale = 0.85f,
                CanFocus = true
            };
            StartupInput.AcceptExtension = ext => ext == ".cs";
            _browseStartupBtn = ActionButton(Loc.T("Browse"), Loc.T("Pick a .cs file that inherits State"));
            _browseStartupBtn.OnClick = () => OnBrowseStartup?.Invoke();

            _brandingTitle = SectionTitle(Loc.T("Branding"), titleColor);
            _brandingHint = HintLabel(
                Loc.T("Splash, company video, build icon (PNG → EXE when Embed icon is on), and game cursor. Defaults: game/UI/splash.png, company.mp4, icon.png."),
                hint);
            _productLabel = FieldLabel(Loc.T("Product name"), hint);
            _productNameInput = new TextInput
            {
                Placeholder = Loc.T("Window title (defaults to project folder name)"),
                TextScale = 0.85f,
                CanFocus = true
            };
            _productNameInput.OnTextChanged = _ => OnBrandingChanged?.Invoke();

            _splashLabel = FieldLabel(Loc.T("Splash image"), hint);
            SplashPathInput = new DropTargetInput
            {
                Placeholder = Loc.T("Optional — PNG/JPEG"),
                TextScale = 0.82f,
                CanFocus = true
            };
            SplashPathInput.AcceptExtension = ProjectBuildBranding.IsImageExtension;
            SplashPathInput.OnTextChanged = _ =>
            {
                RefreshImagePreviews();
                OnBrandingChanged?.Invoke();
            };
            _browseSplashBtn = ActionButton(Loc.T("Browse"), null);
            _browseSplashBtn.OnClick = () => OnBrowseSplash?.Invoke();
            _clearSplashBtn = ActionButton(Loc.T("Clear"), Loc.T("Use default or no splash"));
            _clearSplashBtn.OnClick = () => OnClearSplash?.Invoke();
            _splashPreview = new IImage
            {
                KeepAspectRatio = true,
                ShowBorder = true,
                BorderColor = border,
                BorderThickness = 1.25f,
                CanBeEdited = false
            };

            _splashHeroCaption = MakeLabel(Loc.T("Splash preview"), 0.88f, hint);
            _splashHeroCaption.CanBeEdited = false;

            _iconLabel = FieldLabel(Loc.T("Build icon (EXE)"), hint);
            IconPathInput = new DropTargetInput
            {
                Placeholder = Loc.T("Optional — PNG/JPEG"),
                TextScale = 0.82f,
                CanFocus = true
            };
            IconPathInput.AcceptExtension = ProjectBuildBranding.IsImageExtension;
            IconPathInput.OnTextChanged = _ =>
            {
                RefreshImagePreviews();
                OnBrandingChanged?.Invoke();
            };
            _browseIconBtn = ActionButton(Loc.T("Browse"), null);
            _browseIconBtn.OnClick = () => OnBrowseIcon?.Invoke();
            _clearIconBtn = ActionButton(Loc.T("Clear"), Loc.T("Use default or engine icon"));
            _clearIconBtn.OnClick = () => OnClearIcon?.Invoke();
            _iconPreview = new IImage
            {
                KeepAspectRatio = true,
                ShowBorder = true,
                BorderColor = border,
                BorderThickness = 1f,
                CanBeEdited = false
            };

            _introVideoLabel = FieldLabel(Loc.T("Company / team video"), hint);
            IntroVideoPathInput = new DropTargetInput
            {
                Placeholder = Loc.T("Optional — plays before startup State"),
                TextScale = 0.82f,
                CanFocus = true
            };
            IntroVideoPathInput.AcceptExtension = ProjectIntroVideoPlayer.IsVideoExtension;
            IntroVideoPathInput.OnTextChanged = _ => OnBrandingChanged?.Invoke();
            _browseIntroBtn = ActionButton(Loc.T("Browse"), null);
            _browseIntroBtn.OnClick = () => OnBrowseIntroVideo?.Invoke();
            _clearIntroBtn = ActionButton(Loc.T("Clear"), Loc.T("No intro video"));
            _clearIntroBtn.OnClick = () => OnClearIntroVideo?.Invoke();

            _gameCursorLabel = FieldLabel(Loc.T("Game cursor"), hint);
            GameCursorPathInput = new DropTargetInput
            {
                Placeholder = Loc.T("Optional — BMP/PNG/JPG or animated ANI"),
                TextScale = 0.82f,
                CanFocus = true
            };
            GameCursorPathInput.AcceptExtension = ProjectBuildBranding.IsGameCursorExtension;
            GameCursorPathInput.OnTextChanged = _ =>
            {
                RefreshBrandingPreviews();
                OnBrandingChanged?.Invoke();
            };
            _browseGameCursorBtn = ActionButton(Loc.T("Browse"), null);
            _browseGameCursorBtn.OnClick = () => OnBrowseGameCursor?.Invoke();
            _clearGameCursorBtn = ActionButton(Loc.T("Clear"), Loc.T("Use standard OS cursor"));
            _clearGameCursorBtn.OnClick = () => OnClearGameCursor?.Invoke();
            _cursorPreview = new IImage
            {
                KeepAspectRatio = true,
                ShowBorder = true,
                BorderColor = border,
                BorderThickness = 1f,
                CanBeEdited = false
            };

            _includedTitle = SectionTitle(Loc.T("Included automatically"), titleColor);
            _includedHint = HintLabel(
                Loc.T("All State scripts below ship with Test Project and Create Build — no manual list needed."),
                hint);
            _listHost = new UIControl { Name = "IncludedStates", AcceptsChildren = true, CanBeEdited = false };
            _statesScroll = new IScrollContainer
            {
                Name = "IncludedStatesScroll",
                AllowScrolling = true,
                ScrollSpeed = 32f,
                CanBeEdited = false
            };
            _statesScroll.Content = _listHost;

            UIControl[] blocks =
            {
                _actionsTitle, _testProjectBtn, _createContentBtn, _createBuildBtn, _rebuildBuildBtn,
                _debugBuildCheckbox, _compressBuildCheckbox, _encryptBuildCheckbox, _embedIconCheckbox,
                _startupTitle, _startupHint, StartupInput, _browseStartupBtn,
                _brandingTitle, _brandingHint, _productLabel, _productNameInput,
                _splashLabel, SplashPathInput, _browseSplashBtn, _clearSplashBtn,
                _iconLabel, IconPathInput, _browseIconBtn, _clearIconBtn, _iconPreview,
                _introVideoLabel, IntroVideoPathInput, _browseIntroBtn, _clearIntroBtn,
                _gameCursorLabel, GameCursorPathInput, _browseGameCursorBtn, _clearGameCursorBtn, _cursorPreview,
                _includedTitle, _includedHint, _statesScroll
            };
            foreach (UIControl c in blocks)
                _pageContent.AddChild(c);

            AddChild(_splashHeroCaption);
            AddChild(_splashPreview);
        }

        public void SetBranding(
            string splashPath,
            string iconPath,
            string productName,
            string introVideoPath,
            string gameCursorPath = "")
        {
            SplashPathInput.Text = splashPath ?? "";
            IconPathInput.Text = iconPath ?? "";
            _productNameInput.Text = productName ?? "";
            IntroVideoPathInput.Text = introVideoPath ?? "";
            GameCursorPathInput.Text = gameCursorPath ?? "";
            RefreshBrandingPreviews();
        }

        public void SetPackOptions(bool compress, bool encrypt, bool embedIcon = true)
        {
            _compressBuildCheckbox.IsChecked = compress;
            _encryptBuildCheckbox.IsChecked = encrypt;
            _embedIconCheckbox.IsChecked = embedIcon;
        }

        public void GetPackOptions(out bool compress, out bool encrypt, out bool embedIcon)
        {
            compress = _compressBuildCheckbox.IsChecked;
            encrypt = _encryptBuildCheckbox.IsChecked;
            embedIcon = _embedIconCheckbox.IsChecked;
        }

        public void RefreshBrandingPreviews() => RefreshImagePreviews();

        public void GetBranding(
            out string splashPath,
            out string iconPath,
            out string productName,
            out string introVideoPath,
            out string gameCursorPath)
        {
            splashPath = SplashPathInput.Text.Trim();
            iconPath = IconPathInput.Text.Trim();
            productName = _productNameInput.Text.Trim();
            introVideoPath = IntroVideoPathInput.Text.Trim();
            gameCursorPath = GameCursorPathInput.Text.Trim();
        }

        public void SetIncludedStates(string startup, IReadOnlyList<string> states)
        {
            _startup = (startup ?? "").Replace('\\', '/').Trim();
            _states = states ?? Array.Empty<string>();
            _listWidth = -1f;
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            Layout();
            AdvanceCursorPreviewAnimation(GameManager.DeltaTime);
            if (Math.Abs(_statesScroll.ContentViewportWidth - _listWidth) > 1f)
            {
                _listWidth = _statesScroll.ContentViewportWidth;
                RebuildList();
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            UITheme? theme = GameUI.CurrentTheme;
            float radius = Math.Max(6f, theme?.CornerRadius ?? 6f);
            Vector4 top = theme?.WindowBgColorTop ?? new Vector4(0.16f, 0.16f, 0.18f, 0.96f);
            Vector4 bottom = theme?.WindowBgColorBottom ?? new Vector4(0.11f, 0.11f, 0.13f, 0.96f);
            Vector4 border = theme?.WindowBorderColor ?? new Vector4(0.45f, 0.48f, 0.55f, 1f);

            if (_leftPanelW > 8f && _cardH > 8f)
            {
                var leftOrigin = new Vector2(_cardX, _cardY);
                var leftSize = new Vector2(_leftPanelW, _cardH);
                renderer.DrawRoundedRectGradientVertical(leftOrigin, leftSize, top, bottom, radius);
                renderer.DrawRoundedRectOutline(leftOrigin, leftSize, border, radius, 1.25f);
            }

            if (_heroW > 8f && _heroH > 8f)
            {
                var heroOrigin = new Vector2(_heroX, _heroY);
                var heroSize = new Vector2(_heroW, _heroH);
                Vector4 heroBg = theme?.WindowBgColorBottom ?? new Vector4(0.08f, 0.09f, 0.11f, 0.98f);
                renderer.DrawRoundedRectGradientVertical(heroOrigin, heroSize, top * 0.92f, heroBg, radius);
                renderer.DrawRoundedRectOutline(heroOrigin, heroSize, border, radius, 1.25f);
            }

            base.OnRender(renderer, font);
        }

        private void Layout()
        {
            const float margin = 24f;
            const float columnGap = 20f;
            // Form gets the width it needs; splash sits just right of the form (+25% vs prior hero size).
            const float preferredLeftW = 760f;
            const float minLeftW = 420f;
            const float maxHeroW = 525f;
            const float minHeroW = 250f;

            _cardH = Math.Max(200f, Size.Y - margin * 2f);
            _cardX = margin;
            _cardY = margin;

            float avail = Math.Max(0f, Size.X - margin * 2f - columnGap);
            float heroBudget = Math.Clamp(avail * 0.44f, minHeroW, maxHeroW);
            _leftPanelW = Math.Clamp(avail - heroBudget, minLeftW, preferredLeftW);
            if (avail < minLeftW + minHeroW)
            {
                _leftPanelW = Math.Clamp(avail * 0.68f, 280f, avail);
                heroBudget = Math.Max(0f, avail - _leftPanelW);
            }

            float rightStripX = _cardX + _leftPanelW + columnGap;
            float rightStripW = Math.Max(0f, Size.X - margin - rightStripX);
            _heroW = Math.Min(heroBudget, rightStripW);
            // Keep splash flush to the form (left of the right strip), not far right.
            _heroX = rightStripX;
            // Half-height-ish panel (~16:9) centered in the right strip, not full card height.
            const float captionH = 22f;
            const float heroPad = 14f;
            float heroChrome = 10f + captionH + 6f + heroPad;
            float previewH = Math.Clamp(_heroW * 9f / 16f, 120f, Math.Max(120f, _cardH - heroChrome - 24f));
            _heroH = Math.Min(_cardH, previewH + heroChrome);
            _heroY = _cardY + Math.Max(0f, (_cardH - _heroH) * 0.5f);

            Place(_pageScroll, _cardX, _cardY, _leftPanelW, _cardH);

            if (_heroW > 40f)
            {
                Place(_splashHeroCaption, _heroX + heroPad, _heroY + 10f, _heroW - heroPad * 2f, captionH);
                Place(
                    _splashPreview,
                    _heroX + heroPad,
                    _heroY + 10f + captionH + 6f,
                    _heroW - heroPad * 2f,
                    Math.Max(80f, _heroH - heroChrome));
                _splashHeroCaption.IsVisible = true;
                _splashPreview.IsVisible = true;
            }
            else
            {
                _splashHeroCaption.IsVisible = false;
                _splashPreview.IsVisible = false;
            }

            const float pad = 22f;
            float innerW = Math.Max(120f, _leftPanelW - pad * 2f);
            float y = pad;
            const float rowH = 32f;
            const float btnW = 118f;
            const float previewCol = 90f;
            const float gap = 10f;

            // Shared path / Browse / Clear columns — preview sits in a fixed right slot (icon + cursor).
            float clearX = pad + innerW - previewCol - gap - btnW;
            float browseX = clearX - gap - btnW;
            float pathW = Math.Max(40f, browseX - pad - gap);

            y = Row(_actionsTitle, pad, y, innerW, 26f);
            float actionBtnW = Math.Min(148f, (innerW - gap * 3f) / 4f);
            Place(_testProjectBtn, pad, y, actionBtnW, rowH);
            Place(_createContentBtn, pad + actionBtnW + gap, y, actionBtnW, rowH);
            Place(_createBuildBtn, pad + (actionBtnW + gap) * 2f, y, actionBtnW, rowH);
            Place(_rebuildBuildBtn, pad + (actionBtnW + gap) * 3f, y, actionBtnW, rowH);
            y += rowH + 8f;
            float optW = Math.Min(180f, (innerW - gap * 3f) / 4f);
            Place(_debugBuildCheckbox, pad, y, optW, rowH);
            Place(_compressBuildCheckbox, pad + optW + gap, y, optW, rowH);
            Place(_encryptBuildCheckbox, pad + (optW + gap) * 2f, y, optW, rowH);
            Place(_embedIconCheckbox, pad + (optW + gap) * 3f, y, Math.Max(optW, innerW - ((optW + gap) * 3f)), rowH);
            y += rowH + 20f;

            y = Row(_startupTitle, pad, y, innerW, 26f);
            y = Row(_startupHint, pad, y, innerW, 44f);
            Place(StartupInput, pad, y, pathW, rowH);
            Place(_browseStartupBtn, browseX, y, btnW, rowH);
            y += rowH + 22f;

            y = Row(_brandingTitle, pad, y, innerW, 26f);
            y = Row(_brandingHint, pad, y, innerW, 48f);
            y = Row(_productLabel, pad, y, innerW, 22f);
            Place(_productNameInput, pad, y, innerW, rowH);
            y += rowH + 14f;

            y = Row(_splashLabel, pad, y, innerW, 22f);
            Place(SplashPathInput, pad, y, pathW, rowH);
            Place(_browseSplashBtn, browseX, y, btnW, rowH);
            Place(_clearSplashBtn, clearX, y, btnW, rowH);
            y += rowH + 14f;

            y = Row(_iconLabel, pad, y, innerW, 22f);
            Place(IconPathInput, pad, y, pathW, rowH);
            Place(_browseIconBtn, browseX, y, btnW, rowH);
            Place(_clearIconBtn, clearX, y, btnW, rowH);
            Place(_iconPreview, pad + innerW - previewCol, y, previewCol, previewCol);
            y += previewCol + 14f;

            y = Row(_introVideoLabel, pad, y, innerW, 22f);
            Place(IntroVideoPathInput, pad, y, pathW, rowH);
            Place(_browseIntroBtn, browseX, y, btnW, rowH);
            Place(_clearIntroBtn, clearX, y, btnW, rowH);
            y += rowH + 14f;

            y = Row(_gameCursorLabel, pad, y, innerW, 22f);
            Place(GameCursorPathInput, pad, y, pathW, rowH);
            Place(_browseGameCursorBtn, browseX, y, btnW, rowH);
            Place(_clearGameCursorBtn, clearX, y, btnW, rowH);
            Place(_cursorPreview, pad + innerW - previewCol, y, previewCol, previewCol);
            y += previewCol + 22f;

            y = Row(_includedTitle, pad, y, innerW, 26f);
            y = Row(_includedHint, pad, y, innerW, 36f);
            float listH = Math.Clamp(_states.Count * 28f + 16f, 80f, 220f);
            Place(_statesScroll, pad, y, innerW, listH);
            _statesScroll.UpdateLayout();

            _pageContentHeight = y + listH + pad;
            _pageContent.Size = new Vector2(innerW + pad * 2f, _pageContentHeight);
            _pageScroll.UpdateLayout();
        }

        private void RefreshImagePreviews()
        {
            string root = ProjectInfo.CurrentProjectPath;
            _splashPreview.TexturePath = ResolvePreviewPath(SplashPathInput.Text, root, ProjectBuildBranding.DefaultSplashRelative);
            _iconPreview.TexturePath = ResolvePreviewPath(IconPathInput.Text, root, ProjectBuildBranding.DefaultIconRelative);
            RefreshCursorPreview();
        }

        private void RefreshCursorPreview()
        {
            string abs = ResolveCursorPreviewAbsolutePath(GameCursorPathInput.Text);
            string key = abs ?? "";
            if (string.Equals(_cursorPreviewKey, key, StringComparison.OrdinalIgnoreCase))
                return;

            DisposeCursorAniPreview();
            _cursorPreviewKey = key;

            if (string.IsNullOrEmpty(abs))
            {
                _cursorPreview.TexturePath = "";
                _cursorPreview.Image = null;
                return;
            }

            string ext = Path.GetExtension(abs);
            if (AniCursorImporter.IsAniExtension(ext))
            {
                _cursorPreview.TexturePath = "";
                _cursorAniClip = AniCursorImporter.TryLoad(abs);
                _cursorAniStep = 0;
                _cursorAniElapsed = 0;
                _cursorPreview.Image = _cursorAniClip?.Frames.Length > 0
                    ? _cursorAniClip.Frames[0]
                    : null;
                return;
            }

            _cursorPreview.TexturePath = abs;
        }

        private void AdvanceCursorPreviewAnimation(float dt)
        {
            if (_cursorAniClip == null || _cursorAniClip.StepCount <= 0 || dt <= 0f)
                return;

            _cursorAniElapsed += dt;
            int guard = 0;
            while (guard++ < 64 && _cursorAniElapsed >= _cursorAniClip.StepDurations[_cursorAniStep])
            {
                _cursorAniElapsed -= _cursorAniClip.StepDurations[_cursorAniStep];
                _cursorAniStep = (_cursorAniStep + 1) % _cursorAniClip.StepCount;
            }

            int frame = Math.Clamp(_cursorAniClip.Sequence[_cursorAniStep], 0, _cursorAniClip.Frames.Length - 1);
            _cursorPreview.Image = _cursorAniClip.Frames[frame];
        }

        private void DisposeCursorAniPreview()
        {
            if (_cursorAniClip == null)
                return;
            _cursorPreview.Image = null;
            _cursorAniClip.Dispose();
            _cursorAniClip = null;
            _cursorAniStep = 0;
            _cursorAniElapsed = 0;
        }

        private static string ResolveCursorPreviewAbsolutePath(string configured)
        {
            if (string.IsNullOrWhiteSpace(configured))
                return "";

            string rel = configured.Trim().Replace('\\', '/');
            if (Path.IsPathRooted(rel) && File.Exists(rel))
                return rel;

            string root = ProjectInfo.CurrentProjectPath;
            if (string.IsNullOrWhiteSpace(root))
                return "";

            string abs = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(abs) ? abs : "";
        }

        private static string ResolvePreviewPath(string configured, string projectRoot, string defaultRel)
        {
            if (!string.IsNullOrWhiteSpace(configured))
            {
                string rel = configured.Trim().Replace('\\', '/');
                if (Path.IsPathRooted(rel) && File.Exists(rel))
                    return rel;
                string abs = Path.Combine(projectRoot, rel.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(abs))
                    return abs;
            }

            string fallback = Path.Combine(projectRoot, defaultRel.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(fallback) ? fallback : "";
        }

        private void RebuildList()
        {
            _listHost.ClearChildren();
            UITheme? theme = GameUI.CurrentTheme;
            Vector4 normal = theme?.TextColor ?? Vector4.One;
            Vector4 accent = theme?.HubAccentColor ?? normal;
            Vector4 hint = theme?.HintTextColor ?? normal;
            float rowW = Math.Max(40f, _listWidth - 12f);
            const float rowH = 28f;

            if (_states.Count == 0)
            {
                var empty = MakeLabel(Loc.T("No State scripts found in this project."), 0.82f, hint);
                empty.Position = new Vector2(8f, 8f);
                empty.Size = new Vector2(rowW, rowH);
                _listHost.AddChild(empty);
                _listHost.Size = new Vector2(Math.Max(1f, _listWidth), 44f);
                _statesScroll.UpdateLayout();
                return;
            }

            for (int i = 0; i < _states.Count; i++)
            {
                string path = _states[i];
                bool startup = string.Equals(path, _startup, StringComparison.OrdinalIgnoreCase);
                var row = MakeLabel(
                    startup ? Loc.Tf("{0}    Startup", path) : path,
                    0.82f,
                    startup ? accent : normal);
                row.Position = new Vector2(8f, i * rowH);
                row.Size = new Vector2(rowW, rowH);
                _listHost.AddChild(row);
            }

            _listHost.Size = new Vector2(Math.Max(1f, _listWidth), _states.Count * rowH + 8f);
            _statesScroll.UpdateLayout();
        }

        private static float Row(UIControl c, float x, float y, float w, float h)
        {
            Place(c, x, y, w, h);
            return y + h + 4f;
        }

        private static IButton ActionButton(string text, string? tooltip) =>
            new IButton
            {
                Text = text,
                TextScale = 0.88f,
                Tooltip = tooltip ?? ""
            };

        private static TextLabel SectionTitle(string text, Vector4 color) =>
            MakeLabel(text, 1.05f, color);

        private static TextLabel FieldLabel(string text, Vector4 color) =>
            MakeLabel(text, 0.82f, color);

        private static TextLabel HintLabel(string text, Vector4 color)
        {
            var l = MakeLabel(text, 0.78f, color);
            l.WordWrap = true;
            return l;
        }

        private static TextLabel MakeLabel(string text, float scale, Vector4 color) =>
            new TextLabel
            {
                Text = text,
                TextScale = scale,
                TextColor = color,
                CanBeEdited = false
            };

        private static void Place(UIControl control, float x, float y, float w, float h)
        {
            control.Position = new Vector2(x, y);
            control.Size = new Vector2(w, h);
        }
    }
}
