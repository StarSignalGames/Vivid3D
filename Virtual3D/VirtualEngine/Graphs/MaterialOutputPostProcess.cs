using Virtual3D.UI;
using System.Text;

namespace Virtual3D.Graphs
{
    /// <summary>
    /// A terminal node for post-process material graphs.
    /// </summary>
    [Node("Material Output (Post-Process)")]
    [NodeCategory("Output")]
    public class MaterialOutputPostProcess : MaterialNode
    {
        public MaterialOutputPostProcess() : base("Material Output (Post-Process)", "The final output for screen-space effects and post-process passes.")
        {
            AddInput("Color", PinType.Vec4);
        }

        public override System.Collections.Generic.List<UIControl> CreateInlineControls(float nodeWidth)
        {
            return new System.Collections.Generic.List<UIControl>();
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) return "";
            context.TemplateName = "postprocess";

            string color = context.GetConnectedVariable(Inputs[0]); // Vec4

            context.AddCode("\n    // --- Graph Output Overrides (Post-Process) ---");
            context.AddCode($"    color = {color};");

            context.MarkCompiled(this);
            return "";
        }
    }
}
