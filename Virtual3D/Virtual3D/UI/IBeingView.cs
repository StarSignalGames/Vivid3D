using System;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.UI;
using Virtual3D.World;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    /// <summary>Dockable 3D viewport for the Being procedural character editor.</summary>
    public sealed class IBeingView : IWindow
    {
        private readonly Being3DPreview _preview;

        public I3DPreview Preview => _preview;

        /// <summary>Replace the view character and frame it in the middle of the stage.</summary>
        public void ShowCharacter(GraphNode node)
        {
            GraphNode? previous = _preview.TargetNode;
            _preview.SetTargetNode(node, fitCamera: true);
            if (previous != null && !ReferenceEquals(previous, node))
            {
                var oldMesh = previous.GetComponent<SkeletalMeshComponent>()?.Mesh;
                oldMesh?.Dispose();
            }
        }

        public IBeingView()
        {
            Title = Loc.T("View");
            ShowTitleBar = true;
            IsDraggable = false;
            IsResizable = false;
            GlassTitleBar = false;
            GlassContent = false;
            BackgroundColor = new Vector4(0.08f, 0.08f, 0.10f, 1.0f);
            EnableScrollbar = false;

            _preview = new Being3DPreview();
            AddChild(_preview);
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);

            float offset = GetContentOffset();
            _preview.Size = new Vector2(Size.X - 2, Size.Y - offset - 1);
            _preview.Position = Vector2.Zero;
            _preview.WarmupIfNeeded();
        }
    }

    /// <summary>
    /// Being preview: dark blue-grid floor and a cinematic three-point light rig.
    /// Builds the floor as a tiled plane from the start (no cube→plane swap) to avoid
    /// stale first-frame mesh/lighting tiles until the camera moves.
    /// </summary>
    internal sealed class Being3DPreview : I3DPreview
    {
        private static Tex2D? _blueGridFloor;
        private bool _warmupDone;

        protected override void SetupDefaultScene()
        {
            // Camera
            _cameraNode = new GraphNode { Name = "PreviewCamera" };
            Camera = _cameraNode.AddComponent<CameraComponent>();
            Graph.AddRoot(_cameraNode);

            // Floor plane with tiled UVs (never start as a scaled cube).
            _floorNode = CreateGridFloorNode();
            Graph.AddRoot(_floorNode);

            CreatePreviewLights();
            LayoutPreviewLights(new Vector3(0f, 1.0f, 0f), 1.0f);

            CameraTarget = new Vector3(0f, 0.9f, 0f);
            FOV = 40f;
            Near = 0.1f;
            Far = 200f;
            MinOrbitPitch = 3f;

            // Empty stage — no default sphere.
            ClearTargetForFloorStage();
            // ClearTarget repositions light[0]; restore the cinematic rig.
            LayoutPreviewLights(new Vector3(0f, 1.0f, 0f), 1.0f);

            Graph.StructureDirty = true;
            Graph.IsDirty = true;
            InvalidateRenderCache();
        }

        /// <summary>
        /// After dock layout gives a real size, force texture upload + a short burst of
        /// full-rate preview frames so the first visible image isn't a stale bake.
        /// </summary>
        public void WarmupIfNeeded()
        {
            if (_warmupDone || Size.X <= 2f || Size.Y <= 2f)
                return;

            _warmupDone = true;
            GetOrCreateBlueGridFloor().EnsureGpuUpload();
            Graph.StructureDirty = true;
            Graph.IsDirty = true;
            InvalidateRenderCache();
            EnsureRenderingInitialized();
            // Extra Hi-Z / cluster cold-start invalidation after the isolated RT exists.
            if (GameRenderer is Virtual3D.Draw.GameRenderer csharp)
                csharp.RasterManager?.InvalidateResolveCaches();
            Bake();
            BeginContinuousPreview(Environment.TickCount64 / 1000.0 + 1.25);
        }

        protected override void CreatePreviewLights()
        {
            _previewLights = new GraphNode[3];

            _previewLights[0] = CreateLight(
                "BeingKey",
                new Vector3(1.00f, 0.94f, 0.86f),
                intensity: 14f,
                range: 28f);

            _previewLights[1] = CreateLight(
                "BeingFill",
                new Vector3(0.55f, 0.72f, 1.00f),
                intensity: 4.5f,
                range: 24f);

            _previewLights[2] = CreateLight(
                "BeingRim",
                new Vector3(0.45f, 0.70f, 1.15f),
                intensity: 9f,
                range: 30f);
        }

        protected override void LayoutPreviewLights(Vector3 center, float modelRadius)
        {
            if (_previewLights == null || _previewLights.Length < 3)
                return;

            float r = Math.Max(1.0f, modelRadius);
            float dist = Math.Max(4.5f, r * 3.2f);
            float keyH = center.Y + r * 1.55f;
            float fillH = center.Y + r * 0.85f;
            float rimH = center.Y + r * 1.75f;

            PlaceLight(_previewLights[0],
                center + new Vector3(dist * 0.75f, keyH - center.Y, dist * 0.85f),
                dist * 3.2f);

            PlaceLight(_previewLights[1],
                center + new Vector3(-dist * 0.95f, fillH - center.Y, dist * 0.45f),
                dist * 2.8f);

            PlaceLight(_previewLights[2],
                center + new Vector3(-dist * 0.35f, rimH - center.Y, -dist * 1.15f),
                dist * 3.4f);
        }

        private GraphNode CreateLight(string name, Vector3 color, float intensity, float range)
        {
            var node = new GraphNode { Name = name };
            node.AddComponent(new GameLight3D
            {
                Type = Light3DType.Point,
                Color = color,
                Intensity = intensity,
                Range = range,
                CastShadows = false,
                EnableVolumetric = false
            });
            Graph.AddRoot(node);
            return node;
        }

        private static void PlaceLight(GraphNode node, Vector3 position, float range)
        {
            node.LocalPosition = position;
            var light = node.GetComponent<GameLight3D>();
            if (light == null) return;
            light.Range = range;
            light.CastShadows = false;
            light.EnableVolumetric = false;
        }

        private static GraphNode CreateGridFloorNode()
        {
            const float size = 16f;
            const float tiles = 16f;
            float h = size * 0.5f;
            var verts = new Vertex[]
            {
                new Vertex(new Vector3(-h, 0f,  h), Vector3.UnitY, new Vector2(0f, 0f), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( h, 0f,  h), Vector3.UnitY, new Vector2(tiles, 0f), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( h, 0f, -h), Vector3.UnitY, new Vector2(tiles, tiles), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3(-h, 0f, -h), Vector3.UnitY, new Vector2(0f, tiles), Vector3.UnitX, Vector4.One),
            };
            // CCW from +Y (matches PrefabGen.CreatePlane / Vulkan FrontFace).
            uint[] indices = { 0, 1, 2, 0, 2, 3 };

            var node = new GraphNode
            {
                Name = "BeingFloor",
                LocalPosition = new Vector3(0f, -0.01f, 0f),
                LocalScale = Vector3.One
            };

            var smc = new StaticMeshComponent
            {
                Mesh = new Mesh(verts, indices)
            };
            var pbr = new MaterialPBR
            {
                Metallic = 0f,
                Roughness = 0.88f,
                AlbedoMap = GetOrCreateBlueGridFloor(),
                AlbedoColor = new Vector4(0.95f, 0.95f, 0.98f, 1f)
            };
            smc.Material = pbr;
            node.AddComponent(smc);
            return node;
        }

        private static Tex2D GetOrCreateBlueGridFloor()
        {
            if (_blueGridFloor != null)
                return _blueGridFloor;

            const int size = 256;
            const int cell = 32;
            var pixels = new byte[size * size * 4];

            const byte baseR = 10, baseG = 12, baseB = 16;
            const byte lineR = 42, lineG = 110, lineB = 210;
            const byte majorR = 70, majorG = 160, majorB = 255;

            for (int y = 0; y < size; y++)
            {
                bool majorRow = (y % (cell * 4)) == 0;
                bool onRow = (y % cell) == 0;
                for (int x = 0; x < size; x++)
                {
                    bool majorCol = (x % (cell * 4)) == 0;
                    bool onCol = (x % cell) == 0;
                    bool onLine = onRow || onCol;
                    bool major = majorRow || majorCol;

                    int i = (y * size + x) * 4;
                    if (onLine && major)
                    {
                        pixels[i] = majorR;
                        pixels[i + 1] = majorG;
                        pixels[i + 2] = majorB;
                        pixels[i + 3] = 255;
                    }
                    else if (onLine)
                    {
                        pixels[i] = lineR;
                        pixels[i + 1] = lineG;
                        pixels[i + 2] = lineB;
                        pixels[i + 3] = 255;
                    }
                    else
                    {
                        pixels[i] = baseR;
                        pixels[i + 1] = baseG;
                        pixels[i + 2] = baseB;
                        pixels[i + 3] = 255;
                    }
                }
            }

            _blueGridFloor = Tex2D.CreateDeferredCpu(size, size, pixels, clampUVs: false);
            // Mipmaps on a tiling grid can soften seams; keep sharp cell lines.
            _blueGridFloor.GenerateMipmaps = false;
            return _blueGridFloor;
        }
    }
}
