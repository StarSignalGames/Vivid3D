using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using Virtual3D.Input;
using System;
using System.Collections.Generic;

namespace Virtual3D.UI
{
    /// <summary>
    /// A generic UI control for selecting a string from a list.
    /// Displays the current selection and opens a dropdown overlay on click.
    /// </summary>
    public class ISelector : UIControl
    {
        public string Label { get; set; } = "Value";
        public List<string> Items { get; set; } = new List<string>();
        public int SelectedIndex { get; set; } = -1;
        public Action<int>? OnSelectedIndexChanged { get; set; }

        private Dropdown? _activeDropdown;

        public ISelector()
        {
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            Size = new Vector2(160, 30);
        }

        public string? SelectedItem => (SelectedIndex >= 0 && SelectedIndex < Items.Count) ? Items[SelectedIndex] : null;

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button != MouseButton.Left)
                return;

            // Toggle closed if already open
            if (_activeDropdown != null)
            {
                _activeDropdown.Close();
                _activeDropdown = null;
                return;
            }

            if (Items.Count == 0)
                return;

            // Same pattern as EnumSelector: local position under this control, parented for
            // transform, SuppressOutsideClickOnce so the opening click does not instantly close it.
            var dropdownItems = new List<string>(Items);
            float initialHeight = Math.Min(240, dropdownItems.Count * 30 + 2);

            _activeDropdown = new Dropdown
            {
                Position = new Vector2(0, Size.Y),
                Size = new Vector2(Size.X, initialHeight),
                Items = dropdownItems,
                TextScale = TextScale > 0.01f ? TextScale : 0.7f,
                SuppressOutsideClickOnce = true,
                SelectedIndex = SelectedIndex
            };
            _activeDropdown.ScrollToIndex(SelectedIndex);

            _activeDropdown.OnItemSelected = (index) =>
            {
                if (index >= 0 && index < Items.Count)
                {
                    SelectedIndex = index;
                    OnSelectedIndexChanged?.Invoke(index);
                }
                _activeDropdown = null;
            };

            if (OwnerUI != null)
            {
                OwnerUI.AddOverlay(_activeDropdown);
                _activeDropdown.Parent = this;
            }
            else
            {
                AddChild(_activeDropdown);
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            // Using local coordinates (relative to Vector2.Zero)
            // because the renderer already has our world transform pushed.

            Vector4 topColor = new Vector4(0.18f, 0.18f, 0.22f, 1.0f);
            Vector4 bottomColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            if (IsHovered)
            {
                topColor *= 1.2f;
                bottomColor *= 1.2f;
            }
            renderer.DrawRectVerticalGradient(Vector2.Zero, Size, topColor, bottomColor, null);

            Vector4 borderColor = IsHovered ? new Vector4(0.35f, 0.55f, 0.95f, 1.0f) : new Vector4(0.25f, 0.25f, 0.28f, 1.0f);
            renderer.DrawRectOutline(Vector2.One, Size - Vector2.One * 2, borderColor, 1.0f);

            if (font != null)
            {
                string text = SelectedItem ?? "None";
                float textY = (Size.Y - font.Height * TextScale) * 0.5f + font.Ascent * TextScale;

                string prefix = Label + ": ";
                font.DrawString(renderer, prefix, new Vector2(10, textY), TextScale, new Vector4(1, 1, 1, 0.5f));

                float prefixW = font.MeasureString(prefix, TextScale).X;
                font.DrawString(renderer, text, new Vector2(10 + prefixW, textY), TextScale, Vector4.One);

                float arrowX = Size.X - 16;
                float arrowY = Size.Y * 0.5f;
                renderer.DrawLine(new Vector2(arrowX - 4, arrowY - 2), new Vector2(arrowX, arrowY + 2), Vector4.One * 0.6f, 1.5f);
                renderer.DrawLine(new Vector2(arrowX, arrowY + 2), new Vector2(arrowX + 4, arrowY - 2), Vector4.One * 0.6f, 1.5f);
            }
        }
    }
}
