using System;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Input;

namespace Virtual3D.UI
{
    /// <summary>
    /// Client-drawn editor caption (replaces the OS title bar when
    /// <see cref="IStateHost.UseCustomShellChrome"/> is on). Background is painted by
    /// <see cref="GameUI"/> as part of the shared light shell gradient.
    /// </summary>
    public sealed class IEditorShellTitleBar : UIControl
    {
        public const float BarHeight = 32f;
        private const float BtnW = 46f;
        private const float BtnH = 28f;

        private enum CaptionBtn { None, Min, Max, Close }

        private CaptionBtn _hover = CaptionBtn.None;
        private CaptionBtn _pressed = CaptionBtn.None;
        private bool _dragging;
        private Vector2 _dragStartScreen;
        private Vector2i _dragStartLoc;
        private double _lastClickTime = -1;
        private Vector2 _lastClickPos;

        public IEditorShellTitleBar()
        {
            Size = new Vector2(100, BarHeight);
            CanFocus = false;
        }

        public override bool ProcessInput(bool inputConsumed = false)
        {
            if (!IsVisible) return false;
            if (OwnerUI?.Host is LightWindow lw && lw.IsShellEdgeResizeHot)
                return false;

            bool inside = UpdateLocalMouseHit();
            _hover = inside ? HitCaptionButton(LocalMouseHit) : CaptionBtn.None;

            bool lmbDown = GameInput.IsButtonDown((int)MouseButton.Left);
            bool lmbPressed = GameInput.IsButtonPressed((int)MouseButton.Left);
            bool lmbReleased = GameInput.IsButtonReleased((int)MouseButton.Left);

            if (_dragging)
            {
                if (!lmbDown)
                {
                    _dragging = false;
                }
                else if (OwnerUI?.Host != null)
                {
                    Vector2 screen = GameInput.ScreenMousePosition;
                    Vector2 delta = screen - _dragStartScreen;
                    OwnerUI.Host.Location = new Vector2i(
                        _dragStartLoc.X + (int)MathF.Round(delta.X),
                        _dragStartLoc.Y + (int)MathF.Round(delta.Y));
                }
                return true;
            }

            if (inputConsumed || !inside)
            {
                if (!lmbDown) _pressed = CaptionBtn.None;
                return false;
            }

            if (lmbPressed)
            {
                _pressed = _hover;
                if (_hover == CaptionBtn.None)
                {
                    // Double-click maximize
                    double now = Environment.TickCount64 / 1000.0;
                    bool dbl = (now - _lastClickTime) < 0.35
                        && (LocalMouseHit - _lastClickPos).LengthSquared < 100f;
                    _lastClickTime = now;
                    _lastClickPos = LocalMouseHit;

                    if (dbl && OwnerUI?.Host != null)
                    {
                        ToggleMaximize();
                        return true;
                    }

                    if (OwnerUI?.Host != null
                        && OwnerUI.Host.WindowState != WindowState.Maximized)
                    {
                        _dragging = true;
                        _dragStartScreen = GameInput.ScreenMousePosition;
                        _dragStartLoc = OwnerUI.Host.Location;
                    }
                }
                return true;
            }

            if (lmbReleased && _pressed != CaptionBtn.None)
            {
                if (_hover == _pressed)
                    ActivateCaption(_pressed);
                _pressed = CaptionBtn.None;
                return true;
            }

            return inside;
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            if (OwnerUI?.Host != null)
                Size = new Vector2(OwnerUI.Size.X, BarHeight);
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            // Background comes from GameUI shared shell gradient.
            var theme = GameUI.CurrentTheme;
            Font drawFont = font ?? GameUI.CurrentFont;
            string title = OwnerUI?.Host?.Title ?? ProductInfo.Title;

            float textScale = 0.78f;
            float textY = (Size.Y - drawFont.Height * textScale) * 0.5f + drawFont.Ascent * textScale;
            float maxTitleW = Math.Max(40f, Size.X - BtnW * 3f - 24f);
            string drawTitle = Ellipsize(drawFont, title, textScale, maxTitleW);
            drawFont.DrawString(renderer, drawTitle, new Vector2(14f, textY), textScale, theme.ShellChromeText);

            DrawCaptionButton(renderer, CaptionBtn.Min, theme);
            DrawCaptionButton(renderer, CaptionBtn.Max, theme);
            DrawCaptionButton(renderer, CaptionBtn.Close, theme);
        }

        private void DrawCaptionButton(Draw2D renderer, CaptionBtn btn, UITheme theme)
        {
            Vector2 pos = ButtonPos(btn);
            Vector2 size = new Vector2(BtnW, BtnH);
            bool hot = _hover == btn;
            bool press = _pressed == btn && hot;

            if (btn == CaptionBtn.Close && (hot || press))
            {
                Vector4 red = press
                    ? new Vector4(0.78f, 0.16f, 0.20f, 1f)
                    : new Vector4(0.91f, 0.26f, 0.30f, 1f);
                renderer.DrawRoundedRect(pos, size, red, 4f);
            }
            else if (hot || press)
            {
                Vector4 fill = press ? theme.ShellChromePressed : theme.ShellChromeHover;
                renderer.DrawRoundedRect(pos, size, fill, 4f);
            }

            Vector4 ink = (btn == CaptionBtn.Close && (hot || press))
                ? Vector4.One
                : theme.ShellChromeText;
            float cx = pos.X + size.X * 0.5f;
            float cy = pos.Y + size.Y * 0.5f;
            const float s = 4.2f;
            switch (btn)
            {
                case CaptionBtn.Min:
                    renderer.DrawLine(new Vector2(cx - s, cy), new Vector2(cx + s, cy), ink, 1.35f);
                    break;
                case CaptionBtn.Max:
                    {
                        bool maximized = OwnerUI?.Host?.WindowState == WindowState.Maximized;
                        if (maximized)
                        {
                            // Restore glyph: two offset squares
                            renderer.DrawRectOutline(new Vector2(cx - 2.5f, cy - 4f), new Vector2(7.5f, 7.5f), ink, 1.2f);
                            var cover = theme.ShellChromeTop;
                            cover.W = 1f;
                            renderer.DrawRect(new Vector2(cx - 4.5f, cy - 2f), new Vector2(7.5f, 7.5f), cover, null);
                            renderer.DrawRectOutline(new Vector2(cx - 4.5f, cy - 2f), new Vector2(7.5f, 7.5f), ink, 1.2f);
                        }
                        else
                        {
                            renderer.DrawRectOutline(new Vector2(cx - s, cy - s), new Vector2(s * 2f, s * 2f), ink, 1.25f);
                        }
                        break;
                    }
                case CaptionBtn.Close:
                    renderer.DrawLine(new Vector2(cx - s, cy - s), new Vector2(cx + s, cy + s), ink, 1.4f);
                    renderer.DrawLine(new Vector2(cx + s, cy - s), new Vector2(cx - s, cy + s), ink, 1.4f);
                    break;
            }
        }

        private Vector2 ButtonPos(CaptionBtn btn)
        {
            float y = (Size.Y - BtnH) * 0.5f;
            float right = Size.X;
            return btn switch
            {
                CaptionBtn.Close => new Vector2(right - BtnW - 2f, y),
                CaptionBtn.Max => new Vector2(right - BtnW * 2f - 2f, y),
                CaptionBtn.Min => new Vector2(right - BtnW * 3f - 2f, y),
                _ => Vector2.Zero
            };
        }

        private CaptionBtn HitCaptionButton(Vector2 local)
        {
            foreach (CaptionBtn b in new[] { CaptionBtn.Close, CaptionBtn.Max, CaptionBtn.Min })
            {
                Vector2 p = ButtonPos(b);
                if (local.X >= p.X && local.X <= p.X + BtnW && local.Y >= p.Y && local.Y <= p.Y + BtnH)
                    return b;
            }
            return CaptionBtn.None;
        }

        private void ActivateCaption(CaptionBtn btn)
        {
            var host = OwnerUI?.Host;
            if (host == null) return;
            switch (btn)
            {
                case CaptionBtn.Min:
                    host.WindowState = WindowState.Minimized;
                    break;
                case CaptionBtn.Max:
                    ToggleMaximize();
                    break;
                case CaptionBtn.Close:
                    host.Close();
                    break;
            }
        }

        private void ToggleMaximize()
        {
            var host = OwnerUI?.Host;
            if (host == null) return;
            host.WindowState = host.WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
        }

        private static string Ellipsize(Font font, string text, float scale, float maxW)
        {
            if (string.IsNullOrEmpty(text) || font.MeasureString(text, scale).X <= maxW)
                return text ?? "";
            const string ell = "…";
            float ellW = font.MeasureString(ell, scale).X;
            int lo = 0, hi = text.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (font.MeasureString(text[..mid], scale).X + ellW <= maxW) lo = mid;
                else hi = mid - 1;
            }
            return lo <= 0 ? ell : text[..lo] + ell;
        }
    }
}
