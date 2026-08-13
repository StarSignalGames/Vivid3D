using System;
using Virtual3D.UI;
using OpenTK.Mathematics;

namespace Virtual3D.Graphs
{
    [Node("Panner")]
    [NodeCategory("UV")]
    public class PannerNode : MaterialNode
    {
        public PannerNode() : base("Panner", "Scrolls UV coordinates over time using a speed vector.")
        {
            AddInput("UV", PinType.Vec2, "vTexCoord", "UV");
            AddInput("Speed", PinType.Vec2, "vec2(0.1)", "0.1");
            AddInput("Time", PinType.Float, "uTime", "Time");
            AddOutput("Out", PinType.Vec2);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }

            string uv = context.GetConnectedVariable(Inputs[0]);
            string speed = context.GetConnectedVariable(Inputs[1]);
            string time = context.GetConnectedVariable(Inputs[2]);

            // Ensure uTime is declared if used (either connected or via default)
            if (time.Contains("uTime"))
            {
                context.Uniforms.Add("uniform float uTime;");
            }

            string varName = $"node_pan_{Math.Abs(GetHashCode())}";
            context.AddCode($"    vec2 {varName} = {uv} + {speed} * {time};");
            
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Rotator")]
    [NodeCategory("UV")]
    public class RotatorNode : MaterialNode
    {
        public RotatorNode() : base("Rotator", "Rotates UV coordinates around an anchor point.")
        {
            AddInput("UV", PinType.Vec2, "vTexCoord", "UV");
            AddInput("Anchor", PinType.Vec2, "vec2(0.5)", "0.5");
            AddInput("Rotation", PinType.Float, "0.0", "0.0");
            AddOutput("Out", PinType.Vec2);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }

            string uv = context.GetConnectedVariable(Inputs[0]);
            string anchor = context.GetConnectedVariable(Inputs[1]);
            string rot = context.GetConnectedVariable(Inputs[2]);

            string varName = $"node_rot_{Math.Abs(GetHashCode())}";
            context.AddCode($"    float s = sin({rot});");
            context.AddCode($"    float c = cos({rot});");
            context.AddCode($"    mat2 rotMat = mat2(c, -s, s, c);");
            context.AddCode($"    vec2 {varName} = rotMat * ({uv} - {anchor}) + {anchor};");

            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Tiling And Offset")]
    [NodeCategory("UV")]
    public class TilingAndOffsetNode : MaterialNode
    {
        public TilingAndOffsetNode() : base("Tiling And Offset", "Scales and offsets UV coordinates for tiling textures.")
        {
            AddInput("UV", PinType.Vec2, "vTexCoord", "UV");
            AddInput("Tiling", PinType.Vec2, "vec2(1.0)", "1.0");
            AddInput("Offset", PinType.Vec2, "vec2(0.0)", "0.0");
            AddOutput("Out", PinType.Vec2);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }

            string uv = context.GetConnectedVariable(Inputs[0]);
            string tiling = context.GetConnectedVariable(Inputs[1]);
            string offset = context.GetConnectedVariable(Inputs[2]);

            string varName = $"node_tileoff_{Math.Abs(GetHashCode())}";
            context.AddCode($"    vec2 {varName} = {uv} * {tiling} + {offset};");

            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Flipbook")]
    [NodeCategory("UV")]
    public class FlipbookNode : MaterialNode
    {
        public FlipbookNode() : base("Flipbook", "Samples a sprite sheet animation by selecting a tile index.")
        {
            AddInput("UV", PinType.Vec2, "vTexCoord", "UV");
            AddInput("Width", PinType.Float, "4.0", "4");
            AddInput("Height", PinType.Float, "4.0", "4");
            AddInput("Tile", PinType.Float, "0.0", "0");
            AddOutput("Out", PinType.Vec2);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }

            string uv = context.GetConnectedVariable(Inputs[0]);
            string w = context.GetConnectedVariable(Inputs[1]);
            string h = context.GetConnectedVariable(Inputs[2]);
            string t = context.GetConnectedVariable(Inputs[3]);

            string varName = $"node_flip_{Math.Abs(GetHashCode())}";
            context.AddCode($"    float tileX = mod({t}, {w});");
            context.AddCode($"    float tileY = floor({t} / {w});");
            context.AddCode($"    vec2 {varName} = ({uv} + vec2(tileX, {h} - 1.0 - tileY)) / vec2({w}, {h});");

            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Screen UV")]
    [NodeCategory("UV")]
    public class ScreenUVNode : MaterialNode
    {
        public ScreenUVNode() : base("Screen UV", "Returns the normalized (0-1) screen coordinates, ideal for post-processing.")
        {
            AddOutput("UV", PinType.Vec2);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], "vTexCoord");
            return "vTexCoord";
        }
    }
}
