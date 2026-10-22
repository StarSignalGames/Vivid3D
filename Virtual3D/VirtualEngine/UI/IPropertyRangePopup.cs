using OpenTK.Mathematics;
using Virtual3D.Input;
using System;
using System.Globalization;

namespace Virtual3D.UI
{
    public class IPropertyRangePopup : IWindow
    {
        private readonly NumberInput _minInput;
        private readonly NumberInput _maxInput;
        private readonly TextLabel _hintLabel;

        public Action<float, float>? OnApply { get; set; }
        public Action? OnResetDefault { get; set; }
        public Action? OnClosed { get; set; }

        public IPropertyRangePopup(string propertyLabel, float min, float max, float defaultMin, float defaultMax, bool hasOverride)
        {
            Title = "Edit Slider Range";
            Size = new Vector2(280, 210);
            ShowTitleBar = true;
            IsDraggable = true;
            IsResizable = false;
            ShowCloseButton = true;
            BackgroundColor = new Vector4(0.14f, 0.14f, 0.17f, 1.0f);

            var root = new IVBox { Padding = new Vector4(12, 8, 12, 12), Interval = 8, AutoSizeChildren = false };
            root.Size = new Vector2(280, 180);
            AddChild(root);

            root.AddChild(new TextLabel
            {
                Text = propertyLabel,
                Size = new Vector2(250, 20),
                TextScale = 0.72f,
                TextColor = new Vector4(0.85f, 0.88f, 0.95f, 1.0f)
            });

            // Min may be negative; Max is the positive end. Either side can be signed.
            _minInput = AddField(root, "Min (−)", min);
            _maxInput = AddField(root, "Max (+)", max);

            _hintLabel = new TextLabel
            {
                Text = $"Default: {Format(defaultMin)} … {Format(defaultMax)}" + (hasOverride ? " (customized)" : ""),
                Size = new Vector2(250, 18),
                TextScale = 0.58f,
                TextColor = new Vector4(0.65f, 0.68f, 0.75f, 1.0f)
            };
            root.AddChild(_hintLabel);

            var btnRow = new IHBox { Size = new Vector2(250, 28), Interval = 6, AutoSizeChildren = false };
            var resetBtn = new TextButton { Text = "Default", Size = new Vector2(72, 26), TextScale = 0.62f, ShowBody = true };
            var cancelBtn = new TextButton { Text = "Cancel", Size = new Vector2(72, 26), TextScale = 0.62f, ShowBody = true };
            var applyBtn = new TextButton { Text = "Apply", Size = new Vector2(72, 26), TextScale = 0.62f, ShowBody = true, NormalColor = new Vector4(0.2f, 0.42f, 0.78f, 1.0f) };

            resetBtn.OnClick = () => OnResetDefault?.Invoke();
            cancelBtn.OnClick = Close;
            applyBtn.OnClick = TryApply;

            btnRow.AddChild(resetBtn);
            btnRow.AddChild(cancelBtn);
            btnRow.AddChild(applyBtn);
            root.AddChild(btnRow);

            root.OnUpdateAction = _ =>
            {
                root.Size = new Vector2(Size.X - 4, Size.Y - GetContentOffset());
            };
        }

        public void SetRange(float min, float max, float defaultMin, float defaultMax, bool hasOverride)
        {
            _minInput.SetValue(min, notify: false);
            _maxInput.SetValue(max, notify: false);
            _hintLabel.Text = $"Default: {Format(defaultMin)} … {Format(defaultMax)}" + (hasOverride ? " (customized)" : "");
        }

        private NumberInput AddField(IVBox root, string label, float value)
        {
            var row = new IHBox { Size = new Vector2(250, 24), Interval = 8, AutoSizeChildren = false };
            row.AddChild(new TextLabel { Text = label, Size = new Vector2(58, 24), TextScale = 0.68f });
            var input = new NumberInput { Value = value, Size = new Vector2(172, 24), TextScale = 0.72f, Min = -1000000, Max = 1000000 };
            row.AddChild(input);
            root.AddChild(row);
            return input;
        }

        private void TryApply()
        {
            _minInput.CommitPendingEdit();
            _maxInput.CommitPendingEdit();

            float min = (float)_minInput.Value;
            float max = (float)_maxInput.Value;
            if (max <= min)
            {
                _hintLabel.Text = "Max must be greater than min.";
                _hintLabel.TextColor = new Vector4(1.0f, 0.45f, 0.45f, 1.0f);
                return;
            }

            OnApply?.Invoke(min, max);
            Close();
        }

        public void Close()
        {
            if (!IsVisible)
                return;

            IsVisible = false;
            IsEnabled = false;
            OnClosed?.Invoke();
            if (OwnerUI != null)
                OwnerUI.RemoveOverlay(this);
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            if (GameInput.IsButtonPressed((int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left) && !IsMouseWithinBounds())
                Close();
        }

        private static string Format(float value) =>
            value.ToString("0.####", CultureInfo.InvariantCulture);
    }
}
