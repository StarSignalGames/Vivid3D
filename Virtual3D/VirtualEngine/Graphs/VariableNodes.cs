using System;
using System.Linq;
using Virtual3D.UI;

namespace Virtual3D.Graphs
{
    [NodeCategory("Variables")]
    public class MaterialGetVariableNode : MaterialNode
    {
        private string _variableName = "uNewVar";
        public string VariableName 
        { 
            get => _variableName; 
            set 
            {
                if (_variableName != value)
                {
                    _variableName = value;
                    Name = value;
                    UpdatePins();
                }
            }
        }

        public MaterialGetVariableNode() : base("Variable", "Retrieves the value of a defined material variable.")
        {
            UpdatePins();
        }

        public void UpdatePins()
        {
            // We have one output: the variable value
            if (Outputs.Count == 0)
            {
                AddOutput("Value", PinType.Float);
            }
            
            Outputs[0].Name = VariableName;
        }

        /// <summary>
        /// Syncs the output pin type with the actual variable definition in the graph.
        /// Should be called whenever the graph context is available or changes.
        /// </summary>
        public void SyncType(EditorGraph graph)
        {
            var varDef = graph.FindVariable(VariableName);
            if (varDef != null)
            {
                PinType newType = MapVarTypeToPinType(varDef.Type);
                if (Outputs[0].Type != newType)
                {
                    Outputs[0].Type = newType;
                }
            }
        }

        private PinType MapVarTypeToPinType(GraphVarType type)
        {
            return type switch
            {
                GraphVarType.Float => PinType.Float,
                GraphVarType.Int   => PinType.Int,
                GraphVarType.Vec2  => PinType.Vec2,
                GraphVarType.Vec3  => PinType.Vec3,
                GraphVarType.Vec4  => PinType.Vec4,
                GraphVarType.Matrix => PinType.Mat4,
                GraphVarType.Tex2D => PinType.Sampler2D,
                _ => PinType.Float
            };
        }

        public override string Compile(CompilerContext context)
        {
            // Register as a variable provided by the host (uniform)
            context.RegisterVariable(Outputs[0], VariableName);
            return ""; // No additional code needed in the shader body, it's just a ref
        }
    }
}
