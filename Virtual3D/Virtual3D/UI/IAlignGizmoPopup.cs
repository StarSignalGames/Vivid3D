using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Input;
using Virtual3D.UI;
using VirtualEditor.Gizmos;
using System;

namespace VirtualEditor.UI
{
    /// <summary>Small overlay for Align gizmo options.</summary>
    public class IAlignGizmoPopup : UIControl
    {
        private static IAlignGizmoPopup? _open;

        public bool IgnoreOutsideClickOnce { get; set; } = true;
        public Action? OnClosed { get; set; }

        public IAlignGizmoPopup()
        {
            Size = new Vector2(196, 92);
            BackgroundColor = new Vector4(0.14f, 0.14f, 0.17f, 0.98f);
            ClipsContent = false;

            var root = new IVBox
            {
                Position = new Vector2(8, 6),
                Size = new Vector2(180, 80),
                Spacing = 6,
                AutoSizeChildren = false
            };
            AddChild(root);

            root.AddChild(new TextLabel
            {
                Text = "Align Tool",
                Size = new Vector2(180, 16),
                TextScale = 0.62f,
                TextColor = new Vector4(0.85f, 0.88f, 0.95f, 1.0f)
            });

            var check = new ICheckbox
            {
                Text = "Align to Normal",
                Size = new Vector2(180, 24),
                TextScale = 0.62f,
                IsChecked = GizmoGlobals.AlignToNormal
            };
            check.OnValueChanged = on => GizmoGlobals.AlignToNormal = on;
            root.AddChild(check);

            var smart = new ICheckbox
            {
                Text = "Smart Align",
                Size = new Vector2(180, 24),
                TextScale = 0.62f,
                IsChecked = GizmoGlobals.SmartAlign
            };
            smart.OnValueChanged = on => GizmoGlobals.SmartAlign = on;
            root.AddChild(smart);
        }

        public static void Show(GameUI? ui, Vector2 screenPos)
        {
            if (ui == null)
                return;

            _open?.Close();

            var popup = new IAlignGizmoPopup();
            popup.Position = screenPos + new Vector2(8f, 8f);

            float maxX = ui.Size.X - popup.Size.X - 8f;
            float maxY = ui.Size.Y - popup.Size.Y - 8f;
            popup.Position = new Vector2(
                Math.Clamp(popup.Position.X, 8f, Math.Max(8f, maxX)),
                Math.Clamp(popup.Position.Y, 8f, Math.Max(8f, maxY)));

            _open = popup;
            popup.OnClosed = () =>
            {
                if (_open == popup)
                    _open = null;
            };
            ui.AddOverlay(popup);
        }

        public static void ShowBelow(GameUI? ui, UIControl anchor)
        {
            if (ui == null)
                return;

            Vector2 anchorPos = anchor.GetAbsolutePosition();
            Show(ui, anchorPos + new Vector2(-80f, anchor.Size.Y + 4f) - new Vector2(8f, 8f));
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

            if (IgnoreOutsideClickOnce)
            {
                IgnoreOutsideClickOnce = false;
                return;
            }

            if (GameInput.IsButtonPressed((int)MouseButton.Left) && !IsMouseOver())
                Close();
        }
    }
}
