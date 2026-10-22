using Virtual3D.Draw;
using OpenTK.Mathematics;
using Virtual3D.Core;
using System.ComponentModel;
using Virtual3D.UI;

namespace Virtual3D.World
{
    public class StaticMeshComponent : NodeComponent
    {
        [Browsable(false)]
        public Mesh? Mesh { get; set; }

        [ShowInEditor]
        [Category("Materials")]
        [DisplayName("Custom Rasterizer")]
        [Description("Optional .cs material override for deferred / raster rendering.")]
        public Material? Material
        {
            get => _material;
            set
            {
                _material = value;
                // Script .cs materials always count as custom. Do not clear HasCustomMaterial
                // for inline PBR edits — MaterialEditNotify / scene load own that flag.
                if (value == null)
                    HasCustomMaterial = false;
                else if (ProceduralMaterialPersistence.IsScriptMaterial(value))
                    HasCustomMaterial = true;
                ProceduralMaterialPersistence.SyncNodePath(Owner, value);
            }
        }

        private Material? _material;

        [Browsable(false)]
        public bool HasCustomMaterial { get; set; }
        
        [ShowInEditor]
        [Category("Mesh Reference")]
        public string? ModelPath { get; set; }

        [Browsable(false)]
        [Category("Mesh Reference")]
        public int MeshIndex { get; set; }

        [ShowInEditor]
        [Category("Materials")]
        [DisplayName("Custom Raytraced Material")]
        [Description("Optional .cs material override for ray-traced rendering (chit shader).")]
        public Material? RaytracedMaterial { get; set; }

        /// <summary>When false, this mesh is skipped by shadow-map casters.</summary>
        [Browsable(false)]
        public bool CastShadows { get; set; } = true;

        /// <summary>
        /// When &gt; 1, draw this mesh as a square XZ GPU instance grid (one ECS entity).
        /// Used by Benchmark Bench6 so 10k spheres do not hit <c>MaxEntities</c>.
        /// </summary>
        [ShowInEditor]
        [Category("GPU Instances")]
        [DisplayName("Grid Count")]
        public int GpuInstanceGridCount { get; set; } = 1;

        /// <summary>XZ spacing between GPU instances when <see cref="GpuInstanceGridCount"/> &gt; 1.</summary>
        [ShowInEditor]
        [Category("GPU Instances")]
        [DisplayName("Grid Spacing")]
        public float GpuInstanceSpacing { get; set; } = 2.5f;

        public override void OnRender()
        {
            if (Mesh == null || Material == null || Owner == null) return;
            if (!IsVisible && !Renderer.IsShadowPass && !Renderer.IsReflectionPass) return;

            Matrix4 view = Renderer.ViewMatrix;
            Matrix4 projection = Renderer.ProjectionMatrix;
            Matrix4 model = Owner.WorldMatrix;

            Material.Apply(model, view, projection, Owner.PrevWorldMatrix);
            Mesh.Draw();
        }
    }
}
