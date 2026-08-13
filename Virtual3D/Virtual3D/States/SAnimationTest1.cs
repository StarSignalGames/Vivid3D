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
    public class SAnimationTest1 : State
    {
        private Draw2D? _uiRenderer;
        private GameGraph? _sceneGraph;
        private CameraComponent? _camera;
        private ImportedModel? _actorModel;
        private ImportedModel? _floorModel;
        private GraphNode? _lightNode;
        private float _cameraPitch = MathHelper.DegreesToRadians(-20);
        private float _cameraYaw = 0;
        private IBLTask? _iblTask;

        // Paths
        private const string ActorModelPath = @"c:\gameprojects\yproject\test\actor1.fbx";
        private const string FloorModelPath = @"c:\gameprojects\yproject\test\floor.fbx";
        private const string ProjectPath = @"c:\gameprojects\yproject";

        public override void InitState()
        {
            base.InitState();
            GameManager.ProjectPath = ProjectPath;

            int fbW = Window.FramebufferSize.X;
            int fbH = Window.FramebufferSize.Y;

            _uiRenderer = new Draw2D(fbW, fbH);

            // 3D Rendering Initialization
            Renderer.Initialize(fbW, fbH);

            // Add tonemapping as default to handle HDR -> SDR conversion
            var tonemap = new TonemappingPostProcess();
            tonemap.Enabled = true;
            Renderer.PostProcesses.Add(tonemap);

            // Scene Graph Setup
            _sceneGraph = new GameGraph();
            
            // Camera
            var camNode = new GraphNode { Name = "Main Camera" };
            camNode.LocalPosition = new Vector3(0, 5, 10); // Higher and further for the actor
            _camera = camNode.AddComponent<CameraComponent>();
            _camera.AspectRatio = (float)fbW / fbH;
            
            _cameraPitch = MathHelper.DegreesToRadians(-20);
            _cameraYaw = 0;
            camNode.LocalRotation = Matrix4.CreateRotationX(_cameraPitch) * Matrix4.CreateRotationY(_cameraYaw);

            _sceneGraph.AddRoot(camNode);

            // Add a 3D Light
            _lightNode = new GraphNode { Name = "Point Light" };
            _lightNode.LocalPosition = new Vector3(10, 10, 10); 
            var light = _lightNode.AddComponent<GameLight3D>();
            light.Color = new Vector3(1.0f, 0.95f, 0.85f);
            light.Intensity = 50.0f; 
            light.Range = 100.0f; 
            light.CastShadows = true; 
            _sceneGraph.AddRoot(_lightNode);

            // Load floor model
            _floorModel = ResourceManager.LoadModel(FloorModelPath);
            if (_floorModel != null) _sceneGraph.AddRoot(_floorModel.RootNode);

            // Load skeletal actor model
            _actorModel = ResourceManager.LoadModel(ActorModelPath);
            if (_actorModel != null)
            {
                _sceneGraph.AddRoot(_actorModel.RootNode);
                // Trigger animation immediately for testing
                _actorModel.RootNode.PlayAnimation(_actorModel.Animations.Count > 0 ? _actorModel.Animations[0].Name : "");
            }
            // IBL Lighting Setup - Initial defaults
            Renderer.AmbientColor = new Vector3(0.05f, 0.05f, 0.05f);
            Renderer.EnvironmentIntensity = 0.00f;

            string hdrPath = Path.Combine(GameManager.ProjectPath, @"test\test.hdr");
            if (File.Exists(hdrPath))
            {
                _iblTask = IBLProcessor.CreateTask(hdrPath);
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
                    float sensitivity = 0.002f;
                    _cameraYaw -= ms.Delta.X * sensitivity;
                    _cameraPitch -= ms.Delta.Y * sensitivity;
                    _cameraPitch = MathHelper.Clamp(_cameraPitch, -MathHelper.PiOver2 + 0.1f, MathHelper.PiOver2 - 0.1f);
                    camNode.LocalRotation = Matrix4.CreateRotationX(_cameraPitch) * Matrix4.CreateRotationY(_cameraYaw);
                }

                float moveSpeed = 10.0f;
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

            if (_iblTask != null && _iblTask.State != IBLState.Finished)
            {
                if (IBLProcessor.Update(_iblTask))
                {
                    Renderer.EnvironmentMap = _iblTask.EnvMap;
                    Renderer.IrradianceMap = _iblTask.IrradianceMap;
                    Renderer.PrefilterMap = _iblTask.PrefilterMap;
                    Renderer.BrdfLUT = _iblTask.BrdfLUT;
                    Renderer.EnvironmentIntensity = 0.25f;
                    Console.WriteLine("[SAnimationTest1] IBL Task Completed Successfully.");
                }
            }

            _sceneGraph?.Update(dt);
        }

        public override void RenderState(FrameEventArgs args)
        {
            base.RenderState(args);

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
            int fbW = Window.FramebufferSize.X;
            int fbH = Window.FramebufferSize.Y;
            
            _uiRenderer?.Resize(fbW, fbH);
            Renderer.Resize(fbW, fbH);
            if (_camera != null) _camera.AspectRatio = (float)fbW / fbH;
        }

        public override void DestroyState()
        {
            _actorModel?.Dispose();
            _floorModel?.Dispose();
            base.DestroyState();
        }
    }
}
