using Virtual3D.States;
using Virtual3D.UI;
using Virtual3D.Draw;
using Virtual3D.Core;
using VirtualEditor.UI;
using VirtualEditor.Localization;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using VirtualEditor.Utils;
using VirtualEngine.Resonance;

namespace VirtualEditor.States
{
    /// <summary>
    /// Editor hub workspace for Resonance <c>.mod</c> / <c>.rl</c> — mirrors
    /// <see cref="SCodeEditor"/> with Modules + Scripts categories and RL IntelliSense.
    /// </summary>
    public class SResonanceScriptEditor : State
    {
        private Draw2D? _renderer;
        private WindowDockManager? _dockManager;

        private IWindow? _projectTreeWindow;
        private IWindow? _codeViewWindow;
        private IWindow? _consoleWindow;

        private IGenericTreeView<RlScriptTreeItem>? _treeView;
        private RlScriptTreeProvider? _treeProvider;
        private ITextEditor? _consoleEditor;

        private EditorTabGroup? _codeTabGroup;
        private readonly Dictionary<IWindow, (FileInfo? file, ICodeView editor)> _openTabs = new();

        private IMainMenu? _mainMenu;
        private IToolBar? _toolBar;

        private TextWriter? _originalOut;
        private ConsoleRedirector? _redirector;
        private readonly StringBuilder _consoleLinesBuffer = new();
        private readonly object _consoleLock = new();
        private bool _consoleBufferDirty;

        public override void InitState()
        {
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
                Console.WriteLine($"[SResonanceScriptEditor] Error clearing layout files: {ex.Message}");
            }

            base.InitState();

            try
            {
                ResonanceSession.Current.BindProject(ProjectInfo.CurrentProjectPath);
                ResonanceSession.Current.EnsureAllProjectScriptsLoaded();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SResonanceScriptEditor] Resonance bind: {ex.Message}");
            }

            _renderer = new Draw2D(Window.ClientSize.X, Window.ClientSize.Y);

            SetupMainMenu();
            SetupToolBar();
            float chromeBottom = UI.LayoutDefaultTopChrome(Window.ClientSize.X, 24f, 36f);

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

            SetupProjectTreeWindow();
            SetupCodeViewWindow();
            SetupConsoleWindow();

            if (_projectTreeWindow != null) _projectTreeWindow.IsVisible = true;
            if (_codeViewWindow != null) _codeViewWindow.IsVisible = true;
            if (_consoleWindow != null) _consoleWindow.IsVisible = true;

            _codeTabGroup = new EditorTabGroup();
            if (_codeViewWindow != null) _codeTabGroup.AddWindow(_codeViewWindow);

            var rightGroup = new EditorTabGroup();
            if (_projectTreeWindow != null) rightGroup.AddWindow(_projectTreeWindow);

            var centerRightSplit = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                SplitPoint = 0.75f,
                MinChildSize = 50f
            };
            centerRightSplit.Control1 = _codeTabGroup;
            centerRightSplit.Control2 = rightGroup;

            var bottomGroup = new EditorTabGroup();
            if (_consoleWindow != null) bottomGroup.AddWindow(_consoleWindow);

            var rootSplit = new ISplitter
            {
                Orientation = SplitterOrientation.Vertical,
                SplitPoint = 0.7f,
                MinChildSize = 50f
            };
            rootSplit.Control1 = centerRightSplit;
            rootSplit.Control2 = bottomGroup;

            _dockManager.RootNode = rootSplit;

            _originalOut = Console.Out;
            _redirector = new ConsoleRedirector(_originalOut, str =>
            {
                lock (_consoleLock)
                {
                    _consoleLinesBuffer.Append(str);
                    _consoleBufferDirty = true;
                }
            });
            Console.SetOut(_redirector);

            Console.WriteLine("[SResonanceScriptEditor] ResonanceScript Editor initialized.");
            Console.WriteLine($"[SResonanceScriptEditor] Project: {ProjectInfo.CurrentProjectPath}");
        }

        private void SetupMainMenu()
        {
            var fileMenu = new IVerticalMenu();
            fileMenu.AddItem(new IMenuItem(Loc.T("Save File"), () => SaveActiveFile()));
            fileMenu.AddItem(new IMenuItem(Loc.T("Reload File"), () => ReloadActiveFile()));
            fileMenu.AddItem(new IMenuItem("", null) { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem(Loc.T("Close Editor"), () => CloseEditor()));

            _mainMenu = new IMainMenu();
            _mainMenu.Size = new Vector2(Window.ClientSize.X, 24);
            _mainMenu.AddItem(new IMenuItem(Loc.T("File"), null) { SubMenu = fileMenu });
            UI.MainMenu = _mainMenu;
        }

        private void SetupToolBar()
        {
            _toolBar = new IToolBar();
            _toolBar.Size = new Vector2(Window.ClientSize.X, 36);

            _toolBar.AddTool(new IButton
            {
                Icon = ProceduralIcons.Save,
                IconOnly = true,
                Text = Loc.T("Save"),
                Size = new Vector2(80, 24),
                Color = new Vector4(0.15f, 0.4f, 0.25f, 1.0f),
                HoverColor = new Vector4(0.2f, 0.55f, 0.35f, 1.0f),
                OnClick = () => SaveActiveFile()
            });

            _toolBar.AddTool(new IButton
            {
                Icon = ProceduralIcons.Load,
                IconOnly = true,
                Text = Loc.T("Reload"),
                Size = new Vector2(90, 24),
                Color = new Vector4(0.25f, 0.25f, 0.35f, 1.0f),
                HoverColor = new Vector4(0.35f, 0.35f, 0.45f, 1.0f),
                OnClick = () => ReloadActiveFile()
            });

            _toolBar.AddTool(new IButton
            {
                Icon = ProceduralIcons.Compile,
                IconOnly = true,
                Text = Loc.T("Reload Resonance"),
                Size = new Vector2(140, 24),
                Color = new Vector4(0.15f, 0.45f, 0.55f, 1.0f),
                HoverColor = new Vector4(0.2f, 0.6f, 0.7f, 1.0f),
                OnClick = () => ReloadResonanceCatalog()
            });

            _toolBar.AddTool(new IButton
            {
                Icon = ProceduralIcons.Exit,
                IconOnly = true,
                Text = Loc.T("Exit"),
                Size = new Vector2(80, 24),
                Color = new Vector4(0.4f, 0.15f, 0.15f, 1.0f),
                HoverColor = new Vector4(0.55f, 0.2f, 0.2f, 1.0f),
                OnClick = () => CloseEditor()
            });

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

            _treeView = new IGenericTreeView<RlScriptTreeItem>
            {
                Position = new Vector2(5, 5),
                Size = new Vector2(270, 480),
                SolidBackground = true
            };

            _treeProvider = new RlScriptTreeProvider();
            _treeView.Provider = _treeProvider;

            var roots = RlScriptTreeProvider.BuildRoots(ProjectInfo.CurrentProjectPath);
            _treeView.SetRoots(roots);
            foreach (var r in roots)
                _treeProvider.SetExpanded(r, true);

            _treeView.OnItemSelected = item => _treeView.SetSelected(item);
            _treeView.OnItemDoubleClicked = item =>
            {
                if (item.File != null && item.File.Exists)
                    LoadFile(item.File);
            };

            _projectTreeWindow.AddChild(_treeView);
            UI.AddControl(_projectTreeWindow);
        }

        private static ICodeView CreateRlEditor(string? filePath, string initialText)
        {
            var editor = new ICodeView
            {
                Position = new Vector2(4, 4),
                Size = new Vector2(592, 492),
                IsEnabled = true,
                FilePath = filePath,
                CompletionProvider = new RlCodeSemanticAnalyzer(),
                Highlighter = ResonanceHighlighter.Highlight
            };
            editor.FullText = initialText;
            return editor;
        }

        private void SetupCodeViewWindow()
        {
            _codeViewWindow = new CodeWindow
            {
                Title = "new script.rl",
                Size = new Vector2(600, 500),
                ShowTitleBar = true,
                ShowCloseButton = true,
                IsDraggable = true,
                IsResizable = true,
                BackgroundColor = new Vector4(0.1f, 0.1f, 0.12f, 0.95f),
                DropHandler = HandleItemDrop,
                DisableScrollbar = true
            };

            var initialEditor = CreateRlEditor(null,
                "# Select a file from Modules / Scripts / Editor Modules to edit.\n");
            _codeViewWindow.AddChild(initialEditor);
            UI.AddControl(_codeViewWindow);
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
            _consoleEditor.Lines = new List<string> { "[System] ResonanceScript Editor console ready." };

            _consoleWindow.AddChild(_consoleEditor);
            UI.AddControl(_consoleWindow);
        }

        private void HandleItemDrop(object data)
        {
            if (data is FileInfo file && IsResonanceFile(file))
                LoadFile(file);
            else if (data is RlScriptTreeItem item && item.File != null)
                LoadFile(item.File);
        }

        private static bool IsResonanceFile(FileInfo file) =>
            file.Extension.Equals(".rl", StringComparison.OrdinalIgnoreCase)
            || file.Extension.Equals(".mod", StringComparison.OrdinalIgnoreCase)
            || file.Extension.Equals(".editormod", StringComparison.OrdinalIgnoreCase);

        private void LoadFile(FileInfo file)
        {
            try
            {
                if (!file.Exists) return;

                foreach (var kvp in _openTabs)
                {
                    if (kvp.Value.file != null &&
                        kvp.Value.file.FullName.Equals(file.FullName, StringComparison.OrdinalIgnoreCase))
                    {
                        if (_codeTabGroup != null)
                        {
                            int idx = _codeTabGroup.Windows.IndexOf(kvp.Key);
                            if (idx >= 0) _codeTabGroup.ActiveTabIndex = idx;
                        }
                        return;
                    }
                }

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
                    DropHandler = HandleItemDrop,
                    DisableScrollbar = true
                };

                var newEditor = CreateRlEditor(file.FullName, content);
                newWindow.AddChild(newEditor);
                UI.AddControl(newWindow);
                _openTabs[newWindow] = (file, newEditor);

                if (_codeTabGroup != null)
                {
                    _codeTabGroup.AddWindow(newWindow);
                    _codeTabGroup.ActiveTabIndex = _codeTabGroup.Windows.IndexOf(newWindow);
                }

                try { ResonanceSession.Current.TryLoadScript(file.FullName, out _); }
                catch { /* intellisense best-effort */ }

                Console.WriteLine($"[SResonanceScriptEditor] Loaded: {file.FullName}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SResonanceScriptEditor] Load error: {ex.Message}");
            }
        }

        private void SaveActiveFile()
        {
            if (_codeTabGroup == null || _codeTabGroup.ActiveTabIndex < 0 ||
                _codeTabGroup.ActiveTabIndex >= _codeTabGroup.Windows.Count) return;
            var activeWindow = _codeTabGroup.Windows[_codeTabGroup.ActiveTabIndex];
            if (!_openTabs.TryGetValue(activeWindow, out var tab)) return;
            if (tab.file == null || tab.editor == null) return;
            try
            {
                File.WriteAllText(tab.file.FullName, tab.editor.FullText);
                Notifications.Send("File Saved:", tab.file.Name);
                try { ResonanceSession.Current.TryLoadScript(tab.file.FullName, out _); }
                catch { }
                Console.WriteLine($"[SResonanceScriptEditor] Saved: {tab.file.FullName}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SResonanceScriptEditor] Save error: {ex.Message}");
            }
        }

        private void ReloadActiveFile()
        {
            if (_codeTabGroup == null || _codeTabGroup.ActiveTabIndex < 0 ||
                _codeTabGroup.ActiveTabIndex >= _codeTabGroup.Windows.Count) return;
            var activeWindow = _codeTabGroup.Windows[_codeTabGroup.ActiveTabIndex];
            if (!_openTabs.TryGetValue(activeWindow, out var tab)) return;
            if (tab.file == null || tab.editor == null || !tab.file.Exists) return;
            try
            {
                tab.editor.FullText = File.ReadAllText(tab.file.FullName);
                Console.WriteLine($"[SResonanceScriptEditor] Reloaded: {tab.file.FullName}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SResonanceScriptEditor] Reload error: {ex.Message}");
            }
        }

        private void ReloadResonanceCatalog()
        {
            try
            {
                ResonanceSession.Current.BindProject(ProjectInfo.CurrentProjectPath);
                ResonanceSession.Current.EnsureAllProjectScriptsLoaded();
                _treeProvider?.Rebuild(ProjectInfo.CurrentProjectPath);
                if (_treeView != null && _treeProvider != null)
                {
                    var roots = RlScriptTreeProvider.BuildRoots(ProjectInfo.CurrentProjectPath);
                    _treeView.SetRoots(roots);
                    foreach (var r in roots)
                        _treeProvider.SetExpanded(r, true);
                }
                Notifications.Send("Reload Resonance:", "Modules + scripts catalog refreshed.");
            }
            catch (Exception ex)
            {
                Notifications.Send("Reload Resonance:", ex.Message);
            }
        }

        private void CloseEditor() => Window.PopState();

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);
            try { ResonanceSession.Current.Update(); }
            catch { }

            if (_consoleBufferDirty)
            {
                lock (_consoleLock)
                {
                    if (_consoleEditor != null)
                    {
                        string currentText = _consoleEditor.FullText;
                        if (currentText.Length > 20000)
                            currentText = currentText.Substring(currentText.Length - 10000);
                        _consoleEditor.FullText = currentText + _consoleLinesBuffer;
                        _consoleLinesBuffer.Clear();
                    }
                    _consoleBufferDirty = false;
                }
            }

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
            if (_originalOut != null)
                Console.SetOut(_originalOut);

            _renderer?.Dispose();
            _renderer = null;

            if (UI.Dock == _dockManager) UI.Dock = null;
            _dockManager?.Dispose();
            _dockManager = null;

            if (UI.MainMenu == _mainMenu) UI.MainMenu = null;
            if (UI.ToolBar == _toolBar) UI.ToolBar = null;

            if (_projectTreeWindow != null) { UI.RemoveControl(_projectTreeWindow); _projectTreeWindow = null; }
            if (_consoleWindow != null) { UI.RemoveControl(_consoleWindow); _consoleWindow = null; }

            if (_codeTabGroup != null)
            {
                foreach (var win in _codeTabGroup.Windows.ToList())
                    UI.RemoveControl(win);
                _codeTabGroup = null;
            }
            _openTabs.Clear();
        }
    }

    public sealed class RlScriptTreeItem
    {
        public string Label { get; init; } = "";
        /// <summary>Top-level category (Modules / Scripts / Editor Modules).</summary>
        public bool IsCategory { get; init; }
        /// <summary>Project-relative folder node under a category.</summary>
        public bool IsFolder { get; init; }
        public FileInfo? File { get; init; }
        public List<RlScriptTreeItem> Children { get; } = new();
        public string Key { get; init; } = "";
    }

    public sealed class RlScriptTreeProvider : ITreeProvider<RlScriptTreeItem>
    {
        readonly HashSet<string> _expanded = new(StringComparer.OrdinalIgnoreCase);

        public static List<RlScriptTreeItem> BuildRoots(string? projectPath)
        {
            var modules = new RlScriptTreeItem { Label = "Modules", IsCategory = true, Key = "cat:Modules" };
            var scripts = new RlScriptTreeItem { Label = "Scripts", IsCategory = true, Key = "cat:Scripts" };
            var editorMods = new RlScriptTreeItem { Label = "Editor Modules", IsCategory = true, Key = "cat:EditorModules" };

            if (!string.IsNullOrWhiteSpace(projectPath) && Directory.Exists(projectPath))
            {
                foreach (var path in EnumerateFiles(projectPath, "*.mod"))
                    AddFilePreservingFolders(modules, projectPath, path);
                foreach (var path in EnumerateFiles(projectPath, "*.rl"))
                    AddFilePreservingFolders(scripts, projectPath, path);
                foreach (var path in EnumerateFiles(projectPath, "*.editormod"))
                    AddFilePreservingFolders(editorMods, projectPath, path);

                SortTree(modules);
                SortTree(scripts);
                SortTree(editorMods);
            }

            return new List<RlScriptTreeItem> { modules, scripts, editorMods };
        }

        /// <summary>
        /// Insert <paramref name="fullPath"/> under <paramref name="category"/> keeping
        /// intermediate project folders (e.g. Scripts/Behaviors/Foo.rl).
        /// </summary>
        static void AddFilePreservingFolders(RlScriptTreeItem category, string projectRoot, string fullPath)
        {
            string rel;
            try { rel = Path.GetRelativePath(projectRoot, fullPath); }
            catch { rel = Path.GetFileName(fullPath); }

            string[] parts = rel.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return;

            var cur = category;
            string keyPath = category.Key;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                string folderName = parts[i];
                keyPath += "/" + folderName;
                var next = cur.Children.FirstOrDefault(c =>
                    c.IsFolder && string.Equals(c.Label, folderName, StringComparison.OrdinalIgnoreCase));
                if (next == null)
                {
                    next = new RlScriptTreeItem
                    {
                        Label = folderName,
                        IsFolder = true,
                        Key = "dir:" + keyPath
                    };
                    cur.Children.Add(next);
                }
                cur = next;
            }

            string fileName = parts[^1];
            if (cur.Children.Any(c =>
                    c.File != null &&
                    c.File.FullName.Equals(fullPath, StringComparison.OrdinalIgnoreCase)))
                return;

            cur.Children.Add(new RlScriptTreeItem
            {
                Label = fileName,
                File = new FileInfo(fullPath),
                Key = fullPath
            });
        }

        static void SortTree(RlScriptTreeItem node)
        {
            node.Children.Sort((a, b) =>
            {
                bool aDir = a.IsCategory || a.IsFolder;
                bool bDir = b.IsCategory || b.IsFolder;
                if (aDir != bDir) return aDir ? -1 : 1;
                return string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase);
            });
            foreach (var c in node.Children)
                SortTree(c);
        }

        public void Rebuild(string? projectPath) { /* roots rebuilt by caller */ }

        static IEnumerable<string> EnumerateFiles(string root, string pattern)
        {
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                IEnumerable<string> files;
                try { files = Directory.EnumerateFiles(dir, pattern); }
                catch { continue; }
                foreach (var f in files) yield return f;

                IEnumerable<string> children;
                try { children = Directory.EnumerateDirectories(dir); }
                catch { continue; }
                foreach (var c in children)
                {
                    string name = Path.GetFileName(c);
                    if (name is "bin" or "obj" or ".git" or "node_modules") continue;
                    stack.Push(c);
                }
            }
        }

        public string GetLabel(RlScriptTreeItem item) => item.Label;

        public IEnumerable<RlScriptTreeItem> GetChildren(RlScriptTreeItem item) => item.Children;

        public bool IsExpanded(RlScriptTreeItem item) => _expanded.Contains(item.Key);

        public void SetExpanded(RlScriptTreeItem item, bool expanded)
        {
            if (expanded) _expanded.Add(item.Key);
            else _expanded.Remove(item.Key);
        }

        public bool HasChildren(RlScriptTreeItem item) => item.Children.Count > 0;

        public Tex2D? GetIcon(RlScriptTreeItem item)
        {
            if (item.IsCategory || item.IsFolder) return ProceduralIcons.Folder;
            if (item.File == null) return ProceduralIcons.New;
            string ext = item.File.Extension;
            if (ext.Equals(".mod", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".rl", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".editormod", StringComparison.OrdinalIgnoreCase))
                return ProceduralIcons.ResonanceScript;
            return ProceduralIcons.Script;
        }
    }
}
