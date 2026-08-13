using Virtual3D.UI;
using OpenTK.Mathematics;
using System;

namespace VirtualEditor.UI
{
    public class INewMapDialog : IWindow
    {
        public Action<int, int, int, int, int>? OnCreate { get; set; }

        private NumberInput _txtWidth;
        private NumberInput _txtHeight;
        private NumberInput _txtDepth;
        private NumberInput _txtTileW;
        private NumberInput _txtTileH;

        public INewMapDialog()
        {
            Title = "New Map";
            Size = new Vector2(300, 280);
            ShowCloseButton = true;
            IsResizable = false;
            BackgroundColor = new Vector4(0.15f, 0.15f, 0.18f, 1.0f);

            var root = new IVBox { Padding = new Vector4(15, 10, 15, 15), Interval = 10, AutoSizeChildren = false };
            root.Size = new Vector2(300, 250);
            
            _txtWidth = AddNumericField(root, "Map Width", 50);
            _txtHeight = AddNumericField(root, "Map Height", 50);
            _txtDepth = AddNumericField(root, "Map Depth", 1);
            
            // Separator line
            var separator = new UIControl { Size = new Vector2(270, 1), BackgroundColor = new Vector4(1, 1, 1, 0.1f) };
            root.AddChild(separator);
            
            _txtTileW = AddNumericField(root, "Tile Width", 64);
            _txtTileH = AddNumericField(root, "Tile Height", 64);

            root.AddChild(new UIControl { Size = new Vector2(1, 10) }); // Bottom spacing

            var btnRow = new IHBox { Interval = 10, Size = new Vector2(270, 30), AutoSizeChildren = false };
            var btnCreate = new IButton { Text = "Create", Size = new Vector2(100, 26), Color = new Vector4(0.2f, 0.4f, 0.8f, 1.0f) };
            btnCreate.OnClick = () => {
                if (float.TryParse(_txtWidth.Text, out float w) &&
                    float.TryParse(_txtHeight.Text, out float h) &&
                    float.TryParse(_txtDepth.Text, out float d) &&
                    float.TryParse(_txtTileW.Text, out float tw) &&
                    float.TryParse(_txtTileH.Text, out float th))
                {
                    OnCreate?.Invoke((int)w, (int)h, (int)d, (int)tw, (int)th);
                    CloseWindow();
                }
            };
            
            var btnCancel = new IButton { Text = "Cancel", Size = new Vector2(100, 26) };
            btnCancel.OnClick = CloseWindow;

            btnRow.AddChild(new UIControl { Size = new Vector2(50, 1) }); // Spacer
            btnRow.AddChild(btnCancel);
            btnRow.AddChild(btnCreate);
            root.AddChild(btnRow);

            AddChild(root);
        }

        private NumberInput AddNumericField(IVBox root, string label, float defaultValue)
        {
            var row = new IHBox { Size = new Vector2(270, 24), Interval = 10, AutoSizeChildren = false };
            row.AddChild(new TextLabel { Text = label, Size = new Vector2(110, 24), TextScale = 0.7f });
            var input = new NumberInput { Text = defaultValue.ToString(), Size = new Vector2(130, 24), TextScale = 0.75f, DefaultValue = defaultValue, Min = 1, Max = 4096 };
            row.AddChild(input);
            root.AddChild(row);
            return input;
        }

        private void CloseWindow()
        {
            IsVisible = false;
            IsEnabled = false;
            OnClose?.Invoke();
        }
    }
}
