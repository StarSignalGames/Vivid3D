using Vivid3D.UI;
using Vivid3D.Draw;
using Font = Vivid3D.Draw.Font;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using System;
using VirtualEditor.Runtime;
using Vivid3D.Core;
using Vivid3D.Input;
using Vivid3D.States;

namespace VirtualEditor.UI
{
    /// <summary>
    /// An IWindow that renders a GameRunner's output into a RenderTarget2D,
    /// then blits the result to the window content area.
    /// </summary>
    public class IGamePreview : IWindow
    {
        private GameRunner? _runner;
        private Draw2D? _renderer;
        
        private UIControl? _previewHoveredControl;
        private UIControl? _previewMouseLockedControl;
        private bool _osPointerHiddenByPreview;
        private Font? _previewFont;
        private UITheme? _previewTheme;

        public GameRunner? Runner
        {
            get => _runner;
            set => _runner = value;
        }

        /// <summary>
        /// The Draw2D renderer used for blitting the RT to the content area.
        /// Must be set externally (typically the state's renderer).
        /// </summary>
        public Draw2D? Renderer
        {
            get => _renderer;
            set => _renderer = value;
        }

        public Action? OnStopClicked { get; set; }

        private TextButton _stopButton;
        private TextLabel _statusLabel;

        public IGamePreview()
        {
            Title = "Game Preview";
            ShowTitleBar = true;
            IsDraggable = true;
            IsResizable = true;
            ShowCloseButton = true;
            BackgroundColor = new Vector4(0.0f, 0.0f, 0.0f, 1.0f);
            // Vulkan game states render into the main editor swapchain; do not host in a satellite OS window.
            CanBeOSWindow = false;
            StayOnTop = false;

            // Toolbar area inside the window
            _stopButton = new TextButton
            {
                Text = "[#] Stop",
                Size = new Vector2(80, 24),
                Position = new Vector2(10, 4),
                TextScale = 0.8f,
                ShowBody = true,
                Tooltip = "Stop the preview"
            };
            _stopButton.OnClick = () =>
            {
                _runner?.Stop();
                OnStopClicked?.Invoke();
            };
            AddChild(_stopButton);

            this.OnClose = () =>
            {
                _runner?.Stop();
                OnStopClicked?.Invoke();
            };

            _statusLabel = new TextLabel
            {
                Text = "Compiling...",
                Size = new Vector2(400, 24),
                Position = new Vector2(100, 4),
                TextScale = 0.75f,
                TextColor = new Vector4(0.6f, 0.8f, 0.6f, 1.0f)
            };
            AddChild(_statusLabel);

            // Disable scrollbar for this window
            EnableScrollbar = false;

            // Disable scroll container children so they don't interfere
            foreach (var child in Children)
            {
                if (child is IScrollContainer)
                {
                    child.IsEnabled = false;
                    child.IsVisible = false;
                }
            }
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);

            if (_runner != null && _runner.IsRunning
                && GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Escape)
                && (GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftShift)
                    || GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightShift)))
            {
                _runner.Stop();
                OnStopClicked?.Invoke();
                return;
            }

            if (_runner != null && _runner.IsIntroPlaying)
            {
                Vector2 absPos = GetAbsolutePosition();
                float topOffset = TitleBarHeight + 32;
                Vector2 contentPos = absPos + new Vector2(1, topOffset);
                Vector2 contentSize = Size;
                contentSize.Y -= topOffset;
                var contentClient = new Vector2i((int)Math.Max(1, contentSize.X), (int)Math.Max(1, contentSize.Y));
                if (_runner.ClientSize != contentClient)
                {
                    _runner.ClientSize = contentClient;
                    _runner.NotifyClientResize();
                }

                _runner.Update(args);
            }
            else if (_runner != null && _runner.IsRunning)
            {
                // Calculate preview content coordinates
                    Vector2 absPos = GetAbsolutePosition();
                    float topOffset = TitleBarHeight + 32;
                    Vector2 contentPos = absPos + new Vector2(1, topOffset);
                    Vector2 contentSize = Size;
                    contentSize.Y -= topOffset;

                    // Backup global input/UI state
                    float oldMx = GameInput.MouseX;
                    float oldMy = GameInput.MouseY;
                    var oldHovered = GameUI.HoveredControl;
                    var oldLocked = GameUI.MouseLockedControl;
                    var oldFont = GameUI.CurrentFont;
                    var oldTheme = GameUI.CurrentTheme;
                    var oldPlayMouse = GameInput.PlayMousePosition;

                    // Compute local coordinates
                    float localMx = oldMx - contentPos.X;
                    float localMy = oldMy - contentPos.Y;
                    bool isMouseOverPreview = localMx >= 0 && localMy >= 0 && localMx <= contentSize.X && localMy <= contentSize.Y;

                    // Hide OS cursor over the preview when a project game cursor is drawn there.
                    if (_runner != null
                        && GameCursorOverlay.ShouldReplaceOsCursor()
                        && isMouseOverPreview
                        && !GameInput.IsGameMouseLocked)
                    {
                        if (_runner.CursorState != CursorState.Hidden)
                            _runner.CursorState = CursorState.Hidden;
                    }
                    else if (_runner != null
                             && !GameInput.IsGameMouseLocked
                             && _runner.CursorState == CursorState.Hidden)
                    {
                        GameInput.SyncHostCursor(_runner);
                    }

                    // Game mouse locked (intro scenes, FPS look): the game owns the pointer, so blank the
                    // editor window's OS cursor while it is over the preview.
                    // Menus (GUI mode) with a project game cursor draw their own pointer, so hide the OS one there too.
                    bool hideOsPointer = _runner != null && isMouseOverPreview
                        && (GameInput.IsGameMouseLocked || GameCursorOverlay.ShouldReplaceOsCursor());
                    if (hideOsPointer != _osPointerHiddenByPreview)
                    {
                        SystemCursor.SetHideOsPointer(hideOsPointer);
                        _osPointerHiddenByPreview = hideOsPointer;
                    }
                    else if (hideOsPointer)
                    {
                        SystemCursor.SetHideOsPointer(true);
                    }

                    // Mask mouse buttons if not over preview and not locked, to prevent misclicks.
                    // Skip while Game mouse is grabbed — cursor is centered on the host window and
                    // often outside the preview rect, which would wipe RMB before Use/interact.
                    bool[] oldButtons = new bool[GameInput.MouseButtons.Length];
                    bool maskButtons = !isMouseOverPreview
                        && _previewMouseLockedControl == null
                        && !GameInput.IsGameMouseLocked;
                    if (maskButtons)
                    {
                        Array.Copy(GameInput.MouseButtons, oldButtons, GameInput.MouseButtons.Length);
                        Array.Clear(GameInput.MouseButtons, 0, GameInput.MouseButtons.Length);
                    }

                    // Apply preview state
                    GameInput.MouseX = localMx;
                    GameInput.MouseY = localMy;
                    GameInput.PlayViewportSize = contentSize;
                    // Locked look: aim at viewport centre (matches SceneView). Do not use the
                    // host-centred grab position remapped into preview space.
                    if (GameInput.MouseMode == MouseMode.Game)
                        GameInput.PlayMousePosition = contentSize * 0.5f;
                    else
                        GameInput.PlayMousePosition = new Vector2(localMx, localMy);
                    GameUI.HoveredControl = _previewHoveredControl;
                    GameUI.MouseLockedControl = _previewMouseLockedControl;

                    // Initialize preview-specific state from runner if null
                    if (_previewFont == null) _previewFont = _runner.CurrentFont;
                    if (_previewTheme == null) _previewTheme = _runner.CurrentTheme;

                    GameUI.CurrentFont = _previewFont;
                    GameUI.CurrentTheme = _previewTheme;

                    _runner.Update(args);

                    // Save preview state
                    _previewHoveredControl = GameUI.HoveredControl;
                    _previewMouseLockedControl = GameUI.MouseLockedControl;
                    _previewFont = GameUI.CurrentFont;
                    _previewTheme = GameUI.CurrentTheme;
                    
                    // Sync back to runner so it stays persistent if the runner is swapped but same preview is used (unlikely but good for consistency)
                    _runner.CurrentFont = _previewFont;
                    _runner.CurrentTheme = _previewTheme;

                    // Restore host mouse/UI chrome state. Keep PlayViewportSize as the preview
                    // content rect — restoring the prior value (often Zero / SceneView leftover)
                    // made LayoutActiveInGameUI / Esc PauseMenu scale to ~half height ~50% of the time.
                    GameInput.MouseX = oldMx;
                    GameInput.MouseY = oldMy;
                    GameInput.PlayMousePosition = oldPlayMouse;
                    GameUI.HoveredControl = oldHovered;
                    GameUI.MouseLockedControl = oldLocked;
                    GameUI.CurrentFont = oldFont;
                    GameUI.CurrentTheme = oldTheme;

                if (maskButtons)
                {
                    Array.Copy(oldButtons, GameInput.MouseButtons, GameInput.MouseButtons.Length);
                }
            }

            if (_runner != null)
                _statusLabel.Text = _runner.StatusMessage;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            // Calculate content area (below title bar + toolbar)
            Vector2 contentSize = Size;
            float topOffset = TitleBarHeight + 32; // title bar + toolbar area
            contentSize.Y -= topOffset;

            if (contentSize.X > 0 && contentSize.Y > 0)
            {
                // Render game (offscreen pass for GameState only)
                if (_runner != null && _runner.IsIntroPlaying)
                {
                    // Drawn after the window frame below, which would otherwise paint over it.
                }
                else if (_runner != null && _runner.IsRunning)
                {
                    // Keep runner size on the content rect only (avoid thrashing RT resize).
                    var contentClient = new Vector2i((int)contentSize.X, (int)contentSize.Y);
                    if (_runner.ClientSize != contentClient)
                    {
                        _runner.ClientSize = contentClient;
                        _runner.NotifyClientResize();
                    }

                    var oldFont = GameUI.CurrentFont;
                    var oldTheme = GameUI.CurrentTheme;

                    if (_previewFont == null) _previewFont = _runner.CurrentFont;
                    if (_previewTheme == null) _previewTheme = _runner.CurrentTheme;

                    GameUI.CurrentFont = _previewFont;
                    GameUI.CurrentTheme = _previewTheme;

                    bool isGameState = _runner.GetCurrentState() is GameState;
                    if (isGameState)
                    {
                        _runner.Render(renderer);
                    }

                    _previewFont = GameUI.CurrentFont;
                    _previewTheme = GameUI.CurrentTheme;
                    _runner.CurrentFont = _previewFont;
                    _runner.CurrentTheme = _previewTheme;

                    GameUI.CurrentFont = oldFont;
                    GameUI.CurrentTheme = oldTheme;
                }
            }

            // Position toolbar elements
            _stopButton.Position = new Vector2(10, 4);
            _statusLabel.Position = new Vector2(100, 7);

            // Render the window frame (background, title bar, border, children)
            base.OnRender(renderer, font);

            // Company intro video: on top of the window frame, inside the content area.
            if (contentSize.X > 0 && contentSize.Y > 0 && _runner != null && _runner.IsIntroPlaying)
            {
                Vector2 introPos = new Vector2(1, topOffset);
                renderer.DrawRect(introPos, contentSize, new Vector4(0f, 0f, 0f, 1f), null, BlendMode.Solid);
                renderer.PushScissor(introPos, contentSize);
                renderer.PushTransform(Matrix4.CreateTranslation(introPos.X, introPos.Y, 0.0f));
                _runner.Render(renderer);
                renderer.PopTransform();
                renderer.PopScissor();
            }

            // Blit scene output and render game UI over the content area
            if (contentSize.X > 0 && contentSize.Y > 0)
            {
                Vector2 localContentPos = new Vector2(1, topOffset);

                if (_runner != null && _runner.IsRunning)
                {
                    var state = _runner.GetCurrentState();
                    if (state is GameState gameState)
                    {
                        // Pipeline like SceneView: blit last UiStable SDR without draining the
                        // GPU on the UI thread (WaitForRender was ~3–4× slower than fullscreen play).
                        if (!gameState.IsSceneLoading)
                        {
                            var tex = gameState.DisplayOutputTex;
                            if (tex != null)
                            {
                                renderer.DrawRect(localContentPos, contentSize, Vector4.One, tex, new Vector2(0, 0), new Vector2(1, 1), BlendMode.Solid);
                            }
                        }
                        else
                        {
                            renderer.DrawRect(localContentPos, contentSize, new Vector4(0.04f, 0.04f, 0.06f, 1f), null, BlendMode.Solid);
                        }

                        var oldFont = GameUI.CurrentFont;
                        var oldTheme = GameUI.CurrentTheme;
                        var oldHovered = GameUI.HoveredControl;

                        if (_previewFont == null) _previewFont = _runner.CurrentFont;
                        if (_previewTheme == null) _previewTheme = _runner.CurrentTheme;

                        GameUI.CurrentFont = _previewFont ?? font ?? GameUI.CurrentFont;
                        GameUI.CurrentTheme = _previewTheme ?? GameUI.CurrentTheme;
                        GameUI.HoveredControl = _previewHoveredControl;

                        // Render sub-state's UI with proper transform and scissor
                        renderer.PushScissor(localContentPos, contentSize);
                        Matrix4 translation = Matrix4.CreateTranslation(localContentPos.X, localContentPos.Y, 0.0f);
                        renderer.PushTransform(translation);

                        gameState.UI.Render(renderer, includePlayOverlays: false);
                        if (!gameState.IsSceneLoading)
                        {
                            // Crosshair / custom HUD overlays (ConversationRuntime hides these while talking).
                            (gameState.ActiveHud ?? Vivid3D.World.SceneHudRuntime.Current)?.DrawFrame(renderer);
                            // Use: prompt before fade so Fade Out covers it too.
                            var promptCam = Vivid3D.World.CurrentScene.ActiveCamera;
                            if (promptCam != null)
                            {
                                Vivid3D.World.NodeInteractionSystem.DrawPrompt(
                                    renderer,
                                    _previewFont ?? font ?? GameUI.CurrentFont,
                                    promptCam,
                                    contentSize);
                            }
                            gameState.UI.RenderPlayOverlays(renderer);
                            Vivid3D.World.CineVideoTrack.RenderActiveOverlay(renderer, Vector2.Zero, contentSize);
                            Vivid3D.World.CineScreenColorTrack.RenderActiveOverlay(renderer, contentSize);
                            Vivid3D.World.CineTextTrack.RenderActiveOverlay(renderer, contentSize);
                            Vivid3D.World.GameMap.RenderNarration(renderer, contentSize);
                        }

                        renderer.PopTransform();
                        renderer.PopScissor();

                        _previewFont = GameUI.CurrentFont;
                        _previewTheme = GameUI.CurrentTheme;
                        _runner.CurrentFont = _previewFont;
                        _runner.CurrentTheme = _previewTheme;

                        GameUI.CurrentFont = oldFont;
                        GameUI.CurrentTheme = oldTheme;
                        GameUI.HoveredControl = oldHovered;
                    }
                    else if (state != null)
                    {
                        // Render 2D State directly on top of the window background
                        var oldFont = GameUI.CurrentFont;
                        var oldTheme = GameUI.CurrentTheme;
                        var oldHovered = GameUI.HoveredControl;

                        if (_previewFont == null) _previewFont = _runner.CurrentFont;
                        if (_previewTheme == null) _previewTheme = _runner.CurrentTheme;

                        GameUI.CurrentFont = _previewFont;
                        GameUI.CurrentTheme = _previewTheme;
                        GameUI.HoveredControl = _previewHoveredControl;

                        renderer.PushScissor(localContentPos, contentSize);
                        Matrix4 translation = Matrix4.CreateTranslation(localContentPos.X, localContentPos.Y, 0.0f);
                        renderer.PushTransform(translation);

                        _runner.Render(renderer);

                        renderer.PopTransform();
                        renderer.PopScissor();

                        _previewFont = GameUI.CurrentFont;
                        _previewTheme = GameUI.CurrentTheme;
                        _runner.CurrentFont = _previewFont;
                        _runner.CurrentTheme = _previewTheme;

                        GameUI.CurrentFont = oldFont;
                        GameUI.CurrentTheme = oldTheme;
                        GameUI.HoveredControl = oldHovered;
                    }
                }
                else
                {
                    // Clear to dark when not running
                    renderer.DrawRect(localContentPos, contentSize, new Vector4(0.05f, 0.05f, 0.05f, 1.0f), null, BlendMode.Solid);
                }
            }
        }

        public override void Dispose()
        {
            if (_osPointerHiddenByPreview)
            {
                SystemCursor.SetHideOsPointer(false);
                _osPointerHiddenByPreview = false;
            }
            _runner?.Dispose();
            base.Dispose();
        }
    }
}
