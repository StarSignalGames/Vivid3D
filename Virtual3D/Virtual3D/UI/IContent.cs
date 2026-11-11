using Virtual3D.UI;
using Virtual3D.World;
using OpenTK.Mathematics;
using System;
using System.IO;
using OpenCvSharp;
using Size = OpenCvSharp.Size;
using System.Collections.Generic;
using Virtual3D.Scripting;
using System.Linq;
using Virtual3D.Draw;
using Virtual3D.Input;
using Virtual3D.Core;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    public class IContent : IWindow
    {
        /// <summary>Invoked when a .scene file is double-clicked. The host (3D editor) wires this to load the scene.</summary>
        public Action<string>? OnOpenScene { get; set; }
        public Action<string>? OnOpenStateMachine { get; set; }

        private IContentBrowserGrid _grid;
        private ISplitter _splitter;
        private IScrollContainer _treeScroll;
        private IScrollContainer _gridScroll;
        private IGenericTreeView<DirectoryInfo> _folderTree;
        private ContentFolderTreeProvider _folderProvider;
        private string _currentPath;
        private string _projectRoot = "";
        private bool _syncingTree;
        private bool _treeSplitInitialized;
        private IButton _btnUp;
        private TextInput _searchBar;
        private IButton _btnFilter;
        private IButton _chipModels = null!;
        private IButton _chipScripts = null!;
        private ISlider _thumbSize = null!;
        private bool _showImages = false;
        private bool _showModels = true;
        private bool _showScripts = true;
        private static Dictionary<string, Tex2D> _thumbnailCache = new Dictionary<string, Tex2D>();
        private List<ContentItem>? _pendingItems;
        private bool _isRefreshing = false;
        private double _refreshTimer = 0;
        private Dictionary<string, (long Offset, long Ticks)> _thumbIndex = new Dictionary<string, (long, long)>();
        private string _thumbDataPath = "";
        private object _refreshLock = new object();
        private object _cacheLock = new object();
        private static readonly Dictionary<string, (long ticks, List<Tex2D?> icons, List<string> summary)> _folderTypeCache =
            new Dictionary<string, (long, List<Tex2D?>, List<string>)>(StringComparer.OrdinalIgnoreCase);

        private IVerticalMenu? _contextMenu;
        private FileSystemWatcher? _pathWatcher;
        private readonly object _watcherLock = new object();
        private volatile bool _watcherRefreshPending;
        private double _watcherDebounce;
        private IToolBar _favBar = null!;
        private const float FavBarHeight = 34f;

        public IContent()
        {
            Title = Loc.T("Content Browser");
            ShowTitleBar = true;
            IsDraggable = true;
            IsResizable = true;
            EnableScrollbar = false;

            _projectRoot = NormalizeDir(ProjectInfo.CurrentProjectPath);
            _currentPath = ResolveRememberedFolder();
            if (string.IsNullOrEmpty(_currentPath))
                _currentPath = _projectRoot;

            // Use the IWindow.ToolBar for the content browser's quick-action buttons
            var contentToolBar = new IToolBar();
            contentToolBar.Size = new Vector2(contentToolBar.Size.X, 42); // Reduced from 54

            _btnUp = new IButton 
            { 
                Icon = ProceduralIcons.FolderBack32, 
                IconOnly = true,
                TintIcon = true,
                // Light chrome + GetGlyphIconTint (same as favorite chips) — not IconButton slate.
                UseIconButtonStyle = false,
                Size = new Vector2(38, 38), 
                Tooltip = Loc.T("Go to Parent Directory") 
            };
            _btnUp.OnClick = () => {
                GoUp();
            };
            contentToolBar.AddTool(_btnUp);

            contentToolBar.AddSeparator(0); // Set to 0 to move search bar 7px left + larger button naturally shifts it

            _searchBar = new TextInput
            {
                Placeholder = Loc.T("Search..."),
                Size = new Vector2(250, 24),
                TextScale = 0.75f,
                Tooltip = Loc.T("Search project files")
            };
            _searchBar.OnTextChanged = (text) => {
                Refresh();
            };
            contentToolBar.AddTool(_searchBar);

            contentToolBar.AddSeparator(5);

            _btnFilter = new IButton
            {
                Text = Loc.T("Images"),
                Size = new Vector2(64, 24),
                Tooltip = Loc.T("Show images")
            };
            _btnFilter.OnClick = () => { _showImages = !_showImages; SyncTypeChips(); Refresh(); };
            contentToolBar.AddTool(_btnFilter);
            _chipModels = new IButton
            {
                Text = Loc.T("Models"),
                Size = new Vector2(68, 24),
                Tooltip = Loc.T("Show 3D models")
            };
            _chipModels.OnClick = () => { _showModels = !_showModels; SyncTypeChips(); Refresh(); };
            contentToolBar.AddTool(_chipModels);
            _chipScripts = new IButton
            {
                Text = Loc.T("Scripts"),
                Size = new Vector2(68, 24),
                Tooltip = Loc.T("Show scripts")
            };
            _chipScripts.OnClick = () => { _showScripts = !_showScripts; SyncTypeChips(); Refresh(); };
            contentToolBar.AddTool(_chipScripts);
            _thumbSize = new ISlider
            {
                Size = new Vector2(88, 22),
                Value = 0.45f,
                Tooltip = Loc.T("Thumbnail size")
            };
            _thumbSize.OnValueChanged = scale =>
            {
                float t = 0.72f + scale * 0.7f;
                _grid.ItemSize = new Vector2(140f * t, 100f * t);
            };
            contentToolBar.AddTool(_thumbSize);
            SyncTypeChips();

            ToolBar = contentToolBar;

            _favBar = new IToolBar
            {
                Size = new Vector2(100, FavBarHeight),
                PaddingLeft = 6f,
                PaddingRight = 6f,
                PaddingTop = 3f,
                Interval = 4f,
                AutoSizeTools = false,
                Name = "ContentFavoritesBar"
            };
            _favBar.IsVisible = false;

            _folderProvider = new ContentFolderTreeProvider();
            _folderTree = new IGenericTreeView<DirectoryInfo>
            {
                Provider = _folderProvider,
                Position = Vector2.Zero,
                MinHeight = 80f,
                RowHeight = 24f
            };
            _folderTree.OnItemSelected = (dir) =>
            {
                if (_syncingTree || dir == null)
                    return;
                NavigateTo(dir.FullName, syncTree: false);
                _folderTree.SetSelected(dir);
            };
            _folderTree.OnItemDoubleClicked = (dir) =>
            {
                if (dir == null) return;
                _folderProvider.SetExpanded(dir, !_folderProvider.IsExpanded(dir));
                _folderTree.RequestRebuild();
            };
            _folderTree.OnRightClick = (dir, screenPos) =>
            {
                if (dir == null) return;
                _folderTree.SetSelected(dir);
                ShowPathContextMenu(dir.FullName, isFolder: true, screenPos);
            };

            _treeScroll = new IScrollContainer
            {
                AllowScrolling = true,
                ClipsContent = true,
                Name = "ContentFolderTreeScroll"
            };
            _treeScroll.SetContent(_folderTree);
            _folderTree.ClipsContent = false;

            _grid = new IContentBrowserGrid {
                Position = Vector2.Zero,
                Size = new Vector2(390, 440),
                Padding = 2f
            };

            _grid.OnItemDoubleClicked = (item) => {
                if (item.IsFolder)
                {
                    NavigateTo(item.Path);
                    return;
                }

                string ext = Path.GetExtension(item.Path).ToLowerInvariant();
                if (ext == ".scene")
                {
                    OnOpenScene?.Invoke(item.Path);
                }
                else if (ext == ".stm")
                {
                    OnOpenStateMachine?.Invoke(item.Path);
                }
                else if (IsScriptExtension(ext))
                {
                    ICodeEditorWindow.OpenFile(item.Path, OwnerUI);
                }
            };

            _grid.OnItemRightClicked = (item, screenPos) =>
            {
                ShowPathContextMenu(item.Path, item.IsFolder, screenPos);
            };

            _grid.OnFolderModified = () => {
                Refresh();
                RefreshFolderTree();
            };
            _grid.CurrentPath = _currentPath;

            _gridScroll = new IScrollContainer
            {
                AllowScrolling = true,
                ClipsContent = true,
                Name = "ContentGridScroll"
            };
            _gridScroll.SetContent(_grid);
            _grid.ClipsContent = false;

            _splitter = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                // Absolute width applied on first real layout (0.28×W − 60px).
                KeepSplitPointFixed = true,
                SplitPoint = 0.28f,
                MinChildSize = 100f,
                ManagesOwnSize = true,
                Position = Vector2.Zero
            };
            _splitter.Control1 = _treeScroll;
            _splitter.Control2 = _gridScroll;
            AddChild(_favBar);
            AddChild(_splitter);

            // Installed layouts live under Program Files — keep thumbnail cache in LocalAppData.
            string thumbDir = VirtualInstall.ResolveWritableCacheDirectory("thumbnails");
            _thumbDataPath = Path.Combine(thumbDir, "thumbs.data");
            LoadThumbnailIndex();

            RebuildFolderTreeRoot();
            RebuildFavoritesBar();
            Refresh();
            BindPathWatcher(_currentPath);
            ScriptManager.Instance.OnScriptsReloaded += Refresh;
        }

        private void LoadThumbnailIndex()
        {
            lock (_cacheLock)
            {
                _thumbIndex.Clear();
                string dir = Path.GetDirectoryName(_thumbDataPath)!;
                try
                {
                    if (!Directory.Exists(dir))
                        Directory.CreateDirectory(dir);
                }
                catch (Exception ex)
                {
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[IContent] Thumbnail cache dir unavailable ({dir}): {ex.Message}");
                    return;
                }

                if (!File.Exists(_thumbDataPath)) return;

                try
                {
                    using (var fs = new FileStream(_thumbDataPath, FileMode.Open, FileAccess.Read))
                    using (var reader = new BinaryReader(fs))
                    {
                        while (fs.Position < fs.Length)
                        {
                            long entryStart = fs.Position;
                            string path = reader.ReadString();
                            long ticks = reader.ReadInt64();
                            int dataLen = reader.ReadInt32();
                            fs.Position += dataLen; // Skip data

                            // Newer entries for the same path (appended later) overwrite older ones
                            _thumbIndex[path] = (entryStart, ticks);
                        }
                    }
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[IContent] Loaded thumbnail index: {_thumbIndex.Count} entries.");
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[IContent] Failed to load thumbnail index: " + ex.Message);
                }
            }
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);

            if (!IsVisibleInHierarchy)
                return;

            // Handle back button on mouse
            if (GameInput.IsButtonPressed((int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Button4))
            {
                GoUp();
            }

            // FileSystemWatcher debounce → refresh grid + folder tree.
            if (_watcherRefreshPending)
            {
                _watcherDebounce += args.Time;
                if (_watcherDebounce >= 0.2)
                {
                    _watcherRefreshPending = false;
                    _watcherDebounce = 0;
                    if (_pathWatcher == null)
                        BindPathWatcher(_currentPath);
                    Refresh();
                    RefreshFolderTree();
                }
            }
            else
            {
                _watcherDebounce = 0;
            }

            // While searching recursively, watchers only cover the current folder —
            // keep a slow poll so deep matches still appear.
            bool isSearching = !string.IsNullOrEmpty(_searchBar?.Text);
            if (isSearching)
            {
                _refreshTimer += args.Time;
                if (_refreshTimer >= 2.0)
                {
                    _refreshTimer = 0;
                    Refresh();
                }
            }
            else
            {
                _refreshTimer = 0;
            }

            // Apply pending items from background refresh
            lock (_refreshLock)
            {
                if (_pendingItems != null)
                {
                    _grid.Items.Clear();
                    foreach (var item in _pendingItems) _grid.Items.Add(item);
                    _pendingItems = null;
                    _isRefreshing = false;
                }
            }

            // Keep toolbar width in sync
            if (ToolBar != null && ToolBar.Size.X != Size.X - 2)
            {
                ToolBar.Size = new Vector2(Size.X - 2, ToolBar.Size.Y);
            }

            // Rebuild tree root if project path changed.
            string liveRoot = NormalizeDir(ProjectInfo.CurrentProjectPath);
            if (!string.Equals(liveRoot, _projectRoot, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrEmpty(liveRoot))
            {
                _projectRoot = liveRoot;
                _currentPath = ResolveRememberedFolder();
                _grid.CurrentPath = _currentPath;
                RebuildFolderTreeRoot();
                RebuildFavoritesBar();
                Refresh();
                BindPathWatcher(_currentPath);
            }

            // Fill the window content area: favorites strip (if any) then folder tree | grid.
            if (_scrollContainer != null)
            {
                float paneW = Math.Max(1f, _scrollContainer.Size.X);
                float paneH = Math.Max(1f, _scrollContainer.Size.Y);
                float favH = _favBar.IsVisible ? FavBarHeight : 0f;

                if (_favBar.IsVisible)
                {
                    _favBar.Position = Vector2.Zero;
                    if (Math.Abs(_favBar.Size.X - paneW) >= 1f || Math.Abs(_favBar.Size.Y - favH) >= 1f)
                        _favBar.Size = new Vector2(paneW, favH);
                }

                float splitY = favH;
                float splitH = Math.Max(1f, paneH - favH);
                if (Math.Abs(_splitter.Size.X - paneW) >= 1f || Math.Abs(_splitter.Size.Y - splitH) >= 1f
                    || Math.Abs(_splitter.Position.Y - splitY) >= 1f || _splitter.Position.X != 0f)
                {
                    _splitter.Position = new Vector2(0f, splitY);
                    _splitter.Size = new Vector2(paneW, splitH);
                }

                // Default left pane: previous 28% width, 60px narrower (absolute, stays put on resize).
                if (!_treeSplitInitialized && paneW > 100f)
                {
                    float desired = Math.Max(_splitter.MinChildSize, paneW * 0.28f - 60f);
                    _splitter.SplitPoint = desired;
                    _treeSplitInitialized = true;
                }
            }

            // Size tree/grid content to their scroll viewports (and content height for scrolling).
            float treeViewW = Math.Max(1f, _treeScroll.ContentViewportWidth);
            float treeContentH = Math.Max(_treeScroll.Size.Y, _folderTree.GetContentHeight());
            if (Math.Abs(_folderTree.Size.X - treeViewW) >= 1f || Math.Abs(_folderTree.Size.Y - treeContentH) >= 1f)
                _folderTree.Size = new Vector2(treeViewW, treeContentH);
            // Resync scroll Position after Size changes so hit-tests match the clipped viewport.
            _treeScroll.UpdateLayout();

            float gridViewW = Math.Max(1f, _gridScroll.ContentViewportWidth);
            float gridContentH = Math.Max(_gridScroll.Size.Y, _grid.GetContentHeight());
            if (Math.Abs(_grid.Size.X - gridViewW) >= 1f || Math.Abs(_grid.Size.Y - gridContentH) >= 1f)
                _grid.Size = new Vector2(gridViewW, gridContentH);
            _gridScroll.UpdateLayout();

            // Update Up button state — cannot leave the project root.
            _btnUp.IsEnabled = IsUnderProjectRoot(_currentPath)
                && _currentPath.Length > _projectRoot.Length;
        }

        private const string FolderMemoryKey = "IContent.Folder";

        private static string FolderMemoryKeyFor(string projectRoot) =>
            string.IsNullOrEmpty(projectRoot)
                ? FolderMemoryKey
                : FolderMemoryKey + ":" + projectRoot;

        private string ResolveRememberedFolder()
        {
            string fallback = string.IsNullOrEmpty(_projectRoot) ? "" : _projectRoot;
            string? restored = BrowserPathMemory.ResolveDirectory(
                FolderMemoryKeyFor(_projectRoot), fallback, clampToProjectRoot: true);
            string start = NormalizeDir(restored);
            if (string.IsNullOrEmpty(start) || !Directory.Exists(start) || !IsUnderProjectRoot(start))
                return fallback;
            return start;
        }

        private void RememberCurrentFolder()
        {
            if (string.IsNullOrEmpty(_currentPath) || !IsUnderProjectRoot(_currentPath))
                return;
            BrowserPathMemory.RememberFolderSelection(FolderMemoryKeyFor(_projectRoot), _currentPath);
        }

        private void NavigateTo(string path, bool syncTree = true)
        {
            string normalized = NormalizeDir(path);
            if (string.IsNullOrEmpty(normalized) || !Directory.Exists(normalized))
                return;

            if (!IsUnderProjectRoot(normalized))
                normalized = _projectRoot;

            if (string.Equals(_currentPath, normalized, StringComparison.OrdinalIgnoreCase)
                && string.Equals(_grid.CurrentPath, normalized, StringComparison.OrdinalIgnoreCase))
            {
                if (syncTree)
                    SyncFolderTreeSelection(normalized);
                return;
            }

            _currentPath = normalized;
            _grid.CurrentPath = _currentPath;
            RememberCurrentFolder();
            Refresh();
            BindPathWatcher(_currentPath);
            if (syncTree)
                SyncFolderTreeSelection(_currentPath);
        }

        private void GoUp()
        {
            string? parent = Directory.GetParent(_currentPath)?.FullName;
            if (parent != null && IsUnderProjectRoot(parent))
                NavigateTo(parent);
        }

        private void RebuildFolderTreeRoot()
        {
            if (string.IsNullOrEmpty(_projectRoot) || !Directory.Exists(_projectRoot))
            {
                _folderTree.SetRoots(Array.Empty<DirectoryInfo>(), force: true);
                return;
            }

            var root = new DirectoryInfo(_projectRoot);
            _folderTree.SetRoots(new[] { root }, force: true);
            _folderProvider.SetExpanded(root, true);
            SyncFolderTreeSelection(_currentPath);
        }

        private void RefreshFolderTree()
        {
            // Force re-query of children (new folders from create/delete).
            _folderProvider.Invalidate();
            _folderTree.RequestRebuild();
            SyncFolderTreeSelection(_currentPath);
        }

        private void ShowPathContextMenu(string path, bool isFolder, Vector2 screenPos)
        {
            if (string.IsNullOrEmpty(path))
                return;

            if (!IsUnderProjectRoot(path))
                return;

            bool isProjectRoot = string.Equals(NormalizeDir(path), _projectRoot, StringComparison.OrdinalIgnoreCase);

            if (_contextMenu == null)
                _contextMenu = new IVerticalMenu();

            _contextMenu.ClearChildren();

            // Folders only — never favorite files.
            if (isFolder)
            {
                bool isFav = ContentBrowserFavorites.Contains(_projectRoot, path);
                if (isFav)
                {
                    _contextMenu.AddItem(new IMenuItem(Loc.T("Remove from Favs"), () =>
                    {
                        GameUI.ActiveContextMenu = null;
                        if (ContentBrowserFavorites.Remove(_projectRoot, path))
                            RebuildFavoritesBar();
                    }));
                }
                else
                {
                    _contextMenu.AddItem(new IMenuItem(Loc.T("Add to Favs"), () =>
                    {
                        GameUI.ActiveContextMenu = null;
                        if (ContentBrowserFavorites.Add(_projectRoot, path))
                            RebuildFavoritesBar();
                    }));
                }
            }

            // Never offer copy/delete on the project root itself.
            if (!isProjectRoot)
            {
                if (_contextMenu.Children.Count > 0)
                    _contextMenu.AddSeparator();

                _contextMenu.AddItem(new IMenuItem(Loc.T("Copy"), () =>
                {
                    GameUI.ActiveContextMenu = null;
                    CopyPathEntry(path, isFolder);
                }));
                _contextMenu.AddItem(new IMenuItem(Loc.T("Delete"), () =>
                {
                    GameUI.ActiveContextMenu = null;
                    DeletePathEntry(path, isFolder);
                }));
            }

            if (_contextMenu.Children.Count == 0)
                return;

            if (OwnerUI != null && !OwnerUI.Roots.Contains(_contextMenu))
                OwnerUI.AddControl(_contextMenu);

            _contextMenu.Open(screenPos);
            _contextMenu.Focus();
        }

        private void RebuildFavoritesBar()
        {
            _favBar.ClearChildren();

            var relatives = ContentBrowserFavorites.GetRelativeFolders(_projectRoot);
            if (relatives.Count == 0 || string.IsNullOrEmpty(_projectRoot))
            {
                _favBar.IsVisible = false;
                return;
            }

            var font = GameUI.CurrentFont;
            foreach (string rel in relatives)
            {
                string? abs = ContentBrowserFavorites.ToAbsolute(_projectRoot, rel);
                if (string.IsNullOrEmpty(abs) || !Directory.Exists(abs))
                {
                    ContentBrowserFavorites.Remove(_projectRoot, rel);
                    continue;
                }

                string label = string.Equals(rel, ".", StringComparison.Ordinal)
                    ? (Path.GetFileName(_projectRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                       ?? Loc.T("Project"))
                    : Path.GetFileName(rel.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.IsNullOrEmpty(label))
                    label = rel;

                string captureAbs = abs;
                string captureRel = rel;
                var chip = new ContentFavoriteChip
                {
                    Label = label,
                    // White silhouette so ButtonIconColor tint follows the active theme.
                    Icon = ProceduralIcons.FolderGlyph32,
                    Tooltip = Loc.Tf("{0}\nClick to open · Right-click to remove", captureRel)
                };
                chip.RecalcWidths(font);
                chip.OnClick = () => NavigateTo(captureAbs);
                chip.OnRightClick = () =>
                {
                    if (ContentBrowserFavorites.Remove(_projectRoot, captureAbs)
                        || ContentBrowserFavorites.Remove(_projectRoot, captureRel))
                        RebuildFavoritesBar();
                };
                _favBar.AddTool(chip);
            }

            _favBar.IsVisible = _favBar.Children.Count > 0;
            if (_favBar.IsVisible)
                _favBar.Relayout();
        }

        private void CopyPathEntry(string path, bool isFolder)
        {
            try
            {
                string? parent = Path.GetDirectoryName(path);
                if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent))
                    return;

                if (isFolder)
                {
                    string baseName = Path.GetFileName(path);
                    string dest = MakeUniqueDirectoryPath(parent, baseName);
                    CopyDirectoryRecursive(path, dest);
                }
                else
                {
                    string name = Path.GetFileNameWithoutExtension(path);
                    string ext = Path.GetExtension(path);
                    string dest = MakeUniqueFilePath(parent, name, ext);
                    File.Copy(path, dest, overwrite: false);
                }

                Refresh();
                RefreshFolderTree();
            }
            catch (Exception ex)
            {
                if (OwnerUI != null)
                    IMessageBox.Show(OwnerUI, Loc.T("Copy"), Loc.Tf("Failed to copy: {0}", ex.Message));
                else
                    Console.WriteLine($"[IContent] Copy failed: {ex.Message}");
            }
        }

        private void DeletePathEntry(string path, bool isFolder)
        {
            try
            {
                if (isFolder)
                {
                    if (Directory.Exists(path))
                        Directory.Delete(path, recursive: true);
                }
                else
                {
                    if (File.Exists(path))
                        File.Delete(path);
                }

                // If we deleted the folder we were browsing, go up.
                string deletedNorm = NormalizeDir(path);
                if (isFolder
                    && (_currentPath.Equals(deletedNorm, StringComparison.OrdinalIgnoreCase)
                        || _currentPath.StartsWith(deletedNorm + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                        || _currentPath.StartsWith(deletedNorm + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                {
                    string? parent = Directory.GetParent(path)?.FullName;
                    if (parent != null && IsUnderProjectRoot(parent))
                        NavigateTo(parent);
                    else
                        NavigateTo(_projectRoot);
                }
                else
                {
                    Refresh();
                    RefreshFolderTree();
                }
            }
            catch (Exception ex)
            {
                if (OwnerUI != null)
                    IMessageBox.Show(OwnerUI, Loc.T("Delete"), Loc.Tf("Failed to delete: {0}", ex.Message));
                else
                    Console.WriteLine($"[IContent] Delete failed: {ex.Message}");
            }
        }

        private static string MakeUniqueFilePath(string folder, string baseName, string extension)
        {
            string fullPath = Path.Combine(folder, baseName + extension);
            if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
                return fullPath;

            int i = 1;
            while (true)
            {
                string candidate = Path.Combine(folder, $"{baseName}_{i}{extension}");
                if (!File.Exists(candidate) && !Directory.Exists(candidate))
                    return candidate;
                i++;
            }
        }

        private static string MakeUniqueDirectoryPath(string folder, string baseName)
        {
            string fullPath = Path.Combine(folder, baseName);
            if (!Directory.Exists(fullPath) && !File.Exists(fullPath))
                return fullPath;

            int i = 1;
            while (true)
            {
                string candidate = Path.Combine(folder, $"{baseName}_{i}");
                if (!Directory.Exists(candidate) && !File.Exists(candidate))
                    return candidate;
                i++;
            }
        }

        private static void CopyDirectoryRecursive(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);
            foreach (string file in Directory.GetFiles(sourceDir))
            {
                string destFile = Path.Combine(destDir, Path.GetFileName(file));
                File.Copy(file, destFile, overwrite: false);
            }
            foreach (string dir in Directory.GetDirectories(sourceDir))
            {
                string destSub = Path.Combine(destDir, Path.GetFileName(dir));
                CopyDirectoryRecursive(dir, destSub);
            }
        }

        private void BindPathWatcher(string path)
        {
            lock (_watcherLock)
            {
                DisposePathWatcher_NoLock();

                if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
                    return;

                try
                {
                    var watcher = new FileSystemWatcher(path)
                    {
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                        IncludeSubdirectories = false,
                        EnableRaisingEvents = true
                    };
                    watcher.Created += OnWatchedPathChanged;
                    watcher.Deleted += OnWatchedPathChanged;
                    watcher.Renamed += OnWatchedPathRenamed;
                    watcher.Error += OnWatchedPathError;
                    _pathWatcher = watcher;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[IContent] FileSystemWatcher failed for '{path}': {ex.Message}");
                }
            }
        }

        private void DisposePathWatcher_NoLock()
        {
            if (_pathWatcher == null)
                return;
            try
            {
                _pathWatcher.EnableRaisingEvents = false;
                _pathWatcher.Created -= OnWatchedPathChanged;
                _pathWatcher.Deleted -= OnWatchedPathChanged;
                _pathWatcher.Renamed -= OnWatchedPathRenamed;
                _pathWatcher.Error -= OnWatchedPathError;
                _pathWatcher.Dispose();
            }
            catch { /* ignore dispose races */ }
            _pathWatcher = null;
        }

        private void OnWatchedPathChanged(object sender, FileSystemEventArgs e)
        {
            _watcherRefreshPending = true;
        }

        private void OnWatchedPathRenamed(object sender, RenamedEventArgs e)
        {
            _watcherRefreshPending = true;
        }

        private void OnWatchedPathError(object sender, ErrorEventArgs e)
        {
            _watcherRefreshPending = true;
            lock (_watcherLock)
            {
                DisposePathWatcher_NoLock();
            }
        }

        private void SyncFolderTreeSelection(string path)
        {
            if (string.IsNullOrEmpty(_projectRoot) || !Directory.Exists(_projectRoot))
                return;

            string target = NormalizeDir(path);
            if (!IsUnderProjectRoot(target))
                target = _projectRoot;

            _syncingTree = true;
            try
            {
                // Expand every ancestor from project root → target.
                var chain = new List<DirectoryInfo>();
                var cur = new DirectoryInfo(target);
                var root = new DirectoryInfo(_projectRoot);
                while (true)
                {
                    chain.Add(cur);
                    if (string.Equals(NormalizeDir(cur.FullName), _projectRoot, StringComparison.OrdinalIgnoreCase))
                        break;
                    var parent = cur.Parent;
                    if (parent == null)
                        break;
                    cur = parent;
                    if (!IsUnderProjectRoot(cur.FullName))
                        break;
                }
                chain.Reverse();

                foreach (var dir in chain)
                    _folderProvider.SetExpanded(dir, true);

                var selected = chain.Count > 0 ? chain[^1] : root;
                _folderTree.SetSelected(selected);
                _folderTree.RequestRebuild();

                float y = _folderTree.GetItemContentY(selected);
                if (y >= 0f)
                    _treeScroll.ScrollToContentY(y, _folderTree.RowHeight);
            }
            finally
            {
                _syncingTree = false;
            }
        }

        private bool IsUnderProjectRoot(string path)
        {
            string n = NormalizeDir(path);
            if (string.IsNullOrEmpty(n) || string.IsNullOrEmpty(_projectRoot))
                return false;
            return n.StartsWith(_projectRoot, StringComparison.OrdinalIgnoreCase)
                && (n.Length == _projectRoot.Length
                    || n[_projectRoot.Length] == Path.DirectorySeparatorChar
                    || n[_projectRoot.Length] == Path.AltDirectorySeparatorChar);
        }

        private static string NormalizeDir(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return "";
            try
            {
                return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
        }

        private void Refresh()
        {
            lock (_refreshLock)
            {
                if (_isRefreshing) return;
                _isRefreshing = true;
            }

            string path = _currentPath;
            string query = _searchBar?.Text.ToLower() ?? "";
            bool isSearching = !string.IsNullOrEmpty(query);

            int jobId = EngineJobProgress.Start("Content Browser", isSearching ? "Searching…" : "Refreshing…");
            System.Threading.Tasks.Task.Run(() => {
                var items = new List<ContentItem>();

                try {
                    if (!Directory.Exists(path)) {
                         EngineJobProgress.Finish(jobId, failed: false, status: "Done");
                         lock (_refreshLock) { _isRefreshing = false; }
                         return;
                    }

                    if (isSearching)
                    {
                        var searchOption = SearchOption.AllDirectories;
                        foreach (var dir in Directory.EnumerateDirectories(path, "*", searchOption))
                        {
                            if (Path.GetFileName(dir).ToLower().Contains(query))
                            {
                                items.Add(CreateFolderItem(dir));
                            }
                        }
                        foreach (var file in Directory.EnumerateFiles(path, "*", searchOption))
                        {
                            string ext = Path.GetExtension(file).ToLower();
                            if (IsBrowserListedFile(file, ext))
                            {
                                string fileName = Path.GetFileName(file);
                                if (fileName.ToLower().Contains(query))
                                {
                                    bool isImage = ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".tga";
                                    if (isImage && !_showImages) continue;
                                    if ((ext == ".fbx" || ext == ".obj" || ext == ".v3d") && !_showModels) continue;
                                    if (IsScriptExtension(ext) && !_showScripts) continue;

                                    var item = new ContentItem { Name = fileName, Path = file, IsFolder = false };
                                    if (isImage) item.Thumbnail = GetOrCreateThumbnail(file);
                                    else if (ext == ".cs")
                                    {
                                        string previewPath = file + ".preview.dat";
                                        if (!File.Exists(previewPath)) previewPath = Path.ChangeExtension(file, ".preview.dat");
                                        if (File.Exists(previewPath)) item.Thumbnail = GetOrCreateThumbnail(previewPath);
                                    }
                                    SetIconColor(item, ext, file);
                                    items.Add(item);
                                }
                            }
                        }
                    }
                    else
                    {
                        foreach (var dir in Directory.GetDirectories(path))
                        {
                            items.Add(CreateFolderItem(dir));
                        }
                        foreach (var file in Directory.GetFiles(path))
                        {
                            string ext = Path.GetExtension(file).ToLower();
                            if (IsBrowserListedFile(file, ext))
                            {
                                string fileName = Path.GetFileName(file);

                                    bool isImage = ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".tga";
                                    if (isImage && !_showImages) continue;
                                    if ((ext == ".fbx" || ext == ".obj" || ext == ".v3d") && !_showModels) continue;
                                    if (IsScriptExtension(ext) && !_showScripts) continue;

                                var item = new ContentItem { Name = fileName, Path = file, IsFolder = false };
                                if (isImage) item.Thumbnail = GetOrCreateThumbnail(file);
                                else if (ext == ".cs")
                                {
                                    string previewPath = file + ".preview.dat";
                                    if (!File.Exists(previewPath)) previewPath = Path.ChangeExtension(file, ".preview.dat");
                                    if (File.Exists(previewPath)) item.Thumbnail = GetOrCreateThumbnail(previewPath);
                                }
                                SetIconColor(item, ext, file);
                                items.Add(item);
                            }
                        }
                    }
                } catch (Exception ex) {
                    Console.WriteLine("[IContent] Refresh Task Error: " + ex.Message);
                    EngineJobProgress.Finish(jobId, failed: true, status: ex.Message);
                    lock (_refreshLock)
                    {
                        _pendingItems = items;
                    }
                    return;
                }

                EngineJobProgress.Finish(jobId, failed: false, status: "Done");
                lock (_refreshLock)
                {
                    _pendingItems = items;
                }
            });
        }

        private static ContentItem CreateFolderItem(string dir)
        {
            var (icons, summary) = ScanFolderTypes(dir);
            return new ContentItem
            {
                Name = Path.GetFileName(dir),
                Path = dir,
                IsFolder = true,
                FolderTypeIcons = icons,
                FolderTypeSummary = summary
            };
        }

        private static (List<Tex2D?> icons, List<string> summary) ScanFolderTypes(string dirPath)
        {
            try
            {
                long signature = GetFolderContentSignature(dirPath);
                lock (_folderTypeCache)
                {
                    if (_folderTypeCache.TryGetValue(dirPath, out var cached) && cached.ticks == signature)
                        return (cached.icons, cached.summary);
                }

                var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var file in Directory.EnumerateFiles(dirPath, "*", SearchOption.AllDirectories))
                {
                    if (ShouldSkipScanPath(file)) continue;

                    string? category = ContentBrowserIcons.CategoryForPath(file);
                    if (category == null) continue;
                    counts.TryGetValue(category, out int c);
                    counts[category] = c + 1;
                }

                var top = counts
                    .OrderByDescending(kv => kv.Value)
                    .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                    .Take(3)
                    .ToList();

                var icons = top.Select(kv => ContentBrowserIcons.GetIconForCategory(kv.Key)).ToList();
                var summary = top
                    .Select(kv => $"{kv.Value} {ContentBrowserIcons.LabelForCategory(kv.Key)}")
                    .ToList();

                lock (_folderTypeCache)
                    _folderTypeCache[dirPath] = (signature, icons, summary);

                return (icons, summary);
            }
            catch
            {
                return (new List<Tex2D?>(), new List<string>());
            }
        }

        private static bool ShouldSkipScanPath(string path)
        {
            string lower = path.Replace('\\', '/').ToLowerInvariant();
            return lower.Contains("/bin/") || lower.Contains("/obj/") ||
                   lower.Contains("/.git/") || lower.Contains("/.vs/");
        }

        /// <summary>
        /// Cheap cache-bust signature: folder mtime xor'd with the newest file mtime in the subtree.
        /// </summary>
        private static long GetFolderContentSignature(string dirPath)
        {
            long sig = 0;
            try
            {
                sig = new DirectoryInfo(dirPath).LastWriteTimeUtc.Ticks;
                long newest = 0;
                foreach (var file in Directory.EnumerateFiles(dirPath, "*", SearchOption.AllDirectories))
                {
                    if (ShouldSkipScanPath(file)) continue;
                    long t = File.GetLastWriteTimeUtc(file).Ticks;
                    if (t > newest) newest = t;
                }
                sig ^= newest;
            }
            catch { }
            return sig;
        }

        private Tex2D? GetOrCreateThumbnail(string originalPath)
        {
            try
            {
                FileInfo origInfo = new FileInfo(originalPath);
                long currentTicks = origInfo.LastWriteTimeUtc.Ticks;

                lock (_cacheLock)
                {
                    // 1. Check if we have it in memory already
                    if (_thumbnailCache.TryGetValue(originalPath, out var cachedTex))
                    {
                        if (_thumbIndex.TryGetValue(originalPath, out var indexInfo) && indexInfo.Ticks == currentTicks)
                        {
                            return cachedTex;
                        }
                    }

                    // 2. Check if we have a valid entry in the binary file
                    if (_thumbIndex.TryGetValue(originalPath, out var info) && info.Ticks == currentTicks)
                    {
                        try
                        {
                            using (var fs = new FileStream(_thumbDataPath, FileMode.Open, FileAccess.Read))
                            using (var reader = new BinaryReader(fs))
                            {
                                fs.Position = info.Offset;
                                reader.ReadString(); // Skip Path
                                reader.ReadInt64();  // Skip Ticks
                                int len = reader.ReadInt32();
                                byte[] pngData = reader.ReadBytes(len);

                                var tex = new Tex2D(pngData);
                                _thumbnailCache[originalPath] = tex;
                                return tex;
                            }
                        }
                        catch { /* Fallback to rebuild */ }
                    }

                    // 3. Rebuild/Create new thumbnail
                    using var mat = Cv2.ImRead(originalPath);
                    if (mat.Empty()) return null;

                    using var res = new Mat();
                    Cv2.Resize(mat, res, new Size(64, 64), 0, 0, InterpolationFlags.Area);
                    
                    byte[] encodedPng;
                    Cv2.ImEncode(".png", res, out encodedPng);

                    // Append to binary file (LocalAppData when installed; may fail if cache unavailable)
                    try
                    {
                        long appendOffset = 0;
                        using (var fs = new FileStream(_thumbDataPath, FileMode.Append, FileAccess.Write))
                        using (var writer = new BinaryWriter(fs))
                        {
                            appendOffset = fs.Length;
                            writer.Write(originalPath);
                            writer.Write(currentTicks);
                            writer.Write(encodedPng.Length);
                            writer.Write(encodedPng);
                        }

                        _thumbIndex[originalPath] = (appendOffset, currentTicks);
                    }
                    catch (Exception writeEx)
                    {
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[IContent] Thumbnail cache write skipped: {writeEx.Message}");
                    }

                    var newTex = new Tex2D(encodedPng);
                    _thumbnailCache[originalPath] = newTex;
                    return newTex;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[IContent] Thumbnail Error: " + ex.Message);
                return null;
            }
        }

        private static bool IsScriptExtension(string ext) =>
            ext is ".cs" or ".rl" or ".mod" or ".editormod";

        private static bool IsBrowserListedFile(string filePath, string ext) =>
            ContentBrowserFileTypes.IsListed(filePath)
            || IsScriptExtension(ext)
            || ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".tga"
            || ext == ".mp3" || ext == ".wav" || ext == ".pfx" || ext == ".event" || ext == ".conv"
            || ext == ".ui" || ext == ".obj" || ext == ".cine" || ext == ".fbx" || ext == ".v3d" || ext == ".scene"
            || ext == ".node" || ext == ".pk3" || ext == ".ttf" || ext == ".otf" || ext == ".hdr"
            || ext == ".lgraph" || ext == ".stm"
            || ext == ".mp4" || ext == ".mov" || ext == ".webm" || ext == ".mkv" || ext == ".avi" || ext == ".m4v" || ext == ".wmv"
            || ParticleFXNode.IsParticleFxPath(filePath);

        private void SetIconColor(ContentItem item, string ext, string? filePath = null)
        {
            string path = filePath ?? item.Path;
            var projectType = ContentBrowserFileTypes.MatchPath(path);
            if (projectType?.IconTint is Vector4 tint)
            {
                item.IconColor = tint;
                return;
            }

            if (ParticleFXNode.IsParticleFxPath(path))
                item.IconColor = new Vector4(0.35f, 0.85f, 0.95f, 1.0f); // Cyan for 3D particle FX
            else if (ext == ".cs") item.IconColor = new Vector4(0.2f, 0.6f, 0.2f, 1.0f); // Green for scripts
            else if (ext == ".rl" || ext == ".mod" || ext == ".editormod")
                item.IconColor = new Vector4(0.45f, 0.55f, 0.95f, 1.0f); // Blue for Resonance scripts
            else if (ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".tga") item.IconColor = new Vector4(0.6f, 0.2f, 0.6f, 1.0f); // Purple for images
            else if (ext == ".mp3" || ext == ".wav") item.IconColor = new Vector4(0.2f, 0.4f, 0.8f, 1.0f); // Blue for audio
            else if (ext == ".mp4" || ext == ".mov" || ext == ".webm" || ext == ".mkv" || ext == ".avi" || ext == ".m4v" || ext == ".wmv")
                item.IconColor = new Vector4(0.15f, 0.55f, 0.85f, 1.0f); // Blue-cyan for video
            else if (ext == ".pfx") item.IconColor = new Vector4(0.9f, 0.6f, 0.1f, 1.0f); // Orange for FX
            else if (ext == ".event") item.IconColor = new Vector4(0.2f, 0.8f, 0.8f, 1.0f); // Cyan for Events
            else if (ext == ".conv") item.IconColor = new Vector4(0.8f, 0.2f, 0.4f, 1.0f); // Pink for Conversations
            else if (ext == ".ui") item.IconColor = new Vector4(0.45f, 0.75f, 0.45f, 1.0f); // Green for UI layouts
            else if (ext == ".obj" || ext == ".fbx" || ext == ".v3d") item.IconColor = new Vector4(0.8f, 0.8f, 0.2f, 1.0f); // Yellow for Objects
            else if (ext == ".cine") item.IconColor = new Vector4(1.0f, 0.7f, 0.2f, 1.0f); // Gold for Cinematics
            else if (ext == ".lgraph") item.IconColor = new Vector4(0.55f, 0.45f, 0.90f, 1.0f); // Violet for logic graphs
            else if (ext == ".stm") item.IconColor = new Vector4(0.35f, 0.75f, 0.55f, 1.0f); // Green for state machines
            else if (ext == ".scene") item.IconColor = new Vector4(0.3f, 0.7f, 0.9f, 1.0f); // Light blue for Scenes
            else if (ext == ".node") item.IconColor = new Vector4(0.55f, 0.75f, 0.95f, 1.0f); // Soft blue for saved nodes
            else if (ext == ".hdr") item.IconColor = new Vector4(0.95f, 0.55f, 0.2f, 1.0f); // Warm orange for HDR skyboxes
            else if (ext == ".pk3") item.IconColor = new Vector4(0.9f, 0.2f, 0.2f, 1.0f); // Red for maps
            else if (ext == ".ttf" || ext == ".otf") item.IconColor = new Vector4(0.85f, 0.75f, 0.35f, 1.0f); // Warm gold for fonts
        }

        private void SyncTypeChips()
        {
            _btnFilter.IsSelected = _showImages;
            _chipModels.IsSelected = _showModels;
            _chipScripts.IsSelected = _showScripts;
        }

        private void OpenFilterDropdown(IButton button)
        {
            Matrix4 worldM = button.GetWorldMatrix();
            Vector4 localOffset = new Vector4(0, button.Size.Y + 2, 0, 1);
            Vector4 screenPos4 = localOffset * worldM;
            
            float invW = 1.0f / (screenPos4.W != 0 ? screenPos4.W : 1.0f);
            Vector2 finalPos = new Vector2(screenPos4.X * invW, screenPos4.Y * invW);

            var dropdown = new Dropdown
            {
                Position = finalPos,
                Size = new Vector2(130, 0)
            };

            dropdown.Items.Add((_showImages ? "[x] " : "[ ] ") + Loc.T("Images"));
            dropdown.Items.Add((_showModels ? "[x] " : "[ ] ") + Loc.T("3D Models"));
            dropdown.Items.Add((_showScripts ? "[x] " : "[ ] ") + Loc.T("Scripts"));

            dropdown.OnItemSelected = (idx) =>
            {
                if (idx == 0) _showImages = !_showImages;
                else if (idx == 1) _showModels = !_showModels;
                else if (idx == 2) _showScripts = !_showScripts;

                Refresh();
            };

            OwnerUI?.AddOverlay(dropdown);
        }
    }

    /// <summary>
    /// Project-rooted folder-only tree for the Content Browser. Cannot navigate above the project path.
    /// </summary>
    public sealed class ContentFolderTreeProvider : ITreeProvider<DirectoryInfo>
    {
        private readonly HashSet<string> _expandedPaths = new(StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> SkipFolderNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "bin", "obj", ".git", ".vs", ".svn", ".hg", "node_modules", "temp"
        };

        public string GetLabel(DirectoryInfo item)
        {
            if (item == null) return "";
            string projectRoot = NormalizeDir(ProjectInfo.CurrentProjectPath);
            if (!string.IsNullOrEmpty(projectRoot)
                && string.Equals(NormalizeDir(item.FullName), projectRoot, StringComparison.OrdinalIgnoreCase))
            {
                return item.Name; // project folder name (e.g. MyProject)
            }
            return item.Name;
        }

        private readonly List<DirectoryInfo[]> _childCacheValues = new();
        private readonly Dictionary<string, int> _childCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, bool> _hasChildCache = new(StringComparer.OrdinalIgnoreCase);

        public void Invalidate()
        {
            _childCache.Clear();
            _childCacheValues.Clear();
            _hasChildCache.Clear();
        }

        public IEnumerable<DirectoryInfo> GetChildren(DirectoryInfo item)
        {
            if (item == null || !item.Exists)
                return Enumerable.Empty<DirectoryInfo>();

            string key = NormalizeDir(item.FullName);
            if (_childCache.TryGetValue(key, out int index))
                return _childCacheValues[index];

            DirectoryInfo[] list;
            try
            {
                list = item.EnumerateDirectories()
                    .Where(d => !SkipFolderNames.Contains(d.Name) && !d.Attributes.HasFlag(FileAttributes.Hidden))
                    .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            catch
            {
                list = Array.Empty<DirectoryInfo>();
            }

            _childCache[key] = _childCacheValues.Count;
            _childCacheValues.Add(list);
            _hasChildCache[key] = list.Length > 0;
            return list;
        }

        public bool IsExpanded(DirectoryInfo item) =>
            item != null && _expandedPaths.Contains(NormalizeDir(item.FullName));

        public void SetExpanded(DirectoryInfo item, bool expanded)
        {
            if (item == null) return;
            string key = NormalizeDir(item.FullName);
            if (expanded) _expandedPaths.Add(key);
            else _expandedPaths.Remove(key);
        }

        public bool HasChildren(DirectoryInfo item)
        {
            if (item == null || !item.Exists) return false;
            string key = NormalizeDir(item.FullName);
            if (_hasChildCache.TryGetValue(key, out bool cached))
                return cached;
            bool any = GetChildren(item).Any();
            _hasChildCache[key] = any;
            return any;
        }

        public Tex2D? GetIcon(DirectoryInfo item) => ProceduralIcons.Folder;

        private static string NormalizeDir(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try
            {
                return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
        }
    }
}
