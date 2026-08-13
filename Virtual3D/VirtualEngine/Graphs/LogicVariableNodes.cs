using System;
using System.Linq;
using Virtual3D.UI;

namespace Virtual3D.Graphs
{
    [NodeCategory("Variables")]
    [Node("Get Variable")]
    public class LogicGetVariableNode : LogicNode
    {
        private string _variableName = "vNewVar";
        private GraphVariable? _boundVar;

        public string VariableName 
        { 
            get => _variableName; 
            set 
            {
                if (_variableName != value)
                {
                    _variableName = value;
                    Name = $"Get {value}";
                    UpdatePins();
                }
            }
        }

        public LogicGetVariableNode() : base("Get Variable", "Retrieves the value of a defined logic variable.")
        {
            UpdatePins();
        }

        public void UpdatePins()
        {
            if (Outputs.Count == 0)
            {
                AddOutput("Value", PinType.Float);
            }
            Outputs[0].Name = VariableName;
        }

        /// <summary>
        /// Syncs the output pin type with the actual variable definition in the graph.
        /// </summary>
        public void SyncType(EditorGraph graph)
        {
            _boundVar = graph.FindVariable(VariableName);
            if (_boundVar != null)
            {
                PinType newType = MapVarTypeToPinType(_boundVar.Type);
                if (Outputs[0].Type != newType)
                {
                    Outputs[0].Type = newType;
                }
            }
        }

        protected override void OnAddedToGraph()
        {
            if (OwnerGraph != null)
            {
                OwnerGraph.OnVariableModified += HandleVariableModified;
                SyncType(OwnerGraph);
            }
        }

        protected override void OnRemovedFromGraph()
        {
            if (OwnerGraph != null)
            {
                OwnerGraph.OnVariableModified -= HandleVariableModified;
            }
            _boundVar = null;
        }

        private void HandleVariableModified(GraphVariable v)
        {
            // If we are already bound to this specific object, update name/type
            if (_boundVar == v)
            {
                VariableName = v.Name;
                SyncType(OwnerGraph!);
            }
            // If we aren't bound but the name matches, bind it (handles initial load or re-bind after deletion/undo)
            else if (v.Name == VariableName)
            {
                _boundVar = v;
                SyncType(OwnerGraph!);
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
                GraphVarType.String => PinType.String,
                GraphVarType.GraphNode => PinType.GraphNode,
                GraphVarType.GameGraph => PinType.GameGraph,
                _ => PinType.Float
            };
        }

        public override EditorPin? Execute(LogicContext context) => null;

        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            if (context.Variables.TryGetValue(VariableName, out var val))
            {
                return val;
            }
            return null;
        }
    }

    [NodeCategory("Variables")]
    [Node("Set Variable")]
    public class LogicSetVariableNode : LogicNode
    {
        private string _variableName = "vNewVar";
        private GraphVariable? _boundVar;
        private EditorPin _outFlow;
        private EditorPin _valIn;

        public string VariableName 
        { 
            get => _variableName; 
            set 
            {
                if (_variableName != value)
                {
                    _variableName = value;
                    Name = $"Set {value}";
                    UpdatePins();
                }
            }
        }

        public LogicSetVariableNode() : base("Set Variable", "Updates the value of a defined logic variable.")
        {
            AddInput("In", PinType.Flow);
            _valIn = AddInput("Value", PinType.Float);
            _outFlow = AddOutput("Out", PinType.Flow);
            UpdatePins();
        }

        public void UpdatePins()
        {
            if (_valIn != null)
            {
                _valIn.Name = "Value";
            }
        }

        /// <summary>
        /// Syncs the input pin type with the actual variable definition in the graph.
        /// </summary>
        public void SyncType(EditorGraph graph)
        {
            _boundVar = graph.FindVariable(VariableName);
            if (_boundVar != null)
            {
                PinType newType = MapVarTypeToPinType(_boundVar.Type);
                if (_valIn.Type != newType)
                {
                    _valIn.Type = newType;
                }
            }
        }

        protected override void OnAddedToGraph()
        {
            if (OwnerGraph != null)
            {
                OwnerGraph.OnVariableModified += HandleVariableModified;
                SyncType(OwnerGraph);
            }
        }

        protected override void OnRemovedFromGraph()
        {
            if (OwnerGraph != null)
            {
                OwnerGraph.OnVariableModified -= HandleVariableModified;
            }
            _boundVar = null;
        }

        private void HandleVariableModified(GraphVariable v)
        {
            if (_boundVar == v)
            {
                VariableName = v.Name;
                SyncType(OwnerGraph!);
            }
            else if (v.Name == VariableName)
            {
                _boundVar = v;
                SyncType(OwnerGraph!);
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
                GraphVarType.String => PinType.String,
                GraphVarType.GraphNode => PinType.GraphNode,
                GraphVarType.GameGraph => PinType.GameGraph,
                _ => PinType.Float
            };
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var newVal = GetInputValue(_valIn, context);
            context.Variables[VariableName] = newVal!;
            return _outFlow;
        }
    }
}
