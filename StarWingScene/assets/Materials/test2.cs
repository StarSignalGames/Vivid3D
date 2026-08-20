using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.Graphs;
using OpenTK.Mathematics;
using System.Collections.Generic;

public class test2 : UserMaterial
{

    public test2() : base(@"Assets/Materials/test2.frag.spv")
    {
        Name = "test2";
        UsesAlphaBlend = true;
        VulkanForwardAlphaSpvPath = @"Assets/Materials/test2_alpha.frag.spv";
        VulkanShadowColorSpvPath = @"Assets/Materials/test2_shadow.frag.spv";
        CullBackface = true;
        // Initialize static textures
        Textures["u_tex_tex1_566509B4"] = ResourceManager.LoadTexture(@"tex1.png");
    }

    public override void Apply(Matrix4 model, Matrix4 view, Matrix4 projection, Matrix4 prevModel)
    {
        base.Apply(model, view, projection, prevModel);
    }
}
