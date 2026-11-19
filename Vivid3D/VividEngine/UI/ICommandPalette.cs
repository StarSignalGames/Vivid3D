using Vivid3D.Draw;
using Vivid3D.Input;
using Vivid3D.Core;
using Vivid3D.States;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Vivid3D.UI
{
    public class CommandItem
    {
        public string Name { get; set; } = "";
        public string Category { get; set; } = "";
        /// <summary>Go, Edit, View, or a custom group. Empty derives from the name prefix.</summary>
        public string Group { get; set; } = "";
        /// <summary>Shown on the right of the row, e.g. Ctrl+Z.</summary>
        public string Shortcut { get; set; } = "";
        public Action Action { get; set; } = () => {};
    }

    public class ICommandPalette : UIControl
    {
        public static readonly List<CommandItem> GlobalCommands = new List<CommandItem>();
        private static readonly List<string> RecentNames = new List<string>();

        private TextInput _searchBar;
        private IScrollContainer _scroller;
        private IVBox _listContainer;
        private List<CommandItem> _commands = new List<CommandItem>();
        private List<CommandItem> _filteredCommands = new List<CommandItem>();

        private void Close()
        {
            if (OwnerUI != null)
            {
                OwnerUI.Overlays.Remove(this);
                OwnerUI = null;
            }
            GameUI.RemoveFromParent(this);
        }

        public ICommandPalette()
        {
            Size = new Vector2(480, 360);
            BackgroundColor = Vector4.Zero;
            ClipsContent = true;

            // Center to the top of the window
            var screen = GameManager.ScreenSize;
            if (screen.X > 0 && screen.Y > 0)
            {
                Position = new Vector2((screen.X - Size.X) * 0.5f, 50f);
            }
            else
            {
                Position = new Vector2(200, 50f);
            }

            // Populate all commands
            PopulateCommands();

            _searchBar = new TextInput
            {
                Placeholder = "Search commands...",
                Size = new Vector2(Size.X - 20, 26),
                Position = new Vector2(10, 10),
                HorizontalAnchor = UIAnchorX.Stretch,
                ClipsContent = true
            };
            _searchBar.OnTextChanged = (text) => UpdateSearch(text);
            _searchBar.OnEnter = (text) => TryExecuteFirst();
            AddChild(_searchBar, false);

            _scroller = new IScrollContainer
            {
                Position = new Vector2(0, 45),
                Size = new Vector2(Size.X, Size.Y - 45),
                HorizontalAnchor = UIAnchorX.Stretch,
                VerticalAnchor = UIAnchorY.Stretch,
                ClipsContent = true
            };
            
            _listContainer = new IVBox { Interval = 2, Padding = new Vector4(4), AutoSizeChildren = false, ClipsContent = true };
            _scroller.SetContent(_listContainer);
            AddChild(_scroller, false);

            UpdateSearch("");
        }

        public override void OnFocused()
        {
            base.OnFocused();
            GameUI.FocusedControl = _searchBar;
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            var screen = GameManager.ScreenSize;
            if (screen.X > 0 && screen.Y > 0)
            {
                Position = new Vector2((screen.X - Size.X) * 0.5f, 50f);
            }

            // Write temporary coordinate debugging to file
            if (EngineDiagnostics.EnableFileLogs)
            {
                try
                {
                    System.IO.File.WriteAllText("command_palette_debug.txt",
                        $"Time: {DateTime.Now:HH:mm:ss.fff}\n" +
                        $"Palette: Pos={Position}, Size={Size}\n" +
                        $"SearchBar: Pos={_searchBar.Position}, Parent={_searchBar.Parent?.GetType().Name}\n" +
                        $"Scroller: Pos={_scroller.Position}, ContentSize={_scroller.Content?.Size}\n");
                }
                catch { }
            }
        }

        private void PopulateCommands()
        {
            // Core library commands
            AddCommand("Themes: Switch to Modern Light", () => { GameUI.CurrentTheme = ThemeFactory.CreateEditor(EditorThemeKind.ModernLight); SaveTheme(EditorThemeKind.ModernLight); }, group: "View");
            AddCommand("Themes: Switch to Modern Dark", () => { GameUI.CurrentTheme = ThemeFactory.CreateEditor(EditorThemeKind.ModernDark); SaveTheme(EditorThemeKind.ModernDark); }, group: "View");
            AddCommand("Themes: Switch to Modern Blue Dark", () => { GameUI.CurrentTheme = ThemeFactory.CreateEditor(EditorThemeKind.ModernBlueDark); SaveTheme(EditorThemeKind.ModernBlueDark); }, group: "View");
            AddCommand("Themes: Switch to Modern Blue Light", () => { GameUI.CurrentTheme = ThemeFactory.CreateEditor(EditorThemeKind.ModernBlueLight); SaveTheme(EditorThemeKind.ModernBlueLight); }, group: "View");

            AddCommand("Edit: Undo", () => HistoryManager.Undo(), "Ctrl+Z", "Edit");
            AddCommand("Edit: Redo", () => HistoryManager.Redo(), "Ctrl+Y", "Edit");
            AddCommand("System: Clear UI Interaction Statics", () => GameUI.ClearStatics(), group: "Edit");

            // Pull dynamically registered commands from YEditor
            foreach (var cmd in GlobalCommands)
            {
                if (!_commands.Any(c => c.Name == cmd.Name))
                {
                    _commands.Add(cmd);
                }
            }
        }

        private void AddCommand(string name, Action action, string shortcut = "", string group = "")
        {
            _commands.Add(new CommandItem { Name = name, Action = action, Shortcut = shortcut, Group = group });
        }

        private static string GroupOf(CommandItem cmd)
        {
            if (!string.IsNullOrWhiteSpace(cmd.Group))
                return cmd.Group;
            int colon = cmd.Name.IndexOf(':');
            if (colon <= 0)
                return "Edit";
            string head = cmd.Name.Substring(0, colon).Trim();
            return head switch
            {
                "Workspace" => "Go",
                "Themes" => "View",
                "System" => "Edit",
                _ => head
            };
        }

        private static string LabelOf(CommandItem cmd)
        {
            int colon = cmd.Name.IndexOf(':');
            return colon > 0 ? cmd.Name.Substring(colon + 1).Trim() : cmd.Name;
        }

        private static void Remember(CommandItem cmd)
        {
            RecentNames.Remove(cmd.Name);
            RecentNames.Insert(0, cmd.Name);
            if (RecentNames.Count > 6)
                RecentNames.RemoveAt(RecentNames.Count - 1);
        }

        private void SaveTheme(EditorThemeKind kind)
        {
            try
            {
                string themeInfoPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "currenttheme.info");
                System.IO.File.WriteAllText(themeInfoPath, kind.ToString());
            }
            catch {}
        }

        private void UpdateSearch(string text)
        {
            _listContainer.ClearChildren();
            _filteredCommands.Clear();

            if (string.IsNullOrWhiteSpace(text))
            {
                var recent = new List<CommandItem>();
                foreach (string name in RecentNames)
                {
                    CommandItem? cmd = _commands.FirstOrDefault(c => c.Name == name);
                    if (cmd != null)
                        recent.Add(cmd);
                }
                if (recent.Count > 0)
                    AddGroup("Recent", recent);

                foreach (string group in OrderedGroups(_commands))
                    AddGroup(group, _commands.Where(c => GroupOf(c) == group).ToList());
            }
            else
            {
                _filteredCommands = _commands
                    .Where(c => c.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
                        || GroupOf(c).Contains(text, StringComparison.OrdinalIgnoreCase)
                        || c.Shortcut.Contains(text, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                foreach (var cmd in _filteredCommands)
                    AddRow(cmd);
            }

            float contentH = Math.Max(28f, _listContainer.GetContentHeight());
            _listContainer.Size = new Vector2(Size.X, contentH);
            float height = Math.Clamp(56f + contentH, 140f, 460f);
            Size = new Vector2(480f, height);
        }

        private static IEnumerable<string> OrderedGroups(List<CommandItem> commands)
        {
            string[] preferred = { "Go", "Edit", "View" };
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string name in preferred)
            {
                if (commands.Any(c => GroupOf(c) == name))
                {
                    seen.Add(name);
                    yield return name;
                }
            }
            foreach (string name in commands.Select(GroupOf).Distinct().OrderBy(n => n, StringComparer.Ordinal))
            {
                if (seen.Add(name))
                    yield return name;
            }
        }

        private void AddGroup(string title, List<CommandItem> commands)
        {
            if (commands.Count == 0)
                return;
            _listContainer.AddChild(new PaletteHeader(title) { Size = new Vector2(Size.X - 16f, 18f) }, false);
            foreach (var cmd in commands)
                AddRow(cmd);
        }

        private void AddRow(CommandItem cmd)
        {
            if (!_filteredCommands.Contains(cmd))
                _filteredCommands.Add(cmd);
            var row = new PaletteRow(LabelOf(cmd), cmd.Shortcut)
            {
                Size = new Vector2(Size.X - 16f, 28f)
            };
            row.OnClick = () =>
            {
                Remember(cmd);
                cmd.Action();
                Close();
            };
            _listContainer.AddChild(row, false);
        }

        private void TryExecuteFirst()
        {
            if (_filteredCommands.Count > 0)
            {
                Remember(_filteredCommands[0]);
                _filteredCommands[0].Action();
                Close();
            }
        }

        private sealed class PaletteHeader : UIControl
        {
            private readonly string _title;
            public PaletteHeader(string title) { _title = title; CanFocus = false; IsEnabled = false; }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                Font? draw = font ?? GameUI.CurrentTheme.Font ?? GameUI.CurrentFont;
                if (draw == null)
                    return;
                var theme = GameUI.CurrentTheme;
                float scale = 0.62f;
                float y = (Size.Y - draw.Height * scale) * 0.5f + draw.Ascent * scale;
                draw.DrawString(renderer, _title.ToUpperInvariant(), new Vector2(8f, y), scale, theme.PropListHeaderTextColor);
            }
        }

        private sealed class PaletteRow : UIControl
        {
            private readonly string _label;
            private readonly string _shortcut;
            public Action? OnClick { get; set; }

            public PaletteRow(string label, string shortcut)
            {
                _label = label;
                _shortcut = shortcut;
            }

            public override void OnMouseDown(MouseButton button)
            {
                base.OnMouseDown(button);
                if (button == MouseButton.Left)
                    OnClick?.Invoke();
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                var theme = GameUI.CurrentTheme;
                if (IsHovered)
                    renderer.DrawRoundedRect(new Vector2(2f, 1f), new Vector2(Size.X - 4f, Size.Y - 2f), theme.MenuHoverBgColor, 5f);
                Font? draw = font ?? theme.Font ?? GameUI.CurrentFont;
                if (draw == null)
                    return;
                const float scale = 0.78f;
                float y = (Size.Y - draw.Height * scale) * 0.5f + draw.Ascent * scale;
                draw.DrawString(renderer, _label, new Vector2(10f, y), scale, theme.TextColor);
                if (!string.IsNullOrEmpty(_shortcut))
                {
                    Vector2 m = draw.MeasureString(_shortcut, 0.66f);
                    draw.DrawString(renderer, _shortcut, new Vector2(Size.X - m.X - 10f, y), 0.66f, theme.PropListHeaderTextColor);
                }
            }
        }

        public override bool ProcessInput(bool inputConsumed = false)
        {
            if (GameInput.IsKeyPressed(Keys.Escape))
            {
                Close();
                return true;
            }

            // Click outside bounds auto-closes
            bool isInside = UpdateLocalMouseHit();
            bool isMouseClick = GameInput.IsButtonPressed((int)MouseButton.Left) ||
                               GameInput.IsButtonPressed((int)MouseButton.Right);

            if (isMouseClick && !isInside)
            {
                Close();
                return false;
            }

            return base.ProcessInput(inputConsumed);
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            float radius = theme.FlatChrome ? 10f : 8f;
            Vector4 bg = theme.MenuBgColor;
            if (theme.FlatChrome)
                renderer.DrawRoundedRect(new Vector2(0f, 4f), Size + new Vector2(0f, 3f),
                    new Vector4(0f, 0f, 0f, theme.IsLight ? 0.12f : 0.38f), radius + 2f);
            renderer.DrawRoundedRect(Vector2.Zero, Size, bg, radius);
            renderer.DrawRoundedRectOutline(Vector2.Zero, Size, theme.DropdownBorderColor, radius, theme.FlatChrome ? 1f : 2f);
            base.OnRender(renderer, font);
        }
    }
}
