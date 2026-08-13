using System;
using Virtual3D.UI;
using OpenTK.Mathematics;

namespace Virtual3D.Graphs
{
    /// <summary>
    /// Serves as the entry point for a custom logic function.
    /// Functions can be called by name from anywhere in the script.
    /// </summary>
    [Node("Define Function")]
    [NodeCategory("System")]
    public class DefineFunctionNode : LogicNode
    {
        private string _parameters = "";

        [NodeProperty]
        public string Parameters
        {
            get => _parameters;
            set
            {
                if (_parameters != value)
                {
                    _parameters = value;
                    UpdatePins();
                }
            }
        }

        public DefineFunctionNode() : base("Define Function", "Defines the entry point of a reusable logic function.")
        {
            // The name of the function is defined by a literal string input
            AddInput("Name", PinType.String, "MyFunction");

            // Functions always start with a flow output
            AddOutput("Out", PinType.Flow);
        }

        public void UpdatePins()
        {
            // Remove existing parameter outputs (skip the "Out" flow pin)
            Outputs.RemoveAll(p => p.Name != "Out");

            float minWidth = 200;
            float maxLabelWidth = 0;

            if (!string.IsNullOrWhiteSpace(Parameters))
            {
                var parts = Parameters.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var part in parts)
                {
                    var sub = part.Trim().Split(':');
                    string pName = sub[0].Trim();
                    PinType pType = PinType.Float;

                    if (sub.Length > 1)
                    {
                        Enum.TryParse(sub[1].Trim(), true, out pType);
                    }

                    AddOutput(pName, pType);
                    
                    // Estimate width: ~8 pixels per char + padding
                    float estimatedWidth = (pName.Length + pType.ToString().Length) * 8 + 40;
                    if (estimatedWidth > maxLabelWidth) maxLabelWidth = estimatedWidth;
                }
            }

            // Update node size
            float finalWidth = Math.Max(minWidth, maxLabelWidth + 60); 
            float finalHeight = 60 + (Outputs.Count + Inputs.Count) * 22;
            Size = new Vector2(finalWidth, finalHeight);

            TriggerPinsChanged();
        }

        protected override void OnAddedToGraph()
        {
            base.OnAddedToGraph();
            UpdatePins();
        }

        public override EditorPin? Execute(LogicContext context)
        {
            // When triggered, simply pass flow to the attached nodes
            return Outputs.Find(p => p.Name == "Out");
        }

        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            // Return values from context variables (populated by the caller)
            if (context.Variables.TryGetValue(outputPin.Name, out var val))
            {
                return val;
            }
            return base.GetOutputValue(outputPin, context);
        }
    }
}
