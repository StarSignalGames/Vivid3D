using Virtual3D.UI;
using Virtual3D.World;
using OpenTK.Mathematics;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    public class IUIProperties : IWindow
    {
        private IPropertiesEditor _editor;
        private UIControl? _lastSelected;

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
            _lastSelected = control;
            if (_editor != null)
                _editor.TargetObject = control;
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            
            _editor.Size = Size;

            var selected = GUIDesignerGlobals.CurrentControl;
            if (selected != _lastSelected)
            {
                _lastSelected = selected;
                // Since UIControl now inherits from GameObject, we can pass it to the properties editor
                _editor.TargetObject = selected;
            }
        }
    }
}
