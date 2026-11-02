using Virtual3D.States;
using Virtual3D.UI;
using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.Input;
using VirtualEditor.UI;
using VirtualEditor.Localization;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using VirtualEditor.Utils;

namespace VirtualEditor.States
{
    public class SCodeEditor : State
    {
        private Draw2D? _renderer;
        private WindowDockManager? _dockManager;

        // Windows
        private IWindow? _projectTreeWindow;
        private IWindow? _codeViewWindow;
        private IWindow? _consoleWindow;

        // Components
        private IGenericTreeView<FileSystemInfo>? _treeView;
        private FSTreeProvider? _treeProvider;
        private ITextEditor? _consoleEditor;

        // Open Tabs & Editors Management
        private EditorTabGroup? _codeTabGroup;
        private readonly Dictionary<IWindow, (FileInfo? file, ICodeView editor)> _openTabs = new Dictionary<IWindow, (FileInfo?, ICodeView)>();

        // Menus / ToolBar
        private IMainMenu? _mainMenu;
        private IToolBar? _toolBar;

        // Console redirection variables
        private TextWriter? _originalOut;
        private ConsoleRedirector? _redirector;
        private readonly StringBuilder _consoleLinesBuffer = new StringBuilder();
        private readonly object _consoleLock = new object();
        private bool _consoleBufferDirty = false;

        public override void InitState()
        {
            // Clear layout cache to avoid stale configurations
            string stateName = GetType().Name;
            string initialPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Layouts", $"initial_layout_{stateName}.json");
            string layoutPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Layouts", $"layout_{stateName}.json");
            try
            {
                if (File.Exists(initialPath)) File.Delete(initialPath);
                if (File.Exists(layoutPath)) File.Delete(layoutPath);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SCodeEditor] Error clearing layout files: {ex.Message}");
            }

            base.InitState();

            _renderer = new Draw2D(Window.ClientSize.X, Window.ClientSize.Y);

            // 1. Setup Main Menu & ToolBar
            SetupMainMenu();
            SetupToolBar();
            float chromeBottom = UI.LayoutDefaultTopChrome(Window.ClientSize.X, 24f, 36f);

            // 2. Create the WindowDockManager (matching S3DEditor positioning)
            _dockManager = new WindowDockManager
            {
                Size = new Vector2(Window.ClientSize.X, Math.Max(0f, Window.ClientSize.Y - chromeBottom)),
                Position = new Vector2(0, chromeBottom),
                LeftWidth = 0f,
                RightWidth = 280f,
                TopHeight = 0f,
                BottomHeight = 220f
            };
            UI.Dock = _dockManager;

            // 3. Setup Windows
            SetupProjectTreeWindow();
            SetupCodeViewWindow();
            SetupConsoleWindow();

            // Make sure the panels are marked visible
            if (_projectTreeWindow != null) _projectTreeWindow.IsVisible = true;
            if (_codeViewWindow != null) _codeViewWindow.IsVisible = true;
            if (_consoleWindow != null) _consoleWindow.IsVisible = true;

            // 4. Initial Docking Arrangement (matching S3DEditor's manual Splitter/TabGroup construction)
            // Center Group containing Code View (using our dynamic tab group)
            _codeTabGroup = new EditorTabGroup();
            if (_codeViewWindow != null) _codeTabGroup.AddWindow(_codeViewWindow);

            // Right Group containing Project Tree
            var rightGroup = new EditorTabGroup();
            if (_projectTreeWindow != null) rightGroup.AddWindow(_projectTreeWindow);

            // Split between Center and Right (horizontal split)
            var centerRightSplit = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                SplitPoint = 0.75f,
                MinChildSize = 50f
            };
            centerRightSplit.Control1 = _codeTabGroup;
            centerRightSplit.Control2 = rightGroup;

            // Bottom Group containing Console Output
            var bottomGroup = new EditorTabGroup();
            if (_consoleWindow != null) bottomGroup.AddWindow(_consoleWindow);

            // Root split: split between Upper (CenterRight) and Bottom (Vertical split)
            var rootSplit = new ISplitter
            {
                Orientation = SplitterOrientation.Vertical,
                SplitPoint = 0.7f,
                MinChildSize = 50f
            };
            rootSplit.Control1 = centerRightSplit;
            rootSplit.Control2 = bottomGroup;

            _dockManager.RootNode = rootSplit;

            // 5. Setup Console Redirection
            _originalOut = Console.Out;
            _redirector = new ConsoleRedirector(_originalOut, (str) =>
            {
                lock (_consoleLock)
                {
                    _consoleLinesBuffer.Append(str);
                    _consoleBufferDirty = true;
                }
            });
            Console.SetOut(_redirector);

            Console.WriteLine("[SCodeEditor] Code Editor State initialized.");
            Console.WriteLine($"[SCodeEditor] Loaded project tree at: {ProjectInfo.CurrentProjectPath}");
        }

        private void SetupMainMenu()
        {
            var fileMenu = new IVerticalMenu();
            fileMenu.AddItem(new IMenuItem(Loc.T("Save File"), () => SaveActiveFile()));
            fileMenu.AddItem(new IMenuItem(Loc.T("Reload File"), () => ReloadActiveFile()));
            fileMenu.AddItem(new IMenuItem("", null) { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem(Loc.T("Close Editor"), () => CloseEditor()));

            var fileTab = new IMenuItem(Loc.T("File"), null) { SubMenu = fileMenu };

            _mainMenu = new IMainMenu();
            _mainMenu.Size = new Vector2(Window.ClientSize.X, 24);
            _mainMenu.AddItem(fileTab);
            UI.MainMenu = _mainMenu;
        }

        private void SetupToolBar()
        {
            _toolBar = new IToolBar();
            _toolBar.Size = new Vector2(Window.ClientSize.X, 36);

            var saveBtn = new IButton
            {
                Icon = ProceduralIcons.Save,
                IconOnly = true,
                Text = Loc.T("Save"),
                Size = new Vector2(80, 24),
                Color = new Vector4(0.15f, 0.4f, 0.25f, 1.0f),
                HoverColor = new Vector4(0.2f, 0.55f, 0.35f, 1.0f),
                OnClick = () => SaveActiveFile()
            };
            _toolBar.AddTool(saveBtn);

            var reloadBtn = new IButton
            {
                Icon = ProceduralIcons.Load,
                IconOnly = true,
                Text = Loc.T("Reload"),
                Size = new Vector2(90, 24),
                Color = new Vector4(0.25f, 0.25f, 0.35f, 1.0f),
                HoverColor = new Vector4(0.35f, 0.35f, 0.45f, 1.0f),
                OnClick = () => ReloadActiveFile()
            };
            _toolBar.AddTool(reloadBtn);

            var buildBtn = new IButton
            {
                Icon = ProceduralIcons.Compile,
                IconOnly = true,
                Text = Loc.T("Build Project"),
                Size = new Vector2(130, 24),
                Color = new Vector4(0.2f, 0.35f, 0.6f, 1.0f),
                HoverColor = new Vector4(0.3f, 0.45f, 0.8f, 1.0f),
                OnClick = () => BuildProject()
            };
            _toolBar.AddTool(buildBtn);

            var backBtn = new IButton
            {
                Icon = ProceduralIcons.Exit,
                IconOnly = true,
                Text = Loc.T("Exit"),
                Size = new Vector2(80, 24),
                Color = new Vector4(0.4f, 0.15f, 0.15f, 1.0f),
                HoverColor = new Vector4(0.55f, 0.2f, 0.2f, 1.0f),
                OnClick = () => CloseEditor()
            };
            _toolBar.AddTool(backBtn);

            UI.ToolBar = _toolBar;
        }

        private void SetupProjectTreeWindow()
        {
            _projectTreeWindow = new IWindow
            {
                Title = Loc.T("Project Tree"),
                Size = new Vector2(280, 500),
                ShowTitleBar = true,
                ShowCloseButton = false,
                IsDraggable = true,
                IsResizable = true,
                BackgroundColor = new Vector4(0.08f, 0.08f, 0.1f, 0.95f),
                EnableScrollbar = true
            };

            _treeView = new IGenericTreeView<FileSystemInfo>
            {
                Position = new Vector2(5, 5),
                Size = new Vector2(270, 480),
                SolidBackground = true
            };

            _treeProvider = new FSTreeProvider();
            _treeView.Provider = _treeProvider;

            if (Directory.Exists(ProjectInfo.CurrentProjectPath))
            {
                var rootDir = new DirectoryInfo(ProjectInfo.CurrentProjectPath);
                _treeView.SetRoots(new FileSystemInfo[] { rootDir });
                _treeProvider.SetExpanded(rootDir, true);
            }

            _treeView.OnItemSelected = (item) =>
            {
                // Assign selected item but do not open file on single click
                _treeView.SetSelected(item);
            };

            _treeView.OnItemDoubleClicked = (item) =>
            {
                if (item is FileInfo file && file.Extension.Equals(".cs", StringComparison.OrdinalIgnoreCase))
                {
                    LoadFile(file);
                }
            };

            _projectTreeWindow.AddChild(_treeView);
            UI.AddControl(_projectTreeWindow);
        }

        private void SetupCodeViewWindow()
        {
            _codeViewWindow = new CodeWindow
            {
                Title = "new file.cs",
                Size = new Vector2(600, 500),
                ShowTitleBar = true,
                ShowCloseButton = true,
                IsDraggable = true,
                IsResizable = true,
                BackgroundColor = new Vector4(0.1f, 0.1f, 0.12f, 0.95f),
                DropHandler = (data) => HandleItemDrop(data),
                DisableScrollbar = true
            };

            var initialEditor = new ICodeView
            {
                Position = new Vector2(4, 4),
                Size = _codeViewWindow.Size - new Vector2(8, 8),
                IsEnabled = true
            };
            initialEditor.Lines = new List<string> { "// Select a .cs file from the Project Tree to view and edit code." };

            _codeViewWindow.AddChild(initialEditor);
            UI.AddControl(_codeViewWindow);

            // Register initial tab
            _openTabs[_codeViewWindow] = (null, initialEditor);
        }

        private void SetupConsoleWindow()
        {
            _consoleWindow = new IWindow
            {
                Title = Loc.T("Console Output"),
                Size = new Vector2(880, 220),
                ShowTitleBar = true,
                ShowCloseButton = false,
                IsDraggable = true,
                IsResizable = true,
                BackgroundColor = new Vector4(0.06f, 0.06f, 0.08f, 0.95f)
            };

            _consoleEditor = new ITextEditor
            {
                Position = new Vector2(0, 0),
                Size = _consoleWindow.Size,
                IsReadOnly = true,
                ShowScrollbar = true
            };
            _consoleEditor.Lines = new List<string> { "[System] Console Redirector Initialized." };

            _consoleWindow.AddChild(_consoleEditor);
            UI.AddControl(_consoleWindow);
        }

        private void HandleItemDrop(object data)
        {
            if (data is FileInfo file && file.Extension.Equals(".cs", StringComparison.OrdinalIgnoreCase))
            {
                LoadFile(file);
            }
        }

        private void LoadFile(FileInfo file)
        {
            try
            {
                if (!file.Exists) return;

                // Check if already open
                foreach (var kvp in _openTabs)
                {
                    if (kvp.Value.file != null && kvp.Value.file.FullName.Equals(file.FullName, StringComparison.OrdinalIgnoreCase))
                    {
                        if (_codeTabGroup != null)
                        {
                            int idx = _codeTabGroup.Windows.IndexOf(kvp.Key);
                            if (idx >= 0)
                            {
                                _codeTabGroup.ActiveTabIndex = idx;
                            }
                        }
                        return;
                    }
                }

                // Load file contents
                string content = File.ReadAllText(file.FullName);

                var newWindow = new CodeWindow
                {
                    Title = file.Name,
                    Size = new Vector2(600, 500),
                    ShowTitleBar = true,
                    ShowCloseButton = true,
                    IsDraggable = true,
                    IsResizable = true,
                    BackgroundColor = new Vector4(0.1f, 0.1f, 0.12f, 0.95f),
                    DropHandler = (data) => HandleItemDrop(data),
                    DisableScrollbar = true
                };

                var newEditor = new ICodeView
                {
                    Position = new Vector2(4, 4),
                    Size = newWindow.Size - new Vector2(8, 8),
                    IsEnabled = true,
                    FilePath = file.FullName
                };
                newEditor.FullText = content;

                newWindow.AddChild(newEditor);
                UI.AddControl(newWindow);

                _openTabs[newWindow] = (file, newEditor);

                if (_codeTabGroup != null)
                {
                    _codeTabGroup.AddWindow(newWindow);
                    _codeTabGroup.ActiveTabIndex = _codeTabGroup.Windows.IndexOf(newWindow);
                }

                Console.WriteLine($"[SCodeEditor] Loaded file: {file.FullName}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SCodeEditor] Error loading file: {ex.Message}");
            }
        }

        private void SaveActiveFile()
        {
            if (_codeTabGroup == null || _codeTabGroup.ActiveTabIndex < 0 || _codeTabGroup.ActiveTabIndex >= _codeTabGroup.Windows.Count) return;
            var activeWindow = _codeTabGroup.Windows[_codeTabGroup.ActiveTabIndex];
            if (!_openTabs.TryGetValue(activeWindow, out var activeTabInfo)) return;

            var file = activeTabInfo.file;
            var editor = activeTabInfo.editor;

            if (file == null || editor == null) return;
            try
            {
                string textToSave = editor.FullText;
                File.WriteAllText(file.FullName, textToSave);
                Notifications.Send("File Saved:", file.Name);
                Console.WriteLine($"[SCodeEditor] Saved file: {file.FullName}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SCodeEditor] Error saving file: {ex.Message}");
            }
        }

        private void ReloadActiveFile()
        {
            if (_codeTabGroup == null || _codeTabGroup.ActiveTabIndex < 0 || _codeTabGroup.ActiveTabIndex >= _codeTabGroup.Windows.Count) return;
            var activeWindow = _codeTabGroup.Windows[_codeTabGroup.ActiveTabIndex];
            if (!_openTabs.TryGetValue(activeWindow, out var activeTabInfo)) return;

            var file = activeTabInfo.file;
            var editor = activeTabInfo.editor;

            if (file == null || editor == null) return;
            try
            {
                if (file.Exists)
                {
                    string content = File.ReadAllText(file.FullName);
                    editor.FullText = content;
                    Console.WriteLine($"[SCodeEditor] Reloaded file: {file.FullName}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SCodeEditor] Error reloading file: {ex.Message}");
            }
        }

        private void BuildProject()
        {
            string projectPath = ProjectInfo.CurrentProjectPath;
            if (string.IsNullOrWhiteSpace(projectPath) || !Directory.Exists(projectPath))
            {
                Notifications.Send("Build Project:", "No project folder selected.");
                return;
            }

            EditorGlobals.RefreshGameProject(projectPath);

            string projectName = new DirectoryInfo(projectPath).Name;
            string slnPath = Path.Combine(projectPath, projectName + ".sln");
            string gameCsprojPath = Path.Combine(projectPath, projectName + ".Game.csproj");
            string buildTarget = File.Exists(slnPath) ? slnPath : gameCsprojPath;
            if (!File.Exists(buildTarget))
            {
                Notifications.Send("Build Project:", "Generated solution/project file is missing.");
                return;
            }

            Notifications.Send("Build Project:", "dotnet build started…");
            try
            {
                var start = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "dotnet",
                    Arguments = $"build \"{buildTarget}\" --nologo",
                    WorkingDirectory = projectPath,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                var proc = System.Diagnostics.Process.Start(start);
                if (proc == null)
                {
                    Notifications.Send("Build Project:", "Failed to start dotnet.");
                    return;
                }

                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                proc.WaitForExit();
                if (_consoleEditor != null)
                {
                    _consoleEditor.FullText += stdout + stderr + Environment.NewLine;
                }

                if (proc.ExitCode == 0)
                    Notifications.Send("Build Project:", "Build succeeded.");
                else
                    Notifications.Send("Build Project:", $"Build failed (exit {proc.ExitCode}).");
            }
            catch (Exception ex)
            {
                Notifications.Send("Build Project:", ex.Message);
            }
        }

        private void CloseEditor()
        {
            Window.PopState();
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);

            // Handle Console buffer updates on the main update loop
            if (_consoleBufferDirty)
            {
                lock (_consoleLock)
                {
                    if (_consoleEditor != null)
                    {
                        string currentText = _consoleEditor.FullText;
                        if (currentText.Length > 20000) // Keep the console buffer size manageable
                        {
                            currentText = currentText.Substring(currentText.Length - 10000);
                        }
                        _consoleEditor.FullText = currentText + _consoleLinesBuffer.ToString();
                        _consoleLinesBuffer.Clear();
                    }
                    _consoleBufferDirty = false;
                }
            }

            // Sync editors sizes to window client size inside layout
            foreach (var win in _openTabs.Keys)
            {
                if (_openTabs.TryGetValue(win, out var info))
                {
                    float contentOffset = win.GetContentOffset();
                    info.editor.Position = new Vector2(4, 4);
                    info.editor.Size = new Vector2(win.Size.X - 8, Math.Max(0, win.Size.Y - contentOffset - 8));
                }
            }
            if (_consoleEditor != null && _consoleWindow != null)
            {
                float consoleOffset = _consoleWindow.GetContentOffset();
                _consoleEditor.Position = new Vector2(1, consoleOffset);
                _consoleEditor.Size = new Vector2(_consoleWindow.Size.X - 2, Math.Max(0, _consoleWindow.Size.Y - consoleOffset));
            }
            if (_treeView != null && _projectTreeWindow != null)
            {
                // Match Scene Graph: height must cover all rows (≥ content) and fill the viewport.
                // Previously only width was synced, so Size.Y stayed ~480 and rows/hits below failed.
                float offset = _projectTreeWindow.GetContentOffset();
                float viewportH = Math.Max(0f, _projectTreeWindow.Size.Y - offset - 4f);
                float treeW = Math.Max(0f, _projectTreeWindow.Size.X - 8f);
                float treeH = Math.Max(_treeView.GetContentHeight(), viewportH);
                _treeView.Position = new Vector2(4, 4);
                if (Math.Abs(_treeView.Size.X - treeW) > 0.5f || Math.Abs(_treeView.Size.Y - treeH) > 0.5f)
                    _treeView.Size = new Vector2(treeW, treeH);
            }
        }

        public override void RenderState(FrameEventArgs args)
        {
            _renderer?.Clear(new Vector4(0.04f, 0.04f, 0.05f, 1.0f));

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
            _renderer?.Resize(e.Width, e.Height);

            float chromeBottom = UI.LayoutDefaultTopChrome(e.Width, 24f, 36f);
            if (_dockManager != null)
            {
                _dockManager.Position = new Vector2(0, chromeBottom);
                _dockManager.Size = new Vector2(e.Width, Math.Max(0, e.Height - chromeBottom));
                _dockManager.RecalculateLayout();
            }
        }

        public override void DestroyState()
        {
            base.DestroyState();

            // Restore console writer
            if (_originalOut != null)
            {
                Console.SetOut(_originalOut);
            }

            _renderer?.Dispose();
            _renderer = null;

            if (UI.Dock == _dockManager)
            {
                UI.Dock = null;
            }

            if (_dockManager != null)
            {
                _dockManager.Dispose();
                _dockManager = null;
            }

            if (UI.MainMenu == _mainMenu) UI.MainMenu = null;
            if (UI.ToolBar == _toolBar) UI.ToolBar = null;

            if (_projectTreeWindow != null) { UI.RemoveControl(_projectTreeWindow); _projectTreeWindow = null; }
            if (_consoleWindow != null) { UI.RemoveControl(_consoleWindow); _consoleWindow = null; }

            // Clear all open tabs
            if (_codeTabGroup != null)
            {
                foreach (var win in _codeTabGroup.Windows.ToList())
                {
                    UI.RemoveControl(win);
                }
                _codeTabGroup = null;
            }
            _openTabs.Clear();
        }
    }

    // Console redirector helper class
    public class ConsoleRedirector : TextWriter
    {
        private readonly TextWriter _originalOut;
        private readonly Action<string> _onWrite;

        public ConsoleRedirector(TextWriter originalOut, Action<string> onWrite)
        {
            _originalOut = originalOut;
            _onWrite = onWrite;
        }

        public override Encoding Encoding => _originalOut.Encoding;

        public override void Write(char value)
        {
            _originalOut.Write(value);
            _onWrite(value.ToString());
        }

        public override void Write(string? value)
        {
            _originalOut.Write(value);
            if (value != null) _onWrite(value);
        }

        public override void WriteLine(string? value)
        {
            _originalOut.WriteLine(value);
            if (value != null) _onWrite(value + Environment.NewLine);
            else _onWrite(Environment.NewLine);
        }
    }

    // ITreeProvider for Project Tree navigation
    public class FSTreeProvider : ITreeProvider<FileSystemInfo>
    {
        private readonly HashSet<string> _expandedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public string GetLabel(FileSystemInfo item)
        {
            return item.Name;
        }

        public IEnumerable<FileSystemInfo> GetChildren(FileSystemInfo item)
        {
            if (item is DirectoryInfo dir)
            {
                try
                {
                    var dirs = dir.GetDirectories()
                                  .OrderBy(d => d.Name)
                                  .Cast<FileSystemInfo>();
                    var files = dir.GetFiles()
                                   .Where(f => f.Extension.Equals(".cs", StringComparison.OrdinalIgnoreCase))
                                   .OrderBy(f => f.Name)
                                   .Cast<FileSystemInfo>();
                    return dirs.Concat(files);
                }
                catch
                {
                    return Enumerable.Empty<FileSystemInfo>();
                }
            }
            return Enumerable.Empty<FileSystemInfo>();
        }

        public bool IsExpanded(FileSystemInfo item)
        {
            return _expandedPaths.Contains(item.FullName);
        }

        public void SetExpanded(FileSystemInfo item, bool expanded)
        {
            if (expanded)
                _expandedPaths.Add(item.FullName);
            else
                _expandedPaths.Remove(item.FullName);
        }

        public bool HasChildren(FileSystemInfo item)
        {
            if (item is DirectoryInfo dir)
            {
                try
                {
                    return dir.EnumerateFileSystemInfos().Any(f => f is DirectoryInfo || f.Extension.Equals(".cs", StringComparison.OrdinalIgnoreCase));
                }
                catch
                {
                    return false;
                }
            }
            return false;
        }

        public Tex2D? GetIcon(FileSystemInfo item)
        {
            if (item is DirectoryInfo) return ProceduralIcons.Folder;
            if (item.Extension.Equals(".cs", StringComparison.OrdinalIgnoreCase)) return ProceduralIcons.Script;
            return ProceduralIcons.New;
        }
    }

    public class CodeWindow : IWindow
    {
        public Action<object>? DropHandler { get; set; }

        public override void OnDrop(object data)
        {
            DropHandler?.Invoke(data);
            base.OnDrop(data);
        }
    }
}
