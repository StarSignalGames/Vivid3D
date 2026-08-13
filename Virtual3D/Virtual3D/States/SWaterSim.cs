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
    public class SWaterSim : State
    {
        private Draw2D? _uiRenderer;
        
        private GameGraph? _sceneGraph;
        private CameraComponent? _camera;
        private GraphNode? _lightNode;
        private float _cameraPitch = MathHelper.DegreesToRadians(-20);
        private float _cameraYaw = 0;
        private float _totalTime = 0.0f;
        private IBLTask? _iblTask;
        private WaterComponent? _waterComp;

        private const string ProjectPath = @"c:\GameProjects\YProject";

        public override void InitState()
        {
            base.InitState();
            GameManager.ProjectPath = ProjectPath;

            int fbW = Window.FramebufferSize.X;
            int fbH = Window.FramebufferSize.Y;

            _uiRenderer = new Draw2D(fbW, fbH);

            // 3D Rendering Initialization
            Renderer.Initialize(fbW, fbH);

            // Post-processing setup
            var tonemap = new TonemappingPostProcess();
            tonemap.Enabled = true;
           // Renderer.PostProcesses.Add(tonemap);

            // Scene Graph Setup
            _sceneGraph = new GameGraph();
            
            // Camera
            var camNode = new GraphNode { Name = "Water Sim Camera" };
            camNode.LocalPosition = new Vector3(0, 10, 20);
            _cameraPitch = MathHelper.DegreesToRadians(-30);
            _cameraYaw = 0;
            camNode.LocalRotation = Matrix4.CreateRotationX(_cameraPitch) * Matrix4.CreateRotationY(_cameraYaw);
            
            _camera = camNode.AddComponent<CameraComponent>();
            _camera.AspectRatio = (float)fbW / fbH;
            
            _sceneGraph.AddRoot(camNode);

            // Light (Sun)
            _lightNode = new GraphNode { Name = "Sun" };
            _lightNode.LocalPosition = new Vector3(20, 50, 20);
            var light = _lightNode.AddComponent<GameLight3D>();
            light.Color = new Vector3(1.0f, 0.98f, 0.95f);
            light.Intensity = 15;
            light.Range = 100.0f; 
            light.CastShadows = true; 
            _sceneGraph.AddRoot(_lightNode);

            // --- Water System Setup ---
            var waterNode = new GraphNode { Name = "Water Surface" };
            _waterComp = waterNode.AddComponent<WaterComponent>();
            _waterComp.Width = 100.0f;
            _waterComp.Depth = 100.0f;
            _waterComp.Subdivisions = 256; 
            _waterComp.RegenerateMesh();

            // Load Normal Map
            string normalPath = Path.Combine(GameManager.ProjectPath, @"assets\textures\WaterNormals.png");
            if (File.Exists(normalPath))
            {
                var normalMap = TextureImporter.LoadTexture(normalPath);
                if (_waterComp.Material != null)
                {
                    _waterComp.Material.NormalMap = normalMap;
                    _waterComp.Material.Tiling1 = new Vector2(40, 40); 
                    _waterComp.Material.Tiling2 = new Vector2(30, 30);
                    _waterComp.Material.Speed1 = new Vector2(0.05f, 0.04f); 
                    _waterComp.Material.Speed2 = new Vector2(-0.035f, -0.025f);
                    _waterComp.Material.AlbedoColor = new Vector4(0.0f, 0.5f, 0.7f, 1.0f);
                    _waterComp.Material.Roughness = 0.05f; 
                    _waterComp.Material.Metallic = 1.0f;
                    _waterComp.Material.AbsorptionColor = new Vector3(0.1f, 0.3f, 0.4f);
                    _waterComp.Material.RefractionStrength = 0.015f;
                    _waterComp.Material.DepthFade = 0.4f;
                    
                    Renderer.EnvironmentIntensity = 1.0f; 
                    Renderer.AmbientColor = new Vector3(0.02f, 0.04f, 0.06f);
                }
            }


            // --- Head Models Setup (Original Logic) ---
            string headPath = Path.Combine(GameManager.ProjectPath, @"test\head2.fbx");
            if (File.Exists(headPath))
            {
                var headNode = new GraphNode { Name = "Head Model" };
                headNode.LocalPosition = new Vector3(0, 5, 0); 
                headNode.LocalScale = new Vector3(0.1f);
                var modelInst = headNode.AddComponent<SkeletalMeshComponent>();
                var model = ResourceManager.LoadModel(headPath);
                if (model != null && model.Meshes.Count > 0)
                {
                    modelInst.Mesh = model.Meshes[0];
                    modelInst.Material = new MaterialPBR(); 
                }
                _sceneGraph.AddRoot(headNode);

                // Multiple instances testing shadows
                for (int i = 0; i < 1; i++)
                {
                    // Using direct ModelImporter.Load instead of ResourceManager to get a unique hierarchy for each instance
                    // This ensures correct skeletal animation synchronization for independent heads.
                    var subModel = ModelImporter.Load(headPath);
                    if (subModel != null && subModel.RootNode != null)
                    {
                        var headRoot = subModel.RootNode;
                        _sceneGraph.AddRoot(headRoot);
                        headRoot.LocalPosition = new Vector3(-10 + i * 16, 12, 0);
                    }
                }
            }

            _sceneGraph.AddRoot(waterNode);

            // IBL / HDR
            Renderer.AmbientColor = new Vector3(0.05f, 0.07f, 0.1f);
            Renderer.EnvironmentIntensity = 0.0f; 
            string hdrPath = Path.Combine(GameManager.ProjectPath, @"test\test.hdr");
            if (File.Exists(hdrPath))
            {
                _iblTask = IBLProcessor.CreateTask(hdrPath);
            }

            Console.WriteLine("[SWaterSim] Initialized Water Simulation State with PBR system.");
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);
            
            float dt = (float)args.Time;
            _totalTime += dt;

            // Handle IBL
            if (_iblTask != null && _iblTask.State != IBLState.Finished)
            {
                if (IBLProcessor.Update(_iblTask))
                {
                    Renderer.EnvironmentMap = _iblTask.EnvMap;
                    Renderer.IrradianceMap = _iblTask.IrradianceMap;
                    Renderer.PrefilterMap = _iblTask.PrefilterMap;
                    Renderer.BrdfLUT = _iblTask.BrdfLUT;
                    Renderer.EnvironmentIntensity = 0.5f;
                    Console.WriteLine("[SWaterSim] HDR Environment Loaded.");
                }
            }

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

                if (kb.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Space))
                {
                    if (_lightNode != null)
                    {
                        _lightNode.LocalPosition = camNode.LocalPosition;
                    }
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

            if (_uiRenderer != null)
            {
                _uiRenderer.Begin(BlendMode.Solid);
                Renderer.Present(_uiRenderer, Vector2.Zero, new Vector2(Window.FramebufferSize.X, Window.FramebufferSize.Y));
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
            base.DestroyState();
        }
    }
}
