using System;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Draw;
using Virtual3D.UI;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Centered modal progress window shown while a long job runs on a background thread.
    /// </summary>
    public sealed class ISceneLoadWindow : IWindow
    {
        private readonly TextLabel _statusLabel;
        private readonly IProgressBar _progressBar;
        private readonly TextLabel _percentLabel;

        private volatile float _progress;
        private string _status = "Loading scene...";
        private readonly object _statusLock = new();

        public ISceneLoadWindow(string sceneName, string? windowTitle = null, string? initialStatus = null)
        {
            Title = string.IsNullOrWhiteSpace(windowTitle) ? "Loading Scene" : windowTitle!;
            Size = new Vector2(480, 170);
            ShowTitleBar = true;
            IsDraggable = false;
            IsResizable = false;
            ShowCloseButton = false;
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.15f, 1.0f);

            var root = new IVBox
            {
                Padding = new Vector4(20),
                Interval = 12,
                AutoSizeChildren = false,
                HorizontalAlignment = UIAlignment.Left
            };
            AddChild(root);

            string status = !string.IsNullOrWhiteSpace(initialStatus)
                ? initialStatus!
                : (string.IsNullOrWhiteSpace(sceneName) ? "Loading scene..." : $"Loading {sceneName}");
            _status = status;

            _statusLabel = new TextLabel
            {
                Text = status,
                Size = new Vector2(440, 24),
                TextScale = 0.85f,
                TextColor = new Vector4(1, 1, 1, 1)
            };
            root.AddChild(_statusLabel);

            _progressBar = new IProgressBar
            {
                Size = new Vector2(440, 24),
                Progress = 0f,
                SmoothAnimation = false,
                ShowPercentage = true
            };
            root.AddChild(_progressBar);

            _percentLabel = new TextLabel
            {
                Text = "0%",
                Size = new Vector2(440, 20),
                TextScale = 0.72f,
                TextColor = new Vector4(0.75f, 0.75f, 0.78f, 1f)
            };
            root.AddChild(_percentLabel);

            root.OnUpdateAction = _ =>
            {
                root.Size = new Vector2(Size.X, Size.Y - GetContentOffset());
            };
        }

        public void Report(float fraction, string status)
        {
            _progress = Math.Clamp(fraction, 0f, 1f);
            lock (_statusLock)
                _status = status ?? "";
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            CenterInOwner();
            float p = _progress;
            _progressBar.Progress = p;
            _percentLabel.Text = $"{(int)(p * 100f)}%";
            lock (_statusLock)
                _statusLabel.Text = _status;
        }

        public static ISceneLoadWindow Show(GameUI ui, string sceneName, string? windowTitle = null, string? initialStatus = null)
        {
            var win = new ISceneLoadWindow(sceneName, windowTitle, initialStatus);
            ui.AddControl(win);
            win.CenterInOwner();
            return win;
        }

        private void CenterInOwner()
        {
            var ui = OwnerUI;
            if (ui == null)
                return;
            Position = new Vector2(
                Math.Max(0f, (ui.Size.X - Size.X) * 0.5f),
                Math.Max(0f, (ui.Size.Y - Size.Y) * 0.5f));
        }
    }
}
