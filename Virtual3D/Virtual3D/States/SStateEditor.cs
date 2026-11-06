using System;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.States;
using Virtual3D.UI;
using VirtualEditor.Localization;
using VirtualEditor.UI;

namespace VirtualEditor.States
{
    /// <summary>Hub / standalone host that fills the client with <see cref="IStateEditor"/>.</summary>
    public class SStateEditor : State
    {
        private Draw2D? _renderer;
        private IStateEditor? _editor;
        private string? _pendingPath;

        public SStateEditor() { }

        public SStateEditor(string? openPath)
        {
            _pendingPath = openPath;
        }

        public override void InitState()
        {
            base.InitState();
            GameManager.ScreenSize = new Vector2(Window.ClientSize.X, Window.ClientSize.Y);
            _renderer = new Draw2D(Window.FramebufferSize.X, Window.FramebufferSize.Y);

            _editor = new IStateEditor
            {
                ShowTitleBar = true,
                ShowCloseButton = true,
                IsDraggable = false,
                Position = Vector2.Zero,
                Size = new Vector2(Window.ClientSize.X, Window.ClientSize.Y),
                OnClose = () =>
                {
                    Window.PopState();
                    Window.PushState(new SEditorMain());
                }
            };
            UI.AddControl(_editor);
            UI.LayoutShellContent(_editor, Window.ClientSize.X, Window.ClientSize.Y);

            if (!string.IsNullOrWhiteSpace(_pendingPath))
                _editor.LoadFromPath(_pendingPath!);

            Console.WriteLine("[SStateEditor] " + Loc.T("State Editor ready."));
        }

        public override void UpdateState(FrameEventArgs args)
        {
            if (_editor != null)
                UI.LayoutShellContent(_editor, Window.ClientSize.X, Window.ClientSize.Y);
            base.UpdateState(args);
        }

        public override void RenderState(FrameEventArgs args)
        {
            if (_renderer == null) return;
            // Editor GUI frames feed the GUI profiler too (GameState only covers the game).
            _renderer.Begin();
            UI.Render(_renderer);
            _renderer.End();
        }

        public override void ResizeState(ResizeEventArgs e)
        {
            base.ResizeState(e);
            GameManager.ScreenSize = new Vector2(e.Width, e.Height);
            _renderer?.Resize(Window.FramebufferSize.X, Window.FramebufferSize.Y);
            if (_editor != null)
                UI.LayoutShellContent(_editor, e.Width, e.Height);
        }
    }
}
