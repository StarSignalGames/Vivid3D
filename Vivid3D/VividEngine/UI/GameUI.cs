using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Vivid3D.Draw;
using Vivid3D.Input;
using System;
using System.Collections.Generic;
using System.IO;
using OpenTK.Mathematics;
using Vivid3D.Core;
using Vivid3D.World;
using System.Linq;
using VirtualEditor.UI;

namespace Vivid3D.UI
{
    public class DragContent
    {
        public string FilePath { get; set; } = "";
        public string Text { get; set; } = "";
        public string Extension { get; set; } = "";
        public bool IsFolder { get; set; }
    }

    public class GameUI
    {
        /// <summary>Optional phrase localizer (wired by editor Loc). English keys pass through when unset.</summary>
        public static Func<string, string>? Localize { get; set; }

        public static string L(string english) => Localize?.Invoke(english) ?? english;

        public static string Lf(string englishFormat, params object[] args)
        {
            string format = L(englishFormat);
            if (args == null || args.Length == 0)
                return format;
            try
            {
                return string.Format(format, args);
            }
            catch (FormatException)
            {
                return format;
            }
        }

        public List<UIControl> Roots { get; } = new List<UIControl>();
        private IMainMenu? _mainMenu;
        public IMainMenu? MainMenu 
        { 
            get => _mainMenu;
            set 
            {
                _mainMenu = value;
                if (_mainMenu != null) 
                {
                    _mainMenu.OwnerUI = this;
                    AddRestoreInitialLayoutMenuItem(_mainMenu);
                    EnsureShellTitleBar();
                }
            }
        }

        private IEditorShellTitleBar? _shellTitleBar;
        /// <summary>Custom client caption when <see cref="IStateHost.UseCustomShellChrome"/> is on.</summary>
        public IEditorShellTitleBar? ShellTitleBar
        {
            get => _shellTitleBar;
            set
            {
                _shellTitleBar = value;
                if (_shellTitleBar != null)
                    _shellTitleBar.OwnerUI = this;
            }
        }

        /// <summary>
        /// True when this UI draws the editor's light shell caption.
        /// Nested play/game UIs (<see cref="UseGameChrome"/>) never own shell chrome even if
        /// their <see cref="Host"/> is the editor window.
        /// </summary>
        public bool UsesShellChrome =>
            Host != null && Host.UseCustomShellChrome && !UseGameChrome
            && ShellTitleBar != null && ShellTitleBar.IsVisible;

        /// <summary>Height of the custom title bar (0 when shell chrome is off).</summary>
        public float ShellTitleHeight =>
            UsesShellChrome ? IEditorShellTitleBar.BarHeight : 0f;

        /// <summary>
        /// Top padding reserved for the custom shell title bar. Fullscreen content, hub, and
        /// play chrome should start at <see cref="ContentOrigin"/> / use <see cref="LayoutShellContent"/>.
        /// </summary>
        public float ContentInsetTop => ShellTitleHeight;

        /// <summary>Top-left of the client area below the shell title (0,0 when chrome is off).</summary>
        public Vector2 ContentOrigin => new Vector2(0f, ContentInsetTop);

        /// <summary>Client size excluding the shell title bar strip.</summary>
        public Vector2 ContentSize
        {
            get
            {
                float w = Size.X > 1f ? Size.X : Math.Max(1f, Host?.ClientSize.X ?? 1f);
                float h = Size.Y > 1f ? Size.Y : Math.Max(1f, Host?.ClientSize.Y ?? 1f);
                return new Vector2(Math.Max(1f, w), Math.Max(1f, h - ContentInsetTop));
            }
        }

        /// <summary>
        /// Title + menu + top-docked toolbar height — for dock/solo insets.
        /// </summary>
        public float MeasureShellChromeTopInset()
        {
            float top = ShellTitleHeight;
            if (MainMenu != null && MainMenu.IsVisible)
                top += MainMenu.Size.Y;
            if (ToolBar != null && ToolBar.IsVisible && !ToolBar.IsFloating
                && ToolBar.DockEdge == ToolBarDockEdge.Top)
                top += ToolBar.MeasureDockSpan();
            return top;
        }

        public void EnsureShellTitleBar()
        {
            var host = Host ?? GameManager.StateHost;
            // Play/game surfaces share the editor Host but must not draw a second caption.
            if (host == null || !host.UseCustomShellChrome || UseGameChrome) return;
            if (Host == null) Host = host;
            if (_shellTitleBar != null) return;
            float w = Size.X > 1f ? Size.X : Math.Max(1, host.ClientSize.X);
            ShellTitleBar = new IEditorShellTitleBar
            {
                Position = Vector2.Zero,
                Size = new Vector2(w, IEditorShellTitleBar.BarHeight),
                IsVisible = true
            };
        }

        /// <summary>
        /// Positions a root control in the client area below the custom shell title bar.
        /// No-op offset when shell chrome is off (fills <paramref name="clientWidth"/>×<paramref name="clientHeight"/>).
        /// </summary>
        public void LayoutShellContent(UIControl control, float clientWidth, float clientHeight)
        {
            if (control == null) return;
            EnsureShellTitleBar();
            float top = ContentInsetTop;
            if (ShellTitleBar != null && Host != null && Host.UseCustomShellChrome && !UseGameChrome)
            {
                ShellTitleBar.IsVisible = true;
                ShellTitleBar.Position = Vector2.Zero;
                ShellTitleBar.Size = new Vector2(clientWidth, IEditorShellTitleBar.BarHeight);
            }
            control.Position = new Vector2(0f, top);
            control.Size = new Vector2(Math.Max(1f, clientWidth), Math.Max(1f, clientHeight - top));
        }

        /// <summary>
        /// Positions shell title + main menu (+ optional top toolbar). Returns Y just below the strip.
        /// </summary>
        public float LayoutDefaultTopChrome(float width, float menuHeight = 24f, float toolBarHeight = 36f)
        {
            EnsureShellTitleBar();
            float titleH = 0f;
            if (Host != null && Host.UseCustomShellChrome && ShellTitleBar != null)
            {
                titleH = IEditorShellTitleBar.BarHeight;
                ShellTitleBar.IsVisible = true;
                ShellTitleBar.Position = Vector2.Zero;
                ShellTitleBar.Size = new Vector2(width, titleH);
            }

            if (MainMenu != null)
            {
                MainMenu.Position = new Vector2(0f, titleH);
                MainMenu.Size = new Vector2(width, menuHeight);
            }

            float y = titleH + (MainMenu != null && MainMenu.IsVisible ? menuHeight : 0f);
            if (ToolBar != null && ToolBar.IsVisible && !ToolBar.IsFloating
                && ToolBar.DockEdge == ToolBarDockEdge.Top)
            {
                ToolBar.Position = new Vector2(0f, y);
                ToolBar.Size = new Vector2(width, toolBarHeight);
                y += toolBarHeight;
            }
            return y;
        }

        private string? _customLayoutMenuSignature;

        private static bool MenuLabelIs(IMenuItem item, string english, string? id = null)
        {
            if (!string.IsNullOrEmpty(id) && item.Name == id)
                return true;
            return item.Text == english || item.Text == L(english);
        }

        private void AddRestoreInitialLayoutMenuItem(IMainMenu menu)
        {
            if (menu == null) return;
            
            IMenuItem? windowsItem = null;
            for (int ci = 0; ci < menu.Children.Count; ci++)
            {
                if (menu.Children[ci] is IMenuItem child && MenuLabelIs(child, "Windows", "WindowsMenu"))
                {
                    windowsItem = child;
                    break;
                }
            }

            if (windowsItem == null)
            {
                var windowsMenu = new IVerticalMenu();
                windowsItem = new IMenuItem
                {
                    Name = "WindowsMenu",
                    Text = L("Windows"),
                    SubMenu = windowsMenu
                };
                menu.AddItem(windowsItem);
            }
            else
            {
                windowsItem.Name = "WindowsMenu";
            }

            if (windowsItem.SubMenu == null)
                return;

            IMenuItem? layoutItem = null;
            IMenuItem? restoreItem = null;
            var winKids = windowsItem.SubMenu.Children;
            for (int ci = 0; ci < winKids.Count; ci++)
            {
                if (winKids[ci] is not IMenuItem item) continue;
                if (MenuLabelIs(item, "Layout", "EditorLayoutMenu"))
                    layoutItem = item;
                else if (MenuLabelIs(item, "Restore Initial Layout", "EditorRestoreInitialLayout"))
                    restoreItem = item;
            }

            bool createdLayoutMenu = false;
            if (layoutItem == null)
            {
                if (windowsItem.SubMenu.Children.Count > 0)
                    windowsItem.SubMenu.AddSeparator();

                var layoutMenu = new IVerticalMenu();
                layoutMenu.AddItem(new IMenuItem
                {
                    Name = "EditorSaveLayout",
                    Text = L("Save Layout"),
                    OnClick = PromptSaveLayout
                });

                layoutItem = new IMenuItem
                {
                    Name = "EditorLayoutMenu",
                    Text = L("Layout"),
                    SubMenu = layoutMenu
                };
                windowsItem.SubMenu.AddItem(layoutItem);
                createdLayoutMenu = true;
            }

            if (layoutItem.SubMenu != null && (createdLayoutMenu || menu.IsMenuActive))
                RefreshCustomLayoutMenu(layoutItem.SubMenu);

            if (restoreItem == null)
            {
                windowsItem.SubMenu.AddItem(new IMenuItem
                {
                    Name = "EditorRestoreInitialLayout",
                    Text = L("Restore Initial Layout"),
                    OnClick = () => Dock?.RestoreInitialLayout()
                });
            }
        }

        private void RefreshCustomLayoutMenu(IVerticalMenu layoutMenu)
        {
            string? editorName = Dock?.ActiveEditorName;
            string[] files = WindowDockManager.ListCustomLayoutFiles(editorName);
            string signature = (editorName ?? "") + ":" + string.Join("|", files);
            bool hasSave = layoutMenu.Children.OfType<IMenuItem>().Any(i => i.Name == "EditorSaveLayout");
            if (hasSave && signature == _customLayoutMenuSignature)
                return;

            _customLayoutMenuSignature = signature;

            IMenuItem? saveItem = layoutMenu.Children.OfType<IMenuItem>()
                .FirstOrDefault(i => i.Name == "EditorSaveLayout");
            if (saveItem == null)
            {
                saveItem = new IMenuItem
                {
                    Name = "EditorSaveLayout",
                    Text = L("Save Layout"),
                    OnClick = PromptSaveLayout
                };
                layoutMenu.AddItem(saveItem);
            }

            foreach (var child in layoutMenu.Children.OfType<IMenuItem>().ToList())
            {
                if (child == saveItem)
                    continue;
                layoutMenu.RemoveItem(child);
            }

            if (files.Length == 0)
                return;

            layoutMenu.AddSeparator();
            foreach (string path in files)
            {
                string filePath = path;
                layoutMenu.AddItem(new IMenuItem
                {
                    Name = "EditorCustomLayoutFile",
                    Text = Path.GetFileNameWithoutExtension(filePath),
                    Tag = filePath,
                    OnClick = () => ApplyCustomLayout(filePath)
                });
            }
        }

        private void PromptSaveLayout()
        {
            if (Dock == null)
            {
                IMessageBox.Show(this, L("Save Layout"), L("This editor has no dock layout to save."));
                return;
            }

            string layoutsDir;
            try
            {
                layoutsDir = WindowDockManager.EnsureCustomLayoutsDirectory();
            }
            catch
            {
                layoutsDir = AppDomain.CurrentDomain.BaseDirectory;
            }

            string editorName = Dock.ActiveEditorName ?? "layout";
            FileBrowser.Show(this, new FileBrowserOptions
            {
                MemoryKey = "Editor.SaveCustomLayout",
                Title = L("Save Layout"),
                Mode = FileBrowserMode.Save,
                InitialDirectory = layoutsDir,
                InitialFileName = editorName + WindowDockManager.CustomLayoutExtension,
                Filter = "*" + WindowDockManager.CustomLayoutExtension,
                FilterDisplayName = L("Layout Files"),
                SelectButtonText = L("Save"),
                ClampToProjectRoot = false
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path) || Dock == null)
                    return;

                var result = Dock.SaveLayoutToFile(path, out string? error);
                if (result != LayoutFileResult.Ok)
                    IMessageBox.Show(this, L("Save Layout"), Lf("Could not save layout: {0}", error ?? ""));
                else
                    _customLayoutMenuSignature = null;
            });
        }

        private void ApplyCustomLayout(string path)
        {
            if (Dock == null)
            {
                IMessageBox.Show(this, L("Load Layout"), L("This editor has no dock layout to load."));
                return;
            }

            if (string.IsNullOrWhiteSpace(path))
                return;

            var result = Dock.LoadLayoutFromFile(path, out string? error, out string? layoutParent);
            if (result == LayoutFileResult.WrongEditor)
            {
                IMessageBox.Show(this, L("Load Layout"),
                    Lf("This layout belongs to {0} and cannot be loaded here.", layoutParent ?? ""));
                return;
            }

            if (result != LayoutFileResult.Ok)
                IMessageBox.Show(this, L("Load Layout"), Lf("Could not load layout: {0}", error ?? ""));
        }
        
        private IToolBar? _toolBar;
        public IToolBar? ToolBar 
        { 
            get => _toolBar;
            set 
            {
                _toolBar = value;
                if (_toolBar != null) _toolBar.OwnerUI = this;
            }
        }

        private IEditorStatusBar? _statusBar;
        public IEditorStatusBar? StatusBar
        {
            get => _statusBar;
            set
            {
                _statusBar = value;
                if (_statusBar != null) _statusBar.OwnerUI = this;
            }
        }
        private WindowDockManager? _dock;
        public WindowDockManager? Dock 
        { 
            get => _dock;
            set 
            { 
                _dock = value;
                if (_dock != null) _dock.OwnerUI = this;
            }
        }
        public static Font? CurrentFont { get; set; }
        public static Font? NarrationFont { get; set; }
        public static UITheme CurrentTheme { get; set; } = new ThemeModernDark();

        /// <summary>Optional play-mode theme from scene GUI settings (does not replace editor chrome).</summary>
        public static UITheme? PlayTheme { get; set; }

        /// <summary>Optional play-mode font from scene GUI settings.</summary>
        public static Font? PlayFont { get; set; }

        /// <summary>
        /// When true, this GameUI host uses <see cref="PlayTheme"/> / <see cref="PlayFont"/>
        /// (editor play viewport HUD and standalone game UI).
        /// </summary>
        public bool UseGameChrome { get; set; }

        /// <summary>
        /// Per-GameUI GUI MSAA override. Null inherits
        /// <see cref="GameRenderer.EditorGuiMsaaQuality"/> or <see cref="GameRenderer.GameGuiMsaaQuality"/>
        /// from <see cref="UseGameChrome"/>. Vulkan-only (DX12 deprecated for GUI MSAA).
        /// </summary>
        public GameRenderer.MsaaQuality? MsaaQuality { get; set; }

        /// <summary>Resolved GUI MSAA quality for this host (override or editor/game default).</summary>
        public GameRenderer.MsaaQuality ResolvedMsaaQuality =>
            MsaaQuality ?? (UseGameChrome ? GameRenderer.GameGuiMsaaQuality : GameRenderer.EditorGuiMsaaQuality);

        /// <summary>Resolved GUI MSAA sample count (1 when Off / unsupported).</summary>
        public int ResolvedMsaaSampleCount => GameRenderer.GetMsaaSampleCount(ResolvedMsaaQuality);

        /// <summary>
        /// When true, <see cref="Opacity"/> multiplies every draw in this GUI (0 = invisible, 1 = fully visible).
        /// Off by default so existing UIs are unchanged.
        /// </summary>
        public bool UseOpacity { get; set; }

        private float _opacity = 1f;

        /// <summary>GUI-wide alpha strength. Ignored unless <see cref="UseOpacity"/> is on.</summary>
        public float Opacity
        {
            get => _opacity;
            set => _opacity = Math.Clamp(value, 0f, 1f);
        }

        /// <summary>Copy document-level .ui flags (opacity, etc.) onto this host.</summary>
        public void ApplyDocumentSettings(UICollection? collection)
        {
            if (collection == null)
                return;
            UseOpacity = collection.UseOpacity;
            Opacity = collection.Opacity;
            MsaaQuality = collection.MsaaQuality;
        }

        /// <summary>Theme for a control's owner UI (play HUD prefers scene GUI settings).</summary>
        public static UITheme GetActiveTheme(GameUI? ownerUi = null)
        {
            if (ownerUi != null && ownerUi.UseGameChrome)
                return PlayTheme ?? CurrentTheme;
            return CurrentTheme;
        }

        /// <summary>Font for a control's owner UI (play HUD prefers scene GUI settings).</summary>
        public static Font? GetActiveFont(GameUI? ownerUi = null)
        {
            if (ownerUi != null && ownerUi.UseGameChrome)
            {
                if (PlayFont != null)
                    return PlayFont;
                if (PlayTheme?.Font != null)
                    return PlayTheme.Font;
                // Missing PlayFont stays missing so designer/play can keep resolving game fonts
                // instead of silently falling back to editor IBM Plex.
                return null;
            }

            // Editor chrome: CurrentFont (IBM Plex) wins. Never PlayFont / menufont.
            return CurrentFont ?? CurrentTheme?.Font ?? NarrationFont;
        }

        private static UIControl? _mouseLockedControl;
        public static UIControl? MouseLockedControl 
        { 
            get => _mouseLockedControl;
            set
            {
                if (_mouseLockedControl != value)
                {
                    _mouseLockedControl = value;
                }
            }
        }

        public static UIControl? HoveredControl { get; set; }

        /// <summary>
        /// True while the mouse is over any of THIS UI's controls (a window, a button, a panel...) that takes mouse
        /// input: decorations that ignore the mouse (<see cref="UIControl.IgnoresHitTest"/>, cosmetic backdrops) do
        /// not count. Refreshed every <see cref="ProcessInput"/>, so game code (a world that reacts to clicks and
        /// keys) reads it before acting: when it is true, the mouse belongs to the UI and the world should ignore
        /// the click / key. It holds through a drag that started on a control. False when this UI is not taking
        /// input (e.g. the play HUD during play without <see cref="AllowInputDuringPlay"/>).
        /// </summary>
        public bool MouseOverUI { get; private set; }

        /// <summary>
        /// True while a right-button gesture that STARTED in the world (not on a control) is still held. For the
        /// whole gesture this UI is inert: nothing hovers, presses or blocks (<see cref="MouseOverUI"/> stays
        /// false), so dragging the pointer over a window or button while steering does not touch the UI. Only UIs
        /// that take input during play (<see cref="AllowInputDuringPlay"/>) do this; editor UI is unaffected.
        /// </summary>
        public bool WorldHoldsMouse { get; private set; }

        public static IVerticalMenu? ActiveContextMenu { get; set; }

        /// <summary>
        /// Routes input to the active context menu. Call from satellite OS window hosts too.
        /// </summary>
        public static void ProcessActiveContextMenu(ref bool inputConsumed)
        {
            if (ActiveContextMenu == null || !ActiveContextMenu.IsVisible) return;
            if (FloatingWindowManager.IsExternalOverlay(ActiveContextMenu)) return;

            // Main-menu dropdowns are already in Overlays and processed in that pass.
            bool alreadyProcessedAsOverlay = ActiveContextMenu.OwnerUI != null
                && ActiveContextMenu.OwnerUI.Overlays.Contains(ActiveContextMenu);

            if (!alreadyProcessedAsOverlay)
            {
                if (ActiveContextMenu.ProcessInput(inputConsumed))
                    inputConsumed = true;
            }

            // Dismiss on left-click outside the menu (and any open submenu).
            // Do not require !inputConsumed — track lists / panels often consume the click
            // first, which previously left floating context menus stuck open.
            // Skip same-frame RMB open: closing on the opening press would flash-dismiss.
            // Skip main-menu bar dropdowns: the opening click is on the bar item (not the
            // dropdown), and IMainMenu.OnUpdate already closes on true outside clicks.
            if (GameInput.IsButtonPressed((int)MouseButton.Left))
            {
                if (ActiveContextMenu.Parent is IMainMenu)
                    return;

                Vector2 mouse = ActiveContextMenu.OwnerUI != null
                    ? ActiveContextMenu.OwnerUI.LocalMousePosition
                    : GameInput.MousePosition;
                if (!ActiveContextMenu.ContainsScreenPoint(mouse))
                    ActiveContextMenu.Close();
            }
        }

        private static UIControl? _lastHoveredControl;
        private static float _hoverTimer = 0f;
        private static bool _tooltipVisible = false;
        private static UIControl? _tooltipControl;
        

        private static UIControl? _focusedControl;
        public static UIControl? FocusedControl
        {
            get => _focusedControl;
            set
            {
                if (_focusedControl != value)
                {
                    if (_focusedControl != null)
                    {
                        _focusedControl.IsFocused = false;
                        _focusedControl.OnUnfocused();
                    }
                    _focusedControl = value;
                    if (_focusedControl != null)
                    {
                        _focusedControl.IsFocused = true;
                        _focusedControl.OnFocused();
                    }
                }
            }
        }

        /// <summary>
        /// True when keyboard focus is on a text/number field that consumes typing
        /// (including <see cref="NumberInput"/> via <see cref="TextInput"/>).
        /// </summary>
        /// <summary>
        /// Set when a GameUI global shortcut consumes a key this frame (e.g. Space panel solo).
        /// Cleared at the start of <see cref="ProcessInput"/>. Editor states should skip
        /// competing hotkeys when this is true.
        /// </summary>
        public static bool ShortcutHandled { get; set; }

        public static bool FocusedControlIsTextInput()
        {
            return FocusedControl is TextInput or ITextEditor;
        }

        public List<UIControl> EditorRoots { get; } = new List<UIControl>();
        public List<UIControl> Overlays { get; } = new List<UIControl>();

        // Reused snapshots so Update / ProcessInput / Render do not ToList() every frame.
        private readonly List<UIControl> _rootsSnapshot = new List<UIControl>(64);
        private readonly List<UIControl> _editorRootsSnapshot = new List<UIControl>(64);
        private readonly List<UIControl> _overlaysSnapshot = new List<UIControl>(32);

        private static void CopySnapshot(List<UIControl> source, List<UIControl> dest)
        {
            dest.Clear();
            int n = source.Count;
            if (dest.Capacity < n) dest.Capacity = n;
            for (int i = 0; i < n; i++)
                dest.Add(source[i]);
        }

        public void NotifyControlReparented(UIControl child)
        {
            if (child == null) return;
            Roots.Remove(child);
            EditorRoots.Remove(child);
            Overlays.Remove(child);
        }
        public OpenTK.Mathematics.Vector2 Size => Host != null ? new OpenTK.Mathematics.Vector2(Host.ClientSize.X, Host.ClientSize.Y) : OpenTK.Mathematics.Vector2.Zero;
        public OpenTK.Mathematics.Vector2 LocalMousePosition { get; set; }
        public Core.IStateHost? Host { get; set; }

        private Queue<System.Action> _postQueue = new Queue<System.Action>();

        /// <summary>
        /// Schedules an action to be executed on the main UI thread during the next Update.
        /// Use this to update UI from background threads.
        /// </summary>
        public void Post(System.Action action)
        {
            lock (_postQueue)
            {
                _postQueue.Enqueue(action);
            }
        }

        /// <summary>Drain the <see cref="Post"/> queue immediately (e.g. while waiting for a background scene load on exit).</summary>
        public void FlushPostedActions()
        {
            while (true)
            {
                System.Action? action = null;
                lock (_postQueue)
                {
                    if (_postQueue.Count == 0)
                        return;
                    action = _postQueue.Dequeue();
                }
                try { action?.Invoke(); }
                catch (Exception ex)
                {
                    Console.WriteLine($"[GameUI] Posted action failed: {ex.Message}");
                }
            }
        }

        public bool RenderDragVisual { get; set; } = true;
        public bool IsEditorMode { get; set; } = false;
        public bool HandleGlobalDragEnd { get; set; } = true;
        public bool HandleInputInUpdate { get; set; } = true;
        /// <summary>
        /// Nested designer/play UIs must leave this false so Ctrl+Z/Y is not applied twice
        /// (once here and once on the host editor GameUI) in the same keypress.
        /// </summary>
        public bool HandleGlobalUndoRedo { get; set; } = true;
        /// <summary>
        /// When true, this GameUI keeps receiving input during play (e.g. Scene View play HUD).
        /// Editor chrome UIs leave this false so an invisible game cursor cannot hover tooltips.
        /// </summary>
        public bool AllowInputDuringPlay { get; set; } = false;
        public OpenTK.Mathematics.Vector2 ScreenOffset { get; set; } = OpenTK.Mathematics.Vector2.Zero;
        public System.Action<UIControl>? OnControlSelected { get; set; }

        /// <summary>Last control selected in an editor-mode canvas (GUI designer). Used by Shift+click parent pick.</summary>
        public UIControl? EditorSelectedControl { get; set; }

        private float _fadeAlpha = 0;
        private float _fadeTarget = 0;
        private float _fadeSpeed = 1.0f;

        /// <summary>
        /// Size of the black fade overlay in this UI's local space.
        /// When unset (zero), falls back to <see cref="GameManager.ScreenSize"/>.
        /// Scene View / Test Project set this to the play viewport so fades do not cover the editor.
        /// </summary>
        public OpenTK.Mathematics.Vector2 FadeOverlaySize { get; set; }

        public bool IsFading => System.Math.Abs(_fadeAlpha - _fadeTarget) > 0.001f;

        public void FadeIn(float duration = 1.0f)
        {
            _fadeTarget = 0.0f;
            _fadeSpeed = duration > 0 ? 1.0f / duration : 100.0f;
        }

        public void FadeOut(float duration = 1.0f)
        {
            _fadeTarget = 1.0f;
            _fadeSpeed = duration > 0 ? 1.0f / duration : 100.0f;
        }

        /// <summary>Clear fade state immediately (play stop / HUD teardown).</summary>
        public void ResetFade()
        {
            _fadeAlpha = 0f;
            _fadeTarget = 0f;
        }

        /// <summary>
        /// Advance the fade overlay by <paramref name="dt"/> seconds.
        /// Called from <see cref="Update"/> and from EventRunner while blocked on Fade In/Out
        /// so the fade keeps progressing even if Update order differs.
        /// </summary>
        public void TickFade(float dt)
        {
            if (System.Math.Abs(_fadeAlpha - _fadeTarget) <= 0.001f)
            {
                _fadeAlpha = _fadeTarget;
                return;
            }

            if (_fadeAlpha < _fadeTarget)
                _fadeAlpha = System.Math.Min(_fadeTarget, _fadeAlpha + _fadeSpeed * dt);
            else
                _fadeAlpha = System.Math.Max(_fadeTarget, _fadeAlpha - _fadeSpeed * dt);
        }

        public void AddControl(UIControl control)
        {
            if (control.Parent != null) return;
            control.OwnerUI = this;
            // A control already on Roots (e.g. added with its .ui collection) must not be added again,
            // or it renders twice per frame.
            if (!Roots.Contains(control))
                Roots.Add(control);
        }

        public void AddCollection(UICollection collection)
        {
            // Enable document opacity when the .ui asks for it; do not disable a host
            // that already has opacity from another collection or from code.
            if (collection != null && collection.UseOpacity)
            {
                UseOpacity = true;
                Opacity = collection.Opacity;
            }
            foreach (var control in collection)
            {
                AddControl(control);
            }
        }

        public void AddEditorControl(UIControl control)
        {
            if (control.Parent != null) return;
            control.OwnerUI = this;
            EditorRoots.Add(control);
        }

        public void RemoveControl(UIControl control)
        {
            control.Dispose();
            control.OwnerUI = null;
            Roots.Remove(control);
            EditorRoots.Remove(control);
            Overlays.Remove(control);
        }

        /// <summary>
        /// Removes a control from this UI (roots or parent) without disposing it,
        /// so undo/redo can put the same instance back.
        /// </summary>
        public void DetachControl(UIControl control)
        {
            if (control == null) return;
            if (GameUI.MouseLockedControl == control) GameUI.MouseLockedControl = null;
            if (control.Parent is UIControl parent)
                parent.RemoveChild(control);
            Roots.Remove(control);
            EditorRoots.Remove(control);
            control.OwnerUI = null;
        }

        public void RemoveEditorControl(UIControl control)
        {
            control.Dispose();
            control.OwnerUI = null;
            EditorRoots.Remove(control);
        }

        public void AddOverlay(UIControl control)
        {
            control.OwnerUI = this;
            if (control.ExternalOverlayHost == null)
            {
                control.ExternalOverlayHost = FloatingWindowManager.InputHostPanel
                    ?? control.FindExternalFloatingWindow();
            }
            Overlays.Add(control);
        }

        public void RemoveOverlay(UIControl control)
        {
            control.Dispose();
            control.OwnerUI = null;
            control.ExternalOverlayHost = null;
            Overlays.Remove(control);
        }

        public static void RemoveFromParent(UIControl control)
        {
            if (control.Parent != null)
            {
                if (control.Parent is ISplitter splitter)
                {
                    if (splitter.Control1 == control) splitter.Control1 = null;
                    else if (splitter.Control2 == control) splitter.Control2 = null;
                }
                else if (control.Parent is EditorTabGroup tabGroup && control is IWindow tabWin)
                {
                    tabGroup.RemoveWindow(tabWin);
                }
                else if (control.Parent is IWindow win && control is IWindow guest)
                {
                    if (win.DockedEntries.Contains(guest))
                    {
                        win.DockedEntries.Remove(guest);
                        if (win.ActiveDockIndex >= win.DockedEntries.Count)
                            win.ActiveDockIndex = win.DockedEntries.Count - 1;
                        win.RebuildTitle();
                    }
                    win.RemoveChild(guest);
                }
                else
                {
                    control.Parent.RemoveChild(control);
                }
                control.Parent = null;
            }
            
            if (control.OwnerUI != null)
            {
                control.OwnerUI.NotifyControlReparented(control);
            }
        }

        public static void EnsureFullyUndocked(IWindow window)
        {
            if (window == null) return;

            var ui = window.OwnerUI;
            if (ui != null)
            {
                // Remove from root lists to prevent duplicates when reloading layouts
                ui.NotifyControlReparented(window);

                // Scan and remove from the Dock Manager properly using UndockWindow
                if (ui.Dock != null)
                {
                    ui.Dock.UndockWindow(window);
                }

                // Remove from parent hierarchy
                RemoveFromParent(window);

                // Scan all windows in roots and DockManager to remove them from tab groups recursively
                List<IWindow> allWindows = new List<IWindow>();
                CollectAllWindows(ui, allWindows);

                foreach (var win in allWindows)
                {
                    if (win != window)
                    {
                        if (win.DockedEntries.Contains(window))
                        {
                            win.DockedEntries.Remove(window);
                            if (win.ActiveDockIndex >= win.DockedEntries.Count)
                                win.ActiveDockIndex = win.DockedEntries.Count - 1;
                            win.RebuildTitle();
                        }
                    }
                }
            }
            else
            {
                RemoveFromParent(window);
            }
        }

        private static void CollectAllWindows(GameUI ui, List<IWindow> list)
        {
            foreach (var root in ui.Roots) CollectAllWindows(root, list);
            foreach (var root in ui.EditorRoots) CollectAllWindows(root, list);
            foreach (var root in ui.Overlays) CollectAllWindows(root, list);
            if (ui.Dock != null) CollectAllWindows(ui.Dock, list);
        }

        private static void CollectAllWindows(UIControl control, List<IWindow> list)
        {
            if (control is IWindow win)
            {
                if (!list.Contains(win))
                    list.Add(win);
                foreach (var guest in win.DockedEntries)
                {
                    CollectAllWindows(guest, list);
                }
            }
            foreach (var child in control.Children)
            {
                CollectAllWindows(child, list);
            }
        }

        public static void StartDrag(
            object data,
            UIControl source,
            Action<Draw2D, OpenTK.Mathematics.Vector2> visualRenderer,
            OpenTK.Mathematics.Vector2? previewSize = null,
            OpenTK.Mathematics.Vector2? cursorAnchor = null)
        {
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[GameUI] StartDrag: {data?.GetType().Name} from {source?.GetType().Name}");
            DragData = data;
            DragSource = source;
            DragDropTarget = null;
            DragDropHandled = false;
            DragVisualRenderer = visualRenderer;
            DragPreviewAnchor = cursorAnchor ?? DragPreviewManager.DefaultCursorAnchor;
            MouseLockedControl = null;

            // OS drag ghost only when satellite OS windows are enabled (must draw above them).
            // Otherwise GameUI draws the same DragVisualRenderer in-canvas — same callback either way.
            // Never leave an OS host active without Render ticks (that used to hide all drag visuals
            // when EnableOsFloatingWindows was false).
            if (visualRenderer != null && FloatingWindowManager.EnableOsFloatingWindows)
            {
                DragPreviewManager.Start(
                    previewSize ?? DragPreviewManager.DefaultPreviewSize,
                    cursorAnchor);
            }
            else
            {
                DragPreviewManager.Stop();
            }
        }

        public static void EndDrag()
        {
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[GameUI] EndDrag called.");
            DragPreviewManager.Stop();
            DragData = null;
            DragSource = null;
            DragDropTarget = null;
            DragDropHandled = false;
            DragVisualRenderer = null;
            DragPreviewAnchor = Vector2.Zero;
        }

        public static void ClearStatics()
        {
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[GameUI] Clearing all static input/drag states.");
            DragPreviewManager.Stop();
            MouseLockedControl = null;
            ActiveContextMenu = null;
            DragData = null;
            DragSource = null;
            DragVisualRenderer = null;
            DragPreviewAnchor = Vector2.Zero;
            HoveredControl = null;
            _lastHoveredControl = null;
            _tooltipVisible = false;
            FocusedControl = null; // Also clear focus
        }

        public void ResetAllControls()
        {
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[GameUI] Systemic UI Interaction Reset started.");
            foreach (var root in Roots) root.ResetInteractionState();
            foreach (var root in EditorRoots) root.ResetInteractionState();
            foreach (var root in Overlays) root.ResetInteractionState();
            Dock?.ResetInteractionState();
            ShellTitleBar?.ResetInteractionState();
            MainMenu?.ResetInteractionState();
            ToolBar?.ResetInteractionState();
            StatusBar?.ResetInteractionState();
        }

        public Vector2 GetLocalProjection(UIControl control, Vector2 localPos)
        {
            // For now, we return the 2D baseline screen-space projection.
            // This is the absolute position of the control + the local offset.
            return control.GetAbsolutePosition() + localPos;
        }

        // REFINED: Actually, we just want to know where the Top-Left of the window is in screen space.
        // UIControl.GetAbsolutePosition() already does exactly this recursion!
        // So GetLocalProjection(control, Vector2.Zero) is literally just control.GetAbsolutePosition().
        // I will keep it as a helper for clarity and potential future 3D enhancements.
        // Actually, looking at IWindow.cs, it was using GetAbsolutePosition() before.
        // The problem is that GetAbsolutePosition() doesn't account for the 3D matrix.
        // But neither does GetLocalProjection if it just sums things.
        
        // Let's implement a TRULY 3D-aware projection if we have the matrix.
        // But for now, since floating windows are 2D, we just need the 2D baseline.

        public bool ProcessInput(bool inputConsumed = false)
        {
            if (FloatingWindowManager.SuppressMainUiInput)
                return false;

            // Play mode: only the play HUD (AllowInputDuringPlay) may consume mouse/hover.
            // Otherwise an invisible grabbed cursor still moves over editor chrome and shows tooltips.
            if (ProjectInfo.CurrentRunMode == RunMode.Playing && !AllowInputDuringPlay)
            {
                MouseOverUI = false;
                WorldHoldsMouse = false;
                if (ReferenceEquals(HoveredControl?.OwnerUI, this))
                    HoveredControl = null;
                _tooltipControl = null;
                _tooltipVisible = false;
                _hoverTimer = 0f;
                return false;
            }

            if (UseOpacity && Opacity <= 0.001f && !IsEditorMode)
            {
                MouseOverUI = false;
                if (ReferenceEquals(HoveredControl?.OwnerUI, this))
                    HoveredControl = null;
                _tooltipControl = null;
                _tooltipVisible = false;
                _hoverTimer = 0f;
                return false;
            }

            UIControl.MouseWheelConsumed = false;
            ShortcutHandled = false;
            // Global Shortcuts (Tab navigation has priority)
            if (!inputConsumed)
            {
                if (Vivid3D.Input.GameInput.IsKeyPressed(Keys.Tab))
                {
                    // Play mode / in-play overlays own Tab (e.g. player menu toggle) — do not cycle focus.
                    bool playOwnsTab = ProjectInfo.CurrentRunMode == RunMode.Playing
                        || GameManager.ActiveUI != null
                        || GameManager.ActiveInGameUI != null;
                    if (!playOwnsTab)
                    {
                        // If the focused control wants Tab (e.g. code editor inserting spaces),
                        // do NOT cycle focus — let the control handle it in its own OnUpdate/HandleKeys.
                        bool focusedWantsTab = FocusedControl != null && FocusedControl.ConsumesTab;
                        if (!focusedWantsTab)
                        {
                            if (Vivid3D.Input.GameInput.IsKeyDown(Keys.LeftShift) || Vivid3D.Input.GameInput.IsKeyDown(Keys.RightShift))
                                FocusPrevious();
                            else
                                FocusNext();
                            ShortcutHandled = true;
                            return true; // Shortcut handled
                        }
                    }
                    // else: fall through so game code / focused control can process Tab
                }

                // Global Command Palette (Ctrl+Shift+P / Ctrl+P)
                if ((Vivid3D.Input.GameInput.IsKeyDown(Keys.LeftControl) || Vivid3D.Input.GameInput.IsKeyDown(Keys.RightControl)) && 
                    Vivid3D.Input.GameInput.IsKeyPressed(Keys.P))
                {
                    if (!Overlays.Any(o => o is ICommandPalette))
                    {
                        var palette = new ICommandPalette();
                        AddOverlay(palette);
                        FocusedControl = palette;
                        ShortcutHandled = true;
                        return true;
                    }
                }

                // Global Undo/Redo
                if (HandleGlobalUndoRedo &&
                    (Vivid3D.Input.GameInput.IsKeyDown(Keys.LeftControl) || Vivid3D.Input.GameInput.IsKeyDown(Keys.RightControl)))
                {
                    if (Vivid3D.Input.GameInput.IsKeyPressed(Keys.Z))
                    {
                        Core.HistoryManager.Undo();
                        ShortcutHandled = true;
                        return true;
                    }
                    if (Vivid3D.Input.GameInput.IsKeyPressed(Keys.Y))
                    {
                        Core.HistoryManager.Redo();
                        ShortcutHandled = true;
                        return true;
                    }
                }

                // Space: solo the IWindow under the mouse to fill the dock (again to restore).
                // PanelSoloController skips focused text inputs, hover-over typing, overlays,
                // and graph editors (they keep Space for node pickers).
                // During play / Test Project, Space is Jump — never steal it for dock solo
                // (AllowInputDuringPlay would otherwise let PanelSolo expand the preview).
                if (ProjectInfo.CurrentRunMode != RunMode.Playing
                    && !FocusedControlIsTextInput()
                    && Vivid3D.Input.GameInput.IsKeyPressed(Keys.Space)
                    && !Vivid3D.Input.GameInput.IsKeyDown(Keys.LeftControl)
                    && !Vivid3D.Input.GameInput.IsKeyDown(Keys.RightControl)
                    && !Vivid3D.Input.GameInput.IsKeyDown(Keys.LeftAlt)
                    && !Vivid3D.Input.GameInput.IsKeyDown(Keys.RightAlt)
                    && !Overlays.Any(o => o is ICommandPalette))
                {
                    if (PanelSoloController.TryToggleFromHover(this))
                    {
                        ShortcutHandled = true;
                        return true;
                    }
                }
            }

            UIControl? lockedRoot = null;
            if (MouseLockedControl != null)
            {
                // Safety check: If the locked control or any parent is no longer visible or enabled, clear the lock.
                // We check this GLOBALLY across all GameUIs because MouseLockedControl is static.
                bool isInteractable = true;
                UIControl? curr = MouseLockedControl;
                while (curr != null)
                {
                    if (!curr.IsVisible || !curr.IsEnabled)
                    {
                        isInteractable = false;
                        break;
                    }
                    curr = curr.Parent;
                }

                if (!isInteractable || MouseLockedControl.OwnerUI == null)
                {
                    // global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[GameUI] Global clearing of stale MouseLockedControl: {MouseLockedControl.GetType().Name} (Hidden/Disabled or Orphaned)");
                    MouseLockedControl = null;
                }
                else if (MouseLockedControl.OwnerUI == this)
                {
                    lockedRoot = MouseLockedControl;
                    while (lockedRoot.Parent is UIControl p) lockedRoot = p;
                }
            }

            // Anything consumed from here on is this UI's controls taking the mouse (see MouseOverUI).
            bool consumedBeforeControls = inputConsumed;

            // A right-button gesture that began in the world keeps the mouse until the button is released: the UI
            // does not hover, press or block for its whole length (see WorldHoldsMouse).
            if (WorldHoldsMouse)
            {
                if (Vivid3D.Input.GameInput.IsButtonDown((int)MouseButton.Right))
                {
                    MouseOverUI = false;
                    if (ReferenceEquals(HoveredControl?.OwnerUI, this))
                        HoveredControl = null;
                    _tooltipControl = null;
                    _tooltipVisible = false;
                    _hoverTimer = 0f;
                    return inputConsumed;
                }
                WorldHoldsMouse = false;
            }

            // 1. Process Overlays first (highest priority)
            // Use a snapshot to safely handle removal during ProcessInput (e.g. selector closing itself)
            CopySnapshot(Overlays, _overlaysSnapshot);
            for (int i = _overlaysSnapshot.Count - 1; i >= 0; i--)
            {
                var overlay = _overlaysSnapshot[i];
                if (!Overlays.Contains(overlay)) continue; // Was removed during iteration
                if (FloatingWindowManager.IsExternalOverlay(overlay)) continue;
                if (overlay == lockedRoot) continue;
                if (overlay.ProcessInput(inputConsumed))
                {
                    inputConsumed = true;
                }
            }

            // Process locked root first if it exists
            if (lockedRoot != null)
            {
                if (lockedRoot.ProcessInput(inputConsumed))
                    inputConsumed = true;
            }

            // Shell caption (drag / min-max-close) before menu/toolbar
            if (ShellTitleBar != null && ShellTitleBar.IsVisible && ShellTitleBar != lockedRoot
                && ShellTitleBar.ProcessInput(inputConsumed))
            {
                inputConsumed = true;
            }

            // Process MainMenu first (highest priority) then ToolBar
            if (MainMenu != null && MainMenu != lockedRoot && MainMenu.ProcessInput(inputConsumed))
            {
                inputConsumed = true;
            }
            
            if (ToolBar != null && ToolBar != lockedRoot && ToolBar.ProcessInput(inputConsumed))
            {
                inputConsumed = true;
            }

            if (StatusBar != null && StatusBar != lockedRoot && StatusBar.ProcessInput(inputConsumed))
            {
                inputConsumed = true;
            }

            // Snapshot: docking/reparenting mutates these lists during ProcessInput.
            CopySnapshot(EditorRoots, _editorRootsSnapshot);
            for (int i = _editorRootsSnapshot.Count - 1; i >= 0; i--)
            {
                var root = _editorRootsSnapshot[i];
                if (!EditorRoots.Contains(root)) continue;
                if (root == lockedRoot) continue;
                if (root is IWindow fw && FloatingWindowManager.IsExternal(fw)) continue;
                if (root.ProcessInput(inputConsumed))
                {
                    inputConsumed = true;
                }
            }

            CopySnapshot(Roots, _rootsSnapshot);
            for (int i = _rootsSnapshot.Count - 1; i >= 0; i--)
            {
                var root = _rootsSnapshot[i];
                if (!Roots.Contains(root)) continue;
                if (root == lockedRoot) continue;
                if (root == Dock) continue;
                if (root is IWindow fw && FloatingWindowManager.IsExternal(fw)) continue;
                if (root.ProcessInput(inputConsumed))
                {
                    inputConsumed = true;
                }
            }

            // 5. Process Dock (Lowest priority, sits behind floating windows)
            if (Dock != null && Dock != lockedRoot && Dock.ProcessInput(inputConsumed))
            {
                inputConsumed = true;
            }

            MouseOverUI = inputConsumed && !consumedBeforeControls;

            // A right press that no control took starts a world gesture; the UI stays inert until it is released.
            if (AllowInputDuringPlay && !MouseOverUI
                && Vivid3D.Input.GameInput.IsButtonPressed((int)MouseButton.Right)
                && Vivid3D.Input.GameInput.IsButtonDown((int)MouseButton.Right))
            {
                WorldHoldsMouse = true;
            }

            // Handle context menu auto-close
            ProcessActiveContextMenu(ref inputConsumed);

            // Safety: if a drag still owns the mouse lock but LMB is up, end it immediately.
            if (!Vivid3D.Input.GameInput.IsButtonDown((int)MouseButton.Left))
            {
                if (MouseLockedControl is ISlider lockedSlider)
                    lockedSlider.ForceEndDrag();
                if (MouseLockedControl is IVerticalScroller lockedScroller)
                    lockedScroller.ForceEndDrag();
            }

            // Clear focus if clicking empty space
            if (!inputConsumed && Vivid3D.Input.GameInput.IsButtonPressed((int)MouseButton.Left))
            {
                FocusedControl = null;
            }

            return inputConsumed;
        }

        private void FocusNext()
        {
            var list = GetTabOrder();
            if (list.Count == 0) return;
            int idx = (FocusedControl != null) ? list.IndexOf(FocusedControl) : -1;
            int nextIdx = (idx + 1) % list.Count;
            FocusedControl = list[nextIdx];
        }

        private void FocusPrevious()
        {
            var list = GetTabOrder();
            if (list.Count == 0) return;
            int idx = (FocusedControl != null) ? list.IndexOf(FocusedControl) : list.Count;
            int nextIdx = (idx - 1 + list.Count) % list.Count;
            FocusedControl = list[nextIdx];
        }

        private List<UIControl> GetTabOrder()
        {
            List<UIControl> order = new List<UIControl>();
            foreach (var root in Roots) CollectTabable(root, order);
            foreach (var root in EditorRoots) CollectTabable(root, order);
            if (Dock != null) CollectTabable(Dock, order);
            if (ToolBar != null) CollectTabable(ToolBar, order);
            if (MainMenu != null) CollectTabable(MainMenu, order);
            return order;
        }

        private void CollectTabable(UIControl control, List<UIControl> list)
        {
            if (!control.IsVisible || !control.IsEnabled) return;
            if (control.CanFocus) list.Add(control);
            foreach (var child in control.Children) CollectTabable(child, list);
        }

        /// <summary>Drawn at the end of the current UI's render (after panels, popups and tooltips). Set by tooling such as the MCP activity overlay.</summary>
        public static Action<Draw2D, Font?, GameUI>? OverlayHook;

        public void Render(Draw2D renderer, bool includePlayOverlays = true)
        {
            bool raiseFrameDefer = ReferenceEquals(this, GameManager.CurrentUI);
            if (raiseFrameDefer)
                FrameDefer.Run(FramePhase.BeforeUiPresent);

            // Solid rectangles borrow the UI font's atlas (see Draw2D.SetUiAtlas) so they batch with text.
            renderer.SetUiAtlas(CurrentFont);
            UIControl.BeginRenderPass();
            bool guiMsaa = GuiMsaaPass.TryBegin(renderer, this);
            try
            {
                RenderContents(renderer, includePlayOverlays);
            }
            finally
            {
                if (guiMsaa)
                    GuiMsaaPass.End(renderer);
                UIControl.EndRenderPass();
                if (raiseFrameDefer)
                    FrameDefer.Run(FramePhase.AfterUiPresent);
            }
        }

        private void RenderContents(Draw2D renderer, bool includePlayOverlays)
        {
            SuppressInCanvasDragVisual = false;

            bool pushedAlpha = false;
            if (UseOpacity)
            {
                float a = Math.Clamp(Opacity, 0f, 1f);
                if (a <= 0.0001f)
                    return;
                if (a < 0.9999f)
                {
                    renderer.PushAlpha(a);
                    pushedAlpha = true;
                }
            }

            // Many controls (IWindow, ...) read GameUI.CurrentTheme directly. A game-chrome UI draws with the
            // game's PlayTheme for this render only, then the editor theme is put back untouched.
            UITheme? editorTheme = null;
            if (UseGameChrome && PlayTheme != null && !ReferenceEquals(CurrentTheme, PlayTheme))
            {
                editorTheme = CurrentTheme;
                CurrentTheme = PlayTheme;
            }

            try
            {
            Font? uiFont = UseGameChrome ? (GetActiveFont(this) ?? CurrentFont) : CurrentFont;

            // Render background docking layout first
            Dock?.Render(renderer, uiFont);
            // Cine / viewport overlays draw mid-tree; repaint tab strips so no ghost remains in chrome.
            if (Dock != null)
                EditorTabGroup.RepaintAllTabStrips(Dock, renderer, uiFont);

            CopySnapshot(Roots, _rootsSnapshot);
            for (int i = 0; i < _rootsSnapshot.Count; i++)
            {
                var root = _rootsSnapshot[i];
                if (root == Dock) continue;
                if (root is IWindow fw && FloatingWindowManager.IsExternal(fw)) continue;
                root.Render(renderer, uiFont);
            }
            CopySnapshot(EditorRoots, _editorRootsSnapshot);
            for (int i = 0; i < _editorRootsSnapshot.Count; i++)
            {
                var root = _editorRootsSnapshot[i];
                if (root is IWindow fw && FloatingWindowManager.IsExternal(fw)) continue;
                root.Render(renderer, uiFont);
            }

            // Shared light shell gradient behind title + menu + top toolbar (no seams)
            DrawShellChromeBackdrop(renderer);

            // Render ToolBar / StatusBar then MainMenu / shell caption on top of roots, under overlays
            ToolBar?.Render(renderer, uiFont);
            StatusBar?.Render(renderer, uiFont);
            MainMenu?.Render(renderer, uiFont);
            if (UsesShellChrome)
                ShellTitleBar!.Render(renderer, uiFont);

            // Render Overlays on top of everything
            CopySnapshot(Overlays, _overlaysSnapshot);
            for (int i = 0; i < _overlaysSnapshot.Count; i++)
            {
                var root = _overlaysSnapshot[i];
                if (FloatingWindowManager.IsExternalOverlay(root)) continue;

                if (root.Parent is UIControl parentUI)
                {
                    // If the overlay has a parent, it's a "3D Contextual Popup"
                    // We must apply the parent's world matrix so it renders in the same 3D space
                    renderer.PushTransform(parentUI.GetWorldMatrix());
                    root.Render(renderer, uiFont);
                    renderer.PopTransform();
                }
                else
                {
                    root.Render(renderer, uiFont);
                }
            }

            // Render Docking Compass Overlay
            if (Dock != null)
            {
                renderer.PushTransform(Dock.GetWorldMatrix());
                Dock.RenderCompassOverlay(renderer, uiFont);
                renderer.PopTransform();
            }

            // Drag ghost: OS layered window when DragPreviewManager is active (floating OS panels on),
            // otherwise the same DragVisualRenderer is drawn in-canvas on the main UI.
            if (RenderDragVisual && !SuppressInCanvasDragVisual && !DragPreviewManager.IsActive && DragData != null && DragVisualRenderer != null)
            {
                Vector2 mouse = UiCoordinates.GetMainWindowClientMouse();
                DragVisualRenderer(renderer, mouse - DragPreviewAnchor);
            }

            // Render Tooltip only in the GameUI that owns the hovered control.
            // Nested canvases (GUI designer viewport) share static tooltip state and would
            // otherwise draw a second copy inside their transformed scissor.
            if (_tooltipVisible && _tooltipControl != null
                && _tooltipControl.OwnerUI == this
                && _tooltipControl.FindExternalFloatingWindow() == null)
            {
                DrawTooltip(renderer, _tooltipControl);
            }

            if (ReferenceEquals(this, GameManager.PlayOrCurrentUI) || UseGameChrome || RenderDragVisual)
                PointerReadout.Draw(renderer, uiFont);

            // Optional tool overlay on the main UI only (e.g. the MCP activity box). Drawn above panels, below the game cursor.
            if (ReferenceEquals(this, GameManager.CurrentUI))
                OverlayHook?.Invoke(renderer, uiFont, this);

            if (includePlayOverlays)
                RenderPlayOverlays(renderer);

            // Project game cursor on top of menus / overlays (Test Project + GamePlayer).
            if (GameCursorOverlay.IsActive
                && (ReferenceEquals(this, GameManager.PlayOrCurrentUI) || UseGameChrome))
            {
                GameCursorOverlay.Draw(renderer, LocalMousePosition);
            }
            }
            finally
            {
                if (editorTheme != null)
                    CurrentTheme = editorTheme;
                if (pushedAlpha)
                    renderer.PopAlpha();
            }
        }

        /// <summary>
        /// Fade + DisplayText. Call after HUD / crosshair so Fade Out covers them too.
        /// </summary>
        public void RenderPlayOverlays(Draw2D renderer)
        {
            if (_fadeAlpha > 0)
            {
                Vector2 fadeSize = FadeOverlaySize;
                if (fadeSize.X <= 0f || fadeSize.Y <= 0f)
                    fadeSize = GameManager.ScreenSize;
                if (fadeSize.X > 0f && fadeSize.Y > 0f)
                    renderer.DrawRect(Vector2.Zero, fadeSize, new Vector4(0, 0, 0, _fadeAlpha), null, BlendMode.Alpha);
            }

            // Event DisplayText — above the fade so titles stay readable on black.
            if (ReferenceEquals(this, GameManager.PlayUI) || UseGameChrome)
                GameDisplayText.Render(renderer, this);
        }

        private UIControl? GetTooltipControl(UIControl? control)
        {
            UIControl? curr = control;
            while (curr != null)
            {
                if (!string.IsNullOrEmpty(curr.Tooltip) || curr.TooltipIcon != null || !string.IsNullOrEmpty(curr.TooltipShortcut))
                    return curr;
                if (curr is IButton btn && !string.IsNullOrEmpty(btn.HoverName))
                    return curr;
                curr = curr.Parent;
            }
            return null;
        }

        private void DrawTooltip(Draw2D renderer, UIControl control)
        {
            if (CurrentFont == null) return;
            
            OpenTK.Mathematics.Vector2 size = new OpenTK.Mathematics.Vector2(10, 10);
            OpenTK.Mathematics.Vector2 textSize = OpenTK.Mathematics.Vector2.Zero;
            
            string tooltipText = control.Tooltip ?? "";
            if (string.IsNullOrEmpty(tooltipText) && control is IButton hoverBtn)
                tooltipText = hoverBtn.HoverName ?? "";
            if (!string.IsNullOrEmpty(control.TooltipShortcut))
            {
                if (!string.IsNullOrEmpty(tooltipText)) tooltipText += " ";
                tooltipText += $"({control.TooltipShortcut})";
            }

            if (!string.IsNullOrEmpty(tooltipText))
            {
                textSize = CurrentFont.MeasureString(tooltipText, 0.8f);
                size.X += textSize.X + 10;
                size.Y = System.Math.Max(size.Y, textSize.Y + 10);
            }
            
            if (control.TooltipIcon != null)
            {
                size.X += 32 + 5; // Assumed 32x32 icon max bounds
                size.Y = System.Math.Max(size.Y, 32 + 10);
            }

            // Anchor to the control's center (not the mouse) so the tip stays under the icon/button.
            const float gap = 6f;
            Vector2 abs = control.GetAbsolutePosition();
            Vector2 ctrlSize = control.Size;
            float centerX = abs.X + ctrlSize.X * 0.5f;
            float centerY = abs.Y + ctrlSize.Y * 0.5f;

            Vector2 pos = new Vector2(centerX - size.X * 0.5f, abs.Y + ctrlSize.Y + gap);
            // Prefer below; if that would clip the bottom of this UI, flip above the control.
            float uiH = Size.Y > 1f ? Size.Y : GameManager.ScreenSize.Y;
            float uiW = Size.X > 1f ? Size.X : GameManager.ScreenSize.X;
            if (pos.Y + size.Y > uiH - 4f)
                pos.Y = abs.Y - size.Y - gap;

            // Keep fully on-screen horizontally / vertically.
            pos.X = Math.Clamp(pos.X, 4f, Math.Max(4f, uiW - size.X - 4f));
            pos.Y = Math.Clamp(pos.Y, 4f, Math.Max(4f, uiH - size.Y - 4f));

            // If clamp pushed it onto the control, nudge to the side of the center instead.
            if (pos.Y < abs.Y + ctrlSize.Y && pos.Y + size.Y > abs.Y)
            {
                pos.Y = centerY - size.Y * 0.5f;
                pos.X = centerX + ctrlSize.X * 0.5f + gap;
                if (pos.X + size.X > uiW - 4f)
                    pos.X = centerX - ctrlSize.X * 0.5f - gap - size.X;
                pos.X = Math.Clamp(pos.X, 4f, Math.Max(4f, uiW - size.X - 4f));
                pos.Y = Math.Clamp(pos.Y, 4f, Math.Max(4f, uiH - size.Y - 4f));
            }

            var theme = GetActiveTheme(control.OwnerUI) ?? CurrentTheme;
            OpenTK.Mathematics.Vector4 bgColor = theme?.TooltipBgColor
                ?? new OpenTK.Mathematics.Vector4(0.10f, 0.11f, 0.14f, 0.98f);
            OpenTK.Mathematics.Vector4 borderColor = theme?.TooltipBorderColor
                ?? new OpenTK.Mathematics.Vector4(0.35f, 0.55f, 0.85f, 0.9f);
            OpenTK.Mathematics.Vector4 textColor = theme?.TooltipTextColor
                ?? theme?.TextColor
                ?? OpenTK.Mathematics.Vector4.One;

            // Tooltips must stay readable over busy UI — never inherit glass BackgroundColor alpha.
            if (bgColor.W < 0.92f)
                bgColor.W = 0.98f;
            if (borderColor.W < 0.75f)
                borderColor.W = 0.9f;
            textColor.W = 1f;

            renderer.DrawRect(pos, size, bgColor, null);
            renderer.DrawRectOutline(pos, size, borderColor, 1f);

            float startX = pos.X + 5;
            float cy = pos.Y + size.Y * 0.5f;

            if (control.TooltipIcon != null)
            {
                OpenTK.Mathematics.Vector2 iconSize = new OpenTK.Mathematics.Vector2(32, 32); 
                // Fit actual icon size if smaller
                if (control.TooltipIcon.Width < 32) iconSize.X = control.TooltipIcon.Width;
                if (control.TooltipIcon.Height < 32) iconSize.Y = control.TooltipIcon.Height;

                renderer.DrawRect(new OpenTK.Mathematics.Vector2(startX, cy - iconSize.Y * 0.5f), iconSize, OpenTK.Mathematics.Vector4.One, control.TooltipIcon);
                startX += iconSize.X + 5;
            }

            if (!string.IsNullOrEmpty(tooltipText))
            {
                CurrentFont.DrawString(renderer, tooltipText, new OpenTK.Mathematics.Vector2(startX, cy - textSize.Y * 0.5f + CurrentFont.Ascent * 0.8f - 3f), 0.8f, textColor);
            }
        }

        /// <summary>Draws the active tooltip when it belongs to an OS-hosted floating panel.</summary>
        internal void RenderExternalPanelTooltip(Draw2D renderer, IWindow hostPanel, Vector2 clientMouse)
        {
            if (!_tooltipVisible || _tooltipControl == null || CurrentFont == null)
                return;

            if (_tooltipControl.FindExternalFloatingWindow() != hostPanel)
                return;

            DrawTooltip(renderer, _tooltipControl);
        }

        public void Update(FrameEventArgs args)
        {
            bool raiseFrameDefer = ReferenceEquals(this, GameManager.CurrentUI);
            if (raiseFrameDefer)
                FrameDefer.Run(FramePhase.BeforeUiUpdate);

            // Process thread-safe dispatch queue
            lock (_postQueue)
            {
                while (_postQueue.Count > 0)
                {
                    _postQueue.Dequeue().Invoke();
                }
            }

            float dt = (float)args.Time;
            TickFade(dt);

            // Play-surface display text lifetime
            if (ReferenceEquals(this, GameManager.PlayUI))
                GameDisplayText.Update(dt);

            if (GameManager.ActiveInGameUI != null && ReferenceEquals(this, GameManager.PlayOrCurrentUI))
                GameManager.LayoutActiveInGameUI();

            // Update Mouse Local Position
            LocalMousePosition = Vivid3D.Input.GameInput.MousePosition - ScreenOffset;

            // Space-solo layout changes are queued during input and applied here,
            // before dock update/render, so the tree is not mutated mid-ProcessInput.
            PanelSoloController.ApplyPending(this);

            // Update background docking layout first
            Dock?.OnUpdate(args);

            // Update Logic
            CopySnapshot(Roots, _rootsSnapshot);
            for (int i = 0; i < _rootsSnapshot.Count; i++)
            {
                var root = _rootsSnapshot[i];
                if (root == Dock) continue;
                if (root is IWindow fw && FloatingWindowManager.IsExternal(fw)) continue;
                root.OnUpdate(args);
            }
            CopySnapshot(EditorRoots, _editorRootsSnapshot);
            for (int i = 0; i < _editorRootsSnapshot.Count; i++)
            {
                var root = _editorRootsSnapshot[i];
                if (root is IWindow fw && FloatingWindowManager.IsExternal(fw)) continue;
                root.OnUpdate(args);
            }
            CopySnapshot(Overlays, _overlaysSnapshot);
            for (int i = 0; i < _overlaysSnapshot.Count; i++)
                _overlaysSnapshot[i].OnUpdate(args);
            if (MainMenu != null)
            {
                AddRestoreInitialLayoutMenuItem(MainMenu);
            }
            bool hadShell = _shellTitleBar != null;
            EnsureShellTitleBar();
            // First time the caption appears after Host binds — push menu/toolbar below it.
            if (!hadShell && _shellTitleBar != null && MainMenu != null
                && MainMenu.Position.Y < IEditorShellTitleBar.BarHeight - 0.5f)
            {
                float titleH = IEditorShellTitleBar.BarHeight;
                _shellTitleBar.Position = Vector2.Zero;
                _shellTitleBar.Size = new Vector2(Size.X > 1f ? Size.X : MainMenu.Size.X, titleH);
                float menuH = MainMenu.Size.Y;
                MainMenu.Position = new Vector2(0f, titleH);
                if (ToolBar != null && ToolBar.IsVisible && !ToolBar.IsFloating
                    && ToolBar.DockEdge == ToolBarDockEdge.Top)
                {
                    float thick = ToolBar.MeasureDockSpan();
                    ToolBar.Position = new Vector2(0f, titleH + menuH);
                    if (Dock != null)
                    {
                        float status = StatusBar != null && StatusBar.IsVisible ? StatusBar.Size.Y : 0f;
                        float top = titleH + menuH + thick;
                        Dock.Position = new Vector2(Dock.Position.X, top);
                        Dock.Size = new Vector2(Dock.Size.X, Math.Max(1f, Size.Y - top - status));
                        Dock.RecalculateLayout();
                    }
                }
            }
            ShellTitleBar?.OnUpdate(args);
            MainMenu?.OnUpdate(args);
            ToolBar?.OnUpdate(args);
            StatusBar?.OnUpdate(args);

            // Input Logic
            if (HandleInputInUpdate) ProcessInput();

            // Tooltip Tracking
            if (ProjectInfo.CurrentRunMode == RunMode.Playing && !AllowInputDuringPlay)
            {
                _tooltipControl = null;
                _tooltipVisible = false;
                _hoverTimer = 0f;
            }
            else if (HoveredControl != _lastHoveredControl)
            {
                _lastHoveredControl = HoveredControl;
                var newTooltipControl = GetTooltipControl(HoveredControl);
                
                if (newTooltipControl != _tooltipControl)
                {
                    _tooltipControl = newTooltipControl;
                    if (_tooltipControl == null)
                    {
                        _tooltipVisible = false;
                        _hoverTimer = 0f;
                    }
                    else if (!_tooltipVisible)
                    {
                        _hoverTimer = 0f;
                    }
                }
            }

            if (_tooltipControl != null && !_tooltipVisible)
            {
                _hoverTimer += (float)args.Time;
                if (_hoverTimer >= 0.4f) 
                {
                    _tooltipVisible = true;
                }
            }

            // Global Drag End Check
            // If mouse is released and we are still dragging (meaning no control handled the Drop), end the drag.
            // ONLY execute this if this UI is responsible for global drag clearing.
            // This MUST happen after all controls had a chance to ProcessInput!
            if (HandleGlobalDragEnd && DragData != null && Vivid3D.Input.GameInput.IsButtonReleased((int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left))
            {
                // OS-hosted panels finish dock drops in FloatingWindowManager (mouse may release over main window).
                if (DragData is IWindow { IsExternalFloating: true })
                {
                    // skip — FloatingWindowManager.Update handles drop + EndDrag
                }
                else if (!DragDropHandled && DragDropTarget != null && DragDropTarget.IsVisible && DragDropTarget.IsEnabled)
                {
                    // Release slightly outside the drop target still completes the drop (edge / title / dock misses).
                    object data = DragData;
                    UIControl target = DragDropTarget;
                    try
                    {
                        global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[GameUI] DROP FALLBACK on {target.GetType().Name} ({target.Name})");
                        target.OnDrop(data);
                        DragDropHandled = true;
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[GameUI] Drop fallback failed: {ex.Message}");
                    }
                    EndDrag();
                }
                else if (!DragDropHandled && DragData is DragContent)
                {
                    // No sticky target claimed — end without applying (don't leave a stuck ghost).
                    global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[GameUI] DragContent release with no DragDropTarget — cancelling drag.");
                    EndDrag();
                }
                else
                {
                    EndDrag();
                }
            }

            // Apply Win32 cursor for main-window UI (OS panels set their own in FloatingWindowHost).
            // Skip while play-mode Game mouse lock owns the host cursor, or a project game cursor is drawn.
            if (!FloatingWindowManager.SuppressMainUiInput
                && !Vivid3D.Input.GameInput.IsGameMouseLocked
                && (!Vivid3D.Core.GameCursorOverlay.IsActive
                    // Scene View play: editor chrome around the viewport keeps its normal cursors; only the
                    // viewport (HideOsPointer) hands the pointer to the game cursor.
                    || (SystemCursor.SceneViewPlayActive && !SystemCursor.HideOsPointer)))
                SystemCursor.ApplyForUi();

            if (raiseFrameDefer)
                FrameDefer.Run(FramePhase.AfterUiUpdate);
        }

        public static object? DragData { get; internal set; }
        public static UIControl? DragSource { get; internal set; }
        /// <summary>Last control that accepted the current drag via <see cref="UIControl.OnDragEnter"/>.</summary>
        public static UIControl? DragDropTarget { get; set; }
        /// <summary>Set when a control successfully completes <see cref="UIControl.OnDrop"/> for this drag.</summary>
        public static bool DragDropHandled { get; set; }
        public static Action<Draw2D, OpenTK.Mathematics.Vector2>? DragVisualRenderer { get; private set; }
        public static Vector2 DragPreviewAnchor { get; private set; }
        /// <summary>
        /// Set during a nested canvas render (e.g. GUI designer) that already drew the drop ghost,
        /// so the host UI does not draw a second, wrongly placed silhouette.
        /// </summary>
        public static bool SuppressInCanvasDragVisual { get; set; }

        /// <summary>
        /// Unified title + menu + top toolbar fill from the active theme (Modern Dark / Light).
        /// Mid stop sits near the menu so the strip reads as one bevel, not only the toolbar row.
        /// </summary>
        private void DrawShellChromeBackdrop(Draw2D renderer)
        {
            if (!UsesShellChrome) return;
            float h = ShellTitleHeight;
            if (MainMenu != null && MainMenu.IsVisible)
                h = Math.Max(h, MainMenu.Position.Y + MainMenu.Size.Y);
            if (ToolBar != null && ToolBar.IsVisible && !ToolBar.IsFloating
                && ToolBar.DockEdge == ToolBarDockEdge.Top)
                h = Math.Max(h, ToolBar.Position.Y + ToolBar.Size.Y);
            if (h < 1f) return;

            var theme = CurrentTheme;
            float w = Size.X > 1f ? Size.X : (Host?.ClientSize.X ?? 0);
            Vector4 top = theme.ShellChromeTop;
            Vector4 bot = theme.ShellChromeBottom;
            Vector4 mid = Vector4.Lerp(top, bot, 0.48f);
            mid.W = 1f;
            float midT = ShellTitleHeight > 1f
                ? Math.Clamp((ShellTitleHeight + (MainMenu?.Size.Y ?? 24f) * 0.55f) / h, 0.28f, 0.62f)
                : 0.45f;

            renderer.DrawRectGradientVertical3(
                Vector2.Zero, new Vector2(w, h),
                top, mid, bot, midT, null, BlendMode.Solid);

            // Quiet top edge + title/menu hairline (strength follows light vs dark)
            float sheen = theme.IsLight ? 0.22f : 0.07f;
            float titleEdge = theme.IsLight ? 0.12f : 0.05f;
            renderer.DrawRect(Vector2.Zero, new Vector2(w, 1.25f),
                new Vector4(1f, 1f, 1f, sheen), null, BlendMode.Alpha);
            if (ShellTitleHeight > 1f)
            {
                renderer.DrawRect(new Vector2(0f, ShellTitleHeight - 1f), new Vector2(w, 1f),
                    new Vector4(1f, 1f, 1f, titleEdge), null, BlendMode.Alpha);
                renderer.DrawRect(new Vector2(0f, ShellTitleHeight), new Vector2(w, 1f),
                    new Vector4(0f, 0f, 0f, theme.IsLight ? 0.10f : 0.28f), null, BlendMode.Alpha);
            }
            renderer.DrawRect(new Vector2(0f, h - 1f), new Vector2(w, 1f), theme.ShellChromeBorder, null, BlendMode.Solid);
        }
    }
}
