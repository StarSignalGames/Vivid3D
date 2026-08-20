using Virtual3D.UI;

namespace Virtual3D.Graphs
{
    /// <summary>
    /// Unlit raytracer material output. Compiles to the same closest-hit template as PBR RT,
    /// with metallic &lt; -1 so lighting, shadows, and reflections are skipped.
    /// Scene RT settings (env intensity, roughness bias for denoise guides, bounce/alpha) still apply.
    /// </summary>
    [Node("Material Output (Raytracer Simple)")]
    [NodeCategory("Output")]
    public class MaterialOutputRaytracerSimple : MaterialNode
    {
        public MaterialOutputRaytracerSimple()
            : base("Material Output (Raytracer Simple)", "Unlit raytraced materials. Color is written directly; scene RT settings still apply.")
        {
            AddInput("Color", PinType.Vec4);
        }

        public override System.Collections.Generic.List<UIControl> CreateInlineControls(float nodeWidth)
        {
            return new System.Collections.Generic.List<UIControl>();
        }

        [NodeProperty]
        public bool CullBackface { get; set; } = true;

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) return "";
            context.TemplateName = "rt_chit_simple";

            context.AddCode("\n    // --- Graph Output Overrides (Raytracer Simple) ---");
            if (Inputs[0].Links.Count > 0)
            {
                string color = context.GetConnectedVariable(Inputs[0]);
                context.AddCode($"    albedo = {color}.rgb;");
                context.AddCode($"    alpha = {color}.a;");
                context.AddCode($"    emissive = {color}.rgb;");
            }
            else
            {
                context.AddCode("    emissive = albedo;");
            }
            context.AddCode("    metallic = -2.0;");

            context.MarkCompiled(this);
            return "";
        }
    }
}
