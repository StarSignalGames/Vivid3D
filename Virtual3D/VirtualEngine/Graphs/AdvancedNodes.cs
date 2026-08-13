using System;
using Virtual3D.UI;

namespace Virtual3D.Graphs
{
    [Node("Triplanar Mapping")]
    [NodeCategory("Textures")]
    public class TriplanarMappingNode : MaterialNode
    {
        public TriplanarMappingNode() : base("Triplanar Mapping", "Maps a texture onto an object from three directions, preventing stretching on vertical surfaces.")
        {
            AddInput("Sampler", PinType.Sampler2D);
            AddInput("Position", PinType.Vec3);
            AddInput("Normal", PinType.Vec3);
            AddInput("Tiling", PinType.Float);
            AddInput("Blend", PinType.Float);
            AddOutput("Out", PinType.Vec4);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }

            string sampler = context.GetConnectedVariable(Inputs[0]);
            string pos = context.GetConnectedVariable(Inputs[1]);
            string norm = context.GetConnectedVariable(Inputs[2]);
            string tile = context.GetConnectedVariable(Inputs[3]);
            string blend = context.GetConnectedVariable(Inputs[4]);

            // Defaults
            if (string.IsNullOrEmpty(sampler)) { sampler = "uAlbedoMap"; context.Uniforms.Add("uniform sampler2D uAlbedoMap;"); }
            if (string.IsNullOrEmpty(pos)) pos = "vWorldPos";
            if (string.IsNullOrEmpty(norm)) norm = "vNormal";
            if (string.IsNullOrEmpty(tile)) tile = "1.0";
            if (string.IsNullOrEmpty(blend)) blend = "1.0";

            string varName = $"node_tri_{Math.Abs(GetHashCode())}";
            
            // Triplanar GLSL Logic
            context.AddCode($"    vec3 {varName}_blending = abs({norm});");
            context.AddCode($"    {varName}_blending /= ({varName}_blending.x + {varName}_blending.y + {varName}_blending.z);");
            context.AddCode($"    {varName}_blending = pow({varName}_blending, vec3({blend}));");
            context.AddCode($"    {varName}_blending /= ({varName}_blending.x + {varName}_blending.y + {varName}_blending.z);");

            context.AddCode($"    vec4 {varName}_x = texture({sampler}, {pos}.zy * {tile});");
            context.AddCode($"    vec4 {varName}_y = texture({sampler}, {pos}.xz * {tile});");
            context.AddCode($"    vec4 {varName}_z = texture({sampler}, {pos}.xy * {tile});");
            
            context.AddCode($"    vec4 {varName} = {varName}_x * {varName}_blending.x + {varName}_y * {varName}_blending.y + {varName}_z * {varName}_blending.z;");

            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }
    [Node("Parallax Mapping")]
    [NodeCategory("Textures")]
    public class ParallaxMappingNode : MaterialNode
    {
        public ParallaxMappingNode() : base("Parallax Mapping", "Simulates depth and self-occlusion in textures based on a heightmap and view direction.")
        {
            AddInput("UV", PinType.Vec2);
            AddInput("HeightMap", PinType.Sampler2D);
            AddInput("ViewDir", PinType.Vec3);
            AddInput("Scale", PinType.Float);
            AddOutput("Out", PinType.Vec2);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }

            context.Functions.Add(@"
vec2 node_parallax(vec2 texCoords, vec3 viewDir, sampler2D heightMap, float scale) {
    const float minLayers = 8.0;
    const float maxLayers = 32.0;
    float numLayers = mix(maxLayers, minLayers, abs(dot(vec3(0.0, 0.0, 1.0), viewDir)));
    float layerDepth = 1.0 / numLayers;
    float currentLayerDepth = 0.0;
    vec2 P = (viewDir.xy / max(viewDir.z, 0.02)) * scale; 
    vec2 deltaTexCoords = P / numLayers;
    vec2  currentTexCoords = texCoords;
    float h = texture(heightMap, currentTexCoords).r;
    while(currentLayerDepth < (1.0 - h)) {
        currentTexCoords -= deltaTexCoords;
        h = texture(heightMap, currentTexCoords).r;
        currentLayerDepth += layerDepth;
    }
    return currentTexCoords;
}");

            string uv = context.GetConnectedVariable(Inputs[0]);
            string hmap = context.GetConnectedVariable(Inputs[1]);
            string vdir = context.GetConnectedVariable(Inputs[2]);
            string scale = context.GetConnectedVariable(Inputs[3]);

            if (string.IsNullOrEmpty(uv)) uv = "vTexCoord";
            if (string.IsNullOrEmpty(hmap)) { hmap = "uAlbedoMap"; context.Uniforms.Add("uniform sampler2D uAlbedoMap;"); }
            if (string.IsNullOrEmpty(vdir)) vdir = "vNormal"; 
            if (string.IsNullOrEmpty(scale)) scale = "0.05";

            string varName = $"node_parallax_{Math.Abs(GetHashCode())}";
            context.AddCode($"    vec2 {varName} = node_parallax({uv}, {vdir}, {hmap}, {scale});");

            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }
}
