using System;
using System.Collections.Generic;
using Silk.NET.Vulkan;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    public class MaterialCustom : Material
    {
        public Dictionary<string, Tex2D> Textures { get; } = new Dictionary<string, Tex2D>();
        public Dictionary<string, float> Parameters { get; } = new Dictionary<string, float>();
        
        public DescriptorSet CustomDescriptorSet { get; set; }
        public byte[] CustomShaderBytecode { get; set; }

        public MaterialCustom(Pipeline pipeline, PipelineLayout layout, DescriptorSet descriptorSet, byte[] bytecode)
            : base(null)
        {
            Name = "MaterialCustom";
            Pipeline = pipeline;
            PipelineLayout = layout;
            CustomDescriptorSet = descriptorSet;
            CustomShaderBytecode = bytecode;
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

            if (CustomDescriptorSet.Handle != 0 && PipelineLayout.Handle != 0)
            {
                var ds = CustomDescriptorSet;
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
            
            int unit = 0;
            foreach (var tex in Textures)
            {
                if (tex.Value != null)
                {
                    tex.Value.Use(OpenTK.Graphics.OpenGL4.TextureUnit.Texture0 + unit);
                    Shader.SetInt(tex.Key, unit);
                    unit++;
                }
            }

            foreach (var param in Parameters)
            {
                Shader.SetFloat(param.Key, param.Value);
            }
        }
    }
}
