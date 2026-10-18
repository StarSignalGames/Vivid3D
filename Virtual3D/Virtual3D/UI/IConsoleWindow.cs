using Virtual3D.Core;
using Virtual3D.Input;
using Virtual3D.UI;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    public class IConsoleWindow : IWindow, IEditorConsole
    {
        private const float FilterBarHeight = 28f;

        private readonly IHBox _filterBar;
        private readonly ICheckbox _chkErrors;
        private readonly ICheckbox _chkWarnings;
        private readonly TextButton _btnCopy;
        private readonly IConsoleTextEditor _consoleEditor;
        private float _copyFlashLeft;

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
                Size = Size,
                ShowErrors = true,
                ShowWarnings = true
            };

            _filterBar = new IHBox
            {
                Position = new Vector2(0, 0),
                Size = new Vector2(Size.X, FilterBarHeight),
                Interval = 12f,
                Padding = new Vector4(8, 2, 8, 2),
                AutoSizeChildren = false
            };

            _chkErrors = new ICheckbox
            {
                Text = Loc.T("Errors"),
                Size = new Vector2(90, 22),
                IsChecked = true,
                TextScale = 0.72f,
                TextColor = IConsoleTextEditor.ErrorColor,
                OnValueChanged = v => _consoleEditor.ShowErrors = v
            };
            _chkWarnings = new ICheckbox
            {
                Text = Loc.T("Warnings"),
                Size = new Vector2(110, 22),
                IsChecked = true,
                TextScale = 0.72f,
                TextColor = IConsoleTextEditor.WarningColor,
                OnValueChanged = v => _consoleEditor.ShowWarnings = v
            };
            _btnCopy = new TextButton
            {
                Text = Loc.T("Copy"),
                Size = new Vector2(72, 22),
                TextScale = 0.72f,
                Tooltip = Loc.T("Copy console text to clipboard (honors Error/Warning filters)")
            };
            _btnCopy.OnClick = CopyFilteredToClipboard;

            _filterBar.AddChild(_chkErrors);
            _filterBar.AddChild(_chkWarnings);
            _filterBar.AddChild(_btnCopy);

            AddChild(_filterBar);
            AddChild(_consoleEditor);

            RegisterEditorConsole();
        }

        private void CopyFilteredToClipboard()
        {
            string text = _consoleEditor.GetFilteredPlainText() ?? "";
            GameInput.ClipboardString = text;
            _btnCopy.Text = Loc.T("Copied");
            _copyFlashLeft = 1.25f;
        }

        public void RegisterEditorConsole()
        {
            if (EngineDiagnostics.EditorConsole != this)
                EngineDiagnostics.EditorConsole = this;
        }

        public void Write(string text, float r, float g, float b)
            => _consoleEditor.EnqueueWrite(text, new Vector4(r, g, b, 1f), ConsoleMessageKind.Info, false);

        public void WriteLine(string text, float r, float g, float b)
            => _consoleEditor.EnqueueWrite(text, new Vector4(r, g, b, 1f), ConsoleMessageKind.Info, true);

        public void Print(string text)
            => _consoleEditor.EnqueueWrite(text ?? "", IConsoleTextEditor.InfoColor, ConsoleMessageKind.Info, true);

        public void PrintError(string text)
            => _consoleEditor.EnqueueWrite(text ?? "", IConsoleTextEditor.ErrorColor, ConsoleMessageKind.Error, true);

        public void PrintWarning(string text)
            => _consoleEditor.EnqueueWrite(text ?? "", IConsoleTextEditor.WarningColor, ConsoleMessageKind.Warning, true);

        public void Clear()
            => _consoleEditor.ClearBuffer();

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);

            if (_copyFlashLeft > 0f)
            {
                _copyFlashLeft -= (float)args.Time;
                if (_copyFlashLeft <= 0f)
                    _btnCopy.Text = Loc.T("Copy");
            }

            float consoleOffset = GetContentOffset();
            _filterBar.Position = new Vector2(1, consoleOffset);
            _filterBar.Size = new Vector2(Size.X - 2, FilterBarHeight);

            float editorTop = consoleOffset + FilterBarHeight;
            _consoleEditor.Position = new Vector2(1, editorTop);
            _consoleEditor.Size = new Vector2(Size.X - 2, Math.Max(0, Size.Y - editorTop));
        }

        public void Unregister()
        {
            if (EngineDiagnostics.EditorConsole == this)
                EngineDiagnostics.EditorConsole = null;
        }
    }
}
