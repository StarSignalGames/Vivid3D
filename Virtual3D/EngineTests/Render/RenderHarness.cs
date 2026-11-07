using Silk.NET.Vulkan;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Vulkan;
using Virtual3D.World;

namespace EngineTests.Render;

/// <summary>
/// Renders a scene through the engine's real 3D path, the same way SceneView does, and reads the editor's SDR frame
/// back. Needs a running engine: one hidden window shared by the whole run (see <see cref="SharedHost"/>).
/// </summary>
public static class RenderHarness
{
    private static HiddenWindowHost? _host;

    /// <summary>
    /// The engine device for every render test and benchmark in the run. The engine caches GPU objects per device, so
    /// one device serves the whole run. It is created on first use and lives until the process exits.
    /// </summary>
    public static HiddenWindowHost SharedHost(int width, int height) => _host ??= new HiddenWindowHost(width, height);

    public sealed class Result
    {
        /// <summary>The editor's SDR frame, RGBA, row-major, top row first, as floats in [0, 1].</summary>
        public required float[] Rgba { get; init; }
        public required int Width { get; init; }
        public required int Height { get; init; }
    }

    /// <summary>
    /// One rendering session: a viewport target, a renderer and a scene, kept alive across frames the way an editor
    /// view keeps its renderer. Create, update, bake, render frames, read them back, then dispose.
    /// </summary>
    public sealed class RenderSession : IDisposable
    {
        public int Width { get; }
        public int Height { get; }
        public GameGraph Graph { get; }
        public CameraComponent Camera { get; }
        public VulkanRTManager Rt { get; }
        public GameRenderer Renderer { get; }

        private readonly VulkanRTManager? _previousRt;
        private readonly GameRenderer? _previousRenderer;
        private bool _disposed;

        /// <param name="configure">Enables or changes effects after the standard list is installed.</param>
        public RenderSession(int width, int height, GameGraph graph, CameraComponent camera,
            Action<List<PostProcess>>? configure = null)
        {
            var ctx = VulkanEngine.Context ?? throw new TestSkippedException("no engine device");
            Width = width;
            Height = height;
            Graph = graph;
            Camera = camera;
            camera.AspectRatio = (float)width / height;

            Rt = new VulkanRTManager(ctx, width, height);
            _previousRt = VulkanRTManager.Current;
            VulkanRTManager.Current = Rt;
            Renderer = new GameRenderer();
            _previousRenderer = GameRenderer.Current;
            GameRenderer.Current = Renderer;

            // The same post-process list SceneView installs (Vulkan branch). Every effect is present and disabled.
            var list = Renderer.InstancePostProcesses;
            list.Add(new CinematicSSR { Enabled = false, DebugMode = 0 });
            list.Add(new RainPuddlePostProcess { Enabled = false });
            list.Add(new RainVolumePostProcess { Enabled = false });
            list.Add(new RainLensPostProcess { Enabled = false });
            list.Add(new CinematicMotionBlur
            {
                Enabled = false,
                ShutterAngle = 0.5f,
                SampleCount = 64,
                Strength = 1.0f,
                DebugMode = CinematicMotionBlur.CMBlurDebugMode.Off,
            });
            list.Add(new BloomPostProcess { Enabled = false });
            list.Add(new LensFlarePostProcess { Enabled = false });
            list.Add(new AcesTonemapPostProcess { Enabled = false });
            SceneSerializer.EnsureStandardPostProcesses(list);
            SceneSerializer.ApplyPendingPostProcesses(list);
            configure?.Invoke(list);

            // Editor environment defaults, as SceneView sets them on first use.
            GameRenderer.AmbientColor = new Vector3(0.12f, 0.13f, 0.16f);
            GameRenderer.EnvironmentIntensity = 0.35f;
        }

        /// <summary>Updates the graph once, the way the game loop does before rendering (CPU only).</summary>
        public void UpdateGraph(float dt = 1f / 60f)
        {
            Graph.BeginSimulationFrame();
            Graph.Update(dt);
            Graph.UpdateAnimationMatrices();
            Renderer.Update(dt);
        }

        /// <summary>Bakes the graph and waits for background texture loads, as SceneView does.</summary>
        public void Bake()
        {
            Renderer.Bake(Graph, Rt);
            VulkanRTManager.Current?.WaitForTexturesECS(Renderer.World);
        }

        /// <summary>
        /// Renders one frame and waits for it. The UI-stable SDR copy is then published, as GameState.WaitForRender
        /// does. Returns true once that copy is available for reading.
        /// </summary>
        public bool RenderFrame()
        {
            Renderer.Render(Rt, Camera, Graph);
            Renderer.Wait(TimeSpan.FromSeconds(60));
            Renderer.WithRenderContext(Rt, () =>
            {
                Renderer.WaitForPresentationComplete();
                Rt.CopySdrToUiStable();
            });
            return Rt.UiStableSdrTex != null;
        }

        /// <summary>Reads the UI-stable SDR frame as floats in [0, 1].</summary>
        public float[] ReadFrame()
        {
            var ctx = VulkanEngine.Context ?? throw new TestSkippedException("no engine device");
            var transfer = VulkanEngine.Transfer ?? throw new TestSkippedException("no engine transfer");
            var stable = Rt.UiStableSdrTex?.VulkanTexture
                ?? throw new InvalidOperationException("no UI-stable SDR frame");
            byte[] bytes = VulkanReadback.ReadTexels(ctx, transfer, stable);
            var raw = new float[bytes.Length];
            for (int i = 0; i < bytes.Length; i++)
                raw[i] = bytes[i] / 255f;
            return raw;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            Renderer.Wait();
            VulkanRTManager.Current = _previousRt;
            GameRenderer.Current = _previousRenderer;
            Rt.Dispose();
        }
    }

    /// <summary>Renders the scene once from its camera and returns the frame. Used by the invariant tests.</summary>
    public static Result Render(int width, int height, GameGraph graph, CameraComponent camera,
        Action<List<PostProcess>>? configure = null)
    {
        using var session = new RenderSession(width, height, graph, camera, configure);
        session.UpdateGraph();
        session.Bake();
        // SceneView renders every frame. The UI-stable copy is published one or two frames after the first render.
        bool ready = false;
        for (int frame = 0; frame < 8 && !ready; frame++)
            ready = session.RenderFrame();
        if (!ready)
            throw new InvalidOperationException("no UI-stable SDR frame after 8 renders");
        return new Result { Rgba = session.ReadFrame(), Width = width, Height = height };
    }

    /// <summary>
    /// Loads the generated test scene (Assets/scenes/render_test.scene) with the engine's own loader and returns the
    /// graph with its active camera. Mesh paths in the scene resolve against the Assets folder beside the executable.
    /// </summary>
    public static (GameGraph graph, CameraComponent camera) LoadTestScene()
    {
        string assets = Path.Combine(AppContext.BaseDirectory, "Assets");
        ProjectInfo.CurrentProjectPath = assets;
        string scene = Path.Combine(assets, SceneAssets.SceneFile.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(scene))
            throw new TestSkippedException($"test scene missing: {scene} (run EngineTests --generate-scene)");

        var graph = new GameGraph();
        var loaded = SceneSerializer.LoadScene(graph, scene)
            ?? throw new InvalidOperationException("SceneSerializer.LoadScene returned no result.");

        CameraComponent? camera = null;
        foreach (var root in graph.Roots)
        {
            if (root.Name == loaded.ActiveGameCameraNodeName)
                camera = root.GetComponent<CameraComponent>();
        }
        camera ??= graph.Roots.Select(r => r.GetComponent<CameraComponent>()).FirstOrDefault(c => c != null);
        if (camera == null)
            throw new InvalidOperationException("the test scene has no camera");
        return (graph, camera);
    }
}
