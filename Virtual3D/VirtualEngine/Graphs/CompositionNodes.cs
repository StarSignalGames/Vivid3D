using System;
using System.Collections.Generic;
using System.Text;
using Virtual3D.UI;

namespace Virtual3D.Graphs
{
    [Node("Append Vector")]
    [NodeCategory("Maths")]
    public class AppendVectorNode : MaterialNode
    {
        public AppendVectorNode() : base("Append Vector", "Combines multiple inputs into a larger vector.") { AddInput("A", PinType.Float); AddInput("B", PinType.Vec3); AddOutput("Out", PinType.Vec4); }
        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string a = context.GetConnectedVariable(Inputs[0]);
            string b = context.GetConnectedVariable(Inputs[1]);
            string varName = $"node_append_{Math.Abs(GetHashCode())}";
            context.AddCode($"    vec4 {varName} = vec4({a}, {b}.xyz);");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Component Mask")]
    [NodeCategory("Maths")]
    public class ComponentMaskNode : MaterialNode
    {
        [System.ComponentModel.Category("Mask")] public bool R { get; set; } = true;
        [System.ComponentModel.Category("Mask")] public bool G { get; set; } = true;
        [System.ComponentModel.Category("Mask")] public bool B { get; set; } = true;
        [System.ComponentModel.Category("Mask")] public bool A { get; set; } = true;

        public ComponentMaskNode() : base("Component Mask", "Selects specific components (R, G, B, A) from the input vector.") { AddInput("In", PinType.Vec4); AddOutput("Out", PinType.Vec4); }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string input = context.GetConnectedVariable(Inputs[0]);
            
            StringBuilder swizzle = new StringBuilder(".");
            if (R) swizzle.Append("r");
            if (G) swizzle.Append("g");
            if (B) swizzle.Append("b");
            if (A) swizzle.Append("a");

            if (swizzle.Length == 1) swizzle.Append("rgba"); // Fallback

            string varName = $"node_mask_{Math.Abs(GetHashCode())}";
            int componentCount = (R?1:0) + (G?1:0) + (B?1:0) + (A?1:0);
            string type = componentCount switch { 1 => "float", 2 => "vec2", 3 => "vec3", _ => "vec4" };
            
            context.AddCode($"    {type} {varName} = {input}{swizzle};");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Split")]
    [NodeCategory("Maths")]
    public class SplitNode : MaterialNode
    {
        public SplitNode() : base("Split", "Breaks a vector into its individual components.") 
        { 
            AddInput("In", PinType.Wildcard); 
            AddOutput("R", PinType.Float); 
            AddOutput("G", PinType.Float); 
            AddOutput("B", PinType.Float); 
            AddOutput("A", PinType.Float); 
        }

        public override void OnPinConnected(EditorPin pin, EditorPin otherPin)
        {
            if (pin.Name == "In" && otherPin.Type != PinType.Wildcard)
            {
                Inputs[0].Type = otherPin.Type;
            }
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { return ""; } // Split doesn't return a single variable, outputs are mapped in register
            string input = context.GetConnectedVariable(Inputs[0]);
            PinType type = Inputs[0].Type == PinType.Wildcard ? PinType.Vec4 : Inputs[0].Type;

            // Adaptive mapping based on input dimensions
            context.RegisterVariable(Outputs[0], (type == PinType.Float) ? input : $"{input}.r");
            context.RegisterVariable(Outputs[1], (type == PinType.Vec2 || type == PinType.Vec3 || type == PinType.Vec4) ? $"{input}.g" : "0.0");
            context.RegisterVariable(Outputs[2], (type == PinType.Vec3 || type == PinType.Vec4) ? $"{input}.b" : "0.0");
            context.RegisterVariable(Outputs[3], (type == PinType.Vec4) ? $"{input}.a" : "1.0");

            context.MarkCompiled(this);
            return "";
        }
    }

    [Node("Make Vec2")]
    [NodeCategory("Maths")]
    public class MakeVec2Node : MaterialNode
    {
        public MakeVec2Node() : base("Make Vec2", "Creates a Vector2 from two float inputs.") { AddInput("X", PinType.Float); AddInput("Y", PinType.Float); AddOutput("Out", PinType.Vec2); }
        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string x = context.GetConnectedVariable(Inputs[0]);
            string y = context.GetConnectedVariable(Inputs[1]);
            string varName = $"node_make2_{Math.Abs(GetHashCode())}";
            context.AddCode($"    vec2 {varName} = vec2({x}, {y});");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Make Vec3")]
    [NodeCategory("Maths")]
    public class MakeVec3Node : MaterialNode
    {
        public MakeVec3Node() : base("Make Vec3", "Creates a Vector3 from three float inputs.") { AddInput("X", PinType.Float); AddInput("Y", PinType.Float); AddInput("Z", PinType.Float); AddOutput("Out", PinType.Vec3); }
        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string x = context.GetConnectedVariable(Inputs[0]);
            string y = context.GetConnectedVariable(Inputs[1]);
            string z = context.GetConnectedVariable(Inputs[2]);
            string varName = $"node_make3_{Math.Abs(GetHashCode())}";
            context.AddCode($"    vec3 {varName} = vec3({x}, {y}, {z});");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Make Vec4")]
    [NodeCategory("Maths")]
    public class MakeVec4Node : MaterialNode
    {
        public MakeVec4Node() : base("Make Vec4", "Creates a Vector4 from four float inputs.") { AddInput("X", PinType.Float); AddInput("Y", PinType.Float); AddInput("Z", PinType.Float); AddInput("W", PinType.Float); AddOutput("Out", PinType.Vec4); }
        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string x = context.GetConnectedVariable(Inputs[0]);
            string y = context.GetConnectedVariable(Inputs[1]);
            string z = context.GetConnectedVariable(Inputs[2]);
            string w = context.GetConnectedVariable(Inputs[3]);
            string varName = $"node_make4_{Math.Abs(GetHashCode())}";
            context.AddCode($"    vec4 {varName} = vec4({x}, {y}, {z}, {w});");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }
}
