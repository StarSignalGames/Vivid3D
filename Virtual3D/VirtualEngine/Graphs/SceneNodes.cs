using Virtual3D.UI;
using OpenTK.Mathematics;

namespace Virtual3D.Graphs
{
    [Node("Scene Albedo")]
    [NodeCategory("Input/Scene")]
    public class SceneAlbedoNode : PostProcessNode
    {
        public SceneAlbedoNode() : base("Scene Albedo", "The color output of the current scene preview.")
        {
            AddOutput("Color", PinType.Tex2D);
            Size = new Vector2(180, 80);
        }
    }

    [Node("Scene Depth")]
    [NodeCategory("Input/Scene")]
    public class SceneDepthNode : PostProcessNode
    {
        public SceneDepthNode() : base("Scene Depth", "The depth buffer of the current scene preview.")
        {
            AddOutput("Depth", PinType.Tex2D);
            Size = new Vector2(180, 80);
        }
    }
}
