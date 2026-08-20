using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.Graphs;
using OpenTK.Mathematics;
using System.Collections.Generic;

public class test1 : UserMaterial
{

    public test1() : base(@"Assets/Materials/test1.frag.spv")
    {
        Name = "test1";
        UsesAlphaBlend = true;
        VulkanForwardAlphaSpvPath = @"Assets/Materials/test1_alpha.frag.spv";
        VulkanShadowColorSpvPath = @"Assets/Materials/test1_shadow.frag.spv";
        CullBackface = true;
        // Initialize static textures
        Textures["u_tex_SmoothRockFloor_albedo_7D6111F9"] = ResourceManager.LoadTexture(@"Terrain/SmoothRockFloor_albedo.png");
    }

    public override void Apply(Matrix4 model, Matrix4 view, Matrix4 projection, Matrix4 prevModel)
    {
        base.Apply(model, view, projection, prevModel);
    }
}
