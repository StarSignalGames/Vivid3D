using System.Collections.Generic;
using Virtual3D.Draw;

namespace Virtual3D.Draw
{
    public static class MaterialRegistry
    {
        private static readonly List<MaterialPBR> _registry = new List<MaterialPBR>();

        public static MaterialPBR GetOrRegister(MaterialPBR newMat)
        {
            foreach (var mat in _registry)
            {
                if (AreEquivalent(mat, newMat))
                {
                    return mat;
                }
            }
            
            _registry.Add(newMat);
            return newMat;
        }

        private static bool AreEquivalent(MaterialPBR a, MaterialPBR b)
        {
            if (a.Shader != b.Shader) return false;
            if (a.AlbedoColor != b.AlbedoColor) return false;
            if (a.Metallic != b.Metallic) return false;
            if (a.Roughness != b.Roughness) return false;
            if (a.AO != b.AO) return false;
            if (a.EmissiveColor != b.EmissiveColor) return false;
            if (a.UsePOM != b.UsePOM) return false;
            if (a.UseSelfShadows != b.UseSelfShadows) return false;
            if (a.Transparent != b.Transparent) return false;
            if (a.Opacity != b.Opacity) return false;

            if (a.AlbedoMap != b.AlbedoMap) return false;
            if (a.NormalMap != b.NormalMap) return false;
            if (a.MetallicMap != b.MetallicMap) return false;
            if (a.RoughnessMap != b.RoughnessMap) return false;
            if (a.AOMap != b.AOMap) return false;
            if (a.EmissiveMap != b.EmissiveMap) return false;
            if (a.HeightMap != b.HeightMap) return false;
            if (a.LightmapMap != b.LightmapMap) return false;
            
            // Note: We ignore BoneMatrices and IsSkeletal since those are per-instance runtime properties
            // assigned by the GraphNode components, not inherent material definition properties.

            return true;
        }

        public static void Clear()
        {
            _registry.Clear();
        }
    }
}
