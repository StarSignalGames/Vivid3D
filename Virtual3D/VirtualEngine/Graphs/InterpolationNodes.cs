using System;
using System.Collections.Generic;
using Virtual3D.UI;

namespace Virtual3D.Graphs
{
    [Node("Lerp")]
    [NodeCategory("Maths")]
    public class LerpNode : MaterialNode
    {
        private PinType _type = PinType.Wildcard;
        public LerpNode() : base("Lerp", "Linearly interpolates between A and B based on T (0-1).") 
        { 
            AddInput("A", _type, "0.0", "0.0"); 
            AddInput("B", _type, "1.0", "1.0"); 
            AddInput("T", _type, "0.5", "0.5"); 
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
            string a = context.GetConnectedVariable(Inputs[0]);
            string b = context.GetConnectedVariable(Inputs[1]);
            string t = context.GetConnectedVariable(Inputs[2]);
            string varName = $"node_lerp_{Math.Abs(GetHashCode())}";
            string typeName = _type == PinType.Wildcard ? "vec4" : (_type == PinType.Float ? "float" : _type.ToString().ToLower());
            context.AddCode($"    {typeName} {varName} = mix({a}, {b}, {t});");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Inverse Lerp")]
    [NodeCategory("Maths")]
    public class InverseLerpNode : MaterialNode
    {
        private PinType _type = PinType.Wildcard;
        public InverseLerpNode() : base("Inverse Lerp", "Calculates the linear parameter T that produces the input value within the [A, B] range.") 
        { 
            AddInput("In", _type, "0.0", "In"); 
            AddInput("A", _type, "0.0", "0.0"); 
            AddInput("B", _type, "1.0", "1.0"); 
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
            string a = context.GetConnectedVariable(Inputs[1]);
            string b = context.GetConnectedVariable(Inputs[2]);
            string varName = $"node_invlerp_{Math.Abs(GetHashCode())}";
            string typeName = _type == PinType.Wildcard ? "vec4" : (_type == PinType.Float ? "float" : _type.ToString().ToLower());
            context.AddCode($"    {typeName} {varName} = ({i} - {a}) / ({b} - {a});");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Remap")]
    [NodeCategory("Maths")]
    public class RemapNode : MaterialNode
    {
        private PinType _type = PinType.Wildcard;
        public RemapNode() : base("Remap", "Maps an input value from an old range [InMin, InMax] to a new range [OutMin, OutMax].") 
        { 
            AddInput("In", _type, "0.0", "In"); 
            AddInput("InMin", _type, "0.0", "0.0"); 
            AddInput("InMax", _type, "1.0", "1.0"); 
            AddInput("OutMin", _type, "0.0", "0.0"); 
            AddInput("OutMax", _type, "1.0", "1.0"); 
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
            string imin = context.GetConnectedVariable(Inputs[1]);
            string imax = context.GetConnectedVariable(Inputs[2]);
            string omin = context.GetConnectedVariable(Inputs[3]);
            string omax = context.GetConnectedVariable(Inputs[4]);
            string varName = $"node_remap_{Math.Abs(GetHashCode())}";
            string typeName = _type == PinType.Wildcard ? "vec4" : (_type == PinType.Float ? "float" : _type.ToString().ToLower());
            context.AddCode($"    {typeName} {varName} = {omin} + ({omax} - {omin}) * (({i} - {imin}) / ({imax} - {imin}));");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }
}
