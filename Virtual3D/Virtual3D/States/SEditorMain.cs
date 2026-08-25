using VirtualEditor.Utils;
using VirtualEditor.UI;
using VirtualEditor.Docs;
using VirtualEditor.Localization;
using Virtual3D.States;
using Virtual3D.UI;
using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.Vulkan;
using Font = Virtual3D.Draw.Font;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;
using System.IO;
using System;

namespace VirtualEditor.States
{
    public class SEditorMain : State
    {
        private Draw2D? _renderer;
        private IWindow? _editorWindow;
        private EditorHubView? _hubView;
        private VulkanRTManager? _docsCaptureRt;

        public override void InitState()
        {
            base.InitState();
            Editor.BeginSplash();

            EditorGlobals.RefreshGameProject();

            Virtual3D.Core.GameManager.Initialize(Window.ClientSize.X, Window.ClientSize.Y);

            RegisterCommandPalette();

            _renderer = new Draw2D(Window.ClientSize.X, Window.ClientSize.Y);

            string menuFontPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "game/UI/menufont.ttf");
            if (File.Exists(menuFontPath))
                GameUI.CurrentFont = new Font(menuFontPath, 20);

            string gameFontPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "game/UI/gamefont.ttf");
            if (File.Exists(gameFontPath))
                GameUI.NarrationFont = new Font(gameFontPath, 24);

            LoadSavedTheme();
            EnsureEditorTheme();

            _editorWindow = new IWindow
            {
                Title = ProductInfo.Title,
                Size = new Vector2(Window.ClientSize.X, Window.ClientSize.Y),
                Position = Vector2.Zero,
                ShowTitleBar = false,
                ShowCloseButton = false,
                ShowMaximizeButton = false,
                ShowMinimizeButton = false,
                IsDraggable = false,
                DragsOSWindow = false,
                CanBeOSWindow = false,
                IsResizable = false,
                TextScale = 1.0f,
                GlassTitleBar = false,
                GlassContent = false,
                BackgroundColor = Vector4.Zero,
                DisableScrollbar = true
            };

            _hubView = new EditorHubView(Window, SelectProjectPath, CreateNewProject)
            {
                Size = _editorWindow.Size,
                Position = Vector2.Zero
            };
            _hubView.AttachThemeSelector(CreateThemeSelector());
            _hubView.AttachBackendSelector(CreateBackendSelector());
            _hubView.AttachLanguageSelector(CreateLanguageSelector());
            _hubView.SetProjectPath(ProjectInfo.CurrentProjectPath);
            _editorWindow.AddChild(_hubView);

            UI.AddControl(_editorWindow);
            Editor.EndSplash();

            Notifications.Send(
                Loc.T("Project Loaded:"),
                ProjectInfo.CurrentProjectPath,
                image: ProjectIcons.V3DProject);

            EnsureDocsCaptureRt();
            RegisterDocsCaptureTargets();
        }

        /// <summary>
        /// DocsUiCapture requires <see cref="VulkanRTManager.Current"/> for GPU readback.
        /// Hub has no SceneView, so S3D/Material paths never create one — make a minimal RT for capture only.
        /// </summary>
        private void EnsureDocsCaptureRt()
        {
            if (!DocsCaptureSession.IsActive)
                return;
            if (!string.Equals(DocsCaptureSession.Options?.ToolId, "editor-hub", StringComparison.OrdinalIgnoreCase))
                return;
            if (VulkanRTManager.Current != null)
                return;

            var ctx = VulkanEngine.Context;
            if (ctx == null)
            {
                Console.WriteLine("[SEditorMain] Docs capture: VulkanEngine.Context is null — captures will fail.");
                return;
            }

            int w = Math.Max(8, Window.FramebufferSize.X);
            int h = Math.Max(8, Window.FramebufferSize.Y);
            try
            {
                _docsCaptureRt = new VulkanRTManager(ctx, w, h);
                VulkanRTManager.Current = _docsCaptureRt;
                Console.WriteLine($"[SEditorMain] Docs capture RT initialized ({w}x{h}).");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SEditorMain] Docs capture RT init failed: {ex.Message}");
            }
        }

        private void RegisterDocsCaptureTargets()
        {
            if (!DocsCaptureSession.IsActive)
                return;
            if (!string.Equals(DocsCaptureSession.Options?.ToolId, "editor-hub", StringComparison.OrdinalIgnoreCase))
                return;

            DocsCaptureSession.RegisterHubTargets(new EditorHubCaptureTargets
            {
                UI = UI,
                MainWindow = _editorWindow,
                HubView = _hubView
            });
        }

        private void RegisterCommandPalette()
        {
            ICommandPalette.GlobalCommands.Clear();
            ICommandPalette.GlobalCommands.Add(new CommandItem { Name = Loc.T("Workspace: Go to Map Editor"), Action = () => Window.PushState(new SMapEditor()) });
            ICommandPalette.GlobalCommands.Add(new CommandItem { Name = Loc.T("Workspace: Go to GUI Designer"), Action = () => Window.PushState(new SGUIDesigner()) });
            ICommandPalette.GlobalCommands.Add(new CommandItem { Name = Loc.T("Workspace: Go to Project Manager"), Action = () => Window.PushState(new SProjectManager()) });
            ICommandPalette.GlobalCommands.Add(new CommandItem { Name = Loc.T("Workspace: Go to FX Designer"), Action = () => Window.PushState(new SFXDesigner()) });
            ICommandPalette.GlobalCommands.Add(new CommandItem { Name = Loc.T("Workspace: Go to S3D Particle FX"), Action = () => Window.PushState(new S3DParticleFX()) });
            ICommandPalette.GlobalCommands.Add(new CommandItem { Name = Loc.T("Workspace: Go to Material Editor"), Action = () => Window.PushState(new SMaterialEditor()) });
            ICommandPalette.GlobalCommands.Add(new CommandItem { Name = Loc.T("Workspace: Go to PostProcess Designer"), Action = () => Window.PushState(new SPostProcessDesigner()) });
            ICommandPalette.GlobalCommands.Add(new CommandItem { Name = Loc.T("Workspace: Go to Logic Graph Editor"), Action = () => Window.PushState(new SLogicGraphEditor()) });
            ICommandPalette.GlobalCommands.Add(new CommandItem { Name = Loc.T("Workspace: Go to 3D Scene Editor"), Action = () => Window.PushState(new S3DEditor()) });
            ICommandPalette.GlobalCommands.Add(new CommandItem { Name = Loc.T("Workspace: Go to Code Editor"), Action = () => Window.PushState(new SCodeEditor()) });
        }

        private static void LoadSavedTheme()
        {
            string themeInfoPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "currenttheme.info");
            if (!File.Exists(themeInfoPath))
                return;

            try
            {
                string savedThemeStr = File.ReadAllText(themeInfoPath).Trim();
                if (Enum.TryParse<ThemeKind>(savedThemeStr, out ThemeKind savedKind))
                    ApplyThemeKind(savedKind);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SEditorMain] Failed to read currenttheme.info: {ex.Message}");
            }
        }

        private static void EnsureEditorTheme()
        {
            if (GameUI.CurrentTheme != null && GameUI.CurrentTheme.GetType() != typeof(UITheme))
                return;

            string themePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "game/UI/Theme/BlueOcean");
            if (!Directory.Exists(themePath))
                return;

            GameUI.CurrentTheme = new UITheme
            {
                ButtonMid = new Tex2D(Path.Combine(themePath, "ButtonMid.png")),
                ButtonTextColor = Vector4.One,
                TextColor = Vector4.One
            };
        }

        private EnumSelector CreateThemeSelector()
        {
            string themeInfoPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "currenttheme.info");

            var themeSelector = new EnumSelector(typeof(ThemeKind))
            {
                TextScale = 0.7f
            };

            if (GameUI.CurrentTheme is ThemeDark) themeSelector.SelectedValue = ThemeKind.Dark;
            else if (GameUI.CurrentTheme is ThemeArcade) themeSelector.SelectedValue = ThemeKind.Arcade;
            else if (GameUI.CurrentTheme is ThemeSky) themeSelector.SelectedValue = ThemeKind.Sky;
            else if (GameUI.CurrentTheme is ThemeLight) themeSelector.SelectedValue = ThemeKind.Light;
            else if (GameUI.CurrentTheme is ThemeBeauty) themeSelector.SelectedValue = ThemeKind.Beauty;
            else if (GameUI.CurrentTheme is ThemeStation) themeSelector.SelectedValue = ThemeKind.Station;
            else if (GameUI.CurrentTheme is ThemeOne) themeSelector.SelectedValue = ThemeKind.One;
            else if (GameUI.CurrentTheme is ThemeDarkPro) themeSelector.SelectedValue = ThemeKind.DarkPro;
            else if (GameUI.CurrentTheme is ThemeMetal) themeSelector.SelectedValue = ThemeKind.Metal;
            else if (GameUI.CurrentTheme is ThemeSolid) themeSelector.SelectedValue = ThemeKind.Solid;

            themeSelector.OnValueChanged = val =>
            {
                if (val is not ThemeKind kind)
                    return;

                ApplyThemeKind(kind);

                try
                {
                    File.WriteAllText(themeInfoPath, kind.ToString());
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[SEditorMain] Failed to save currenttheme.info: {ex.Message}");
                }
            };

            return themeSelector;
        }

        private EnumSelector CreateBackendSelector()
        {
            var backendSelector = new EnumSelector(typeof(Virtual3D.Graphics.GraphicsBackend))
            {
                TextScale = 0.7f,
                ShowTypePrefix = false,
                SelectedValue = Virtual3D.Graphics.Graphics.IsInitialized
                    ? Virtual3D.Graphics.Graphics.Backend
                    : Virtual3D.Graphics.GraphicsBackendPreferences.Load()
            };

            backendSelector.OnValueChanged = val =>
            {
                if (val is not Virtual3D.Graphics.GraphicsBackend chosen)
                    return;

                var active = Virtual3D.Graphics.Graphics.IsInitialized
                    ? Virtual3D.Graphics.Graphics.Backend
                    : Virtual3D.Graphics.GraphicsBackendPreferences.Load();
                if (chosen == active)
                    return;

                Virtual3D.Graphics.GraphicsBackendPreferences.Save(chosen);
                Console.WriteLine($"[SEditorMain] Graphics backend changed to {chosen}; restarting...");
                AppRestart.RestartOrExit();
            };

            return backendSelector;
        }

        private EnumSelector CreateLanguageSelector()
        {
            var languageSelector = new EnumSelector(typeof(AppLanguage))
            {
                TextScale = 0.7f,
                ShowTypePrefix = false,
                SelectedValue = Loc.Current
            };

            languageSelector.OnValueChanged = val =>
            {
                if (val is not AppLanguage language || language == Loc.Current)
                    return;

                Loc.SetLanguage(language);
                EditorGlobals.SaveEditorConfig();
                _hubView?.RefreshLanguage();
                RegisterCommandPalette();
            };

            return languageSelector;
        }

        private static void ApplyThemeKind(ThemeKind kind)
        {
            GameUI.CurrentTheme = kind switch
            {
                ThemeKind.Dark => new ThemeDark(),
                ThemeKind.Arcade => new ThemeArcade(),
                ThemeKind.Sky => new ThemeSky(),
                ThemeKind.Light => new ThemeLight(),
                ThemeKind.Beauty => new ThemeBeauty(),
                ThemeKind.Station => new ThemeStation(),
                ThemeKind.One => new ThemeOne(),
                ThemeKind.DarkPro => new ThemeDarkPro(),
                ThemeKind.Metal => new ThemeMetal(),
                ThemeKind.Solid => new ThemeSolid(),
                _ => new ThemeDark()
            };
        }

        private void SelectProjectPath()
        {
            FolderBrowser.Show(UI, new FolderBrowserOptions
            {
                MemoryKey = "SEditorMain.SelectProject",
                Title = Loc.T("Select Project Folder"),
                Description = Loc.T("Choose the root folder of your game project"),
                InitialPath = ProjectInfo.CurrentProjectPath,
                SelectButtonText = Loc.T("Select Project"),
                HighlightProjectRoots = true
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path))
                    return;

                ProjectInfo.CurrentProjectPath = path;
                _hubView?.SetProjectPath(path);

                EditorGlobals.RefreshGameProject(path);
                EditorGlobals.SaveEditorConfig();

                Notifications.Send(
                    Loc.T("Project Path Updated"),
                    path,
                    image: ProjectIcons.V3DProject);
            });
        }

        private void CreateNewProject()
        {
            FolderBrowser.Show(UI, new FolderBrowserOptions
            {
                MemoryKey = "SEditorMain.NewProject",
                Title = Loc.T("New Project Folder"),
                Description = Loc.T("Choose an empty folder (or a new folder name) for the project."),
                InitialPath = ProjectInfo.CurrentProjectPath,
                SelectButtonText = Loc.T("Create Project"),
                HighlightProjectRoots = true
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path))
                    return;

                if (Directory.Exists(path) && Directory.GetFileSystemEntries(path).Length > 0
                    && !File.Exists(Path.Combine(path, "project.info")))
                {
                    IMessageBox.Show(UI, Loc.T("Folder Not Empty"),
                        Loc.T("Choose an empty folder, or a folder that already has project.info."));
                    return;
                }

                if (!ProjectTemplate.Create(path, out string error))
                {
                    IMessageBox.Show(UI, Loc.T("New Project Failed"), error);
                    return;
                }

                ProjectInfo.CurrentProjectPath = path;
                _hubView?.SetProjectPath(path);
                EditorGlobals.SaveEditorConfig();
                Notifications.Send(Loc.T("Project Created"), path, image: ProjectIcons.V3DProject);
            });
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);

            if (DocsCaptureSession.IsActive)
            {
                // Keep Current set in case another path cleared it before settle.
                if (_docsCaptureRt != null && VulkanRTManager.Current == null)
                    VulkanRTManager.Current = _docsCaptureRt;

                DocsCaptureSession.Tick(() => Window?.Close());
            }
        }

        public override void RenderState(FrameEventArgs args)
        {
            base.RenderState(args);
            if (_renderer == null)
                return;

            _renderer.Begin();
            UI.Render(_renderer);
            _renderer.End();
        }

        public override void ResizeState(ResizeEventArgs e)
        {
            base.ResizeState(e);
            GameManager.ScreenSize = new Vector2(e.Width, e.Height);
            _renderer?.Resize(e.Width, e.Height);

            if (_editorWindow != null)
                _editorWindow.Size = new Vector2(e.Width, e.Height);

            _hubView?.HandleResize(new Vector2(e.Width, e.Height));
        }

        public override void DestroyState()
        {
            if (_docsCaptureRt != null)
            {
                if (VulkanRTManager.Current == _docsCaptureRt)
                    VulkanRTManager.Current = null;
                _docsCaptureRt.Dispose();
                _docsCaptureRt = null;
            }

            base.DestroyState();
        }
    }
}
