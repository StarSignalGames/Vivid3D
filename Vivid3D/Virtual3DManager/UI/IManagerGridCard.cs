using OpenTK.Mathematics;

namespace Vivid3D.Manager.UI
{
    internal interface IManagerGridCard
    {
        Vector2 BaseSize { get; set; }
        float HoverAmount { get; }
        float HoverScale { get; }
    }
}
