using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.Graphs;
using OpenTK.Mathematics;
using System.Collections.Generic;

public class MaterialEditorPreview : UserMaterial
{

    public MaterialEditorPreview() : base(@"temp/material_preview/MaterialEditorPreview.frag.spv")
    {
        Name = "MaterialEditorPreview";
        UsesAlphaBlend = true;
        VulkanForwardAlphaSpvPath = @"temp/material_preview/MaterialEditorPreview_alpha.frag.spv";
        VulkanShadowColorSpvPath = @"temp/material_preview/MaterialEditorPreview_shadow.frag.spv";
        CullBackface = true;
        // Initialize static textures
        Textures["u_tex_tex2_A8B1B67"] = ResourceManager.LoadTexture(@"tex2.png");
    }

    public override void Apply(Matrix4 model, Matrix4 view, Matrix4 projection, Matrix4 prevModel)
    {
        base.Apply(model, view, projection, prevModel);
    }
}
