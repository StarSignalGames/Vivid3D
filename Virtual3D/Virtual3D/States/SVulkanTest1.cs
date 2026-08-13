using Virtual3D.States;
using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.World;
using Virtual3D.UI;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;
using System;
using System.IO;
using Virtual3D.Vulkan;

namespace VirtualEditor.States
{
    public class SVulkanTest1 : State
    {
        private Draw2D? _uiRenderer;
        private GameGraph? _sceneGraph;
        private CameraComponent? _camera;
        private ImportedModel? _importedModel;
        private GameRenderer? _gameRenderer;
        private float _cameraPitch = 0;
        private float _cameraYaw = 0;

        private const string TestModelPath = @"c:\gameprojects\yproject\test\vtest1.fbx";

        public override void InitState()
        {
            base.InitState();
            
            int fbW = Window.FramebufferSize.X;
            int fbH = Window.FramebufferSize.Y;

            _uiRenderer = new Draw2D(fbW, fbH);

            // Initialize Vulkan RT Manager
            if (VulkanRTManager.Current == null)
            {
                Console.WriteLine($"[SVulkanTest1] Initializing VulkanRTManager with context {VulkanEngine.Context != null}");
                new VulkanRTManager(VulkanEngine.Context, fbW, fbH);
            }
            else
            {
                Console.WriteLine("[SVulkanTest1] VulkanRTManager already exists.");
            }

            // Scene Graph Setup
            _sceneGraph = new GameGraph();
            
            // Camera
            var camNode = new GraphNode { Name = "Main Camera" };
            camNode.LocalPosition = new Vector3(0, 2, 7);
            _camera = camNode.AddComponent<CameraComponent>();
            _camera.AspectRatio = (float)fbW / fbH;
            _sceneGraph.AddRoot(camNode);

            // Load model
            if (File.Exists(TestModelPath))
            {
                try
                {
                    _importedModel = ModelImporter.Load(TestModelPath);
                    if (_importedModel != null && _importedModel.RootNode != null)
                    {
                        _sceneGraph.AddRoot(_importedModel.RootNode);
                        Console.WriteLine($"[SVulkanTest1] Loaded model: {TestModelPath}");
                    }
                    else
                    {
                        Console.WriteLine($"[SVulkanTest1] Model loading returned null for {TestModelPath}");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[SVulkanTest1] Failed to load model: {ex.Message}");
                }
            }
            else
            {
                Console.WriteLine($"[SVulkanTest1] Model not found: {TestModelPath}");
            }
            if (_sceneGraph.Roots.Count == 0)
            {
                Console.WriteLine("[SVulkanTest1] No roots in graph, adding fallback cube.");
                var cubeNode = new GraphNode { Name = "Fallback Cube" };
                var cubeMesh = cubeNode.AddComponent<StaticMeshComponent>();
                cubeMesh.Mesh = Mesh.CreateCube();
                cubeMesh.Material = new MaterialPBR { AlbedoColor = new Vector4(0, 1, 0, 1) };
                _sceneGraph.AddRoot(cubeNode);
            }

            // Add Lights
            var light1Node = new GraphNode { Name = "Point Light 1" };
            light1Node.LocalPosition = new Vector3(5, 5, 10);
            var light1 = light1Node.AddComponent<GameLight3D>();
            light1.Color = new Vector3(1.0f, 0.6f, 0.2f);
            light1.Intensity = 250.0f;
            light1.Range = 100.0f;
            light1.CastShadows = true;
            _sceneGraph.AddRoot(light1Node);

            var light2Node = new GraphNode { Name = "Point Light 2" };
            light2Node.LocalPosition = new Vector3(-5, 3, 12);
            var light2 = light2Node.AddComponent<GameLight3D>();
            light2.Color = new Vector3(0.2f, 1.4f, 1.0f);
            light2.Intensity = 250.0f;
            light2.Range = 100.0f;
            light2.CastShadows = true;
            _sceneGraph.AddRoot(light2Node);

            // ECS/GameRenderer Setup
            _gameRenderer = new GameRenderer();
            _gameRenderer.Bake(_sceneGraph);
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);
            float dt = (float)args.Time;

            var kb = Window.KeyboardState;
            var ms = Window.MouseState;

            if (_camera?.Owner is GraphNode camNode)
            {
                // Mouse Rotation (RMB)
                if (ms.IsButtonDown(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Right))
                {
                   // Window.CursorGrabbed = true;
                    float sensitivity = 0.002f;
                    _cameraYaw -= ms.Delta.X * sensitivity;
                    _cameraPitch -= ms.Delta.Y * sensitivity;
                    _cameraPitch = MathHelper.Clamp(_cameraPitch, -MathHelper.PiOver2 + 0.1f, MathHelper.PiOver2 - 0.1f);
                    
                    // Correct FPS rotation order: Pitch (local X) then Yaw (global Y)
                    camNode.LocalRotation = Matrix4.CreateRotationX(_cameraPitch) * Matrix4.CreateRotationY(_cameraYaw);
                }
                else
                {
                //    Window.CursorGrabbed = false;
                }

                // WASD Movement
                float moveSpeed = 5.0f;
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
            }

            _sceneGraph?.Update(dt);
            _sceneGraph?.UpdateAnimationMatrices();
        }

        public override void RenderState(FrameEventArgs args)
        {
            var rt = VulkanRTManager.Current;
            if (_sceneGraph != null && _camera != null && rt != null)
            {
                Profiler.BeginSample("State: Camera Matrices");
                var view = _camera.GetViewMatrix();
                var proj = _camera.GetProjectionMatrix();
                // Console.WriteLine($"[SVulkanTest1] View: \n{view}\nProj: \n{proj}");
                Profiler.EndSample("State: Camera Matrices");
                
                Profiler.BeginSample("State: GameRenderer.Render");
                _gameRenderer?.Render(rt, _camera, _sceneGraph);
                Profiler.EndSample("State: GameRenderer.Render");
            }

            // Just UI for now (FPS etc)
            if (_uiRenderer != null)
            {
                Profiler.BeginSample("State: UIRenderer.Draw");
                _uiRenderer.Begin(BlendMode.Alpha);
                
                // Present the Vulkan Frame
                if (rt != null)
                {
                    _uiRenderer.DrawRect(Vector2.Zero, new Vector2(Window.FramebufferSize.X, Window.FramebufferSize.Y), Vector4.One, rt.ColorOutputTex, new Vector2(0, 0), new Vector2(1, 1));
                }

                GameUI.CurrentFont?.DrawString(_uiRenderer, $"FPS: {GameManager.FPS}", new Vector2(10, 10), 2f, Vector4.One);
                GameUI.CurrentFont?.DrawString(_uiRenderer, "Vulkan ECS Visibility Buffer Pipeline Active", new Vector2(10, 40), 2f, new Vector4(0, 1, 0, 1));

                _uiRenderer.End();
                Profiler.EndSample("State: UIRenderer.Draw");
            }
        }

        public override void ResizeState(ResizeEventArgs e)
        {
            base.ResizeState(e);
            _uiRenderer?.Resize(Window.FramebufferSize.X, Window.FramebufferSize.Y);
            if (_camera != null) _camera.AspectRatio = (float)Window.FramebufferSize.X / Window.FramebufferSize.Y;
        }

        public override void DestroyState()
        {
            _importedModel?.Dispose();
            base.DestroyState();
        }
    }
}
