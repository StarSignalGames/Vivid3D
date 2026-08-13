using Virtual3D.States;
using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.World;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;
using System;
using System.IO;
using OpenTK.Graphics.OpenGL4;
using Virtual3D.Vulkan;
using System.Collections.Generic;
using JoltPhysicsSharp;

namespace VirtualEditor.States
{
    public class SPhysicsTest1 : State
    {
        private Draw2D? _uiRenderer;
        private GameRenderer? _gameRenderer;
        
        private GameGraph? _sceneGraph;
        private CameraComponent? _camera;
        private ImportedModel? _levelModel;
        private List<ImportedModel> _actorModels = new List<ImportedModel>();
        private GraphNode? _lightNode;
        private float _cameraPitch = MathHelper.DegreesToRadians(-20);
        private float _cameraYaw = 0;
        private IBLTask? _iblTask;

        // Paths
        private const string LevelModelPath = @"c:\gameprojects\yproject\test\py1.fbx";
        private const string ActorModelPath = @"c:\gameprojects\yproject\test\py2.fbx";
        private const string ActorModelPath2 = @"c:\gameprojects\yproject\test\py3.fbx";
        private const string ProjectPath = @"c:\gameprojects\yproject";

        public override void InitState()
        {
            base.InitState();
            GameManager.ProjectPath = ProjectPath;

            int fbW = Window.FramebufferSize.X;
            int fbH = Window.FramebufferSize.Y;

            _uiRenderer = new Draw2D(fbW, fbH);

            // Initialize Vulkan RT Manager if not already done
            if (VulkanRTManager.Current == null)
            {
                var ctx = Virtual3D.Vulkan.VulkanEngine.Context;
                new VulkanRTManager(ctx, fbW, fbH);
                IBLProcessor.Init(ctx);
            }

            _gameRenderer = new GameRenderer();

            // 3D Rendering Initialization
            Renderer.Initialize(fbW, fbH);

            var mblur = new Virtual3D.World.CinematicMotionBlur();
            mblur.Enabled = true;
            mblur.ShutterAngle = 0.5f; // Cinematic standard
            mblur.SampleCount = 72;
            mblur.Strength = 20;
            mblur.DebugMode = CinematicMotionBlur.CMBlurDebugMode.Off;
         //   _gameRenderer.PostProcesses.Add(mblur);

            // Scene Graph Setup
            _sceneGraph = new GameGraph();
            
            // Camera
            var camNode = new GraphNode { Name = "Main Camera" };
            camNode.LocalPosition = new Vector3(0, 20, 30);
            float pitch = MathHelper.DegreesToRadians(-20);
            camNode.LocalRotation = Matrix4.CreateRotationX(pitch);
            _camera = camNode.AddComponent<CameraComponent>();
            _camera.AspectRatio = (float)fbW / fbH;
            
            // Sync orientation
            _cameraPitch = MathHelper.DegreesToRadians(-20);
            _cameraYaw = 0;
            camNode.LocalRotation = Matrix4.CreateRotationX(_cameraPitch) * Matrix4.CreateRotationY(_cameraYaw);

            _sceneGraph.AddRoot(camNode);

            // Add a 3D Light
            _lightNode = new GraphNode { Name = "Point Light" };
            _lightNode.LocalPosition = new Vector3(0, 20, 0); // Starting position
            var light = _lightNode.AddComponent<GameLight3D>();
            light.Color = new Vector3(1.0f, 0.95f, 0.85f);
            light.Intensity = 9.0f; 
            light.Range = 90.0f;
            light.EnableVolumetric =false;
            light.CastShadows = true;
            _sceneGraph.AddRoot(_lightNode);

            // Load level via Assimp
            try
            {
                _levelModel = ModelImporter.Load(LevelModelPath);
                _levelModel.RootNode.PhysicsType = PhysicsType.TriMesh;
                _levelModel.RootNode.IsStatic = true;
                _sceneGraph.AddRoot(_levelModel.RootNode);
                Console.WriteLine($"[SPhysicsTest1] Loaded level: {LevelModelPath}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SPhysicsTest1] Failed to load level: {ex.Message}");
            }

            // Load 5 actors randomly placed above the level
            var rand = new Random();
            for (int i = 0; i < 10; i++)
            {
                try
                {
                    string path = (rand.Next(2) == 0) ? ActorModelPath : ActorModelPath2;
                    var actorModel = ModelImporter.Load(path);
                    var actorRoot = actorModel.RootNode;
                    actorRoot.Name = $"Actor_{i}";
                    
                    float rx = (float)(rand.NextDouble() * 60.0 - 30.0);
                    float ry = (float)(rand.NextDouble() * 20 + 15.0);
                    float rz = (float)(rand.NextDouble() * 60.0 - 30.0);
                    actorRoot.LocalPosition = new Vector3(rx, ry, rz);

                    float rotX = (float)(rand.NextDouble() * MathHelper.TwoPi);
                    float rotY = (float)(rand.NextDouble() * MathHelper.TwoPi);
                    float rotZ = (float)(rand.NextDouble() * MathHelper.TwoPi);
                    actorRoot.LocalRotation = Matrix4.CreateRotationX(rotX) * Matrix4.CreateRotationY(rotY) * Matrix4.CreateRotationZ(rotZ);

                    actorRoot.PhysicsType = PhysicsType.Convex;
                    actorRoot.IsStatic = false;

                    _sceneGraph.AddRoot(actorRoot);
                    _actorModels.Add(actorModel);
                    Console.WriteLine($"[SPhysicsTest1] Loaded actor {i} at {actorRoot.LocalPosition}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[SPhysicsTest1] Failed to load actor {i}: {ex.Message}");
                }
            }

            // IBL Lighting Setup - Initial defaults
            Renderer.AmbientColor = new Vector3(0.02f, 0.02f, 0.02f);
            Renderer.EnvironmentIntensity = 0.0f; 

            string hdrPath = Path.Combine(GameManager.ProjectPath, @"test\test.hdr");
            if (File.Exists(hdrPath))
            {
                _iblTask = IBLProcessor.CreateTask(hdrPath);
            }

            // Bake scene to ECS
            _gameRenderer.Bake(_sceneGraph);

            // Play deferred until Spacebar is pressed
            // _sceneGraph.Play();

            // Wait for textures to finish background loading
            VulkanRTManager.Current?.WaitForTexturesECS(_gameRenderer.World);
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);
            
            float dt = (float)args.Time;

            var kb = Window.KeyboardState;
            var ms = Window.MouseState;

            if (_camera?.Owner is GraphNode camNode)
            {
                // 1) Mouse Rotation (RMB)
                if (ms.IsButtonDown(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Right))
                {
                    float sensitivity = 0.002f;
                    _cameraYaw -= ms.Delta.X * sensitivity;
                    _cameraPitch -= ms.Delta.Y * sensitivity;
                    _cameraPitch = MathHelper.Clamp(_cameraPitch, -MathHelper.PiOver2 + 0.1f, MathHelper.PiOver2 - 0.1f);
                    
                    camNode.LocalRotation = Matrix4.CreateRotationX(_cameraPitch) * Matrix4.CreateRotationY(_cameraYaw);
                }

                // 2) WASD Movement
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

                // 3) Play Scene (Space)
                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Space))
                {
                    if (_sceneGraph != null && _sceneGraph.State != Virtual3D.World.GraphState.Playing)
                    {
                        _sceneGraph.Play();
                        Console.WriteLine("[SPhysicsTest1] Spacebar pressed: Starting physics simulation.");
                    }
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
                    Renderer.EnvironmentIntensity = 1.0f;
                    Console.WriteLine("[SPhysicsTest1] IBL Task Completed Successfully.");
                }
            }

            _gameRenderer?.Update(dt);
            _sceneGraph?.Update(dt);
            _sceneGraph?.UpdateAnimationMatrices();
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
                    
                    // Present the Vulkan Frame via Draw2D
                    _uiRenderer.DrawRect(Vector2.Zero, new Vector2(Window.FramebufferSize.X, Window.FramebufferSize.Y), Vector4.One, rt.ColorOutputTex, new Vector2(0, 0), new Vector2(1, 1));
                }
                else
                {
                    Renderer.Present(_uiRenderer, Vector2.Zero, new Vector2(Window.ClientSize.X, Window.ClientSize.Y));
                }

                _uiRenderer.End();
            }
        }

        public override void ResizeState(ResizeEventArgs e)
        {
            base.ResizeState(e);
            GameManager.ScreenSize = new Vector2(e.Width, e.Height);
            
            int fbW = Window.FramebufferSize.X;
            int fbH = Window.FramebufferSize.Y;
            
            _uiRenderer?.Resize(fbW, fbH);
            Renderer.Resize(fbW, fbH);
            
            if (_camera != null)
            {
                _camera.AspectRatio = (float)fbW / fbH;
            }
        }

        public override void DestroyState()
        {
            _levelModel?.Dispose();
            foreach (var actor in _actorModels)
            {
                actor.Dispose();
            }
            _gameRenderer?.Dispose();
            base.DestroyState();
        }
    }
}
