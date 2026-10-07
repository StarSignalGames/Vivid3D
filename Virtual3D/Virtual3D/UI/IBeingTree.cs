using OpenTK.Mathematics;
using Virtual3D.UI;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Being hierarchy tree (not the scene graph). Blank scaffold for now.
    /// </summary>
    public sealed class IBeingTree : IWindow
    {
        public IBeingTree()
        {
            Title = Loc.T("Tree");
            ShowTitleBar = true;
            IsDraggable = false;
            IsResizable = false;
            GlassTitleBar = false;
            GlassContent = false;
            BackgroundColor = new Vector4(0.09f, 0.09f, 0.11f, 1.0f);
            EnableScrollbar = false;
        }
    }
}
