using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.Input;
using System;

namespace Virtual3D.UI
{
    public class IMessageBox : IWindow
    {
        private readonly string _message;
        private ITextEditor _textEditor;
        private TextButton _copyButton;
        private TextButton _okButton;

        public IMessageBox(string title, string message)
        {
            Title = title;
            _message = message;
            Size = new Vector2(500, 300);
            ShowTitleBar = true;
            IsDraggable = true;
            IsResizable = true;
            ShowCloseButton = true;
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.15f, 1.0f);

            var root = new IVBox { Padding = new Vector4(15), Interval = 15, AutoSizeChildren = false };
            AddChild(root);

            _textEditor = new ITextEditor
            {
                FullText = message,
                IsReadOnly = true,
                WordWrap = true,
                Size = new Vector2(470, 200)
            };
            root.AddChild(_textEditor);

            var buttonRow = new IHBox { Size = new Vector2(470, 32), Interval = 12, AutoSizeChildren = false };

            _copyButton = new TextButton
            {
                Text = "Copy Details",
                Size = new Vector2(130, 32),
                TextScale = 0.85f,
                ShowBody = true
            };
            _copyButton.OnClick = () =>
            {
                GameInput.ClipboardString = _message;
                _copyButton.Text = "Copied!";
            };
            buttonRow.AddChild(_copyButton);

            _okButton = new TextButton
            {
                Text = "OK",
                Size = new Vector2(100, 32),
                TextScale = 0.9f,
                ShowBody = true
            };
            _okButton.OnClick = () => CloseBox();
            buttonRow.AddChild(_okButton);

            root.AddChild(buttonRow);

            root.OnUpdateAction = (args) =>
            {
                root.Size = new Vector2(Size.X, Size.Y - GetContentOffset());
                float innerW = root.Size.X - 30;
                _textEditor.Size = new Vector2(innerW, root.Size.Y - 32 - 45);
                buttonRow.Size = new Vector2(innerW, 32);
                buttonRow.Position = new Vector2(0, _textEditor.Position.Y + _textEditor.Size.Y + 15);
                float rowW = _copyButton.Size.X + buttonRow.Interval + _okButton.Size.X;
                buttonRow.Position = new Vector2((innerW - rowW) * 0.5f, buttonRow.Position.Y);
            };

            OnClose = CloseBox;
        }

        private bool _closing;

        private void CloseBox()
        {
            if (_closing)
                return;
            _closing = true;
            OnClose = null;
            IsVisible = false;
            IsEnabled = false;
            if (OwnerUI == null)
                return;
            // Shown as an overlay so it paints above the dock; RemoveControl alone misses Overlays.
            if (OwnerUI.Overlays.Contains(this))
                OwnerUI.RemoveOverlay(this);
            else
                OwnerUI.RemoveControl(this);
        }

        /// <summary>
        /// Show a message box on the given UI as a topmost overlay (always a visible window).
        /// </summary>
        public static IMessageBox Show(GameUI ui, string title, string message)
        {
            if (ui == null)
                throw new ArgumentNullException(nameof(ui));

            var msgBox = new IMessageBox(title, message);
            // Stay on the main editor canvas — never treat as an OS-floating overlay host child.
            msgBox.ExternalOverlayHost = null;
            msgBox.IsVisible = true;
            msgBox.IsEnabled = true;
            msgBox.Position = new Vector2(400, 250);

            var host = Virtual3D.Core.GameManager.StateHost;
            if (host != null && host.ClientSize.X > 0 && host.ClientSize.Y > 0)
            {
                float w = MathF.Min(720f, MathF.Max(500f, host.ClientSize.X * 0.55f));
                float h = MathF.Min(480f, MathF.Max(300f, host.ClientSize.Y * 0.45f));
                msgBox.Size = new Vector2(w, h);
                msgBox.Position = new Vector2(
                    MathF.Max(20f, (host.ClientSize.X - msgBox.Size.X) * 0.5f),
                    MathF.Max(20f, (host.ClientSize.Y - msgBox.Size.Y) * 0.5f));
            }

            // Overlay renders above Dock / roots / menu — Roots-only dialogs were easy to miss.
            ui.AddOverlay(msgBox);
            msgBox.ExternalOverlayHost = null;
            return msgBox;
        }
    }
}
