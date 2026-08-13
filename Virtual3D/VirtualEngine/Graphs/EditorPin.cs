using System.Collections.Generic;

namespace Virtual3D.UI
{
    public enum PinDirection { Input, Output }

    public class EditorPin
    {
        public string Name { get; set; }
        public PinType Type { get; set; }
        public PinDirection Direction { get; set; }
        public EditorNode Owner { get; }

        public List<EditorLink> Links { get; } = new List<EditorLink>();
        
        /// <summary>The GLSL code associated with the default value (e.g. "1.0f" or "vTexCoord")</summary>
        public string? LiteralDefaultValue { get; set; }

        /// <summary>The user-friendly name of the default value for UI display (e.g. "1.0" or "UV")</summary>
        public string? VisualDefaultValue { get; set; }

        public EditorPin(EditorNode owner, string name, PinType type, PinDirection direction)
        {
            Owner = owner;
            Name = name;
            Type = type;
            Direction = direction;
        }

        public bool IsInput => Direction == PinDirection.Input;
        public bool IsOutput => Direction == PinDirection.Output;
    }
}
