using Virtual3D.UI;
using System.Text;

namespace Virtual3D.Graphs
{
    /// <summary>
    /// A simplified material output node for testing.
    /// </summary>
    [Node("Material Output (Simple)")]
    [NodeCategory("Output")]
    public class MaterialOutputSimple : MaterialNode
    {
        public MaterialOutputSimple() : base("Material Output (Simple)", "A simplified terminal node for unlit or testing materials.")
        {
            AddInput("Color", PinType.Vec4);
        }

        /// <summary>
        /// When true, Color.a is blended in a forward transparent pass after deferred lighting.
        /// When false, alpha is ignored / cutout in the deferred path.
        /// </summary>
        [NodeProperty]
        public bool TransparentPath { get; set; } = false;

        [NodeProperty]
        public bool CullBackface { get; set; } = true;

        public override System.Collections.Generic.List<UIControl> CreateInlineControls(float nodeWidth)
        {
            return new System.Collections.Generic.List<UIControl>();
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) return "";
            context.TemplateName = "simple_template";

            context.AddCode("\n    // --- Graph Output Overrides (Simple) ---");
            if (Inputs[0].Links.Count > 0)
            {
                string color = context.GetConnectedVariable(Inputs[0]); // Vec4
                context.AddCode($"    albedo = {color}.rgb;");
                context.AddCode($"    alpha = {color}.a;");
                context.AddCode($"    emissive = {color}.rgb;");
            }
            else
            {
                context.AddCode($"    emissive = albedo;");
            }
            context.AddCode($"    metallic = -2.0;");

            context.MarkCompiled(this);
            return "";
        }
    }
}
