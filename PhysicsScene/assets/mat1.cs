using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.Graphs;
using OpenTK.Mathematics;
using System.Collections.Generic;

public class mat1 : UserMaterial
{

    public mat1() : base(@"assets/mat1.frag.spv")
    {
        Name = "mat1";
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
