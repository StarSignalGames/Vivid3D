using System;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.UI;
using Virtual3D.World;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Tools → Physics: properties editor bound to <see cref="GlobalPhysics.Current"/>.
    /// </summary>
    public class IPhysicsDialog : IWindow
    {
        private readonly IPropertiesEditor _editor;

        public IPhysicsDialog()
        {
            Title = Loc.T("Physics");
            Size = new Vector2(380, 320);
            ShowCloseButton = true;
            IsResizable = true;
            EnableScrollbar = false;
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.15f, 1f);

            _editor = new IPropertiesEditor
            {
                Position = new Vector2(0, 0),
                EmptyTargetCaption = Loc.T("No physics settings")
            };
            _editor.TargetObject = GlobalPhysics.Current;
            AddChild(_editor);
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);

            float offset = GetContentOffset();
            float availW = Math.Max(0, Size.X - 2);
            float availH = Math.Max(0, Size.Y - offset - FooterHeight);
            if (availW <= 0 || availH <= 0)
                return;

            if (Math.Abs(_editor.Size.X - availW) > 0.5f || Math.Abs(_editor.Size.Y - availH) > 0.5f)
                _editor.Size = new Vector2(availW, availH);
        }
    }
}
