using Virtual3D.States;
using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.World;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;
using System;
using System.IO;
using OpenTK.Graphics.OpenGL4;

namespace VirtualEditor.States
{
    public class SGlobalIllum : State
    {
        private Draw2D? _uiRenderer;
        private GameGraph? _sceneGraph;
        private CameraComponent? _camera;
        private ImportedModel? _importedModel;
        
        private float _cameraPitch = 0.0f;
        private float _cameraYaw = 0.0f;

        private SSGIPostProcess? _ssgi;

        private const string ModelPath = "test/testgi.fbx";

        public override void InitState()
        {
            base.InitState();

            int fbW = Window.FramebufferSize.X;
            int fbH = Window.FramebufferSize.Y;

            _uiRenderer = new Draw2D(fbW, fbH);

            // 1. Initialize Renderer & Post-Processing
            Renderer.Initialize(fbW, fbH);
            
            _ssgi = new SSGIPostProcess
            {
                Enabled = true,
                Intensity = 8.0f,
                RayCount = 64,
            };
            Renderer.PostProcesses.Add(_ssgi);

            var tonemap = new TonemappingPostProcess();
            tonemap.Enabled = true;
            Renderer.PostProcesses.Add(tonemap);


            // 2. Setup Scene Graph
            _sceneGraph = new GameGraph();

            // 3. Setup Camera
            var camNode = new GraphNode { Name = "GI Test Camera" };
            camNode.LocalPosition = new Vector3(0, 2, 5);
            _camera = camNode.AddComponent<CameraComponent>();
            _camera.AspectRatio = (float)fbW / fbH;
            _sceneGraph.AddRoot(camNode);

            // 4. Load Test Model
            try
            {
                _importedModel = ResourceManager.LoadModel(ModelPath);
                if (_importedModel != null && _importedModel.RootNode != null)
                {
                    _sceneGraph.AddRoot(_importedModel.RootNode);
                    Console.WriteLine($"[SGlobalIllum] Successfully loaded GI test model: {ModelPath}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SGlobalIllum] Error loading GI test model: {ex.Message}");
            }

            // 5. Setup Lights
            CreateTestLights();

            // Initial Ambient/Environment settings for GI testing
            Renderer.AmbientColor = new Vector3(0.01f, 0.01f, 0.01f);
            Renderer.EnvironmentIntensity = 0.0f; 
        }

        private void CreateTestLights()
        {
            // Red Light (Primary)
            var redLightNode = new GraphNode { Name = "Red Light" };
            redLightNode.LocalPosition = new Vector3(-3, 14, 0);
            var redLight = redLightNode.AddComponent<GameLight3D>();
            redLight.Color = new Vector3(1.0f, 0.2f, 0.2f);
            redLight.Intensity = 15.0f;
            redLight.Range = 60.0f;
            redLight.CastShadows = true;
            _sceneGraph?.AddRoot(redLightNode);

            // Cyan Light (Secondary)
            var cyanLightNode = new GraphNode { Name = "Cyan Light" };
            cyanLightNode.LocalPosition = new Vector3(3, 13, 2);
            var cyanLight = cyanLightNode.AddComponent<GameLight3D>();
            cyanLight.Color = new Vector3(0.2f, 0.9f, 1.0f);
            cyanLight.Intensity = 15.0f;
            cyanLight.Range = 60.0f;
            cyanLight.CastShadows = true;
            _sceneGraph?.AddRoot(cyanLightNode);

            // Yellow Light
            var yellowLightNode = new GraphNode { Name = "Yellow Light" };
            yellowLightNode.LocalPosition = new Vector3(-6, 2, 2);
            var yellowLight = yellowLightNode.AddComponent<GameLight3D>();
            yellowLight.Color = new Vector3(1.0f, 1.0f, 0.2f);
            yellowLight.Intensity = 15.0f;
            yellowLight.Range = 40.0f;
            _sceneGraph?.AddRoot(yellowLightNode);

            // Magenta Light
            var magentaLightNode = new GraphNode { Name = "Magenta Light" };
            magentaLightNode.LocalPosition = new Vector3(6, 2, -2);
            var magentaLight = magentaLightNode.AddComponent<GameLight3D>();
            magentaLight.Color = new Vector3(1.0f, 0.2f, 1.0f);
            magentaLight.Intensity = 15.0f;
            magentaLight.Range = 40.0f;
            _sceneGraph?.AddRoot(magentaLightNode);
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);
            float dt = (float)args.Time;

            var kb = Window.KeyboardState;
            var ms = Window.MouseState;

            // Use RMB for Camera Look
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

                // WASD Fly-Camera Movement
                float moveSpeed = 8.0f;
                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftShift)) moveSpeed *= 2.5f;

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

            // G key to toggle SSGI
            if (Window.KeyboardState.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.G))
            {
                if (_ssgi != null)
                {
                    _ssgi.Enabled = !_ssgi.Enabled;
                    Console.WriteLine($"[SSGI] Toggled. Enabled: {_ssgi.Enabled}");
                }
            }
        }

        public override void RenderState(FrameEventArgs args)
        {
            if (_camera != null)
            {
                _camera.ApplyToRenderer();
            }

            if (_sceneGraph != null)
            {
                Renderer.RenderScene(_sceneGraph);
            }

            // Final Presentation to Screen
            if (_uiRenderer != null)
            {
                _uiRenderer.Begin(BlendMode.Solid);
                Renderer.Present(_uiRenderer, Vector2.Zero, new Vector2(Window.ClientSize.X, Window.ClientSize.Y));
                _uiRenderer.End();
            }
        }

        public override void ResizeState(ResizeEventArgs e)
        {
            base.ResizeState(e);
            Renderer.Resize(e.Width, e.Height);
            _uiRenderer?.Resize(e.Width, e.Height);
            if (_camera != null) _camera.AspectRatio = (float)e.Width / e.Height;
        }

        public override void DestroyState()
        {
            base.DestroyState();
            Renderer.Shutdown();
        }
    }
}
