using Virtual3D.States;
using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.World;
using Virtual3D.UI;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;
using System;
using System.IO;
using System.Collections.Generic;
using Virtual3D.ECS;

namespace VirtualEditor.States
{
    public class STestLogicGraph1 : State
    {
        private Draw2D? _uiRenderer;
        private GameGraph? _sceneGraph;
        private GraphNode? _mainModelNode;
        private CameraComponent? _camera;
        private float _cameraPitch = MathHelper.DegreesToRadians(-20);
        private float _cameraYaw = 0;
        private float _totalTime = 0.0f;
        private GameRenderer? _gameRenderer;
        private List<ImportedModel> _loadedModels = new List<ImportedModel>();

        // Paths
        private const string TestModelPath = @"c:\gameprojects\yproject\test\scene3.fbx";
        private const string TestModel2Path = @"c:\gameprojects\yproject\test\test2.fbx";
        private const string ProjectPath = @"c:\gameprojects\yproject";

        public override void InitState()
        {
            base.InitState();
            if (string.IsNullOrEmpty(GameManager.ProjectPath))
                GameManager.ProjectPath = ProjectPath;

            int fbW = Window.FramebufferSize.X;
            int fbH = Window.FramebufferSize.Y;

            _uiRenderer = new Draw2D(fbW, fbH);

            // Initialize Vulkan RT Manager
            if (VulkanRTManager.Current == null)
            {
                new VulkanRTManager(Virtual3D.Vulkan.VulkanEngine.Context, fbW, fbH);
            }

            _gameRenderer = new GameRenderer();


            // Initialize Scene Graph
            _sceneGraph = new GameGraph();

            // Setup Camera
            var camNode = new GraphNode { Name = "Main Camera" };
            camNode.LocalPosition = new Vector3(0, 5, 15);
            _cameraPitch = MathHelper.DegreesToRadians(-15);
            _cameraYaw = 0;
            camNode.LocalRotation = Matrix4.CreateRotationX(_cameraPitch) * Matrix4.CreateRotationY(_cameraYaw);
            
            _camera = camNode.AddComponent<CameraComponent>();
            _camera.AspectRatio = (float)fbW / fbH;
            _sceneGraph.AddRoot(camNode);

            // Add a light source
            var lightNode = new GraphNode { Name = "Sun" };
            lightNode.LocalPosition = new Vector3(10, 20, 10);
            var light = lightNode.AddComponent<GameLight3D>();
            light.Color = new Vector3(1.0f, 0.98f, 0.95f);
            light.Intensity = 5.0f;
            light.Range = 200.0f;
            light.CastShadows = true;
            _sceneGraph.AddRoot(lightNode);

            // Load the target scene3.fbx
            try
            {
                if (File.Exists(TestModelPath))
                {
                    var imported = ModelImporter.Load(TestModelPath);
                    _loadedModels.Add(imported);
                    _mainModelNode = imported.RootNode;
                    _mainModelNode.Name = "Scene3_Root";
                    _sceneGraph.AddRoot(_mainModelNode);
                    Console.WriteLine($"[STestLogicGraph1] Successfully loaded scene model: {TestModelPath}");
                }
                else
                {
                    Console.WriteLine($"[STestLogicGraph1] Error: Scene model not found at {TestModelPath}");
                    CreateFallbackScene();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[STestLogicGraph1] Exception loading scene: {ex.Message}");
                CreateFallbackScene();
            }

            // Load second test model
            GraphNode? test2Node = null;
            try
            {
                if (File.Exists(TestModel2Path))
                {
                    var imported = ModelImporter.Load(TestModel2Path);
                    _loadedModels.Add(imported);
                    test2Node = imported.RootNode;
                    test2Node.Name = "Test2_Node";
                    test2Node.LocalPosition = new Vector3(5,3, 0); // Offset it from the main scene
                    _sceneGraph.AddRoot(test2Node);
                    Console.WriteLine($"[STestLogicGraph1] Successfully loaded second model: {TestModel2Path}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[STestLogicGraph1] Exception loading second model: {ex.Message}");
            }

            Renderer.AmbientColor = new Vector3(0.05f, 0.05f, 0.08f);

            // Load and Add Logic Graph (Global)
            var logicGraph = ResourceManager.LoadLogicGraph("graphs/test1.json");
            if (logicGraph != null)
            {
                _sceneGraph.AddLogicGraph(logicGraph);
            }

            // Load and Add Logic Graph (To specific node)
            var logicGraph2 = ResourceManager.LoadLogicGraph("graphs/test2.json");
            if (logicGraph2 != null && test2Node != null)
            {
                test2Node.LogicGraph = logicGraph2;
                Console.WriteLine("[STestLogicGraph1] Successfully assigned test2.json to Test2_Node");
            }

            _sceneGraph.UpdateAnimationMatrices();
            _gameRenderer.Bake(_sceneGraph);

            _sceneGraph.Play();
            Console.WriteLine("[STestLogicGraph1] Successfully started logic execution.");
        }

        private void CreateFallbackScene()
        {
            var ground = new GraphNode { Name = "Fallback Ground" };
            ground.LocalScale = new Vector3(20, 0.1f, 20);
            var mat = new MaterialPBR { AlbedoColor = new Vector4(0.2f, 0.2f, 0.25f, 1.0f), Roughness = 0.8f };
            var meshComp = ground.AddComponent<StaticMeshComponent>();
            meshComp.Material = mat;
            // meshComp.Mesh is usually assigned by ModelImporter, so we'd need a Mesh.CreatePlane but let's assume ModelImporter is working
            _sceneGraph?.AddRoot(ground);
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);
            float dt = (float)args.Time;
            _totalTime += dt;

            var kb = Window.KeyboardState;
            var ms = Window.MouseState;

            // Camera Controls
            if (_camera?.Owner is GraphNode camNode)
            {
                if (ms.IsButtonDown(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Right))
                {
                    float sensitivity = 0.002f;
                    _cameraYaw -= ms.Delta.X * sensitivity;
                    _cameraPitch -= ms.Delta.Y * sensitivity;
                    _cameraPitch = MathHelper.Clamp(_cameraPitch, -MathHelper.PiOver2 + 0.1f, MathHelper.PiOver2 - 0.1f);
                    camNode.LocalRotation = Matrix4.CreateRotationX(_cameraPitch) * Matrix4.CreateRotationY(_cameraYaw);
                }

                float moveSpeed = 15.0f;
                Vector3 moveDir = Vector3.Zero;
                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.W)) moveDir += new Vector3(0, 0, -1);
                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.S)) moveDir += new Vector3(0, 0, 1);
                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.A)) moveDir += new Vector3(-1, 0, 0);
                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.D)) moveDir += new Vector3(1, 0, 0);
                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.E)) moveDir += new Vector3(0, 1, 0);
                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Q)) moveDir += new Vector3(0, -1, 0);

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
            if (_camera != null && rt != null && _sceneGraph != null)
            {
                Profiler.BeginSample("ECS Render");
                _gameRenderer?.Render(rt, _camera, _sceneGraph);
                Profiler.EndSample("ECS Render");
            }

            if (_uiRenderer != null)
            {
                _uiRenderer.Begin(BlendMode.Solid);
                if (rt != null)
                {
                    _uiRenderer.DrawRect(Vector2.Zero, new Vector2(Window.ClientSize.X, Window.ClientSize.Y), Vector4.One, rt.ColorOutputTex, new Vector2(0, 0), new Vector2(1, 1));
                    
                    string upscalerName = _gameRenderer != null ? _gameRenderer.Upscaling.ToString() : "None";
                    float effectiveScale = (_gameRenderer != null && _gameRenderer.Upscaling == GameRenderer.UpScalingType.None) ? 1.0f : (_gameRenderer != null ? _gameRenderer.RenderScale : 1.0f);
                    string infoText = $"Upscaler: {upscalerName} | Internal Resolution: {rt.RenderWidth}x{rt.RenderHeight} ({effectiveScale*100:F0}%)";
                    if (GameUI.CurrentFont != null)
                    {
                        GameUI.CurrentFont.DrawString(_uiRenderer, infoText, new Vector2(20, 80), 0.9f, new Vector4(0.0f, 1.0f, 1.0f, 1.0f));
                    }
                }
                
                // Show test info overlay
                if (GameUI.CurrentFont != null)
                {
                    var white = new Vector4(1, 1, 1, 1);
                    var blue = new Vector4(0.7f, 0.7f, 1.0f, 1.0f);
                    var gray = new Vector4(0.5f, 0.5f, 0.5f, 1.0f);

                    GameUI.CurrentFont.DrawString(_uiRenderer, "Engine Test: Logic Graphics (Environment)", new Vector2(20, 20), 1.2f, white);
                    GameUI.CurrentFont.DrawString(_uiRenderer, $"Scene: {Path.GetFileName(TestModelPath)}", new Vector2(20, 50), 0.9f, blue);
                    GameUI.CurrentFont.DrawString(_uiRenderer, "RMB to rotate, WASDQE to move", new Vector2(20, Window.ClientSize.Y - 40), 0.8f, gray);
                }
                
                _uiRenderer.End();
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

        private void SetRenderScale(float scale)
        {
            if (_gameRenderer != null) _gameRenderer.SetRenderScale(scale, Window.FramebufferSize.X, Window.FramebufferSize.Y);
            Console.WriteLine($"[STestLogicGraph1] RenderScale set to {scale*100}%");
        }

        public override void DestroyState()
        {
            foreach (var model in _loadedModels) model.Dispose();
            base.DestroyState();
        }
    }
}
