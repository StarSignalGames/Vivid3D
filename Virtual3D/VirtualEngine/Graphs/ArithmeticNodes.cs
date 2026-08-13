using System;
using System.Collections.Generic;
using Virtual3D.UI;

namespace Virtual3D.Graphs
{
    public abstract class BinaryMathNode : MaterialNode
    {
        public BinaryMathNode(string name, string description, string glslOp, PinType type = PinType.Wildcard, string? defA = null, string? defB = null, string? visA = null, string? visB = null) : base(name, description)
        {
            _glslOp = glslOp;
            _type = type;
            AddInput("A", type, defA, visA);
            AddInput("B", type, defB, visB);
            AddOutput("Out", type);
        }

        protected string _glslOp;
        protected PinType _type;

        public override void OnPinConnected(EditorPin pin, EditorPin otherPin)
        {
            // If we connect a non-wildcard to any pin, adapt the whole node
            if (otherPin.Type != PinType.Wildcard)
            {
                AdaptType(otherPin.Type);
            }
        }

        private void AdaptType(PinType newType)
        {
            _type = newType;
            foreach (var p in Inputs) p.Type = newType;
            foreach (var p in Outputs) p.Type = newType;
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this))
            {
                context.TryGetVariable(Outputs[0], out string e);
                return e;
            }

            string a = context.GetConnectedVariable(Inputs[0]);
            string b = context.GetConnectedVariable(Inputs[1]);

            string varName = $"node_math_{Math.Abs(GetHashCode())}";
            PinType resolveType = _type == PinType.Wildcard ? PinType.Vec4 : _type;
            string typeName = resolveType.ToString().ToLower();
            if (resolveType == PinType.Float) typeName = "float";

            context.AddCode($"    {typeName} {varName} = {a} {_glslOp} {b};");

            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Add")]
    [NodeCategory("Maths")]
    public class AddNode : BinaryMathNode { public AddNode() : base("Add", "Adds two inputs together.", "+", PinType.Wildcard, "0.0", "0.0", "0.0", "0.0") { } }

    [Node("Subtract")]
    [NodeCategory("Maths")]
    public class SubtractNode : BinaryMathNode { public SubtractNode() : base("Subtract", "Subtracts the second input from the first.", "-", PinType.Wildcard, "0.0", "0.0", "0.0", "0.0") { } }

    [Node("Multiply")]
    [NodeCategory("Maths")]
    public class MultiplyNode : BinaryMathNode { public MultiplyNode() : base("Multiply", "Multiplies two inputs together.", "*", PinType.Wildcard, "1.0", "1.0", "1.0", "1.0") { } }

    [Node("Divide")]
    [NodeCategory("Maths")]
    public class DivideNode : BinaryMathNode { public DivideNode() : base("Divide", "Divides the first input by the second.", "/", PinType.Wildcard, "1.0", "1.0", "1.0", "1.0") { } }

    [Node("Modulo")]
    [NodeCategory("Maths")]
    public class ModuloNode : MaterialNode
    {
        public ModuloNode() : base("Modulo", "Returns the remainder of the division between two vectors.")
        {
            AddInput("A", PinType.Vec4);
            AddInput("B", PinType.Vec4);
            AddOutput("Out", PinType.Vec4);
        }
        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string a = context.GetConnectedVariable(Inputs[0]);
            string b = context.GetConnectedVariable(Inputs[1]);
            string varName = $"node_mod_{Math.Abs(GetHashCode())}";
            context.AddCode($"    vec4 {varName} = mod({a}, {b});");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }
}
