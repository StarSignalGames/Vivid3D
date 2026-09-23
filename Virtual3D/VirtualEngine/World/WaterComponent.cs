using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.UI;
using OpenTK.Mathematics;
using System;
using System.ComponentModel;
using System.IO;

namespace Virtual3D.World
{
    /// <summary>
    /// Flat water surface drawn by the Vulkan water pass. With <see cref="Infinite"/> on,
    /// the plane tracks the camera in XZ (sized from the far clip) so the surface never ends.
    /// </summary>
    public class WaterComponent : NodeComponent
    {
        private const float UvReferenceSize = 100f;
        public const string DefaultNormalMapPath = "Content/Engine/WaterNormals.png";

        private static readonly string[] DefaultNormalMapCandidates =
        {
            "Content/Engine/WaterNormals.png",
            "Content/Engine/WaterNormals1.jpeg",
            "Content/Engine/waterNormals.png",
        };

        private Mesh? _mesh;
        private MaterialWater? _material;
        private float _time;
        private float _lastCover = -1f;
        private string _normalMapPath = DefaultNormalMapPath;

        private float _width = 2000f;
        private float _depth = 2000f;
        private int _subdivisions = 128;
        private bool _infinite = true;

        [ShowInEditor]
        [Category("Water")]
        [Description("When on, the water plane stays under the camera so the surface never ends.")]
        public bool Infinite
        {
            get => _infinite;
            set => _infinite = value;
        }

        [ShowInEditor]
        [Category("Water")]
        [Description("World width of the water mesh. When Infinite is on this is grown to cover the camera far plane.")]
        public float Width
        {
            get => _width;
            set
            {
                float v = Math.Max(1f, value);
                if (Math.Abs(_width - v) < 1e-4f) return;
                _width = v;
                if (Owner != null) RegenerateMesh();
            }
        }

        [ShowInEditor]
        [Category("Water")]
        [Description("World depth of the water mesh. When Infinite is on this is grown to cover the camera far plane.")]
        public float Depth
        {
            get => _depth;
            set
            {
                float v = Math.Max(1f, value);
                if (Math.Abs(_depth - v) < 1e-4f) return;
                _depth = v;
                if (Owner != null) RegenerateMesh();
            }
        }

        [ShowInEditor]
        [Category("Water")]
        [Description("Grid resolution of the water plane.")]
        public int Subdivisions
        {
            get => _subdivisions;
            set
            {
                int v = Math.Clamp(value, 1, 512);
                if (_subdivisions == v) return;
                _subdivisions = v;
                if (Owner != null) RegenerateMesh();
            }
        }

        [ShowInEditor]
        [Category("Water")]
        [Description("Normal map path (project-relative). Default: Content/Engine/WaterNormals.png.")]
        public string NormalMapPath
        {
            get => _normalMapPath;
            set
            {
                string v = string.IsNullOrWhiteSpace(value) ? DefaultNormalMapPath : value.Trim().Replace('\\', '/');
                if (string.Equals(_normalMapPath, v, StringComparison.OrdinalIgnoreCase))
                    return;
                _normalMapPath = v;
                ApplyNormalMap();
            }
        }

        [Browsable(false)]
        public MaterialWater? Material => _material;

        [Browsable(false)]
        public Mesh? Mesh => _mesh;

        public WaterComponent()
        {
            Name = "Water System";
            Queue = RenderQueue.Transparent;
            _subdivisions = 128;
            _width = 2000f;
            _depth = 2000f;
            _infinite = true;
        }

        public override void OnAttach()
        {
            base.OnAttach();
            _material = new MaterialWater
            {
                RefractionStrength = 0.12f,
                DepthFade = 0.55f,
                Roughness = 0.12f,
                Metallic = 0.05f,
                AlbedoColor = new Vector4(0.04f, 0.14f, 0.22f, 1f),
                AbsorptionColor = new Vector3(0.03f, 0.12f, 0.20f),
                Tiling1 = new Vector2(12f, 12f),
                Tiling2 = new Vector2(8f, 8f),
            };
            ApplyNormalMap();
            RegenerateMesh();
        }

        public void RegenerateMesh()
        {
            _mesh?.Dispose();

            int xVertices = Subdivisions + 1;
            int zVertices = Subdivisions + 1;
            Vertex[] vertices = new Vertex[xVertices * zVertices];
            uint[] indices = new uint[Subdivisions * Subdivisions * 6];

            float xStep = Width / Subdivisions;
            float zStep = Depth / Subdivisions;

            for (int z = 0; z <= Subdivisions; z++)
            {
                for (int x = 0; x <= Subdivisions; x++)
                {
                    int i = z * xVertices + x;
                    float xPos = x * xStep - Width * 0.5f;
                    float zPos = z * zStep - Depth * 0.5f;
                    Vector2 uv = new Vector2((float)x / Subdivisions, (float)z / Subdivisions);
                    vertices[i] = new Vertex(
                        new Vector3(xPos, 0, zPos),
                        Vector3.UnitY,
                        uv,
                        Vector3.UnitX,
                        Vector4.One);
                }
            }

            int index = 0;
            for (int z = 0; z < Subdivisions; z++)
            {
                for (int x = 0; x < Subdivisions; x++)
                {
                    int root = z * xVertices + x;
                    // CCW from +Y (Vulkan FrontFace = CCW).
                    indices[index++] = (uint)root;
                    indices[index++] = (uint)(root + 1);
                    indices[index++] = (uint)(root + xVertices);

                    indices[index++] = (uint)(root + 1);
                    indices[index++] = (uint)(root + xVertices + 1);
                    indices[index++] = (uint)(root + xVertices);
                }
            }

            _mesh = new Mesh(vertices, indices)
            {
                ExcludeFromShadows = true
            };
            // Upload ASAP so the Vulkan water pass does not skip draws while
            // GetOrImportMesh is deferred from the render thread.
            VulkanRTManager.Current?.GetOrImportMesh(_mesh);
            if (Owner != null)
            {
                Owner.HasMoved = true;
                if (Owner.Graph != null)
                    Owner.Graph.StructureDirty = true;
                RefreshWorldAABB();
            }
        }

        public void RefreshWorldAABB()
        {
            if (_mesh == null || Owner == null) return;
            WorldAABB = _mesh.LocalAABB.Transform(Owner.WorldMatrix);
        }

        public override void OnUpdate(float dt)
        {
            base.OnUpdate(dt);
            _time += dt;

            if (Infinite)
                FollowCamera();

            if (_material != null)
            {
                _material.Time = _time;
                float dens = 1f / UvReferenceSize;
                _material.WorldUvScale1 = _material.Tiling1 * dens;
                _material.WorldUvScale2 = _material.Tiling2 * dens;
            }

            RefreshWorldAABB();
        }

        public override void OnRender()
        {
            // Vulkan draws WaterComponent via VulkanRasterManager. Legacy GL only.
            if (VulkanRTManager.Current != null) return;
            if (Renderer.IsShadowPass) return;
            if (_mesh == null || _material == null || Owner == null || !IsVisible) return;

            _material.Apply(Owner.WorldMatrix, Renderer.ViewMatrix, Renderer.ProjectionMatrix, Owner.PrevWorldMatrix);
            _mesh.Draw();
        }

        public override void OnDestroy()
        {
            _mesh?.Dispose();
            _mesh = null;
            base.OnDestroy();
        }

        /// <summary>Load the normal map from <see cref="NormalMapPath"/> (with engine defaults as fallback).</summary>
        public void ApplyNormalMap()
        {
            if (_material == null)
                return;

            string? loadedPath = null;
            Tex2D? tex = TryLoadNormal(_normalMapPath, out loadedPath);
            if (tex == null)
            {
                foreach (string candidate in DefaultNormalMapCandidates)
                {
                    if (string.Equals(candidate, _normalMapPath, StringComparison.OrdinalIgnoreCase))
                        continue;
                    tex = TryLoadNormal(candidate, out loadedPath);
                    if (tex != null)
                        break;
                }
            }

            if (tex != null)
            {
                _material.NormalMap = tex;
                if (!string.IsNullOrEmpty(loadedPath))
                    _normalMapPath = loadedPath;
                VulkanRTManager.Current?.GetOrImportTexture(tex);
            }
        }

        private static Tex2D? TryLoadNormal(string relativePath, out string? loadedPath)
        {
            loadedPath = null;
            if (string.IsNullOrWhiteSpace(relativePath))
                return null;

            string norm = relativePath.Trim().Replace('\\', '/');
            try
            {
                if (!ResourceManager.VFileExists(norm))
                    return null;
                var tex = ResourceManager.LoadMaterialTexture(norm);
                if (tex == null)
                    return null;
                loadedPath = norm;
                return tex;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[WaterComponent] Normal map load failed ({norm}): {ex.Message}");
                return null;
            }
        }

        private void FollowCamera()
        {
            if (Owner == null) return;

            CameraComponent? cam = CurrentScene.ActiveCamera;
            Vector3 camPos = cam?.Owner?.WorldPosition ?? Renderer.CameraPosition;
            float far = cam != null ? Math.Max(cam.FarPlane, 50f) : 500f;

            float cover = Math.Clamp(far * 2.5f, 400f, 4000f);
            if (_lastCover < 0f || Math.Abs(cover - _lastCover) > _lastCover * 0.15f)
            {
                _lastCover = cover;
                if (Math.Abs(Width - cover) > 1f || Math.Abs(Depth - cover) > 1f)
                {
                    _width = cover;
                    _depth = cover;
                    RegenerateMesh();
                }
            }

            float snap = Math.Max(4f, cover * 0.02f);
            float x = MathF.Round(camPos.X / snap) * snap;
            float z = MathF.Round(camPos.Z / snap) * snap;
            Vector3 p = Owner.LocalPosition;
            if (Math.Abs(p.X - x) > 1e-3f || Math.Abs(p.Z - z) > 1e-3f)
                Owner.LocalPosition = new Vector3(x, p.Y, z);
        }
    }
}
