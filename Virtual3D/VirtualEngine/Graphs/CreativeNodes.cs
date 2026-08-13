using System;
using Virtual3D.UI;

namespace Virtual3D.Graphs
{
    public static class CreativeGLSL
    {
        public const string DitherCode = @"
float node_dither4x4(vec2 screenPos, float value) {
    mat4 bayer = mat4(
        0.0/16.0, 8.0/16.0, 2.0/16.0, 10.0/16.0,
        12.0/16.0, 4.0/16.0, 14.0/16.0, 6.0/16.0,
        3.0/16.0, 11.0/16.0, 1.0/16.0, 9.0/16.0,
        15.0/16.0, 7.0/16.0, 13.0/16.0, 5.0/16.0
    );
    int x = int(mod(screenPos.x, 4.0));
    int y = int(mod(screenPos.y, 4.0));
    return step(bayer[x][y], value);
}";

        public const string HSVCode = @"
vec3 node_rgb2hsv(vec3 c) {
    vec4 K = vec4(0.0, -1.0 / 3.0, 2.0 / 3.0, -1.0);
    vec4 p = mix(vec4(c.bg, K.wz), vec4(c.gb, K.xy), step(c.b, c.g));
    vec4 q = mix(vec4(p.xyw, c.r), vec4(c.r, p.yzx), step(p.x, c.r));
    float d = q.x - min(q.w, q.y);
    float e = 1.0e-10;
    return vec3(abs(q.z + (q.w - q.y) / (6.0 * d + e)), d / (q.x + e), q.x);
}
vec3 node_hsv2rgb(vec3 c) {
    vec4 K = vec4(1.0, 2.0 / 3.0, 1.0 / 3.0, 3.0);
    vec3 p = abs(fract(c.xxx + K.xyz) * 6.0 - K.www);
    return c.z * mix(K.xxx, clamp(p - K.xxx, 0.0, 1.0), c.y);
}";

        public const string BlurCode = @"
vec4 node_gaussian_blur(sampler2D tex, vec2 uv, float amount) {
    vec2 texSize = vec2(textureSize(tex, 0));
    vec2 invSize = 1.0 / texSize;
    vec4 color = vec4(0.0);
    float totalWeight = 0.0;
    for (int x = -2; x <= 2; x++) {
        for (int y = -2; y <= 2; y++) {
            float weight = exp(-(float(x*x + y*y)) / (2.0 * 1.0 * 1.0));
            color += texture(tex, uv + vec2(x, y) * invSize * amount) * weight;
            totalWeight += weight;
        }
    }
    return color / totalWeight;
}";
    }

    [Node("Ordered Dither")]
    [NodeCategory("Creative")]
    public class OrderedDitherNode : MaterialNode
    {
        public OrderedDitherNode() : base("Ordered Dither", "Applies a 4x4 Bayer matrix dither pattern to the input.")
        {
            AddInput("In", PinType.Float, "0.5", "0.5");
            AddOutput("Out", PinType.Float);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            context.Functions.Add(CreativeGLSL.DitherCode);
            string val = context.GetConnectedVariable(Inputs[0]);
            string varName = $"node_dither_{Math.Abs(GetHashCode())}";
            context.AddCode($"    float {varName} = node_dither4x4(gl_FragCoord.xy, {val});");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("MatCap")]
    [NodeCategory("Creative")]
    public class MatCapNode : MaterialNode
    {
        public MatCapNode() : base("MatCap", "Applies a Material Capture (MatCap) texture based on the surface normal.")
        {
            AddInput("Sampler", PinType.Sampler2D);
            AddInput("Normal", PinType.Vec3);
            AddOutput("Out", PinType.Vec3);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            
            string sampler = context.GetConnectedVariable(Inputs[0]);
            string norm = context.GetConnectedVariable(Inputs[1]);

            if (string.IsNullOrEmpty(sampler)) { sampler = "uAlbedoMap"; context.Uniforms.Add("uniform sampler2D uAlbedoMap;"); }
            if (string.IsNullOrEmpty(norm)) norm = "vNormal";

            string varName = $"node_matcap_{Math.Abs(GetHashCode())}";
            context.AddCode($"    vec3 {varName}_n = normalize({norm});");
            // Simple view-space normal mapping for MatCap
            context.AddCode($"    vec2 {varName}_uv = {varName}_n.xy * 0.5 + 0.5;");
            context.AddCode($"    vec3 {varName} = texture({sampler}, {varName}_uv).rgb;");

            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Posterize")]
    [NodeCategory("Creative")]
    public class PosterizeNode : MaterialNode
    {
        public PosterizeNode() : base("Posterize", "Reduces the number of colors in an image by quantizing the input into discrete steps.")
        {
            AddInput("In", PinType.Wildcard, "vec4(1.0)", "In");
            AddInput("Steps", PinType.Float, "4.0", "4.0");
            AddOutput("Out", PinType.Wildcard);
        }

        public override void OnPinConnected(EditorPin pin, EditorPin otherPin)
        {
            if (pin.Name != "Steps" && otherPin.Type != PinType.Wildcard)
            {
                Inputs[0].Type = otherPin.Type;
                Outputs[0].Type = otherPin.Type;
            }
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }

            string val = context.GetConnectedVariable(Inputs[0]);
            string steps = context.GetConnectedVariable(Inputs[1]);

            string varName = $"node_post_{Math.Abs(GetHashCode())}";
            string typeName = Inputs[0].Type == PinType.Float ? "float" : Inputs[0].Type.ToString().ToLower();
            if (Inputs[0].Type == PinType.Wildcard) typeName = "vec4";

            context.AddCode($"    {typeName} {varName} = floor({val} * {steps}) / {steps};");

            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Normal from Height")]
    [NodeCategory("Creative")]
    public class NormalFromHeightNode : MaterialNode
    {
        public NormalFromHeightNode() : base("Normal from Height", "Generates a surface normal from a grayscale height input using partial derivatives.")
        {
            AddInput("Height", PinType.Float, "0.0", "Height");
            AddInput("Strength", PinType.Float, "1.0", "1.0");
            AddOutput("Out", PinType.Vec3);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }

            string h = context.GetConnectedVariable(Inputs[0]);
            string strength = context.GetConnectedVariable(Inputs[1]);

            string varName = $"node_nfh_{Math.Abs(GetHashCode())}";
            context.AddCode($"    vec3 {varName} = normalize(vec3(-dFdx({h}) * {strength}, -dFdy({h}) * {strength}, 1.0));");

            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("UV Distortion")]
    [NodeCategory("Creative")]
    public class UVDistortionNode : MaterialNode
    {
        public UVDistortionNode() : base("UV Distortion", "Distorts the input UV coordinates by an offset vector and strength.")
        {
            AddInput("UV", PinType.Vec2, "vTexCoord", "UV");
            AddInput("Offset", PinType.Vec2, "vec2(0.0)", "Offset");
            AddInput("Strength", PinType.Float, "1.0", "1.0");
            AddOutput("Out", PinType.Vec2);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }

            string uv = context.GetConnectedVariable(Inputs[0]);
            string offset = context.GetConnectedVariable(Inputs[1]);
            string strength = context.GetConnectedVariable(Inputs[2]);

            string varName = $"node_uvdist_{Math.Abs(GetHashCode())}";
            context.AddCode($"    vec2 {varName} = {uv} + {offset} * {strength};");

            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("HSV")]
    [NodeCategory("Creative")]
    public class HSVNode : MaterialNode
    {
        public HSVNode() : base("HSV", "Adjusts the Hue, Saturation, and Value of an RGB input.")
        {
            AddInput("In", PinType.Vec3, "vec3(1.0)", "RGB");
            AddInput("Hue", PinType.Float, "0.0", "0.0");
            AddInput("Sat", PinType.Float, "1.0", "1.0");
            AddInput("Val", PinType.Float, "1.0", "1.0");
            AddOutput("Out", PinType.Vec3);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            context.Functions.Add(CreativeGLSL.HSVCode);

            string rgb = context.GetConnectedVariable(Inputs[0]);
            string h = context.GetConnectedVariable(Inputs[1]);
            string s = context.GetConnectedVariable(Inputs[2]);
            string v = context.GetConnectedVariable(Inputs[3]);

            string varName = $"node_hsv_{Math.Abs(GetHashCode())}";
            context.AddCode($"    vec3 {varName}_hsv = node_rgb2hsv({rgb});");
            context.AddCode($"    {varName}_hsv.x += {h};");
            context.AddCode($"    {varName}_hsv.y *= {s};");
            context.AddCode($"    {varName}_hsv.z *= {v};");
            context.AddCode($"    vec3 {varName} = node_hsv2rgb({varName}_hsv);");

            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Distance Fade")]
    [NodeCategory("Creative")]
    public class DistanceFadeNode : MaterialNode
    {
        public DistanceFadeNode() : base("Distance Fade", "Returns a gradient value based on the distance between the camera and the pixel.")
        {
            AddInput("Near", PinType.Float, "0.0", "0.0");
            AddInput("Far", PinType.Float, "100.0", "100.0");
            AddOutput("Out", PinType.Float);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }

            string near = context.GetConnectedVariable(Inputs[0]);
            string far = context.GetConnectedVariable(Inputs[1]);

            string varName = $"node_dfade_{Math.Abs(GetHashCode())}";
            context.AddCode($"    float {varName}_dist = length(uCamPos - vWorldPos);");
            context.AddCode($"    float {varName} = clamp(({varName}_dist - {near}) / ({far} - {near}), 0.0, 1.0);");

            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Static Switch")]
    [NodeCategory("Creative")]
    public class StaticSwitchNode : MaterialNode
    {
        public StaticSwitchNode() : base("Static Switch", "Switches between two inputs based on a boolean-like float value (True if >= 0.5).")
        {
            AddInput("True", PinType.Wildcard, "vec4(1.0)", "True");
            AddInput("False", PinType.Wildcard, "vec4(0.0)", "False");
            AddInput("Switch", PinType.Float, "0.5", "0.5");
            AddOutput("Out", PinType.Wildcard);
        }

        public override void OnPinConnected(EditorPin pin, EditorPin otherPin)
        {
            if (pin.Name != "Switch" && otherPin.Type != PinType.Wildcard)
            {
                foreach (var p in Inputs) if (p.Name != "Switch") p.Type = otherPin.Type;
                Outputs[0].Type = otherPin.Type;
            }
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }

            string t = context.GetConnectedVariable(Inputs[0]);
            string f = context.GetConnectedVariable(Inputs[1]);
            string s = context.GetConnectedVariable(Inputs[2]);

            string varName = $"node_switch_{Math.Abs(GetHashCode())}";
            string typeName = Outputs[0].Type == PinType.Wildcard ? "vec4" : (Outputs[0].Type == PinType.Float ? "float" : Outputs[0].Type.ToString().ToLower());

            context.AddCode($"    {typeName} {varName} = mix({f}, {t}, step(0.5, {s}));");

            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Gaussian Blur")]
    [NodeCategory("Creative")]
    public class GaussianBlurNode : MaterialNode
    {
        public GaussianBlurNode() : base("Gaussian Blur", "Applies a Gaussian blur to the input texture sampler.")
        {
            AddInput("Sampler", PinType.Sampler2D);
            AddInput("UV", PinType.Vec2, "vTexCoord", "UV");
            AddInput("Amount", PinType.Float, "1.0", "1.0");
            AddOutput("Out", PinType.Vec4);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            context.Functions.Add(CreativeGLSL.BlurCode);

            string sampler = context.GetConnectedVariable(Inputs[0]);
            string uv = context.GetConnectedVariable(Inputs[1]);
            string amount = context.GetConnectedVariable(Inputs[2]);

            // Fallback for sampler if not connected
            if (string.IsNullOrEmpty(sampler))
            {
                sampler = "uAlbedoMap";
                context.Uniforms.Add("uniform sampler2D uAlbedoMap;");
            }

            string varName = $"node_blur_{Math.Abs(GetHashCode())}";
            context.AddCode($"    vec4 {varName} = node_gaussian_blur({sampler}, {uv}, {amount});");

            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Threshold")]
    [NodeCategory("Creative")]
    public class ThresholdNode : MaterialNode
    {
        public ThresholdNode() : base("Threshold", "Outputs the input if its average value is greater than the threshold, otherwise outputs zero.")
        {
            AddInput("In", PinType.Wildcard, "vec4(1.0)", "In");
            AddInput("Threshold", PinType.Float, "0.5", "0.5");
            AddOutput("Out", PinType.Wildcard);
        }

        public override void OnPinConnected(EditorPin pin, EditorPin otherPin)
        {
            if (pin.Name == "In" && otherPin.Type != PinType.Wildcard)
            {
                Inputs[0].Type = otherPin.Type;
                Outputs[0].Type = otherPin.Type;
            }
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }

            string val = context.GetConnectedVariable(Inputs[0]);
            string threshold = context.GetConnectedVariable(Inputs[1]);

            string varName = $"node_thresh_{Math.Abs(GetHashCode())}";

            // Resolve type name. Fallback to vec4 for wildcard.
            string typeName = Outputs[0].Type switch
            {
                PinType.Float => "float",
                PinType.Vec2 => "vec2",
                PinType.Vec3 => "vec3",
                PinType.Vec4 => "vec4",
                _ => "vec4"
            };

            // Average calculation based on the actual connected type
            string avgCode = Outputs[0].Type switch
            {
                PinType.Vec2 => $"({val}.x + {val}.y) * 0.5",
                PinType.Vec3 => $"({val}.x + {val}.y + {val}.z) * 0.33333",
                PinType.Vec4 => $"({val}.x + {val}.y + {val}.z + {val}.w) * 0.25",
                PinType.Float => val,
                _ => $"({val}.x + {val}.y + {val}.z + {val}.w) * 0.25" // Wildcard fallback
            };

            context.AddCode($"    float {varName}_avg = {avgCode};");
            // Ternary for readability, mix/step also an option but this is clearer for "Threshold" intent
            context.AddCode($"    {typeName} {varName} = ({varName}_avg > {threshold}) ? {val} : {typeName}(0.0);");

            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }
}
