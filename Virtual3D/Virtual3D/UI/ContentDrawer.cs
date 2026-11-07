using System;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Input;
using Virtual3D.UI;
using VirtualEditor.Localization;
using Font = Virtual3D.Draw.Font;
using Keys = OpenTK.Windowing.GraphicsLibraryFramework.Keys;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Bottom peek drawer: a rounded sheet that slides up over the viewport for an unpinned
    /// bottom-dock window. Click the dimmed area, press Esc, or the close control to dismiss.
    /// Double-click the tab in the strip to pin it into the layout.
    /// </summary>
    public sealed class ContentDrawer : UIControl
    {
        public const float HeaderHeight = 34f;
        private const float Margin = 12f;
        private const float Radius = 10f;

        public IWindow? Hosted { get; private set; }
        public Action? OnClosed { get; set; }

        public bool IsOpen => IsVisible && IsEnabled && !_closing;

        private readonly IButton _closeBtn;
        private float _openT;
        private bool _closing;
        private Vector2 _sheetPos;
        private Vector2 _sheetSize;

        public ContentDrawer()
        {
            CanBeEdited = false;
            AcceptsChildren = true;
            IsVisible = false;
            IsEnabled = false;
            ClipsContent = true;

            _closeBtn = new IButton
            {
                Icon = ProceduralIcons.Close,
                IconOnly = true,
                TintIcon = true,
                HoverIconScale = 1.0f,
                Size = new Vector2(22, 22),
                Tooltip = Loc.T("Close drawer")
            };
            _closeBtn.OnClick = Close;
            AddChild(_closeBtn);
        }

        public void Attach(IWindow content)
        {
            if (content == null) return;
            if (Hosted != null && Hosted != content && Hosted.Parent == this)
                RemoveChild(Hosted);

            Hosted = content;
            content.ShowTitleBar = false;
            content.ShowCloseButton = false;
            content.IsTabbed = true;
            content.IsDraggable = false;
            content.IsResizable = false;
            content.IsVisible = true;
            content.IsEnabled = true;
            content.IsInternal = true;
            if (content.Parent != this)
                AddChild(content);
        }

        public void Detach()
        {
            if (Hosted == null) return;
            if (Hosted.Parent == this)
                RemoveChild(Hosted);
            Hosted = null;
        }

        public void Open()
        {
            _closing = false;
            IsVisible = true;
            IsEnabled = true;
            _openT = UIAnim.Enabled ? Math.Max(_openT, 0.001f) : 1f;
            if (!UIAnim.Enabled)
                _openT = 1f;
        }

        public void Close()
        {
            if (!IsVisible)
                return;
            _closing = true;
            if (!UIAnim.Enabled)
                FinishClose();
        }

        public void CloseImmediate()
        {
            _closing = false;
            _openT = 0f;
            IsVisible = false;
            IsEnabled = false;
        }

        private void FinishClose()
        {
            _closing = false;
            _openT = 0f;
            IsVisible = false;
            IsEnabled = false;
            OnClosed?.Invoke();
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            if (!IsVisible)
                return;

            var ui = OwnerUI;
            float statusH = IEditorStatusBar.DefaultHeight;
            Vector2 uiSize = ui != null && ui.Size.X > 0 ? ui.Size : GameManager.ScreenSize;
            Size = new Vector2(Math.Max(1f, uiSize.X), Math.Max(1f, uiSize.Y - statusH));
            Position = Vector2.Zero;

            float dt = Math.Clamp((float)args.Time, 0.0001f, 0.1f);
            float target = _closing ? 0f : 1f;
            _openT = UIAnim.Approach(_openT, target, dt, UIAnim.Medium);
            if (_closing && _openT <= 0.01f)
                FinishClose();

            if (IsVisible && GameInput.IsKeyPressed(Keys.Escape)
                && GameUI.ActiveContextMenu == null
                && !_closing)
            {
                Close();
            }

            LayoutSheet();
            base.OnUpdate(args);
        }

        private void LayoutSheet()
        {
            float e = 1f - MathF.Pow(1f - _openT, 3f);
            float sheetH = Math.Clamp(Size.Y * 0.44f, 220f, 520f);
            float sheetW = Math.Max(120f, Size.X - Margin * 2f);
            _sheetSize = new Vector2(sheetW, sheetH);
            float strip = EditorTabGroup.TabBarHeight;
            // Open: sit above the bottom tab strip. Closed: park just under the strip so the
            // collapse animation never paints over the tabs.
            float openY = Size.Y - strip - sheetH;
            float closedY = Size.Y - strip;
            _sheetPos = new Vector2(Margin, closedY + (openY - closedY) * e);

            _closeBtn.Position = _sheetPos + new Vector2(_sheetSize.X - 28f, 6f);

            var theme = GameUI.CurrentTheme;
            _closeBtn.Color = theme.PropHeaderNormalColor;
            _closeBtn.HoverColor = theme.ButtonHoverTopColor;

            if (Hosted != null)
            {
                Hosted.Position = _sheetPos + new Vector2(8f, HeaderHeight);
                Hosted.Size = new Vector2(_sheetSize.X - 16f, Math.Max(40f, _sheetSize.Y - HeaderHeight - 8f));
            }
        }

        private bool InSheet(Vector2 local)
        {
            return local.X >= _sheetPos.X && local.X <= _sheetPos.X + _sheetSize.X
                && local.Y >= _sheetPos.Y && local.Y <= _sheetPos.Y + _sheetSize.Y;
        }

        public override bool ProcessInput(bool inputConsumed = false)
        {
            if (!IsVisible || !IsEnabled)
                return inputConsumed;

            Vector2 mouse = OwnerUI != null ? OwnerUI.LocalMousePosition : GameInput.MousePosition;
            // Status bar and the bottom tab strip sit below this overlay — never steal those clicks.
            if (OwnerUI != null && mouse.Y >= OwnerUI.Size.Y - IEditorStatusBar.DefaultHeight - EditorTabGroup.TabBarHeight)
                return inputConsumed;

            bool inSheet = InSheet(mouse - Position);

            // The drawer is full-canvas, so outside the sheet it would otherwise claim hover and
            // swallow the input. That hides the scene view and tree from the drag: they never get
            // OnDragEnter, so the drop is lost. While a drag is live, let the canvas underneath see it.
            if (GameUI.DragData != null && !inSheet)
                return inputConsumed;

            if (!inputConsumed && !inSheet && _openT > 0.85f && GameInput.IsButtonPressed((int)MouseButton.Left))
            {
                Close();
                return true;
            }

            return base.ProcessInput(inputConsumed);
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            if (_openT <= 0.001f)
                return;

            var theme = GameUI.CurrentTheme;
            float dim = (theme.IsLight ? 0.22f : 0.45f) * _openT;
            float dimH = Math.Max(0f, Size.Y - EditorTabGroup.TabBarHeight);
            if (dimH > 1f)
                renderer.DrawRect(Vector2.Zero, new Vector2(Size.X, dimH), new Vector4(0f, 0f, 0f, dim), null);

            float stripTop = Math.Max(0f, Size.Y - EditorTabGroup.TabBarHeight);
            renderer.PushScissor(Vector2.Zero, new Vector2(Size.X, stripTop));

            Vector4 sheet = theme.WindowBgColorTop;
            Vector4 header = theme.PropHeaderNormalColor;
            Vector4 outline = theme.TabBarSeparatorColor;
            renderer.DrawRoundedRect(_sheetPos, _sheetSize, sheet, Radius);
            renderer.DrawRoundedRect(_sheetPos, new Vector2(_sheetSize.X, HeaderHeight + 6f), header, Radius);
            renderer.DrawRect(_sheetPos + new Vector2(0f, HeaderHeight), new Vector2(_sheetSize.X, 1f), outline, null);
            renderer.DrawRoundedRectOutline(_sheetPos, _sheetSize, outline, Radius, 1f);

            Font? drawFont = font ?? theme.Font ?? GameUI.CurrentFont;
            if (drawFont != null)
            {
                string title = Hosted?.Title ?? "";
                float ts = 0.72f;
                float ty = _sheetPos.Y + (HeaderHeight - drawFont.Height * ts) * 0.5f + drawFont.Ascent * ts;
                drawFont.DrawString(renderer, title, new Vector2(_sheetPos.X + 14f, ty), ts, theme.PropHeaderTextColor);
            }

            base.OnRender(renderer, font);
            renderer.PopScissor();
        }
    }
}
