using Virtual3D.States;
using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.World;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;
using System;
using OpenTK.Graphics.OpenGL4;
using System.Runtime.InteropServices;
using Virtual3D.ECS;
using System.IO;

namespace VirtualEditor.States
{
    public class SRayTracingTest1 : State
    {
        private Draw2D? _uiRenderer;
        private GameRenderer? _gameRenderer;
        private GameGraph? _sceneGraph;
        
        private CameraComponent? _camera;
        private float _yaw = -90.0f;
        private float _pitch = 0.0f;
        private bool _useRayTracing = true;
        private Virtual3D.Draw.Font? _font;

        public override void InitState()
        {
            base.InitState();

            int fbW = Window.FramebufferSize.X;
            int fbH = Window.FramebufferSize.Y;

            _uiRenderer = new Draw2D(fbW, fbH);
            _font = ResourceManager.LoadFont("game/UI/menufont.ttf", 24);
            
            // Initialize Vulkan RT Manager if not already done
            if (VulkanRTManager.Current == null)
            {
                new VulkanRTManager(Virtual3D.Vulkan.VulkanEngine.Context, fbW, fbH);
            }

            _gameRenderer = new GameRenderer();
            _sceneGraph = new GameGraph();
            
            // 1. Load the real model
            try 
            {
                var model = ResourceManager.LoadModel("test/rttest1.fbx");
                SetRenderKindRecursive(model.RootNode, RenderKind.Raytraced);
                _sceneGraph.AddRoot(model.RootNode);
                Console.WriteLine("[SRayTracingTest1] Loaded FBX model successfully.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SRayTracingTest1] Failed to load FBX: {ex.Message}. Falling back to cube.");
                var cube = PrefabGen.CreateCube(1.0f);
                cube.RenderKind = RenderKind.Raytraced;
                _sceneGraph.AddRoot(cube);
            }

            // 1.5 Load rasterizer-only model
            try
            {
                var rastModel = ResourceManager.LoadModel("test/rast1.fbx");
                SetRenderKindRecursive(rastModel.RootNode, RenderKind.Rasterizer);
                rastModel.RootNode.LocalPosition = new Vector3(8, 0, 0);
                _sceneGraph.AddRoot(rastModel.RootNode);
                Console.WriteLine("[SRayTracingTest1] Loaded rasterizer model successfully.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SRayTracingTest1] Failed to load rasterizer model: {ex.Message}");
            }

            // 2. Setup Camera
            var camNode = new GraphNode { Name = "MainCamera" };
            camNode.LocalPosition = new Vector3(0, 1, 5);
            _camera = camNode.AddComponent<CameraComponent>();
            _camera.AspectRatio = (float)fbW / fbH;
            _sceneGraph.AddRoot(camNode);

            // 3. Setup Light
            var lightNode = new GraphNode { Name = "MainLight" };
            lightNode.LocalPosition = new Vector3(5, 10, 10);
            var lightComp = lightNode.AddComponent<GameLight3D>();
            lightComp.Intensity = 30.0f;
            lightComp.Color = new Vector3(1, 1.5f, 1.5f);
            lightComp.Range = 250.0f;
            _sceneGraph.AddRoot(lightNode);

            // Bake scene to ECS
            _gameRenderer.Bake(_sceneGraph);
            
            // Wait for textures to finish background loading
            VulkanRTManager.Current?.WaitForTexturesECS(_gameRenderer.World);

            Window.CursorState = CursorState.Normal;
        }

        private void SetRenderKindRecursive(GraphNode node, RenderKind kind)
        {
            node.RenderKind = kind;
            foreach (var child in node.Children)
            {
                if (child is GraphNode gn) SetRenderKindRecursive(gn, kind);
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
                if (ms.IsButtonDown(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Right))
                {
                    Window.CursorState = CursorState.Grabbed;
                    float sensitivity = 0.1f;
                    _yaw += ms.Delta.X * sensitivity;
                    _pitch -= ms.Delta.Y * sensitivity;
                    _pitch = Math.Clamp(_pitch, -89.0f, 89.0f);

                    camNode.LocalRotation = Matrix4.CreateRotationX(MathHelper.DegreesToRadians(_pitch)) *
                                            Matrix4.CreateRotationY(MathHelper.DegreesToRadians(-_yaw - 90));
                }
                else
                {
                    Window.CursorState = CursorState.Normal;
                }

                float moveSpeed = 15.0f;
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

            if (kb.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Escape))
            {
                Window.Close();
            }

            if (kb.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.G))
            {
                _useRayTracing = !_useRayTracing;
                // Note: In this new version, _useRayTracing just toggles the RT pass in GameRenderer
                // But since GameRenderer currently always calls RT if we don't add a check, 
                // we'll keep it for UI display mostly, or we could add a flag to GameRenderer.
                Console.WriteLine($"[SRayTracingTest1] RT Toggle is currently cosmetic as GameRenderer runs the pipeline.");
            }

            _gameRenderer?.Update(dt);
            _sceneGraph?.Update(dt);
            _sceneGraph?.UpdateAnimationMatrices();
        }

        public override void RenderState(FrameEventArgs args)
        {
            base.RenderState(args);

            var rt = VulkanRTManager.Current;
            if (_camera != null && rt != null)
            {
                _gameRenderer?.Render(rt, _camera, _sceneGraph);
            }

            if (_uiRenderer != null)
            {
                _uiRenderer.Begin(BlendMode.Solid);
                
                if (rt != null)
                {
                    _uiRenderer.DrawRect(Vector2.Zero, new Vector2(Window.FramebufferSize.X, Window.FramebufferSize.Y), Vector4.One, rt.ColorOutputTex, new Vector2(0, 0), new Vector2(1, 1));
                }

                // Overlay Text
                _font?.DrawString(_uiRenderer, $"Mode: Vulkan Hybrid Pipeline", new Vector2(20, 20), 1.0f, Vector4.One);
                _font?.DrawString(_uiRenderer, "ECS-Driven Raytracing Active", new Vector2(20, 50), 0.7f, new Vector4(0.8f, 0.8f, 0.8f, 1.0f));

                _uiRenderer.End();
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
            base.DestroyState();
            _gameRenderer?.Dispose();
            _uiRenderer?.Dispose();
        }
    }
}
