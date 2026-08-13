using Virtual3D.UI;
using OpenTK.Mathematics;
using System.Collections.Generic;
using System.Text;
using System;

namespace Virtual3D.Graphs
{
    /// <summary>
    /// Base class for all material graph nodes.
    /// Handles GLSL code generation for the shader compiler.
    /// </summary>
    public abstract class MaterialNode : EditorNode
    {
        public MaterialNode(string name, string description = "") : base(name, description)
        {
        }

        public abstract string Compile(CompilerContext context);

        /// <summary>
        /// Returns the professional category color for Material nodes.
        /// </summary>
        public override Vector4 GetTitleColor()
        {
            var type = this.GetType();
            var categoryAttr = Attribute.GetCustomAttribute(type, typeof(NodeCategoryAttribute)) as NodeCategoryAttribute;
            
            if (categoryAttr == null) return base.GetTitleColor();

            return categoryAttr.Category.ToUpper() switch
            {
                "MATH" => new Vector4(0.25f, 0.55f, 0.25f, 1.0f),       // Green
                "ARITHMETIC" => new Vector4(0.25f, 0.55f, 0.25f, 1.0f), // Green
                "TEXTURES" => new Vector4(0.70f, 0.40f, 0.15f, 1.0f),   // Orange
                "SAMPLING" => new Vector4(0.70f, 0.40f, 0.15f, 1.0f),   // Orange
                "COORDINATES" => new Vector4(0.45f, 0.15f, 0.65f, 1.0f), // Purple
                "INPUTS" => new Vector4(0.12f, 0.45f, 0.45f, 1.0f),      // Teal
                "CONSTANTS" => new Vector4(0.12f, 0.45f, 0.45f, 1.0f),   // Teal
                "OUTPUT" => new Vector4(0.65f, 0.15f, 0.15f, 1.0f),     // Red
                _ => base.GetTitleColor()
            };
        }
    }

    /// <summary>
    /// Tracks the state of a shader compilation, including generated code and variable uniqueness.
    /// </summary>
    public class CompilerContext
    {
        public string TemplateName { get; set; } = "pbr";
        private StringBuilder _code = new StringBuilder();
        private Dictionary<EditorPin, string> _pinVariables = new Dictionary<EditorPin, string>();
        private HashSet<MaterialNode> _compiledNodes = new HashSet<MaterialNode>();
        public Dictionary<string, string> Samplers { get; } = new Dictionary<string, string>(); // UniformName -> TexturePath
        public HashSet<string> Uniforms { get; } = new HashSet<string>(); // e.g. "uniform float uTime;"
        public HashSet<string> Functions { get; } = new HashSet<string>(); // Custom GLSL function blocks

        public void AddCode(string line) => _code.AppendLine(line);
        public string GetFinalCode() => _code.ToString();

        public bool IsCompiled(MaterialNode node) => _compiledNodes.Contains(node);
        public void MarkCompiled(MaterialNode node) => _compiledNodes.Add(node);

        public void RegisterVariable(EditorPin pin, string varName) => _pinVariables[pin] = varName;

        public bool TryGetVariable(EditorPin pin, out string varName) => _pinVariables.TryGetValue(pin, out varName);

        public string GetConnectedVariable(EditorPin inputPin)
        {
            if (inputPin.Links.Count == 0 || inputPin.Links[0].Start == null) 
            {
                if (inputPin.LiteralDefaultValue != null) return inputPin.LiteralDefaultValue;
                return GetDefaultValue(inputPin.Type);
            }
            
            var outputPin = inputPin.Links[0].Start;
            var node = outputPin.Owner as MaterialNode;
            
            if (node == null) return GetDefaultValue(inputPin.Type);

            // Ensure the node is compiled
            if (!IsCompiled(node))
            {
                node.Compile(this);
            }

            // Retrieve the variable specific to the output pin we are connected to
            if (TryGetVariable(outputPin, out string varName))
            {
                return varName;
            }

            return GetDefaultValue(inputPin.Type);
        }

        private string GetDefaultValue(PinType type)
        {
            return type switch
            {
                PinType.Float => "0.0",
                PinType.Int => "0",
                PinType.Vec2 => "vec2(0.0)",
                PinType.Vec3 => "vec3(0.0)",
                PinType.Vec4 => "vec4(0.0)",
                PinType.Mat3 => "mat3(1.0)",
                PinType.Mat4 => "mat4(1.0)",
                _ => "0.0"
            };
        }
    }
}
