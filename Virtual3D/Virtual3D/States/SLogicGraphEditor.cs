using Virtual3D.States;
using Virtual3D.UI;
using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.Graphs;
using Virtual3D.Input;
using VirtualEditor.UI;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System;

namespace VirtualEditor.States
{
    /// <summary>
    /// Editor state that hosts the Logic Graph Editor workspace.
    /// </summary>
    public class SLogicGraphEditor : State
    {
        private Draw2D? _renderer;
        private ILogicGraphEditor? _editorWindow;

        public override void InitState()
        {
            GameManager.ProjectPath = ProjectInfo.CurrentProjectPath;
            base.InitState();
            
            _renderer = new Draw2D(Window.ClientSize.X, Window.ClientSize.Y);

            // Create and position the Logic Graph Editor window
            _editorWindow = new ILogicGraphEditor();
            
            // Initial positioning: Fill most of the screen
            // Initial positioning: Fill entire OS window
            _editorWindow.Size = new Vector2(Window.ClientSize.X, Window.ClientSize.Y);
            _editorWindow.Position = new Vector2(0, 0);
            
            _editorWindow.ShowMaximizeButton = false;
            _editorWindow.ShowMinimizeButton = false;
            _editorWindow.ShowCloseButton = true;
            _editorWindow.IsDraggable = false;
            _editorWindow.IsResizable = false;

            _editorWindow.OnClose = () => {
                Window.PopState();
                Window.PushState(new SEditorMain());
            };

            UI.AddControl(_editorWindow);
            GameUI.FocusedControl = _editorWindow;
            
            Console.WriteLine("[SLogicGraphEditor] Workspace initialized.");
        }

        public override void RenderState(FrameEventArgs args)
        {
            // Darker background for the workspace state
            _renderer?.Clear(new Vector4(0.02f, 0.02f, 0.03f, 1.0f));
            
            _renderer?.Begin();
            UI.Render(_renderer);
            _renderer?.End();
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);
            // UI.Update(args) is already called by base.UpdateState(args)

            if (GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Space))
            {
                // Only open if we aren't typing in a search bar or similar
                bool canOpen = GameUI.FocusedControl == null 
                            || GameUI.FocusedControl is IGraphEditor 
                            || GameUI.FocusedControl is INodeControl
                            || GameUI.FocusedControl == _editorWindow;
                            
                if (canOpen) _editorWindow?.OpenNodeSelector();
            }
        }

        public override void ResizeState(ResizeEventArgs e)
        {
            base.ResizeState(e);
            _renderer?.Dispose();
            _renderer = new Draw2D(e.Width, e.Height);
            
            if (_editorWindow != null)
            {
                // Maintain fullscreen flush layout
                _editorWindow.Size = new Vector2(e.Width, e.Height);
                _editorWindow.Position = new Vector2(0, 0);
            }
        }

        public override void DestroyState()
        {
            if (_editorWindow != null)
            {
                UI.RemoveControl(_editorWindow);
                _editorWindow = null;
            }

            _renderer?.Dispose();
            _renderer = null;

            base.DestroyState();
        }
    }
}
