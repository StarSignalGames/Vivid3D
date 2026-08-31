using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.World;
using Virtual3D.Core;

namespace Virtual3D.Draw
{
    /// <summary>
    /// A material compiled from a graph node, running exclusively on the Vulkan path.
    /// All texture/uniform binding is handled by VulkanRasterManager via descriptor sets —
    /// the Apply() override is intentionally a no-op.
    /// </summary>
    public class UserMaterial : Material
    {
        /// <summary>
        /// Custom textures declared in the material graph (name → Tex2D).
        /// Written by the generated subclass constructor and Apply override.
        /// Read by VulkanRasterManager.UpdateCustomDescriptorSetsForMaterial.
        /// </summary>
        public Dictionary<string, Tex2D> Textures { get; } = new Dictionary<string, Tex2D>();

        /// <summary>
        /// For post-process materials, this is the scene color texture bound to uColorMap.
        /// </summary>
        public Tex2D? PostProcessSource { get; set; }

        /// <summary>Time accumulator, exposed to shaders as uTime.</summary>
        public float Time { get; set; } = 0.0f;

        /// <summary>
        /// Path to the compiled SPIR-V resolve shader (.frag.spv) for this material.
        /// Set by SMaterialEditor after a successful compile. Used by VulkanRasterManager
        /// to route the correct per-material resolve pipeline.
        /// </summary>
        public string? VulkanResolveSpvPath { get; set; }

        /// <summary>
        /// Path to the compiled SPIR-V closest hit shader (.rchit.spv) for this material.
        /// Set by SMaterialEditor after a successful compile.
        /// </summary>
        public string? VulkanChitSpvPath { get; set; }

        /// <summary>
        /// When true, this material uses Material Output (Simple) and is alpha-blended after
        /// deferred lighting instead of G-buffer cutout/dither.
        /// </summary>
        public bool UsesAlphaBlend { get; set; }

        /// <summary>SPIR-V for the forward alpha-blend pass (Simple materials only).</summary>
        public string? VulkanForwardAlphaSpvPath { get; set; }

        /// <summary>
        /// When true, a screen-space refraction pass runs after opaque+sky+particles.
        /// Distorts the grabbed HDR using this material's normal. The forward alpha-blend
        /// pass is skipped so the grab is not composited with an undistorted see-through.
        /// Colored-shadow transmittance from Transparent Path is unchanged.
        /// </summary>
        public bool UsesRefraction { get; set; }

        /// <summary>SPIR-V for the screen-space refraction pass.</summary>
        public string? VulkanRefractionSpvPath { get; set; }

        /// <summary>
        /// SPIR-V for point-light cubemap colored-shadow transmittance (Transparent Path).
        /// Writes tinted T into the color cube alongside D32 depth.
        /// </summary>
        public string? VulkanShadowColorSpvPath { get; set; }

        /// <summary>
        /// When true, back faces are culled in raster/forward paths.
        /// When false, material is rendered double-sided.
        /// </summary>
        public bool CullBackface { get; set; } = true;

        // -----------------------------------------------------------------------
        // Constructors
        // -----------------------------------------------------------------------

        /// <summary>
        /// Vulkan path: pass the compiled .frag.spv path directly. No GL Shader object needed.
        /// </summary>
        public UserMaterial(string vulkanResolveSpvPath) : base(null)
        {
            VulkanResolveSpvPath = vulkanResolveSpvPath;
            Name = "UserMaterial";
        }

        public UserMaterial(string vulkanResolveSpvPath, string vulkanChitSpvPath) : base(null)
        {
            VulkanResolveSpvPath = vulkanResolveSpvPath;
            VulkanChitSpvPath = vulkanChitSpvPath;
            Name = "UserMaterial";
        }

        /// <summary>
        /// Default constructor for subclasses that embed the SPV path at compile time.
        /// </summary>
        protected UserMaterial() : base(null)
        {
            Name = "UserMaterial";
        }

        // -----------------------------------------------------------------------
        // Apply — intentional no-op on the Vulkan path
        // -----------------------------------------------------------------------

        /// <summary>
        /// On the Vulkan path all per-object uniform data (matrices, textures, custom params)
        /// is pushed via push constants and descriptor sets inside VulkanRasterManager.
        /// This method is kept for API compatibility only.
        /// </summary>
        public override void Apply(Matrix4 model, Matrix4 view, Matrix4 projection, Matrix4 prevModel)
        {
            // No-op: VulkanRasterManager handles all binding via descriptor sets.
        }
    }
}
