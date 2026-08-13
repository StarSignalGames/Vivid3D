using System;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.UI;
using Virtual3D.World;
using VirtualEditor;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.Navigation
{
    public static class NavigationEditor
    {
        public const string DebugNodeName = "NavMesh_Debug";

        /// <summary>Invoked after nav mesh geometry is added/removed so the Vulkan renderer rebakes ECS + GPU meshes.</summary>
        public static Action? OnSceneGraphChanged { get; set; }

        public static NavMeshSettings Settings { get; } = new NavMeshSettings
        {
            CellSize = 0.5f,
            AgentHeight = 2.0f,
            MaxSlope = 45.0f,
            UseGPU = true,
            OffsetY = 0.05f,
            AgentRadius = 0.75f
        };

        public static bool PreviewNav { get; private set; }
        public static bool ShowNavMeshOverlay { get; set; } = true;
        public static bool ShowInfluences { get; set; } = true;
        public static bool ShowNavPath { get; set; } = true;

        private static GraphNode? _debugNode;
        private static StaticMeshComponent? _debugMeshComp;
        private static Mesh? _debugMesh;
        private static MaterialPBR? _navMaterial;

        public readonly struct BakeResult
        {
            public BakeResult(bool success, string message, int vertexCount, int triangleCount)
            {
                Success = success;
                Message = message;
                VertexCount = vertexCount;
                TriangleCount = triangleCount;
            }

            public bool Success { get; }
            public string Message { get; }
            public int VertexCount { get; }
            public int TriangleCount { get; }
        }

        public static BakeResult Bake(GameGraph? graph)
        {
            if (graph == null)
                return new BakeResult(false, "No scene graph loaded.", 0, 0);

            graph.UpdateAnimationMatrices();

            var navMesh = NavMeshBaker.FullBake(graph, Settings);
            if (navMesh == null || navMesh.Vertices.Count == 0)
            {
                graph.NavMesh = null;
                RemoveDebugOverlay(graph);
                return new BakeResult(
                    false,
                    "Bake produced no geometry. Ensure static meshes exist in the scene.",
                    0,
                    0);
            }

            graph.NavMesh = navMesh;
            PreviewNav = true;
            ShowNavMeshOverlay = true;
            ApplyDebugOverlay(graph, navMesh);

            int triCount = navMesh.Indices.Count / 3;
            return new BakeResult(
                true,
                $"Baked {navMesh.Vertices.Count} verts, {triCount} tris.",
                navMesh.Vertices.Count,
                triCount);
        }

        public static void Clear(GameGraph? graph)
        {
            if (graph != null)
                graph.NavMesh = null;

            PreviewNav = false;
            ShowNavMeshOverlay = false;
            RemoveDebugOverlay(graph);
        }

        /// <summary>
        /// Upgrades legacy OpenGL-only NavMeshComponent overlays to Vulkan-friendly StaticMeshComponent.
        /// Safe to call when opening the navigation tool on an already-baked scene.
        /// </summary>
        public static void EnsureVulkanDebugOverlay(GameGraph? graph)
        {
            if (graph?.NavMesh == null)
                return;

            var node = FindDebugNode(graph);
            if (node == null)
            {
                ApplyDebugOverlay(graph, graph.NavMesh);
                return;
            }

            if (node.GetComponent<NavMeshComponent>() != null || node.GetComponent<StaticMeshComponent>() == null)
                ApplyDebugOverlay(graph, graph.NavMesh);
        }

        public static void SetPreviewNav(GameGraph? graph, bool enabled)
        {
            PreviewNav = enabled;
            ShowNavMeshOverlay = enabled;

            if (!enabled)
            {
                RemoveDebugOverlay(graph);
                return;
            }

            if (graph?.NavMesh == null)
                return;

            RebuildDebugOverlay(graph);
        }

        public static void SetShowNavMeshOverlay(GameGraph? graph, bool show)
        {
            SetPreviewNav(graph, show);
        }

        /// <summary>Rebuilds the cyan nav-mesh debug overlay from the graph's loaded nav data.</summary>
        public static void RebuildDebugOverlay(GameGraph? graph)
        {
            if (graph?.NavMesh == null)
                return;

            ApplyDebugOverlay(graph, graph.NavMesh);
        }

        public static void AddInfluenceAt(Vector3 position, float radius, float strength)
        {
            var graph = EditorGlobals.CurrentGraph;
            if (graph == null)
                return;

            graph.Influences.Add(new NavInfluence(position, radius, strength));
        }

        public static void AddInfluenceAtSelected(float radius, float strength)
        {
            var node = EditorGlobals.SelectedNode;
            if (node == null)
                return;

            AddInfluenceAt(node.WorldPosition, radius, strength);
        }

        public static void ClearInfluences()
        {
            EditorGlobals.CurrentGraph?.Influences.Clear();
        }

        public static void ApplyLoadedNavigation(GameGraph? graph, NavigationSerializer.NavigationData? data)
        {
            if (graph == null || data == null)
                return;

            data.BakeSettings.ApplyTo(Settings);
            Reset();

            if (PreviewNav && graph.NavMesh != null)
                RebuildDebugOverlay(graph);
        }

        public static string? RebuildPreviewMessage(GameGraph? graph)
        {
            if (graph == null)
                return "No scene loaded.";

            if (graph.NavMesh == null || graph.NavMesh.Vertices.Count == 0)
                return "No nav mesh data. Bake or load a scene with navigation first.";

            RebuildDebugOverlay(graph);
            PreviewNav = true;
            ShowNavMeshOverlay = true;
            int tris = graph.NavMesh.Indices.Count / 3;
            return $"Preview rebuilt ({graph.NavMesh.Vertices.Count} verts, {tris} tris).";
        }

        public static void RenderNavPathOverlay(
            Draw2D renderer,
            Font? font,
            GameGraph? graph,
            CameraComponent camera,
            Vector2 viewportSize,
            float titleHeight)
        {
            if (!ShowNavPath || graph == null || graph.DebugNavPath.Count < 2)
                return;

            Matrix4 view = camera.GetViewMatrix();
            Matrix4 proj = camera.GetProjectionMatrix();
            Vector4 lineColor = new Vector4(1f, 0.2f, 1f, 0.95f);
            Vector4 nodeColor = new Vector4(1f, 0.85f, 0.2f, 1f);

            Vector2? prevScreen = null;
            for (int i = 0; i < graph.DebugNavPath.Count; i++)
            {
                Vector3 world = graph.DebugNavPath[i] + new Vector3(0f, 0.2f, 0f);
                Vector2? screen = ProjectToViewport(world, view, proj, viewportSize, titleHeight);
                if (screen == null)
                {
                    prevScreen = null;
                    continue;
                }

                if (prevScreen != null)
                    renderer.DrawLine(prevScreen.Value, screen.Value, lineColor, 3.5f);

                renderer.DrawCircle(screen.Value, i == 0 ? 7f : 5f, nodeColor);
                prevScreen = screen;
            }

            if (font != null && graph.DebugNavPath.Count > 0)
            {
                Vector3 labelPos = graph.DebugNavPath[^1] + new Vector3(0f, 0.45f, 0f);
                Vector2? labelScreen = ProjectToViewport(labelPos, view, proj, viewportSize, titleHeight);
                if (labelScreen != null)
                    font.DrawString(renderer, $"path ({graph.DebugNavPath.Count})", labelScreen.Value, 0.9f, lineColor);
            }
        }

        private static Vector2? ProjectToViewport(
            Vector3 worldPos,
            Matrix4 view,
            Matrix4 proj,
            Vector2 viewportSize,
            float titleHeight)
        {
            Vector4 clip = new Vector4(worldPos, 1.0f) * view * proj;
            if (clip.W <= 0f)
                return null;

            Vector2 ndc = clip.Xyz.Xy / clip.W;
            return new Vector2(
                (ndc.X + 1.0f) * 0.5f * viewportSize.X,
                (1.0f - ndc.Y) * 0.5f * viewportSize.Y + titleHeight);
        }

        public static void RenderInfluenceOverlay(
            Draw2D renderer,
            Font? font,
            GameGraph? graph,
            CameraComponent camera,
            Vector2 viewportSize,
            float titleHeight)
        {
            if (!ShowInfluences || graph == null || graph.Influences.Count == 0)
                return;

            Matrix4 view = camera.GetViewMatrix();
            Matrix4 proj = camera.GetProjectionMatrix();

            foreach (var inf in graph.Influences)
            {
                Vector4 clip = new Vector4(inf.Position, 1.0f) * view * proj;
                if (clip.W <= 0f)
                    continue;

                Vector2 ndc = clip.Xyz.Xy / clip.W;
                Vector2 screenPos = new Vector2(
                    (ndc.X + 1.0f) * 0.5f * viewportSize.X,
                    (1.0f - ndc.Y) * 0.5f * viewportSize.Y);
                screenPos.Y += titleHeight;

                float screenRadius = ProjectWorldRadius(inf.Position, inf.Radius, camera, viewportSize);
                screenRadius = Math.Max(screenRadius, 12f);

                Vector4 color = inf.Strength > 0
                    ? new Vector4(0f, 1f, 0f, 0.35f)
                    : new Vector4(1f, 0f, 0f, 0.35f);
                renderer.DrawCircle(screenPos, screenRadius, color);

                if (font != null)
                {
                    string text = $"{inf.Strength:F1}";
                    Vector2 textSize = font.MeasureString(text, 0.9f);
                    font.DrawString(renderer, text, screenPos - textSize * 0.5f, 0.9f, Vector4.One);
                }
            }
        }

        public static void Reset()
        {
            _debugNode = null;
            _debugMeshComp = null;
            DisposeDebugMeshes();
        }

        public static void ResetAll()
        {
            Reset();
            PreviewNav = false;
            ShowNavMeshOverlay = false;
        }

        private static void ApplyDebugOverlay(GameGraph graph, NavMesh navMesh)
        {
            DisposeDebugMeshes();

            _debugMesh = navMesh.ToMesh();
            if (_debugMesh == null)
                return;

            _navMaterial ??= CreateNavDebugMaterial();
            ApplyNavDebugMaterial(_navMaterial);

            _debugNode = FindDebugNode(graph) ?? new GraphNode { Name = DebugNodeName };
            _debugNode.Name = DebugNodeName;
            _debugNode.LocalPosition = Vector3.Zero;
            _debugNode.LocalRotation = Matrix4.Identity;
            _debugNode.LocalScale = Vector3.One;
            _debugNode.IsVisible = ShowNavMeshOverlay;
            _debugNode.IsEditorTransient = true;

            var legacyComp = _debugNode.GetComponent<NavMeshComponent>();
            if (legacyComp != null)
                _debugNode.RemoveComponent(legacyComp);

            _debugMeshComp = _debugNode.GetComponent<StaticMeshComponent>() ?? _debugNode.AddComponent<StaticMeshComponent>();
            _debugMeshComp.Mesh = _debugMesh;
            _debugMeshComp.Material = _navMaterial;

            bool addedRoot = false;
            if (!graph.Roots.Contains(_debugNode))
            {
                graph.AddRoot(_debugNode);
                addedRoot = true;
            }

            if (addedRoot || _debugMeshComp.EntityID == -1)
                graph.StructureDirty = true;

            NotifySceneGraphChanged();
        }

        private static MaterialPBR CreateNavDebugMaterial()
        {
            return new MaterialPBR
            {
                Name = "NavMeshDebug",
                AlbedoColor = new Vector4(0.0f, 0.8f, 0.8f, 0.55f),
                EmissiveColor = Vector3.Zero,
                Metallic = 0.0f,
                Roughness = 0.95f,
                AO = 1.0f,
                DisableCulling = true
            };
        }

        private static void ApplyNavDebugMaterial(MaterialPBR material)
        {
            material.AlbedoColor = new Vector4(0.0f, 0.8f, 0.8f, 0.55f);
            material.EmissiveColor = Vector3.Zero;
            material.Metallic = 0.0f;
            material.Roughness = 0.95f;
            material.DisableCulling = true;
        }

        private static void RemoveDebugOverlay(GameGraph? graph)
        {
            if (graph != null && _debugNode != null && graph.Roots.Contains(_debugNode))
            {
                graph.RemoveRoot(_debugNode);
                graph.StructureDirty = true;
            }

            _debugNode = null;
            _debugMeshComp = null;
            DisposeDebugMeshes();
            NotifySceneGraphChanged();
        }

        private static void NotifySceneGraphChanged()
        {
            OnSceneGraphChanged?.Invoke();
        }

        private static GraphNode? FindDebugNode(GameGraph graph)
        {
            foreach (var root in graph.Roots)
            {
                if (root.Name == DebugNodeName)
                    return root;
            }

            return null;
        }

        private static void DisposeDebugMeshes()
        {
            _debugMesh?.Dispose();
            _debugMesh = null;
        }

        private static float ProjectWorldRadius(
            Vector3 center,
            float worldRadius,
            CameraComponent camera,
            Vector2 viewportSize)
        {
            Matrix4 view = camera.GetViewMatrix();
            Matrix4 proj = camera.GetProjectionMatrix();

            Vector4 clipCenter = new Vector4(center, 1.0f) * view * proj;
            Vector4 clipEdge = new Vector4(center + new Vector3(worldRadius, 0f, 0f), 1.0f) * view * proj;
            if (clipCenter.W <= 0f || clipEdge.W <= 0f)
                return 30f;

            Vector2 ndcCenter = clipCenter.Xyz.Xy / clipCenter.W;
            Vector2 ndcEdge = clipEdge.Xyz.Xy / clipEdge.W;
            Vector2 screenCenter = new Vector2(
                (ndcCenter.X + 1.0f) * 0.5f * viewportSize.X,
                (1.0f - ndcCenter.Y) * 0.5f * viewportSize.Y);
            Vector2 screenEdge = new Vector2(
                (ndcEdge.X + 1.0f) * 0.5f * viewportSize.X,
                (1.0f - ndcEdge.Y) * 0.5f * viewportSize.Y);

            return (screenEdge - screenCenter).Length;
        }
    }
}
