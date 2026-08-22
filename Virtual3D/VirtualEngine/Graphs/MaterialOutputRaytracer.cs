using Virtual3D.UI;
using System.Text;

namespace Virtual3D.Graphs
{
    /// <summary>
    /// The terminal node of a raytracer material graph.
    /// This node defines the final output properties of the raytracer material.
    /// </summary>
    [Node("Material Output (Raytracer)")]
    [NodeCategory("Output")]
    public class MaterialOutputRaytracer : MaterialNode
    {
        public MaterialOutputRaytracer() : base("Material Output (Raytracer)", "Terminal node for raytraced PBR materials. Defines color, roughness, normal, emissive, ao, and alpha.")
        {
            AddInput("Albedo", PinType.Vec4);
            AddInput("Metallic", PinType.Float);
            AddInput("Roughness", PinType.Float);
            AddInput("Normal", PinType.Vec3);
            AddInput("Emissive", PinType.Vec3);
            AddInput("AO", PinType.Float);
            AddInput("Alpha", PinType.Float);
        }

        public override System.Collections.Generic.List<UIControl> CreateInlineControls(float nodeWidth)
        {
            return new System.Collections.Generic.List<UIControl>();
        }

        [NodeProperty]
        public float DiscardThreshold { get; set; } = 0.001f;

        [NodeProperty]
        public bool CullBackface { get; set; } = true;

        [NodeProperty]
        public bool FlipNormalY { get; set; } = false;

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) return ""; // Terminal node
            context.TemplateName = "rt_chit";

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
            
            // Handle normal override if connected
            if (Inputs[3].Links.Count > 0)
            {
                string normVar = context.GetConnectedVariable(Inputs[3]);
                context.AddCode("    {");
                context.AddCode("        mat3 _tbn = rtBuildWorldTBN(worldNormal, getPos(v0), getPos(v1), getPos(v2), getUV(v0), getUV(v1), getUV(v2));");
                if (FlipNormalY)
                {
                    context.AddCode($"        vec3 _adjNorm = {normVar};");
                    context.AddCode("        _adjNorm.g = 1.0 - _adjNorm.g;");
                    context.AddCode("        N = normalize(_tbn * _adjNorm);");
                }
                else
                {
                    context.AddCode($"        N = normalize(_tbn * {normVar});");
                }
                context.AddCode("    }");
            }

            context.MarkCompiled(this);
            return "";
        }
    }
}
