using EngineTests.Render;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.World;

namespace EngineTests.Facets;

/// <summary>
/// Rendering benchmarks on the generated test scene, through the same render path SceneView uses. These need the
/// engine device. Each section is timed on its own, so the costs can be read per stage.
/// </summary>
public static class RenderBenchmarks
{
    private const string Area = "Bench.Render";

    private static void Frame(string name, int size, Action<List<PostProcess>>? configure, int ops = 5)
    {
        RenderHarness.SharedHost(size, size);
        var (graph, camera) = RenderHarness.LoadTestScene();
        using var session = new RenderHarness.RenderSession(size, size, graph, camera, configure);
        session.UpdateGraph();
        session.Bake();
        for (int i = 0; i < 4; i++)
            session.RenderFrame(); // warm up: the UI-stable copy appears after the first frames
        Bench.Measure(name, ops, () => session.RenderFrame(), batches: 7);
    }

    /// <summary>
    /// Heavy scene built in code: <paramref name="meshCount"/> high-poly spheres (sharing one mesh) in a grid, 64 point
    /// lights over them, and a camera above the grid.
    /// </summary>
    private static (GameGraph graph, CameraComponent camera) StressScene(int meshCount = 400, int sphereSegments = 16, int sphereRings = 8, bool withLod = false)
    {
        var graph = new GameGraph();
        var rng = new Random(9);
        var sphere = Mesh.CreateUvSphere(0.4f, sphereSegments, sphereRings);
        if (withLod)
        {
            // Hand-built LOD chain (the engine's generator needs the native mesh optimiser, which is not installed here).
            var levels = new[] { sphere, Mesh.CreateUvSphere(0.4f, 32, 16), Mesh.CreateUvSphere(0.4f, 16, 8), Mesh.CreateUvSphere(0.4f, 8, 4) };
            sphere.LodGroup = new Virtual3D.Draw.MeshLodGroup
            {
                Levels = levels,
                DistanceThresholds = Virtual3D.Draw.MeshLodGenerator.DefaultDistanceThresholds,
                LocalCenter = Vector3.Zero,
                BoundingRadius = 0.4f,
            };
        }
        int side = (int)MathF.Ceiling(MathF.Sqrt(meshCount));
        float spacing = 1.2f;
        for (int i = 0; i < meshCount; i++)
        {
            int x = i % side, z = i / side;
            var node = new GameNode { Name = $"M{i}", Position = new Vector3((x - side / 2f) * spacing, 0.4f, (z - side / 2f) * spacing) };
            node.AddComponent(new StaticMeshComponent { Mesh = sphere });
            graph.AddRoot(node);
        }
        float extent = side * spacing * 0.5f;
        for (int i = 0; i < 64; i++)
        {
            var light = new GameNode { Name = $"L{i}", Position = new Vector3((float)rng.NextDouble() * 2 * extent - extent, 1.5f, (float)rng.NextDouble() * 2 * extent - extent) };
            light.AddComponent(new GameLight3D { Type = Light3DType.Point, Intensity = 2f, Range = 4f, Color = new Vector3(1f, 0.8f, 0.6f) });
            graph.AddRoot(light);
        }
        var camNode = new GameNode { Name = "Cam", Position = new Vector3(0f, extent * 1.2f, extent * 1.5f) };
        var camera = camNode.AddComponent<CameraComponent>();
        graph.AddRoot(camNode);
        return (graph, camera);
    }

    private static VulkanRasterManager? session_raster(RenderHarness.RenderSession session) =>
        session.Renderer.RasterManager as VulkanRasterManager;

    /// <summary>Samples the four GPU stage timestamps over 30 frames and prints their medians.</summary>
    private static void Frame4Stages(RenderHarness.RenderSession session, string label)
    {
        var samples = new List<(double csm, double deferred, double vis, double resolve)>();
        for (int i = 0; i < 30; i++)
        {
            session.RenderFrame();
            if (session.Renderer.RasterManager is VulkanRasterManager raster)
                samples.Add((raster.LastGpuCsmMs, raster.LastGpuDeferredMs, raster.LastGpuVisMs, raster.LastGpuResolveMs));
        }
        if (samples.Count == 0)
        {
            Console.WriteLine($"GPUSTAGE {label} no timestamps available");
            return;
        }
        double Median(IEnumerable<double> v) { var a = v.OrderBy(x => x).ToArray(); return a[a.Length / 2]; }
        Console.WriteLine($"GPUSTAGE {label} csm {Median(samples.Select(s => s.csm)):F4} ms");
        Console.WriteLine($"GPUSTAGE {label} deferred {Median(samples.Select(s => s.deferred)):F4} ms");
        Console.WriteLine($"GPUSTAGE {label} vis {Median(samples.Select(s => s.vis)):F4} ms");
        Console.WriteLine($"GPUSTAGE {label} resolve {Median(samples.Select(s => s.resolve)):F4} ms");
        if (GameRenderer.TryGetFluxTriStats(out int originalTris, out int afterTris))
            Console.WriteLine($"GPUSTAGE {label} flux triangles: original {originalTris}, after flux {afterTris}");
        else
            Console.WriteLine($"GPUSTAGE {label} flux triangle stats unavailable");
        Console.WriteLine($"GPUSTAGE {label} meshlets enabled {GameRenderer.MeshletsEnabled}, flux {GameRenderer.MeshletFlux}, threshold {GameRenderer.MeshletTriangleThreshold}");
        if (session_raster(session) is VulkanRasterManager rm)
        {
            var f = typeof(VulkanRasterManager).GetField("_clusterLodReady", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Console.WriteLine($"GPUSTAGE {label} cluster LOD pipelines ready: {f?.GetValue(rm)}");
        }
        else
            Console.WriteLine($"GPUSTAGE {label} no raster manager");
    }

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        string scenePath = System.IO.Path.Combine(AppContext.BaseDirectory,
            "Assets", SceneAssets.SceneFile.Replace('/', System.IO.Path.DirectorySeparatorChar));

        Catalog.Add(benchmarks, Area, "Scene load from .scene file, full (as the game loads it)", () =>
        {
            RenderHarness.SharedHost(128, 128);
            Bench.Measure("Render.SceneSerializer.LoadScene.full", 3, () =>
            {
                var graph = new Virtual3D.World.GameGraph();
                Virtual3D.Core.SceneSerializer.LoadScene(graph, scenePath);
            }, batches: 5);
        });

        Catalog.Add(benchmarks, Area, "Scene load from .scene file, graph only (no GPU release, no GC)", () =>
        {
            RenderHarness.SharedHost(128, 128);
            Bench.Measure("Render.SceneSerializer.LoadScene.graphOnly", 3, () =>
            {
                var graph = new Virtual3D.World.GameGraph();
                Virtual3D.Core.SceneSerializer.LoadScene(graph, scenePath, null,
                    new Virtual3D.Core.SceneSerializer.SceneLoadOptions { GraphOnly = true });
            }, batches: 5);
        });

        Catalog.Add(benchmarks, Area, "Scene load phases from loader progress", () =>
        {
            RenderHarness.SharedHost(128, 128);
            // Each progress message marks the start of a phase; the time to the next message is that phase's cost.
            for (int run = 0; run < 3; run++)
            {
                var graph = new Virtual3D.World.GameGraph();
                var marks = new List<(double ms, string what)>();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var options = new Virtual3D.Core.SceneSerializer.SceneLoadOptions
                {
                    GraphOnly = true,
                    OnProgress = (_, what) => marks.Add((clock.Elapsed.TotalMilliseconds, what)),
                };
                Virtual3D.Core.SceneSerializer.LoadScene(graph, scenePath, null, options);
                double end = clock.Elapsed.TotalMilliseconds;
                if (run == 2)
                {
                    for (int i = 0; i < marks.Count; i++)
                    {
                        double until = i + 1 < marks.Count ? marks[i + 1].ms : end;
                        Console.WriteLine($"PHASE {until - marks[i].ms,8:F2} ms  {marks[i].what}");
                    }
                    Console.WriteLine($"PHASE total {end:F2} ms");
                }
            }
        });

        Catalog.Add(benchmarks, Area, "Forced collection at scene transition", () =>
        {
            Bench.Measure("Render.RuntimeGc.CollectAtTransition", 3, () => Virtual3D.Core.RuntimeGc.CollectAtTransition(), batches: 5);
        });

        Catalog.Add(benchmarks, Area, "Graph update and bake on the test scene", () =>
        {
            RenderHarness.SharedHost(128, 128);
            var (graph, camera) = RenderHarness.LoadTestScene();
            using var session = new RenderHarness.RenderSession(128, 128, graph, camera);
            Bench.Measure("Render.UpdateGraph.scene", 50, () => session.UpdateGraph(), batches: 7);
            Bench.Measure("Render.Bake.scene", 3, () => session.Bake(), batches: 5);
        });

        Catalog.Add(benchmarks, Area, "Steady-state frame, 128 x 128", () =>
        {
            Frame("Render.Frame.128", 128, null);
        });

        Catalog.Add(benchmarks, Area, "Steady-state frame, 512 x 512", () =>
        {
            Frame("Render.Frame.512", 512, null, ops: 3);
        });

        Catalog.Add(benchmarks, Area, "Frame breakdown from profiler samples, 128 x 128", () =>
        {
            RenderHarness.SharedHost(128, 128);
            var (graph, camera) = RenderHarness.LoadTestScene();
            using var session = new RenderHarness.RenderSession(128, 128, graph, camera);
            session.UpdateGraph();
            session.Bake();
            for (int i = 0; i < 4; i++)
                session.RenderFrame();

            // The engine's profiler records named CPU and GPU sections while capture is on.
            Profiler.ResetSamples();
            Profiler.CaptureActive = true;
            try
            {
                const int frames = 50;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < frames; i++)
                {
                    var frame = System.Diagnostics.Stopwatch.StartNew();
                    session.UpdateGraph();
                    session.RenderFrame();
                    // The report is built from frame times, as the game loop supplies them.
                    Profiler.AddCustomSample("Frame Time", frame.Elapsed.TotalMilliseconds);
                }
                double totalMs = clock.Elapsed.TotalMilliseconds / frames;
                Console.WriteLine($"BREAKDOWN frame (update + render + wait), mean {totalMs:F3} ms over {frames} frames");
                foreach (string line in Profiler.BuildCaptureReport().Split('\n'))
                    if (line.Trim().Length > 0)
                        Console.WriteLine("BREAKDOWN " + line.TrimEnd());
            }
            finally
            {
                Profiler.CaptureActive = false;
            }
        });

        Catalog.Add(benchmarks, Area, "Heavy scene: 50k high-poly spheres, 64 lights, 1920 x 1080", () =>
        {
            RenderHarness.SharedHost(1920, 1080);
            var (graph, camera) = StressScene(50_000, 64, 32);
            using var session = new RenderHarness.RenderSession(1920, 1080, graph, camera);
            session.UpdateGraph();
            session.Bake();
            for (int i = 0; i < 4; i++)
                session.RenderFrame();
            Frame4Stages(session, "heavy");
            // Whole-frame GPU time: the time the CPU spends waiting for the frame's GPU work to finish after submit.
            var waits = new List<double>();
            var frames = new List<double>();
            for (int i = 0; i < 12; i++)
            {
                var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                session.Renderer.Render(session.Rt, session.Camera, session.Graph);
                var t1 = System.Diagnostics.Stopwatch.GetTimestamp();
                session.Renderer.Wait(TimeSpan.FromSeconds(120));
                session.Renderer.WaitForPresentationComplete();
                var t2 = System.Diagnostics.Stopwatch.GetTimestamp();
                frames.Add((t2 - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
                waits.Add((t2 - t1) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            }
            frames.Sort(); waits.Sort();
            Console.WriteLine($"HEAVYFRAME submit+wait median {frames[frames.Count / 2]:F2} ms; GPU wait after submit median {waits[waits.Count / 2]:F2} ms");
        });

        Catalog.Add(benchmarks, Area, "Heavy scene with mesh LOD, 1920 x 1080", () =>
        {
            bool savedLod = GameRenderer.MeshLodEnabled;
            try
            {
                GameRenderer.MeshLodEnabled = true;
                RenderHarness.SharedHost(1920, 1080);
                var (graph, camera) = StressScene(50_000, 64, 32, withLod: true);
                using var session = new RenderHarness.RenderSession(1920, 1080, graph, camera);
                session.UpdateGraph();
                session.Bake();
                for (int i = 0; i < 4; i++)
                    session.RenderFrame();
                Frame4Stages(session, "heavylod");
            }
            finally
            {
                GameRenderer.MeshLodEnabled = savedLod;
            }
        });

        Catalog.Add(benchmarks, Area, "Heavy scene breakdown from profiler samples, 1920 x 1080", () =>
        {
            // HEAVY_MT=1 runs the same breakdown with the multi-threaded graph setting on, to compare.
            bool mt = Environment.GetEnvironmentVariable("HEAVY_MT") == "1";
            bool savedMt = EngineSettings.Current.MultiThreadedGraphUpdate;
            EngineSettings.Current.MultiThreadedGraphUpdate = mt;
            Console.WriteLine($"HBREAK MultiThreadedGraphUpdate = {mt}");
            RenderHarness.SharedHost(1920, 1080);
            var (graph, camera) = StressScene(50_000, 64, 32);
            using var session = new RenderHarness.RenderSession(1920, 1080, graph, camera);
            session.UpdateGraph();
            session.Bake();
            for (int i = 0; i < 4; i++)
                session.RenderFrame();
            Profiler.ResetSamples();
            Profiler.CaptureActive = true;
            try
            {
                const int frames = 10;
                for (int i = 0; i < frames; i++)
                {
                    var frame = System.Diagnostics.Stopwatch.StartNew();
                    session.UpdateGraph();
                    session.RenderFrame();
                    Profiler.AddCustomSample("Frame Time", frame.Elapsed.TotalMilliseconds);
                }
                foreach (string line in Profiler.BuildCaptureReport().Split('\n'))
                    if (line.Trim().Length > 0)
                        Console.WriteLine("HBREAK " + line.TrimEnd());
            }
            finally
            {
                Profiler.CaptureActive = false;
                EngineSettings.Current.MultiThreadedGraphUpdate = savedMt;
            }
        });

        Catalog.Add(benchmarks, Area, "Heavy scene, meshlets with flux LOD on, 1920 x 1080", () =>
        {
            bool savedMeshlets = GameRenderer.MeshletsEnabled, savedFlux = GameRenderer.MeshletFlux;
            try
            {
                GameRenderer.MeshletsEnabled = true;
                GameRenderer.MeshletFlux = true;
                RenderHarness.SharedHost(1920, 1080);
                var (graph, camera) = StressScene(50_000, 64, 32);
                using var session = new RenderHarness.RenderSession(1920, 1080, graph, camera);
                session.UpdateGraph();
                session.Bake();
                // In the editor, cluster LOD (flux) is cooked in the background and installed when ready.
                // Render until its statistics appear, so the measurement covers the flux path.
                var deadline = DateTime.UtcNow.AddSeconds(60);
                int frames = 0;
                while (DateTime.UtcNow < deadline && !GameRenderer.TryGetFluxTriStats(out _, out _))
                {
                    session.RenderFrame();
                    frames++;
                    Thread.Sleep(20);
                }
                Console.WriteLine($"GPUSTAGE heavymeshlet waited {frames} frames for flux");
                var meshOpt = typeof(Virtual3D.Draw.VulkanRasterManager).Assembly.GetType("Virtual3D.Draw.MeshOptNative");
                Console.WriteLine($"GPUSTAGE heavymeshlet meshopt available {meshOpt?.GetProperty("IsAvailable")?.GetValue(null)}, error '{meshOpt?.GetProperty("LoadError")?.GetValue(null)}'");
                var mesh = graph.Roots.OfType<GameNode>().Select(n => n.GetComponent<StaticMeshComponent>()).FirstOrDefault(c => c != null)?.Mesh;
                if (mesh != null)
                {
                    object? Read(string name)
                    {
                        var member = (object)mesh;
                        var t = mesh.GetType();
                        var p = t.GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                        if (p != null) return p.GetValue(member);
                        var fld = t.GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                        return fld?.GetValue(member);
                    }
                    Console.WriteLine($"GPUSTAGE heavymeshlet mesh: tris {mesh.TriangleCount}, cookActive {Read("ClusterLodCookActive")}, cookStamp {Read("ClusterLodCookingStamp")}, failed {Read("ClusterLodFailed")}, failReason '{Read("ClusterLodFailReason")}', asset {(Read("ClusterLod") != null ? "yes" : "no")}, meshletStamp {GameRenderer.MeshletCookStamp}");
                }
                Frame4Stages(session, "heavymeshlet");
            }
            finally
            {
                GameRenderer.MeshletsEnabled = savedMeshlets;
                GameRenderer.MeshletFlux = savedFlux;
            }
        });

        Catalog.Add(benchmarks, Area, "Heavy scene, low-poly spheres (quarter triangles), 1920 x 1080", () =>
        {
            RenderHarness.SharedHost(1920, 1080);
            var (graph, camera) = StressScene(50_000, 32, 16);
            using var session = new RenderHarness.RenderSession(1920, 1080, graph, camera);
            session.UpdateGraph();
            session.Bake();
            for (int i = 0; i < 4; i++)
                session.RenderFrame();
            Frame4Stages(session, "heavylow");
        });

        Catalog.Add(benchmarks, Area, "GPU stage times, stress scene (400 meshes, 64 lights), 1280 x 720", () =>
        {
            RenderHarness.SharedHost(1280, 720);
            var (graph, camera) = StressScene();
            using var session = new RenderHarness.RenderSession(1280, 720, graph, camera);
            session.UpdateGraph();
            session.Bake();
            for (int i = 0; i < 8; i++)
                session.RenderFrame();
            Frame4Stages(session, "stress");
            Bench.Measure("Render.Frame.stress.1280x720", 3, () => session.RenderFrame(), batches: 5);
        });

        Catalog.Add(benchmarks, Area, "GPU stage times (timestamps), 512 x 512", () =>
        {
            RenderHarness.SharedHost(512, 512);
            var (graph, camera) = RenderHarness.LoadTestScene();
            using var session = new RenderHarness.RenderSession(512, 512, graph, camera);
            session.UpdateGraph();
            session.Bake();
            for (int i = 0; i < 8; i++)
                session.RenderFrame();
            // The rasteriser reads its timestamp queries back a frame later, so sample after several frames.
            var samples = new List<(double csm, double deferred, double vis, double resolve)>();
            for (int i = 0; i < 30; i++)
            {
                session.RenderFrame();
                if (session.Renderer.RasterManager is VulkanRasterManager raster)
                    samples.Add((raster.LastGpuCsmMs, raster.LastGpuDeferredMs, raster.LastGpuVisMs, raster.LastGpuResolveMs));
            }
            if (samples.Count == 0)
            {
                Console.WriteLine("GPUSTAGE no timestamps available");
                return;
            }
            double Median(IEnumerable<double> v) { var a = v.OrderBy(x => x).ToArray(); return a[a.Length / 2]; }
            Console.WriteLine($"GPUSTAGE csm {Median(samples.Select(s => s.csm)):F4} ms");
            Console.WriteLine($"GPUSTAGE deferred {Median(samples.Select(s => s.deferred)):F4} ms");
            Console.WriteLine($"GPUSTAGE vis {Median(samples.Select(s => s.vis)):F4} ms");
            Console.WriteLine($"GPUSTAGE resolve {Median(samples.Select(s => s.resolve)):F4} ms");
        });

        Catalog.Add(benchmarks, Area, "Frame readback, 128 x 128", () =>
        {
            RenderHarness.SharedHost(128, 128);
            var (graph, camera) = RenderHarness.LoadTestScene();
            using var session = new RenderHarness.RenderSession(128, 128, graph, camera);
            session.UpdateGraph();
            session.Bake();
            for (int i = 0; i < 4; i++)
                session.RenderFrame();
            Bench.Measure("Render.ReadFrame.128", 10, () => session.ReadFrame(), batches: 7);
        });

        Catalog.Add(benchmarks, Area, "Post-process cost: each effect against a plain frame, 128 x 128", () =>
        {
            Frame("Render.Post.none.128", 128, null);
            Frame("Render.Post.aces.128", 128, list => list.OfType<AcesTonemapPostProcess>().First().Enabled = true);
            Frame("Render.Post.bloom.128", 128, list =>
            {
                var b = list.OfType<BloomPostProcess>().First();
                b.Enabled = true;
                b.Threshold = 0.3f;
            });
            Frame("Render.Post.dof.128", 128, list =>
            {
                var dof = list.OfType<DepthOfFieldPostProcess>().FirstOrDefault();
                if (dof == null)
                {
                    dof = new DepthOfFieldPostProcess();
                    list.Add(dof);
                }
                dof.Enabled = true;
                dof.FocusPoint = 6f;
                dof.FocusRange = 2f;
            });
        });
    }
}
