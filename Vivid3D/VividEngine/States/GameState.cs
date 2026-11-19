using Vivid3D.Draw;
using Vivid3D.Core;
using Vivid3D.World;
using Vivid3D.Graphics;
using Vivid3D.Graphics.DX12;
using Vivid3D.UI;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;
using System;
using System.Threading;
using System.Threading.Tasks;
using OpenTK.Graphics.OpenGL4;
using System.Linq;
using Draw2D = Vivid3D.Draw.Draw2D;

namespace Vivid3D.States
{
    /// <summary>A State for playable game screens. It adds scene loading, a loading screen with progress reporting, and the play HUD.</summary>
    public abstract class GameState : State
    {
        protected Draw2D? UIRenderer;
        protected GameRenderer? Renderer;

        /// <summary>Play-session 3D renderer (for engine settings / upscaling apply).</summary>
        public GameRenderer? PlayRenderer => Renderer;
        public VulkanRTManager? RTManager;
        public RenderContextDX12? DxRenderContext;
        protected GameGraph SceneGraph;
        protected CameraComponent? ActiveCamera;
        private HudBase? _activeHud;

        private bool _sceneLoadBusy;
        private volatile bool _sceneLoadCancelled;
        private Task? _sceneLoadTask;
        private GameSceneLoadOverlay? _sceneLoadOverlay;
        private string? _loadingUiPath;
        private UICollection? _customLoadingUi;
        private IProgressBar? _customLoadProgress;
        private UIControl? _customLoadText;
        private volatile float _sceneLoadProgress;
        private string _loadingSceneDisplayName = "Scene";

        /// <summary>True while <see cref="SetScene"/> is loading on a background thread.</summary>
        public bool IsSceneLoading => _sceneLoadBusy;

        /// <summary>
        /// Optional designer <c>.ui</c> for scene loads. When set before <see cref="SetScene"/>,
        /// that UI is shown instead of the built-in overlay. Expected controls:
        /// <c>LoadProgress</c> (<see cref="IProgressBar"/>) and <c>LoadText</c> (<see cref="TextLabel"/>).
        /// Pass null/empty to clear and use the built-in loader again.
        /// </summary>
        public void SetLoadingUI(string? path)
        {
            _loadingUiPath = string.IsNullOrWhiteSpace(path) ? null : path.Trim();
        }

        /// <summary>
        /// Show the loading UI (custom <see cref="SetLoadingUI"/> or built-in) for mid-play
        /// loads such as save-game restore. Pass scene display name / image / scenario from
        /// the save payload when no <c>.scene</c> file path is available.
        /// </summary>
        public void BeginLoadingScreen(string displayName, string? sceneImagePath = null, string? sceneScenario = null)
        {
            if (UI == null || Window == null)
                return;

            _sceneLoadBusy = true;
            _sceneLoadCancelled = false;

            // Same as SetScene: tear down play HUD so quickslots/compass are not drawn
            // on top of the loading UI.
            SceneHudRuntime.Stop(ref _activeHud);

            var ui = UI;
            ui.Host = Window;
            ui.UseGameChrome = true;
            ui.AllowInputDuringPlay = true;
            ui.HandleInputInUpdate = true;
            var viewport = new Vector2(
                Math.Max(1, Window.ClientSize.X), Math.Max(1, Window.ClientSize.Y));
            ui.FadeOverlaySize = viewport;
            GameManager.PlayUI = ui;

            HideSceneLoadOverlay();
            ShowSceneLoadUi(ui, viewport, scenePath: null, displayName, sceneImagePath, sceneScenario);
        }

        /// <summary>Update loading progress (0–1). Safe to call from a background load thread.</summary>
        public void ReportLoadingProgress(float fraction)
            => ReportSceneLoadProgress(fraction);

        /// <summary>Hide the loading UI and clear the busy flag.</summary>
        public void EndLoadingScreen()
        {
            HideSceneLoadOverlay();
            _sceneLoadBusy = false;
            _sceneLoadTask = null;
        }

        /// <summary>
        /// Restart SceneHud after a mid-play save restore (HUD was stopped in
        /// <see cref="BeginLoadingScreen"/>).
        /// </summary>
        public void RestartPlayHud()
        {
            if (UI == null || Window == null || SceneGraph == null)
                return;

            var viewport = new Vector2(
                Math.Max(1, Window.ClientSize.X), Math.Max(1, Window.ClientSize.Y));
            SceneHudRuntime.Stop(ref _activeHud);
            UI.Host = Window;
            UI.UseGameChrome = true;
            UI.AllowInputDuringPlay = true;
            UI.HandleInputInUpdate = true;
            UI.FadeOverlaySize = viewport;
            GameManager.PlayUI = UI;
            SceneGuiSettings.Apply(SceneGraph);
            _activeHud = SceneHudRuntime.TryStart(SceneGraph, UI, viewport);
        }

        /// <summary>Active play HUD (crosshair / conversation host), if started.</summary>
        public HudBase? ActiveHud => _activeHud;

        /// <summary>True when this frame submitted a GPU UI blit chained to the swapchain.</summary>
        public bool SubmittedSwapchainUi { get; private set; }

        /// <summary>
        /// Tonemapped SDR for display. Game Preview uses a stable copy so tonemap DontCare
        /// cannot wipe the buffer while the editor Draw2D submit is still sampling it.
        /// </summary>
        public Tex2D? DisplayOutputTex =>
            IsDx12
                ? DxRenderContext?.SdrOutputTex
                : (RTManager?.UiStableSdrTex ?? RTManager?.SdrOutputTex);

        /// <summary>
        /// Block until the last scene frame's tonemapped SDR is safe, then copy it to a
        /// UI-stable buffer for Game Preview blits (SceneView is swapchain-chained and
        /// does not need this copy).
        /// </summary>
        public void WaitForRender()
        {
            if (Renderer == null) return;
            Renderer.Wait();
            if (IsDx12) return;

            if (RTManager != null)
            {
                Renderer.WithRenderContext(RTManager, () =>
                {
                    Renderer.WaitForPresentationComplete();
                    RTManager.CopySdrToUiStable();
                });
            }
            else
            {
                Renderer.WaitForPresentationComplete();
            }
        }

        private bool _sceneRenderPrepared;
        // Framebuffer size the last scene frame was recorded at. A menu freeze only reuses that frame.
        private int _scenePreparedW;
        private int _scenePreparedH;
        private int _physicsWarmupFrames;
        private readonly EnvironmentIblHost _iblHost = new();
        private bool IsDx12 => Vivid3D.Graphics.Graphics.IsInitialized
            && Vivid3D.Graphics.Graphics.Backend == GraphicsBackend.DX12;

        public GameState()
        {
            SceneGraph = new GameGraph();
        }

        public override void InitState()
        {
            base.InitState();

            int fbW = Window.FramebufferSize.X;
            int fbH = Window.FramebufferSize.Y;

            if (IsDx12)
            {
                Console.WriteLine("[GameState] Initializing DX12 render context.");
            }
            else
            {
                try
                {
                    RTManager = new VulkanRTManager(Vivid3D.Vulkan.VulkanEngine.Context, fbW, fbH);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[GameState] Failed to initialize Vulkan RT: {ex.Message}");
                }
            }

            UIRenderer = new Draw2D(fbW, fbH);
            Renderer = new GameRenderer();
            // Same 3D post stack as SceneView so SetScene can apply authored .scene PP
            // settings. An empty InstancePostProcesses list makes ApplyPostProcesses defer
            // to "pending" (editor-only), leaving Test Project / GamePlayer with no effects.
            if (IsDx12)
            {
                Renderer.InstancePostProcesses.Add(new CinematicSSR { Enabled = false, DebugMode = 0 });
                Renderer.InstancePostProcesses.Add(new RainPuddlePostProcess { Enabled = false });
                Renderer.InstancePostProcesses.Add(new RainVolumePostProcess { Enabled = false });
                Renderer.InstancePostProcesses.Add(new RainLensPostProcess { Enabled = false });
                Renderer.InstancePostProcesses.Add(new AcesTonemapPostProcess { Enabled = false });
            }
            else
            {
                Renderer.InstancePostProcesses.Add(new CinematicSSR { Enabled = false, DebugMode = 0 });
                Renderer.InstancePostProcesses.Add(new RainPuddlePostProcess { Enabled = false });
                Renderer.InstancePostProcesses.Add(new RainVolumePostProcess { Enabled = false });
                Renderer.InstancePostProcesses.Add(new RainLensPostProcess { Enabled = false });
                Renderer.InstancePostProcesses.Add(new CinematicMotionBlur
                {
                    Enabled = false,
                    ShutterAngle = 0.5f,
                    SampleCount = 64,
                    Strength = 1.0f,
                    DebugMode = CinematicMotionBlur.CMBlurDebugMode.Off
                });
                Renderer.InstancePostProcesses.Add(new BloomPostProcess { Enabled = false });
                Renderer.InstancePostProcesses.Add(new LensFlarePostProcess { Enabled = false });
                Renderer.InstancePostProcesses.Add(new AcesTonemapPostProcess { Enabled = false });
            }
            SceneSerializer.EnsureStandardPostProcesses(Renderer.InstancePostProcesses);
            SceneSerializer.ApplyPendingPostProcesses(Renderer.InstancePostProcesses);
            // Match SceneView lighting defaults so Create Build is not darker than Test Project
            // when no editor SceneView has seeded AmbientColor.
            GameRenderer.AmbientColor = new Vector3(0.12f, 0.13f, 0.16f);
            if (GameRenderer.EnvironmentIntensity <= 1e-8f)
                GameRenderer.EnvironmentIntensity = GameRenderer.DefaultEnvironmentIntensity;

            _iblHost.SetRenderContext(RTManager);
            GameRenderer.OnSceneRenderSettingsApplied -= OnSceneEnvironmentSettingsApplied;
            GameRenderer.OnSceneRenderSettingsApplied += OnSceneEnvironmentSettingsApplied;
            _iblHost.EnsureProcessorInited();
            if (IsDx12)
            {
                GameRenderer.EnableGtao = false;
                GameRenderer.EnableCinematicSSR = false;
                DxRenderContext = Renderer.EnsureDx12Context((uint)fbW, (uint)fbH);
            }
        }

        private void OnSceneEnvironmentSettingsApplied()
            => _iblHost.NotifySceneEnvironmentChanged();

        public void SetScene(string path)
        {
            if (SceneGraph == null) SceneGraph = new GameGraph();
            if (_sceneLoadBusy || string.IsNullOrWhiteSpace(path))
                return;

            MemDiag.Checkpoint($"GameState.SetScene BEGIN path={path}");

            // OpenScene often runs while already Playing (e.g. intro → mission).
            // Play() no-ops when State == Playing, which skipped StartEvent (FadeIn)
            // and never called OnInit on the new roots (player mesh, etc.).
            // Tear down the old play session first; keep the fade overlay so
            // FadeOut → load → StartEvent FadeIn stays continuous.
            if (SceneGraph.State != GraphState.Stopped)
                SceneGraph.StopForSceneChange();

            SceneHudRuntime.Stop(ref _activeHud);
            ActiveCamera = null;

            _sceneLoadBusy = true;
            _sceneLoadCancelled = false;

            var ui = UI;
            ui.Host = Window;
            ui.UseGameChrome = true;
            ui.AllowInputDuringPlay = true;
            ui.HandleInputInUpdate = true;
            var viewport = new Vector2(
                Math.Max(1, Window.ClientSize.X), Math.Max(1, Window.ClientSize.Y));
            ui.FadeOverlaySize = viewport;
            GameManager.PlayUI = ui;

            HideSceneLoadOverlay();
            ShowSceneLoadUi(ui, viewport, path);

            var graph = SceneGraph;
            var renderer = Renderer;
            int mainThreadId = Environment.CurrentManagedThreadId;

            void RunOnMain(Action action)
            {
                if (Environment.CurrentManagedThreadId == mainThreadId)
                {
                    action();
                    return;
                }

                using var done = new ManualResetEventSlim(false);
                Exception? error = null;
                ui.Post(() =>
                {
                    try { action(); }
                    catch (Exception ex) { error = ex; }
                    finally { done.Set(); }
                });
                done.Wait();
                if (error != null)
                    throw new InvalidOperationException(error.Message, error);
            }

            _sceneLoadTask = Task.Run(() =>
            {
                SceneSerializer.LoadSceneResult? result = null;
                try
                {
                    result = ResourceManager.LoadScene(
                        graph,
                        path,
                        renderer,
                        new SceneSerializer.SceneLoadOptions
                        {
                            OnProgress = (fraction, _) => ReportSceneLoadProgress(fraction),
                            RunOnMainThread = RunOnMain
                        });
                    MemDiag.Checkpoint($"GameState.SetScene after LoadScene path={path}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[GameState] Scene load failed: {ex.Message}");
                }

                ui.Post(() =>
                {
                    try
                    {
                        if (!_sceneLoadCancelled && result != null)
                            ApplyLoadedScene(result, path);
                        else if (!_sceneLoadCancelled)
                            Console.WriteLine($"[GameState] SetScene failed to load '{path}'.");
                    }
                    finally
                    {
                        HideSceneLoadOverlay();
                        _sceneLoadBusy = false;
                        _sceneLoadTask = null;
                    }
                });
            });
        }

        private bool _playFireStartEvent = true;
        private Action? _beforePlayHook;
        private Action? _afterPlayHook;

        /// <summary>
        /// As <see cref="SetScene"/>, but the scene comes from JSON text (a snapshot, or a composed scene) and the play start
        /// can be tuned: <paramref name="fireStartEvent"/> false = not a new game (no start event), and the hooks run just
        /// before / after the graph starts playing. It goes through the very same teardown, loading screen, Bake and HUD
        /// start as SetScene, which keeps the renderer's baked scene in step with the graph.
        /// <paramref name="onFinished"/> always runs on the main thread when the load is over, successful or not.
        /// </summary>
        public bool SetSceneFromJson(string json, string displayName, bool fireStartEvent, Action? beforePlay, Action? afterPlay, Action? onFinished)
        {
            if (SceneGraph == null) SceneGraph = new GameGraph();
            if (_sceneLoadBusy || string.IsNullOrWhiteSpace(json))
                return false;

            if (SceneGraph.State != GraphState.Stopped)
                SceneGraph.StopForSceneChange();

            SceneHudRuntime.Stop(ref _activeHud);
            ActiveCamera = null;

            _sceneLoadBusy = true;
            _sceneLoadCancelled = false;
            _playFireStartEvent = fireStartEvent;
            _beforePlayHook = beforePlay;
            _afterPlayHook = afterPlay;

            var ui = UI;
            ui.Host = Window;
            ui.UseGameChrome = true;
            ui.AllowInputDuringPlay = true;
            ui.HandleInputInUpdate = true;
            var viewport = new Vector2(Math.Max(1, Window.ClientSize.X), Math.Max(1, Window.ClientSize.Y));
            ui.FadeOverlaySize = viewport;
            GameManager.PlayUI = ui;

            HideSceneLoadOverlay();
            ShowSceneLoadUi(ui, viewport, null, displayName);

            var graph = SceneGraph;
            var renderer = Renderer;
            int mainThreadId = Environment.CurrentManagedThreadId;

            void RunOnMain(Action action)
            {
                if (Environment.CurrentManagedThreadId == mainThreadId)
                {
                    action();
                    return;
                }
                using var done = new ManualResetEventSlim(false);
                Exception? error = null;
                ui.Post(() =>
                {
                    try { action(); }
                    catch (Exception ex) { error = ex; }
                    finally { done.Set(); }
                });
                done.Wait();
                if (error != null)
                    throw new InvalidOperationException(error.Message, error);
            }

            _sceneLoadTask = Task.Run(() =>
            {
                SceneSerializer.LoadSceneResult? result = null;
                try
                {
                    result = SceneSerializer.LoadSceneFromJson(graph, json, renderer, "", new SceneSerializer.SceneLoadOptions
                    {
                        OnProgress = (fraction, _) => ReportSceneLoadProgress(fraction),
                        RunOnMainThread = RunOnMain
                    });
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[GameState] Scene load from JSON failed: " + ex.Message);
                }

                ui.Post(() =>
                {
                    try
                    {
                        if (!_sceneLoadCancelled && result != null)
                            ApplyLoadedScene(result, displayName);
                        else if (!_sceneLoadCancelled)
                            Console.WriteLine("[GameState] SetSceneFromJson failed to load '" + displayName + "'.");
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("[GameState] SetSceneFromJson apply failed: " + ex);
                    }
                    finally
                    {
                        HideSceneLoadOverlay();
                        _sceneLoadBusy = false;
                        _sceneLoadTask = null;
                        _beforePlayHook = null;
                        _afterPlayHook = null;
                        _playFireStartEvent = true;
                        try { onFinished?.Invoke(); } catch (Exception ex) { Console.WriteLine("[GameState] onFinished: " + ex.Message); }
                    }
                });
            });
            return true;
        }

        private void ShowSceneLoadUi(
            GameUI ui,
            Vector2 viewport,
            string? scenePath,
            string? displayNameOverride = null,
            string? sceneImageOverride = null,
            string? sceneScenarioOverride = null)
        {
            _sceneLoadProgress = 0.01f;
            _loadingSceneDisplayName = !string.IsNullOrWhiteSpace(displayNameOverride)
                ? displayNameOverride.Trim()
                : (!string.IsNullOrWhiteSpace(scenePath)
                    ? ResourceManager.ResolveSceneDisplayName(scenePath)
                    : "Scene");
            string? sceneImagePath = !string.IsNullOrWhiteSpace(sceneImageOverride)
                ? sceneImageOverride
                : (!string.IsNullOrWhiteSpace(scenePath) ? ResourceManager.PeekSceneImagePath(scenePath!) : null);
            string? sceneScenario = !string.IsNullOrWhiteSpace(sceneScenarioOverride)
                ? sceneScenarioOverride
                : (!string.IsNullOrWhiteSpace(scenePath) ? ResourceManager.PeekSceneScenario(scenePath!) : null);

            // Popping the menu clears interaction statics but PlayFont must stay available for
            // LoadText / progress % (GamePlayer has no editor CurrentFont fallback).
            ui.UseOpacity = false;
            ui.Opacity = 1f;
            if (GameUI.PlayFont == null)
                SceneGuiSettings.ApplyForDesigner(SceneGraph);

            if (!string.IsNullOrEmpty(_loadingUiPath))
            {
                try
                {
                    var collection = ResourceManager.LoadUI(_loadingUiPath, viewport);
                    if (collection.Count > 0)
                    {
                        ui.AddCollection(collection);
                        _customLoadingUi = collection;
                        _customLoadProgress = collection.FindControl<IProgressBar>("LoadProgress");
                        // Designer labels are ILabel; TextLabel is used elsewhere — match either by name.
                        _customLoadText = collection.FindControl<UIControl>("LoadText");
                        if (_customLoadProgress != null)
                            _customLoadProgress.SmoothAnimation = false;

                        if (_customLoadProgress == null)
                            Console.WriteLine($"[GameState] Loading UI '{_loadingUiPath}': no control named LoadProgress.");
                        if (_customLoadText == null)
                            Console.WriteLine($"[GameState] Loading UI '{_loadingUiPath}': no control named LoadText.");
                        else
                            _customLoadText.Text = $"Loading {_loadingSceneDisplayName}";

                        // Optional IImage named SceneImage — filled from Tools → Scene Settings → Scene Image.
                        var sceneImage = collection.FindControl<IImage>("SceneImage");
                        if (sceneImage != null && !string.IsNullOrWhiteSpace(sceneImagePath))
                            sceneImage.TexturePath = sceneImagePath;

                        // Optional ISmartText named SceneScenario — from Tools → Scene Settings → Scene Scenario.
                        var scenarioText = collection.FindControl<ISmartText>("SceneScenario");
                        if (scenarioText != null && !string.IsNullOrWhiteSpace(sceneScenario))
                            scenarioText.Text = sceneScenario;

                        SyncCustomLoadProgressUi();
                        return;
                    }

                    Console.WriteLine($"[GameState] Loading UI '{_loadingUiPath}' was empty — using built-in loader.");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[GameState] Failed to load SetLoadingUI '{_loadingUiPath}': {ex.Message} — using built-in loader.");
                }
            }

            _sceneLoadOverlay = GameSceneLoadOverlay.Show(ui, _loadingSceneDisplayName, sceneImagePath);
            _sceneLoadOverlay.Report(_sceneLoadProgress);
        }

        private void ReportSceneLoadProgress(float fraction)
        {
            _sceneLoadProgress = Math.Clamp(fraction, 0f, 1f);
            _sceneLoadOverlay?.Report(_sceneLoadProgress);
            // Custom LoadProgress is synced on the UI thread in UpdateState.
        }

        private void SyncCustomLoadProgressUi()
        {
            float p = _sceneLoadProgress;
            if (_customLoadProgress != null)
                _customLoadProgress.Progress = p;
            // LoadText stays "Loading <SceneName>" — percentage is on LoadProgress.
        }

        private void HideSceneLoadOverlay()
        {
            if (_sceneLoadOverlay != null)
            {
                UI.RemoveControl(_sceneLoadOverlay); // RemoveControl disposes
                _sceneLoadOverlay = null;
            }

            if (_customLoadingUi != null)
            {
                foreach (var root in _customLoadingUi.ToList())
                {
                    if (root == null) continue;
                    if (UI.Roots.Contains(root))
                        UI.RemoveControl(root);
                    else
                    {
                        try { root.Dispose(); } catch { }
                    }
                }
                _customLoadingUi = null;
                _customLoadProgress = null;
                _customLoadText = null;
            }
        }

        private void ApplyLoadedScene(SceneSerializer.LoadSceneResult result, string path)
        {
            ActiveCamera = null;
            if (!string.IsNullOrEmpty(result.ActiveGameCameraNodeName))
                ActiveCamera = FindCameraByName(SceneGraph, result.ActiveGameCameraNodeName);

            if (ActiveCamera == null)
                ActiveCamera = FindFirstCamera(SceneGraph);

            if (ActiveCamera != null)
                ActiveCamera.AspectRatio = (float)Window.FramebufferSize.X / Window.FramebufferSize.Y;

            if (Renderer != null)
            {
                // Bake against this GameState's RT so the particle system belongs to the
                // preview renderer (not the editor SceneView RT).
                MemDiag.Checkpoint("GameState.SetScene before Bake");
                if (RTManager != null)
                    Renderer.WithRenderContext(RTManager, () => Renderer.Bake(SceneGraph));
                else
                    Renderer.Bake(SceneGraph);
                MemDiag.Checkpoint("GameState.SetScene after Bake");
                MemDiag.DumpNamedTotals("after Bake");

                var particles = Renderer.RasterManager?.ParticleSystem;
                if (particles == null)
                    Console.WriteLine("[GameState] No ParticleSystem after Bake — scene FX will not render.");
                ParticleFXNode.BindAllInGraph(SceneGraph, particles);
            }

            CurrentScene.Bind(SceneGraph, ActiveCamera);
            FPSController.InvalidateFindPlayerCache();
            CurrentScene.InvalidateTagQueryCache();
            SceneGraph.InvalidateStableIdIndex();
            CurrentScene.SetParticleSystem(Renderer?.RasterManager?.ParticleSystem);
            // Keep host play-camera hooks in sync after mid-play OpenScene / SetScene
            // (same issue as editor: cine restore can leave a previous-scene camera selected).
            if (ActiveCamera != null && CinePlaybackContext.HostSetActiveCamera3D != null)
                CinePlaybackContext.HostSetActiveCamera3D(ActiveCamera);
            CurrentScene.ViewportSize = new Vector2(
                Window.FramebufferSize.X, Window.FramebufferSize.Y);

            // GameState.SetScene always means "play this scene". Do not gate on CurrentRunMode:
            // PopState of the previous menu calls State.DestroyState which sets RunMode.Stopped,
            // which previously skipped HUD and broke StartConversation / crosshair.
            ProjectInfo.CurrentRunMode = RunMode.Playing;
            Vivid3D.Input.GameInput.SetMouseMode(Vivid3D.Input.MouseMode.Game, Window);

            var viewport = new Vector2(
                Math.Max(1, Window.ClientSize.X), Math.Max(1, Window.ClientSize.Y));
            SceneHudRuntime.Stop(ref _activeHud);
            UI.Host = Window;
            UI.UseGameChrome = true;
            UI.AllowInputDuringPlay = true;
            UI.HandleInputInUpdate = true;
            UI.FadeOverlaySize = viewport;
            GameManager.PlayUI = UI;
            // Apply GUI font/theme even when no HudBase script is assigned (needed for DisplayText).
            SceneGuiSettings.Apply(SceneGraph);
            // Session global before HUD so player/quests exist for StartEvent scripts.
            bool hadGlobal = GameGlobalRuntime.Current != null;
            GameGlobalRuntime.EnsureStarted();
            if (hadGlobal)
                GameGlobalRuntime.NotifySceneLoaded(SceneGraph);
            // HUD before Play so StartEvent → StartConversation can mount ConversationUI.
            _activeHud = SceneHudRuntime.TryStart(SceneGraph, UI, viewport);

            var beforePlay = _beforePlayHook;
            var afterPlay = _afterPlayHook;
            _beforePlayHook = null;
            _afterPlayHook = null;
            beforePlay?.Invoke();
            SceneGraph.Play(fireStartEvent: _playFireStartEvent, fireBeginPlayLogic: true);
            _playFireStartEvent = true;
            afterPlay?.Invoke();
            // Skip/stabilize physics for a couple frames after a heavy SetScene hitch.
            _physicsWarmupFrames = 2;
            // OnSceneRenderSettingsApplied may have fired during load (before we subscribed
            // or with no GameState IBL host). Ensure cubemap bake starts for Game Preview.
            _iblHost.SetRenderContext(RTManager);
            _iblHost.NotifySceneEnvironmentChanged();
            // Re-apply in case load deferred PP while Current pointed elsewhere.
            if (Renderer != null)
            {
                SceneSerializer.ApplyPendingPostProcesses(Renderer.InstancePostProcesses);
                // LoadScene SyncPostProcesses no-ops when Current is null (Create Build / Test Project).
                RainWeatherSystem.SyncPostProcesses(Renderer.InstancePostProcesses);
            }
            // Scene JSON can overwrite GameRenderer MSAA — restore player prefs (or seed first-run file).
            EngineSettings.ApplyForPlaySession();
            // Test Project preview: the project's graphics tier (engineSettings.json) just replaced the scene's bloom values.
            // Put the authored ones back so the preview looks exactly like the editor's play mode.
            if (Renderer != null && Window != null && Window.GetType().Name == "GameRunner")
                SceneSerializer.ReapplyLastScenePostProcesses(Renderer.InstancePostProcesses);
            Console.WriteLine($"[GameState] Scene ready: {path}");
        }

        public void PrepareSceneRender()
        {
            if (_sceneRenderPrepared)
                return;

            int fbW = Window.FramebufferSize.X;
            int fbH = Window.FramebufferSize.Y;
            if (fbW > 0 && fbH > 0)
            {
                if (IsDx12)
                {
                    if (Renderer != null)
                        DxRenderContext = Renderer.EnsureDx12Context((uint)fbW, (uint)fbH);
                }
                else if (RTManager == null)
                {
                    try
                    {
                        RTManager = new VulkanRTManager(Vivid3D.Vulkan.VulkanEngine.Context, fbW, fbH);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[GameState] Failed to initialize Vulkan RT: {ex.Message}");
                    }
                }
                else if (RTManager.Width != fbW || RTManager.Height != fbH)
                {
                    RTManager.Resize(fbW, fbH);
                }

                if (UIRenderer == null)
                    UIRenderer = new Draw2D(fbW, fbH);
                else if (UIRenderer.ScreenWidth != fbW || UIRenderer.ScreenHeight != fbH)
                    UIRenderer.Resize(fbW, fbH);
            }

            var viewCam = GetViewCamera();
            if (viewCam != null && fbW > 0 && fbH > 0)
                viewCam.AspectRatio = (float)Math.Max(1, fbW) / Math.Max(1, fbH);

            GameGraph drawGraph = CurrentScene.PreviewGraph ?? SceneGraph;

            // While async SetScene is running the graph may be mid-replace — skip 3D.
            // While a full-screen play menu is open the world is covered (the menu draws its own
            // background), so the last recorded frame is reused instead of re-rendering the scene.
            // Only when a frame exists at this exact size; any resize or scene load renders once.
            bool menuFrozen = ProjectInfo.CurrentRunMode == RunMode.Playing
                && GameManager.ActiveInGameUI != null
                && _sceneRenderPrepared
                && !_sceneLoadBusy
                && _scenePreparedW == fbW && _scenePreparedH == fbH;

            bool recorded = false;
            if (menuFrozen)
            {
                recorded = true;
            }
            else if (!_sceneLoadBusy && viewCam != null && Renderer != null)
            {
                if (IsDx12 && DxRenderContext != null)
                {
                    Renderer.Render(DxRenderContext, viewCam, drawGraph);
                    recorded = true;
                }
                else if (RTManager != null)
                {
                    // Test Project (GameRunner): pipeline like SceneView — kick without joining
                    // GPU on the UI thread. RenderIsolated+Wait was the ~110 vs ~400 FPS gap.
                    bool previewHost = Window != null && Window.GetType().Name == "GameRunner";
                    if (previewHost)
                    {
                        if (!Renderer.IsRenderTaskInFlight)
                        {
                            GameRenderer.Current = Renderer;
                            VulkanRTManager.Current = RTManager;
                            if (Renderer.RasterManager != null)
                                VulkanRasterManager.PromoteInstance(Renderer.RasterManager);
                            recorded = Renderer.TryRender(RTManager, viewCam, drawGraph);
                        }
                        else
                        {
                            // Prior frame still recording — keep last prepared blit.
                            recorded = _sceneRenderPrepared;
                        }
                    }
                    else if (ProjectInfo.IsStandaloneGamePlayer)
                        recorded = Renderer.RenderIsolated(RTManager, viewCam, drawGraph);
                    else
                    {
                        Renderer.Render(RTManager, viewCam, drawGraph);
                        recorded = true;
                    }
                }
            }

            // Only mark prepared when a record actually ran — otherwise RenderScene would blit
            // a prior/empty frame (Create Build early-prepare used to hit this with Mode=Editor).
            if (recorded && !menuFrozen)
            {
                _sceneRenderPrepared = true;
                _scenePreparedW = fbW;
                _scenePreparedH = fbH;
            }
        }

        public void BlitSceneToSwapchain()
        {
            SubmittedSwapchainUi = false;

            if (Window != null && Window.GetType().Name == "GameRunner")
                return;

            if (UIRenderer == null)
                return;

            if (ProjectInfo.Mode == EngineMode.Game || ProjectInfo.CurrentRunMode == RunMode.Playing)
                Renderer?.Wait();

            Tex2D? sceneTex = _sceneLoadBusy
                ? null
                : (IsDx12
                    ? DxRenderContext?.SdrOutputTex
                    : (ProjectInfo.IsStandaloneGamePlayer
                        ? (RTManager?.UiStableSdrTex ?? RTManager?.SdrOutputTex)
                        : RTManager?.SdrOutputTex));

            var viewCam = GetViewCamera();
            var fbSize = new Vector2(Window.FramebufferSize.X, Window.FramebufferSize.Y);

            if (IsDx12)
            {
                UIRenderer.Begin(BlendMode.Solid);
                if (sceneTex != null)
                    UIRenderer.DrawRect(Vector2.Zero, fbSize, Vector4.One, sceneTex, new Vector2(0, 0), new Vector2(1, 1));
                else
                    UIRenderer.DrawRect(Vector2.Zero, fbSize, new Vector4(0.04f, 0.04f, 0.06f, 1f), null, BlendMode.Solid);
                if (!CurrentScene.SuppressPlayUi)
                {
                    if (!_sceneLoadBusy && viewCam != null)
                    {
                        NodeInteractionSystem.DrawPrompt(
                            UIRenderer,
                            GameUI.CurrentFont,
                            viewCam,
                            fbSize);
                    }
                    UI.Render(UIRenderer, includePlayOverlays: false);
                    if (!_sceneLoadBusy)
                    {
                        _activeHud?.DrawFrame(UIRenderer);
                        UI.RenderPlayOverlays(UIRenderer);
                        CineVideoTrack.RenderActiveOverlay(UIRenderer, Vector2.Zero, fbSize);
                        CineScreenColorTrack.RenderActiveOverlay(UIRenderer, fbSize);
                        CineTextTrack.RenderActiveOverlay(UIRenderer, fbSize);
                        GameMap.RenderNarration(UIRenderer, fbSize);
                    }
                }
                UIRenderer.End();
                return;
            }

            var swapchain = Vivid3D.Vulkan.VulkanEngine.Swapchain;
            var renderDoneHal = _sceneLoadBusy ? null : Renderer?.GetRenderFinishedSemaphore();
            var renderDoneSem = renderDoneHal != null
                ? new Silk.NET.Vulkan.Semaphore((ulong)(long)renderDoneHal.NativeHandle)
                : default;
            var renderDoneValue = _sceneLoadBusy ? 0UL : (Renderer?.GetRenderFinishedTimelineValue() ?? 0);
            var uiDoneSem = swapchain?.UiDrawFinishedSemaphore ?? default;

            long guiT0 = System.Diagnostics.Stopwatch.GetTimestamp();
            Vivid3D.Core.GuiFrameProfiler.BeginFrame();
            UIRenderer.Begin(BlendMode.Solid);
            if (sceneTex != null)
                UIRenderer.DrawRect(Vector2.Zero, fbSize, Vector4.One, sceneTex, new Vector2(0, 0), new Vector2(1, 1));
            else
                UIRenderer.DrawRect(Vector2.Zero, fbSize, new Vector4(0.04f, 0.04f, 0.06f, 1f), null, BlendMode.Solid);
            if (!CurrentScene.SuppressPlayUi)
            {
                if (!_sceneLoadBusy && viewCam != null)
                {
                    NodeInteractionSystem.DrawPrompt(
                        UIRenderer,
                        GameUI.CurrentFont,
                        viewCam,
                        fbSize);
                }
                UI.Render(UIRenderer, includePlayOverlays: false);
                GuiFrameProfiler.NoteUi(System.Diagnostics.Stopwatch.GetTimestamp() - guiT0, Draw2D.LastFrameFlushCount,
                    GameManager.ActiveInGameUI != null);
                if (!_sceneLoadBusy)
                {
                    _activeHud?.DrawFrame(UIRenderer);
                    UI.RenderPlayOverlays(UIRenderer);
                    CineVideoTrack.RenderActiveOverlay(UIRenderer, Vector2.Zero, fbSize);
                    CineScreenColorTrack.RenderActiveOverlay(UIRenderer, fbSize);
                    CineTextTrack.RenderActiveOverlay(UIRenderer, fbSize);
                    GameMap.RenderNarration(UIRenderer, fbSize);
                }
            }
            UIRenderer.End(waitSemaphore: renderDoneSem, waitTimelineValue: renderDoneValue, signalSemaphore: uiDoneSem);
            SubmittedSwapchainUi = uiDoneSem.Handle != 0;
            GuiFrameProfiler.EndFrame();
        }

        public void RenderScene()
        {
            if (!_sceneRenderPrepared)
                PrepareSceneRender();
            BlitSceneToSwapchain();
            _sceneRenderPrepared = false;
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);
            float dt = (float)args.Time;

            // F3 shows / hides the FPS counter while playing (hidden by default; see GameManager.ShowPlayFps).
            if (ProjectInfo.CurrentRunMode == RunMode.Playing
                && Vivid3D.Input.GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.F3))
                GameManager.ShowPlayFps = !GameManager.ShowPlayFps;

            if ((ProjectInfo.Mode == EngineMode.Game || ProjectInfo.CurrentRunMode == RunMode.Playing)
                && Window != null)
            {
                // In editor play the scene view sets the play viewport and mouse (SceneView.UpdatePlayInputContext);
                // do not overwrite them with the whole window's size and raw window mouse coordinates.
                if (!Vivid3D.Input.GameInput.PlayInputFromEditor)
                    Vivid3D.Input.GameInput.PlayViewportSize = new OpenTK.Mathematics.Vector2(
                        Window.ClientSize.X, Window.ClientSize.Y);
                UI.FadeOverlaySize = Vivid3D.Input.GameInput.PlayViewportSize;
                GameManager.PlayUI = UI;
                if (_activeHud != null)
                    _activeHud.TargetResolution = Vivid3D.Input.GameInput.PlayViewportSize;
                if (!Vivid3D.Input.GameInput.PlayInputFromEditor)
                {
                    if (Vivid3D.Input.GameInput.MouseMode == Vivid3D.Input.MouseMode.Game)
                    {
                        Vivid3D.Input.GameInput.PlayMousePosition = Vivid3D.Input.GameInput.PlayViewportSize * 0.5f;
                    }
                    else
                    {
                        Vivid3D.Input.GameInput.PlayMousePosition = new OpenTK.Mathematics.Vector2(
                            Vivid3D.Input.GameInput.MouseX, Vivid3D.Input.GameInput.MouseY);
                    }
                }
                Vivid3D.Input.GameInput.SyncHostCursor(Window);
            }

            _activeHud?.UpdateFrame(dt);
            GameGlobalRuntime.Tick(dt);
            ConversationRuntime.Update(dt);

            if (_sceneLoadBusy)
            {
                SyncCustomLoadProgressUi();
                return;
            }

            _iblHost.SetRenderContext(RTManager);
            _iblHost.Tick();

            // Keep CurrentScene / ActiveCamera aligned, but never re-force an orphaned
            // pre-load camera after mid-play save load (LoadSceneFromJson clears roots).
            if (!GameCine.IsAnyPlaying)
            {
                var sceneCam = CurrentScene.ActiveCamera;
                bool activeLive = ActiveCamera?.Owner?.Graph != null;
                bool sceneLive = sceneCam?.Owner?.Graph != null;
                if (sceneLive && (!activeLive || !ReferenceEquals(ActiveCamera, sceneCam)))
                    ActiveCamera = sceneCam;
                else if (activeLive)
                    CurrentScene.SetActiveCamera(ActiveCamera);
            }

            float simDt = dt;
            if (_physicsWarmupFrames > 0)
            {
                simDt = 1f / 60f;
                _physicsWarmupFrames--;
            }

            SceneGraph.BeginSimulationFrame();
            SceneGraph.Update(GameManager.ScaledDeltaTime(simDt));
            SceneGraph.UpdateAnimationMatrices();
            // After sim + world refresh so lid/camera WorldMatrix match what will draw.
            NodeInteractionSystem.UpdateCenterPick();
            Renderer?.Update(dt);
        }

        public override void ResizeState(ResizeEventArgs e)
        {
            base.ResizeState(e);
            UIRenderer?.Resize(Window.FramebufferSize.X, Window.FramebufferSize.Y);
            if (ActiveCamera != null)
                ActiveCamera.AspectRatio = (float)Window.FramebufferSize.X / Window.FramebufferSize.Y;
            if (IsDx12 && Renderer != null)
                DxRenderContext = Renderer.EnsureDx12Context((uint)Window.FramebufferSize.X, (uint)Window.FramebufferSize.Y);
        }

        /// <summary>
        /// Quick teardown of the current scene for scripts that are leaving it for good (e.g. end of an
        /// intro). Call right before popping / replacing this state; DestroyState then has nothing left to walk.
        /// </summary>
        public void ExitScene()
        {
            try { SceneGraph?.ExitScene(); }
            catch (Exception ex) { Console.WriteLine($"[GameState] ExitScene failed: {ex.Message}"); }
        }

        public override void DestroyState()
        {
            // Finish or abandon an in-flight SetScene before tearing down GPU.
            // Pump UI.Post while waiting — LoadScene RunOnMainThread / completion use Post.
            _sceneLoadCancelled = true;
            if (_sceneLoadBusy || _sceneLoadTask != null)
            {
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
                while (DateTime.UtcNow < deadline)
                {
                    try { UI.Update(new FrameEventArgs(0)); }
                    catch (Exception ex) { Console.WriteLine($"[GameState] UI pump during load wait: {ex.Message}"); }

                    var task = _sceneLoadTask;
                    if (task == null || task.IsCompleted)
                        break;
                    try { task.Wait(16); }
                    catch (Exception ex) { Console.WriteLine($"[GameState] Wait for scene load: {ex.Message}"); break; }
                }
                try { UI.Update(new FrameEventArgs(0)); } catch { }
            }
            HideSceneLoadOverlay();
            _sceneLoadBusy = false;
            _sceneLoadTask = null;

            GameRenderer.OnSceneRenderSettingsApplied -= OnSceneEnvironmentSettingsApplied;
            try { _iblHost.Dispose(); }
            catch (Exception ex) { Console.WriteLine($"[GameState] IBL host dispose: {ex.Message}"); }

            GameManager.ClearActiveUI();
            if (ReferenceEquals(GameManager.PlayUI, UI))
                GameManager.PlayUI = null;
            UI.ResetFade();
            GameDisplayText.Clear();
            SceneHudRuntime.Stop(ref _activeHud);
            GameGlobalRuntime.Stop();
            Vivid3D.Input.GameInput.MouseMode = Vivid3D.Input.MouseMode.GUI;
            Vivid3D.Input.GameInput.SyncHostCursor(Window);
            long dsT0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                SceneGraph.Stop();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameState] SceneGraph.Stop failed: {ex.Message}");
            }
            Console.WriteLine($"[LoadTiming] DestroyState: SceneGraph.Stop {System.Diagnostics.Stopwatch.GetElapsedTime(dsT0).TotalMilliseconds:F0} ms");
            long dsBase = System.Diagnostics.Stopwatch.GetTimestamp();
            base.DestroyState();
            Console.WriteLine($"[LoadTiming] DestroyState: base {System.Diagnostics.Stopwatch.GetElapsedTime(dsBase).TotalMilliseconds:F0} ms");
            long dsIdle = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                if (!IsDx12)
                    Vivid3D.Vulkan.VulkanEngine.Context?.SafeDeviceWaitIdle();
                else
                    Vivid3D.Graphics.Graphics.API.WaitIdle();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameState] GPU wait before dispose failed: {ex.Message}");
            }
            Console.WriteLine($"[LoadTiming] DestroyState: GPU idle {System.Diagnostics.Stopwatch.GetElapsedTime(dsIdle).TotalMilliseconds:F0} ms");
            long dsDispose = System.Diagnostics.Stopwatch.GetTimestamp();
            Renderer?.Dispose();
            RTManager?.Dispose();
            DxRenderContext = null;
            UIRenderer?.Dispose();
            Console.WriteLine($"[LoadTiming] DestroyState: renderer dispose {System.Diagnostics.Stopwatch.GetElapsedTime(dsDispose).TotalMilliseconds:F0} ms (total {System.Diagnostics.Stopwatch.GetElapsedTime(dsT0).TotalMilliseconds:F0} ms)");
        }

        /// <summary>
        /// Camera used for rendering / prompts. Matches SceneView: while a cinematic plays,
        /// prefer <see cref="CurrentScene.ActiveCamera"/> (cinematic override) over the play FPS camera.
        /// Also prefer a live <see cref="CurrentScene.ActiveCamera"/> after mid-play save load.
        /// </summary>
        protected CameraComponent? GetViewCamera()
        {
            if (CurrentScene.PreviewCamera != null)
                return CurrentScene.PreviewCamera;
            if (GameCine.IsAnyPlaying && CurrentScene.ActiveCamera != null)
                return CurrentScene.ActiveCamera;
            var sceneCam = CurrentScene.ActiveCamera;
            if (sceneCam?.Owner?.Graph != null)
                return sceneCam;
            return ActiveCamera;
        }

        /// <summary>
        /// Point play rendering at <paramref name="cam"/> (e.g. after <c>GameSaveSystem.TryLoad</c>).
        /// </summary>
        public void AdoptPlayCamera(CameraComponent? cam)
        {
            ActiveCamera = cam;
            if (cam != null)
            {
                CurrentScene.SetActiveCamera(cam);
                if (Window != null && Window.FramebufferSize.X > 0 && Window.FramebufferSize.Y > 0)
                    cam.AspectRatio = (float)Window.FramebufferSize.X / Window.FramebufferSize.Y;
            }
        }

        private CameraComponent? FindCameraByName(GameGraph graph, string name)
        {
            foreach (var root in graph.Roots)
            {
                var cam = FindCameraInNodeByName(root, name);
                if (cam != null) return cam;
            }
            return null;
        }

        private CameraComponent? FindCameraInNodeByName(GraphNode node, string name)
        {
            if (node.Name == name)
            {
                var cam = node.GetComponent<CameraComponent>();
                if (cam != null) return cam;
            }
            foreach (var child in node.GraphChildren)
            {
                var cam = FindCameraInNodeByName(child, name);
                if (cam != null) return cam;
            }
            return null;
        }

        private CameraComponent? FindFirstCamera(GameGraph graph)
        {
            foreach (var root in graph.Roots)
            {
                var cam = FindFirstCameraInNode(root);
                if (cam != null) return cam;
            }
            return null;
        }

        private CameraComponent? FindFirstCameraInNode(GraphNode node)
        {
            var cam = node.GetComponent<CameraComponent>();
            if (cam != null) return cam;
            foreach (var child in node.GraphChildren)
            {
                var childCam = FindFirstCameraInNode(child);
                if (childCam != null) return childCam;
            }
            return null;
        }
    }
}
