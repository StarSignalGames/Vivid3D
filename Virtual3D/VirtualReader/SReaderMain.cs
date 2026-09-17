using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Core;
using Virtual3D.Documents;
using Virtual3D.Draw;
using Virtual3D.Input;
using Virtual3D.States;
using Virtual3D.UI;
using VirtualEditor.UI;
using VirtualReader.UI;
using Font = Virtual3D.Draw.Font;
using Keys = OpenTK.Windowing.GraphicsLibraryFramework.Keys;

namespace VirtualReader
{
    public class SReaderMain : State
    {
        private Draw2D? _renderer;
        private IWindow? _shell;
        private IMainMenu? _mainMenu;
        private IToolBar? _toolBar;
        private ISplitter? _splitter;
        private IndexTreeView? _index;
        private PageView? _page;
        private IMenuItem? _toggleIndexItem;
        private readonly List<IMenuItem> _themeItems = new();
        private bool _indexVisible = true;
        private float _savedIndexPixels = 280f;
        private MX? _document;
        private int _pageIndex = -1;

        public override void InitState()
        {
            base.InitState();

            _renderer = new Draw2D(Window.ClientSize.X, Window.ClientSize.Y);
            LoadSavedTheme();
            LoadUiFont();

            _shell = new IWindow
            {
                Title = "VirtualReader",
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
                GlassTitleBar = false,
                GlassContent = false,
                DisableScrollbar = true
            };

            BuildMenu();
            BuildToolbar();

            _index = new IndexTreeView();
            _index.OnSelectionChanged = OnIndexSelected;

            _page = new PageView();
            _page.OnNavigate = NavigateHref;
            _page.ShowNoDocument();

            _splitter = new ISplitter
            {
                Orientation = SplitterOrientation.Horizontal,
                SplitPoint = 0.22f,
                KeepSplitPointFixed = true,
                MinChildSize = 160f,
                ManagesOwnSize = true
            };
            _splitter.Control1 = _index;
            _splitter.Control2 = _page;
            _shell.AddChild(_splitter);

            UI.AddControl(_shell);
            LayoutShell();

            if (!string.IsNullOrWhiteSpace(StartupOptions.DocumentPath))
            {
                string path = StartupOptions.DocumentPath;
                StartupOptions.DocumentPath = null;
                LoadDocument(path);
            }
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);
            LayoutShell();

            bool ctrl = GameInput.IsKeyDown(Keys.LeftControl) || GameInput.IsKeyDown(Keys.RightControl);
            if (ctrl && GameInput.IsKeyPressed(Keys.O))
                OpenDocument();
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
            LayoutShell();
        }

        private void BuildMenu()
        {
            var fileMenu = new IVerticalMenu();
            fileMenu.AddItem(new IMenuItem
            {
                Text = "Open...",
                Icon = ProceduralIcons.Load,
                ShortcutText = "Ctrl+O",
                OnClick = OpenDocument
            });
            fileMenu.AddSeparator();
            fileMenu.AddItem(new IMenuItem
            {
                Text = "Exit",
                Icon = ProceduralIcons.Exit,
                OnClick = ExitReader
            });

            var viewMenu = new IVerticalMenu();
            _toggleIndexItem = new IMenuItem
            {
                Text = "Toggle Index",
                IsCheckable = true,
                IsChecked = true,
                OnToggle = visible => SetIndexVisible(visible)
            };
            viewMenu.AddItem(_toggleIndexItem);

            var themeMenu = new IVerticalMenu();
            ThemeKind currentTheme = ThemeFactory.KindOf(GameUI.CurrentTheme);
            foreach (ThemeKind kind in Enum.GetValues<ThemeKind>())
            {
                ThemeKind captured = kind;
                var item = new IMenuItem
                {
                    Text = FormatThemeName(kind),
                    IsCheckable = true,
                    IsChecked = kind == currentTheme,
                    OnClick = () => ApplyTheme(captured)
                };
                _themeItems.Add(item);
                themeMenu.AddItem(item);
            }

            var toolsMenu = new IVerticalMenu();
            toolsMenu.AddItem(new IMenuItem
            {
                Text = "Theme",
                Icon = ProceduralIcons.Settings,
                SubMenu = themeMenu
            });

            _mainMenu = new IMainMenu
            {
                Size = new Vector2(Window.ClientSize.X, 24)
            };
            _mainMenu.AddItem(new IMenuItem { Text = "File", SubMenu = fileMenu });
            _mainMenu.AddItem(new IMenuItem { Text = "View", SubMenu = viewMenu });
            _mainMenu.AddItem(new IMenuItem { Text = "Tools", SubMenu = toolsMenu });
            _shell!.MainMenu = _mainMenu;
        }

        private void BuildToolbar()
        {
            _toolBar = new IToolBar
            {
                Size = new Vector2(Window.ClientSize.X, 36)
            };

            _toolBar.AddTool(new IButton
            {
                Icon = ProceduralIcons.Load,
                IconOnly = true,
                Size = new Vector2(28, 24),
                TintIcon = false,
                UseIconButtonStyle = true,
                Tooltip = "Open...",
                OnClick = OpenDocument
            });
            _toolBar.AddSeparator(10);
            _toolBar.AddTool(new IButton
            {
                Icon = ProceduralIcons.Back,
                IconOnly = true,
                Size = new Vector2(28, 24),
                TintIcon = false,
                UseIconButtonStyle = true,
                Tooltip = "Previous page",
                OnClick = PreviousPage
            });
            _toolBar.AddTool(new IButton
            {
                Icon = ProceduralIcons.Forward,
                IconOnly = true,
                Size = new Vector2(28, 24),
                TintIcon = false,
                UseIconButtonStyle = true,
                Tooltip = "Next page",
                OnClick = NextPage
            });

            _shell!.ToolBar = _toolBar;
        }

        private void ApplyTheme(ThemeKind kind)
        {
            GameUI.CurrentTheme = ThemeFactory.Create(kind);
            ProceduralIcons.InvalidateTransportIcons();

            string themeInfoPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "currenttheme.info");
            try
            {
                File.WriteAllText(themeInfoPath, kind.ToString());
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[VirtualReader] Failed to save currenttheme.info: {ex.Message}");
            }

            var kinds = Enum.GetValues<ThemeKind>();
            for (int i = 0; i < _themeItems.Count && i < kinds.Length; i++)
                _themeItems[i].IsChecked = kinds[i] == kind;
        }

        private static void LoadSavedTheme()
        {
            string themeInfoPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "currenttheme.info");
            if (File.Exists(themeInfoPath))
            {
                try
                {
                    string saved = File.ReadAllText(themeInfoPath).Trim();
                    if (Enum.TryParse(saved, out ThemeKind savedKind))
                    {
                        GameUI.CurrentTheme = ThemeFactory.Create(savedKind);
                        return;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[VirtualReader] Failed to read currenttheme.info: {ex.Message}");
                }
            }

            GameUI.CurrentTheme = ThemeFactory.Create(ThemeKind.Dark);
        }

        private static string FormatThemeName(ThemeKind kind)
            => Regex.Replace(kind.ToString(), "([a-z])([A-Z])", "$1 $2");

        private void LayoutShell()
        {
            if (_shell == null || _splitter == null)
                return;

            _shell.Size = new Vector2(Window.ClientSize.X, Window.ClientSize.Y);
            float offset = _shell.GetContentOffset();
            _splitter.Position = Vector2.Zero;
            _splitter.Size = new Vector2(Math.Max(0, _shell.Size.X - 2), Math.Max(0, _shell.Size.Y - offset));
        }

        private void SetIndexVisible(bool visible)
        {
            if (_splitter == null)
                return;

            _indexVisible = visible;
            if (_toggleIndexItem != null)
                _toggleIndexItem.IsChecked = visible;

            if (visible)
            {
                float restore = _savedIndexPixels > 1f ? _savedIndexPixels : 280f;
                _splitter.SplitPoint = restore;
            }
            else
            {
                float total = _splitter.Size.X;
                if (total > 1f && _splitter.SplitPoint > 0.01f)
                    _savedIndexPixels = _splitter.SplitPoint * total;
                _splitter.SplitPoint = 0f;
            }
        }

        private void OnIndexSelected(IndexEntry? entry)
        {
            if (_document == null || _page == null || entry == null)
                return;
            if (string.IsNullOrWhiteSpace(entry.PageId))
                return;
            ShowPageId(entry.PageId, entry.BlockId);
        }

        private void OpenDocument()
        {
            FileBrowser.Show(UI, new FileBrowserOptions
            {
                MemoryKey = "VirtualReader.Open",
                Title = "Open MX Document",
                Description = "Open an .mx document to begin.",
                Mode = FileBrowserMode.Open,
                ClampToProjectRoot = false,
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Filter = "*.mx",
                FilterDisplayName = "MX Documents",
                SelectButtonText = "Open"
            }, path =>
            {
                if (!string.IsNullOrWhiteSpace(path))
                    LoadDocument(path);
            });
        }

        private void LoadDocument(string path)
        {
            try
            {
                var doc = MX.Load(path);
                _document?.Dispose();
                _document = doc;
                _pageIndex = doc.Pages.Count > 0 ? 0 : -1;
                Window.Title = string.IsNullOrWhiteSpace(doc.Title) ? "VirtualReader" : $"VirtualReader — {doc.Title}";

                var tree = new List<IndexEntry>();
                foreach (var node in doc.Index)
                    tree.Add(FromIndex(node));
                _index?.SetEntries(tree);

                if (doc.Pages.Count > 0)
                {
                    ShowPage(doc.Pages[0], null);
                    _index?.SelectMatching(e => e.PageId == doc.Pages[0].Id, notify: false);
                }
                else
                {
                    _page?.ShowNoDocument();
                }
            }
            catch (OutOfMemoryException)
            {
                ShowOpenFailed(path, "This MX file is too large to load in one piece. Re-export the project audit so images are stored beside the document instead of inside the JSON.");
            }
            catch (Exception ex)
            {
                ShowOpenFailed(path, IsMemoryFailure(ex)
                    ? "This MX file is too large to load in one piece. Re-export the project audit so images are stored beside the document instead of inside the JSON."
                    : ex.Message);
            }
        }

        private void ShowOpenFailed(string path, string message)
        {
            Console.WriteLine($"[VirtualReader] Failed to open '{path}': {message}");
            var box = new IMessageBox("Open Failed", message);
            box.Position = new Vector2((Window.ClientSize.X - box.Size.X) * 0.5f, (Window.ClientSize.Y - box.Size.Y) * 0.5f);
            UI.AddControl(box);
        }

        private static bool IsMemoryFailure(Exception ex)
        {
            for (Exception? cur = ex; cur != null; cur = cur.InnerException)
            {
                if (cur is OutOfMemoryException)
                    return true;
                if (cur.Message.Contains("Insufficient memory", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static IndexEntry FromIndex(MxIndexNode node)
        {
            var entry = new IndexEntry
            {
                Title = node.Title,
                PageId = node.Page,
                BlockId = node.Block,
                IsExpanded = true
            };
            foreach (var child in node.Children)
                entry.Children.Add(FromIndex(child));
            return entry;
        }

        private void NavigateHref(string href)
        {
            if (_document == null)
                return;
            if (!_document.TryResolve(href, out var page, out var blockId) || page == null)
                return;
            ShowPage(page, blockId);
            _index?.SelectMatching(
                e => string.Equals(e.PageId, page.Id, StringComparison.OrdinalIgnoreCase)
                     && (blockId == null || string.Equals(e.BlockId, blockId, StringComparison.OrdinalIgnoreCase)),
                notify: false);
        }

        private void ShowPageId(string pageId, string? blockId)
        {
            var page = _document?.FindPage(pageId);
            if (page == null)
                return;
            ShowPage(page, blockId);
        }

        private void ShowPage(MxPage page, string? blockId)
        {
            if (_document == null || _page == null)
                return;
            _pageIndex = _document.Pages.IndexOf(page);
            _page.ShowPage(_document, page, blockId);
        }

        private void PreviousPage()
        {
            if (_document == null || _document.Pages.Count == 0)
                return;
            int next = _pageIndex <= 0 ? _document.Pages.Count - 1 : _pageIndex - 1;
            var page = _document.Pages[next];
            ShowPage(page, null);
            _index?.SelectMatching(e => e.PageId == page.Id, notify: false);
        }

        private void NextPage()
        {
            if (_document == null || _document.Pages.Count == 0)
                return;
            int next = _pageIndex >= _document.Pages.Count - 1 ? 0 : _pageIndex + 1;
            var page = _document.Pages[next];
            ShowPage(page, null);
            _index?.SelectMatching(e => e.PageId == page.Id, notify: false);
        }

        private void ExitReader()
        {
            Window.Close();
        }

        public override void DestroyState()
        {
            _page?.ShowNoDocument();
            _document?.Dispose();
            _document = null;
            base.DestroyState();
        }

        private static void LoadUiFont()
        {
            string uiDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "game", "UI");
            string[] fileCandidates =
            {
                Path.Combine(uiDir, "menufont.ttf"),
                Path.Combine(uiDir, "IBMPlexSans-Regular.ttf"),
                Path.Combine(uiDir, "Inter-Regular.ttf")
            };
            foreach (string fontPath in fileCandidates)
            {
                if (!File.Exists(fontPath))
                    continue;
                GameUI.CurrentFont = new Font(fontPath, 20);
                return;
            }

            GameUI.CurrentFont = ResourceManager.LoadFont("game/UI/menufont.ttf", 20)
                ?? ResourceManager.LoadFont("game/UI/IBMPlexSans-Regular.ttf", 20)
                ?? ResourceManager.LoadFont("game/UI/Inter-Regular.ttf", 20);
        }
    }
}
