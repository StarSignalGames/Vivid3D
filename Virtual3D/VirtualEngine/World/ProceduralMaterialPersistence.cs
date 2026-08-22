using System;
using Virtual3D.Core;
using Virtual3D.Draw;

namespace Virtual3D.World
{
    /// <summary>
    /// Persists custom rasterizer materials for editor primitives alongside
    /// <see cref="GraphNode.ProceduralPrimitive"/>.
    /// </summary>
    public static class ProceduralMaterialPersistence
    {
        public static bool IsScriptMaterial(Material? material)
        {
            return ResolveScriptMaterialPath(material) != null;
        }

        public static string? ResolveScriptMaterialPath(Material? material)
        {
            if (material == null)
                return null;

            if (!string.IsNullOrEmpty(material.FilePath) &&
                material.FilePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                return ResourceManager.NormalizePath(material.FilePath);
            }

            if (material is UserMaterial userMat)
            {
                if (!string.IsNullOrEmpty(userMat.FilePath))
                    return ResourceManager.NormalizePath(userMat.FilePath);

                if (!string.IsNullOrEmpty(userMat.VulkanResolveSpvPath))
                    return InferCsPathFromSpv(userMat.VulkanResolveSpvPath);
            }

            return null;
        }

        public static void SyncNodePath(GraphNode? node, Material? material)
        {
            if (node == null || node.ProceduralPrimitive == ProceduralPrimitiveType.None)
                return;

            node.ProceduralRasterizerMaterialPath = ResolveScriptMaterialPath(material);
        }

        public static void ApplySavedMaterial(GraphNode node, StaticMeshComponent smc)
        {
            string? path = node.ProceduralRasterizerMaterialPath;
            if (string.IsNullOrEmpty(path))
                return;

            var loaded = ResourceManager.LoadMaterial(path);
            if (loaded == null)
            {
                Console.WriteLine(
                    $"[ProceduralMaterialPersistence] Failed to load rasterizer material '{path}' for '{node.Name}'.");
                return;
            }

            smc.Material = loaded;
        }

        private static string? InferCsPathFromSpv(string spvPath)
        {
            string normalized = ResourceManager.NormalizePath(spvPath);
            if (normalized.EndsWith(".frag.spv", StringComparison.OrdinalIgnoreCase))
            {
                string withoutExt = normalized[..^".frag.spv".Length];
                return ResourceManager.NormalizePath(withoutExt + ".cs");
            }

            return null;
        }
    }
}
