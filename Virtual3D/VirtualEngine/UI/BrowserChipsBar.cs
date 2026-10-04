using System;
using System.Collections.Generic;
using System.IO;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.UI;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Shared recent + favorite folder chips for <see cref="FileBrowserWindow"/> /
    /// <see cref="FolderBrowserWindow"/> (Content Browser–style).
    /// </summary>
    internal sealed class BrowserChipsBar
    {
        public const float BarHeight = 34f;
        public const float PanelInset = 1f;

        private readonly IToolBar _bar;
        private readonly FolderBrowserInsetPanel _panel;
        private IVerticalMenu? _contextMenu;
        private Action<string>? _onNavigate;

        public FolderBrowserInsetPanel Panel => _panel;
        public IToolBar Bar => _bar;
        public bool IsVisible => _panel.IsVisible;

        public BrowserChipsBar(Action<string> onNavigate)
        {
            _onNavigate = onNavigate ?? throw new ArgumentNullException(nameof(onNavigate));

            _panel = new FolderBrowserInsetPanel
            {
                Size = new Vector2(680, BarHeight + PanelInset * 2f),
                IsVisible = false
            };

            _bar = new IToolBar
            {
                Position = new Vector2(PanelInset, PanelInset),
                Size = new Vector2(676, BarHeight),
                PaddingLeft = 6f,
                PaddingRight = 6f,
                PaddingTop = 3f,
                Interval = 4f,
                AutoSizeTools = false,
                CanBeEdited = false,
                Name = "BrowserChipsBar"
            };

            _panel.AddChild(_bar);
        }

        public void SetNavigate(Action<string> onNavigate)
            => _onNavigate = onNavigate ?? throw new ArgumentNullException(nameof(onNavigate));

        public void Layout(float innerW)
        {
            _panel.Size = new Vector2(innerW, BarHeight + PanelInset * 2f);
            _bar.Size = new Vector2(Math.Max(1f, innerW - PanelInset * 2f), BarHeight);
            _bar.Position = new Vector2(PanelInset, PanelInset);
            if (_panel.IsVisible)
                _bar.Relayout();
        }

        public void Rebuild()
        {
            _bar.ClearChildren();

            var font = GameUI.CurrentFont;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string path in BrowserPathMemory.GetRecentFolders())
            {
                if (!Directory.Exists(path) || !seen.Add(path))
                    continue;

                string capture = path;
                string label = FolderLabel(path);
                var chip = new ContentFavoriteChip
                {
                    Label = label,
                    Icon = ProceduralIcons.FolderGlyph32,
                    Tooltip = $"Recent\n{capture}\nClick to open · Right-click to remove"
                };
                chip.RecalcWidths(font);
                chip.OnClick = () => _onNavigate?.Invoke(capture);
                chip.OnRightClick = () =>
                {
                    if (BrowserPathMemory.RemoveRecentFolder(capture))
                        Rebuild();
                };
                _bar.AddTool(chip);
            }

            foreach (string path in BrowserFavorites.GetFolders())
            {
                if (!Directory.Exists(path))
                {
                    BrowserFavorites.Remove(path);
                    continue;
                }

                if (!seen.Add(path))
                    continue;

                string capture = path;
                string label = FolderLabel(path);
                var chip = new ContentFavoriteChip
                {
                    Label = label,
                    Icon = ProceduralIcons.FolderGlyph32,
                    Tooltip = $"Favorite\n{capture}\nClick to open · Right-click to remove"
                };
                chip.RecalcWidths(font);
                chip.OnClick = () => _onNavigate?.Invoke(capture);
                chip.OnRightClick = () =>
                {
                    if (BrowserFavorites.Remove(capture))
                        Rebuild();
                };
                _bar.AddTool(chip);
            }

            bool show = _bar.Children.Count > 0;
            _panel.IsVisible = show;
            if (show)
                _bar.Relayout();
        }

        public void ShowFolderContextMenu(string folderPath, Vector2 screenPos, GameUI? ownerUi)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
                return;

            string full;
            try
            {
                full = Path.GetFullPath(folderPath);
            }
            catch
            {
                return;
            }

            if (_contextMenu == null)
                _contextMenu = new IVerticalMenu();

            _contextMenu.ClearChildren();

            bool isFav = BrowserFavorites.Contains(full);
            if (isFav)
            {
                _contextMenu.AddItem(new IMenuItem("Remove from Favs", () =>
                {
                    GameUI.ActiveContextMenu = null;
                    if (BrowserFavorites.Remove(full))
                        Rebuild();
                }));
            }
            else
            {
                _contextMenu.AddItem(new IMenuItem("Add to Favs", () =>
                {
                    GameUI.ActiveContextMenu = null;
                    if (BrowserFavorites.Add(full))
                        Rebuild();
                }));
            }

            if (ownerUi != null && !ownerUi.Roots.Contains(_contextMenu))
                ownerUi.AddControl(_contextMenu);

            _contextMenu.Open(screenPos);
            _contextMenu.Focus();
        }

        private static string FolderLabel(string path)
        {
            string name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!string.IsNullOrEmpty(name))
                return name;

            // Drive roots → "C:"
            return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }
}
