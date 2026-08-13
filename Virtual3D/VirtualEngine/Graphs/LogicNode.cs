using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.UI;

namespace Virtual3D.Graphs
{
    /// <summary>
    /// Base class for all logic graph nodes.
    /// Operates on an interpreted execution model.
    /// </summary>
    public abstract class LogicNode : EditorNode
    {
        public LogicNode(string name, string description = "") : base(name, description)
        {
        }

        /// <summary>
        /// Executes the logic for this node.
        /// </summary>
        /// <param name="context">The runtime execution state.</param>
        /// <returns>The output FLOW pin to follow, or null if execution stops or this is a pure data node.</returns>
        public abstract EditorPin? Execute(LogicContext context);

        /// <summary>
        /// Retrieves a value for a specific output data pin.
        /// This is used for "Pure" nodes (nodes without flow pins) to compute values on demand.
        /// </summary>
        public virtual object? GetOutputValue(EditorPin outputPin, LogicContext context) => null;

        /// <summary>
        /// Helper to get the value connected to an input pin.
        /// </summary>
        protected object? GetInputValue(EditorPin inputPin, LogicContext context)
        {
            if (inputPin.Links.Count == 0 || inputPin.Links[0].Start == null)
            {
                return ParseLiteral(inputPin.LiteralDefaultValue, inputPin.Type);
            }

            var outputPin = inputPin.Links[0].Start;
            var node = outputPin.Owner as LogicNode;

            if (node == null) return null;

            return node.GetOutputValue(outputPin, context);
        }

        /// <summary>
        /// Helper to get the value connected to an input pin with automatic type casting.
        /// </summary>
        protected T? GetInputValue<T>(EditorPin inputPin, LogicContext context)
        {
            var val = GetInputValue(inputPin, context);
            if (val is T t) return t;
            if (val == null) return default;

            try
            {
                if (typeof(T) == typeof(bool) && val is int i) return (T)(object)(i != 0);
                if (typeof(T) == typeof(float) && val is int i2) return (T)(object)(float)i2;
                if (typeof(T) == typeof(int) && val is float f) return (T)(object)(int)f;

                return (T)Convert.ChangeType(val, typeof(T));
            }
            catch { return default; }
        }

        private object? ParseLiteral(string? literal, PinType type)
        {
            if (string.IsNullOrEmpty(literal)) return GetDefault(type);

            try
            {
                return type switch
                {
                    PinType.Float => float.Parse(literal),
                    PinType.Int => int.Parse(literal),
                    PinType.Vec2 => ParseVector2(literal),
                    PinType.Vec3 => ParseVector3(literal),
                    PinType.Vec4 => ParseVector4(literal),
                    _ => literal
                };
            }
            catch { return GetDefault(type); }
        }

        private object GetDefault(PinType type) => type switch
        {
            PinType.Float => 0.0f,
            PinType.Int => 0,
            PinType.Vec2 => Vector2.Zero,
            PinType.Vec3 => Vector3.Zero,
            PinType.Vec4 => Vector4.Zero,
            _ => null!
        };

        /// <summary>
        /// Returns the professional category color for this node's title bar.
        /// </summary>
        public override Vector4 GetTitleColor()
        {
            // 1. Heuristic: Entry Points (Events) often have Flow Output but NO Flow Input
            bool hasFlowIn = Inputs.Any(p => p.Type == PinType.Flow);
            bool hasFlowOut = Outputs.Any(p => p.Type == PinType.Flow);
            if (hasFlowOut && !hasFlowIn)
            {
                return new Vector4(0.65f, 0.15f, 0.15f, 1.0f); // Event Red
            }

            var type = this.GetType();
            var categoryAttr = Attribute.GetCustomAttribute(type, typeof(NodeCategoryAttribute)) as NodeCategoryAttribute;
            
            if (categoryAttr == null) return base.GetTitleColor();

            string category = categoryAttr.Category.ToUpper();

            return category switch
            {
                "EVENTS" => new Vector4(0.65f, 0.15f, 0.15f, 1.0f),    // Event Red
                "VARIABLES" => new Vector4(0.12f, 0.45f, 0.45f, 1.0f), // Variable Teal
                "ACTIONS" => new Vector4(0.15f, 0.35f, 0.65f, 1.0f),   // Action Blue
                "SYSTEM" => new Vector4(0.15f, 0.35f, 0.65f, 1.0f),    // Action Blue
                "MATH" => new Vector4(0.25f, 0.55f, 0.25f, 1.0f),      // Math Green
                "MATHS" => new Vector4(0.25f, 0.55f, 0.25f, 1.0f),     // Math Green
                "FLOW" => new Vector4(0.45f, 0.45f, 0.15f, 1.0f),      // Flow Yellow
                "GAMEGRAPH" => base.GetTitleColor(),                   // Default for generic GameGraph nodes
                _ => base.GetTitleColor()
            };
        }

        /// <summary>
        /// Executes a stream of nodes starting from the given node.
        /// </summary>
        public static void ExecuteStream(LogicNode startNode, LogicContext context)
        {
            LogicNode? current = startNode;
            while (current != null)
            {
                EditorPin? nextFlowPin = current.Execute(context);
                if (nextFlowPin != null && nextFlowPin.Links.Count > 0)
                {
                    var targetPin = nextFlowPin.Links[0].End;
                    if (targetPin != null && targetPin.Owner is LogicNode nextNode)
                    {
                        current = nextNode;
                        continue;
                    }
                }
                current = null;
            }
        }

        private Vector2 ParseVector2(string s) { var p = s.Split(','); return new Vector2(float.Parse(p[0]), float.Parse(p[1])); }
        private Vector3 ParseVector3(string s) { var p = s.Split(','); return new Vector3(float.Parse(p[0]), float.Parse(p[1]), float.Parse(p[2])); }
        private Vector4 ParseVector4(string s) { var p = s.Split(','); return new Vector4(float.Parse(p[0]), float.Parse(p[1]), float.Parse(p[2]), float.Parse(p[3])); }
    }
}
