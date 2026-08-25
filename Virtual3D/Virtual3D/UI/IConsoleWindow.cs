using Virtual3D.Core;
using Virtual3D.UI;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    public class IConsoleWindow : IWindow, IEditorConsole
    {
        private readonly IConsoleTextEditor _consoleEditor;

        public IConsoleWindow()
        {
            Title = Loc.T("Console Output");
            Size = new Vector2(880, 200);
            ShowTitleBar = true;
            ShowCloseButton = false;
            IsDraggable = true;
            IsResizable = true;
            BackgroundColor = new Vector4(0.06f, 0.06f, 0.08f, 0.95f);

            _consoleEditor = new IConsoleTextEditor
            {
                Position = new Vector2(0, 0),
                Size = Size
            };

            AddChild(_consoleEditor);

            RegisterEditorConsole();
        }

        public void RegisterEditorConsole()
        {
            if (EngineDiagnostics.EditorConsole != this)
                EngineDiagnostics.EditorConsole = this;
        }

        public void Write(string text, float r, float g, float b)
            => _consoleEditor.EnqueueWrite(text, new Vector4(r, g, b, 1f), false);

        public void WriteLine(string text, float r, float g, float b)
            => _consoleEditor.EnqueueWrite(text, new Vector4(r, g, b, 1f), true);

        public void Clear()
            => _consoleEditor.ClearBuffer();

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);

            float consoleOffset = GetContentOffset();
            _consoleEditor.Position = new Vector2(1, consoleOffset);
            _consoleEditor.Size = new Vector2(Size.X - 2, Math.Max(0, Size.Y - consoleOffset));
        }

        public void Unregister()
        {
            if (EngineDiagnostics.EditorConsole == this)
                EngineDiagnostics.EditorConsole = null;
        }
    }
}
