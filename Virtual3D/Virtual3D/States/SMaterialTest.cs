using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.States;
using Virtual3D.Vulkan;
using Virtual3D.World;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using System;
using System.IO;
using static System.Net.Mime.MediaTypeNames;

namespace VirtualEditor.States
{
    public class SMaterialTest : State
    {
        private Draw2D? _uiRenderer;
        private GameRenderer? _gameRenderer;
        private GameGraph? _sceneGraph;
        private CameraComponent? _camera;
        private ImportedModel? _importedModel;
        private GraphNode? _modelNode;
        private GraphNode? _lightNode;
        private bool _showAlbedoBuffer = false;
        
        private float _cameraPitch = MathHelper.DegreesToRadians(-20);
        private float _cameraYaw = 0;
        private float _totalTime = 0.0f;

        // Paths defined in user request and inferred from S3DEngineTest
        private const string ProjectPath = @"c:\gameprojects\yproject";
        private const string TestModelPath = @"c:\gameprojects\yproject\test\mt5.fbx";
        private const string TestMaterialPath = @"assets/Materials/test.cs";
        private Virtual3D.Draw.Font? _font;
        public override void InitState()
        {
            base.InitState();
            GameManager.ProjectPath = ProjectPath;
            ProjectInfo.CurrentProjectPath = ProjectPath;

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
            _gameRenderer = new GameRenderer();
            _gameRenderer.RenderScale = 0.67f; // "Quality" mode by default
            Console.WriteLine($"[SECSTest1] Upscaling Initialized: {_gameRenderer.Upscaling} at {_gameRenderer.RenderScale * 100}% scale.");
            _gameRenderer.Upscaling = GameRenderer.UpScalingType.None;
            _sceneGraph = new GameGraph();

            GameRenderer.EnableVolumetricFog = false;

            // Add standard Tonemapping post-process

          //  var tonemap = new TonemappingPostProcess { Enabled = true };
        //    Renderer.PostProcesses.Add(tonemap);

            // Scene Graph Setup
            _sceneGraph = new GameGraph();

            // Camera Setup
            var camNode = new GraphNode { Name = "Main Camera" };
            camNode.LocalPosition = new Vector3(0, 1, 5);
            _camera = camNode.AddComponent<CameraComponent>();
            _camera.AspectRatio = (float)fbW / fbH;
            
            // Initial orientation (slightly looking down)
            _cameraPitch = MathHelper.DegreesToRadians(-20);
            _cameraYaw = 0;
            camNode.LocalRotation = Matrix4.CreateRotationX(_cameraPitch) * Matrix4.CreateRotationY(_cameraYaw);
            _sceneGraph.AddRoot(camNode);

            // Light Setup
            _lightNode = new GraphNode { Name = "Key Light" };
            _lightNode.LocalPosition = new Vector3(0, 4, 3);
            var light = _lightNode.AddComponent<GameLight3D>();
            light.Color = new Vector3(1, 1, 1);
            light.Intensity = 4.0f;
            light.Range = 50.0f;
            light.CastShadows = false;
            light.EnableVolumetric = false;
            _sceneGraph.AddRoot(_lightNode);

           // AddTestLight("Fill Light", new Vector3(-4, 3, 0), new Vector3(0.45f, 0.6f, 1.0f), 25.0f);
         //  AddTestLight("Rim Light", new Vector3(4, 5, -4), new Vector3(1.0f, 0.8f, 0.55f), 30.0f);

            // Load the requested test model
            try
            {
                if (File.Exists(TestModelPath))
                {
                    _importedModel = ModelImporter.Load(TestModelPath);
                    _modelNode = _importedModel.RootNode;
                    _sceneGraph.AddRoot(_modelNode);

                    var testMat = ResourceManager.LoadMaterial(TestMaterialPath);
                    if (testMat != null)
                    {
                        ResourceManager.EnsureUserMaterialTexturesReady(testMat);
                        _modelNode.SetMaterial(testMat);
                        Console.WriteLine($"[SMaterialTest] Successfully loaded and applied material: {TestMaterialPath}");
                    }
                    else
                    {
                        Console.WriteLine($"[SMaterialTest] Warning: Failed to load test material '{TestMaterialPath}'");
                    }

                    Console.WriteLine($"[SMaterialTest] Successfully loaded test model: {TestModelPath}");
                }
                else
                {
                    Console.WriteLine($"[SMaterialTest] Model not found: {TestModelPath}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SMaterialTest] Failed to load model or material: {ex.Message}");
            }

            if (_sceneGraph != null && _gameRenderer != null)
            {
                _gameRenderer.Bake(_sceneGraph);
                VulkanRTManager.Current?.WaitForTexturesECS(_gameRenderer.World);
            }
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);
            float dt = (float)args.Time;
            var kb = Window.KeyboardState;
            var ms = Window.MouseState;

            if (_camera?.Owner is GraphNode camNode)
            {
                // RMB Mouse Look Logic
                if (ms.IsButtonDown(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Right))
                {
                    float sensitivity = 0.002f;
                    _cameraYaw -= ms.Delta.X * sensitivity;
                    _cameraPitch -= ms.Delta.Y * sensitivity;
                    
                    // Clamp pitch to prevent flipping
                    _cameraPitch = MathHelper.Clamp(_cameraPitch, -MathHelper.PiOver2 + 0.1f, MathHelper.PiOver2 - 0.1f);
                    
                    camNode.LocalRotation = Matrix4.CreateRotationX(_cameraPitch) * Matrix4.CreateRotationY(_cameraYaw);
                }

                // WASD Movement Logic (Local Space)
                float moveSpeed = 5.0f;
                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftShift)) moveSpeed *= 2.0f; // Bonus sprint

                Vector3 moveDir = Vector3.Zero;
                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.W)) moveDir += new Vector3(0, 0, -1);
                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.S)) moveDir += new Vector3(0, 0, 1);
                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.A)) moveDir += new Vector3(-1, 0, 0);
                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.D)) moveDir += new Vector3(1, 0, 0);

                if (moveDir.LengthSquared > 0)
                {
                    moveDir.Normalize();
                    camNode.Move(moveDir * moveSpeed * dt, TransformSpace.Local);
                }

                // Press Escape to go back
                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Escape))
                {
                    Window.PopState();
                }

                if (kb.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.F2))
                {
                    _showAlbedoBuffer = !_showAlbedoBuffer;
                    Console.WriteLine($"[SMaterialTest] Showing {(_showAlbedoBuffer ? "albedo" : "lit")} buffer.");
                }
            }

            _sceneGraph?.Update(dt);
            _sceneGraph?.UpdateAnimationMatrices();
            _gameRenderer?.Update(dt);
            _totalTime += dt;
        }

        public override void RenderState(FrameEventArgs args)
        {
            base.RenderState(args);

            if (_uiRenderer != null)
            {
                var rt = VulkanRTManager.Current;
                _uiRenderer.Begin(BlendMode.Solid);

                if (rt != null && _sceneGraph != null && _camera != null)
                {
                    _gameRenderer?.Render(rt, _camera, _sceneGraph);
                    _gameRenderer?.Wait();
                    var output = _showAlbedoBuffer ? rt.AlbedoOutputTex : rt.ColorOutputTex;
                    _uiRenderer.DrawRect(Vector2.Zero, new Vector2(Window.FramebufferSize.X, Window.FramebufferSize.Y), Vector4.One, output, new Vector2(0, 0), new Vector2(1, 1));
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
            Renderer.Resize(fbW, fbH);
            _gameRenderer?.SetRenderScale(_gameRenderer.RenderScale, fbW, fbH);
            
            if (_camera != null)
            {
                _camera.AspectRatio = (float)fbW / fbH;
            }
        }

        public override void DestroyState()
        {
            _importedModel?.Dispose();
            base.DestroyState();
        }

        private void AddTestLight(string name, Vector3 position, Vector3 color, float intensity)
        {
            var node = new GraphNode { Name = name };
            node.LocalPosition = position;
            var light = node.AddComponent<GameLight3D>();
            light.Color = color;
            light.Intensity = intensity;
            light.Range = 50.0f;
            light.CastShadows = false;
            light.EnableVolumetric = false;
            _sceneGraph?.AddRoot(node);
        }
    }
}
