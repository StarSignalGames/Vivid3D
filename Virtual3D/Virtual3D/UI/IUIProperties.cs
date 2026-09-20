using Virtual3D.UI;
using OpenTK.Mathematics;
using VirtualEditor;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    public class IUIProperties : IWindow
    {
        private IPropertiesEditor _editor;

        public IUIProperties()
        {
            Title = Loc.T("UI Properties");
            ShowTitleBar = true;
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.15f, 1.0f);

            _editor = new IPropertiesEditor { Position = new Vector2(0, 0) };
            AddChild(_editor);
        }

        public void SetTarget(UIControl? control)
        {
            if (_editor != null)
                _editor.TargetObject = ResolvePropertiesTarget(control);
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            
            _editor.Size = Size;

            var target = ResolvePropertiesTarget(GUIDesignerGlobals.CurrentControl);
            if (!ReferenceEquals(_editor.TargetObject, target))
                _editor.TargetObject = target;
        }

        /// <summary>
        /// Empty canvas (or the board itself) shows document-wide GUI settings.
        /// </summary>
        private static UIControl? ResolvePropertiesTarget(UIControl? selected)
        {
            if (selected != null && selected is not IDesignerBoard)
                return selected;

            if (GUIDesignerGlobals.ActiveViewport is IGUIViewport vp)
            {
                foreach (var root in vp.ViewportUI.Roots)
                {
                    if (root is IDesignerBoard board)
                        return board;
                }
            }

            return selected;
        }
    }
}
