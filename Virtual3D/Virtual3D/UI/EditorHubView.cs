using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.States;
using Virtual3D.UI;
using VirtualEditor.Localization;
using VirtualEditor.States;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.UI
{
    public enum EditorHubCategory
    {
        All,
        Scene,
        Shading,
        UI,
        Project,
        Procedural,
        Development
    }

    /// <summary>Professional workspace launcher for the editor home screen.</summary>
    public sealed class EditorHubView : UIControl
    {
        private const float HeaderHeight = 72f;
        private const float FooterHeight = 44f;
        private const float ContentPadding = 28f;
        private const float CardGap = 14f;
        private const float CardWidth = 220f;
        private const float CardHeight = 176f;
        private const float SearchBarHeight = 34f;
        private float _chipBandBottom = 120f;

        private readonly IStateHost _host;
        private readonly Action _browseProject;
        private readonly Action? _newProject;
        private readonly List<WorkspaceDef> _workspaces;
        private readonly HashSet<string> _pinnedWorkspaceIds;
        private readonly List<EditorHubSidebarItem> _sidebarItems = new();

        private IImage? _logoImage;
        private TextLabel? _titleLabel;
        private TextLabel? _subtitleLabel;
        private EnumSelector? _themeSelector;
        private EnumSelector? _backendSelector;
        private EnumSelector? _languageSelector;
        private TextInput? _searchInput;
        private IScrollContainer? _scrollContainer;
        private IVBox? _gridContent;
        private IHBox? _footerBar;
        private TextLabel? _projectPathLabel;
        private TextButton? _browseBtn;
        private TextButton? _newBtn;
        private string _projectPath = "";

        private EditorHubCategory _activeCategory = EditorHubCategory.All;
        private string _searchQuery = "";
        private bool _gridBuilt;
        private float _lastGridWidth;

        public EnumSelector? ThemeSelector => _themeSelector;
        public EnumSelector? BackendSelector => _backendSelector;
        public EnumSelector? LanguageSelector => _languageSelector;

        public EditorHubView(IStateHost host, Action browseProject, Action? newProject = null)
        {
            _host = host;
            _browseProject = browseProject;
            _newProject = newProject;
            AcceptsChildren = true;
            CanBeEdited = true;

            _workspaces = BuildWorkspaceCatalog();
            _pinnedWorkspaceIds = new HashSet<string>(
                _workspaces.Where(w => w.DefaultPinned).Select(w => w.Id),
                StringComparer.OrdinalIgnoreCase);
            BuildUi();
        }

        public void AttachThemeSelector(EnumSelector selector)
        {
            _themeSelector = selector;
            AddChild(selector);
            LayoutChrome();
        }

        public void AttachBackendSelector(EnumSelector selector)
        {
            _backendSelector = selector;
            AddChild(selector);
            LayoutChrome();
        }

        public void AttachLanguageSelector(EnumSelector selector)
        {
            _languageSelector = selector;
            AddChild(selector);
            LayoutChrome();
        }

        public void SetProjectPath(string path)
        {
            _projectPath = path ?? "";
            if (_projectPathLabel != null)
                _projectPathLabel.Text = string.IsNullOrEmpty(_projectPath) ? Loc.T("No project selected") : _projectPath;
        }

        public void RefreshLanguage()
        {
            if (_subtitleLabel != null)
                _subtitleLabel.Text = Loc.T("Choose a workspace to begin");
            if (_searchInput != null)
                _searchInput.Placeholder = Loc.T("Search workspaces...");
            if (_browseBtn != null)
            {
                _browseBtn.Text = Loc.T("Browse Project…");
                _browseBtn.Tooltip = Loc.T("Select the root folder of your game project");
            }
            if (_newBtn != null)
            {
                _newBtn.Text = Loc.T("New Project…");
                _newBtn.Tooltip = Loc.T("Create a new project folder with a starter scene and GameMain state");
            }

            SetProjectPath(_projectPath);

            foreach (var item in _sidebarItems)
                item.Label = CategoryLabel(item.Category);

            if (_gridBuilt)
                RebuildGrid();
            LayoutChrome();
        }

        private static string CategoryLabel(EditorHubCategory category) => category switch
        {
            EditorHubCategory.Scene => Loc.T("Scene & World"),
            EditorHubCategory.Shading => Loc.T("Shading & Effects"),
            EditorHubCategory.UI => Loc.T("UI & Scripting"),
            EditorHubCategory.Project => Loc.T("Project"),
            EditorHubCategory.Procedural => Loc.T("Procedural Editors"),
            EditorHubCategory.Development => Loc.T("Development"),
            _ => Loc.T("All Workspaces")
        };

        public void HandleResize(Vector2 size)
        {
            Size = size;
            LayoutChrome();
        }

        public override float GetContentHeight() => Size.Y;

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            float radius = theme?.CornerRadius ?? 0f;
            RefreshThemedColors(theme);

            Vector4 bgTop = theme?.HubBgTopColor ?? new Vector4(0.07f, 0.08f, 0.11f, 1f);
            Vector4 bgBottom = theme?.HubBgBottomColor ?? new Vector4(0.05f, 0.06f, 0.08f, 1f);
            renderer.DrawRoundedRectGradientVertical(Vector2.Zero, Size, bgTop, bgBottom, radius, BlendMode.Solid);

            Vector4 vignette = theme?.HubOverlayColor ?? new Vector4(0.02f, 0.03f, 0.06f, 0.35f);
            renderer.DrawRect(Vector2.Zero, Size, vignette, null, BlendMode.Alpha);

            Vector4 separator = theme?.HubSeparatorColor ?? new Vector4(1f, 1f, 1f, 0.06f);
            separator.W *= 0.45f;

            float footerTop = Size.Y - FooterHeight;
            renderer.DrawRect(new Vector2(ContentPadding, _chipBandBottom + 6f), new Vector2(Size.X - ContentPadding * 2f, 1f), separator, null, BlendMode.Alpha);
            renderer.DrawRect(new Vector2(0, footerTop), new Vector2(Size.X, 1), separator, null, BlendMode.Alpha);
            renderer.DrawRect(new Vector2(0, footerTop), new Vector2(Size.X, FooterHeight), theme?.HubFooterBgColor ?? new Vector4(0.06f, 0.07f, 0.09f, 0.92f), null, BlendMode.Solid);

            base.OnRender(renderer, font);
        }

        private void RefreshThemedColors(UITheme? theme)
        {
            if (theme == null) return;

            if (_titleLabel != null) _titleLabel.TextColor = theme.HubTitleTextColor;
            if (_subtitleLabel != null) _subtitleLabel.TextColor = theme.HubSubtitleTextColor;
            if (_projectPathLabel != null) _projectPathLabel.TextColor = theme.HubProjectPathTextColor;

            if (_searchInput != null)
            {
                _searchInput.BackgroundColor = theme.InputBgColor;
                _searchInput.FocusedBackgroundColor = theme.InputFocusedBgColor;
                _searchInput.BorderColor = theme.InputBorderColor;
            }
        }

        private void BuildUi()
        {
            string logoPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor/starsignal.png");
            if (File.Exists(logoPath))
            {
                _logoImage = new IImage
                {
                    Image = new Tex2D(logoPath),
                    Size = new Vector2(72, 36)
                };
                AddChild(_logoImage);
            }

            _titleLabel = new TextLabel
            {
                Text = ProductInfo.Title,
                TextScale = 1.15f,
                TextColor = new Vector4(0.95f, 0.96f, 0.98f, 1f)
            };
            AddChild(_titleLabel);

            _subtitleLabel = new TextLabel
            {
                Text = Loc.T("Choose a workspace to begin"),
                TextScale = 0.72f,
                TextColor = new Vector4(0.62f, 0.66f, 0.72f, 1f)
            };
            AddChild(_subtitleLabel);

            _searchInput = new TextInput
            {
                Placeholder = Loc.T("Search workspaces..."),
                TextScale = 0.75f,
                CanFocus = true,
                BackgroundColor = new Vector4(0.10f, 0.11f, 0.14f, 1f),
                FocusedBackgroundColor = new Vector4(0.13f, 0.15f, 0.19f, 1f),
                BorderColor = new Vector4(0.28f, 0.30f, 0.34f, 1f)
            };
            _searchInput.OnTextChanged += query =>
            {
                _searchQuery = query ?? "";
                RebuildGrid();
            };
            // Added to tree after scroll container so it paints above the grid if bounds overlap.

            EditorHubCategory[] categories =
            {
                EditorHubCategory.All,
                EditorHubCategory.Scene,
                EditorHubCategory.Shading,
                EditorHubCategory.UI,
                EditorHubCategory.Project,
                EditorHubCategory.Procedural,
                EditorHubCategory.Development
            };

            for (int i = 0; i < categories.Length; i++)
            {
                var cat = categories[i];
                if (cat != EditorHubCategory.All && !_workspaces.Any(w => w.Category == cat && !w.Hidden))
                    continue;
                var item = new EditorHubSidebarItem
                {
                    Label = CategoryLabel(cat),
                    Category = cat,
                    IsSelected = cat == _activeCategory
                };
                item.OnClick = () => SelectCategory(cat);
                _sidebarItems.Add(item);
                AddChild(item);
            }

            _gridContent = new IVBox
            {
                AutoSizeChildren = false,
                Interval = 12f,
                Padding = new Vector4(0, 10, 8, 12)
            };

            _scrollContainer = new IScrollContainer
            {
                ClipsContent = true,
                AllowScrolling = true
            };
            _scrollContainer.SetContent(_gridContent);
            AddChild(_scrollContainer);

            AddChild(_searchInput);

            _footerBar = new IHBox
            {
                AutoSizeChildren = false,
                Interval = 12f,
                Padding = new Vector4(16, 8, 16, 8),
                VerticalAlignment = VAlignment.Center
            };

            _browseBtn = new TextButton
            {
                Text = Loc.T("Browse Project…"),
                Size = new Vector2(148, 28),
                TextScale = 0.78f,
                ShowBody = true,
                HorizontalAlignment = UIAlignment.Center,
                Tooltip = Loc.T("Select the root folder of your game project")
            };
            _browseBtn.OnClick = _browseProject;
            _footerBar.AddChild(_browseBtn);

            if (_newProject != null)
            {
                _newBtn = new TextButton
                {
                    Text = Loc.T("New Project…"),
                    Size = new Vector2(132, 28),
                    TextScale = 0.78f,
                    ShowBody = true,
                    HorizontalAlignment = UIAlignment.Center,
                    Tooltip = Loc.T("Create a new project folder with a starter scene and GameMain state")
                };
                _newBtn.OnClick = _newProject;
                _footerBar.AddChild(_newBtn);
            }

            _projectPathLabel = new TextLabel
            {
                Text = string.IsNullOrEmpty(ProjectInfo.CurrentProjectPath) ? Loc.T("No project selected") : ProjectInfo.CurrentProjectPath,
                TextScale = 0.72f,
                TextColor = new Vector4(0.65f, 0.68f, 0.74f, 1f)
            };
            _projectPath = ProjectInfo.CurrentProjectPath ?? "";
            _footerBar.AddChild(_projectPathLabel);

            AddChild(_footerBar);
        }

        public void SelectCategory(EditorHubCategory category)
        {
            _activeCategory = category;
            foreach (var item in _sidebarItems)
                item.IsSelected = item.Category == category;
            RebuildGrid();
        }

        private void LayoutChrome()
        {
            float w = Size.X;
            float h = Size.Y;
            float mainLeft = ContentPadding;
            float mainWidth = Math.Max(200f, w - ContentPadding * 2f);
            float mainBottom = h - FooterHeight - 16f;

            if (_logoImage != null)
                _logoImage.Position = new Vector2(w - _logoImage.Size.X - 20f, 16f);

            float logoReserve = _logoImage != null ? _logoImage.Size.X + 36f : 20f;
            if (_searchInput != null)
            {
                float searchW = Math.Clamp(w * 0.32f, 220f, 420f);
                float searchX = w - logoReserve - searchW;
                _searchInput.Position = new Vector2(searchX, 18f);
                _searchInput.Size = new Vector2(searchW, SearchBarHeight);
            }

            if (_titleLabel != null)
            {
                float titleRight = _searchInput != null ? _searchInput.Position.X - 16f : w - 200f;
                _titleLabel.Position = new Vector2(ContentPadding, 14f);
                _titleLabel.Size = new Vector2(Math.Max(120f, titleRight - ContentPadding), 28f);
            }

            if (_subtitleLabel != null)
            {
                _subtitleLabel.Position = new Vector2(ContentPadding, 42f);
                _subtitleLabel.Size = new Vector2(420f, 18f);
            }

            float chipX = ContentPadding;
            float chipY = HeaderHeight + 8f;
            float chipRight = w - ContentPadding;
            float bandBottom = chipY + 30f;
            for (int i = 0; i < _sidebarItems.Count; i++)
            {
                var item = _sidebarItems[i];
                float itemW = item.MeasureWidth();
                if (chipX + itemW > chipRight && chipX > ContentPadding)
                {
                    chipX = ContentPadding;
                    chipY += 38f;
                }
                item.Position = new Vector2(chipX, chipY);
                item.Size = new Vector2(itemW, 30f);
                chipX += itemW + 8f;
                bandBottom = chipY + 30f;
            }
            _chipBandBottom = bandBottom;

            if (_languageSelector != null)
            {
                float langW = Math.Max(176f, _languageSelector.GetPreferredSize().X);
                _languageSelector.Position = new Vector2(w - 588f - (langW - 176f), h - FooterHeight + 10f);
                _languageSelector.Size = new Vector2(langW, 24f);
            }

            if (_backendSelector != null)
            {
                _backendSelector.Position = new Vector2(w - 392f, h - FooterHeight + 10f);
                _backendSelector.Size = new Vector2(176f, 24f);
            }

            if (_themeSelector != null)
            {
                _themeSelector.Position = new Vector2(w - 196f, h - FooterHeight + 10f);
                _themeSelector.Size = new Vector2(176f, 24f);
            }


            float gridTop = _chipBandBottom + 18f;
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
                RebuildGrid();
            }
            else if (_gridBuilt && Math.Abs(mainWidth - _lastGridWidth) > 48f)
            {
                _lastGridWidth = mainWidth;
                RebuildGrid();
            }

            if (_footerBar != null)
            {
                _footerBar.Position = new Vector2(0, h - FooterHeight);
                float footerReserve = (_themeSelector != null ? 200f : 0f)
                    + (_backendSelector != null ? 200f : 0f)
                    + (_languageSelector != null ? 200f : 0f);
                _footerBar.Size = new Vector2(w - footerReserve, FooterHeight);
                if (_projectPathLabel != null)
                    _projectPathLabel.Size = new Vector2(Math.Max(120f, w - 380f - footerReserve), 28f);
            }
        }

        private float GetGridRowWidth() =>
            Math.Max(200f, Size.X - ContentPadding * 2f) - 8f;

        private void RebuildGrid()
        {
            if (_gridContent == null)
                return;

            _gridContent.ClearChildren();

            var visible = FilterWorkspaces().ToList();
            if (visible.Count == 0)
            {
                var empty = new TextLabel
                {
                    Text = Loc.T("No workspaces match your search."),
                    TextScale = 0.8f,
                    TextColor = GameUI.CurrentTheme?.HubMutedTextColor ?? new Vector4(0.55f, 0.58f, 0.64f, 1f),
                    Size = new Vector2(400, 24)
                };
                _gridContent.AddChild(empty);
                LayoutChrome();
                return;
            }

            if (_activeCategory == EditorHubCategory.All)
            {
                var pinned = visible.Where(IsPinned).ToList();
                AddSection(Loc.T("Pinned"), pinned, showClear: pinned.Count > 0);
                AddSection(Loc.T("Scene & World"), visible.Where(w => w.Category == EditorHubCategory.Scene && !IsPinned(w)));
                AddSection(Loc.T("Shading & Effects"), visible.Where(w => w.Category == EditorHubCategory.Shading && !IsPinned(w)));
                AddSection(Loc.T("UI & Scripting"), visible.Where(w => w.Category == EditorHubCategory.UI && !IsPinned(w)));
                AddSection(Loc.T("Project"), visible.Where(w => w.Category == EditorHubCategory.Project && !IsPinned(w)));
                AddSection(Loc.T("Procedural Editors"), visible.Where(w => w.Category == EditorHubCategory.Procedural && !IsPinned(w)));
                AddSection(Loc.T("Development"), visible.Where(w => w.Category == EditorHubCategory.Development && !IsPinned(w)));
            }
            else
            {
                AddCardRows(visible);
            }

            LayoutChrome();
        }

        private bool IsPinned(WorkspaceDef workspace) =>
            _pinnedWorkspaceIds.Contains(workspace.Id);

        private void ClearPinnedWorkspaces()
        {
            _pinnedWorkspaceIds.Clear();
            RebuildGrid();
        }

        private void AddSection(string title, IEnumerable<WorkspaceDef> items, bool showClear = false)
        {
            var list = items.ToList();
            if (list.Count == 0)
                return;

            if (title == Loc.T("Pinned") && showClear)
            {
                float rowWidth = GetGridRowWidth();
                var headerRow = new IHBox
                {
                    AutoSizeChildren = false,
                    Interval = 10f,
                    Size = new Vector2(rowWidth, 30f),
                    VerticalAlignment = VAlignment.Center
                };

                var header = new EditorHubSectionHeader
                {
                    Title = title,
                    Size = new Vector2(rowWidth - 80f, 26f)
                };
                headerRow.AddChild(header);

                var clearBtn = new TextButton
                {
                    Text = Loc.T("Clear"),
                    Size = new Vector2(72f, 26f),
                    TextScale = 0.68f,
                    ShowBody = true,
                    HorizontalAlignment = UIAlignment.Center,
                    Tooltip = Loc.T("Unpin all workspaces")
                };
                clearBtn.OnClick = ClearPinnedWorkspaces;
                headerRow.AddChild(clearBtn);
                _gridContent!.AddChild(headerRow);
            }
            else
            {
                var header = new EditorHubSectionHeader
                {
                    Title = title,
                    Size = new Vector2(GetGridRowWidth(), 26)
                };
                _gridContent!.AddChild(header);
            }

            AddCardRows(list);
        }

        private void AddCardRows(IEnumerable<WorkspaceDef> items)
        {
            var list = items.ToList();
            if (list.Count == 0)
                return;

            float rowWidth = GetGridRowWidth();
            float cardW = CardWidth;
            float rowH = CardHeight + 8f;
            int cardsPerRow = Math.Max(1, (int)((rowWidth + CardGap) / (cardW + CardGap)));

            for (int i = 0; i < list.Count; i += cardsPerRow)
            {
                var row = new EditorHubCardRow
                {
                    CardGap = CardGap,
                    BaseCardHeight = CardHeight,
                    Size = new Vector2(rowWidth, rowH)
                };

                for (int c = 0; c < cardsPerRow; c++)
                {
                    int idx = i + c;
                    if (idx >= list.Count)
                        break;

                    var def = list[idx];
                    var card = new EditorHubWorkspaceCard
                    {
                        BaseSize = new Vector2(cardW, CardHeight),
                        Title = Loc.T(def.Title),
                        Description = Loc.T(def.Description),
                        Icon = def.Icon,
                        AccentColor = def.Accent,
                        Size = new Vector2(cardW, CardHeight),
                        Tooltip = Loc.T(def.Title)
                    };
                    card.OnClick = () => _host.PushState(def.Create());
                    row.AddChild(card);
                }

                _gridContent!.AddChild(row);
            }
        }

        private IEnumerable<WorkspaceDef> FilterWorkspaces()
        {
            string q = _searchQuery.Trim();
            foreach (var ws in _workspaces)
            {
                if (ws.Hidden)
                    continue;

                if (_activeCategory != EditorHubCategory.All && ws.Category != _activeCategory)
                    continue;

                if (!string.IsNullOrEmpty(q))
                {
                    bool match =
                        ws.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        ws.Description.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        Loc.T(ws.Title).Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        Loc.T(ws.Description).Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        ws.Tags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase));
                    if (!match)
                        continue;
                }

                yield return ws;
            }
        }

        private static List<WorkspaceDef> BuildWorkspaceCatalog()
        {
            return new List<WorkspaceDef>
            {
                new("3d-scene-editor", "3D Scene Editor", "Author levels, place entities, and preview gameplay in real time.",
                    EditorHubCategory.Scene, true,
                    ProceduralIcons.Model32, new Vector4(0.35f, 0.55f, 0.95f, 1f),
                    () => new S3DEditor(), "3d", "scene", "level"),
                new("material-editor", "Material Editor", "Create and tune shaders, textures, and surface properties.",
                    EditorHubCategory.Shading, true,
                    ProceduralIcons.Material128, new Vector4(0.85f, 0.45f, 0.25f, 1f),
                    () => new SMaterialEditor(), "shader", "material", "pbr"),
                new("project-manager", "Project Manager", "Manage project settings, builds, and content packaging.",
                    EditorHubCategory.Project, true,
                    ProceduralIcons.Folder32, new Vector4(0.50f, 0.58f, 0.68f, 1f),
                    () => new SProjectManager(), "project", "build", "settings"),
                new("map-editor", "Map Editor", "Design 2D maps, tiles, and world layout data.",
                    EditorHubCategory.Scene, false,
                    ProceduralIcons.Clean32, new Vector4(0.25f, 0.72f, 0.55f, 1f),
                    () => new SMapEditor(), "map", "2d", "tile") { Hidden = true },
                new("fx-designer", "FX Designer", "Author particle systems, visual effects, and emitters.",
                    EditorHubCategory.Shading, false,
                    ProceduralIcons.PFX32, new Vector4(0.95f, 0.55f, 0.25f, 1f),
                    () => new SFXDesigner(), "vfx", "particles", "effects") { Hidden = true },
                new("s3d-particle-fx", "S3D Particle FX", "Author 3D particle effects with scene preview and docking layout.",
                    EditorHubCategory.Shading, false,
                    ProceduralIcons.PFX32, new Vector4(0.90f, 0.40f, 0.65f, 1f),
                    () => new S3DParticleFX(), "vfx", "particles", "3d"),
                new("postprocess-designer", "Post Process Designer", "Tune bloom, color grading, and screen-space effects.",
                    EditorHubCategory.Shading, false,
                    ProceduralIcons.PostProcess32, new Vector4(0.65f, 0.35f, 0.85f, 1f),
                    () => new SPostProcessDesigner(), "post", "bloom", "color") { Hidden = true },
                new("gui-designer", "GUI Designer", "Build menus, HUD layouts, and interactive UI screens.",
                    EditorHubCategory.UI, false,
                    ProceduralIcons.Window32, new Vector4(0.30f, 0.70f, 0.85f, 1f),
                    () => new SGUIDesigner(), "ui", "hud", "menu"),
                new("logic-graph-editor", "Logic Graph Editor", "Wire gameplay logic with visual node graphs.",
                    EditorHubCategory.UI, false,
                    ProceduralIcons.LogicGraph32, new Vector4(0.55f, 0.45f, 0.90f, 1f),
                    () => new SLogicGraphEditor(), "logic", "nodes", "script"),
                new("code-editor", "Code Editor", "Edit C# gameplay scripts with syntax highlighting.",
                    EditorHubCategory.UI, false,
                    ProceduralIcons.Clean32, new Vector4(0.40f, 0.75f, 0.45f, 1f),
                    () => new SCodeEditor(), "code", "csharp", "script"),
                new("being", "Being", "Generate procedural humans, androids, and character bodies.",
                    EditorHubCategory.Procedural, false,
                    ProceduralIcons.Being32, new Vector4(0.45f, 0.75f, 0.95f, 1f),
                    () => new SBeingEditor(), "being", "character", "procedural", "human", "android")
            };
        }

        private sealed class WorkspaceDef
        {
            public string Id { get; }
            public string Title { get; }
            public string Description { get; }
            public EditorHubCategory Category { get; }
            public bool DefaultPinned { get; }
            public Tex2D? Icon { get; }
            public Vector4 Accent { get; }
            public Func<State> Create { get; }
            public string[] Tags { get; }
            public bool Hidden { get; init; }

            public WorkspaceDef(string id, string title, string description, EditorHubCategory category, bool defaultPinned,
                Tex2D? icon, Vector4 accent, Func<State> create, params string[] tags)
            {
                Id = id;
                Title = title;
                Description = description;
                Category = category;
                DefaultPinned = defaultPinned;
                Icon = icon;
                Accent = accent;
                Create = create;
                Tags = tags;
            }
        }
    }

    internal sealed class EditorHubSidebarItem : UIControl
    {
        public string Label { get; set; } = "";
        public EditorHubCategory Category { get; set; }
        public bool IsSelected { get; set; }

        public EditorHubSidebarItem()
        {
            CanBeEdited = true;
        }

        public float MeasureWidth()
        {
            Font? font = GameUI.CurrentTheme?.Font ?? GameUI.CurrentFont;
            const float scale = 0.70f;
            float text = font != null ? font.MeasureString(Label ?? "", scale).X : (Label?.Length ?? 8) * 7f;
            return MathF.Max(64f, text + 28f);
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            Vector4 accent = theme?.HubAccentColor ?? new Vector4(0.45f, 0.62f, 0.98f, 1f);
            if (IsSelected)
            {
                renderer.DrawRoundedRect(Vector2.Zero, Size, new Vector4(accent.X, accent.Y, accent.Z, theme != null && theme.IsLight ? 0.16f : 0.22f), 15f, BlendMode.Alpha);
                renderer.DrawRoundedRectOutline(Vector2.Zero, Size, new Vector4(accent.X, accent.Y, accent.Z, 0.55f), 15f, 1f, BlendMode.Alpha);
            }
            else if (_isHovered)
            {
                Vector4 hover = theme?.HubSidebarHoverBgColor ?? new Vector4(1f, 1f, 1f, 0.06f);
                hover.W = MathF.Min(hover.W, 0.10f);
                renderer.DrawRoundedRect(Vector2.Zero, Size, hover, 15f, BlendMode.Alpha);
            }

            Font? drawFont = theme?.Font ?? font ?? GameUI.CurrentFont;
            if (drawFont == null)
                return;

            Vector4 textColor = IsSelected
                ? (theme?.HubSidebarSelectedTextColor ?? Vector4.One)
                : (theme?.HubSidebarTextColor ?? new Vector4(0.62f, 0.66f, 0.72f, 1f));
            const float scale = 0.70f;
            float y = (Size.Y - drawFont.Height * scale) * 0.5f + drawFont.Ascent * scale;
            float textW = drawFont.MeasureString(Label, scale).X;
            float x = MathF.Max(12f, (Size.X - textW) * 0.5f);
            drawFont.DrawString(renderer, Label, new Vector2(x, y), scale, textColor);
        }
    }

    internal sealed class EditorHubSectionHeader : UIControl
    {
        public string Title { get; set; } = "";

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            Font? drawFont = theme?.Font ?? font ?? GameUI.CurrentFont;
            if (drawFont == null)
                return;

            drawFont.DrawString(renderer, Title, new Vector2(2f, 2f), 0.70f,
                theme?.HubSectionHeaderTextColor ?? new Vector4(0.55f, 0.58f, 0.64f, 0.9f));
        }
    }
}
