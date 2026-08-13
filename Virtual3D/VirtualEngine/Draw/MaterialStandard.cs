using System;
using Silk.NET.Vulkan;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    public class MaterialStandard : Material
    {
        public Vector4 AlbedoColor { get; set; } = Vector4.One;
        public float Metallic { get; set; } = 0.85f;
        public float Roughness { get; set; } = 0.2f;
        public float AO { get; set; } = 1.0f;

        public Tex2D? AlbedoMap { get; set; }
        public Tex2D? NormalMap { get; set; }
        public Tex2D? MetallicMap { get; set; }
        public Tex2D? RoughnessMap { get; set; }

        public DescriptorSet MaterialDescriptorSet { get; set; }

        public MaterialStandard(Pipeline pipeline, PipelineLayout layout, DescriptorSet descriptorSet)
            : base(null)
        {
            Name = "MaterialStandard";
            Pipeline = pipeline;
            PipelineLayout = layout;
            MaterialDescriptorSet = descriptorSet;
        }

        public override unsafe void Bind(CommandBuffer cmdBuffer)
        {
            var context = VulkanRTManager.Current?.Context;
            if (context == null) return;

            var vk = context.Vk;

            if (Pipeline.Handle != 0)
            {
                vk.CmdBindPipeline(cmdBuffer, PipelineBindPoint.Graphics, Pipeline);
            }

            if (MaterialDescriptorSet.Handle != 0 && PipelineLayout.Handle != 0)
            {
                var ds = MaterialDescriptorSet;
                vk.CmdBindDescriptorSets(
                    cmdBuffer,
                    PipelineBindPoint.Graphics,
                    PipelineLayout,
                    1,
                    1,
                    &ds,
                    0,
                    null
                );
            }
        }

        public override void Apply(Matrix4 model, Matrix4 view, Matrix4 projection, Matrix4 prevModel)
        {
            // Legacy / OpenGL Fallback
            if (Shader == null) return;
            Shader.Use();
            Shader.SetVector4("uAlbedoColor", AlbedoColor);
            Shader.SetFloat("uMetallic", Metallic);
            Shader.SetFloat("uRoughness", Roughness);
            Shader.SetFloat("uAO", AO);

            if (AlbedoMap != null)
            {
                AlbedoMap.Use(OpenTK.Graphics.OpenGL4.TextureUnit.Texture0);
                Shader.SetInt("uAlbedoMap", 0);
            }
            if (NormalMap != null)
            {
                NormalMap.Use(OpenTK.Graphics.OpenGL4.TextureUnit.Texture1);
                Shader.SetInt("uNormalMap", 1);
            }
        }
    }
}
