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

namespace VirtualEditor.States
{
    public class S3DEngineTest : State
    {
        private Draw2D? _uiRenderer;
        private GameRenderer? _gameRenderer;
        private Tex2D? _hdrEnvMap;
        
        private GameGraph? _sceneGraph;
        private GraphNode? _modelNode;
        private CameraComponent? _camera;
        private ImportedModel? _importedModel;
        private GraphNode? _lightNode;
        private float _cameraPitch = MathHelper.DegreesToRadians(-20);
        private float _cameraYaw = 0;
        private IBLTask? _iblTask;
        private float _totalTime = 0.0f;

        // Paths
        private const string TestModelPath = @"c:\gameprojects\yproject\test\test1.fbx";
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

            // Start from scratch: Cinematic Motion Blur based on McGuire 2012
            var mblur = new Virtual3D.World.CinematicMotionBlur();
            mblur.Enabled = true;
            mblur.ShutterAngle = 0.5f; // Cinematic standard
            mblur.SampleCount = 72;
            mblur.Strength = 50;
            mblur.DebugMode = CinematicMotionBlur.CMBlurDebugMode.Off;
         _gameRenderer.InstancePostProcesses.Add(mblur);


            /*
            // var dof = new DepthOfFieldPostProcess();e
            var dof = new CinematicDepthOfField();
            dof.FocusPoint = 6.0f;
            dof.FocusRange = 12.0f;
            dof.Enabled = true;


            //dof.DebugMode = CDOFDebugMode.ShowDepth;





            //Renderer.PostProcesses.Add(dof);


            var tonemap = new TonemappingPostProcess();
            tonemap.Enabled = true;
            Renderer.PostProcesses.Add(tonemap);
            */


            // Scene Graph Setup
            _sceneGraph = new GameGraph();
            
            // Camera
            var camNode = new GraphNode { Name = "Main Camera" };
            camNode.LocalPosition = new Vector3(0, 1, 4);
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
            _lightNode.LocalPosition = new Vector3(15, 5, 0); // Starting position
            var light = _lightNode.AddComponent<GameLight3D>();
            light.Color = new Vector3(1.0f, 0.95f, 0.85f);
            light.Intensity = 9.0f; 
            light.Range = 90.0f;
            light.EnableVolumetric = false;
            light.CastShadows = false;
            _sceneGraph.AddRoot(_lightNode);


            // Load model via Assimp
            try
            {
                _importedModel = ModelImporter.Load(TestModelPath);
                _modelNode = _importedModel.RootNode;
                _sceneGraph.AddRoot(_modelNode);
                Console.WriteLine($"[S3DEngineTest] Loaded model: {TestModelPath} ({_importedModel.Meshes.Count} meshes, {_importedModel.Materials.Count} materials)");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[S3DEngineTest] Failed to load model: {ex.Message}");
                
                // Fallback: create a simple cube
                var material = new MaterialPBR { AlbedoColor = Vector4.One, Roughness = 0.5f, Metallic = 0.0f };
                var cubeMesh = CreateFallbackCube();
                
                _modelNode = new GraphNode { Name = "Fallback Cube" };
                var meshComp = _modelNode.AddComponent<StaticMeshComponent>();
                meshComp.Mesh = cubeMesh;
                meshComp.Material = material;
                _sceneGraph.AddRoot(_modelNode);
            }

            // IBL Lighting Setup - Initial defaults
            Renderer.AmbientColor = new Vector3(0.02f, 0.02f, 0.02f);
            Renderer.EnvironmentIntensity = 0.0f; 

            string hdrPath = Path.Combine(GameManager.ProjectPath, @"test\test.hdr");
            if (File.Exists(hdrPath))
            {
                _iblTask = IBLProcessor.CreateTask(hdrPath);
            }

            // Add some moving test objects to verify motion blur
            CreateMovingCubes();

            // Bake scene to ECS
            _gameRenderer.Bake(_sceneGraph);

            // Wait for textures to finish background loading
            VulkanRTManager.Current?.WaitForTexturesECS(_gameRenderer.World);
        }

        private void CreateMovingCubes()
        {
            var mat = new MaterialPBR { AlbedoColor = new Vector4(1, 0, 0, 1), Roughness = 0.3f, Metallic = 0.0f };
            var mesh = CreateFallbackCube();

            for (int i = 0; i < 3; i++)
            {
                var node = new GraphNode { Name = $"Moving Cube {i}" };
                node.LocalPosition = new Vector3(-5 + i * 5, 2, -5);
                var comp = node.AddComponent<StaticMeshComponent>();
                comp.Mesh = mesh;
                comp.Material = mat;
                _sceneGraph?.AddRoot(node);
            }
        }

        private Mesh CreateFallbackCube()
        {
            float s = 0.5f;
            Vertex[] vertices = new Vertex[]
            {
                // Front
                new Vertex(new Vector3(-s, -s,  s), new Vector3(0, 0, 1), new Vector2(0,0), Vector3.UnitX, new Vector4(1,0,0,1)),
                new Vertex(new Vector3( s, -s,  s), new Vector3(0, 0, 1), new Vector2(1,0), Vector3.UnitX, new Vector4(0,1,0,1)),
                new Vertex(new Vector3( s,  s,  s), new Vector3(0, 0, 1), new Vector2(1,1), Vector3.UnitX, new Vector4(0,0,1,1)),
                new Vertex(new Vector3(-s,  s,  s), new Vector3(0, 0, 1), new Vector2(0,1), Vector3.UnitX, new Vector4(1,1,0,1)),
                // Back
                new Vertex(new Vector3(-s, -s, -s), new Vector3(0, 0, -1), new Vector2(1,0), -Vector3.UnitX, new Vector4(1,0,1,1)),
                new Vertex(new Vector3( s, -s, -s), new Vector3(0, 0, -1), new Vector2(0,0), -Vector3.UnitX, new Vector4(0,1,1,1)),
                new Vertex(new Vector3( s,  s, -s), new Vector3(0, 0, -1), new Vector2(0,1), -Vector3.UnitX, new Vector4(1,1,1,1)),
                new Vertex(new Vector3(-s,  s, -s), new Vector3(0, 0, -1), new Vector2(1,1), -Vector3.UnitX, new Vector4(0,0,0,1)),
                // Top
                new Vertex(new Vector3(-s,  s,  s), new Vector3(0, 1, 0), new Vector2(0,0), Vector3.UnitX, new Vector4(0.8f,0.8f,0.8f,1)),
                new Vertex(new Vector3( s,  s,  s), new Vector3(0, 1, 0), new Vector2(1,0), Vector3.UnitX, new Vector4(0.8f,0.8f,0.8f,1)),
                new Vertex(new Vector3( s,  s, -s), new Vector3(0, 1, 0), new Vector2(1,1), Vector3.UnitX, new Vector4(0.8f,0.8f,0.8f,1)),
                new Vertex(new Vector3(-s,  s, -s), new Vector3(0, 1, 0), new Vector2(0,1), Vector3.UnitX, new Vector4(0.8f,0.8f,0.8f,1)),
                // Bottom
                new Vertex(new Vector3(-s, -s,  s), new Vector3(0, -1, 0), new Vector2(0,1), Vector3.UnitX, new Vector4(0.5f,0.5f,0.5f,1)),
                new Vertex(new Vector3( s, -s,  s), new Vector3(0, -1, 0), new Vector2(1,1), Vector3.UnitX, new Vector4(0.5f,0.5f,0.5f,1)),
                new Vertex(new Vector3( s, -s, -s), new Vector3(0, -1, 0), new Vector2(1,0), Vector3.UnitX, new Vector4(0.5f,0.5f,0.5f,1)),
                new Vertex(new Vector3(-s, -s, -s), new Vector3(0, -1, 0), new Vector2(0,0), Vector3.UnitX, new Vector4(0.5f,0.5f,0.5f,1)),
                // Left
                new Vertex(new Vector3(-s, -s, -s), new Vector3(-1, 0, 0), new Vector2(0,0), Vector3.UnitZ, new Vector4(0.6f,0.6f,0.9f,1)),
                new Vertex(new Vector3(-s, -s,  s), new Vector3(-1, 0, 0), new Vector2(1,0), Vector3.UnitZ, new Vector4(0.6f,0.6f,0.9f,1)),
                new Vertex(new Vector3(-s,  s,  s), new Vector3(-1, 0, 0), new Vector2(1,1), Vector3.UnitZ, new Vector4(0.6f,0.6f,0.9f,1)),
                new Vertex(new Vector3(-s,  s, -s), new Vector3(-1, 0, 0), new Vector2(0,1), Vector3.UnitZ, new Vector4(0.6f,0.6f,0.9f,1)),
                // Right
                new Vertex(new Vector3( s, -s, -s), new Vector3(1, 0, 0), new Vector2(0,0), -Vector3.UnitZ, new Vector4(0.9f,0.6f,0.6f,1)),
                new Vertex(new Vector3( s, -s,  s), new Vector3(1, 0, 0), new Vector2(1,0), -Vector3.UnitZ, new Vector4(0.9f,0.6f,0.6f,1)),
                new Vertex(new Vector3( s,  s,  s), new Vector3(1, 0, 0), new Vector2(1,1), -Vector3.UnitZ, new Vector4(0.9f,0.6f,0.6f,1)),
                new Vertex(new Vector3( s,  s, -s), new Vector3(1, 0, 0), new Vector2(0,1), -Vector3.UnitZ, new Vector4(0.9f,0.6f,0.6f,1)),
            };

            uint[] indices = new uint[]
            {
                0, 1, 2,  0, 2, 3,
                4, 6, 5,  4, 7, 6,
                8, 9, 10,  8, 10, 11,
                12, 14, 13, 12, 15, 14,
                16, 17, 18, 16, 18, 19,
                20, 22, 21, 20, 23, 22
            };

            return new Mesh(vertices, indices);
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

                // 3) Snap Light to Camera (Space)
                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Space))
                {
                    if (_lightNode != null)
                    {
                        _lightNode.LocalPosition = camNode.LocalPosition;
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
                    Console.WriteLine("[S3DEngineTest] IBL Task Completed Successfully.");
                }
            }

            _totalTime += dt;

            // Animate technical test cubes
            if (_sceneGraph != null)
            {
                foreach (var root in _sceneGraph.Roots)
                {
                    if (root.Name.StartsWith("Moving Cube"))
                    {
                        int id = int.Parse(root.Name.Substring(root.Name.Length - 1));
                        float speed = 1.0f * (id + 1);
                        float range = 10.0f;
                        float baseX = -5 + id * 5;
                        root.LocalPosition = new Vector3(baseX + (float)Math.Sin(_totalTime * speed) * range, 2, -5);
                        root.LocalRotation *= Matrix4.CreateRotationY(dt * speed);
                    }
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
            _hdrEnvMap?.Dispose();
            _importedModel?.Dispose();
            _gameRenderer?.Dispose();
            base.DestroyState();
        }
    }
}
