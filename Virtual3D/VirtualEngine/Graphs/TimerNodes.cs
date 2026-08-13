using Virtual3D.UI;
using System;
using System.Collections.Generic;

namespace Virtual3D.Graphs
{
    [Node("Time")]
    [NodeCategory("Constants")]
    public class TimeNode : MaterialNode
    {
        public TimeNode() : base("Time", "Returns the current game time in seconds.")
        {
            AddOutput("Time", PinType.Float);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this))
            {
                context.TryGetVariable(Outputs[0], out string e);
                return e;
            }

            context.Uniforms.Add("uniform float uTime;");
            string varName = "uTime"; // Directly use uniform or re-assign
            
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Delta Time")]
    [NodeCategory("Constants")]
    public class DeltaTimeNode : MaterialNode
    {
        public DeltaTimeNode() : base("Delta Time", "Returns the time elapsed since the last frame.")
        {
            AddOutput("DT", PinType.Float);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this))
            {
                context.TryGetVariable(Outputs[0], out string e);
                return e;
            }

            context.Uniforms.Add("uniform float uDeltaTime;");
            string varName = "uDeltaTime";
            
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Sin Time")]
    [NodeCategory("Constants")]
    public class SinTimeNode : MaterialNode
    {
        public SinTimeNode() : base("Sin Time", "Returns the sine of the current game time.")
        {
            AddOutput("Sin(T)", PinType.Float);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this))
            {
                context.TryGetVariable(Outputs[0], out string e);
                return e;
            }

            context.Uniforms.Add("uniform float uTime;");
            string varName = $"node_sin_t_{Math.Abs(GetHashCode())}";
            context.AddCode($"    float {varName} = sin(uTime);");
            
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Cos Time")]
    [NodeCategory("Constants")]
    public class CosTimeNode : MaterialNode
    {
        public CosTimeNode() : base("Cos Time", "Returns the cosine of the current game time.")
        {
            AddOutput("Cos(T)", PinType.Float);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this))
            {
                context.TryGetVariable(Outputs[0], out string e);
                return e;
            }

            context.Uniforms.Add("uniform float uTime;");
            string varName = $"node_cos_t_{Math.Abs(GetHashCode())}";
            context.AddCode($"    float {varName} = cos(uTime);");
            
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }
}
