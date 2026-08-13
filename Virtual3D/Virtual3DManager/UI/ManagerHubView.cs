using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Draw;
using Virtual3D.Manager;
using Virtual3D.UI;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Font = Virtual3D.Draw.Font;

namespace Virtual3D.Manager.UI
{
    public enum ManagerTab
    {
        Projects,
        SampleProjects,
        Engines,
        Builds
    }

    /// <summary>Professional shell for the Virtual3D Manager home screen.</summary>
    public sealed class ManagerHubView : UIControl
    {
        private const float HeaderHeight = 76f;
        private const float FooterHeight = 44f;
        private const float SidebarWidth = 220f;
        private const float ContentPadding = 20f;
        private const float CardGap = 16f;
        private const float CardWidth = 300f;
        private const float CardHeight = 168f;
        private const float SearchBarHeight = 32f;
        private const float SearchToGridGap = 16f;
        private const float ToolbarHeight = 40f;

        private readonly List<ManagerSidebarItem> _sidebarItems = new();
        private readonly List<ProjectEntry> _projects = new();
        private readonly List<ProjectEntry> _sampleProjects = new();

        private IImage? _logoImage;
        private TextLabel? _titleLabel;
        private TextLabel? _subtitleLabel;
        private TextInput? _searchInput;
        private TextLabel? _projectCountLabel;
        private IScrollContainer? _scrollContainer;
        private IVBox? _gridContent;
        private IHBox? _footerBar;
        private TextLabel? _editorPathLabel;
        private TextButton? _addProjectButton;
        private ManagerPlaceholderPanel? _enginesPanel;
        private ManagerPlaceholderPanel? _buildsPanel;

        private ManagerTab _activeTab = ManagerTab.Projects;
        private string _searchQuery = "";
        private bool _gridBuilt;
        private float _lastGridWidth;
        private string _editorPath = "";

        public Action? OnCreateProject { get; set; }
        public Action? OnAddProject { get; set; }
        public Action<ProjectEntry>? OnEditProject { get; set; }
        public Action<ProjectEntry>? OnOpenProject { get; set; }
        public Action<ProjectEntry>? OnDeleteProject { get; set; }

        public ManagerHubView()
        {
            AcceptsChildren = true;
            CanBeEdited = true;
            BuildUi();
        }

        public void HandleResize(Vector2 size)
        {
            Size = size;
            LayoutChrome();
        }

        public void SetEditorPath(string path)
        {
            _editorPath = path ?? "";
            if (_editorPathLabel != null)
            {
                _editorPathLabel.Text = string.IsNullOrEmpty(_editorPath)
                    ? "Editor: not configured"
                    : $"Editor: {_editorPath}";
            }
        }

        public void RefreshProjects(IReadOnlyList<ProjectEntry> projects)
        {
            _projects.Clear();
            _projects.AddRange(projects);
            if (IsProjectGridTab())
            {
                if (_projectCountLabel != null)
                    _projectCountLabel.Text = FormatProjectCount(_projects.Count);
                RebuildProjectsGrid();
            }
        }

        public void RefreshSampleProjects(IReadOnlyList<ProjectEntry> sampleProjects)
        {
            _sampleProjects.Clear();
            _sampleProjects.AddRange(sampleProjects);
            if (_activeTab == ManagerTab.SampleProjects)
            {
                if (_projectCountLabel != null)
                    _projectCountLabel.Text = FormatProjectCount(_sampleProjects.Count);
                RebuildProjectsGrid();
            }
        }

        public override float GetContentHeight() => Size.Y;

        public override void OnRender(Draw2D renderer, Font? font)
        {
            float radius = GameUI.CurrentTheme?.CornerRadius ?? 0f;

            Vector4 bgTop = new Vector4(0.07f, 0.08f, 0.11f, 1f);
            Vector4 bgBottom = new Vector4(0.05f, 0.06f, 0.08f, 1f);
            renderer.DrawRoundedRectGradientVertical(Vector2.Zero, Size, bgTop, bgBottom, radius, BlendMode.Solid);

            Vector4 vignette = new Vector4(0.02f, 0.03f, 0.06f, 0.35f);
            renderer.DrawRect(Vector2.Zero, Size, vignette, null, BlendMode.Alpha);

            float headerY = HeaderHeight;
            renderer.DrawRect(new Vector2(0, headerY - 1), new Vector2(Size.X, 1), new Vector4(0.22f, 0.24f, 0.28f, 0.55f), null, BlendMode.Alpha);

            float footerTop = Size.Y - FooterHeight;
            renderer.DrawRect(new Vector2(0, footerTop), new Vector2(Size.X, 1), new Vector4(0.22f, 0.24f, 0.28f, 0.45f), null, BlendMode.Alpha);
            renderer.DrawRoundedRect(new Vector2(0, footerTop), new Vector2(Size.X, FooterHeight), new Vector4(0.06f, 0.07f, 0.09f, 0.92f), 0f, BlendMode.Solid);

            float sidebarRight = SidebarWidth;
            renderer.DrawRect(new Vector2(sidebarRight, HeaderHeight), new Vector2(1, footerTop - HeaderHeight), new Vector4(0.18f, 0.20f, 0.24f, 0.5f), null, BlendMode.Alpha);

            base.OnRender(renderer, font);
        }

        private void BuildUi()
        {
            string logoPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor/starsignal.png");
            if (File.Exists(logoPath))
            {
                _logoImage = new IImage
                {
                    Image = new Tex2D(logoPath),
                    Size = new Vector2(168, 84)
                };
                AddChild(_logoImage);
            }

            _titleLabel = new TextLabel
            {
                Text = "Virtual3D Manager",
                TextScale = 1.12f,
                TextColor = new Vector4(0.95f, 0.96f, 0.98f, 1f)
            };
            AddChild(_titleLabel);

            _subtitleLabel = new TextLabel
            {
                Text = "Manage projects, engines, and builds",
                TextScale = 0.72f,
                TextColor = new Vector4(0.62f, 0.66f, 0.72f, 1f)
            };
            AddChild(_subtitleLabel);

            string[] sidebarLabels = { "Projects", "Sample Projects", "Engines", "Builds" };
            ManagerTab[] tabs = { ManagerTab.Projects, ManagerTab.SampleProjects, ManagerTab.Engines, ManagerTab.Builds };

            for (int i = 0; i < sidebarLabels.Length; i++)
            {
                var tab = tabs[i];
                var item = new ManagerSidebarItem
                {
                    Label = sidebarLabels[i],
                    IsSelected = tab == _activeTab
                };
                item.OnClick = () => SelectTab(tab);
                _sidebarItems.Add(item);
                AddChild(item);
            }

            _searchInput = new TextInput
            {
                Placeholder = "Search projects…",
                TextScale = 0.75f,
                CanFocus = true,
                BackgroundColor = new Vector4(0.10f, 0.11f, 0.14f, 1f),
                FocusedBackgroundColor = new Vector4(0.13f, 0.15f, 0.19f, 1f),
                BorderColor = new Vector4(0.28f, 0.30f, 0.34f, 1f)
            };
            _searchInput.OnTextChanged += query =>
            {
                _searchQuery = query ?? "";
                RebuildProjectsGrid();
            };

            _projectCountLabel = new TextLabel
            {
                Text = FormatProjectCount(0),
                TextScale = 0.70f,
                TextColor = new Vector4(0.58f, 0.62f, 0.68f, 0.95f),
                HorizontalAlignment = UIAlignment.Right
            };
            AddChild(_projectCountLabel);

            _gridContent = new IVBox
            {
                AutoSizeChildren = false,
                Interval = 12f,
                Padding = new Vector4(0, 8, 8, 12)
            };

            _scrollContainer = new IScrollContainer
            {
                ClipsContent = true,
                AllowScrolling = true
            };
            _scrollContainer.SetContent(_gridContent);
            AddChild(_scrollContainer);

            _enginesPanel = new ManagerPlaceholderPanel(
                "Engines",
                "Installed Virtual3D engine runtimes",
                "Engine management is coming in a future update. You can launch projects with the editor from the Projects tab.",
                ProceduralIcons.Physics,
                new Vector4(0.45f, 0.72f, 0.55f, 1f));
            _enginesPanel.IsVisible = false;
            AddChild(_enginesPanel);

            _buildsPanel = new ManagerPlaceholderPanel(
                "Builds",
                "Standalone game builds",
                "Build packaging and distribution tools will appear here. Use the editor to export builds for now.",
                ProceduralIcons.Folder32,
                new Vector4(0.55f, 0.58f, 0.68f, 1f));
            _buildsPanel.IsVisible = false;
            AddChild(_buildsPanel);

            AddChild(_searchInput);

            _footerBar = new IHBox
            {
                AutoSizeChildren = false,
                Interval = 10f,
                Padding = new Vector4(16, 8, 16, 8),
                VerticalAlignment = VAlignment.Center
            };

            var addBtn = new TextButton
            {
                Text = "Add Project",
                Size = new Vector2(120, 28),
                TextScale = 0.76f,
                ShowBody = true,
                HorizontalAlignment = UIAlignment.Center,
                Tooltip = "Register an existing project folder"
            };
            addBtn.OnClick = () => OnAddProject?.Invoke();
            _addProjectButton = addBtn;
            _footerBar.AddChild(addBtn);

            _editorPathLabel = new TextLabel
            {
                Text = "Editor: not configured",
                TextScale = 0.68f,
                TextColor = new Vector4(0.58f, 0.62f, 0.68f, 1f)
            };
            _footerBar.AddChild(_editorPathLabel);

            AddChild(_footerBar);
        }

        private void SelectTab(ManagerTab tab)
        {
            _activeTab = tab;
            foreach (var item in _sidebarItems)
                item.IsSelected = item.Label == TabLabel(tab);

            bool projectGrid = IsProjectGridTab();
            if (_searchInput != null)
            {
                _searchInput.IsVisible = projectGrid;
                _searchInput.Placeholder = tab == ManagerTab.SampleProjects
                    ? "Search sample projects…"
                    : "Search projects…";
            }

            if (_projectCountLabel != null)
            {
                _projectCountLabel.IsVisible = projectGrid;
                if (projectGrid)
                {
                    int count = GetActiveProjectList().Count;
                    _projectCountLabel.Text = FormatProjectCount(count);
                }
            }

            if (_scrollContainer != null) _scrollContainer.IsVisible = projectGrid;
            if (_enginesPanel != null) _enginesPanel.IsVisible = tab == ManagerTab.Engines;
            if (_buildsPanel != null) _buildsPanel.IsVisible = tab == ManagerTab.Builds;
            if (_addProjectButton != null) _addProjectButton.IsVisible = tab == ManagerTab.Projects;

            if (projectGrid)
                RebuildProjectsGrid();

            LayoutChrome();
        }

        private bool IsProjectGridTab() =>
            _activeTab == ManagerTab.Projects || _activeTab == ManagerTab.SampleProjects;

        private IReadOnlyList<ProjectEntry> GetActiveProjectList() =>
            _activeTab == ManagerTab.SampleProjects ? _sampleProjects : _projects;

        private static string TabLabel(ManagerTab tab) => tab switch
        {
            ManagerTab.Projects => "Projects",
            ManagerTab.SampleProjects => "Sample Projects",
            ManagerTab.Engines => "Engines",
            ManagerTab.Builds => "Builds",
            _ => "Projects"
        };

        private void LayoutChrome()
        {
            float w = Size.X;
            float h = Size.Y;
            float mainLeft = SidebarWidth + ContentPadding;
            float mainWidth = Math.Max(200f, w - mainLeft - ContentPadding);
            float mainTop = HeaderHeight + ContentPadding;
            float mainBottom = h - FooterHeight - ContentPadding;
            float mainHeight = Math.Max(120f, mainBottom - mainTop);

            if (_logoImage != null)
                _logoImage.Position = new Vector2(w - _logoImage.Size.X - 24f, 14f);

            if (_titleLabel != null)
            {
                _titleLabel.Position = new Vector2(24f, 18f);
                _titleLabel.Size = new Vector2(360f, 28f);
            }

            if (_subtitleLabel != null)
            {
                _subtitleLabel.Position = new Vector2(24f, 46f);
                _subtitleLabel.Size = new Vector2(420f, 20f);
            }

            float sidebarTop = HeaderHeight + 12f;
            float itemH = 34f;
            float itemGap = 4f;
            for (int i = 0; i < _sidebarItems.Count; i++)
            {
                var item = _sidebarItems[i];
                item.Position = new Vector2(12f, sidebarTop + i * (itemH + itemGap));
                item.Size = new Vector2(SidebarWidth - 24f, itemH);
            }

            if (IsProjectGridTab())
            {
                if (_searchInput != null)
                {
                    _searchInput.Position = new Vector2(mainLeft, mainTop);
                    _searchInput.Size = new Vector2(Math.Min(320f, mainWidth * 0.45f), SearchBarHeight);
                }

                if (_projectCountLabel != null)
                {
                    _projectCountLabel.Position = new Vector2(mainLeft + mainWidth - 180f, mainTop + 6f);
                    _projectCountLabel.Size = new Vector2(180f, 22f);
                }

                float gridTop = mainTop + SearchBarHeight + SearchToGridGap;
                float gridHeight = mainBottom - gridTop;
                if (_scrollContainer != null)
                {
                    _scrollContainer.Position = new Vector2(mainLeft, gridTop);
                    _scrollContainer.Size = new Vector2(mainWidth, gridHeight);
                    _scrollContainer.UpdateLayout();
                }

                if (_gridContent != null && _gridBuilt)
                    _gridContent.Size = new Vector2(GetGridRowWidth(), _gridContent.GetContentHeight());

                if (!_gridBuilt && mainWidth > 200f && h > HeaderHeight + FooterHeight + 120f)
                {
                    _gridBuilt = true;
                    _lastGridWidth = mainWidth;
                    RebuildProjectsGrid();
                }
                else if (_gridBuilt && Math.Abs(mainWidth - _lastGridWidth) > 48f)
                {
                    _lastGridWidth = mainWidth;
                    RebuildProjectsGrid();
                }
            }
            else
            {
                var panel = _activeTab == ManagerTab.Engines ? _enginesPanel : _buildsPanel;
                if (panel != null)
                {
                    panel.Position = new Vector2(mainLeft, mainTop);
                    panel.Size = new Vector2(mainWidth, mainHeight);
                }
            }

            if (_footerBar != null)
            {
                _footerBar.Position = new Vector2(0, h - FooterHeight);
                _footerBar.Size = new Vector2(w, FooterHeight);
                if (_editorPathLabel != null)
                    _editorPathLabel.Size = new Vector2(Math.Max(160f, w - 200f), 28f);
            }
        }

        private float GetGridRowWidth() =>
            Math.Max(200f, Size.X - SidebarWidth - ContentPadding * 2f) - 24f;

        private void RebuildProjectsGrid()
        {
            if (_gridContent == null || !IsProjectGridTab())
                return;

            _gridContent.ClearChildren();

            var source = GetActiveProjectList();
            var visible = FilterProjects(source).ToList();
            bool readOnly = _activeTab == ManagerTab.SampleProjects;
            bool showCreateCard = !readOnly && string.IsNullOrWhiteSpace(_searchQuery);

            if (_projectCountLabel != null)
                _projectCountLabel.Text = FormatProjectCount(visible.Count, source.Count);

            if (!showCreateCard && visible.Count == 0)
            {
                string emptyText = readOnly
                    ? (string.IsNullOrWhiteSpace(_searchQuery)
                        ? "No sample projects found in the install folder."
                        : "No sample projects match your search.")
                    : "No projects match your search.";
                var empty = new TextLabel
                {
                    Text = emptyText,
                    TextScale = 0.78f,
                    TextColor = new Vector4(0.58f, 0.62f, 0.68f, 0.95f),
                    Size = new Vector2(GetGridRowWidth(), 48f)
                };
                _gridContent.AddChild(empty);
                _gridContent.Size = new Vector2(GetGridRowWidth(), _gridContent.GetContentHeight());
                return;
            }

            float rowWidth = GetGridRowWidth();
            int cardsPerRow = Math.Max(1, (int)((rowWidth + CardGap) / (CardWidth + CardGap)));
            float usedCardWidth = (rowWidth - (cardsPerRow - 1) * CardGap) / cardsPerRow;
            int totalCards = (showCreateCard ? 1 : 0) + visible.Count;

            for (int i = 0; i < totalCards; i += cardsPerRow)
            {
                var row = new ManagerProjectCardRow
                {
                    Size = new Vector2(rowWidth, CardHeight * 1.12f),
                    BaseCardHeight = CardHeight,
                    CardGap = CardGap
                };

                int count = Math.Min(cardsPerRow, totalCards - i);
                for (int j = 0; j < count; j++)
                {
                    int itemIndex = i + j;
                    Vector2 cardSize = new Vector2(usedCardWidth, CardHeight);

                    if (showCreateCard && itemIndex == totalCards - 1)
                    {
                        var createCard = new ManagerCreateProjectCard(() => OnCreateProject?.Invoke())
                        {
                            BaseSize = cardSize
                        };
                        row.AddChild(createCard);
                        continue;
                    }

                    var entry = visible[itemIndex];
                    var captured = entry;
                    var card = new ManagerProjectCard(
                        captured,
                        onEdit: () => OnEditProject?.Invoke(captured),
                        onOpen: () => OnOpenProject?.Invoke(captured),
                        onDelete: () => OnDeleteProject?.Invoke(captured),
                        readOnly: readOnly)
                    {
                        BaseSize = cardSize,
                        AccentColor = AccentForIndex(itemIndex)
                    };
                    row.AddChild(card);
                }

                _gridContent.AddChild(row);
            }

            _gridContent.Size = new Vector2(rowWidth, _gridContent.GetContentHeight());
        }

        private IEnumerable<ProjectEntry> FilterProjects(IReadOnlyList<ProjectEntry> source)
        {
            if (string.IsNullOrWhiteSpace(_searchQuery))
                return source;

            string q = _searchQuery.Trim();
            return source.Where(p =>
                (p.Name?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (p.Author?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (p.Description?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        private static string FormatProjectCount(int visible, int total = -1)
        {
            if (total >= 0 && visible != total)
                return $"{visible} of {total} projects";
            return visible == 1 ? "1 project" : $"{visible} projects";
        }

        private static Vector4 AccentForIndex(int index)
        {
            Vector4[] palette =
            {
                new Vector4(0.35f, 0.55f, 0.95f, 1f),
                new Vector4(0.45f, 0.72f, 0.55f, 1f),
                new Vector4(0.85f, 0.45f, 0.25f, 1f),
                new Vector4(0.65f, 0.35f, 0.85f, 1f),
                new Vector4(0.30f, 0.70f, 0.85f, 1f)
            };
            return palette[index % palette.Length];
        }
    }
}
