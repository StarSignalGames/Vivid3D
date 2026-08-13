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
    public class SAnimationRTTest1 : State
    {
        private Draw2D? _uiRenderer;
        private GameGraph? _sceneGraph;
        private CameraComponent? _camera;
        private GameRenderer? _gameRenderer;
        private VulkanTexture? _cachedRTTexture;

        private ImportedModel? _actorModel;
        private ImportedModel? _floorModel;
        private GraphNode? _lightNode;
        private float _cameraPitch = MathHelper.DegreesToRadians(-20);
        private float _cameraYaw = 0;
        private IBLTask? _iblTask;

        // Paths
        private const string ActorModelPath = @"c:\gameprojects\yproject\test\actor.fbx";
        private const string FloorModelPath = @"c:\gameprojects\yproject\test\floor.fbx";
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

            // Add tonemapping as default to handle HDR -> SDR conversion
          //  var tonemap = new TonemappingPostProcess();
           // tonemap.Enabled = true;
           // Renderer.PostProcesses.Add(tonemap);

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

            // Add a 3D Light 1 (Warm white) - From the Left
            _lightNode = new GraphNode { Name = "Point Light 1" };
            _lightNode.LocalPosition = new Vector3(-10, 12, 5); 
            var light1 = _lightNode.AddComponent<GameLight3D>();
            light1.Color = new Vector3(0.75f, 0.55f, 0.45f);
            light1.Intensity = 12.0f; 
            light1.Range = 25.0f; 
            light1.CastShadows = true; 
            _sceneGraph.AddRoot(_lightNode);


            // Add Light 2 (Cool blue) - From the Right
            var lightNode2 = new GraphNode { Name = "Point Light 2" };
            lightNode2.LocalPosition = new Vector3(0, 8, 5);
            var light2 = lightNode2.AddComponent<GameLight3D>();
            light2.Color = new Vector3(0.45f, 0.75f, 0.75f);
            light2.Intensity = 100.0f;
            light2.Range = 100.0f;
            light2.CastShadows = true;
           // _sceneGraph.AddRoot(lightNode2);

            // Add Light 3 (Soft pink) - From Behind/Back
            var lightNode3 = new GraphNode { Name = "Point Light 3" };
            lightNode3.LocalPosition = new Vector3(0, 15, -10);
            var light3 = lightNode3.AddComponent<GameLight3D>();
            light3.Color = new Vector3(0.45f, 0.45f, 0.45f);
            light3.Intensity = 45.0f;
            light3.Range = 415.0f;
            light3.CastShadows = true;


            //_sceneGraph.AddRoot(lightNode3);

            _floorModel = ResourceManager.LoadModel(FloorModelPath);
            if (_floorModel != null)
            {
                SetRenderKindRecursive(_floorModel.RootNode, RenderKind.Rasterizer);
                _sceneGraph.AddRoot(_floorModel.RootNode);
            }

            _actorModel = ResourceManager.LoadModel(ActorModelPath);
            if (_actorModel != null)
            {
                SetRenderKindRecursive(_actorModel.RootNode, RenderKind.Rasterizer);
                _sceneGraph.AddRoot(_actorModel.RootNode);

                // Trigger animation immediately for testing
             //   _actorModel.RootNode.PlayAnimation(_actorModel.Animations.Count > 0 ? _actorModel.Animations[0].Name : "");
            }
            // IBL Lighting Setup - Initial defaults
            Renderer.AmbientColor = new Vector3(0.05f, 0.05f, 0.05f);
            Renderer.EnvironmentIntensity = 0.00f;

            string hdrPath = Path.Combine(GameManager.ProjectPath, @"test\test3.hdr");
            if (File.Exists(hdrPath))    
            {
                _iblTask = IBLProcessor.CreateTask(hdrPath);
            }

            // Bake scene to ECS
            _gameRenderer.Bake(_sceneGraph);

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

            _gameRenderer?.Update(dt);

            if (_iblTask != null && _iblTask.State != IBLState.Finished)
            {
                if (IBLProcessor.Update(_iblTask))
                {
                    Renderer.EnvironmentMap = _iblTask.EnvMap;
                    Renderer.IrradianceMap = _iblTask.IrradianceMap;
                    Renderer.PrefilterMap = _iblTask.PrefilterMap;
                    Renderer.BrdfLUT = _iblTask.BrdfLUT;
                    Renderer.EnvironmentIntensity = 0.25f;
                    Console.WriteLine("[SAnimationRTTest1] IBL Task Completed Successfully.");
                }
            }

            //_sceneGraph?.Update(dt);
            _sceneGraph?.UpdateAnimationMatrices(); 
            
            // _gameRenderer handles culling internally
        }

        private void SetRenderKindRecursive(GraphNode node, RenderKind kind)
        {
            node.RenderKind = kind;
            foreach (var child in node.Children)
            {
                if (child is GraphNode gn) SetRenderKindRecursive(gn, kind);
            }
        }

        public override void RenderState(FrameEventArgs args)
        {
            base.RenderState(args);
            
            // Increment frame count for temporal effects and logic
            // Since we aren't calling Renderer.RenderScene, we must do this manually
            // Use a local copy or static property access if possible
            // Renderer.FrameCount is read-only but we can potentially use a hack or just accept it's for logic here
            // Actually, let's just ensure we set up the renderer state correctly.
            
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
            _gameRenderer?.Dispose();
            base.DestroyState();
        }
    }
}
