using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using GfxKeys = OpenTK.Windowing.GraphicsLibraryFramework.Keys;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Input;
using Virtual3D.UI;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.UI
{
    public sealed class FolderBrowserWindow : IWindow
    {
        private const float SidebarWidth = 196f;
        private const float BottomPanelHeight = 120f;
        private const float BodyPanelGap = 6f;
        private const float SelectionLabelWidth = 108f;
        private const float SelectionLabelGap = 8f;
        private const float BottomContentPadLeft = 12f;
        private const float BottomActionsRightInset = 8f;
        private const float ContentPadH = 12f;
        private const float ContentPadV = 10f;
        private const float RowHeight = 28f;
        private const float PanelInset = 1f;

        private readonly FolderBrowserOptions _options;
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
        private readonly UIControl _folderPanel;
        private readonly FolderBrowserListView _folderList;
        private readonly FolderBrowserInsetPanel _bottomPanel;
        private readonly IVBox _bottomContent;
        private readonly IHBox _selectionRow;
        private readonly UIControl _selectionAlignSpacer;
        private readonly FolderBrowserCaptionLabel _selectionLabel;
        private readonly TextInput _selectedFolderInput;
        private readonly FolderBrowserCaptionLabel _hintLabel;
        private readonly FolderBrowserCaptionLabel _statusLabel;
        private readonly IHBox _actionsRow;
        private readonly IButton _cancelBtn;
        private readonly IButton _selectBtn;

        private string _currentPath = "";
        private string? _returnPath;
        private bool _closed;

        public FolderBrowserWindow(FolderBrowserOptions options, Action<string?> onComplete)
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
            Icon = ProceduralIcons.Folder32;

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

            _folderPanel = new UIControl
            {
                Size = new Vector2(484, 360),
                AcceptsChildren = true,
                CanBeEdited = false
            };
            _folderList = new FolderBrowserListView
            {
                RowHeight = RowHeight,
                HighlightProjectRoots = _options.HighlightProjectRoots,
                Position = Vector2.Zero,
                Size = new Vector2(484, 360)
            };
            _folderList.OnFolderSelected = SelectFolder;
            _folderList.OnFolderActivated = NavigateTo;
            _folderList.OnFolderContextMenu = (path, screenPos) =>
                _chips.ShowFolderContextMenu(path, screenPos, OwnerUI);
            _folderPanel.AddChild(_folderList);
            _bodyRow.AddChild(_folderPanel);

            _root.AddChild(_bodyRow);

            _bottomPanel = new FolderBrowserInsetPanel { Size = new Vector2(680, BottomPanelHeight) };
            _bottomContent = new IVBox
            {
                Padding = new Vector4(BottomContentPadLeft, 22, BottomContentPadLeft, 10),
                Interval = 6f,
                AutoSizeChildren = false,
                Size = new Vector2(676, BottomPanelHeight - 2f)
            };

            _selectionRow = new IHBox
            {
                Interval = SelectionLabelGap,
                AutoSizeChildren = false,
                Size = new Vector2(640, 30),
                VerticalAlignment = VAlignment.Center
            };

            _selectionAlignSpacer = new UIControl { Size = new Vector2(74, 1), CanBeEdited = false };
            _selectionRow.AddChild(_selectionAlignSpacer);

            _selectionLabel = new FolderBrowserCaptionLabel(
                () => ("Selected folder", GameUI.CurrentTheme.TextColor * new Vector4(1f, 1f, 1f, 0.55f)),
                0.62f)
            {
                Size = new Vector2(SelectionLabelWidth, 30),
                VerticalCenterInBounds = true
            };
            _selectionRow.AddChild(_selectionLabel);

            _selectedFolderInput = new TextInput
            {
                Size = new Vector2(440, 30),
                TextScale = 0.68f,
                CanFocus = false,
                Placeholder = "No folder selected"
            };
            _selectionRow.AddChild(_selectedFolderInput);
            _bottomContent.AddChild(_selectionRow);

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
                ? "Browse to a folder, then confirm with Select."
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

            string start = ResolveInitialPath(_options.InitialPath);
            BuildSidebar();
            _chips.Rebuild();
            NavigateTo(start);
        }

        private static string ResolveInitialPath(string? initial)
        {
            if (!string.IsNullOrWhiteSpace(initial) && Directory.Exists(initial))
                return Path.GetFullPath(initial);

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

            float folderW = Math.Max(200f, innerW - SidebarWidth - BodyPanelGap);
            _bodyRow.Size = new Vector2(innerW, bodyH);

            _sidebarPanel.Size = new Vector2(SidebarWidth, bodyH);
            _sidebarScroll.Size = new Vector2(SidebarWidth - PanelInset * 2f, bodyH - PanelInset * 2f);
            _sidebarScroll.Position = new Vector2(PanelInset, PanelInset);
            _sidebar.Width = _sidebarScroll.Size.X - _sidebarScroll.ScrollbarGutterWidth;
            _sidebar.Size = new Vector2(_sidebar.Width, _sidebar.GetContentHeight());

            _folderPanel.Size = new Vector2(folderW, bodyH);
            _folderList.SetViewportSize(new Vector2(folderW, bodyH));
            _folderList.Position = Vector2.Zero;

            float bottomInnerW = innerW - 2f - BottomContentPadLeft * 2f;
            float folderAlignX = SidebarWidth + BodyPanelGap - BottomContentPadLeft;

            _bottomPanel.Size = new Vector2(innerW, BottomPanelHeight);
            _bottomContent.Size = new Vector2(innerW - 2f, BottomPanelHeight - 2f);

            _selectionRow.Size = new Vector2(bottomInnerW, 30);
            float spacerW = Math.Max(0f, folderAlignX - SelectionLabelWidth - SelectionLabelGap);
            _selectionAlignSpacer.Size = new Vector2(spacerW, 1);
            _selectionLabel.Size = new Vector2(SelectionLabelWidth, 30);
            _selectedFolderInput.Size = new Vector2(Math.Max(120f, bottomInnerW - spacerW - SelectionLabelWidth - SelectionLabelGap), 30);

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
            // Wheel over the dialog should move the folder list, even if the pointer
            // is on empty padding / the panel chrome rather than a row.
            if (_folderList.ApplyMouseWheel(scroll))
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

        private string _selectedFolderPath = "";

        private void SelectFolder(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                return;

            _selectedFolderPath = Path.GetFullPath(path);
            _selectedFolderInput.Text = _selectedFolderPath;
            _folderList.SelectedFolderPath = _selectedFolderPath;
            UpdateStatus();
        }

        private void ApplyFolderPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                return;

            _currentPath = Path.GetFullPath(path);
            _selectedFolderPath = _currentPath;
            _pathInput.Text = _currentPath;
            _selectedFolderInput.Text = _currentPath;
            _folderList.SelectedFolderPath = _currentPath;
            RefreshListing();
            UpdateSidebarSelection();
        }

        private void RefreshListing()
        {
            var folders = new List<FolderBrowserEntry>();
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

                        folders.Add(new FolderBrowserEntry
                        {
                            Name = info.Name,
                            Path = info.FullName,
                            IsProjectRoot = IsProjectRoot(info.FullName)
                        });
                    }
                    catch
                    {
                        // Skip inaccessible directories.
                    }
                }
            }
            catch
            {
                folders.Clear();
            }

            folders.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            _folderList.SetEntries(folders);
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
            string selectedPath = string.IsNullOrWhiteSpace(_selectedFolderPath) ? _currentPath : _selectedFolderPath;
            bool isProject = IsProjectRoot(selectedPath);

            if (isProject)
            {
                _statusText = "Virtual3D project root detected (project.info)";
                _statusColor = new Vector4(0.45f, 0.85f, 0.55f, 1f);
            }
            else if (_options.RequireProjectInfo)
            {
                _statusText = "Select a folder containing project.info";
                _statusColor = GameUI.CurrentTheme.TextColor * new Vector4(1f, 1f, 1f, 0.65f);
            }
            else
            {
                _statusText = "Browse to a folder, then click Select";
                _statusColor = GameUI.CurrentTheme.TextColor * new Vector4(1f, 1f, 1f, 0.65f);
            }

            _selectBtn.IsEnabled = !_options.RequireProjectInfo || isProject;
        }

        private void ConfirmSelection()
        {
            string selectedPath = string.IsNullOrWhiteSpace(_selectedFolderPath) ? _currentPath : _selectedFolderPath;
            if (_options.AutoCreateMissingProjectInfo)
                ProjectInfo.EnsureProjectInfo(selectedPath);
            if (_options.RequireProjectInfo && !IsProjectRoot(selectedPath))
                return;
            Close(selectedPath);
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

        private static bool IsProjectRoot(string path) =>
            ProjectInfo.HasProjectInfo(path);

        private static bool PathsEqual(string a, string b) => PathsEqualPublic(a, b);

        internal static bool PathsEqualPublic(string? a, string? b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
                return false;

            return string.Equals(
                Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
        }
    }

    internal sealed class FolderBrowserEntry
    {
        public string Name { get; set; } = "";
        public string Path { get; set; } = "";
        public bool IsProjectRoot { get; set; }
    }

    internal readonly struct FolderBrowserSidebarItem
    {
        public bool IsHeader { get; init; }
        public string Label { get; init; }
        public string? Path { get; init; }

        public static FolderBrowserSidebarItem Header(string label) =>
            new() { IsHeader = true, Label = label };

        public static FolderBrowserSidebarItem Link(string label, string path) =>
            new() { IsHeader = false, Label = label, Path = path };
    }

    /// <summary>Toolbar strip for path browsers; chrome is supplied by the parent inset panel.</summary>
    internal sealed class PathBrowserToolBar : IToolBar
    {
        public const float ButtonSize = 30f;
        public const float BarHeight = 34f;
        public const float ToolInterval = 8f;
        public const float PathFieldReserve = 6f + ButtonSize + ToolInterval + ButtonSize + ToolInterval + 8f;

        public PathBrowserToolBar()
        {
            PaddingLeft = 6f;
            PaddingRight = 8f;
            PaddingTop = 2f;
            Interval = ToolInterval;
            AutoSizeTools = false;
            CanBeEdited = false;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var children = Children;
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] is UIControl uiChild && uiChild.IsVisible)
                    uiChild.Render(renderer, font);
            }
        }
    }

    /// <summary>Inset panel chrome for sidebar / folder list regions.</summary>
    internal sealed class FolderBrowserInsetPanel : UIControl
    {
        public FolderBrowserInsetPanel()
        {
            AcceptsChildren = true;
            ClipsContent = true;
            CanBeEdited = false;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            renderer.DrawRoundedRectGradientVertical(
                Vector2.Zero, Size,
                theme.InputBgColor * new Vector4(1f, 1f, 1f, 0.92f),
                theme.BackgroundColor * new Vector4(1f, 1f, 1f, 0.88f),
                theme.ButtonCornerRadius,
                BlendMode.Alpha);
            renderer.DrawRoundedRectOutline(
                Vector2.Zero, Size,
                theme.InputBorderColor * new Vector4(1f, 1f, 1f, 0.85f),
                theme.ButtonCornerRadius, 1f, BlendMode.Alpha);
            base.OnRender(renderer, font);
        }
    }

    internal sealed class FolderBrowserSidebarView : UIControl
    {
        private const float HeaderHeight = 24f;
        private const float LinkHeight = 28f;
        private const float TopPadding = 12f;
        private const float SectionSeparatorInset = 10f;
        private const float SectionHeaderLabelOffset = 8f;
        private const float SectionSeparatorOffsetFromPrev = 8f;
        private const float SectionSeparatorThickness = 2f;
        private const float SectionLabelGapBelowSeparator = 4f;
        private const float SectionHeaderLabelHeight = 14f;
        private const float GapBeforeSectionHeader =
            SectionSeparatorOffsetFromPrev + SectionSeparatorThickness + SectionLabelGapBelowSeparator;
        private const float LinksAfterSectionHeader = SectionHeaderLabelHeight;

        private readonly List<FolderBrowserSidebarItem> _items = new();
        private int _hoverIndex = -1;
        public float Width { get; set; } = 180f;
        public string? SelectedPath { get; set; }
        public Action<string>? OnLocationActivated { get; set; }

        public void SetItems(IEnumerable<FolderBrowserSidebarItem> items)
        {
            _items.Clear();
            foreach (var item in items)
            {
                if (!item.IsHeader && (string.IsNullOrWhiteSpace(item.Path) || !Directory.Exists(item.Path)))
                    continue;
                _items.Add(item);
            }

            Size = new Vector2(Width, GetContentHeight());
        }

        public override float GetContentHeight()
        {
            float h = TopPadding;
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].IsHeader && i > 0)
                    h += GapBeforeSectionHeader;
                h += AdvancePastItem(i);
            }

            return Math.Max(LinkHeight, h + 4f);
        }

        private float AdvancePastItem(int index)
        {
            if (!_items[index].IsHeader)
                return LinkHeight;

            // Section headers (e.g. "This PC"): compact band — drives sit closer below the label.
            if (index > 0)
                return LinksAfterSectionHeader;

            return HeaderHeight;
        }

        private float RowTop(int index)
        {
            float y = TopPadding;
            for (int i = 0; i < index; i++)
            {
                if (_items[i].IsHeader && i > 0)
                    y += GapBeforeSectionHeader;
                y += AdvancePastItem(i);
            }

            if (index < _items.Count && _items[index].IsHeader && index > 0)
                y += GapBeforeSectionHeader;

            return y;
        }

        private float SectionSeparatorY(int sectionHeaderIndex)
        {
            int prev = sectionHeaderIndex - 1;
            float prevBottom = RowTop(prev) + (_items[prev].IsHeader ? HeaderHeight : LinkHeight);
            return prevBottom + SectionSeparatorOffsetFromPrev;
        }

        private int HitIndex(Vector2 local)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].IsHeader) continue;
                float top = RowTop(i);
                if (local.Y >= top && local.Y < top + LinkHeight)
                    return i;
            }

            return -1;
        }

        public override void OnMouseMove(Vector2 position)
        {
            base.OnMouseMove(position);
            _hoverIndex = HitIndex(LocalMouseHit);
        }

        public override void OnMouseLeave()
        {
            base.OnMouseLeave();
            _hoverIndex = -1;
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button != MouseButton.Left) return;

            int hit = HitIndex(LocalMouseHit);
            if (hit < 0) return;

            string? path = _items[hit].Path;
            if (!string.IsNullOrWhiteSpace(path))
                OnLocationActivated?.Invoke(path);
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            if (font == null) return;

            for (int i = 0; i < _items.Count; i++)
            {
                var item = _items[i];
                float top = RowTop(i);

                if (item.IsHeader)
                {
                    float labelY;
                    if (i > 0)
                    {
                        float sepY = SectionSeparatorY(i);
                        float sepW = Width - SectionSeparatorInset * 2f;
                        var sepPos = new Vector2(SectionSeparatorInset, sepY);
                        renderer.DrawRect(
                            sepPos,
                            new Vector2(sepW, 1),
                            theme.PanelSeparatorColor,
                            null);
                        renderer.DrawRect(
                            sepPos + new Vector2(0, 1),
                            new Vector2(sepW, 1),
                            theme.PanelSeparatorShadowColor,
                            null);

                        float labelTop = sepY + SectionSeparatorThickness + SectionLabelGapBelowSeparator;
                        labelY = labelTop + (LinksAfterSectionHeader - font.Height * 0.58f) * 0.5f + font.Ascent * 0.58f;
                    }
                    else
                    {
                        labelY = top + SectionHeaderLabelOffset + font.Ascent * 0.58f;
                    }

                    font.DrawString(renderer, UpperCachedForRow(i, item.Label),
                        new Vector2(10, labelY), 0.58f,
                        theme.TextColor * new Vector4(1f, 1f, 1f, 0.48f));
                    continue;
                }

                bool selected = !string.IsNullOrWhiteSpace(item.Path)
                    && FolderBrowserWindow.PathsEqualPublic(item.Path!, SelectedPath ?? "");
                bool hovered = i == _hoverIndex;
                Vector2 rowPos = new Vector2(4, top);
                Vector2 rowSize = new Vector2(Width - 8, LinkHeight - 1);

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
                    renderer.DrawRoundedRect(
                        rowPos, rowSize,
                        theme.MenuHoverBgColor, theme.ButtonCornerRadius, BlendMode.Alpha);
                }

                float iconSize = 16f;
                renderer.DrawRect(
                    new Vector2(rowPos.X + 8, rowPos.Y + (rowSize.Y - iconSize) * 0.5f),
                    new Vector2(iconSize, iconSize),
                    Vector4.One, ProceduralIcons.Folder32);

                string text = TruncatedForRow(i, font, item.Label, Width - 44f, 0.7f);
                font.DrawString(renderer, text,
                    new Vector2(rowPos.X + 30, rowPos.Y + (rowSize.Y - font.Height * 0.7f) * 0.5f + font.Ascent * 0.7f),
                    0.7f, selected ? theme.TabActiveTextColor : theme.TextColor);
            }
        }

        // Per-row caches: labels, widths and fonts only change when the items or the layout change, not every frame.
        private readonly Dictionary<int, (string Src, string Upper)> _upperCache = new();
        private readonly Dictionary<int, (string Src, Font? Font, float MaxW, string Result)> _truncCache = new();

        private string UpperCachedForRow(int row, string label)
        {
            if (_upperCache.TryGetValue(row, out var c) && string.Equals(c.Src, label, StringComparison.Ordinal))
                return c.Upper;
            string upper = label.ToUpperInvariant();
            _upperCache[row] = (label, upper);
            return upper;
        }

        private string TruncatedForRow(int row, Font font, string label, float maxW, float scale)
        {
            if (_truncCache.TryGetValue(row, out var c)
                && ReferenceEquals(c.Font, font) && c.MaxW == maxW
                && string.Equals(c.Src, label, StringComparison.Ordinal))
                return c.Result;
            string result = TruncateLabel(font, label, maxW, scale);
            _truncCache[row] = (label, font, maxW, result);
            return result;
        }

        private static string TruncateLabel(Font font, string text, float maxW, float scale)
        {
            if (font.MeasureString(text, scale).X <= maxW)
                return text;
            while (text.Length > 4 && font.MeasureString(text + "…", scale).X > maxW)
                text = text.Substring(0, text.Length - 1);
            return text + "…";
        }
    }

    internal sealed class FolderBrowserListView : UIControl
    {
        private const float ScrollSpeed = 48f;
        public const float ScrollbarGutter = IVerticalScroller.GutterWidth + IVerticalScroller.RightInset;

        private readonly List<FolderBrowserEntry> _entries = new();
        private readonly IVerticalScroller _scroller;
        private float _scrollY;
        private bool _syncingScroller;
        private float _cachedViewportH = -1f;
        private int _cachedEntryCount = -1;

        public float RowHeight { get; set; } = 28f;
        public float ContentWidth { get; private set; }
        public bool HighlightProjectRoots { get; set; } = true;
        public string? SelectedFolderPath { get; set; }
        public Action<string>? OnFolderSelected { get; set; }
        public Action<string>? OnFolderActivated { get; set; }
        /// <summary>Right-click on a listed folder (path, screen position).</summary>
        public Action<string, Vector2>? OnFolderContextMenu { get; set; }

        private int _hoverIndex = -1;
        private Font? _badgeFont;
        private Vector2 _badgeSize;

        public FolderBrowserListView()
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

        public void SetEntries(IReadOnlyList<FolderBrowserEntry> entries)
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
        /// Scroll the folder list by mouse wheel. Does not require a second hit-test —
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

            if (button == MouseButton.Right)
            {
                Vector2 screen = GetAbsolutePosition() + LocalMouseHit;
                OnFolderContextMenu?.Invoke(_entries[hit].Path, screen);
                return;
            }

            if (button != MouseButton.Left) return;

            SelectedFolderPath = _entries[hit].Path;
            OnFolderSelected?.Invoke(_entries[hit].Path);
        }

        public override void OnDoubleClick(MouseButton button)
        {
            base.OnDoubleClick(button);
            if (button != MouseButton.Left) return;
            if (LocalMouseHit.X >= ContentWidth) return;

            int hit = HitRow(LocalMouseHit);
            if (hit < 0) return;

            OnFolderActivated?.Invoke(_entries[hit].Path);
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
                    string empty = "No subfolders";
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
                bool selected = !string.IsNullOrWhiteSpace(SelectedFolderPath)
                    && string.Equals(entry.Path, SelectedFolderPath, StringComparison.OrdinalIgnoreCase);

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
                renderer.DrawRect(
                    rowPos + new Vector2(8, (rowSize.Y - iconSize) * 0.5f),
                    new Vector2(iconSize, iconSize),
                    Vector4.One,
                    ProceduralIcons.Folder32);

                if (font != null)
                {
                    font.DrawString(renderer, entry.Name,
                        rowPos + new Vector2(34, (rowSize.Y - font.Height * 0.74f) * 0.5f + font.Ascent * 0.74f),
                        0.74f, selected ? theme.TabActiveTextColor : theme.TextColor);

                    if (HighlightProjectRoots && entry.IsProjectRoot)
                    {
                        const string badge = "project";
                        if (!ReferenceEquals(font, _badgeFont))
                        {
                            _badgeFont = font;
                            _badgeSize = font.MeasureString(badge, 0.56f);
                        }
                        Vector2 badgeSize = _badgeSize;
                        float bx = rowPos.X + rowSize.X - badgeSize.X - 14f;
                        float by = rowPos.Y + (rowSize.Y - badgeSize.Y) * 0.5f;
                        renderer.DrawRoundedRect(
                            new Vector2(bx - 5, by - 1),
                            new Vector2(badgeSize.X + 10, badgeSize.Y + 3),
                            new Vector4(0.18f, 0.5f, 0.32f, 0.9f),
                            3f, BlendMode.Alpha);
                        font.DrawString(renderer, badge, new Vector2(bx, by + font.Ascent * 0.56f), 0.56f, Vector4.One);
                    }
                }
            }
        }
    }

    internal sealed class FolderBrowserCaptionLabel : UIControl
    {
        private readonly Func<(string text, Vector4 color)> _content;
        private readonly float _scale;
        private readonly Vector2 _offset;

        public bool VerticalCenterInBounds { get; set; }

        public FolderBrowserCaptionLabel(
            Func<(string text, Vector4 color)> content,
            float scale,
            Vector2? offset = null)
        {
            _content = content;
            _scale = scale;
            _offset = offset ?? Vector2.Zero;
            CanBeEdited = false;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            if (font == null) return;
            var (text, color) = _content();
            if (string.IsNullOrEmpty(text)) return;

            float y = _offset.Y;
            if (VerticalCenterInBounds)
            {
                Vector2 ts = font.MeasureString(text, _scale);
                y = (Size.Y - ts.Y) * 0.5f + font.Ascent * _scale;
            }

            font.DrawString(renderer, text, new Vector2(_offset.X, y), _scale, color);
        }
    }

}
