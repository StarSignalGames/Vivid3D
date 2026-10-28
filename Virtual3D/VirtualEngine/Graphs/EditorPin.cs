using System.Collections.Generic;

namespace Virtual3D.UI
{
    public enum PinDirection { Input, Output }

    /// <summary>Preferred edge of the node for this pin (state graphs use Top/Bottom).</summary>
    public enum EditorPinSide
    {
        Auto = 0,
        Left = 1,
        Right = 2,
        Top = 3,
        Bottom = 4
    }

    public class EditorPin
    {
        public string Name { get; set; }
        public PinType Type { get; set; }
        public PinDirection Direction { get; set; }
        public EditorNode Owner { get; }

        /// <summary>When Auto: inputs Left, outputs Right (data graphs). State nodes set Top/Bottom.</summary>
        public EditorPinSide Side { get; set; } = EditorPinSide.Auto;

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

        public EditorPinSide ResolvedSide
        {
            get
            {
                if (Side != EditorPinSide.Auto) return Side;
                return IsOutput ? EditorPinSide.Right : EditorPinSide.Left;
            }
        }
    }
}
