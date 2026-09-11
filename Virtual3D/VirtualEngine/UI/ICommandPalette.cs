using Virtual3D.Draw;
using Virtual3D.Input;
using Virtual3D.Core;
using Virtual3D.States;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Virtual3D.UI
{
    public class CommandItem
    {
        public string Name { get; set; } = "";
        public string Category { get; set; } = "";
        public Action Action { get; set; } = () => {};
    }

    public class ICommandPalette : UIControl
    {
        public static readonly List<CommandItem> GlobalCommands = new List<CommandItem>();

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
            Size = new Vector2(400, 300);
            BackgroundColor = new Vector4(0.1f, 0.1f, 0.12f, 0.98f);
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
            AddCommand("Themes: Switch to Dark Theme", () => { GameUI.CurrentTheme = ThemeFactory.Create(ThemeKind.Dark); SaveTheme(ThemeKind.Dark); });
            AddCommand("Themes: Switch to Dark Flat Theme", () => { GameUI.CurrentTheme = ThemeFactory.Create(ThemeKind.DarkFlat); SaveTheme(ThemeKind.DarkFlat); });
            AddCommand("Themes: Switch to Light Theme", () => { GameUI.CurrentTheme = ThemeFactory.Create(ThemeKind.Light); SaveTheme(ThemeKind.Light); });
            AddCommand("Themes: Switch to Light Flat Theme", () => { GameUI.CurrentTheme = ThemeFactory.Create(ThemeKind.LightFlat); SaveTheme(ThemeKind.LightFlat); });
            AddCommand("Themes: Switch to Arcade Theme", () => { GameUI.CurrentTheme = ThemeFactory.Create(ThemeKind.Arcade); SaveTheme(ThemeKind.Arcade); });
            AddCommand("Themes: Switch to Sky Theme", () => { GameUI.CurrentTheme = ThemeFactory.Create(ThemeKind.Sky); SaveTheme(ThemeKind.Sky); });
            AddCommand("Themes: Switch to Beauty Theme", () => { GameUI.CurrentTheme = ThemeFactory.Create(ThemeKind.Beauty); SaveTheme(ThemeKind.Beauty); });
            AddCommand("Themes: Switch to Station Theme", () => { GameUI.CurrentTheme = ThemeFactory.Create(ThemeKind.Station); SaveTheme(ThemeKind.Station); });
            AddCommand("Themes: Switch to One Theme", () => { GameUI.CurrentTheme = ThemeFactory.Create(ThemeKind.One); SaveTheme(ThemeKind.One); });
            AddCommand("Themes: Switch to Dark Pro Theme", () => { GameUI.CurrentTheme = ThemeFactory.Create(ThemeKind.DarkPro); SaveTheme(ThemeKind.DarkPro); });
            AddCommand("Themes: Switch to Metal Theme", () => { GameUI.CurrentTheme = ThemeFactory.Create(ThemeKind.Metal); SaveTheme(ThemeKind.Metal); });
            AddCommand("Themes: Switch to Solid Theme", () => { GameUI.CurrentTheme = ThemeFactory.Create(ThemeKind.Solid); SaveTheme(ThemeKind.Solid); });

            // Undo / Redo
            AddCommand("Edit: Undo", () => HistoryManager.Undo());
            AddCommand("Edit: Redo", () => HistoryManager.Redo());
            AddCommand("System: Clear UI Interaction Statics", () => GameUI.ClearStatics());

            // Pull dynamically registered commands from YEditor
            foreach (var cmd in GlobalCommands)
            {
                if (!_commands.Any(c => c.Name == cmd.Name))
                {
                    _commands.Add(cmd);
                }
            }
        }

        private void AddCommand(string name, Action action)
        {
            _commands.Add(new CommandItem { Name = name, Action = action });
        }

        private void SaveTheme(ThemeKind kind)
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
            Console.WriteLine($"[ICommandPalette] UpdateSearch text='{text}', commands count={_commands.Count}");
            _listContainer.ClearChildren();

            if (string.IsNullOrWhiteSpace(text))
            {
                _filteredCommands = _commands.ToList();
            }
            else
            {
                _filteredCommands = _commands
                    .Where(c => c.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }

            foreach (var cmd in _filteredCommands)
            {
                var btn = new IButton
                {
                    Text = cmd.Name,
                    Size = new Vector2(Size.X - 16, 24),
                    TextScale = 0.8f,
                    OnClick = () => { cmd.Action(); Close(); },
                    BackgroundColor = new Vector4(0.15f, 0.15f, 0.18f, 1.0f),
                    HoverColor = new Vector4(0.25f, 0.35f, 0.5f, 1.0f)
                };
                _listContainer.AddChild(btn, false);
            }

            float contentH = _listContainer.GetContentHeight();
            _listContainer.Size = new Vector2(Size.X, contentH);
        }

        private void TryExecuteFirst()
        {
            if (_filteredCommands.Count > 0)
            {
                _filteredCommands[0].Action();
                Close();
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
            float radius = 8.0f;
            renderer.DrawRoundedRect(Vector2.Zero, Size, BackgroundColor, radius);
            renderer.DrawRoundedRectOutline(Vector2.Zero, Size, GameUI.CurrentTheme.SplitterHoverColor, radius, 2.0f);
            base.OnRender(renderer, font);
        }
    }
}
