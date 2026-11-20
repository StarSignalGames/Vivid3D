using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Vivid3D.Core;
using Vivid3D.Draw;
using Vivid3D.States;
using Vivid3D.UI;
using VirtualEditor.Localization;
using VirtualEditor.States;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Font = Vivid3D.Draw.Font;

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

    /// <summary>
    /// Workspace launcher: nav rail, searchable list, and a detail pane.
    /// Open lives on the hovered row Run button, double-click, or the detail Open button.
    /// The 3D Scene Editor also has Run With New Scene, which skips last-scene restore.
    /// </summary>
    public sealed class EditorHubView : UIControl
    {
        private const float FooterHeight = 52f;
        private const float RowHeight = 58f;
        private const float SearchBarHeight = 34f;

        private readonly IStateHost _host;
        private readonly Action _browseProject;
        private readonly Action? _newProject;
        private readonly List<WorkspaceDef> _workspaces;
        private readonly HashSet<string> _pinnedWorkspaceIds;
        private readonly List<EditorHubNavItem> _navItems = new();
        private readonly List<EditorHubListRow> _rows = new();

        private IImage? _logoImage;
        private TextLabel? _productLabel;
        private TextLabel? _versionLabel;
        private TextInput? _searchInput;
        private IScrollContainer? _scrollContainer;
        private IVBox? _listContent;
        private TextButton? _browseBtn;
        private TextButton? _newBtn;
        private TextLabel? _projectPathLabel;
        private EditorHubDetailPane? _detail;
        private EnumSelector? _themeSelector;
        private EnumSelector? _backendSelector;
        private EnumSelector? _languageSelector;

        private EditorHubCategory _activeCategory = EditorHubCategory.All;
        private string _searchQuery = "";
        private string _projectPath = "";
        private string? _selectedId;
        private bool _listBuilt;
        private float _lastListWidth;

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
            {
                _projectPathLabel.Text = string.IsNullOrEmpty(_projectPath)
                    ? Loc.T("No project selected")
                    : _projectPath;
            }
        }

        public void RefreshLanguage()
        {
            if (_searchInput != null)
                _searchInput.Placeholder = Loc.T("Search workspaces...");
            if (_browseBtn != null)
            {
                _browseBtn.Text = Loc.T("Open folder");
                _browseBtn.Tooltip = Loc.T("Select the root folder of your game project");
            }
            if (_newBtn != null)
            {
                _newBtn.Text = Loc.T("New project");
                _newBtn.Tooltip = Loc.T("Create a new project folder with a starter scene and GameMain state");
            }

            SetProjectPath(_projectPath);

            foreach (var item in _navItems)
                item.Label = CategoryLabel(item.Category);

            _detail?.RefreshLanguage();
            if (_listBuilt)
                RebuildList();
            LayoutChrome();
        }

        public void SelectCategory(EditorHubCategory category)
        {
            _activeCategory = category;
            foreach (var item in _navItems)
                item.IsSelected = item.Category == category;
            RebuildList();
        }

        public void HandleResize(Vector2 size)
        {
            Size = size;
            LayoutChrome();
        }

        public override float GetContentHeight() => Size.Y;

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            RefreshThemedColors(theme);

            Vector4 bg = theme?.HubBgTopColor ?? new Vector4(0.07f, 0.08f, 0.11f, 1f);
            renderer.DrawRect(Vector2.Zero, Size, bg, null, BlendMode.Solid);

            float rail = RailWidth(Size.X);
            float detail = DetailWidth(Size.X, rail);
            Vector4 panel = theme?.HubFooterBgColor ?? new Vector4(0.06f, 0.07f, 0.09f, 1f);
            Vector4 line = theme?.HubSeparatorColor ?? new Vector4(1f, 1f, 1f, 0.08f);

            renderer.DrawRect(Vector2.Zero, new Vector2(rail, Size.Y), panel, null, BlendMode.Solid);
            renderer.DrawRect(new Vector2(rail, 0), new Vector2(1f, Size.Y - FooterHeight), line, null, BlendMode.Alpha);

            float detailX = Size.X - detail;
            renderer.DrawRect(new Vector2(detailX, 0), new Vector2(detail, Size.Y - FooterHeight), panel, null, BlendMode.Solid);
            renderer.DrawRect(new Vector2(detailX, 0), new Vector2(1f, Size.Y - FooterHeight), line, null, BlendMode.Alpha);

            float footerTop = Size.Y - FooterHeight;
            renderer.DrawRect(new Vector2(0, footerTop), new Vector2(Size.X, 1f), line, null, BlendMode.Alpha);
            renderer.DrawRect(new Vector2(0, footerTop), new Vector2(Size.X, FooterHeight), panel, null, BlendMode.Solid);

            base.OnRender(renderer, font);
        }

        private void RefreshThemedColors(UITheme? theme)
        {
            if (theme == null)
                return;

            if (_productLabel != null)
                _productLabel.TextColor = theme.HubTitleTextColor;
            if (_versionLabel != null)
                _versionLabel.TextColor = theme.HubMutedTextColor;
            if (_projectPathLabel != null)
                _projectPathLabel.TextColor = theme.HubProjectPathTextColor;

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

            _productLabel = new TextLabel
            {
                Text = ProductInfo.ProductName,
                TextScale = 0.95f,
                TextColor = new Vector4(0.95f, 0.96f, 0.98f, 1f)
            };
            AddChild(_productLabel);

            _versionLabel = new TextLabel
            {
                Text = ProductInfo.VersionString,
                TextScale = 0.68f,
                TextColor = new Vector4(0.55f, 0.58f, 0.64f, 1f)
            };
            AddChild(_versionLabel);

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
                var item = new EditorHubNavItem
                {
                    Label = CategoryLabel(cat),
                    Category = cat,
                    IsSelected = cat == _activeCategory
                };
                item.OnClick = () => SelectCategory(cat);
                _navItems.Add(item);
                AddChild(item);
            }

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
                RebuildList();
            };

            _newBtn = _newProject == null ? null : new TextButton
            {
                Text = Loc.T("New project"),
                Size = new Vector2(118, SearchBarHeight),
                TextScale = 0.74f,
                ShowBody = true,
                HorizontalAlignment = UIAlignment.Center,
                Tooltip = Loc.T("Create a new project folder with a starter scene and GameMain state")
            };
            if (_newBtn != null)
                _newBtn.OnClick = _newProject;

            _browseBtn = new TextButton
            {
                Text = Loc.T("Open folder"),
                Size = new Vector2(118, SearchBarHeight),
                TextScale = 0.74f,
                ShowBody = true,
                HorizontalAlignment = UIAlignment.Center,
                Tooltip = Loc.T("Select the root folder of your game project")
            };
            _browseBtn.OnClick = _browseProject;

            _listContent = new IVBox
            {
                AutoSizeChildren = false,
                Interval = 2f,
                Padding = new Vector4(8, 4, 8, 12)
            };

            _scrollContainer = new IScrollContainer
            {
                ClipsContent = true,
                AllowScrolling = true
            };
            _scrollContainer.SetContent(_listContent);
            AddChild(_scrollContainer);
            AddChild(_searchInput);
            if (_newBtn != null)
                AddChild(_newBtn);
            AddChild(_browseBtn);

            _detail = new EditorHubDetailPane();
            _detail.OnOpen = OpenSelected;
            _detail.OnAlternateOpen = OpenSelectedBlank;
            _detail.OnTogglePin = ToggleSelectedPin;
            AddChild(_detail);

            _projectPathLabel = new TextLabel
            {
                Text = string.IsNullOrEmpty(ProjectInfo.CurrentProjectPath) ? Loc.T("No project selected") : ProjectInfo.CurrentProjectPath,
                TextScale = 0.70f,
                TextColor = new Vector4(0.65f, 0.68f, 0.74f, 1f)
            };
            _projectPath = ProjectInfo.CurrentProjectPath ?? "";
            AddChild(_projectPathLabel);
        }

        private void OpenSelected()
        {
            var def = SelectedWorkspace();
            if (def != null)
                _host.PushState(def.Create());
        }

        private void OpenSelectedBlank()
        {
            var def = SelectedWorkspace();
            if (def == null || def.PrepareAlternateOpen == null)
                return;
            def.PrepareAlternateOpen();
            _host.PushState(def.Create());
        }

        private void ToggleSelectedPin()
        {
            var def = SelectedWorkspace();
            if (def == null)
                return;
            if (!_pinnedWorkspaceIds.Add(def.Id))
                _pinnedWorkspaceIds.Remove(def.Id);
            RebuildList();
        }

        private WorkspaceDef? SelectedWorkspace() =>
            _workspaces.FirstOrDefault(w => string.Equals(w.Id, _selectedId, StringComparison.OrdinalIgnoreCase));

        private static float RailWidth(float w) => Math.Clamp(w * 0.16f, 168f, 220f);

        private static float DetailWidth(float w, float rail)
        {
            float detail = Math.Clamp(w * 0.28f, 260f, 380f);
            float listMin = 280f;
            if (rail + detail + listMin > w)
                detail = Math.Max(220f, w - rail - listMin);
            return detail;
        }

        private void LayoutChrome()
        {
            float w = Size.X;
            float h = Size.Y;
            float rail = RailWidth(w);
            float detail = DetailWidth(w, rail);
            float listX = rail;
            float listW = Math.Max(160f, w - rail - detail);
            float footerTop = h - FooterHeight;

            float y = 18f;
            if (_logoImage != null)
            {
                _logoImage.Position = new Vector2(16f, y);
                y += _logoImage.Size.Y + 10f;
            }

            if (_productLabel != null)
            {
                _productLabel.Position = new Vector2(16f, y);
                _productLabel.Size = new Vector2(rail - 28f, 22f);
                y += 24f;
            }

            float navY = y + 12f;
            for (int i = 0; i < _navItems.Count; i++)
            {
                var item = _navItems[i];
                item.Position = new Vector2(8f, navY);
                item.Size = new Vector2(rail - 16f, 32f);
                navY += 34f;
            }

            if (_versionLabel != null)
            {
                _versionLabel.Position = new Vector2(16f, footerTop - 22f);
                _versionLabel.Size = new Vector2(rail - 28f, 16f);
            }

            float actionsW = (_newBtn != null ? _newBtn.Size.X + 8f : 0f) + _browseBtn!.Size.X;
            float searchW = Math.Max(120f, listW - 28f - actionsW - 8f);
            if (_searchInput != null)
            {
                _searchInput.Position = new Vector2(listX + 14f, 14f);
                _searchInput.Size = new Vector2(searchW, SearchBarHeight);
            }

            float actionX = listX + 14f + searchW + 8f;
            if (_newBtn != null)
            {
                _newBtn.Position = new Vector2(actionX, 14f);
                actionX += _newBtn.Size.X + 8f;
            }
            if (_browseBtn != null)
                _browseBtn.Position = new Vector2(actionX, 14f);

            float listTop = 14f + SearchBarHeight + 12f;
            if (_scrollContainer != null)
            {
                _scrollContainer.Position = new Vector2(listX, listTop);
                _scrollContainer.Size = new Vector2(listW, Math.Max(40f, footerTop - listTop));
                _scrollContainer.UpdateLayout();
            }

            if (_listContent != null && _listBuilt)
                _listContent.Size = new Vector2(Math.Max(80f, listW - 8f), _listContent.GetContentHeight());

            if (_detail != null)
            {
                _detail.Position = new Vector2(w - detail, 0f);
                _detail.Size = new Vector2(detail, footerTop);
            }

            if (!_listBuilt && listW > 160f && h > FooterHeight + 160f)
            {
                _listBuilt = true;
                _lastListWidth = listW;
                RebuildList();
            }
            else if (_listBuilt && Math.Abs(listW - _lastListWidth) > 80f)
            {
                _lastListWidth = listW;
                RebuildList();
            }

            float selectorReserve = (_themeSelector != null ? 188f : 0f)
                + (_backendSelector != null ? 188f : 0f)
                + (_languageSelector != null ? 200f : 0f);

            if (_languageSelector != null)
            {
                float langW = Math.Max(176f, _languageSelector.GetPreferredSize().X);
                _languageSelector.Position = new Vector2(w - selectorReserve + 8f, footerTop + 14f);
                _languageSelector.Size = new Vector2(langW, 24f);
            }
            if (_backendSelector != null)
            {
                _backendSelector.Position = new Vector2(w - (_themeSelector != null ? 188f : 0f) - 180f, footerTop + 14f);
                _backendSelector.Size = new Vector2(172f, 24f);
            }
            if (_themeSelector != null)
            {
                _themeSelector.Position = new Vector2(w - 180f, footerTop + 14f);
                _themeSelector.Size = new Vector2(168f, 24f);
            }

            if (_projectPathLabel != null)
            {
                _projectPathLabel.Position = new Vector2(rail + 16f, footerTop + 16f);
                _projectPathLabel.Size = new Vector2(Math.Max(80f, w - rail - selectorReserve - 32f), 20f);
            }
        }

        private float ListRowWidth()
        {
            float rail = RailWidth(Size.X);
            float detail = DetailWidth(Size.X, rail);
            return Math.Max(120f, Size.X - rail - detail - 24f);
        }

        private void RebuildList()
        {
            if (_listContent == null)
                return;

            _listContent.ClearChildren();
            _rows.Clear();

            var visible = FilterWorkspaces().ToList();
            var pinned = visible.Where(IsPinned).ToList();
            var rest = visible.Where(w => !IsPinned(w)).ToList();

            if (visible.Count == 0)
            {
                _listContent.AddChild(new TextLabel
                {
                    Text = Loc.T("No workspaces match your search."),
                    TextScale = 0.78f,
                    TextColor = GameUI.CurrentTheme?.HubMutedTextColor ?? new Vector4(0.55f, 0.58f, 0.64f, 1f),
                    Size = new Vector2(ListRowWidth(), 24)
                });
                _selectedId = null;
                _detail?.Bind(null, false);
                LayoutChrome();
                return;
            }

            if (pinned.Count > 0)
            {
                AddListHeader(Loc.T("Pinned"));
                foreach (var def in pinned)
                    AddRow(def);
            }

            if (rest.Count > 0)
            {
                if (pinned.Count > 0)
                    AddListHeader(Loc.T("Workspaces"));
                foreach (var def in rest)
                    AddRow(def);
            }

            if (visible.All(w => !string.Equals(w.Id, _selectedId, StringComparison.OrdinalIgnoreCase)))
                _selectedId = visible[0].Id;

            ApplySelection();
            LayoutChrome();
        }

        private void AddListHeader(string title)
        {
            _listContent!.AddChild(new EditorHubListHeader
            {
                Title = title,
                Size = new Vector2(ListRowWidth(), 22f)
            });
        }

        private void AddRow(WorkspaceDef def)
        {
            var row = new EditorHubListRow
            {
                WorkspaceId = def.Id,
                Title = def.Title,
                Description = def.Description,
                Icon = def.Icon,
                Accent = def.Accent,
                IsPinned = IsPinned(def),
                Size = new Vector2(ListRowWidth(), RowHeight)
            };
            row.OnClick = () => SelectWorkspace(def.Id);
            row.OnOpen = () =>
            {
                SelectWorkspace(def.Id);
                OpenSelected();
            };
            if (!string.IsNullOrEmpty(def.AlternateOpenLabel) && def.PrepareAlternateOpen != null)
            {
                row.AlternateLabel = def.AlternateOpenLabel;
                Action prepare = def.PrepareAlternateOpen;
                Func<State> create = def.Create;
                row.OnAlternateOpen = () =>
                {
                    SelectWorkspace(def.Id);
                    prepare();
                    _host.PushState(create());
                };
            }
            _rows.Add(row);
            _listContent!.AddChild(row);
        }

        private void SelectWorkspace(string id)
        {
            _selectedId = id;
            ApplySelection();
        }

        private void ApplySelection()
        {
            foreach (var row in _rows)
                row.IsSelected = string.Equals(row.WorkspaceId, _selectedId, StringComparison.OrdinalIgnoreCase);
            var def = SelectedWorkspace();
            _detail?.Bind(def, def != null && IsPinned(def));
        }

        private bool IsPinned(WorkspaceDef workspace) =>
            _pinnedWorkspaceIds.Contains(workspace.Id);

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

        /// <summary>Hub workspace cards (id, title, description, hidden-from-hub flag) for tooling such as the MCP bridge.</summary>
        public static IReadOnlyList<(string Id, string Title, string Description, bool Hidden)> ListWorkspaces() =>
            BuildWorkspaceCatalog().Select(d => (d.Id, d.Title, d.Description, d.Hidden)).ToList();

        /// <summary>
        /// Creates the editor state a hub card would open. Matches by id ("3d-scene-editor"), title, or compact
        /// forms like "s3deditor" / "3d". <paramref name="blankScene"/> mirrors "Run With New Scene" on the 3D Scene Editor.
        /// </summary>
        public static State? CreateWorkspace(string idOrTitle, bool blankScene, out string resolvedId)
        {
            resolvedId = "";
            string Norm(string s) => new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            string want = Norm(idOrTitle);
            if (want.Length == 0) return null;

            var catalog = BuildWorkspaceCatalog();
            WorkspaceDef? def =
                catalog.FirstOrDefault(d => Norm(d.Id) == want || Norm(d.Title) == want)
                ?? (want is "s3deditor" or "s3d" or "sceneeditor" ? catalog.FirstOrDefault(d => d.Id == "3d-scene-editor") : null)
                ?? catalog.FirstOrDefault(d => Norm(d.Id).Contains(want) || Norm(d.Title).Contains(want));
            if (def == null) return null;

            if (blankScene) def.PrepareAlternateOpen?.Invoke();
            resolvedId = def.Id;
            return def.Create();
        }

        private static List<WorkspaceDef> BuildWorkspaceCatalog()
        {
            return new List<WorkspaceDef>
            {
                new("3d-scene-editor", "3D Scene Editor", "Author levels, place entities, and preview gameplay in real time.",
                    EditorHubCategory.Scene, true,
                    ProceduralIcons.Model32, new Vector4(0.35f, 0.55f, 0.95f, 1f),
                    () => new S3DEditor(), "3d", "scene", "level")
                {
                    AlternateOpenLabel = "Run With New Scene",
                    PrepareAlternateOpen = () => VirtualEditor.EditorGlobals.SkipNextSceneRestore = true
                },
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
                new("state-editor", "State Editor", "Author hierarchical AI state machines (.stm) for GameNodes.",
                    EditorHubCategory.UI, false,
                    ProceduralIcons.LogicGraph32, new Vector4(0.35f, 0.75f, 0.55f, 1f),
                    () => new SStateEditor(), "state", "ai", "fsm", "guard", "stm"),
                new("code-editor", "Code Editor", "Edit C# gameplay scripts with syntax highlighting.",
                    EditorHubCategory.UI, false,
                    ProceduralIcons.Clean32, new Vector4(0.40f, 0.75f, 0.45f, 1f),
                    () => new SCodeEditor(), "code", "csharp", "script"),
                new("resonance-script-editor", "ResonanceScript Editor",
                    "Edit Resonance modules, scripts, and editor modules with IntelliSense.",
                    EditorHubCategory.UI, false,
                    ProceduralIcons.ResonanceScript32, new Vector4(0.20f, 0.78f, 0.72f, 1f),
                    () => new SResonanceScriptEditor(), "resonance", "rl", "mod", "script", "intellisense"),
                new("being", "Being", "Generate procedural humans, androids, and character bodies.",
                    EditorHubCategory.Procedural, false,
                    ProceduralIcons.Being32, new Vector4(0.45f, 0.75f, 0.95f, 1f),
                    () => new SBeingEditor(), "being", "character", "procedural", "human", "android")
            };
        }

        internal sealed class WorkspaceDef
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

            /// <summary>Extra launcher on this workspace only. 3D Scene Editor: blank scene.</summary>
            public string? AlternateOpenLabel { get; init; }

            /// <summary>Runs immediately before <see cref="Create"/> for <see cref="AlternateOpenLabel"/>.</summary>
            public Action? PrepareAlternateOpen { get; init; }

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

    internal sealed class EditorHubNavItem : UIControl
    {
        public string Label { get; set; } = "";
        public EditorHubCategory Category { get; set; }
        public bool IsSelected { get; set; }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            Vector4 accent = theme?.HubAccentColor ?? new Vector4(0.45f, 0.62f, 0.98f, 1f);
            if (IsSelected)
                renderer.DrawRoundedRect(Vector2.Zero, Size, theme?.HubSidebarSelectedBgColor ?? new Vector4(accent.X, accent.Y, accent.Z, 0.18f), 6f, BlendMode.Alpha);
            else if (_isHovered)
                renderer.DrawRoundedRect(Vector2.Zero, Size, theme?.HubSidebarHoverBgColor ?? new Vector4(1f, 1f, 1f, 0.06f), 6f, BlendMode.Alpha);

            if (IsSelected)
                renderer.DrawRect(new Vector2(0f, 6f), new Vector2(3f, Size.Y - 12f), accent, null, BlendMode.Alpha);

            Font? drawFont = theme?.Font ?? font ?? GameUI.CurrentFont;
            if (drawFont == null)
                return;

            Vector4 textColor = IsSelected
                ? (theme?.HubSidebarSelectedTextColor ?? Vector4.One)
                : (theme?.HubSidebarTextColor ?? new Vector4(0.62f, 0.66f, 0.72f, 1f));
            const float scale = 0.72f;
            float y = (Size.Y - drawFont.Height * scale) * 0.5f + drawFont.Ascent * scale;
            drawFont.DrawString(renderer, Label, new Vector2(14f, y), scale, textColor);
        }
    }

    internal sealed class EditorHubListHeader : UIControl
    {
        public string Title { get; set; } = "";

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            Font? drawFont = theme?.Font ?? font ?? GameUI.CurrentFont;
            if (drawFont == null)
                return;
            float y = (Size.Y - drawFont.Height * 0.66f) * 0.5f + drawFont.Ascent * 0.66f;
            drawFont.DrawString(renderer, Title.ToUpperInvariant(), new Vector2(8f, y), 0.66f,
                theme?.HubSectionHeaderTextColor ?? new Vector4(0.55f, 0.58f, 0.64f, 0.9f));
        }
    }

    internal sealed class EditorHubListRow : UIControl
    {
        private const float RunButtonWidth = 72f;
        private const float RunButtonHeight = 28f;
        private const float RunButtonPad = 12f;
        private const float AlternateGap = 6f;
        private const float AlternateTextScale = 0.64f;

        private readonly TextButton _runButton;
        private readonly TextButton _alternateButton;
        private float _runReveal;
        private float _alternateWidth = 156f;

        public string WorkspaceId { get; set; } = "";
        public string Title { get; set; } = "";
        public string Description { get; set; } = "";
        public Tex2D? Icon { get; set; }
        public Vector4 Accent { get; set; }
        public bool IsPinned { get; set; }
        public bool IsSelected { get; set; }
        public Action? OnOpen { get; set; }
        public Action? OnAlternateOpen { get; set; }
        public string? AlternateLabel { get; set; }

        private bool HasAlternate => !string.IsNullOrEmpty(AlternateLabel);

        public EditorHubListRow()
        {
            AcceptsChildren = true;
            CanBeEdited = true;

            _runButton = new TextButton
            {
                Text = Loc.T("Run"),
                Size = new Vector2(RunButtonWidth, RunButtonHeight),
                TextScale = 0.72f,
                ShowBody = true,
                HorizontalAlignment = UIAlignment.Center,
                IsInternal = true,
                IsVisible = false
            };
            _runButton.OnClick = () => OnOpen?.Invoke();
            AddChild(_runButton);

            _alternateButton = new TextButton
            {
                Text = "",
                Size = new Vector2(_alternateWidth, RunButtonHeight),
                TextScale = AlternateTextScale,
                ShowBody = true,
                HorizontalAlignment = UIAlignment.Center,
                IsInternal = true,
                IsVisible = false,
                Tooltip = Loc.T("Open without loading the last scene")
            };
            _alternateButton.OnClick = () => OnAlternateOpen?.Invoke();
            AddChild(_alternateButton);
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            float dt = MathHelper.Clamp((float)args.Time, 0f, 0.05f);
            bool showRun = _isHovered || _runButton.IsHovered || _alternateButton.IsHovered;
            float target = showRun ? 1f : 0f;
            _runReveal += (target - _runReveal) * MathHelper.Clamp(14f * dt, 0f, 1f);
            LayoutRunButton();
        }

        protected override void OnResize(Vector2 oldSize, Vector2 newSize)
        {
            base.OnResize(oldSize, newSize);
            LayoutRunButton();
        }

        private void LayoutRunButton()
        {
            bool show = _runReveal > 0.02f;
            _runButton.IsVisible = show;
            _runButton.IsEnabled = show;
            _runButton.Text = Loc.T("Run");
            _runButton.Size = new Vector2(RunButtonWidth, RunButtonHeight);
            _runButton.Position = new Vector2(
                Size.X - RunButtonPad - RunButtonWidth,
                (Size.Y - RunButtonHeight) * 0.5f);

            bool showAlt = show && HasAlternate;
            _alternateButton.IsVisible = showAlt;
            _alternateButton.IsEnabled = showAlt;
            if (!HasAlternate)
                return;

            string label = Loc.T(AlternateLabel!);
            _alternateButton.Text = label;
            _alternateButton.Tooltip = Loc.T("Open without loading the last scene");
            Font? font = GameUI.CurrentFont;
            _alternateWidth = 168f;
            if (font != null)
                _alternateWidth = Math.Clamp(font.MeasureString(label, AlternateTextScale).X + 22f, 140f, 210f);
            _alternateButton.TextScale = AlternateTextScale;
            _alternateButton.Size = new Vector2(_alternateWidth, RunButtonHeight);
            _alternateButton.Position = new Vector2(
                _runButton.Position.X - AlternateGap - _alternateWidth,
                _runButton.Position.Y);
        }

        private float RevealedActionWidth()
        {
            if (_runReveal <= 0.02f)
                return 0f;
            float width = RunButtonWidth;
            if (HasAlternate)
                width += AlternateGap + _alternateWidth;
            return width;
        }

        public override void OnDoubleClick(MouseButton button)
        {
            if (button == MouseButton.Left)
                OnOpen?.Invoke();
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            float radius = 6f;
            if (IsSelected)
            {
                Vector4 fill = theme?.HubSidebarSelectedBgColor ?? new Vector4(1f, 1f, 1f, 0.08f);
                renderer.DrawRoundedRect(Vector2.Zero, Size, fill, radius, BlendMode.Alpha);
                renderer.DrawRect(new Vector2(0f, 8f), new Vector2(3f, Size.Y - 16f), Accent.W > 0.01f ? Accent : (theme?.HubAccentColor ?? Vector4.One), null, BlendMode.Alpha);
            }
            else if (_isHovered || _runButton.IsHovered || _alternateButton.IsHovered)
            {
                renderer.DrawRoundedRect(Vector2.Zero, Size, theme?.HubSidebarHoverBgColor ?? new Vector4(1f, 1f, 1f, 0.05f), radius, BlendMode.Alpha);
            }

            Font? drawFont = theme?.Font ?? font ?? GameUI.CurrentFont;
            float icon = 22f;
            Vector2 iconPos = new Vector2(16f, (Size.Y - icon) * 0.5f);
            Vector4 iconTint = theme?.HubCardTitleTextColor ?? Vector4.One;
            if (Icon != null)
                renderer.DrawRect(iconPos, new Vector2(icon, icon), iconTint, Icon, BlendMode.Alpha);

            if (drawFont == null)
            {
                base.OnRender(renderer, font);
                return;
            }

            string title = Loc.T(Title);
            string desc = Loc.T(Description);
            const float titleScale = 0.78f;
            const float descScale = 0.66f;
            float textX = 48f;
            float titleY = 12f + drawFont.Ascent * titleScale;

            float rightReserve = RunButtonPad + RevealedActionWidth() + (RevealedActionWidth() > 0f ? 8f : 0f) + (IsPinned ? 16f : 0f);
            float maxW = Math.Max(20f, Size.X - textX - rightReserve);
            title = Clip(drawFont, title, titleScale, maxW);
            drawFont.DrawString(renderer, title, new Vector2(textX, titleY), titleScale, theme?.HubCardTitleTextColor ?? Vector4.One);

            string clipped = Clip(drawFont, desc, descScale, maxW);
            float descY = titleY + drawFont.Height * titleScale * 0.15f + drawFont.Ascent * descScale;
            drawFont.DrawString(renderer, clipped, new Vector2(textX, descY), descScale, theme?.HubCardDescTextColor ?? new Vector4(0.7f, 0.72f, 0.76f, 1f));

            if (IsPinned)
            {
                Vector4 pin = theme?.HubAccentColor ?? Accent;
                float pinX = Size.X - RunButtonPad - (RevealedActionWidth() > 0f ? RevealedActionWidth() + 10f : 0f) - 6f;
                renderer.DrawRect(new Vector2(pinX, (Size.Y - 6f) * 0.5f), new Vector2(6f, 6f), pin, null, BlendMode.Alpha);
            }

            base.OnRender(renderer, font);
        }

        private static string Clip(Font font, string text, float scale, float maxW)
        {
            if (font.MeasureString(text, scale).X <= maxW)
                return text;
            const string ellipsis = "…";
            int lo = 0, hi = text.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                string candidate = text.Substring(0, mid) + ellipsis;
                if (font.MeasureString(candidate, scale).X <= maxW)
                    lo = mid;
                else
                    hi = mid - 1;
            }
            return lo <= 0 ? ellipsis : text.Substring(0, lo) + ellipsis;
        }
    }

    internal sealed class EditorHubDetailPane : UIControl
    {
        public Action? OnOpen { get; set; }
        public Action? OnAlternateOpen { get; set; }
        public Action? OnTogglePin { get; set; }

        private readonly TextButton _openBtn;
        private readonly TextButton _alternateBtn;
        private readonly TextButton _pinBtn;
        private EditorHubView.WorkspaceDef? _workspace;
        private bool _pinned;

        public EditorHubDetailPane()
        {
            AcceptsChildren = true;
            CanBeEdited = true;
            _openBtn = new TextButton
            {
                Text = Loc.T("Open"),
                Size = new Vector2(160, 34),
                TextScale = 0.82f,
                ShowBody = true,
                HorizontalAlignment = UIAlignment.Center
            };
            _openBtn.OnClick = () => OnOpen?.Invoke();
            AddChild(_openBtn);

            _alternateBtn = new TextButton
            {
                Text = Loc.T("Run With New Scene"),
                Size = new Vector2(160, 34),
                TextScale = 0.72f,
                ShowBody = true,
                HorizontalAlignment = UIAlignment.Center,
                IsVisible = false,
                Tooltip = Loc.T("Open without loading the last scene")
            };
            _alternateBtn.OnClick = () => OnAlternateOpen?.Invoke();
            AddChild(_alternateBtn);

            _pinBtn = new TextButton
            {
                Text = Loc.T("Pin"),
                Size = new Vector2(160, 30),
                TextScale = 0.74f,
                ShowBody = true,
                HorizontalAlignment = UIAlignment.Center
            };
            _pinBtn.OnClick = () => OnTogglePin?.Invoke();
            AddChild(_pinBtn);
        }

        public void Bind(EditorHubView.WorkspaceDef? workspace, bool pinned)
        {
            _workspace = workspace;
            _pinned = pinned;
            bool has = workspace != null;
            bool alternate = has && !string.IsNullOrEmpty(workspace!.AlternateOpenLabel);
            _openBtn.IsVisible = has;
            _openBtn.IsEnabled = has;
            _alternateBtn.IsVisible = alternate;
            _alternateBtn.IsEnabled = alternate;
            _pinBtn.IsVisible = has;
            _pinBtn.IsEnabled = has;
            RefreshLanguage();
        }

        public void RefreshLanguage()
        {
            _openBtn.Text = Loc.T("Open");
            _alternateBtn.Text = Loc.T(string.IsNullOrEmpty(_workspace?.AlternateOpenLabel)
                ? "Run With New Scene"
                : _workspace.AlternateOpenLabel);
            _alternateBtn.Tooltip = Loc.T("Open without loading the last scene");
            _pinBtn.Text = _pinned ? Loc.T("Unpin") : Loc.T("Pin");
            _pinBtn.Tooltip = _pinned ? Loc.T("Remove from pinned") : Loc.T("Keep at the top of the list");
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            float btnW = Math.Max(120f, Size.X - 48f);
            bool alternate = _alternateBtn.IsVisible;
            _openBtn.Size = new Vector2(btnW, 34f);
            _alternateBtn.Size = new Vector2(btnW, 34f);
            _pinBtn.Size = new Vector2(btnW, 30f);
            _pinBtn.Position = new Vector2(24f, Size.Y - 54f);
            _openBtn.Position = new Vector2(24f, Size.Y - (alternate ? 138f : 96f));
            _alternateBtn.Position = new Vector2(24f, Size.Y - 96f);
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            Font? drawFont = theme?.Font ?? font ?? GameUI.CurrentFont;
            if (_workspace == null)
            {
                if (drawFont != null)
                {
                    drawFont.DrawString(renderer, Loc.T("Select a workspace"), new Vector2(24f, 40f), 0.78f,
                        theme?.HubMutedTextColor ?? new Vector4(0.55f, 0.58f, 0.64f, 1f));
                }
                base.OnRender(renderer, font);
                return;
            }

            Vector4 accent = _workspace.Accent;
            renderer.DrawRect(new Vector2(24f, 28f), new Vector2(36f, 3f), accent, null, BlendMode.Alpha);

            if (_workspace.Icon != null)
            {
                renderer.DrawRect(new Vector2(24f, 44f), new Vector2(36f, 36f),
                    theme?.HubCardTitleTextColor ?? Vector4.One, _workspace.Icon, BlendMode.Alpha);
            }

            if (drawFont != null)
            {
                float titleY = 96f + drawFont.Ascent * 1.05f;
                drawFont.DrawString(renderer, Loc.T(_workspace.Title), new Vector2(24f, titleY), 1.05f,
                    theme?.HubTitleTextColor ?? Vector4.One);

                string cat = CategoryName(_workspace.Category);
                float catY = titleY + drawFont.Height * 1.05f + 6f;
                drawFont.DrawString(renderer, cat, new Vector2(24f, catY), 0.68f,
                    theme?.HubAccentColor ?? accent);

                DrawWrapped(renderer, drawFont, Loc.T(_workspace.Description),
                    new Vector2(24f, catY + 28f), Size.X - 48f, 0.74f,
                    theme?.HubSubtitleTextColor ?? new Vector4(0.7f, 0.72f, 0.76f, 1f));
            }

            base.OnRender(renderer, font);
        }

        private static string CategoryName(EditorHubCategory category) => category switch
        {
            EditorHubCategory.Scene => Loc.T("Scene & World"),
            EditorHubCategory.Shading => Loc.T("Shading & Effects"),
            EditorHubCategory.UI => Loc.T("UI & Scripting"),
            EditorHubCategory.Project => Loc.T("Project"),
            EditorHubCategory.Procedural => Loc.T("Procedural Editors"),
            EditorHubCategory.Development => Loc.T("Development"),
            _ => Loc.T("All Workspaces")
        };

        private static void DrawWrapped(Draw2D renderer, Font font, string text, Vector2 origin, float maxW, float scale, Vector4 color)
        {
            var words = text.Split(' ');
            string line = "";
            float y = origin.Y;
            float lineH = font.Height * scale + 3f;
            foreach (var word in words)
            {
                string next = line.Length == 0 ? word : line + " " + word;
                if (font.MeasureString(next, scale).X > maxW && line.Length > 0)
                {
                    font.DrawString(renderer, line, new Vector2(origin.X, y), scale, color);
                    y += lineH;
                    line = word;
                }
                else
                    line = next;
            }
            if (line.Length > 0)
                font.DrawString(renderer, line, new Vector2(origin.X, y), scale, color);
        }
    }
}
