using System;
using System.Collections.Generic;
using Virtual3D.UI;

namespace Virtual3D.Graphs
{
    [Node("Absolute")]
    [NodeCategory("Maths")]
    public class AbsNode : UnaryMathNode { public AbsNode() : base("Absolute", "Returns the absolute (positive) value of the input.", "abs") { } }

    [Node("Sign")]
    [NodeCategory("Maths")]
    public class SignNode : UnaryMathNode { public SignNode() : base("Sign", "Returns -1.0 if the input is negative, 0.0 if zero, and 1.0 if positive.", "sign") { } }

    [Node("Ceiling")]
    [NodeCategory("Maths")]
    public class CeilNode : UnaryMathNode { public CeilNode() : base("Ceiling", "Returns the smallest integer value that is greater than or equal to the input.", "ceil") { } }

    [Node("Floor")]
    [NodeCategory("Maths")]
    public class FloorNode : UnaryMathNode { public FloorNode() : base("Floor", "Returns the largest integer value that is less than or equal to the input.", "floor") { } }

    [Node("Round")]
    [NodeCategory("Maths")]
    public class RoundNode : UnaryMathNode { public RoundNode() : base("Round", "Returns the integer value closest to the input.", "round") { } }

    [Node("Truncate")]
    [NodeCategory("Maths")]
    public class TruncNode : UnaryMathNode { public TruncNode() : base("Truncate", "Returns the integer part of the input, discarding the fractional part.", "trunc") { } }

    [Node("Fraction")]
    [NodeCategory("Maths")]
    public class FracNode : UnaryMathNode { public FracNode() : base("Fraction", "Returns the fractional part of the input (v - floor(v)).", "fract") { } }

    [Node("Minimum")]
    [NodeCategory("Maths")]
    public class MinNode : MaterialNode
    {
        private PinType _type = PinType.Wildcard;
        public MinNode() : base("Minimum", "Returns the smaller of the two inputs.") { AddInput("A", _type); AddInput("B", _type); AddOutput("Out", _type); }

        public override void OnPinConnected(EditorPin pin, EditorPin otherPin)
        {
            if (otherPin.Type != PinType.Wildcard) AdaptType(otherPin.Type);
        }

        private void AdaptType(PinType newType)
        {
            _type = newType;
            foreach (var p in Inputs) p.Type = newType;
            foreach (var p in Outputs) p.Type = newType;
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string a = context.GetConnectedVariable(Inputs[0]);
            string b = context.GetConnectedVariable(Inputs[1]);
            string varName = $"node_min_{Math.Abs(GetHashCode())}";
            string typeName = _type == PinType.Wildcard ? "vec4" : (_type == PinType.Float ? "float" : _type.ToString().ToLower());
            context.AddCode($"    {typeName} {varName} = min({a}, {b});");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Maximum")]
    [NodeCategory("Maths")]
    public class MaxNode : MaterialNode
    {
        private PinType _type = PinType.Wildcard;
        public MaxNode() : base("Maximum", "Returns the larger of the two inputs.") { AddInput("A", _type); AddInput("B", _type); AddOutput("Out", _type); }

        public override void OnPinConnected(EditorPin pin, EditorPin otherPin)
        {
            if (otherPin.Type != PinType.Wildcard) AdaptType(otherPin.Type);
        }

        private void AdaptType(PinType newType)
        {
            _type = newType;
            foreach (var p in Inputs) p.Type = newType;
            foreach (var p in Outputs) p.Type = newType;
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string a = context.GetConnectedVariable(Inputs[0]);
            string b = context.GetConnectedVariable(Inputs[1]);
            string varName = $"node_max_{Math.Abs(GetHashCode())}";
            string typeName = _type == PinType.Wildcard ? "vec4" : (_type == PinType.Float ? "float" : _type.ToString().ToLower());
            context.AddCode($"    {typeName} {varName} = max({a}, {b});");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Step")]
    [NodeCategory("Maths")]
    public class StepNode : MaterialNode
    {
        private PinType _type = PinType.Wildcard;
        public StepNode() : base("Step", "Returns 0.0 if the input is less than the edge, and 1.0 otherwise.") 
        { 
            AddInput("Edge", _type, "0.5", "0.5"); 
            AddInput("In", _type, "0.0", "In"); 
            AddOutput("Out", _type); 
        }

        public override void OnPinConnected(EditorPin pin, EditorPin otherPin)
        {
            if (otherPin.Type != PinType.Wildcard) AdaptType(otherPin.Type);
        }

        private void AdaptType(PinType newType)
        {
            _type = newType;
            foreach (var p in Inputs) p.Type = newType;
            foreach (var p in Outputs) p.Type = newType;
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string edge = context.GetConnectedVariable(Inputs[0]);
            string input = context.GetConnectedVariable(Inputs[1]);
            string varName = $"node_step_{Math.Abs(GetHashCode())}";
            string typeName = _type == PinType.Wildcard ? "vec4" : (_type == PinType.Float ? "float" : _type.ToString().ToLower());
            context.AddCode($"    {typeName} {varName} = step({edge}, {input});");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Smooth Step")]
    [NodeCategory("Maths")]
    public class SmoothStepNode : MaterialNode
    {
        private PinType _type = PinType.Wildcard;
        public SmoothStepNode() : base("Smooth Step", "Returns a smooth Hermite interpolation between 0.0 and 1.0 if the input is in the range [Edge0, Edge1].") 
        { 
            AddInput("Edge0", _type, "0.0", "0.0"); 
            AddInput("Edge1", _type, "1.0", "1.0"); 
            AddInput("In", _type, "0.0", "In"); 
            AddOutput("Out", _type); 
        }

        public override void OnPinConnected(EditorPin pin, EditorPin otherPin)
        {
            if (otherPin.Type != PinType.Wildcard) AdaptType(otherPin.Type);
        }

        private void AdaptType(PinType newType)
        {
            _type = newType;
            foreach (var p in Inputs) p.Type = newType;
            foreach (var p in Outputs) p.Type = newType;
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string e0 = context.GetConnectedVariable(Inputs[0]);
            string e1 = context.GetConnectedVariable(Inputs[1]);
            string i = context.GetConnectedVariable(Inputs[2]);
            string varName = $"node_sstep_{Math.Abs(GetHashCode())}";
            string typeName = _type == PinType.Wildcard ? "vec4" : (_type == PinType.Float ? "float" : _type.ToString().ToLower());
            context.AddCode($"    {typeName} {varName} = smoothstep({e0}, {e1}, {i});");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Clamp")]
    [NodeCategory("Maths")]
    public class ClampNode : MaterialNode
    {
        private PinType _type = PinType.Wildcard;
        public ClampNode() : base("Clamp", "Restricts the input value to the [Min, Max] range.") 
        { 
            AddInput("In", _type, "0.0", "In"); 
            AddInput("Min", _type, "0.0", "0.0"); 
            AddInput("Max", _type, "1.0", "1.0"); 
            AddOutput("Out", _type); 
        }

        public override void OnPinConnected(EditorPin pin, EditorPin otherPin)
        {
            if (otherPin.Type != PinType.Wildcard) AdaptType(otherPin.Type);
        }

        private void AdaptType(PinType newType)
        {
            _type = newType;
            foreach (var p in Inputs) p.Type = newType;
            foreach (var p in Outputs) p.Type = newType;
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string i = context.GetConnectedVariable(Inputs[0]);
            string min = context.GetConnectedVariable(Inputs[1]);
            string max = context.GetConnectedVariable(Inputs[2]);
            string varName = $"node_clamp_{Math.Abs(GetHashCode())}";
            string typeName = _type == PinType.Wildcard ? "vec4" : (_type == PinType.Float ? "float" : _type.ToString().ToLower());
            context.AddCode($"    {typeName} {varName} = clamp({i}, {min}, {max});");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Saturate")]
    [NodeCategory("Maths")]
    public class SaturateNode : UnaryMathNode
    {
        public SaturateNode() : base("Saturate", "Clamps the input value to the [0.0, 1.0] range.", "clamp") { }
        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string input = context.GetConnectedVariable(Inputs[0]);
            string varName = $"node_sat_{Math.Abs(GetHashCode())}";
            PinType resolveType = _type == PinType.Wildcard ? PinType.Vec4 : _type;
            string typeName = resolveType == PinType.Float ? "float" : resolveType.ToString().ToLower();
            context.AddCode($"    {typeName} {varName} = clamp({input}, 0.0, 1.0);");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }
}
