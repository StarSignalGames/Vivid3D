using System;
using System.IO;
using Vivid3D.Draw;
using OpenTK.Mathematics;
using Vivid3D.World;
using OpenTK.Graphics.OpenGL4;
using Vivid3D.Input;
using Vivid3D.UI;

namespace Vivid3D.Core
{
    /// <summary>Global game-loop services: frame timing and frame rate, the screen size, and which in-game user interface is active.</summary>
    public static class GameManager
    {
        public static GameMap? CurrentMap { get; set; }
        public static GameCamera Camera { get; } = new GameCamera();
        public static IStateHost? StateHost { get; set; }
        public static Draw2D? Renderer { get; set; }
        public static Vivid3D.UI.GameUI? CurrentUI { get; set; }

        /// <summary>
        /// Play-surface UI for in-game overlays (fade, HUD). Prefer this over <see cref="CurrentUI"/>
        /// so editor chrome is not faded during Scene View / Test Project play.
        /// </summary>
        public static Vivid3D.UI.GameUI? PlayUI { get; set; }

        /// <summary>Play UI when available, otherwise the active state UI.</summary>
        public static Vivid3D.UI.GameUI? PlayOrCurrentUI => PlayUI ?? CurrentUI;

        private static UICollection? _activeOverlayUi;
        private static string? _activeOverlayUiPath;
        private static MouseMode? _activeOverlaySavedMouseMode;
        private static bool? _activeOverlaySavedUseOpacity;
        private static float _activeOverlaySavedOpacity = 1f;
        private static InGameUI? _activeInGameUi;

        /// <summary>
        /// Overlay currently shown by <see cref="SetActiveUI"/>, if any.
        /// </summary>
        public static UICollection? ActiveUI => _activeOverlayUi;

        /// <summary>
        /// Code-built overlay currently shown by <see cref="SetActiveUI(InGameUI?)"/>, if any.
        /// </summary>
        public static InGameUI? ActiveInGameUI => _activeInGameUi;

        /// <summary>
        /// True while inventory / pause / save / settings overlays are up.
        /// Event waits, notifications, and similar play systems should not advance.
        /// </summary>
        public static bool ArePlaySystemsPaused => _activeInGameUi != null;

        /// <summary>
        /// Load a designer <c>.ui</c> onto the play surface and switch the mouse to GUI mode.
        /// Pass null/empty to clear the overlay and restore the previous mouse mode.
        /// </summary>
        public static void SetActiveUI(string? uiPath)
        {
            if (string.IsNullOrWhiteSpace(uiPath))
            {
                ClearActiveUI();
                return;
            }

            string normalized = ResourceManager.NormalizePath(uiPath);
            if (_activeOverlayUi != null
                && string.Equals(_activeOverlayUiPath, normalized, StringComparison.OrdinalIgnoreCase))
            {
                EnsureActiveUiMouseGui();
                return;
            }

            ClearActiveUI(restoreMouse: false);

            var host = PlayOrCurrentUI;
            if (host == null)
            {
                Console.WriteLine("[GameManager] SetActiveUI: no PlayUI/CurrentUI to mount on.");
                return;
            }

            Vector2 target = ResolveActiveUiTargetSize(host);
            UICollection collection;
            try
            {
                collection = ResourceManager.LoadUI(normalized, target.X > 0f && target.Y > 0f ? target : null);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameManager] SetActiveUI failed to load '{normalized}': {ex.Message}");
                return;
            }

            if (collection.Count == 0)
            {
                Console.WriteLine($"[GameManager] SetActiveUI: UI '{normalized}' has no roots.");
                return;
            }

            CaptureActiveUiHostOpacity(host);
            host.AddCollection(collection);
            _activeOverlayUi = collection;
            _activeOverlayUiPath = normalized;
            OffsetOverlayRootsForShell(host, collection);
            EnsureActiveUiMouseGui();
            Console.WriteLine($"[GameManager] SetActiveUI '{normalized}' ({collection.Count} root(s)).");
        }

        /// <summary>
        /// Mount a code-built <see cref="InGameUI"/> on the play surface and switch the mouse to GUI mode.
        /// Pass null to clear the overlay and restore the previous mouse mode.
        /// </summary>
        public static void SetActiveUI(InGameUI? ui)
        {
            if (ui == null)
            {
                ClearActiveUI();
                return;
            }

            if (ReferenceEquals(_activeInGameUi, ui))
            {
                EnsureActiveUiMouseGui();
                return;
            }

            ClearActiveUI(restoreMouse: false);

            var host = PlayOrCurrentUI;
            if (host == null)
            {
                Console.WriteLine("[GameManager] SetActiveUI: no PlayUI/CurrentUI to mount on.");
                return;
            }

            Vector2 target = ResolveActiveUiTargetSize(host);
            if ((target.X < 1f || target.Y < 1f) && host.Size.X >= 1f && host.Size.Y >= 1f)
                target = host.UsesShellChrome ? host.ContentSize : host.Size;
            Vector2 origin = host.ContentOrigin;
            UICollection collection;
            try
            {
                collection = ui.CreateControls(target);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameManager] SetActiveUI {ui.GetType().Name} failed: {ex.Message}");
                return;
            }

            if (collection.Count == 0)
            {
                Console.WriteLine($"[GameManager] SetActiveUI: {ui.GetType().Name} built no controls.");
                return;
            }

            CaptureActiveUiHostOpacity(host);
            host.AddCollection(collection);
            _activeOverlayUi = collection;
            _activeOverlayUiPath = null;
            _activeInGameUi = ui;
            ui.MarkShown();
            EnsureActiveUiMouseGui();
            ui.ApplyLayout(target, origin);
            Console.WriteLine($"[GameManager] SetActiveUI {ui.GetType().Name} ({collection.Count} root(s)).");
        }

        /// <summary>Recompute <see cref="ActiveInGameUI"/> control rects for the current play size.</summary>
        public static void LayoutActiveInGameUI()
        {
            if (_activeInGameUi == null)
                return;
            var host = PlayOrCurrentUI;
            if (host == null)
                return;
            _activeInGameUi.ApplyLayout(ResolveActiveUiTargetSize(host), host.ContentOrigin);
        }

        /// <summary>
        /// Shift file-loaded ActiveUI roots below the editor shell title when chrome is on.
        /// </summary>
        private static void OffsetOverlayRootsForShell(GameUI host, UICollection collection)
        {
            float top = host.ContentInsetTop;
            if (top < 0.5f) return;
            foreach (var control in collection)
                control.Position = new Vector2(control.Position.X, control.Position.Y + top);
        }

        /// <summary>Remove the overlay from <see cref="SetActiveUI"/> and restore mouse mode.</summary>
        public static void ClearActiveUI() => ClearActiveUI(restoreMouse: true);

        private static void ClearActiveUI(bool restoreMouse)
        {
            var closing = _activeInGameUi;
            var overlay = _activeOverlayUi;
            _activeInGameUi = null;
            _activeOverlayUi = null;
            _activeOverlayUiPath = null;

            closing?.MarkRemoved();

            if (overlay != null)
            {
                var host = PlayOrCurrentUI;
                if (host != null)
                {
                    foreach (var control in overlay)
                    {
                        host.Roots.Remove(control);
                        host.EditorRoots.Remove(control);
                        host.Overlays.Remove(control);
                        control.OwnerUI = null;
                        try { control.Dispose(); }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[GameManager] ActiveUI dispose failed: {ex.Message}");
                        }
                    }

                    // Keypad.ui (and similar) enable UseOpacity on the play host; restore so later
                    // overlays like PlayerMenu are not left permanently translucent.
                    RestoreActiveUiHostOpacity(host);
                }
                else
                {
                    _activeOverlaySavedUseOpacity = null;
                }
            }

            if (restoreMouse)
                RestoreActiveUiMouse();
        }

        private static void CaptureActiveUiHostOpacity(GameUI host)
        {
            if (_activeOverlaySavedUseOpacity != null)
                return;
            _activeOverlaySavedUseOpacity = host.UseOpacity;
            _activeOverlaySavedOpacity = host.Opacity;
        }

        private static void RestoreActiveUiHostOpacity(GameUI host)
        {
            if (_activeOverlaySavedUseOpacity == null)
                return;
            host.UseOpacity = _activeOverlaySavedUseOpacity.Value;
            host.Opacity = _activeOverlaySavedOpacity;
            _activeOverlaySavedUseOpacity = null;
        }

        private static void EnsureActiveUiMouseGui()
        {
            // Save the real mode (main menu is already GUI while Playing; GameState is Game).
            // Do not assume Playing == Game — that hid the cursor after Settings → Back on menus.
            if (_activeOverlaySavedMouseMode == null)
                _activeOverlaySavedMouseMode = GameInput.MouseMode;

            GameInput.SetMouseMode(MouseMode.GUI, StateHost);
        }

        private static void RestoreActiveUiMouse()
        {
            if (_activeOverlaySavedMouseMode == null)
                return;

            MouseMode restore = _activeOverlaySavedMouseMode.Value;
            _activeOverlaySavedMouseMode = null;
            GameInput.SetMouseMode(restore, StateHost);
        }

        private static Vector2 ResolveActiveUiTargetSize(GameUI host)
        {
            if (GameInput.PlayViewportSize.X > 0f && GameInput.PlayViewportSize.Y > 0f)
                return GameInput.PlayViewportSize;
            // Editor shell caption is not part of the playable / overlay layout area.
            if (host.UsesShellChrome)
            {
                Vector2 content = host.ContentSize;
                if (content.X > 0f && content.Y > 0f)
                    return content;
            }
            if (host.Size.X > 0f && host.Size.Y > 0f)
                return host.Size;
            if (ScreenSize.X > 0f && ScreenSize.Y > 0f)
                return ScreenSize;
            return Vector2.Zero;
        }

        public static Vector2 ScreenSize { get; set; }
        public static float DeltaTime { get; private set; }
        public static int FPS { get; set; }

        /// <summary>
        /// Show the FPS counter while playing. Off by default: in play the counter is hidden, and F3 toggles it
        /// (GameState.UpdateState). Outside play (editing) the editor's own FPS settings apply unchanged.
        /// </summary>
        public static bool ShowPlayFps { get; set; }

        /// <summary>True when the FPS counter should be drawn right now: always outside play, in play only when
        /// <see cref="ShowPlayFps"/> is on.</summary>
        public static bool FpsCounterAllowed =>
            ProjectInfo.CurrentRunMode != RunMode.Playing || ShowPlayFps;

        /// <summary>
        /// Global simulation / cinematic time multiplier (1 = realtime).
        /// Written by <see cref="World.CineTimeTrack"/> while a time event is active.
        /// </summary>
        public static float TimeScale
        {
            get => _timeScale;
            set
            {
                float clamped = Math.Clamp(value, 0.01f, 10f);
                if (Math.Abs(_timeScale - clamped) < 0.0001f) return;
                _timeScale = clamped;
                ApplyAudioTimeScale(_timeScale);
            }
        }

        private static float _timeScale = 1f;

        /// <summary>Wall-clock delta scaled by <see cref="TimeScale"/>.</summary>
        public static float ScaledDeltaTime(float wallDt) => wallDt * _timeScale;

        /// <summary>Reset time scale to realtime (cine stop / leave play).</summary>
        public static void ResetTimeScale()
        {
            if (Math.Abs(_timeScale - 1f) < 0.0001f) return;
            _timeScale = 1f;
            ApplyAudioTimeScale(1f);
        }

        private static void ApplyAudioTimeScale(float scale)
        {
            // All live Channel / StreamChannel instances opt in via AffectedByTimeTracks.
            Vivid3D.Audio.TimedAudio.ApplyTimeScale(scale);
        }

        public static CinePlaybackContext? ActiveCinematicContext { get; set; }

        /// <summary>True while the cinematic editor is exporting to video (forces sync GPU render).</summary>
        public static bool CineExportInProgress { get; set; }

        /// <summary>Seconds per exported video frame while <see cref="CineExportInProgress"/>.</summary>
        public static float CineExportFrameDelta { get; set; }

        /// <summary>When true, export captures overlays on black — no Scene View 3D render.</summary>
        public static bool CineExportOverlayOnly { get; set; }
        /// <summary>Currently playing cinematic (editor preview or in-game EventRunner), if any.</summary>
        public static GameCine? ActiveCinematic { get; set; }
        /// <summary>
        /// Optional override for 3D audio listener (e.g. SceneView editor camera while cine Preview Camera is on).
        /// When set, takes priority over cinematic track / ActiveCamera.
        /// </summary>
        public static CameraComponent? AudioListenerCameraOverride { get; set; }
        public static string? ActiveNarrationText { get; set; }
        public static float ActiveNarrationProgress { get; set; }
        /// <summary>Active cinematic Text Track credits / title card (game font overlay).</summary>
        public static string? ActiveCinematicText { get; set; }
        public static float ActiveCinematicTextAlpha { get; set; }
        /// <summary>0 = sharp, 1 = fully blurred (Blur fade in/out).</summary>
        public static float ActiveCinematicTextBlur { get; set; }
        /// <summary>0 = clean, 1 = full cyber glitch (RGB split + horizontal tear bands).</summary>
        public static float ActiveCinematicTextGlitch { get; set; }
        /// <summary>0 = fully corrupted, 1 = fully assembled (staggered slice handover).</summary>
        public static float ActiveCinematicTextGlitchSettle { get; set; } = 1f;
        /// <summary>Local clip time (seconds) for animating glitch noise during fades.</summary>
        public static float ActiveCinematicTextGlitchPhase { get; set; }
        /// <summary>Proportional text anchor X (0 = left, 1 = right).</summary>
        public static float ActiveCinematicTextPosX { get; set; } = 0.5f;
        /// <summary>Proportional text anchor Y (0 = top, 1 = bottom).</summary>
        public static float ActiveCinematicTextPosY { get; set; } = 0.5f;
        /// <summary>Text font size in pixels (re-baked).</summary>
        public static float ActiveCinematicTextFontSize { get; set; } = 48f;
        /// <summary>Text RGBA color (default white).</summary>
        public static Vector4 ActiveCinematicTextColor { get; set; } = Vector4.One;
        /// <summary>Optional image for the active cine text clip (renders instead of text when set).</summary>
        public static Tex2D? ActiveCinematicTextImage { get; set; }
        /// <summary>Fullscreen cine Screen Color wash (RGBA). Drawn under text overlays.</summary>
        public static Vector4 ActiveCinematicScreenColor { get; set; }
        /// <summary>True while a Screen Color track owns the wash this frame.</summary>
        public static bool ActiveCinematicScreenColorActive { get; set; }
        public static string? ProjectPath { get; set; }
        /// <summary>
        /// Initializes the engine systems for the game.
        /// </summary>
        public static void Initialize(int width, int height)
        {
            EngineDiagnostics.ApplyDefaults();
            if (ProjectInfo.Mode == EngineMode.Game)
                GameRenderer.ApplyGameBuildDefaults();
            ScreenSize = new Vector2(width, height);
            if (Renderer == null)
            {
                Renderer = new Draw2D(width, height);
            }
            else
            {
                Renderer.Resize(width, height);
            }

            // Standalone GamePlayer has no S3DEditor listener — rebuild textures on settings change.
            if (ProjectInfo.IsStandaloneGamePlayer)
            {
                EngineSettings.Changed -= OnStandaloneEngineSettingsChanged;
                EngineSettings.Changed += OnStandaloneEngineSettingsChanged;
            }

            // Load cinematic shader if not already loaded
            if (_cineShader == null)
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string cineVert = Path.Combine(baseDir, "Shaders/MapCine.vert");
                string cineFrag = Path.Combine(baseDir, "Shaders/MapCine.frag");
                if (File.Exists(cineVert) && File.Exists(cineFrag))
                {
                    _cineShader = new Shader(cineVert, cineFrag);
                }
            }

            // Create blank normal (128, 128, 255)
            if (BlankNormal == null)
            {
                byte[] data = new byte[16 * 16 * 4];
                for (int i = 0; i < data.Length; i += 4)
                {
                    data[i] = 128;     // R
                    data[i + 1] = 128; // G
                    data[i + 2] = 255; // B
                    data[i + 3] = 255; // A
                }
                BlankNormal = new Tex2D(16, 16, data);
            }

            // Create blank white (255, 255, 255)
            if (BlankWhite == null)
            {
                byte[] data = new byte[16 * 16 * 4];
                for (int i = 0; i < data.Length; i++) data[i] = 255;
                BlankWhite = new Tex2D(16, 16, data);
            }

            // Create blank depth (255, 255, 255) - Max height for solid objects/sprites
            if (BlankDepth == null)
            {
                byte[] data = new byte[64 * 64 * 4];
                for (int i = 0; i < data.Length; i += 4)
                {
                    data[i] = 255;     // R
                    data[i + 1] = 255; // G
                    data[i + 2] = 255; // B
                    data[i + 3] = 255; // A
                }
                BlankDepth = new Tex2D(64, 64, data);
            }

            // Create blank floor depth (0, 0, 0) - Floor height for tiles
            if (BlankFloorDepth == null)
            {
                byte[] data = new byte[64 * 64 * 4];
                for (int i = 0; i < data.Length; i += 4)
                {
                    data[i] = 0;     // R
                    data[i + 1] = 0; // G
                    data[i + 2] = 0; // B
                    data[i + 3] = 255; // A
                }
                BlankFloorDepth = new Tex2D(64, 64, data);
            }

            // Create blank black (0, 0, 0)
            if (BlankBlack == null)
            {
                byte[] data = new byte[16 * 16 * 4];
                for (int i = 0; i < data.Length; i += 4)
                {
                    data[i] = 0;
                    data[i + 1] = 0;
                    data[i + 2] = 0;
                    data[i + 3] = 255;
                }
                BlankBlack = new Tex2D(16, 16, data);
            }

            // Create blank flat tile depth (16, 16, 16) - For uniform tile height
            if (BlankFlatTileDepth == null)
            {
                byte[] data = new byte[64 * 64 * 4];
                for (int i = 0; i < data.Length; i += 4)
                {
                    data[i] = 16;     // R
                    data[i + 1] = 16; // G
                    data[i + 2] = 16; // B
                    data[i + 3] = 255; // A
                }
                BlankFlatTileDepth = new Tex2D(64, 64, data);
            }

            // Create default metallic (0 = dielectric) — used only as an explicit map, not an implicit fallback
            if (DefaultMetallic == null)
            {
                byte v = 0;
                byte[] data = new byte[16 * 16 * 4];
                for (int i = 0; i < data.Length; i += 4)
                {
                    data[i] = v;
                    data[i + 1] = v;
                    data[i + 2] = v;
                    data[i + 3] = 255;
                }
                DefaultMetallic = new Tex2D(16, 16, data);
            }

            // Create default roughness (0.5 = mid / neutral)
            if (DefaultRoughness == null)
            {
                byte v = (byte)(0.5f * 255);
                byte[] data = new byte[16 * 16 * 4];
                for (int i = 0; i < data.Length; i += 4)
                {
                    data[i] = v;
                    data[i + 1] = v;
                    data[i + 2] = v;
                    data[i + 3] = 255;
                }
                DefaultRoughness = new Tex2D(16, 16, data);
            }
            // Initialize Audio System (OpenAL)
            Vivid3D.Audio.GameAudio.InitAudio();

            EngineDiagnostics.LogVerbose($"[GameManager] Initialized with resolution: {width}x{height}");
        }

        private static void OnStandaloneEngineSettingsChanged()
        {
            // SettingsMenu Apply owns the chunked rebuild + progress bar.
            if (EngineSettings.SuppressTextureRebuildOnChanged)
                return;
            EngineSettings.RebuildTextures();
        }

        public static Tex2D BlankNormal { get; private set; } = null!;
        public static Tex2D BlankWhite { get; private set; } = null!;
        public static Tex2D BlankDepth { get; private set; } = null!;
        public static Tex2D BlankFloorDepth { get; private set; } = null!;
        public static Tex2D BlankBlack { get; private set; } = null!;
        public static Tex2D BlankFlatTileDepth { get; private set; } = null!;
        public static Tex2D DefaultMetallic { get; private set; } = null!;
        public static Tex2D DefaultRoughness { get; private set; } = null!;
        private static Shader? _cineShader;
        private static RenderTarget2D? _captureBuffer;
        public static bool ForceNoLighting { get; set; } = false;

        /// <summary>
        /// Loads a map from the given path relative to the project/content folder.
        /// Automatically handles VFS and physical disk fallback via ResourceManager.
        /// </summary>
        public static GameMap? LoadMap(string relativePath)
        {
            Console.WriteLine($"[GameManager] Loading map: {relativePath}");

            // Ensure we handle extensions correctly
            string mapPath = relativePath.EndsWith(".map") ? relativePath : relativePath + ".map";
            
            // Create a temporary map and let Load populate it.
            var map = new GameMap(1, 1, 1);
            
            try
            {
                map.Load(mapPath, Camera);
                CurrentMap = map;
                Console.WriteLine($"[GameManager] Successfully loaded map: {mapPath} ({map.Width}x{map.Height})");
                return map;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameManager] Error loading map '{mapPath}': {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Updates the current map and its objects.
        /// </summary>
        public static void Update(float dt)
        {
            float scaled = ScaledDeltaTime(dt);
            DeltaTime = scaled;
            Vivid3D.Scripting.ScriptManager.Instance.Update();
            CurrentMap?.Update(scaled);
        }

        /// <summary>
        /// Renders the current map to the screen.
        /// </summary>
        public static void RenderMap(Vector2 viewportSize)
        {
            ScreenSize = viewportSize;
            if (CurrentMap == null || Renderer == null) return;

            // 1. Ensure capture buffer is ready and correctly sized (HDR so emissive values > 1.0 survive)
            if (_captureBuffer == null || _captureBuffer.Width != (int)viewportSize.X || _captureBuffer.Height != (int)viewportSize.Y)
            {
                _captureBuffer?.Dispose();
                _captureBuffer = new RenderTarget2D((int)viewportSize.X, (int)viewportSize.Y, OpenTK.Graphics.OpenGL4.PixelInternalFormat.Rgba16f);
            }

            // 2. Capture raw scene
            Renderer.PushRenderTarget(_captureBuffer);
            if (!GameRenderer.IsVulkan)
            {
                GL.ClearColor(0, 0, 0, 1);
                GL.Clear(ClearBufferMask.ColorBufferBit);
            }

            bool hasLights = CurrentMap.HasAnyLight();
            if (hasLights && _cineShader != null && !ForceNoLighting)
            {
                CurrentMap.RenderCinematic(Renderer, Camera, viewportSize, _cineShader);
            }
            else
            {
                Renderer.Begin();
                CurrentMap.RenderNoLighting(Renderer, Camera, viewportSize);
                Renderer.End();
            }
            Renderer.PopRenderTarget();

            // 3. Apply Post-Processing
            // We resize PP buffers to match viewport
            CurrentMap.PostProcesses.Resize((int)viewportSize.X, (int)viewportSize.Y);
            
            // Render from capture buffer to the current target (usually screen)
            CurrentMap.PostProcesses.ApplyAll(Renderer, _captureBuffer, null, (maskRenderer, tag) => {
                Vector2 viewCenter = new Vector2(viewportSize.X * 0.5f, viewportSize.Y * 0.5f);
                if (tag == "Sprites_Full") {
                    CurrentMap.RenderSpritesMask(maskRenderer, Camera, viewCenter, null);
                } 
                // Note: Selection outline is typically an editor feature, but we support FullScene here.
            });
        }
    }
}
