using OpenTK.Mathematics;
using Virtual3D.Draw;
using System;

namespace Virtual3D.UI
{
    public class IBuildProgressWindow : IWindow
    {
        private TextLabel _statusLabel;
        private IProgressBar _progressBar;
        private TextLabel _fileLabel;

        public IBuildProgressWindow()
        {
            Title = "Building Content";
            Size = new Vector2(500, 180);
            ShowTitleBar = true;
            IsDraggable = false;
            IsResizable = false;
            ShowCloseButton = false; // Don't allow closing while building
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.15f, 1.0f);

            var root = new IVBox 
            { 
                Padding = new Vector4(20), 
                Interval = 15, 
                AutoSizeChildren = false,
                HorizontalAlignment = UIAlignment.Left
            };
            AddChild(root);

            _statusLabel = new TextLabel
            {
                Text = "Processing project assets...",
                Size = new Vector2(460, 24),
                TextScale = 0.9f,
                TextColor = new Vector4(1, 1, 1, 1)
            };
            root.AddChild(_statusLabel);

            _progressBar = new IProgressBar
            {
                Size = new Vector2(460, 24),
                Progress = 0.0f
            };
            root.AddChild(_progressBar);

            _fileLabel = new TextLabel
            {
                Text = "",
                Size = new Vector2(460, 20),
                TextScale = 0.75f,
                TextColor = new Vector4(0.7f, 0.7f, 0.7f, 1.0f)
            };
            root.AddChild(_fileLabel);

            root.OnUpdateAction = (args) => {
                root.Size = new Vector2(Size.X, Size.Y - GetContentOffset());
            };
        }

        public void UpdateProgress(int current, int total, string fileName)
        {
            float alpha = total > 0 ? (float)current / total : 0;
            _progressBar.Progress = alpha;
            _fileLabel.Text = $"({current}/{total}) {fileName}";
            
            if (current == total && total > 0)
            {
                _statusLabel.Text = "Build complete!";
            }
        }

        public static IBuildProgressWindow Show(GameUI ui)
        {
            var win = new IBuildProgressWindow();
            // Center on UI
            win.Position = new Vector2((ui.Size.X - win.Size.X) * 0.5f, (ui.Size.Y - win.Size.Y) * 0.5f);
            ui.AddControl(win);
            return win;
        }
    }
}
