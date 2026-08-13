using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Graphs;
using System;

namespace Virtual3D.UI
{
    public class EditorNode
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; }
        public string Description { get; set; } = "";
        public Vector2 Position { get; set; }
        public Vector2 Size { get; set; } = new Vector2(200, 150); // Default estimate
        public bool SideBySideLayout { get; set; } = false;
        
        public event Action? OnPinsChanged;

        protected void TriggerPinsChanged()
        {
            OnPinsChanged?.Invoke();
        }
        
        private EditorGraph? _ownerGraph;
        public EditorGraph? OwnerGraph 
        { 
            get => _ownerGraph; 
            internal set 
            {
                if (_ownerGraph != value)
                {
                    if (_ownerGraph != null) OnRemovedFromGraph();
                    _ownerGraph = value;
                    if (_ownerGraph != null) OnAddedToGraph();
                }
            }
        }

        protected virtual void OnAddedToGraph() { }
        protected virtual void OnRemovedFromGraph() { }
        
        public List<EditorPin> Inputs { get; } = new List<EditorPin>();
        public List<EditorPin> Outputs { get; } = new List<EditorPin>();

        public EditorNode(string name, string description = "")
        {
            Name = name;
            Description = description;
        }

        /// <summary>
        /// Override to add inline UI controls rendered inside the node body.
        /// The controls will be positioned below the pin rows automatically by INodeControl.
        /// </summary>
        public virtual float GetBodyContentHeight() => 0;

        /// <summary>
        /// Called once when INodeControl is constructed. Return controls to embed inside the node body.
        /// </summary>
        public virtual System.Collections.Generic.List<UIControl> CreateInlineControls(float nodeWidth)
        {
            return CreateDefaultPinEditors(nodeWidth);
        }

        /// <summary>
        /// Shared helper to generate embedded editors for unconnected data inputs (float, int, string, vec2-4).
        /// Used by LogicNode, MaterialNode, and PostProcessNode to provide universal inline editing.
        /// </summary>
        public virtual List<UIControl> CreateDefaultPinEditors(float nodeWidth)
        {
            var controls = new List<UIControl>();
            foreach (var pin in Inputs)
            {
                // Only embed editors for specific types if they aren't connected
                if (pin.Links.Count == 0)
                {
                    if (pin.Type == PinType.Float || pin.Type == PinType.Int || pin.Type == PinType.String)
                    {
                        var input = pin.Type == PinType.String ? new TextInput() : new NumberInput();
                        input.Name = pin.Name;
                        input.Text = pin.LiteralDefaultValue ?? "";
                        input.TextScale = 0.7f; // Match pin label scale
                        input.Size = new Vector2(nodeWidth * 0.5f, 20);
                        input.OnTextChanged = (val) => { pin.LiteralDefaultValue = val; };
                        
                        controls.Add(input);
                    }
                    else if (pin.Type == PinType.Vec2 || pin.Type == PinType.Vec3 || pin.Type == PinType.Vec4)
                    {
                        int components = pin.Type == PinType.Vec2 ? 2 : (pin.Type == PinType.Vec3 ? 3 : 4);
                        var row = new IHBox { Size = new Vector2(nodeWidth * 0.5f, 20), Interval = 2, AutoSizeChildren = true };
                        row.Name = pin.Name;
                        
                        // Use RemoveEmptyEntries to avoid "" results from null/empty strings
                        var currentValues = (pin.LiteralDefaultValue ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                        
                        for (int i = 0; i < components; i++)
                        {
                            var input = new NumberInput();
                            input.TextScale = 0.7f; // Match pin label scale
                            input.Text = i < currentValues.Length ? currentValues[i].Trim() : "0";
                            input.OnTextChanged = (val) => 
                            { 
                                var componentsList = new List<string>();
                                foreach(var child in row.Children.OfType<NumberInput>()) componentsList.Add(child.Text);
                                pin.LiteralDefaultValue = string.Join(",", componentsList);
                            };
                            row.AddChild(input);
                        }
                        controls.Add(row);
                    }
                }
            }
            return controls;
        }

        public EditorPin AddInput(string name, PinType type, string? literalDefault = null, string? visualDefault = null)
        {
            var pin = new EditorPin(this, name, type, PinDirection.Input);
            pin.LiteralDefaultValue = literalDefault;
            pin.VisualDefaultValue = visualDefault;
            Inputs.Add(pin);
            return pin;
        }

        public EditorPin AddOutput(string name, PinType type)
        {
            var pin = new EditorPin(this, name, type, PinDirection.Output);
            Outputs.Add(pin);
            return pin;
        }

        public virtual void OnPinConnected(EditorPin pin, EditorPin otherPin) { }
        public virtual void OnPinDisconnected(EditorPin pin) { }

        /// <summary>
        /// Returns the professional category color for this node's title bar.
        /// Overridden by specific node types (Material, Logic, PostProcess) to provide domain-specific colors.
        /// </summary>
        public virtual Vector4 GetTitleColor()
        {
            var type = this.GetType();
            var categoryAttr = Attribute.GetCustomAttribute(type, typeof(NodeCategoryAttribute)) as NodeCategoryAttribute;
            
            // Standard Professional Gray
            if (categoryAttr == null) return new Vector4(0.25f, 0.25f, 0.28f, 1.0f);

            return categoryAttr.Category switch
            {
                "Inputs" => new Vector4(0.12f, 0.45f, 0.45f, 1.0f),    // Teal
                "Constants" => new Vector4(0.12f, 0.45f, 0.45f, 1.0f), // Teal
                "Math" => new Vector4(0.25f, 0.55f, 0.25f, 1.0f),      // Green
                "Output" => new Vector4(0.65f, 0.15f, 0.15f, 1.0f),    // Red
                _ => new Vector4(0.25f, 0.25f, 0.28f, 1.0f)           // Default Gray
            };
        }
    }
}
