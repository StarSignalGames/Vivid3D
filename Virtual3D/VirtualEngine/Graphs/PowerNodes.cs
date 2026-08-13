using System;
using System.Collections.Generic;
using Virtual3D.UI;

namespace Virtual3D.Graphs
{
    public abstract class UnaryMathNode : MaterialNode
    {
        public UnaryMathNode(string name, string description, string glslFunc, PinType type = PinType.Wildcard) : base(name, description)
        {
            _glslFunc = glslFunc;
            _type = type;
            AddInput("In", type);
            AddOutput("Out", type);
        }

        protected string _glslFunc;
        protected PinType _type;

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
            string input = context.GetConnectedVariable(Inputs[0]);
            string varName = $"node_u_{Math.Abs(GetHashCode())}";
            PinType resolveType = _type == PinType.Wildcard ? PinType.Vec4 : _type;
            string typeName = resolveType == PinType.Float ? "float" : resolveType.ToString().ToLower();
            context.AddCode($"    {typeName} {varName} = {_glslFunc}({input});");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Power")]
    [NodeCategory("Maths")]
    public class PowerNode : MaterialNode
    {
        private PinType _type = PinType.Wildcard;
        public PowerNode() : base("Power", "Returns the product of the base raised to the exponent.") 
        { 
            AddInput("Base", _type, "0.0", "Base"); 
            AddInput("Exp", _type, "2.0", "2.0"); 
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
            string b = context.GetConnectedVariable(Inputs[0]);
            string e_val = context.GetConnectedVariable(Inputs[1]);
            string varName = $"node_pow_{Math.Abs(GetHashCode())}";
            string typeName = _type == PinType.Wildcard ? "vec4" : (_type == PinType.Float ? "float" : _type.ToString().ToLower());
            context.AddCode($"    {typeName} {varName} = pow({b}, {e_val});");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Square Root")]
    [NodeCategory("Maths")]
    public class SqrtNode : UnaryMathNode { public SqrtNode() : base("Square Root", "Returns the square root of the input.", "sqrt") { } }

    [Node("Inverse Square Root")]
    [NodeCategory("Maths")]
    public class InvSqrtNode : UnaryMathNode { public InvSqrtNode() : base("Inverse Square Root", "Returns one over the square root of the input.", "inversesqrt") { } }

    [Node("Log")]
    [NodeCategory("Maths")]
    public class LogNode : UnaryMathNode { public LogNode() : base("Log", "Returns the natural logarithm of the input.", "log") { } }

    [Node("Exponential")]
    [NodeCategory("Maths")]
    public class ExpNode : UnaryMathNode { public ExpNode() : base("Exponential", "Returns e raised to the power of the input.", "exp") { } }
}
