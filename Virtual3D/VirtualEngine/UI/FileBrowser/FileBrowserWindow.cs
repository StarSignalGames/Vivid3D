using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using GfxKeys = OpenTK.Windowing.GraphicsLibraryFramework.Keys;
using Virtual3D.Draw;
using Virtual3D.Input;
using Virtual3D.UI;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.UI
{
    public sealed class FileBrowserWindow : IWindow
    {
        private const float SidebarWidth = 196f;
        private const float BottomPanelHeight = 120f;
        private const float BodyPanelGap = 6f;
        private const float FileNameLabelWidth = 88f;
        private const float FileNameLabelGap = 8f;
        private const float BottomContentPadLeft = 12f;
        private const float BottomActionsRightInset = 8f;
        private const float ContentPadH = 12f;
        private const float ContentPadV = 10f;
        private const float RowHeight = 28f;
        private const float PanelInset = 1f;

        private readonly FileBrowserOptions _options;
        private readonly Action<string?> _onComplete;
        private readonly IVBox _root;
        private readonly FolderBrowserInsetPanel _navPanel;
        private readonly PathBrowserToolBar _navBar;
        private readonly BrowserChipsBar _chips;
        private readonly IButton _btnUp;
        private readonly IButton _btnRefresh;
        private readonly TextInput _pathInput;
        private readonly IHBox _bodyRow;
        private readonly FolderBrowserInsetPanel _sidebarPanel;
        private readonly IScrollContainer _sidebarScroll;
        private readonly FolderBrowserSidebarView _sidebar;
        private readonly UIControl _filePanel;
        private readonly FileBrowserListView _fileList;
        private readonly FolderBrowserInsetPanel _bottomPanel;
        private readonly IVBox _bottomContent;
        private readonly IHBox _fileNameRow;
        private readonly UIControl _fileNameAlignSpacer;
        private readonly FolderBrowserCaptionLabel _fileNameLabel;
        private readonly TextInput _fileNameInput;
        private readonly FolderBrowserCaptionLabel _hintLabel;
        private readonly FolderBrowserCaptionLabel _statusLabel;
        private readonly IHBox _actionsRow;
        private readonly IButton _cancelBtn;
        private readonly IButton _selectBtn;

        private string _currentPath = "";
        private string? _selectedFilePath;
        private string? _returnPath;
        private bool _closed;

        public FileBrowserWindow(FileBrowserOptions options, Action<string?> onComplete)
        {
            _options = options;
            _onComplete = onComplete;

            Title = options.Title;
            Size = new Vector2(720, 584);
            ShowTitleBar = true;
            IsDraggable = true;
            IsResizable = true;
            ShowCloseButton = true;
            ShowMaximizeButton = false;
            ShowMinimizeButton = false;
            GlassTitleBar = true;
            GlassContent = true;
            ShowShadow = true;
            CanBeOSWindow = true;
            StayOnTop = true;
            DragsOSWindow = false;
            DisableScrollbar = true;
            Icon = options.Mode == FileBrowserMode.Save ? ProceduralIcons.Save : ProceduralIcons.Load;

            OnClose = () => Close(null);

            _root = new IVBox
            {
                Padding = new Vector4(ContentPadH, ContentPadV, ContentPadH, ContentPadV),
                Interval = 6f,
                AutoSizeChildren = false
            };

            _navPanel = new FolderBrowserInsetPanel
            {
                Size = new Vector2(680, PathBrowserToolBar.BarHeight + PanelInset * 2f)
            };
            _navBar = new PathBrowserToolBar
            {
                Position = new Vector2(PanelInset, PanelInset),
                Size = new Vector2(676, PathBrowserToolBar.BarHeight)
            };

            _btnUp = new IButton
            {
                Icon = ProceduralIcons.FolderBack32,
                IconOnly = true,
                UseIconButtonStyle = true,
                Size = new Vector2(PathBrowserToolBar.ButtonSize, PathBrowserToolBar.ButtonSize),
                Tooltip = "Up"
            };
            _btnUp.OnClick = GoUp;
            _navBar.AddTool(_btnUp);

            _btnRefresh = new IButton
            {
                Icon = ProceduralIcons.Refresh128,
                IconOnly = true,
                UseIconButtonStyle = true,
                Size = new Vector2(PathBrowserToolBar.ButtonSize, PathBrowserToolBar.ButtonSize),
                Tooltip = "Refresh"
            };
            _btnRefresh.OnClick = RefreshListing;
            _navBar.AddTool(_btnRefresh);

            _pathInput = new TextInput
            {
                Placeholder = "Path…",
                Size = new Vector2(520, 28),
                TextScale = 0.72f
            };
            _pathInput.OnEnter = NavigateFromPathBar;
            _navBar.AddTool(_pathInput);

            _navPanel.AddChild(_navBar);
            _root.AddChild(_navPanel);

            _chips = new BrowserChipsBar(NavigateTo);
            _root.AddChild(_chips.Panel);

            _bodyRow = new IHBox
            {
                Interval = BodyPanelGap,
                AutoSizeChildren = false,
                Size = new Vector2(680, 360)
            };

            _sidebarPanel = new FolderBrowserInsetPanel { Size = new Vector2(SidebarWidth, 360) };
            _sidebarScroll = new IScrollContainer { Size = new Vector2(SidebarWidth - PanelInset * 2f, 360 - PanelInset * 2f) };
            _sidebar = new FolderBrowserSidebarView { Size = new Vector2(SidebarWidth - PanelInset * 2f - 4f, 200f) };
            _sidebar.OnLocationActivated = NavigateTo;
            _sidebarScroll.SetContent(_sidebar);
            _sidebarPanel.AddChild(_sidebarScroll);
            _bodyRow.AddChild(_sidebarPanel);

            _filePanel = new UIControl
            {
                Size = new Vector2(484, 360),
                AcceptsChildren = true,
                CanBeEdited = false
            };
            _fileList = new FileBrowserListView
            {
                RowHeight = RowHeight,
                Position = Vector2.Zero,
                Size = new Vector2(484, 360)
            };
            _fileList.OnFolderActivated = NavigateTo;
            _fileList.OnFolderContextMenu = (path, screenPos) =>
                _chips.ShowFolderContextMenu(path, screenPos, OwnerUI);
            _fileList.OnFileSelected = SelectFile;
            _fileList.OnFileActivated = entry =>
            {
                SelectFile(entry);
                ConfirmSelection();
            };
            _filePanel.AddChild(_fileList);
            _bodyRow.AddChild(_filePanel);

            _root.AddChild(_bodyRow);

            _bottomPanel = new FolderBrowserInsetPanel { Size = new Vector2(680, BottomPanelHeight) };
            _bottomContent = new IVBox
            {
                Padding = new Vector4(BottomContentPadLeft, 22, BottomContentPadLeft, 10),
                Interval = 6f,
                AutoSizeChildren = false,
                Size = new Vector2(676, BottomPanelHeight - 2f)
            };

            _fileNameRow = new IHBox
            {
                Interval = FileNameLabelGap,
                AutoSizeChildren = false,
                Size = new Vector2(640, 30),
                VerticalAlignment = VAlignment.Center
            };

            _fileNameAlignSpacer = new UIControl { Size = new Vector2(74, 1), CanBeEdited = false };
            _fileNameRow.AddChild(_fileNameAlignSpacer);

            _fileNameLabel = new FolderBrowserCaptionLabel(
                () => ("File name", GameUI.CurrentTheme.TextColor * new Vector4(1f, 1f, 1f, 0.55f)),
                0.62f)
            {
                Size = new Vector2(FileNameLabelWidth, 30),
                VerticalCenterInBounds = true
            };
            _fileNameRow.AddChild(_fileNameLabel);

            _fileNameInput = new TextInput
            {
                Size = new Vector2(440, 30),
                TextScale = 0.68f,
                CanFocus = true,
                Placeholder = "Enter file name…"
            };
            _fileNameInput.OnValueChanged = _ => UpdateStatus();
            _fileNameRow.AddChild(_fileNameInput);
            _bottomContent.AddChild(_fileNameRow);

            _bottomContent.AddChild(new UIControl { Size = new Vector2(1, 8), CanBeEdited = false });

            _actionsRow = new IHBox
            {
                Interval = 12f,
                AutoSizeChildren = false,
                Size = new Vector2(640, 38),
                VerticalAlignment = VAlignment.Center
            };

            var statusColumn = new IVBox
            {
                Interval = 3f,
                AutoSizeChildren = false,
                Size = new Vector2(380, 38)
            };

            string hintText = string.IsNullOrWhiteSpace(_options.Description)
                ? (_options.Mode == FileBrowserMode.Save
                    ? "Browse to a folder, enter a file name, then save."
                    : "Browse to a file, or pick one from the list.")
                : _options.Description;

            _hintLabel = new FolderBrowserCaptionLabel(
                () => (hintText, GameUI.CurrentTheme.TextColor * new Vector4(1f, 1f, 1f, 0.5f)),
                0.64f,
                new Vector2(0, 2))
            {
                Size = new Vector2(380, 14)
            };
            statusColumn.AddChild(_hintLabel);

            _statusLabel = new FolderBrowserCaptionLabel(
                () => (_statusText, _statusColor),
                0.68f,
                new Vector2(0, 2))
            {
                Size = new Vector2(380, 16)
            };
            statusColumn.AddChild(_statusLabel);
            _actionsRow.AddChild(statusColumn);

            _actionsRow.AddChild(new UIControl { Size = new Vector2(1, 1), CanBeEdited = false });

            _cancelBtn = new IButton
            {
                Text = _options.CancelButtonText,
                Size = new Vector2(100, 32),
                TextScale = 0.82f
            };
            _cancelBtn.OnClick = () => Close(null);
            _actionsRow.AddChild(_cancelBtn);

            _selectBtn = new IButton
            {
                Text = _options.SelectButtonText,
                Size = new Vector2(128, 32),
                TextScale = 0.82f
            };
            _selectBtn.OnClick = ConfirmSelection;
            _actionsRow.AddChild(_selectBtn);

            _bottomContent.AddChild(_actionsRow);
            _bottomPanel.AddChild(_bottomContent);
            _root.AddChild(_bottomPanel);

            AddChild(_root);

            _root.OnUpdateAction = LayoutContent;

            if (!string.IsNullOrWhiteSpace(_options.InitialFileName))
                _fileNameInput.Text = _options.InitialFileName;

            string start = ResolveInitialDirectory(_options.InitialDirectory);
            BuildSidebar();
            _chips.Rebuild();
            NavigateTo(start);

            if (!string.IsNullOrWhiteSpace(_options.InitialFileName))
            {
                string candidate = Path.Combine(_currentPath, Path.GetFileName(_options.InitialFileName));
                if (File.Exists(candidate))
                {
                    _selectedFilePath = candidate;
                    _fileList.SelectedFilePath = candidate;
                    _fileNameInput.Text = Path.GetFileName(candidate);
                    UpdateStatus();
                }
            }
        }

        private static string ResolveInitialDirectory(string? initial)
        {
            if (!string.IsNullOrWhiteSpace(initial))
            {
                string expanded = Environment.ExpandEnvironmentVariables(initial.Trim());
                if (File.Exists(expanded))
                {
                    string? dir = Path.GetDirectoryName(expanded);
                    if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                        return Path.GetFullPath(dir);
                }

                if (Directory.Exists(expanded))
                    return Path.GetFullPath(expanded);
            }

            if (!string.IsNullOrWhiteSpace(Virtual3D.Core.ProjectInfo.CurrentProjectPath)
                && Directory.Exists(Virtual3D.Core.ProjectInfo.CurrentProjectPath))
            {
                return Path.GetFullPath(Virtual3D.Core.ProjectInfo.CurrentProjectPath);
            }

            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (Directory.Exists(desktop))
                return desktop;

            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.IsReady && drive.DriveType == DriveType.Fixed)
                    return drive.RootDirectory.FullName;
            }

            return @"C:\";
        }

        private void LayoutContent(FrameEventArgs args)
        {
            float contentW = Math.Max(320f, Size.X - 2f);
            float h = Math.Max(240f, Size.Y - GetContentOffset() - ContentPadV);

            _root.Size = new Vector2(contentW, h);

            float innerW = contentW - ContentPadH * 2f;
            float navBlockH = PathBrowserToolBar.BarHeight + PanelInset * 2f;
            float chipsBlockH = _chips.IsVisible ? BrowserChipsBar.BarHeight + BrowserChipsBar.PanelInset * 2f : 0f;
            int contentGaps = _chips.IsVisible ? 3 : 2;
            float bodyH = Math.Max(
                120f,
                h - navBlockH - chipsBlockH - BottomPanelHeight
                - _root.Padding.Y - _root.Padding.W - _root.Interval * contentGaps);

            _navPanel.Size = new Vector2(innerW, navBlockH);
            _navBar.Size = new Vector2(innerW - PanelInset * 2f, PathBrowserToolBar.BarHeight);
            _navBar.Position = new Vector2(PanelInset, PanelInset);
            _pathInput.Size = new Vector2(
                Math.Max(160f, _navBar.Size.X - PathBrowserToolBar.PathFieldReserve),
                28);

            _chips.Layout(innerW);

            float fileW = Math.Max(200f, innerW - SidebarWidth - BodyPanelGap);
            _bodyRow.Size = new Vector2(innerW, bodyH);

            _sidebarPanel.Size = new Vector2(SidebarWidth, bodyH);
            _sidebarScroll.Size = new Vector2(SidebarWidth - PanelInset * 2f, bodyH - PanelInset * 2f);
            _sidebarScroll.Position = new Vector2(PanelInset, PanelInset);
            _sidebar.Width = _sidebarScroll.Size.X - _sidebarScroll.ScrollbarGutterWidth;
            _sidebar.Size = new Vector2(_sidebar.Width, _sidebar.GetContentHeight());

            _filePanel.Size = new Vector2(fileW, bodyH);
            _fileList.SetViewportSize(new Vector2(fileW, bodyH));
            _fileList.Position = Vector2.Zero;

            float bottomInnerW = innerW - 2f - BottomContentPadLeft * 2f;
            float fileAlignX = SidebarWidth + BodyPanelGap - BottomContentPadLeft;

            _bottomPanel.Size = new Vector2(innerW, BottomPanelHeight);
            _bottomContent.Size = new Vector2(innerW - 2f, BottomPanelHeight - 2f);

            _fileNameRow.Size = new Vector2(bottomInnerW, 30);
            float spacerW = Math.Max(0f, fileAlignX - FileNameLabelWidth - FileNameLabelGap);
            _fileNameAlignSpacer.Size = new Vector2(spacerW, 1);
            _fileNameLabel.Size = new Vector2(FileNameLabelWidth, 30);
            _fileNameInput.Size = new Vector2(Math.Max(120f, bottomInnerW - spacerW - FileNameLabelWidth - FileNameLabelGap), 30);

            _actionsRow.Size = new Vector2(bottomInnerW, 38);
            if (_actionsRow.Children.Count > 0 && _actionsRow.Children[0] is IVBox col)
                col.Size = new Vector2(Math.Max(160f, bottomInnerW - 250f - BottomActionsRightInset), 38);
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);

            if (_closed) return;

            if (GameInput.IsKeyPressed(GfxKeys.Escape))
                Close(null);
            else if (GameInput.IsKeyPressed(GfxKeys.Enter) && !GameUI.FocusedControlIsTextInput())
                ConfirmSelection();
        }

        public override bool ProcessInput(bool inputConsumed = false)
        {
            if (!_closed && IsVisible && IsEnabled && !inputConsumed)
            {
                if (GameInput.IsButtonPressed((int)MouseButton.Button4))
                {
                    GoBack();
                    return true;
                }

                if (GameInput.IsButtonPressed((int)MouseButton.Button5))
                {
                    GoForward();
                    return true;
                }
            }

            return base.ProcessInput(inputConsumed);
        }

        public override bool OnMouseWheel(Vector2 scroll)
        {
            // Wheel over the dialog should move the file list, even if the pointer
            // is on empty padding / the panel chrome rather than a row.
            if (_fileList.ApplyMouseWheel(scroll))
                return true;
            return base.OnMouseWheel(scroll);
        }

        private void BuildSidebar()
        {
            var items = new List<FolderBrowserSidebarItem>();

            items.Add(FolderBrowserSidebarItem.Header("Quick access"));
            items.Add(FolderBrowserSidebarItem.Link("Desktop",
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)));
            items.Add(FolderBrowserSidebarItem.Link("Documents",
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)));
            items.Add(FolderBrowserSidebarItem.Link("Profile",
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));

            if (!string.IsNullOrWhiteSpace(Virtual3D.Core.ProjectInfo.CurrentProjectPath)
                && Directory.Exists(Virtual3D.Core.ProjectInfo.CurrentProjectPath))
            {
                items.Add(FolderBrowserSidebarItem.Link("Current project",
                    Virtual3D.Core.ProjectInfo.CurrentProjectPath));
            }

            items.Add(FolderBrowserSidebarItem.Header("This PC"));
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady).OrderBy(d => d.Name))
            {
                string label = drive.VolumeLabel.Length > 0
                    ? $"{drive.Name.TrimEnd('\\')} ({drive.VolumeLabel})"
                    : drive.Name.TrimEnd('\\');
                items.Add(FolderBrowserSidebarItem.Link(label, drive.RootDirectory.FullName));
            }

            _sidebar.SetItems(items);
        }

        private void GoBack()
        {
            if (string.IsNullOrEmpty(_currentPath)) return;
            var parent = Directory.GetParent(_currentPath);
            if (parent == null) return;

            _returnPath = _currentPath;
            ApplyFolderPath(parent.FullName);
        }

        private void GoForward()
        {
            if (string.IsNullOrWhiteSpace(_returnPath) || !Directory.Exists(_returnPath))
                return;

            string dest = _returnPath;
            _returnPath = null;
            ApplyFolderPath(dest);
        }

        private void GoUp() => GoBack();

        private void NavigateFromPathBar(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            string expanded = Environment.ExpandEnvironmentVariables(text.Trim());
            if (Directory.Exists(expanded))
                NavigateTo(expanded);
            else
                _pathInput.Text = _currentPath;
        }

        private void NavigateTo(string path)
        {
            _returnPath = null;
            ApplyFolderPath(path);
        }

        private void ApplyFolderPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                return;

            _currentPath = Path.GetFullPath(path);
            _pathInput.Text = _currentPath;
            _selectedFilePath = null;
            _fileList.SelectedFilePath = null;
            RefreshListing();
            UpdateSidebarSelection();
            UpdateStatus();
        }

        private void SelectFile(FileBrowserEntry entry)
        {
            _selectedFilePath = entry.Path;
            _fileNameInput.Text = entry.Name;
            _fileList.SelectedFilePath = entry.Path;
            UpdateStatus();
        }

        private void RefreshListing()
        {
            var entries = new List<FileBrowserEntry>();
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(_currentPath))
                {
                    try
                    {
                        var info = new DirectoryInfo(dir);
                        if ((info.Attributes & FileAttributes.Hidden) != 0)
                            continue;
                        if ((info.Attributes & FileAttributes.System) != 0)
                            continue;

                        entries.Add(new FileBrowserEntry
                        {
                            Name = info.Name,
                            Path = info.FullName,
                            IsDirectory = true
                        });
                    }
                    catch
                    {
                        // Skip inaccessible directories.
                    }
                }

                foreach (var file in Directory.EnumerateFiles(_currentPath))
                {
                    try
                    {
                        var info = new FileInfo(file);
                        if ((info.Attributes & FileAttributes.Hidden) != 0)
                            continue;
                        if ((info.Attributes & FileAttributes.System) != 0)
                            continue;
                        if (!FileBrowserFilters.Matches(info.Name, _options.Filter))
                            continue;

                        entries.Add(new FileBrowserEntry
                        {
                            Name = info.Name,
                            Path = info.FullName,
                            IsDirectory = false
                        });
                    }
                    catch
                    {
                        // Skip inaccessible files.
                    }
                }
            }
            catch
            {
                entries.Clear();
            }

            entries.Sort(FileBrowserEntry.Compare);
            _fileList.SetEntries(entries);
            UpdateStatus();
        }

        private void UpdateSidebarSelection()
        {
            _sidebar.SelectedPath = _currentPath;
        }

        private string _statusText = "";
        private Vector4 _statusColor = Vector4.One;

        private void UpdateStatus()
        {
            string filterLabel = $"{_options.FilterDisplayName} ({_options.Filter})";
            string? selectedPath = TryBuildSelectedPath(requireExisting: false);

            if (_options.Mode == FileBrowserMode.Open)
            {
                if (!string.IsNullOrWhiteSpace(selectedPath) && File.Exists(selectedPath))
                {
                    _statusText = $"Ready to open: {Path.GetFileName(selectedPath)}";
                    _statusColor = new Vector4(0.45f, 0.85f, 0.55f, 1f);
                    _selectBtn.IsEnabled = true;
                }
                else
                {
                    _statusText = $"Showing {filterLabel}";
                    _statusColor = GameUI.CurrentTheme.TextColor * new Vector4(1f, 1f, 1f, 0.65f);
                    _selectBtn.IsEnabled = false;
                }
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(selectedPath))
                {
                    bool exists = File.Exists(selectedPath);
                    _statusText = exists
                        ? $"Will overwrite: {Path.GetFileName(selectedPath)}"
                        : $"Save as: {Path.GetFileName(selectedPath)}";
                    _statusColor = exists
                        ? new Vector4(0.95f, 0.75f, 0.35f, 1f)
                        : new Vector4(0.45f, 0.85f, 0.55f, 1f);
                    _selectBtn.IsEnabled = true;
                }
                else
                {
                    _statusText = $"Showing {filterLabel}";
                    _statusColor = GameUI.CurrentTheme.TextColor * new Vector4(1f, 1f, 1f, 0.65f);
                    _selectBtn.IsEnabled = false;
                }
            }
        }

        private void ConfirmSelection()
        {
            string? path = TryBuildSelectedPath(requireExisting: _options.Mode == FileBrowserMode.Open);
            if (string.IsNullOrWhiteSpace(path))
                return;

            if (_options.Mode == FileBrowserMode.Open && !File.Exists(path))
                return;

            Close(path);
        }

        private string? TryBuildSelectedPath(bool requireExisting)
        {
            string raw = _fileNameInput.Text.Trim();
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            string fileName = Path.GetFileName(raw);
            if (string.IsNullOrWhiteSpace(fileName))
                return null;

            foreach (char c in Path.GetInvalidFileNameChars())
                fileName = fileName.Replace(c.ToString(), "");

            if (string.IsNullOrWhiteSpace(fileName))
                return null;

            fileName = FileBrowserFilters.EnsureExtension(fileName, _options.Filter);
            string fullPath = Path.Combine(_currentPath, fileName);

            if (requireExisting && !File.Exists(fullPath))
                return null;

            return fullPath;
        }

        private void Close(string? result)
        {
            if (_closed) return;
            _closed = true;

            IsVisible = false;
            IsEnabled = false;
            OwnerUI?.RemoveControl(this);
            _onComplete(result);
        }
    }

    internal sealed class FileBrowserEntry
    {
        public string Name { get; set; } = "";
        public string Path { get; set; } = "";
        public bool IsDirectory { get; set; }

        public static int Compare(FileBrowserEntry a, FileBrowserEntry b)
        {
            if (a.IsDirectory != b.IsDirectory)
                return a.IsDirectory ? -1 : 1;

            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        }
    }

    internal static class FileBrowserFilters
    {
        public static bool Matches(string fileName, string filter)
        {
            if (string.IsNullOrWhiteSpace(filter) || filter == "*.*")
                return true;

            foreach (string part in filter.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (part.Equals("*.*", StringComparison.OrdinalIgnoreCase))
                    return true;

                if (part.StartsWith("*.", StringComparison.Ordinal))
                {
                    string ext = part[1..];
                    if (fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                else if (string.Equals(fileName, part, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        public static string EnsureExtension(string fileName, string filter)
        {
            // Keep any extension already listed in the filter (e.g. *.docx;*.txt).
            foreach (string part in filter.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!part.StartsWith("*.", StringComparison.Ordinal))
                    continue;

                string allowed = part[1..];
                if (fileName.EndsWith(allowed, StringComparison.OrdinalIgnoreCase))
                    return fileName;
            }

            string? ext = GetPrimaryExtension(filter);
            if (string.IsNullOrEmpty(ext))
                return fileName;

            return fileName + ext;
        }

        public static string? GetPrimaryExtension(string filter)
        {
            foreach (string part in filter.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (part.StartsWith("*.", StringComparison.Ordinal))
                    return part[1..];
            }

            return null;
        }
    }

    internal sealed class FileBrowserListView : UIControl
    {
        private const float ScrollSpeed = 48f;
        public const float ScrollbarGutter = IVerticalScroller.GutterWidth + IVerticalScroller.RightInset;

        private readonly List<FileBrowserEntry> _entries = new();
        private readonly IVerticalScroller _scroller;
        private float _scrollY;
        private bool _syncingScroller;
        private float _cachedViewportH = -1f;
        private int _cachedEntryCount = -1;

        public float RowHeight { get; set; } = 28f;
        public float ContentWidth { get; private set; }
        public string? SelectedFilePath { get; set; }
        public Action<string>? OnFolderActivated { get; set; }
        /// <summary>Right-click on a listed folder (path, screen position).</summary>
        public Action<string, Vector2>? OnFolderContextMenu { get; set; }
        public Action<FileBrowserEntry>? OnFileSelected { get; set; }
        /// <summary>Double-click on a listed file (already filter-compatible).</summary>
        public Action<FileBrowserEntry>? OnFileActivated { get; set; }

        private int _hoverIndex = -1;

        public FileBrowserListView()
        {
            ClipsContent = false;
            AcceptsChildren = true;
            CanBeEdited = false;

            _scroller = new IVerticalScroller
            {
                IsInternal = true,
                Size = new Vector2(IVerticalScroller.GutterWidth, 100)
            };
            _scroller.OnValueChanged = OnScrollerValueChanged;
            AddChild(_scroller);
        }

        public void SetViewportSize(Vector2 viewport)
        {
            if (Math.Abs(Size.X - viewport.X) < 0.5f
                && Math.Abs(Size.Y - viewport.Y) < 0.5f
                && Math.Abs(ContentWidth - (viewport.X - ScrollbarGutter)) < 0.5f)
            {
                return;
            }

            Size = viewport;
            ContentWidth = Math.Max(1f, viewport.X - ScrollbarGutter);
            UpdateScrollerIfNeeded(force: true);
        }

        public void SetEntries(IReadOnlyList<FileBrowserEntry> entries)
        {
            _entries.Clear();
            _entries.AddRange(entries);
            _scrollY = 0f;
            _hoverIndex = -1;
            UpdateScrollerIfNeeded(force: true);
        }

        private float ContentHeight =>
            _entries.Count == 0 ? RowHeight + 8f : _entries.Count * RowHeight + 4f;

        private float MaxScroll => Math.Max(0f, ContentHeight - Size.Y);

        private void ScrollBy(float deltaPixels)
        {
            float max = MaxScroll;
            if (max <= 0f) return;

            float next = Math.Clamp(_scrollY + deltaPixels, 0f, max);
            if (Math.Abs(next - _scrollY) < 0.001f) return;

            _scrollY = next;
            SyncScrollerFromScroll();
            _hoverIndex = HitRow(LocalMouseHit);
        }

        private void OnScrollerValueChanged(float value)
        {
            if (_syncingScroller) return;

            float max = MaxScroll;
            _scrollY = max > 0f ? value * max : 0f;
            _hoverIndex = HitRow(LocalMouseHit);
        }

        private void SyncScrollerFromScroll()
        {
            float max = MaxScroll;
            _syncingScroller = true;
            _scroller.Value = max > 0f ? _scrollY / max : 0f;
            _syncingScroller = false;
        }

        private void UpdateScrollerIfNeeded(bool force = false)
        {
            if (!force
                && Math.Abs(Size.Y - _cachedViewportH) < 0.5f
                && _entries.Count == _cachedEntryCount)
            {
                return;
            }

            _cachedViewportH = Size.Y;
            _cachedEntryCount = _entries.Count;

            float max = MaxScroll;
            bool show = max > 0.5f;

            _scroller.IsVisible = show;
            _scroller.IsEnabled = show;
            _scroller.Position = new Vector2(
                Size.X - IVerticalScroller.GutterWidth - IVerticalScroller.RightInset, 2);
            _scroller.Size = new Vector2(IVerticalScroller.GutterWidth, Math.Max(0f, Size.Y - 4));

            if (show)
            {
                _scroller.ThumbSize = Math.Max(24f, Size.Y * (Size.Y / ContentHeight));
                _scrollY = Math.Clamp(_scrollY, 0f, max);
            }
            else
            {
                _scroller.ThumbSize = Size.Y;
                _scrollY = 0f;
            }

            SyncScrollerFromScroll();
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            UpdateScrollerIfNeeded();
        }

        /// <summary>
        /// Scroll the file list by mouse wheel. Does not require a second hit-test —
        /// callers already decided this list (or its window) should receive the wheel.
        /// </summary>
        internal bool ApplyMouseWheel(Vector2 scroll)
        {
            if (MouseWheelConsumed || MaxScroll <= 0.5f)
                return false;

            float dy = scroll.Y;
            if (Math.Abs(dy) < 0.0001f)
                dy = scroll.X;
            if (Math.Abs(dy) < 0.0001f)
                return false;

            _scroller.NotifyWheelActivity();
            ScrollBy(-dy * ScrollSpeed);
            MouseWheelConsumed = true;
            return true;
        }

        public override bool OnMouseWheel(Vector2 scroll)
        {
            return ApplyMouseWheel(scroll);
        }

        private int HitRow(Vector2 local)
        {
            if (local.X >= ContentWidth || local.Y < 0f)
                return -1;

            float contentY = local.Y + _scrollY;
            if (contentY < 2f)
                return -1;

            int index = (int)((contentY - 2f) / RowHeight);
            if (index < 0 || index >= _entries.Count)
                return -1;

            return index;
        }

        public override void OnMouseMove(Vector2 position)
        {
            base.OnMouseMove(position);
            _hoverIndex = HitRow(LocalMouseHit);
        }

        public override void OnMouseLeave()
        {
            base.OnMouseLeave();
            _hoverIndex = -1;
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (LocalMouseHit.X >= ContentWidth) return;

            int hit = HitRow(LocalMouseHit);
            if (hit < 0) return;

            var entry = _entries[hit];
            if (button == MouseButton.Right)
            {
                if (entry.IsDirectory)
                {
                    Vector2 screen = GetAbsolutePosition() + LocalMouseHit;
                    OnFolderContextMenu?.Invoke(entry.Path, screen);
                }
                return;
            }

            if (button != MouseButton.Left) return;

            if (!entry.IsDirectory)
                OnFileSelected?.Invoke(entry);
        }

        public override void OnDoubleClick(MouseButton button)
        {
            base.OnDoubleClick(button);
            if (button != MouseButton.Left) return;
            if (LocalMouseHit.X >= ContentWidth) return;

            int hit = HitRow(LocalMouseHit);
            if (hit < 0) return;

            var entry = _entries[hit];
            if (entry.IsDirectory)
                OnFolderActivated?.Invoke(entry.Path);
            else
                OnFileActivated?.Invoke(entry);
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            float radius = theme.ButtonCornerRadius;
            float inset = Math.Max(1f, radius);
            Vector4 borderColor = theme.InputBorderColor * new Vector4(1f, 1f, 1f, 0.85f);

            renderer.DrawRoundedRect(
                Vector2.Zero,
                Size,
                theme.InputBgColor * new Vector4(1f, 1f, 1f, 0.35f),
                radius,
                BlendMode.Alpha);

            Vector2 rowClipSize = new Vector2(
                Math.Max(1f, ContentWidth - inset * 2f),
                Math.Max(1f, Size.Y - inset * 2f));
            renderer.PushScissor(new Vector2(inset, inset), rowClipSize);
            DrawRows(renderer, font);
            renderer.PopScissor();

            if (_scroller.IsVisible)
            {
                float gutterW = Math.Max(1f, Size.X - ContentWidth);
                renderer.PushScissor(
                    new Vector2(ContentWidth, inset),
                    new Vector2(gutterW, Math.Max(1f, Size.Y - inset * 2f)));
                _scroller.Render(renderer, font);
                renderer.PopScissor();
            }

            renderer.DrawRoundedRectOutline(
                Vector2.Zero, Size, borderColor, radius, 1f, BlendMode.Alpha);
        }

        private void DrawRows(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;

            if (_entries.Count == 0)
            {
                if (font != null)
                {
                    string empty = "No matching files";
                    Vector2 ts = font.MeasureString(empty, 0.72f);
                    float visibleY = Math.Max(2f, (Size.Y - ts.Y) * 0.5f);
                    font.DrawString(renderer, empty,
                        new Vector2((ContentWidth - ts.X) * 0.5f, visibleY - _scrollY),
                        0.72f, theme.TextColor * new Vector4(1f, 1f, 1f, 0.42f));
                }
                return;
            }

            float viewTop = _scrollY;
            float viewBottom = _scrollY + Size.Y;
            int firstRow = Math.Max(0, (int)Math.Floor((viewTop - 2f) / RowHeight));
            int lastRow = Math.Min(_entries.Count - 1, (int)Math.Ceiling((viewBottom - 2f) / RowHeight));

            for (int i = firstRow; i <= lastRow; i++)
            {
                var entry = _entries[i];
                float top = 2f + i * RowHeight - _scrollY;
                Vector2 rowPos = new Vector2(2, top);
                Vector2 rowSize = new Vector2(ContentWidth - 4, RowHeight - 1);
                bool hovered = i == _hoverIndex;
                bool selected = !entry.IsDirectory
                    && !string.IsNullOrWhiteSpace(SelectedFilePath)
                    && string.Equals(entry.Path, SelectedFilePath, StringComparison.OrdinalIgnoreCase);

                Vector4 rowBg = (i % 2 == 0)
                    ? theme.TreeBright * new Vector4(1f, 1f, 1f, 1.4f)
                    : theme.TreeDark * new Vector4(1f, 1f, 1f, 1.2f);
                renderer.DrawRect(rowPos, rowSize, rowBg, null);

                if (selected)
                {
                    renderer.DrawRoundedRectGradientVertical(
                        rowPos, rowSize,
                        theme.TabActiveTopColor * new Vector4(1f, 1f, 1f, 0.95f),
                        theme.TabActiveBottomColor * new Vector4(1f, 1f, 1f, 0.9f),
                        theme.ButtonCornerRadius, BlendMode.Alpha);
                    renderer.DrawRect(
                        new Vector2(rowPos.X, rowPos.Y + 3),
                        new Vector2(2, rowSize.Y - 6),
                        theme.TabActiveHeaderLineColor, null);
                }
                else if (hovered)
                {
                    renderer.DrawRoundedRectGradientVertical(
                        rowPos, rowSize,
                        theme.ContentItemHoverBgTop,
                        theme.ContentItemHoverBgBottom,
                        3f, BlendMode.Alpha);
                }

                if (i > 0)
                {
                    renderer.DrawRect(
                        new Vector2(rowPos.X + 6, rowPos.Y),
                        new Vector2(rowSize.X - 12, 1),
                        theme.MenuSeparatorColor * new Vector4(1f, 1f, 1f, 0.35f),
                        null);
                }

                float iconSize = 18f;
                Tex2D icon = entry.IsDirectory ? ProceduralIcons.Folder32 : ProceduralIcons.File32;
                renderer.DrawRect(
                    rowPos + new Vector2(8, (rowSize.Y - iconSize) * 0.5f),
                    new Vector2(iconSize, iconSize),
                    Vector4.One,
                    icon);

                if (font != null)
                {
                    font.DrawString(renderer, entry.Name,
                        rowPos + new Vector2(34, (rowSize.Y - font.Height * 0.74f) * 0.5f + font.Ascent * 0.74f),
                        0.74f, selected ? theme.TabActiveTextColor : theme.TextColor);
                }
            }
        }
    }
}
