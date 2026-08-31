using Virtual3D.UI;
using System.Text;

namespace Virtual3D.Graphs
{
    /// <summary>
    /// The terminal node of a material graph. 
    /// This node defines the final output properties of the material.
    /// </summary>
    [Node("Material Output (Full)")]
    [NodeCategory("Output")]
    public class MaterialOutputNode : MaterialNode
    {
        public MaterialOutputNode() : base("Material Output", "Terminal node for standard PBR materials. Defines color, roughness, and other physical properties.")
        {
            AddInput("Albedo", PinType.Vec4);
            AddInput("Metallic", PinType.Float);
            AddInput("Roughness", PinType.Float);
            AddInput("Normal", PinType.Vec3);
            AddInput("Emissive", PinType.Vec3);
            AddInput("AO", PinType.Float);
            AddInput("Alpha", PinType.Float);
            AddInput("Displacement", PinType.Vec3);
        }

        public override System.Collections.Generic.List<UIControl> CreateInlineControls(float nodeWidth)
        {
            return new System.Collections.Generic.List<UIControl>();
        }

        [NodeProperty]
        public float DiscardThreshold { get; set; } = 0.001f;

        [NodeProperty]
        public bool FlipNormalY { get; set; } = false;

        /// <summary>
        /// When true, alpha is blended in a forward transparent pass after deferred lighting.
        /// When false, alpha is a deferred cutout (discard).
        /// </summary>
        [NodeProperty]
        public bool TransparentPath { get; set; } = false;

        /// <summary>
        /// When true, the lit scene is grabbed and distorted by this material's normal
        /// (screen-space refraction). Replaces forward alpha blending so the undistorted
        /// scene is not composited on top. Transparent Path still drives colored shadows.
        /// </summary>
        [NodeProperty]
        public bool RefractionPath { get; set; } = false;

        /// <summary>View-space travel distance scale for Refraction Path ray march (default 0.04 ≈ 2 m).</summary>
        [NodeProperty]
        public float RefractionStrength { get; set; } = 0.04f;

        [NodeProperty]
        public bool CullBackface { get; set; } = true;

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) return ""; // Terminal node
            context.TemplateName = "pbr";

            // Gather and inject values into the local variables that the PBR template expects
            // Only override if the pin is actually connected to the graph
            context.AddCode("\n    // --- Graph Output Overrides ---");
            
            if (Inputs[0].Links.Count > 0)
            {
                string albedoVar = context.GetConnectedVariable(Inputs[0]);
                context.AddCode($"    albedo = {albedoVar}.rgb;");
                context.AddCode($"    alpha = {albedoVar}.a;");
            }

            if (Inputs[1].Links.Count > 0) context.AddCode($"    metallic = {context.GetConnectedVariable(Inputs[1])};");
            if (Inputs[2].Links.Count > 0) context.AddCode($"    roughness = {context.GetConnectedVariable(Inputs[2])};");
            if (Inputs[5].Links.Count > 0) context.AddCode($"    ao = {context.GetConnectedVariable(Inputs[5])};");
            if (Inputs[4].Links.Count > 0) context.AddCode($"    emissive = {context.GetConnectedVariable(Inputs[4])};");
            if (Inputs[6].Links.Count > 0) context.AddCode($"    alpha = {context.GetConnectedVariable(Inputs[6])};");

            if (!TransparentPath)
                context.AddCode($"    if (alpha < {DiscardThreshold.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)}) discard;");
            
            // Handle normal override if connected
            if (Inputs[3].Links.Count > 0)
            {
                string normVar = context.GetConnectedVariable(Inputs[3]);
                if (FlipNormalY)
                {
                    context.AddCode($"    vec3 _adjNorm = {normVar};");
                    context.AddCode($"    _adjNorm.g = 1.0 - _adjNorm.g;");
                    context.AddCode($"    N = normalize(vTBN * _adjNorm);");
                }
                else
                {
                    context.AddCode($"    N = normalize(vTBN * {normVar});");
                }
            }

            context.MarkCompiled(this);
            return "";
        }
    }
}
