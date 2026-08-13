using Virtual3D.UI;
using System;
using System.Collections.Generic;

namespace Virtual3D.Graphs
{
    [Node("Pi")]
    [NodeCategory("Constants")]
    public class PiNode : MaterialNode
    {
        public PiNode() : base("Pi", "Returns the mathematical constant Pi (3.14159...).") { AddOutput("Value", PinType.Float); }
        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string varName = $"node_pi_{Math.Abs(GetHashCode())}";
            context.AddCode($"    float {varName} = 3.14159265359;");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Tau")]
    [NodeCategory("Constants")]
    public class TauNode : MaterialNode
    {
        public TauNode() : base("Tau", "Returns the mathematical constant Tau (6.28318...). Equivalent to 2 * Pi.") { AddOutput("Value", PinType.Float); }
        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string varName = $"node_tau_{Math.Abs(GetHashCode())}";
            context.AddCode($"    float {varName} = 6.28318530718;");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("E (Euler's Number)")]
    [NodeCategory("Constants")]
    public class ENode : MaterialNode
    {
        public ENode() : base("E", "Returns Euler's number (2.71828...). The base of the natural logarithm.") { AddOutput("Value", PinType.Float); }
        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string varName = $"node_e_{Math.Abs(GetHashCode())}";
            context.AddCode($"    float {varName} = 2.71828182846;");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }
}
