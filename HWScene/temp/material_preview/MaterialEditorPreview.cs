using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.Graphs;
using OpenTK.Mathematics;
using System.Collections.Generic;

public class MaterialEditorPreview : UserMaterial
{

    public MaterialEditorPreview() : base(null, @"temp/material_preview/MaterialEditorPreview.rchit.spv")
    {
        Name = "MaterialEditorPreview";
        CullBackface = true;
        VulkanResolveSpvPath = @"temp/material_preview/MaterialEditorPreview_preview.frag.spv";
        // Initialize static textures
        Textures["u_tex_PlywoodLowFrequency_basecolor_83B09A3"] = ResourceManager.LoadTexture(@"Textures/Texs/PlywoodLowFrequency_basecolor.png");
        Textures["u_tex_PlywoodLowFrequency_metallic_4F01AD5F"] = ResourceManager.LoadTexture(@"Textures/Texs/PlywoodLowFrequency_metallic.png");
        Textures["u_tex_PlywoodLowFrequency_roughness_33772C7C"] = ResourceManager.LoadTexture(@"Textures/Texs/PlywoodLowFrequency_roughness.png");
        Textures["u_norm_PlywoodLowFrequency_normal_7F214A2B"] = ResourceManager.LoadTexture(@"Textures/Texs/PlywoodLowFrequency_normal.png");
    }

    public override void Apply(Matrix4 model, Matrix4 view, Matrix4 projection, Matrix4 prevModel)
    {
        base.Apply(model, view, projection, prevModel);
    }
}
