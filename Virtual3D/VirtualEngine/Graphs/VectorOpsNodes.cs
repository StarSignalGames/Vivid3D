using System;
using System.Collections.Generic;
using Virtual3D.UI;

namespace Virtual3D.Graphs
{
    [Node("Dot Product")]
    [NodeCategory("Maths")]
    public class DotProductNode : MaterialNode
    {
        public DotProductNode() : base("Dot Product", "Calculates the dot product of two vectors, representing the cosine of the angle between them.") { AddInput("A", PinType.Wildcard); AddInput("B", PinType.Wildcard); AddOutput("Out", PinType.Float); }

        public override void OnPinConnected(EditorPin pin, EditorPin otherPin)
        {
            if (otherPin.Type != PinType.Wildcard)
            {
                foreach (var p in Inputs) p.Type = otherPin.Type;
            }
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string a = context.GetConnectedVariable(Inputs[0]);
            string b = context.GetConnectedVariable(Inputs[1]);
            string varName = $"node_dot_{Math.Abs(GetHashCode())}";
            context.AddCode($"    float {varName} = dot({a}, {b});");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Cross Product")]
    [NodeCategory("Maths")]
    public class CrossProductNode : MaterialNode
    {
        public CrossProductNode() : base("Cross Product", "Calculates the cross product of two 3D vectors, returning a vector perpendicular to both.") { AddInput("A", PinType.Vec3); AddInput("B", PinType.Vec3); AddOutput("Out", PinType.Vec3); }
        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string a = context.GetConnectedVariable(Inputs[0]);
            string b = context.GetConnectedVariable(Inputs[1]);
            string varName = $"node_cross_{Math.Abs(GetHashCode())}";
            context.AddCode($"    vec3 {varName} = cross({a}.xyz, {b}.xyz);");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Normalize")]
    [NodeCategory("Maths")]
    public class NormalizeNode : UnaryMathNode { public NormalizeNode() : base("Normalize", "Returns a vector with the same direction as the input but with a length of 1.", "normalize") { } }

    [Node("Length")]
    [NodeCategory("Maths")]
    public class LengthNode : MaterialNode
    {
        public LengthNode() : base("Length", "Calculates the magnitude (length) of the input vector.") { AddInput("In", PinType.Wildcard); AddOutput("Out", PinType.Float); }

        public override void OnPinConnected(EditorPin pin, EditorPin otherPin)
        {
            if (otherPin.Type != PinType.Wildcard)
            {
                Inputs[0].Type = otherPin.Type;
            }
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string i = context.GetConnectedVariable(Inputs[0]);
            string varName = $"node_len_{Math.Abs(GetHashCode())}";
            context.AddCode($"    float {varName} = length({i});");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Distance")]
    [NodeCategory("Maths")]
    public class DistanceNode : MaterialNode
    {
        public DistanceNode() : base("Distance", "Calculates the distance between two points.") { AddInput("A", PinType.Wildcard); AddInput("B", PinType.Wildcard); AddOutput("Out", PinType.Float); }

        public override void OnPinConnected(EditorPin pin, EditorPin otherPin)
        {
            if (otherPin.Type != PinType.Wildcard)
            {
                foreach (var p in Inputs) p.Type = otherPin.Type;
            }
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string a = context.GetConnectedVariable(Inputs[0]);
            string b = context.GetConnectedVariable(Inputs[1]);
            string varName = $"node_dist_{Math.Abs(GetHashCode())}";
            context.AddCode($"    float {varName} = distance({a}, {b});");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Reflect")]
    [NodeCategory("Maths")]
    public class ReflectNode : MaterialNode
    {
        private PinType _type = PinType.Wildcard;
        public ReflectNode() : base("Reflect", "Reflects an incident vector against a surface normal.") { AddInput("In", _type); AddInput("Normal", _type); AddOutput("Out", _type); }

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
            string n = context.GetConnectedVariable(Inputs[1]);
            string varName = $"node_reflect_{Math.Abs(GetHashCode())}";
            PinType resolveType = _type == PinType.Wildcard ? PinType.Vec4 : _type;
            string typeName = resolveType == PinType.Float ? "float" : resolveType.ToString().ToLower();
            
            if (resolveType == PinType.Float)
                context.AddCode($"    float {varName} = reflect({i}, {n});");
            else
                context.AddCode($"    {typeName} {varName} = {typeName}(reflect({i}.xyz, {n}.xyz), 0.0);");
            
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Refract")]
    [NodeCategory("Maths")]
    public class RefractNode : MaterialNode
    {
        private PinType _type = PinType.Wildcard;
        public RefractNode() : base("Refract", "Calculates the refraction vector for an incident vector, a surface normal, and a ratio of indices of refraction (Eta).") { AddInput("In", _type); AddInput("Normal", _type); AddInput("Eta", PinType.Float); AddOutput("Out", _type); }

        public override void OnPinConnected(EditorPin pin, EditorPin otherPin)
        {
            // Only adapt based on In or Normal, not Eta
            if (pin.Name != "Eta" && otherPin.Type != PinType.Wildcard) AdaptType(otherPin.Type);
        }

        private void AdaptType(PinType newType)
        {
            _type = newType;
            Inputs[0].Type = newType;
            Inputs[1].Type = newType;
            Outputs[0].Type = newType;
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string i = context.GetConnectedVariable(Inputs[0]);
            string n = context.GetConnectedVariable(Inputs[1]);
            string eta = context.GetConnectedVariable(Inputs[2]);
            string varName = $"node_refract_{Math.Abs(GetHashCode())}";
            PinType resolveType = _type == PinType.Wildcard ? PinType.Vec4 : _type;
            string typeName = resolveType == PinType.Float ? "float" : resolveType.ToString().ToLower();

            if (resolveType == PinType.Float)
                context.AddCode($"    float {varName} = refract({i}, {n}, {eta});");
            else
                context.AddCode($"    {typeName} {varName} = {typeName}(refract({i}.xyz, {n}.xyz, {eta}), 0.0);");

            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Transform")]
    [NodeCategory("Maths")]
    public class TransformNode : MaterialNode
    {
        private PinType _type = PinType.Wildcard;
        public TransformNode() : base("Transform", "Transforms a vector by a 4x4 matrix (e.g., from local space to world space).") { AddInput("Vec", _type); AddInput("Matrix", PinType.Mat4); AddOutput("Out", _type); }

        public override void OnPinConnected(EditorPin pin, EditorPin otherPin)
        {
            if (pin.Name == "Vec" && otherPin.Type != PinType.Wildcard)
            {
                _type = otherPin.Type;
                Inputs[0].Type = _type;
                Outputs[0].Type = _type;
            }
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string v = context.GetConnectedVariable(Inputs[0]);
            string m = context.GetConnectedVariable(Inputs[1]);
            string varName = $"node_trans_{Math.Abs(GetHashCode())}";
            PinType resolveType = _type == PinType.Wildcard ? PinType.Vec4 : _type;
            string typeName = resolveType == PinType.Float ? "float" : resolveType.ToString().ToLower();

            context.AddCode($"    {typeName} {varName} = ({m} * vec4({v}.xyz, 1.0)).xyz; // Basic V4 transform with w=1.0 shortcut");

            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }
}
