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
        CullBackface = true;
        // Initialize static textures
        Textures["u_tex_SmoothRockFloor_albedo_7512C4DF"] = ResourceManager.LoadTexture(@"assets/tex/SmoothRockFloor_albedo.png");
        Textures["u_norm_SmoothRockFloor_normal_1CDFB25D"] = ResourceManager.LoadTexture(@"assets/tex/SmoothRockFloor_normal.png");
    }

    public override void Apply(Matrix4 model, Matrix4 view, Matrix4 projection, Matrix4 prevModel)
    {
        base.Apply(model, view, projection, prevModel);
    }
}
