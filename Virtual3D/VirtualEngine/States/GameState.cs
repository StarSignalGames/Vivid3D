using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.World;
using Virtual3D.Graphics;
using Virtual3D.Graphics.DX12;
using Virtual3D.UI;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;
using System;
using OpenTK.Graphics.OpenGL4;
using System.Linq;
using Draw2D = Virtual3D.Draw.Draw2D;

namespace Virtual3D.States
{
    public abstract class GameState : State
    {
        protected Draw2D? UIRenderer;
        protected GameRenderer? Renderer;
        public VulkanRTManager? RTManager;
        public RenderContextDX12? DxRenderContext;
        protected GameGraph SceneGraph;
        protected CameraComponent? ActiveCamera;
        private HudBase? _activeHud;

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
        private int _physicsWarmupFrames;
        private bool IsDx12 => Virtual3D.Graphics.Graphics.IsInitialized
            && Virtual3D.Graphics.Graphics.Backend == GraphicsBackend.DX12;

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
                    RTManager = new VulkanRTManager(Virtual3D.Vulkan.VulkanEngine.Context, fbW, fbH);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[GameState] Failed to initialize Vulkan RT: {ex.Message}");
                }
            }

            UIRenderer = new Draw2D(fbW, fbH);
            Renderer = new GameRenderer();
            if (IsDx12)
            {
                GameRenderer.EnableGtao = true;
                GameRenderer.EnableCinematicSSR = true;
                Renderer.InstancePostProcesses.Add(new CinematicSSR { Enabled = true });
                DxRenderContext = Renderer.EnsureDx12Context((uint)fbW, (uint)fbH);
            }
        }

        public void SetScene(string path)
        {
            if (SceneGraph == null) SceneGraph = new GameGraph();

            MemDiag.Checkpoint($"GameState.SetScene BEGIN path={path}");

            // OpenScene often runs while already Playing (e.g. intro → mission).
            // Play() no-ops when State == Playing, which skipped StartEvent (FadeIn)
            // and never called OnInit on the new roots (player mesh, etc.).
            // Tear down the old play session first; keep the fade overlay so
            // FadeOut → load → StartEvent FadeIn stays continuous.
            if (SceneGraph.State != GraphState.Stopped)
                SceneGraph.StopForSceneChange();

            var result = ResourceManager.LoadScene(SceneGraph, path, Renderer);
            MemDiag.Checkpoint($"GameState.SetScene after LoadScene path={path}");
            if (result != null)
            {
                ActiveCamera = null;
                if (!string.IsNullOrEmpty(result.ActiveGameCameraNodeName))
                    ActiveCamera = FindCameraByName(SceneGraph, result.ActiveGameCameraNodeName);
            }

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
            CurrentScene.SetParticleSystem(Renderer?.RasterManager?.ParticleSystem);
            // Keep host play-camera hooks in sync after mid-play OpenScene / SetScene
            // (same issue as editor: cine restore can leave a previous-scene camera selected).
            if (ActiveCamera != null && CinePlaybackContext.HostSetActiveCamera3D != null)
                CinePlaybackContext.HostSetActiveCamera3D(ActiveCamera);
            CurrentScene.ViewportSize = new OpenTK.Mathematics.Vector2(
                Window.FramebufferSize.X, Window.FramebufferSize.Y);

            // GameState.SetScene always means "play this scene". Do not gate on CurrentRunMode:
            // PopState of the previous menu calls State.DestroyState which sets RunMode.Stopped,
            // which previously skipped HUD and broke StartConversation / crosshair.
            ProjectInfo.CurrentRunMode = RunMode.Playing;
            Virtual3D.Input.GameInput.SetMouseMode(Virtual3D.Input.MouseMode.Game, Window);

            var viewport = new OpenTK.Mathematics.Vector2(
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
            // HUD before Play so StartEvent → StartConversation can mount ConversationUI.
            _activeHud = SceneHudRuntime.TryStart(SceneGraph, UI, viewport);

            SceneGraph.Play();
            // Skip/stabilize physics for a couple frames after a heavy SetScene hitch.
            _physicsWarmupFrames = 2;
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
                        RTManager = new VulkanRTManager(Virtual3D.Vulkan.VulkanEngine.Context, fbW, fbH);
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

            if (viewCam != null && Renderer != null)
            {
                if (IsDx12 && DxRenderContext != null)
                    Renderer.Render(DxRenderContext, viewCam, SceneGraph);
                else if (RTManager != null)
                {
                    // Preview must not permanently steal GameRenderer.Current / VulkanRTManager.Current
                    // from the editor SceneView (that broke editor lighting after Test Project).
                    bool previewHost = Window != null && Window.GetType().Name == "GameRunner";
                    if (previewHost)
                        Renderer.RenderIsolated(RTManager, viewCam, SceneGraph);
                    else
                        Renderer.Render(RTManager, viewCam, SceneGraph);
                }
            }

            _sceneRenderPrepared = true;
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

            Tex2D? sceneTex = IsDx12
                ? DxRenderContext?.SdrOutputTex
                : RTManager?.SdrOutputTex;

            var viewCam = GetViewCamera();

            if (IsDx12)
            {
                UIRenderer.Begin(BlendMode.Solid);
                if (sceneTex != null)
                    UIRenderer.DrawRect(Vector2.Zero, new Vector2(Window.FramebufferSize.X, Window.FramebufferSize.Y), Vector4.One, sceneTex, new Vector2(0, 0), new Vector2(1, 1));
                if (viewCam != null)
                {
                    NodeInteractionSystem.DrawPrompt(
                        UIRenderer,
                        GameUI.CurrentFont,
                        viewCam,
                        new Vector2(Window.FramebufferSize.X, Window.FramebufferSize.Y));
                }
                UI.Render(UIRenderer, includePlayOverlays: false);
                _activeHud?.DrawFrame(UIRenderer);
                UI.RenderPlayOverlays(UIRenderer);
                CineVideoTrack.RenderActiveOverlay(
                    UIRenderer,
                    Vector2.Zero,
                    new Vector2(Window.FramebufferSize.X, Window.FramebufferSize.Y));
                CineTextTrack.RenderActiveOverlay(
                    UIRenderer,
                    new Vector2(Window.FramebufferSize.X, Window.FramebufferSize.Y));
                GameMap.RenderNarration(
                    UIRenderer,
                    new Vector2(Window.FramebufferSize.X, Window.FramebufferSize.Y));
                UIRenderer.End();
                return;
            }

            var swapchain = Virtual3D.Vulkan.VulkanEngine.Swapchain;
            var renderDoneHal = Renderer?.GetRenderFinishedSemaphore();
            var renderDoneSem = renderDoneHal != null
                ? new Silk.NET.Vulkan.Semaphore((ulong)(long)renderDoneHal.NativeHandle)
                : default;
            var renderDoneValue = Renderer?.GetRenderFinishedTimelineValue() ?? 0;
            var uiDoneSem = swapchain?.UiDrawFinishedSemaphore ?? default;

            UIRenderer.Begin(BlendMode.Solid);
            if (sceneTex != null)
                UIRenderer.DrawRect(Vector2.Zero, new Vector2(Window.FramebufferSize.X, Window.FramebufferSize.Y), Vector4.One, sceneTex, new Vector2(0, 0), new Vector2(1, 1));
            if (viewCam != null)
            {
                NodeInteractionSystem.DrawPrompt(
                    UIRenderer,
                    GameUI.CurrentFont,
                    viewCam,
                    new Vector2(Window.FramebufferSize.X, Window.FramebufferSize.Y));
            }
            UI.Render(UIRenderer, includePlayOverlays: false);
            _activeHud?.DrawFrame(UIRenderer);
            UI.RenderPlayOverlays(UIRenderer);
            CineVideoTrack.RenderActiveOverlay(
                UIRenderer,
                Vector2.Zero,
                new Vector2(Window.FramebufferSize.X, Window.FramebufferSize.Y));
            CineTextTrack.RenderActiveOverlay(
                UIRenderer,
                new Vector2(Window.FramebufferSize.X, Window.FramebufferSize.Y));
            GameMap.RenderNarration(
                UIRenderer,
                new Vector2(Window.FramebufferSize.X, Window.FramebufferSize.Y));
            UIRenderer.End(waitSemaphore: renderDoneSem, waitTimelineValue: renderDoneValue, signalSemaphore: uiDoneSem);
            SubmittedSwapchainUi = uiDoneSem.Handle != 0;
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

            if ((ProjectInfo.Mode == EngineMode.Game || ProjectInfo.CurrentRunMode == RunMode.Playing)
                && Window != null)
            {
                Virtual3D.Input.GameInput.PlayViewportSize = new OpenTK.Mathematics.Vector2(
                    Window.ClientSize.X, Window.ClientSize.Y);
                UI.FadeOverlaySize = Virtual3D.Input.GameInput.PlayViewportSize;
                GameManager.PlayUI = UI;
                if (_activeHud != null)
                    _activeHud.TargetResolution = Virtual3D.Input.GameInput.PlayViewportSize;
                if (Virtual3D.Input.GameInput.MouseMode == Virtual3D.Input.MouseMode.Game)
                {
                    Virtual3D.Input.GameInput.PlayMousePosition = Virtual3D.Input.GameInput.PlayViewportSize * 0.5f;
                }
                else
                {
                    Virtual3D.Input.GameInput.PlayMousePosition = new OpenTK.Mathematics.Vector2(
                        Virtual3D.Input.GameInput.MouseX, Virtual3D.Input.GameInput.MouseY);
                }
                Virtual3D.Input.GameInput.SyncHostCursor(Window);
            }

            _activeHud?.UpdateFrame(dt);
            ConversationRuntime.Update(dt);

            // Keep CurrentScene on the play camera except while a cinematic owns the view
            // (ApplyCinematicCameraOverride writes CurrentScene.ActiveCamera).
            if (ActiveCamera != null && !GameCine.IsAnyPlaying)
                CurrentScene.SetActiveCamera(ActiveCamera);
            NodeInteractionSystem.UpdateCenterPick();

            float simDt = dt;
            if (_physicsWarmupFrames > 0)
            {
                simDt = 1f / 60f;
                _physicsWarmupFrames--;
            }

            SceneGraph.BeginSimulationFrame();
            SceneGraph.Update(GameManager.ScaledDeltaTime(simDt));
            SceneGraph.UpdateAnimationMatrices();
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

        public override void DestroyState()
        {
            if (ReferenceEquals(GameManager.PlayUI, UI))
                GameManager.PlayUI = null;
            UI.ResetFade();
            GameDisplayText.Clear();
            SceneHudRuntime.Stop(ref _activeHud);
            Virtual3D.Input.GameInput.MouseMode = Virtual3D.Input.MouseMode.GUI;
            Virtual3D.Input.GameInput.SyncHostCursor(Window);
            try
            {
                SceneGraph.Stop();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameState] SceneGraph.Stop failed: {ex.Message}");
            }
            base.DestroyState();
            try
            {
                if (!IsDx12)
                    Virtual3D.Vulkan.VulkanEngine.Context?.SafeDeviceWaitIdle();
                else
                    Virtual3D.Graphics.Graphics.API.WaitIdle();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameState] GPU wait before dispose failed: {ex.Message}");
            }
            Renderer?.Dispose();
            RTManager?.Dispose();
            DxRenderContext = null;
            UIRenderer?.Dispose();
        }

        /// <summary>
        /// Camera used for rendering / prompts. Matches SceneView: while a cinematic plays,
        /// prefer <see cref="CurrentScene.ActiveCamera"/> (cinematic override) over the play FPS camera.
        /// </summary>
        protected CameraComponent? GetViewCamera()
        {
            if (GameCine.IsAnyPlaying && CurrentScene.ActiveCamera != null)
                return CurrentScene.ActiveCamera;
            return ActiveCamera;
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
            foreach (var child in node.Children.OfType<GraphNode>())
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
            foreach (var child in node.Children.OfType<GraphNode>())
            {
                var childCam = FindFirstCameraInNode(child);
                if (childCam != null) return childCam;
            }
            return null;
        }
    }
}
