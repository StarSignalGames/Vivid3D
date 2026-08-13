using Virtual3D.States;
using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.World;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;
using System;
using System.IO;

namespace VirtualEditor.States
{
    public class SPickTest : State
    {
        private Draw2D? _uiRenderer;
        private GameGraph? _sceneGraph;
        private CameraComponent? _camera;
        private ImportedModel? _head1;
        private ImportedModel? _head2;
        private ImportedModel? _head3;
        private GraphNode? _lightNode;
        private GraphNode? _selectedNode;
        private float _cameraPitch = MathHelper.DegreesToRadians(-20);
        private float _cameraYaw = 0;
        private float _totalTime = 0.0f;

        private const string ModelPath = @"c:\GameProjects\YProject\test\head3.fbx";
        private const string ProjectPath = @"c:\GameProjects\YProject";

        public override void InitState()
        {
            base.InitState();
            GameManager.ProjectPath = ProjectPath;

            int fbW = Window.FramebufferSize.X;
            int fbH = Window.FramebufferSize.Y;

            _uiRenderer = new Draw2D(fbW, fbH);
            Renderer.Initialize(fbW, fbH);

            // Basic Postprocessing
            var tonemap = new TonemappingPostProcess { Enabled = true };
            Renderer.PostProcesses.Add(tonemap);

            _sceneGraph = new GameGraph();
            _sceneGraph.PickingMode = PickingType.GPU;

            // Camera setup
            var camNode = new GraphNode { Name = "Main Camera" };
            camNode.LocalPosition = new Vector3(0, 2, 8);
            _camera = camNode.AddComponent<CameraComponent>();
            _camera.AspectRatio = (float)fbW / fbH;
            
            _cameraPitch = MathHelper.DegreesToRadians(-15);
            _cameraYaw = 0;
            camNode.LocalRotation = Matrix4.CreateRotationX(_cameraPitch) * Matrix4.CreateRotationY(_cameraYaw);
            _sceneGraph.AddRoot(camNode);

            // Light source
            _lightNode = new GraphNode { Name = "Main Light" };
            _lightNode.LocalPosition = new Vector3(5, 10, 5);
            var light = _lightNode.AddComponent<GameLight3D>();
            light.Color = new Vector3(1.0f, 1.0f, 1.0f);
            light.Intensity = 40.0f;
            light.Range = 100.0f;
            light.CastShadows = true;
            _sceneGraph.AddRoot(_lightNode);

            // Load three heads and place them along X axis
            try
            {
                // Loading three separate instances to ensure they have their own nodes
                _head1 = ResourceManager.LoadModel(ModelPath);
                if (_head1 != null)
                {
                    _head1.RootNode.LocalPosition = new Vector3(-4, 0, 0);
                    _sceneGraph.AddRoot(_head1.RootNode);
                }

                /*
                _head2 = ResourceManager.LoadModel(ModelPath);
                if (_head2 != null)
                {
                    _head2.RootNode.LocalPosition = new Vector3(0, 0, 0);
                    _sceneGraph.AddRoot(_head2.RootNode);
                }

                _head3 = ResourceManager.LoadModel(ModelPath);
                if (_head3 != null)
                {
                    _head3.RootNode.LocalPosition = new Vector3(4, 0, 0);
                    _sceneGraph.AddRoot(_head3.RootNode);
                }
                */
                Console.WriteLine($"[SPickTest] Loaded {ModelPath} three times.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SPickTest] Error loading model: {ex.Message}");
            }

            Renderer.AmbientColor = new Vector3(0.05f, 0.05f, 0.05f);
            Renderer.EnvironmentIntensity = 0.0f;
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);
            float dt = (float)args.Time;
            _totalTime += dt;

            var kb = Window.KeyboardState;
            var ms = Window.MouseState;

            if (_camera?.Owner is GraphNode camNode)
            {
                // Mouse Rotation (RMB)
                if (ms.IsButtonDown(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Right))
                {
                    float sensitivity = 0.002f;
                    _cameraYaw -= ms.Delta.X * sensitivity;
                    _cameraPitch -= ms.Delta.Y * sensitivity;
                    _cameraPitch = MathHelper.Clamp(_cameraPitch, -MathHelper.PiOver2 + 0.1f, MathHelper.PiOver2 - 0.1f);
                    camNode.LocalRotation = Matrix4.CreateRotationX(_cameraPitch) * Matrix4.CreateRotationY(_cameraYaw);
                }

                // WASD Movement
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

            // Optional: Subtle rotation of the heads to make it feel alive
    //        if (_head1 != null) _head1.RootNode.LocalRotation = Matrix4.CreateRotationY(_totalTime * 0.5f);
  //          if (_head2 != null) _head2.RootNode.LocalRotation = Matrix4.CreateRotationY(_totalTime * 0.6f);
//            if (_head3 != null) _head3.RootNode.LocalRotation = Matrix4.CreateRotationY(_totalTime * 0.7f);

            // Mouse Picking (LMB)
            if (ms.IsButtonPressed(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left) && _camera != null && _sceneGraph != null)
            {
                Console.WriteLine($"[SPickTest] Mouse Click Detected at {ms.Position.X}, {ms.Position.Y}");
                var viewport = new Vector2(Window.ClientSize.X, Window.ClientSize.Y);
                var hit = _sceneGraph.MousePick(ms.Position.X, ms.Position.Y, _camera, viewport);
                if (hit.Hit)
                {
                    _selectedNode = hit.HitNode;
                    Console.WriteLine($"[SPickTest] Picked object: {_selectedNode?.Name}");
                }
                else
                {
                    _selectedNode = null;
                }
            }

            _sceneGraph?.Update(dt);
        }

        public override void RenderState(FrameEventArgs args)
        {
            base.RenderState(args);

            if (_camera != null) _camera.ApplyToRenderer();
            if (_sceneGraph != null) Renderer.RenderScene(_sceneGraph);

            if (_uiRenderer != null)
            {
                _uiRenderer.Begin(BlendMode.Solid);
                Renderer.Present(_uiRenderer, Vector2.Zero, new Vector2(Window.ClientSize.X, Window.ClientSize.Y));

                if (_selectedNode != null && _camera != null)
                {
                    // Project the top of the node's bounding box to screen space
                    // For now, using center + 2 units Y as a heuristic for "above head"
                    Vector3 worldPos = _selectedNode.WorldPosition + new Vector3(0, 1.5f, 0);
                    
                    Matrix4 view = _camera.GetViewMatrix();
                    Matrix4 proj = _camera.GetProjectionMatrix();
                    Vector4 clip = new Vector4(worldPos, 1.0f) * view * proj;
                    
                    if (clip.W > 0)
                    {
                        Vector3 ndc = clip.Xyz / clip.W;
                        float screenX = (ndc.X + 1.0f) * 0.5f * Window.ClientSize.X;
                        float screenY = (1.0f - ndc.Y) * 0.5f * Window.ClientSize.Y;

                        // Draw selection indicator
                        _uiRenderer.DrawRectOutline(new Vector2(screenX - 50, screenY - 25), new Vector2(100, 50), new Vector4(0, 1, 0, 1), 2.0f);
                    }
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
            _head1?.Dispose();
            _head2?.Dispose();
            _head3?.Dispose();
            base.DestroyState();
        }
    }
}
