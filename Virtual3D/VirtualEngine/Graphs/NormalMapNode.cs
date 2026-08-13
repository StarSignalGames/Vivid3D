using System;
using System.Collections.Generic;
using System.IO;
using Virtual3D.Draw;
using Virtual3D.UI;
using OpenTK.Mathematics;

namespace Virtual3D.Graphs
{
    [Node("Normal Map")]
    [NodeCategory("Textures")]
    public class NormalMapNode : MaterialNode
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
        [System.ComponentModel.Description("Inverts the Green channel (Y). Useful for converting between DirectX and OpenGL normal map formats.")]
        public bool FlipY { get; set; } = false;

        public NormalMapNode() : base("Normal Map", "Samples a normal map texture and converts it to a normalized world-space direction vector.")
        {
            SideBySideLayout = true;
            // Normal Map outputs Vec3 (Linear)
            AddOutput("Normal", PinType.Vec3);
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
                BorderColor = new Vector4(0.4f, 0.4f, 1.0f, 0.4f), // Blueish border for normals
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

            string safeName = Path.GetFileNameWithoutExtension(_texturePath)
                                  .Replace(" ", "_")
                                  .Replace("-", "_")
                                  .Replace(".", "_");
            
            string hash = Math.Abs(_texturePath.GetHashCode()).ToString("X");
            string uniformName = $"u_norm_{safeName}_{hash}";

            if (!context.Samplers.ContainsKey(uniformName))
            {
                context.Samplers.Add(uniformName, _texturePath);
            }

            string varName = $"normalSample_{hash}";
            
            // Standard Normal Sampling:
            // 1. Sample (Linear space)
            // 2. Unpack [0,1] -> [-1,1]
            // 3. Optional Flip Y
            // 4. Normalize
            string sampleExpr = Renderer.IsVulkan
                ? $"textureGrad({uniformName}, vTexCoord, duv_dx, duv_dy)"
                : $"texture({uniformName}, vTexCoord)";
            context.AddCode($"    vec3 {varName} = {sampleExpr}.rgb;");
            if (FlipY)
            {
                context.AddCode($"    {varName}.g = 1.0 - {varName}.g;");
            }
            context.AddCode($"    {varName} = normalize({varName} * 2.0 - 1.0);");

            context.RegisterVariable(Outputs[0], varName);

            return varName;
        }
    }
}
