using Virtual3D.States;
using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.World;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;
using System;
using OpenTK.Graphics.OpenGL4;

namespace VirtualEditor.States
{
    public class SHybridRendererTest : State
    {
        private Draw2D? _uiRenderer;
        private GameRenderer? _gameRenderer;
        private VulkanRTManager? _rtManager;
        private GameGraph? _sceneGraph;
        private Tex2D? _cachedRTTexture;
        
        private GraphNode? _cameraNode;
        private CameraComponent? _cameraComp;
        private float _yaw = -90.0f;
        private float _pitch = 0.0f;
        
        private Virtual3D.Draw.Font? _font;

        public override void InitState()
        {
            base.InitState();

            int fbW = Window.FramebufferSize.X;
            int fbH = Window.FramebufferSize.Y;

            // 1. Initialize Vulkan first (so FSR can find it)
            try
            {
                _rtManager = new VulkanRTManager(fbW, fbH);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SHybridRendererTest] Failed to init Vulkan RT: {ex.Message}");
            }

            // 2. Initialize UI and Game Renderer
            _uiRenderer = new Draw2D(fbW, fbH);
            _gameRenderer = new GameRenderer();

            _font = ResourceManager.LoadFont("game/UI/menufont.ttf", 24);
            _sceneGraph = new GameGraph();
            
            // 1. Load the models
            LoadModel("test/hy1.fbx", new Vector3(0, 0, 0), RenderKind.Rasterizer);
            LoadModel("test/hy2.fbx", new Vector3(0, 5, 0), RenderKind.Rasterizer);

            // Wait for textures to finish background loading
            _rtManager?.WaitForTextures(_sceneGraph);

            // 2. Setup Camera
            _cameraNode = new GraphNode { Name = "MainCamera" };
            _cameraNode.LocalPosition = new Vector3(0, 5, 15);
            _cameraComp = _cameraNode.AddComponent<CameraComponent>();
            _cameraComp.AspectRatio = (float)fbW / fbH;
            _sceneGraph.AddRoot(_cameraNode);

            // 3. Setup Light
            var lightNode = new GraphNode { Name = "MainLight" };
            lightNode.LocalPosition = new Vector3(5, 5, 10);
            var lightComp = lightNode.AddComponent<GameLight3D>();
            lightComp.Intensity = 8.0f;
            lightComp.Color = new Vector3(1, 1, 1);
            lightComp.Range = 40.0f;
            _sceneGraph.AddRoot(lightNode);
            
            // Bake the scene graph to ECS via GameRenderer
            _gameRenderer.Bake(_sceneGraph);

            //_gameRenderer.ToggleUpscaling();
           // _gameRenderer.ToggleUpscaling();

            Window.CursorState = CursorState.Normal;
        }

        private void LoadModel(string path, Vector3 position, RenderKind kind)
        {
            try 
            {
                var model = ResourceManager.LoadModel(path);
                model.RootNode.LocalPosition = position;
                model.RootNode.RenderKind = kind; 
                SetRenderKindRecursive(model.RootNode, kind);
                _sceneGraph?.AddRoot(model.RootNode);
                Console.WriteLine($"[SHybridRendererTest] Loaded {path} at {position} as {kind}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SHybridRendererTest] Failed to load {path}: {ex.Message}");
                var cube = PrefabGen.CreateCube(1.0f);
                cube.LocalPosition = position;
                cube.RenderKind = kind;
                _sceneGraph?.AddRoot(cube);
            }
        }

        private void SetRenderKindRecursive(GraphNode node, RenderKind kind)
        {
            node.RenderKind = kind;
            foreach (var child in node.Children)
            {
                if (child is GraphNode gn) SetRenderKindRecursive(gn, kind);
            }
            foreach (var comp in node.Components)
            {
                if (comp is StaticMeshComponent smc) smc.IsVisible = true;
                else if (comp is SkeletalMeshComponent skmc) skmc.IsVisible = true;
            }
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);
            float dt = (float)args.Time;

            float moveSpeed = 15.0f;
            if (Window.KeyboardState.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftShift)) moveSpeed *= 2.0f;

            Vector3 moveDir = Vector3.Zero;
            var kb = Window.KeyboardState;

            if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.W)) moveDir += new Vector3(0, 0, -1);
            if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.S)) moveDir += new Vector3(0, 0, 1);
            if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.A)) moveDir += new Vector3(-1, 0, 0);
            if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.D)) moveDir += new Vector3(1, 0, 0);

            if (moveDir.LengthSquared > 0)
            {
                moveDir.Normalize();
                _cameraNode?.Move(moveDir * moveSpeed * dt, TransformSpace.Local);
            }

            if (Window.IsFocused && Window.MouseState.IsButtonDown(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Right))
            {
                Window.CursorState = CursorState.Grabbed;
                float sensitivity = 0.15f;
                float deltaX = Window.MouseState.Delta.X;
                float deltaY = Window.MouseState.Delta.Y;

                _yaw += deltaX * sensitivity;
                _pitch -= deltaY * sensitivity;
                _pitch = Math.Clamp(_pitch, -89.0f, 89.0f);

                _cameraNode!.LocalRotation = Matrix4.CreateRotationX(MathHelper.DegreesToRadians(_pitch)) *
                                             Matrix4.CreateRotationY(MathHelper.DegreesToRadians(-_yaw - 90));
            }
            else
            {
                Window.CursorState = CursorState.Normal;
            }

            if (Window.KeyboardState.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Escape))
            {
                Window.PopState();
            }

            int fbW = Window.FramebufferSize.X;
            int fbH = Window.FramebufferSize.Y;
            if (kb.IsKeyReleased(OpenTK.Windowing.GraphicsLibraryFramework.Keys.D1)) _gameRenderer?.SetRenderScale(1.0f, fbW, fbH);
            if (kb.IsKeyReleased(OpenTK.Windowing.GraphicsLibraryFramework.Keys.D2)) _gameRenderer?.SetRenderScale(0.77f, fbW, fbH);
            if (kb.IsKeyReleased(OpenTK.Windowing.GraphicsLibraryFramework.Keys.D3)) _gameRenderer?.SetRenderScale(0.67f, fbW, fbH);
            if (kb.IsKeyReleased(OpenTK.Windowing.GraphicsLibraryFramework.Keys.D4)) _gameRenderer?.SetRenderScale(0.59f, fbW, fbH);
            if (kb.IsKeyReleased(OpenTK.Windowing.GraphicsLibraryFramework.Keys.D5)) _gameRenderer?.SetRenderScale(0.1f, fbW, fbH);
            
            if (kb.IsKeyReleased(OpenTK.Windowing.GraphicsLibraryFramework.Keys.U) && _gameRenderer != null)
            {
                _gameRenderer.ToggleUpscaling();
            }

            _sceneGraph?.Update(dt);
            _sceneGraph?.UpdateAnimationMatrices();
            _gameRenderer?.Update(dt);
        }

        public override void RenderState(FrameEventArgs args)
        {
            base.RenderState(args);

            if (_cameraComp != null && _gameRenderer != null && _rtManager != null)
            {
                _gameRenderer.Render(_rtManager, _cameraComp, _sceneGraph);
            }

            if (_uiRenderer != null)
            {

                GL.Viewport(0, 0, Window.FramebufferSize.X, Window.FramebufferSize.Y);
                _uiRenderer.Begin(BlendMode.Solid);
                
                if (_rtManager != null && _rtManager.ColorOutputTex != null)
                {
                    _uiRenderer.DrawRect(Vector2.Zero, new Vector2(Window.FramebufferSize.X, Window.FramebufferSize.Y), Vector4.One, _rtManager.ColorOutputTex, new Vector2(0, 0), new Vector2(1, 1));
                }

                _font?.DrawString(_uiRenderer, "Hybrid Renderer Test", new Vector2(20, 20), 1.0f, Vector4.One);
                _font?.DrawString(_uiRenderer, "WASD to Move, RMB to Rotate", new Vector2(20, 50), 0.7f, new Vector4(0.8f, 0.8f, 0.8f, 1.0f));
                _font?.DrawString(_uiRenderer, $"Render Mode: Hybrid (Raster ECS) - Scale: {(_gameRenderer != null ? _gameRenderer.RenderScale : 1.0f)*100:F0}% - {(_gameRenderer != null ? _gameRenderer.Upscaling.ToString() : "None")}", new Vector2(20, 80), 0.7f, new Vector4(0.0f, 1.0f, 1.0f, 1.0f));

                _uiRenderer.End();
            }
        }

        public override void ResizeState(ResizeEventArgs e)
        {
            base.ResizeState(e);
            _uiRenderer?.Resize(Window.FramebufferSize.X, Window.FramebufferSize.Y);
            if (_cameraComp != null) _cameraComp.AspectRatio = (float)Window.FramebufferSize.X / Window.FramebufferSize.Y;
        }

        public override void DestroyState()
        {
            base.DestroyState();
            _gameRenderer?.Dispose();
            _rtManager?.Dispose();
            _uiRenderer?.Dispose();
        }
    }
}
