using System.Collections.Generic;
using Virtual3D.UI;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using System.IO;
using System;

namespace Virtual3D.Graphs
{
    [Node("Texture Sample")]
    [NodeCategory("Textures")]
    public class Texture2DNode : MaterialNode
    {
        private string _texturePath = "";
        public string TexturePath
        {
            get => _texturePath;
            set
            {
                _texturePath = value;
                if (_imageControl != null)
                {
                    _imageControl.TexturePath = _texturePath;
                }
            }
        }

        private IImage? _imageControl;
 
        [System.ComponentModel.Category("Sampling")]
        [System.ComponentModel.Description("If true, the texture is treated as sRGB and decurved to Linear space during sampling. Use for Albedo/Color maps.")]
        public bool IsSRGB { get; set; } = true;

        public Texture2DNode() : base("Texture Sample", "Samples a 2D texture at the current texture coordinates.")
        {
            SideBySideLayout = true;
            AddOutput("RGBA", PinType.Vec4);
            AddOutput("R",    PinType.Float);
            AddOutput("G",    PinType.Float);
            AddOutput("B",    PinType.Float);
            AddOutput("A",    PinType.Float);
        }

        public override float GetBodyContentHeight()
        {
            return 64;
        }

        public override List<UIControl> CreateInlineControls(float width)
        {
            _imageControl = new IImage
            {
                Size = new Vector2(64, 64),
                KeepAspectRatio = true,
                Tint = Vector4.One,
                ShowBorder = true,
                BorderColor = new Vector4(1, 1, 1, 0.2f),
                BorderThickness = 1.0f
            };
            
            if (!string.IsNullOrEmpty(_texturePath))
            {
                _imageControl.TexturePath = _texturePath;
            }

            return new List<UIControl> { _imageControl };
        }

        public override string Compile(CompilerContext context)
        {
            if (context.TryGetVariable(Outputs[0], out var existing)) return existing;

            // Generate unique uniform name
            string safeName = Path.GetFileNameWithoutExtension(_texturePath)
                                  .Replace(" ", "_")
                                  .Replace("-", "_")
                                  .Replace(".", "_");
            
            // Use a short hash of the path to ensure uniqueness if multiple textures have the same name
            string hash = Math.Abs(_texturePath.GetHashCode()).ToString("X");
            string uniformName = $"u_tex_{safeName}_{hash}";

            // Register sampler in context
            if (!context.Samplers.ContainsKey(uniformName))
            {
                context.Samplers.Add(uniformName, _texturePath);
            }

            // Generate variable name for the sampled color
            string varName = $"texColor_{hash}";
            
            // Add sampling code. 
            // Note: vTexCoord is provided by standard engine vert shaders (pbr.vert)
            string sampleExpr = Renderer.IsVulkan
                ? $"textureGrad({uniformName}, vTexCoord, duv_dx, duv_dy)"
                : $"texture({uniformName}, vTexCoord)";

            if (IsSRGB)
            {
                context.AddCode($"    vec4 {varName} = {sampleExpr};");
                context.AddCode($"    {varName}.rgb = pow({varName}.rgb, vec3(2.2));");
            }
            else
            {
                context.AddCode($"    vec4 {varName} = {sampleExpr};");
            }

            if (Renderer.IsVulkan)
            {
                context.AddCode($"    ivec2 {varName}_size = textureSize({uniformName}, 0);");
                context.AddCode($"    vec2 {varName}_dx = duv_dx * vec2({varName}_size);");
                context.AddCode($"    vec2 {varName}_dy = duv_dy * vec2({varName}_size);");
                context.AddCode($"    float {varName}_maxD = max(dot({varName}_dx, {varName}_dx), dot({varName}_dy, {varName}_dy));");
                context.AddCode($"    float {varName}_lod = max(0.0, 0.5 * log2({varName}_maxD));");
                context.AddCode($"    {varName}.a = clamp({varName}.a * (1.0 + {varName}_lod * 0.75), 0.0, 1.0);");
            }

            // Register variables for each output pin
            context.RegisterVariable(Outputs[0], varName);           // RGBA
            context.RegisterVariable(Outputs[1], $"{varName}.r");    // R
            context.RegisterVariable(Outputs[2], $"{varName}.g");    // G
            context.RegisterVariable(Outputs[3], $"{varName}.b");    // B
            context.RegisterVariable(Outputs[4], $"{varName}.a");    // A

            return varName;
        }
    }
}
