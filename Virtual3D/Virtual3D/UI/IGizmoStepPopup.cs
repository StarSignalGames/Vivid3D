using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Input;
using Virtual3D.UI;
using VirtualEditor.Localization;
using System;

namespace VirtualEditor.UI
{
    /// <summary>Small overlay to edit translate/rotate gizmo snap step size.</summary>
    public class IGizmoStepPopup : UIControl
    {
        private readonly NumberInput _input;
        private readonly TextLabel _hintLabel;
        public bool SuppressOutsideClickOnce { get; set; } = true;

        public Action<float>? OnApply { get; set; }
        public Action? OnClosed { get; set; }

        public IGizmoStepPopup(string title, float currentStep, bool isRotation, string? hintOverride = null)
        {
            Size = new Vector2(188, 78);
            BackgroundColor = new Vector4(0.14f, 0.14f, 0.17f, 0.98f);
            ClipsContent = false;

            var root = new IVBox
            {
                Position = new Vector2(8, 6),
                Size = new Vector2(172, 66),
                Interval = 6,
                AutoSizeChildren = false
            };
            AddChild(root);

            root.AddChild(new TextLabel
            {
                Text = title,
                Size = new Vector2(172, 18),
                TextScale = 0.62f,
                TextColor = new Vector4(0.85f, 0.88f, 0.95f, 1.0f)
            });

            var row = new IHBox { Size = new Vector2(172, 26), Interval = 6, AutoSizeChildren = false };
            _input = new NumberInput
            {
                Value = currentStep,
                Size = new Vector2(96, 26),
                TextScale = 0.68f,
                Min = 0.001f,
                Max = 100000f,
                DecimalPlaces = isRotation ? 2 : 3,
                Increment = isRotation ? 1f : 0.1f
            };
            // Enter commits the edit and applies — same as clicking Apply.
            _input.OnEnter = _ => TryApply();
            var applyBtn = new TextButton
            {
                Text = Loc.T("Apply"),
                Size = new Vector2(70, 26),
                TextScale = 0.62f,
                ShowBody = true,
                NormalColor = new Vector4(0.2f, 0.42f, 0.78f, 1.0f)
            };
            applyBtn.OnClick = TryApply;
            row.AddChild(_input);
            row.AddChild(applyBtn);
            root.AddChild(row);

            _hintLabel = new TextLabel
            {
                Text = hintOverride ?? (isRotation ? Loc.T("Degrees per snap step") : Loc.T("World units per snap step")),
                Size = new Vector2(172, 14),
                TextScale = 0.52f,
                TextColor = new Vector4(0.62f, 0.65f, 0.72f, 1.0f)
            };
            root.AddChild(_hintLabel);
        }

        public void Close()
        {
            if (!IsVisible) return;

            IsVisible = false;
            IsEnabled = false;
            OnClosed?.Invoke();

            if (OwnerUI != null)
            {
                if (OwnerUI.Overlays.Contains(this)) OwnerUI.RemoveOverlay(this);
                else OwnerUI.RemoveControl(this);
            }

            if (Parent != null) Parent.RemoveChild(this);
            Parent = null;
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);

            if (SuppressOutsideClickOnce)
            {
                SuppressOutsideClickOnce = false;
                return;
            }

            if (GameInput.IsButtonPressed((int)MouseButton.Left) && !IsMouseWithinBounds())
                Close();
        }

        private void TryApply()
        {
            // TextButton cannot take focus, so typed text is still in the edit buffer.
            // Commit before reading Value (same pattern as IPropertyRangePopup).
            _input.CommitPendingEdit();

            float step = (float)_input.Value;
            if (step <= 0f)
            {
                _hintLabel.Text = Loc.T("Step must be greater than zero.");
                _hintLabel.TextColor = new Vector4(1.0f, 0.45f, 0.45f, 1.0f);
                return;
            }

            OnApply?.Invoke(step);
            Close();
        }
    }
}
