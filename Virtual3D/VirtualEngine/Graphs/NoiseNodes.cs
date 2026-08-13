using System;
using Virtual3D.UI;

namespace Virtual3D.Graphs
{
    public static class NoiseGLSL
    {
        public const string HashCode = @"
float node_hash(vec2 p) {
    p = fract(p * vec2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return fract(p.x * p.y);
}";

        public const string NoiseCode = @"
float node_noise(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = node_hash(i);
    float b = node_hash(i + vec2(1.0, 0.0));
    float c = node_hash(i + vec2(0.0, 1.0));
    float d = node_hash(i + vec2(1.0, 1.0));
    return mix(mix(a, b, f.x), mix(c, d, f.x), f.y);
}";

        public const string VoronoiCode = @"
vec3 node_voronoi(vec2 x) {
    vec2 n = floor(x);
    vec2 f = fract(x);
    vec2 mg, mr;
    float md = 8.0;
    for (int j=-1; j<=1; j++) {
        for (int i=-1; i<=1; i++) {
            vec2 g = vec2(float(i),float(j));
            vec2 o = vec2(node_hash(n + g));
            vec2 r = g + o - f;
            float d = dot(r,r);
            if (d < md) {
                md = d;
                mr = r;
                mg = g;
            }
        }
    }
    return vec3(sqrt(md), mr);
}";
    }

    [Node("White Noise")]
    [NodeCategory("Noise")]
    public class WhiteNoiseNode : MaterialNode
    {
        public WhiteNoiseNode() : base("White Noise", "Generates a pseudo-random value between 0 and 1 based on the input coordinates.")
        {
            AddInput("In", PinType.Vec2, "vTexCoord", "UV");
            AddOutput("Out", PinType.Float);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            context.Functions.Add(NoiseGLSL.HashCode);
            string input = context.GetConnectedVariable(Inputs[0]);
            string varName = $"node_wnoise_{Math.Abs(GetHashCode())}";
            context.AddCode($"    float {varName} = node_hash({input});");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Gradient Noise")]
    [NodeCategory("Noise")]
    public class GradientNoiseNode : MaterialNode
    {
        public GradientNoiseNode() : base("Gradient Noise", "Generates a smooth, continuous pseudo-random noise pattern.")
        {
            AddInput("UV", PinType.Vec2, "vTexCoord", "UV");
            AddInput("Scale", PinType.Float, "5.0", "5.0");
            AddOutput("Out", PinType.Float);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            context.Functions.Add(NoiseGLSL.HashCode);
            context.Functions.Add(NoiseGLSL.NoiseCode);
            string uv = context.GetConnectedVariable(Inputs[0]);
            string scale = context.GetConnectedVariable(Inputs[1]);
            string varName = $"node_gnoise_{Math.Abs(GetHashCode())}";
            context.AddCode($"    float {varName} = node_noise({uv} * {scale});");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Voronoi Noise")]
    [NodeCategory("Noise")]
    public class VoronoiNoiseNode : MaterialNode
    {
        public VoronoiNoiseNode() : base("Voronoi Noise", "Generates a cellular noise pattern based on the distance to random points.")
        {
            AddInput("UV", PinType.Vec2, "vTexCoord", "UV");
            AddInput("Scale", PinType.Float, "5.0", "5.0");
            AddOutput("Out", PinType.Float);
            AddOutput("Cells", PinType.Vec2);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            context.Functions.Add(NoiseGLSL.HashCode);
            context.Functions.Add(NoiseGLSL.VoronoiCode);
            string uv = context.GetConnectedVariable(Inputs[0]);
            string scale = context.GetConnectedVariable(Inputs[1]);
            string varName = $"node_vor_{Math.Abs(GetHashCode())}";
            context.AddCode($"    vec3 {varName}_raw = node_voronoi({uv} * {scale});");
            context.AddCode($"    float {varName}_dist = {varName}_raw.x;");
            context.AddCode($"    vec2 {varName}_cells = {varName}_raw.yz;");
            
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], $"{varName}_dist");
            context.RegisterVariable(Outputs[1], $"{varName}_cells");
            return $"{varName}_dist";
        }
    }
}
