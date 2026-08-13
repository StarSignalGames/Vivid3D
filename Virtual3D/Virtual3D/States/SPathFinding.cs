using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.States;
using Virtual3D.World;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Common.Input;
using System;
using System.IO;

namespace VirtualEditor.States
{
    public class SPathFinding : State
    {
        private Draw2D? _uiRenderer;
        private GameGraph? _sceneGraph;
        private CameraComponent? _camera;
        private ImportedModel? _navMeshModel;
        private GraphNode? _lightNode;

        private NavMesh? _bakedNavMesh;
        private Mesh? _debugMesh;
        private Mesh? _boundaryMesh;
        private MaterialSimple? _navMaterial;
        private GraphNode? _navMeshNode;
        private NavMeshComponent? _navMeshComp;
        private GraphNode? _playerNode;
        private NavAgent? _playerAgent;
        private GraphNode? _playerNode2;
        private NavAgent? _playerAgent2;

        private float _cameraPitch = MathHelper.DegreesToRadians(-30);
        private float _cameraYaw = 0;

        private const string ModelPath = @"test/pathfind1.fbx";
        private const string ProjectPath = @"c:\gameprojects\yproject";

        public override void InitState()
        {
            base.InitState();
            GameManager.ProjectPath = ProjectPath;

            int fbW = Window.FramebufferSize.X;
            int fbH = Window.FramebufferSize.Y;

            _uiRenderer = new Draw2D(fbW, fbH);
            Renderer.Initialize(fbW, fbH);

            // Basic Post-processing
            var tonemap = new TonemappingPostProcess { Enabled = true };
            Renderer.PostProcesses.Add(tonemap);

            _sceneGraph = new GameGraph();

            // Camera setup
            var camNode = new GraphNode { Name = "Main Camera" };
            camNode.LocalPosition = new Vector3(0, 10, 20);
            _camera = camNode.AddComponent<CameraComponent>();
            _camera.AspectRatio = (float)fbW / fbH;
            
            _cameraPitch = MathHelper.DegreesToRadians(-30);
            _cameraYaw = 0;
            camNode.LocalRotation = Matrix4.CreateRotationX(_cameraPitch) * Matrix4.CreateRotationY(_cameraYaw);
            _sceneGraph.AddRoot(camNode);

            // Light source
            _lightNode = new GraphNode { Name = "SPathFinding Light" };
            _lightNode.LocalPosition = new Vector3(10, 20, 10);
            var light = _lightNode.AddComponent<GameLight3D>();
            light.Color = new Vector3(1.0f, 1.0f, 1.0f);
            light.Intensity = 20.0f;

            light.Range = 100.0f;
            light.CastShadows = true;
            _sceneGraph.AddRoot(_lightNode);

            // Load NavMesh/Pathfinding Model
            try
            {
                _navMeshModel = ResourceManager.LoadModel(ModelPath);
                if (_navMeshModel != null)
                {
                    _sceneGraph.AddRoot(_navMeshModel.RootNode);
                    Console.WriteLine($"[SPathFinding] Successfully loaded model: {ModelPath}");
                }
                else
                {
                    Console.WriteLine($"[SPathFinding] FAILED to load model: {ModelPath}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SPathFinding] Error loading model: {ex.Message}");
            }

            Renderer.AmbientColor = new Vector3(0.1f, 0.1f, 0.12f);
            Renderer.EnvironmentIntensity = 0.0f;

            // 4. Bake NavMesh
            BakeSceneNavMesh();

            // 5. Load Player Agent
            try
            {
                var playerModel = ResourceManager.LoadModel(@"test/player.fbx");
                if (playerModel != null)
                {
                    _playerNode = playerModel.RootNode;
                    _playerNode.Name = "Player";
                    _playerNode.LocalPosition = Vector3.Zero;
                    _playerAgent = _playerNode.AddComponent<NavAgent>();
                    _sceneGraph.AddRoot(_playerNode);
                    Console.WriteLine("[SPathFinding] Player Agent loaded at (0,0,0)");
                }

                // Second Player for Avoidance Testing
                var playerModel2 = ResourceManager.LoadModel(@"test/player.fbx");
                if (playerModel2 != null)
                {
                    _playerNode2 = playerModel2.RootNode;
                    _playerNode2.Name = "Player2";
                    _playerNode2.LocalPosition = new Vector3(3, 0, 3);
                    _playerAgent2 = _playerNode2.AddComponent<NavAgent>();
                    _sceneGraph.AddRoot(_playerNode2);
                    Console.WriteLine("[SPathFinding] Player 2 loaded at (3,0,3)");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SPathFinding] Error loading player: {ex.Message}");
            }

            // 6. Generate 10 Random Influences
            Random rnd = new Random();
            for (int i = 0; i < 10; i++)
            {
                // Random position within approx map bounds (-25 to 25)
                float x = (float)(rnd.NextDouble() * 50 - 25);
                float z = (float)(rnd.NextDouble() * 50 - 25);
                float strength = (float)(rnd.NextDouble() * 30 - 15); // -5 to +5
                if (Math.Abs(strength) < 1.0f) strength *= 3.0f; // Ensure significant values
                
                _sceneGraph.Influences.Add(new NavInfluence(new Vector3(x, 1.0f, z), 5.0f + (float)rnd.NextDouble() * 5.0f, strength));
            }

            // --- 5 RANDOM NPC OBSTACLES ---
            for (int i = 0; i < 5; i++)
            {
                try
                {
                    var npcModel = ResourceManager.LoadModel(@"test/player.fbx");
                    if (npcModel != null)
                    {
                        var npcNode = npcModel.RootNode;
                        npcNode.Name = $"NPC_{i}";
                        // Place randomly in the central test area
                        float npcX = (float)(rnd.NextDouble() * 30 - 15);
                        float npcZ = (float)(rnd.NextDouble() * 30 - 15);
                        npcNode.LocalPosition = new Vector3(npcX, 0, npcZ);
                        
                        // Give it an agent component so players avoid it
                        npcNode.AddComponent<NavAgent>();
                        _sceneGraph.AddRoot(npcNode);
                    }
                }
                catch { /* Ignore npc load fail */ }
            }
        }

        private void BakeSceneNavMesh()
        {
            if (_sceneGraph == null) return;
            
            // CRITICAL: Ensure all world matrices are calculated before the baker scans the scene
            _sceneGraph.UpdateAnimationMatrices();

            var settings = new NavMeshSettings
            {
                CellSize = 0.5f,
                AgentHeight = 2.0f,
                MaxSlope = 45.0f,
                UseGPU =true,
                OffsetY = 0.05f,
                AgentRadius = 0.75f
            };

            _bakedNavMesh = NavMeshBaker.FullBake(_sceneGraph, settings);
            
            if (_bakedNavMesh != null && _bakedNavMesh.Vertices.Count > 0)
            {
                _sceneGraph.NavMesh = _bakedNavMesh; // Assign to graph for agents to find
                Console.WriteLine($"[SPathFinding] NavMesh Bake Success: {_bakedNavMesh.Vertices.Count} verts, {_bakedNavMesh.Indices.Count / 3} tris");
                
                _debugMesh?.Dispose();
                _boundaryMesh?.Dispose();

                _debugMesh = _bakedNavMesh.ToMesh();
                _boundaryMesh = _bakedNavMesh.ToBoundaryMesh();

                _navMaterial = new MaterialSimple();
                _navMaterial.Color = new Vector4(0.0f, 0.8f, 0.8f, 0.55f); // Specific Cyan-Blue

                // Attach to scene graph so the engine handles depth and sorting
                if (_navMeshNode == null) _navMeshNode = new GraphNode { Name = "NavMesh_Debug" };
                if (_navMeshComp == null) _navMeshComp = _navMeshNode.AddComponent<NavMeshComponent>();
                
                _navMeshComp.Mesh = _debugMesh;
                _navMeshComp.BoundaryMesh = _boundaryMesh;
                _navMeshComp.Material = _navMaterial;

                if (_sceneGraph != null && !_sceneGraph.Roots.Contains(_navMeshNode)) _sceneGraph.AddRoot(_navMeshNode);
            }
            else
            {
                Console.WriteLine("[SPathFinding] WARNING: NavMesh Bake resulted in 0 geometry. Check if models are loaded and have StaticMeshComponents.");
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
                // Mouse Picking (LMB)
                if (ms.IsButtonPressed(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left))
                {
                    var viewport = new Vector2(Window.ClientSize.X, Window.ClientSize.Y);
                    var hit = _sceneGraph?.MousePick(ms.Position.X, ms.Position.Y, _camera, viewport);
                    if (hit != null && hit.Hit)
                    {
                        Console.WriteLine($"[SPathFinding] Navigating to: {hit.Position}");
                        
                        if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.D1) || kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.KeyPad1))
                        {
                            if (_playerAgent2 != null)
                            {
                                _playerAgent2.AgentRadius = 1; // Doubled
                                _playerAgent2.MoveTo(hit.Position, 10.0f, true);
                            }
                        }      
                        else
                        {
                            if (_playerAgent != null)
                            {
                                _playerAgent.AgentRadius = 1f; // Doubled
                                _playerAgent.MoveTo(hit.Position, 10.0f, true);
                            }
                        }
                    }
                }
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
                float moveSpeed = 15.0f;
                Vector3 moveDir = Vector3.Zero;
                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.W)) moveDir += new Vector3(0, 0, -1);
                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.S)) moveDir += new Vector3(0, 0, 1);
                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.A)) moveDir += new Vector3(-1, 0, 0);
                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.D)) moveDir += new Vector3(1, 0, 0);
                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.E)) moveDir += new Vector3(0, 1, 0);
                if (kb.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Q)) moveDir += new Vector3(0, -1, 0);

                if (moveDir.LengthSquared > 0)
                {
                    moveDir.Normalize();
                    camNode.Move(moveDir * moveSpeed * dt, TransformSpace.Local);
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
                _uiRenderer.Begin(BlendMode.Alpha);
                Renderer.Present(_uiRenderer, Vector2.Zero, new Vector2(Window.ClientSize.X, Window.ClientSize.Y));
                
                RenderInfluenceDebug();

                _uiRenderer.End();
            }
        }

        private void RenderInfluenceDebug()
        {
            if (_sceneGraph == null || _uiRenderer == null || _camera == null) return;

            foreach (var inf in _sceneGraph.Influences)
            {
                // Project 3D position to screen
                Vector4 clip = new Vector4(inf.Position, 1.0f) * Renderer.ViewMatrix * Renderer.ProjectionMatrix;
                if (clip.W <= 0) continue;

                Vector2 ndc = clip.Xyz.Xy / clip.W;
                Vector2 screenPos = new Vector2(
                    (ndc.X + 1.0f) * 0.5f * Window.ClientSize.X,
                    (1.0f - ndc.Y) * 0.5f * Window.ClientSize.Y
                );

                Vector4 color = inf.Strength > 0 ? new Vector4(0, 1, 0, 0.4f) : new Vector4(1, 0, 0, 0.4f);
                _uiRenderer.DrawCircle(screenPos, 30.0f, color);
                
                // Draw Rating Text
                // Note: We access GameUI.CurrentFont for the debug text
                var font = Virtual3D.UI.GameUI.CurrentFont;
                if (font != null)
                {
                    string text = $"{inf.Strength:F1}";
                    Vector2 textSize = font.MeasureString(text, 1.0f);
                    font.DrawString(_uiRenderer, text, screenPos - textSize * 0.5f, 1.0f, Vector4.One);
                }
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
            _navMeshModel?.Dispose();
            base.DestroyState();
        }
    }
}
