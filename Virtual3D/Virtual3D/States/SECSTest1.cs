using Virtual3D.States;
using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.World;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using Virtual3D.ECS;

namespace VirtualEditor.States
{
    public class SECSTest1 : State
    {
        private Draw2D? _uiRenderer;
        private GameGraph? _sceneGraph;
        private CameraComponent? _camera;
        private IGameRenderer? _gameRenderer;
        private float _cameraPitch = MathHelper.DegreesToRadians(-20);
        private float _cameraYaw = 0;
        private GraphNode Light;
        private Virtual3D.Draw.Font? _font;

        private const int NumberOfEntities = 1000;
        private List<ImportedModel> _loadedModels = new List<ImportedModel>();
        private const string ProjectPath = @"c:\gameprojects\yproject";

        public override void InitState()
        {
            base.InitState();
            if (string.IsNullOrEmpty(GameManager.ProjectPath))
                GameManager.ProjectPath = ProjectPath;

            ProjectInfo.Mode = EngineMode.Editor;

            int fbW = Window.FramebufferSize.X;
            int fbH = Window.FramebufferSize.Y;

            _uiRenderer = new Draw2D(fbW, fbH);
            _font = ResourceManager.LoadFont("game/UI/menufont.ttf", 24);

            // Initialize Vulkan RT Manager
            if (VulkanRTManager.Current == null)
            {
                new VulkanRTManager(Virtual3D.Vulkan.VulkanEngine.Context, fbW, fbH);
            }

            // Set upscaling defaults
            _gameRenderer = CreateRenderer();
            _gameRenderer.RenderScale = 0.67f; // "Quality" mode by default
            Console.WriteLine($"[SECSTest1] Upscaling Initialized: {_gameRenderer.Upscaling} at {_gameRenderer.RenderScale*100}% scale.");
            _gameRenderer.Upscaling = GameRenderer.UpScalingType.None;
            GameRenderer.EnableVolumetricFog = false;
            GameRenderer.StaticInstancePool = true;
            GameRenderer.EnableEditorGpuCull = true;
            GameRenderer.MeshLodEnabled = false;
            _sceneGraph = new GameGraph();

            // Camera
            var camNode = new GraphNode { Name = "Main Camera" };
            camNode.LocalPosition = new Vector3(0, 8, 20);
            _cameraPitch = MathHelper.DegreesToRadians(-15);
            _cameraYaw = 0;
            camNode.LocalRotation = Matrix4.CreateRotationX(_cameraPitch) * Matrix4.CreateRotationY(_cameraYaw);
            _camera = camNode.AddComponent<CameraComponent>();
            _camera.AspectRatio = (float)fbW / fbH;
            _sceneGraph.AddRoot(camNode);

            // Lights
            AddLight(new Vector3(15, 15, 15), new Vector3(1, 1, 1), 20.0f);
            AddLight(new Vector3(-15, 15, 15), new Vector3(0, 0.9f, 0.1f), 15.0f);
            AddLight(new Vector3(0, 20, -15), new Vector3(0.1f, 0.8f, 1), 15.0f);

            // --- Find a shared mesh ---
            string modelPath = Path.Combine(GameManager.ProjectPath, "test", "ecs1.fbx");
            // Compute the FULL combined transform of the mesh node within the model hierarchy.
            // This captures scale AND rotation from ALL ancestor nodes, not just the immediate parent.
            // Without this, Blender's FBX axis convention rotation (Z-up→Y-up) baked into parent nodes is lost.
            Mesh? sharedMesh = null;
            Material? sharedMat = null;
            Matrix4 meshBaseTransform = Matrix4.Identity;

            if (File.Exists(modelPath))
            {
                var monkeyModel = ModelImporter.Load(modelPath);
                _loadedModels.Add(monkeyModel);

                // Compute world matrices within the model (root at origin)
                monkeyModel.RootNode.UpdateWorldTransform(Matrix4.Identity);

                // Find the mesh node and capture its world SR matrix (scale + rotation, no translation)
                foreach (var n in ModelImporter.GetAllNodes(monkeyModel.RootNode))
                {
                    foreach (var c in n.Components)
                    {
                        bool found = false;
                        if (c is StaticMeshComponent s && s.Mesh != null) { sharedMesh = s.Mesh; sharedMat = s.Material; found = true; }
                        else if (c is SkeletalMeshComponent k && k.Mesh != null) { sharedMesh = k.Mesh; sharedMat = k.Material; found = true; }
                        if (found)
                        {
                            // Strip the translation from the WorldMatrix to get pure scale+rotation
                            meshBaseTransform = n.WorldMatrix;
                            meshBaseTransform.Row3 = new Vector4(0, 0, 0, 1);
                            break;
                        }
                    }
                    if (sharedMesh != null) break;
                }
            }

            if (sharedMesh == null)
            {
                // Fallback: simple cube mesh
                sharedMesh = CreateFallbackMesh();
                Console.WriteLine("[SECSTest1] Model not found – using fallback cube.");
            }

            // Fallback material if model had none
            sharedMat ??= new MaterialPBR
            {
                AlbedoColor = new Vector4(0.8f, 0.2f, 0.2f, 1),
                Roughness   = 0.3f,
                Metallic    = 0.0f
            };

            Console.WriteLine($"[SECSTest1] SharedMesh MeshId={sharedMesh?.MeshId}  Mat={sharedMat?.Name}");

            // --- Spawn grid ---
            int gridSide = (int)Math.Ceiling(Math.Sqrt(NumberOfEntities));
            float spacing = 5.0f; // spacing in world units

            for (int i = 0; i < NumberOfEntities; i++)
            {
                int xi = i % gridSide;
                int zi = i / gridSide;
                Vector3 pos = new Vector3(
                    (xi - gridSide / 2.0f) * spacing,
                    5,
                    (zi - gridSide / 2.0f) * spacing
                );

                var node = new GraphNode { Name = $"Instance_{i}" };
                node.LocalPosition = pos;
                // LocalRotation here stores the full SR matrix (scale + rotation) from the model hierarchy.
                // LocalScale stays Vector3.One since scale is already embedded in meshBaseTransform.
                node.LocalRotation = meshBaseTransform;
                var mc = node.AddComponent<StaticMeshComponent>();
                mc.Mesh     = sharedMesh;
                mc.Material = sharedMat;
                node.RenderKind = RenderKind.Rasterizer;
                node.RenderKind = RenderKind.Rasterizer;
                _sceneGraph.AddRoot(node);
            }

            // --- Floor ---
            string floorPath = Path.Combine(GameManager.ProjectPath, "test", "floor2.fbx");
            if (File.Exists(floorPath))
            {
                var floorModel = ModelImporter.Load(floorPath);
                _loadedModels.Add(floorModel);
                floorModel.RootNode.LocalScale = Vector3.One * 10.0f;
                _sceneGraph.AddRoot(floorModel.RootNode);
            }

            // --- Bake to ECS ---
            _sceneGraph.UpdateAnimationMatrices();
            Console.WriteLine($"[SECSTest1] Graph Renderables: {_sceneGraph.AllRenderables.Count}");
            _gameRenderer.Bake(_sceneGraph);
            Console.WriteLine($"[SECSTest1] ECS EntityCount: {_gameRenderer.World.Registry.EntityCount}");
        }

        private Mesh CreateFallbackMesh()
        {
            float s = 0.5f;
            Vertex[] verts = new Vertex[]
            {
                new Vertex(new Vector3(-s,-s, s), new Vector3(0,0,1), new Vector2(0,0), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( s,-s, s), new Vector3(0,0,1), new Vector2(1,0), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( s, s, s), new Vector3(0,0,1), new Vector2(1,1), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3(-s, s, s), new Vector3(0,0,1), new Vector2(0,1), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3(-s,-s,-s), new Vector3(0,0,-1), new Vector2(1,0), -Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( s,-s,-s), new Vector3(0,0,-1), new Vector2(0,0), -Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( s, s,-s), new Vector3(0,0,-1), new Vector2(0,1), -Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3(-s, s,-s), new Vector3(0,0,-1), new Vector2(1,1), -Vector3.UnitX, Vector4.One),
            };
            uint[] idx = new uint[] { 0,1,2, 0,2,3, 4,6,5, 4,7,6 };
            return new Mesh(verts, idx);
        }

        private void AddLight(Vector3 pos, Vector3 color, float intensity)
        {
            var lightNode = new GraphNode { Name = "Light" };
            lightNode.LocalPosition = pos;
            var light = lightNode.AddComponent<GameLight3D>();
            light.Color = color;
            light.Intensity = intensity;
            light.Range = 100f;
            light.CastShadows = true;
            light.EnableVolumetric = false;
            _sceneGraph?.AddRoot(lightNode);
            Light = lightNode;
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);
            float dt = (float)args.Time;

            var kb = Window.KeyboardState;
            var ms = Window.MouseState;

            if (_camera?.Owner is GraphNode camNode)
            {
                if (ms.IsButtonDown(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Right))
                {
                    float sensitivity = 0.002f;
                    _cameraYaw   -= ms.Delta.X * sensitivity;
                    _cameraPitch -= ms.Delta.Y * sensitivity;
                    _cameraPitch  = MathHelper.Clamp(_cameraPitch, -MathHelper.PiOver2 + 0.1f, MathHelper.PiOver2 - 0.1f);
                    camNode.LocalRotation = Matrix4.CreateRotationX(_cameraPitch) * Matrix4.CreateRotationY(_cameraYaw);
                }

                float moveSpeed = 20.0f;
                Vector3 moveDir = Vector3.Zero;
                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.W)) moveDir += new Vector3(0, 0, -1);
                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.S)) moveDir += new Vector3(0, 0,  1);
                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.A)) moveDir += new Vector3(-1, 0, 0);
                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.D)) moveDir += new Vector3( 1, 0, 0);

                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Space))
                {
                    Light.LocalPosition = camNode.LocalPosition;
                }

                if (moveDir.LengthSquared > 0)
                {
                    moveDir.Normalize();
                    camNode.Move(moveDir * moveSpeed * dt, TransformSpace.Local);
                }
            }

            // --- Upscaling Controls ---
            if (kb.IsKeyReleased(OpenTK.Windowing.GraphicsLibraryFramework.Keys.D1)) SetRenderScale(1.0f);
            if (kb.IsKeyReleased(OpenTK.Windowing.GraphicsLibraryFramework.Keys.D2)) SetRenderScale(0.77f);
            if (kb.IsKeyReleased(OpenTK.Windowing.GraphicsLibraryFramework.Keys.D3)) SetRenderScale(0.67f);
            if (kb.IsKeyReleased(OpenTK.Windowing.GraphicsLibraryFramework.Keys.D4)) SetRenderScale(0.59f);
            if (kb.IsKeyReleased(OpenTK.Windowing.GraphicsLibraryFramework.Keys.D5)) SetRenderScale(0.50f);
            
            if (kb.IsKeyReleased(OpenTK.Windowing.GraphicsLibraryFramework.Keys.U))
            {
                _gameRenderer?.ToggleUpscaling();
            }

            Window.Title = $"YEngine - {(_gameRenderer != null ? _gameRenderer.Upscaling.ToString() : "None")} ({(_gameRenderer != null ? _gameRenderer.RenderScale : 1.0f)*100}%) - FPS: {1.0/dt:F1}";
            
            Profiler.BeginSample("ECS Update");
            _gameRenderer?.Update(dt);
            Profiler.EndSample("ECS Update");

            _sceneGraph?.Update(dt);
            _sceneGraph?.UpdateAnimationMatrices();
        }

        public override void RenderState(FrameEventArgs args)
        {
            base.RenderState(args);
            var rt = VulkanRTManager.Current;
            if (_camera != null && rt != null)
            {
                Profiler.BeginSample("ECS Render");
                _gameRenderer?.Render(rt, _camera, _sceneGraph);
                // Wait only for the CPU-side task (submissions queued); GPU runs in parallel.
                _gameRenderer?.Wait();
                Profiler.EndSample("ECS Render");
            }

            if (_uiRenderer != null)
            {
                // Obtain the semaphore that the GPU signals when ColorOutputTex is fully written.
                // Passing it to End() lets the GPU pipeline stall instead of the CPU.
                var renderDoneHal = _gameRenderer?.GetRenderFinishedSemaphore();
                var renderDoneSem = renderDoneHal != null
                    ? new Silk.NET.Vulkan.Semaphore((ulong)(long)renderDoneHal.NativeHandle)
                    : default;
                var renderDoneValue = _gameRenderer?.GetRenderFinishedTimelineValue() ?? 0;

                _uiRenderer.Begin(BlendMode.Solid);
                if (rt != null)
                {
                    _uiRenderer.DrawRect(Vector2.Zero, new Vector2(Window.ClientSize.X, Window.ClientSize.Y), Vector4.One, rt.ColorOutputTex, new Vector2(0, 0), new Vector2(1, 1));
                    
                    string upscalerName = _gameRenderer != null ? _gameRenderer.Upscaling.ToString() : "None";
                    float effectiveScale = (_gameRenderer != null && _gameRenderer.Upscaling == GameRenderer.UpScalingType.None) ? 1.0f : (_gameRenderer != null ? _gameRenderer.RenderScale : 1.0f);
                    string infoText = $"Upscaler: {upscalerName} | Internal Resolution: {rt.RenderWidth}x{rt.RenderHeight} ({effectiveScale*100:F0}%)";
                    _font?.DrawString(_uiRenderer, infoText, new Vector2(20, 20), 1.0f, new Vector4(0.0f, 1.0f, 1.0f, 1.0f));
                }
                _uiRenderer.End(waitSemaphore: renderDoneSem, waitTimelineValue: renderDoneValue);
            }
        }

        public override void ResizeState(ResizeEventArgs e)
        {
            base.ResizeState(e);
            int fbW = Window.FramebufferSize.X;
            int fbH = Window.FramebufferSize.Y;
            _uiRenderer?.Resize(fbW, fbH);
            if (_camera != null) _camera.AspectRatio = (float)fbW / fbH;
        }

        private static IGameRenderer CreateRenderer()
        {
            Console.WriteLine("[SECSTest1] Using C# GameRenderer.");
            return new GameRenderer();
        }

        private void SetRenderScale(float scale)
        {
            if (_gameRenderer != null) _gameRenderer.SetRenderScale(scale, Window.FramebufferSize.X, Window.FramebufferSize.Y);
            Console.WriteLine($"[SECSTest1] RenderScale set to {scale*100}%");
        }

        public override void DestroyState()
        {
            foreach (var model in _loadedModels) model.Dispose();
            base.DestroyState();
        }
    }
}
