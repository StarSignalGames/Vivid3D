using System;
using Virtual3D.UI;
using System.Collections.Generic;
using Virtual3D.Draw;

namespace Virtual3D.Graphs
{
    [Node("Texture 2D Asset")]
    [NodeCategory("Textures")]
    public class TextureAssetNode : MaterialNode
    {
        public string TexturePath { get; set; } = "Default/White.png";
        
        public TextureAssetNode() : base("Texture 2D Asset", "References a 2D texture asset from the project files.")
        {
            AddOutput("Sampler", PinType.Sampler2D);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }

            string uniformName = $"uTex_{Math.Abs(GetHashCode())}";
            context.Samplers[uniformName] = TexturePath;

            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], uniformName);
            return uniformName;
        }
    }

    [Node("Texture Sample")]
    [NodeCategory("Textures")]
    public class TextureSampleNode : MaterialNode
    {
        public TextureSampleNode() : base("Texture Sample", "Samples a texture using UV coordinates and returns color components.")
        {
            AddInput("Sampler", PinType.Sampler2D);
            AddInput("UV", PinType.Vec2);
            AddOutput("RGBA", PinType.Vec4);
            AddOutput("RGB", PinType.Vec3);
            AddOutput("R", PinType.Float);
            AddOutput("G", PinType.Float);
            AddOutput("B", PinType.Float);
            AddOutput("A", PinType.Float);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }

            string sampler = context.GetConnectedVariable(Inputs[0]);
            string uv = context.GetConnectedVariable(Inputs[1]);

            // Default UV to vTexCoord
            if (string.IsNullOrEmpty(uv) || uv == "vec2(0.0)")
            {
                uv = "vTexCoord";
            }

            // Fallback for sampler if not connected
            if (string.IsNullOrEmpty(sampler))
            {
                sampler = "uAlbedoMap"; // Default engine sampler
                context.Uniforms.Add("uniform sampler2D uAlbedoMap;");
            }

            string varName = $"node_sample_{Math.Abs(GetHashCode())}";
            string sampleExpr = Renderer.IsVulkan
                ? $"textureGrad({sampler}, {uv}, duv_dx, duv_dy)"
                : $"texture({sampler}, {uv})";
            context.AddCode($"    vec4 {varName} = {sampleExpr};");

            if (Renderer.IsVulkan)
            {
                context.AddCode($"    ivec2 {varName}_size = textureSize({sampler}, 0);");
                context.AddCode($"    vec2 {varName}_dx = duv_dx * vec2({varName}_size);");
                context.AddCode($"    vec2 {varName}_dy = duv_dy * vec2({varName}_size);");
                context.AddCode($"    float {varName}_maxD = max(dot({varName}_dx, {varName}_dx), dot({varName}_dy, {varName}_dy));");
                context.AddCode($"    float {varName}_lod = max(0.0, 0.5 * log2({varName}_maxD));");
                context.AddCode($"    {varName}.a = clamp({varName}.a * (1.0 + {varName}_lod * 0.75), 0.0, 1.0);");
            }

            context.RegisterVariable(Outputs[0], varName);
            context.RegisterVariable(Outputs[1], $"{varName}.rgb");
            context.RegisterVariable(Outputs[2], $"{varName}.r");
            context.RegisterVariable(Outputs[3], $"{varName}.g");
            context.RegisterVariable(Outputs[4], $"{varName}.b");
            context.RegisterVariable(Outputs[5], $"{varName}.a");

            context.MarkCompiled(this);
            return varName;
        }
    }

    [Node("CubeMap Sample")]
    [NodeCategory("Textures")]
    public class CubeMapSampleNode : MaterialNode
    {
        public CubeMapSampleNode() : base("CubeMap Sample", "Samples a 3D CubeMap texture using a direction vector.")
        {
            AddInput("Sampler", PinType.SamplerCube);
            AddInput("Dir", PinType.Vec3);
            AddOutput("Out", PinType.Vec4);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }

            string sampler = context.GetConnectedVariable(Inputs[0]);
            string dir = context.GetConnectedVariable(Inputs[1]);

            if (string.IsNullOrEmpty(sampler))
            {
                sampler = "uPrefilterMap";
                context.Uniforms.Add("uniform samplerCube uPrefilterMap;");
            }

            string varName = $"node_cube_{Math.Abs(GetHashCode())}";
            context.AddCode($"    vec4 {varName} = texture({sampler}, {dir});");

            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Scene Color")]
    [NodeCategory("Textures")]
    public class SceneColorNode : MaterialNode
    {
        public SceneColorNode() : base("Scene Color", "Returns the color of the scene buffer at the current screen pixel.")
        {
            AddOutput("Color", PinType.Vec4);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            
            string varName = $"node_scene_color_{Math.Abs(GetHashCode())}";
            context.AddCode($"    vec4 {varName} = texture(uColorMap, vTexCoord);");
            
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Scene Texture")]
    [NodeCategory("Textures")]
    public class SceneTextureNode : MaterialNode
    {
        public SceneTextureNode() : base("Scene Texture", "Provides the raw sampler for the scene color buffer.")
        {
            AddOutput("Sampler", PinType.Sampler2D);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            
            // Just return the uniform name
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], "uColorMap");
            return "uColorMap";
        }
    }
}
