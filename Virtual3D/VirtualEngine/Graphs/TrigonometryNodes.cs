using System;
using System.Collections.Generic;
using Virtual3D.UI;

namespace Virtual3D.Graphs
{
    [Node("Sine")]
    [NodeCategory("Maths")]
    public class SineNode : UnaryMathNode { public SineNode() : base("Sine", "Returns the sine of the input.", "sin") { } }

    [Node("Cosine")]
    [NodeCategory("Maths")]
    public class CosineNode : UnaryMathNode { public CosineNode() : base("Cosine", "Returns the cosine of the input.", "cos") { } }

    [Node("Tangent")]
    [NodeCategory("Maths")]
    public class TangentNode : UnaryMathNode { public TangentNode() : base("Tangent", "Returns the tangent of the input.", "tan") { } }

    [Node("Arcsine")]
    [NodeCategory("Maths")]
    public class ArcsineNode : UnaryMathNode { public ArcsineNode() : base("Arcsine", "Returns the arcsine (inverse of sine) of the input.", "asin") { } }

    [Node("Arccosine")]
    [NodeCategory("Maths")]
    public class ArccosineNode : UnaryMathNode { public ArccosineNode() : base("Arccosine", "Returns the arccosine (inverse of cosine) of the input.", "acos") { } }

    [Node("Arctangent")]
    [NodeCategory("Maths")]
    public class ArctangentNode : UnaryMathNode { public ArctangentNode() : base("Arctangent", "Returns the arctangent (inverse of tangent) of the input.", "atan") { } }

    [Node("Arctangent2")]
    [NodeCategory("Maths")]
    public class Arctangent2Node : MaterialNode
    {
        private PinType _type = PinType.Wildcard;
        public Arctangent2Node() : base("Arctangent2", "Returns the arctangent of Y/X, handling all quadrants correctly.") { AddInput("Y", _type); AddInput("X", _type); AddOutput("Out", _type); }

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
            string y = context.GetConnectedVariable(Inputs[0]);
            string x = context.GetConnectedVariable(Inputs[1]);
            string varName = $"node_atan2_{Math.Abs(GetHashCode())}";
            string typeName = _type == PinType.Wildcard ? "vec4" : (_type == PinType.Float ? "float" : _type.ToString().ToLower());
            context.AddCode($"    {typeName} {varName} = atan({y}, {x});");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }
}
