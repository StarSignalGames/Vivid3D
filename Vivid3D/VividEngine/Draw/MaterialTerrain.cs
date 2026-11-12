using OpenTK.Mathematics;
using Vivid3D.World;

namespace Vivid3D.Draw
{
    /// <summary>
    /// Marker material for <see cref="TerrainData"/> meshes.
    /// Routed through the dedicated terrain G-buffer pass instead of vis resolve.
    /// </summary>
    public sealed class MaterialTerrain : Material
    {
        public TerrainData Terrain { get; }

        public MaterialTerrain(TerrainData terrain) : base(null)
        {
            Terrain = terrain;
            Name = "MaterialTerrain";
        }

        public override void Apply(Matrix4 model, Matrix4 view, Matrix4 projection, Matrix4 prevModel)
        {
            // VulkanRasterManager.RenderTerrainPass handles all binding.
        }
    }
}
