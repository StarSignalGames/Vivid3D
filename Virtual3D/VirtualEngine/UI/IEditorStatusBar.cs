using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Core;
using Virtual3D.Draw;

namespace Virtual3D.UI
{
    /// <summary>Bottom editor chrome strip — jobs progress and optional right-side hints.</summary>
    public class IEditorStatusBar : UIControl
    {
        public const float DefaultHeight = 22f;
        private const float ProgressBarWidthMin = 110f;
        private const float ProgressBarWidthPerJob = 28f;
        private const float ProgressBarWidthMax = 220f;
        private const float ProgressBarHeight = 8f;

        private string _jobsLine = "Editor Jobs: 0 · Idle";
        private string _rightText = "";
        private IEditorJobsWindow? _jobsWindow;
        /// <summary>Clickable jobs region (line + bar + %), local X.</summary>
        // Text measurement cache: a measure is only redone when font, text or scale changes.
        private struct MeasureEntry { public Font? Font; public string? Text; public float Scale; public Vector2 Size; public bool Valid; }
        private MeasureEntry _jobsMeasure;
        private MeasureEntry _rightMeasure;

        private static Vector2 MeasureCached(Font font, string text, float scale, ref MeasureEntry e)
        {
            if (e.Valid && ReferenceEquals(e.Font, font) && e.Scale == scale && string.Equals(e.Text, text, StringComparison.Ordinal))
                return e.Size;
            e.Font = font;
            e.Text = text;
            e.Scale = scale;
            e.Size = font.MeasureString(text, scale);
            e.Valid = true;
            return e.Size;
        }

        private float _jobsHitMinX = 0f;
        private float _jobsHitMaxX = 200f;

        public string RightText
        {
            get => _rightText;
            set => _rightText = value ?? "";
        }

        /// <summary>When set, a Content chip is drawn on the left of the bar (Unreal-style drawer toggle).</summary>
        public Action? OnToggleContentDrawer { get; set; }
        public bool ContentDrawerOpen { get; set; }
        private float _contentHitMinX = -1f;
        private float _contentHitMaxX = -1f;

        public override Vector2 DefaultSize => new Vector2(200, DefaultHeight);

        public IEditorStatusBar()
        {
            CanBeEdited = false;
            Size = new Vector2(200, DefaultHeight);
            BackgroundColor = Vector4.Zero;
            Tooltip = "Double-click to open Editor Jobs";
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            _jobsLine = EngineJobProgress.FormatStatusLine();
            base.OnUpdate(args);
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button != MouseButton.Left || OnToggleContentDrawer == null)
                return;
            var uiHit = OwnerUI;
            Vector2 mouse = uiHit != null ? uiHit.LocalMousePosition : Virtual3D.Input.GameInput.MousePosition;
            Vector2 local = mouse - WorldPosition;
            if (local.X >= _contentHitMinX && local.X <= _contentHitMaxX)
                OnToggleContentDrawer.Invoke();
        }

        public override void OnDoubleClick(MouseButton button)
        {
            if (button != MouseButton.Left)
                return;

            // Only the jobs cluster, not the Content chip or right-hand hint text.
            var uiHit = OwnerUI;
            Vector2 mouse = uiHit != null ? uiHit.LocalMousePosition : Virtual3D.Input.GameInput.MousePosition;
            Vector2 local = mouse - WorldPosition;
            if (local.X < _jobsHitMinX || local.X > _jobsHitMaxX)
                return;

            ToggleJobsWindow();
        }

        private void ToggleJobsWindow()
        {
            var ui = OwnerUI;
            if (ui == null)
                return;

            if (_jobsWindow != null)
            {
                bool show = !_jobsWindow.IsVisible;
                _jobsWindow.IsVisible = show;
                _jobsWindow.IsEnabled = show;
                if (show)
                {
                    // Re-add if it was closed/removed from roots.
                    if (!ui.EditorRoots.Contains(_jobsWindow) && !ui.Overlays.Contains(_jobsWindow))
                        ui.AddControl(_jobsWindow);
                    CenterJobsWindow(ui);
                }
                return;
            }

            _jobsWindow = new IEditorJobsWindow();
            _jobsWindow.OnClose = () =>
            {
                if (_jobsWindow != null)
                {
                    _jobsWindow.IsVisible = false;
                    _jobsWindow.IsEnabled = false;
                }
            };
            ui.AddControl(_jobsWindow);
            CenterJobsWindow(ui);
        }

        private void CenterJobsWindow(GameUI ui)
        {
            if (_jobsWindow == null) return;
            float x = MathHelper.Clamp((ui.Size.X - _jobsWindow.Size.X) * 0.5f, 20f, ui.Size.X - 40f);
            float y = MathHelper.Clamp(ui.Size.Y - DefaultHeight - _jobsWindow.Size.Y - 24f, 40f, ui.Size.Y - 80f);
            _jobsWindow.Position = new Vector2(x, y);
            _jobsWindow.IsVisible = true;
            _jobsWindow.IsEnabled = true;
        }


        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            Vector4 top = theme.ToolBarBgColorTop;
            Vector4 bottom = theme.ToolBarBgColorBottom;
            if (theme.FlatChrome)
                renderer.DrawRect(Vector2.Zero, Size, top, null, BlendMode.Solid);
            else
            {
                renderer.DrawRectGradientVertical(Vector2.Zero, Size, top, bottom, null, BlendMode.Solid);
                renderer.DrawRect(new Vector2(0, 0), new Vector2(Size.X, 1), theme.TabBarSeparatorColor, null, BlendMode.Solid);
            }

            Font? drawFont = font ?? GameUI.CurrentFont;
            if (drawFont == null)
            {
                base.OnRender(renderer, font);
                return;
            }

            const float scale = 0.72f;
            const float contentJobsGap = 64f;
            Vector4 textColor = theme.TextColor * new Vector4(1f, 1f, 1f, 0.92f);
            Vector2 jobsSize = MeasureCached(drawFont, _jobsLine, scale, ref _jobsMeasure);
            float y = (Size.Y - jobsSize.Y) * 0.5f + drawFont.Ascent * scale;
            float x = 10f;

            var uiHit = OwnerUI;
            Vector2 mouse = uiHit != null ? uiHit.LocalMousePosition : Virtual3D.Input.GameInput.MousePosition;
            Vector2 local = mouse - WorldPosition;
            bool contentHot = false;

            if (OnToggleContentDrawer != null)
            {
                string label = "Content";
                float chipScale = 0.70f;
                Vector2 ls = drawFont.MeasureString(label, chipScale);
                float chipW = ls.X + 16f;
                float chipH = 16f;
                float cx = x;
                float cy = (Size.Y - chipH) * 0.5f;
                _contentHitMinX = cx;
                _contentHitMaxX = cx + chipW;
                contentHot = local.X >= _contentHitMinX && local.X <= _contentHitMaxX && local.Y >= 0 && local.Y <= Size.Y;
                Vector4 accent = theme.ButtonSelectedBorderColor;
                Vector4 chipFill = ContentDrawerOpen
                    ? new Vector4(accent.X, accent.Y, accent.Z, theme.IsLight ? 0.18f : 0.28f)
                    : (contentHot ? theme.PropHeaderHoverColor : theme.PropHeaderNormalColor);
                renderer.DrawRoundedRect(new Vector2(cx, cy), new Vector2(chipW, chipH), chipFill, 8f);
                if (ContentDrawerOpen)
                    renderer.DrawRoundedRectOutline(new Vector2(cx, cy), new Vector2(chipW, chipH), accent, 8f, 1f);
                float textY = cy + (chipH - drawFont.Height * chipScale) * 0.5f + drawFont.Ascent * chipScale;
                drawFont.DrawString(renderer, label, new Vector2(cx + (chipW - ls.X) * 0.5f, textY), chipScale,
                    ContentDrawerOpen ? accent : textColor);
                x += chipW + contentJobsGap;
            }
            else
            {
                _contentHitMinX = _contentHitMaxX = -1f;
            }

            _jobsHitMinX = x;
            drawFont.DrawString(renderer, _jobsLine, new Vector2(x, y), scale, textColor);
            x += jobsSize.X + 12f;

            // Only in-flight jobs (DependsOnSuccess waiters are not Start()'d yet).
            int running = EngineJobProgress.RunningCount;
            if (running > 0)
            {
                float gp = MathHelper.Clamp(EngineJobProgress.GlobalProgress, 0f, 1f);
                float barW = MathHelper.Clamp(
                    ProgressBarWidthMin + ProgressBarWidthPerJob * (running - 1),
                    ProgressBarWidthMin,
                    ProgressBarWidthMax);
                float barH = theme.FlatChrome ? 6f : ProgressBarHeight;
                float barY = (Size.Y - barH) * 0.5f + (theme.FlatChrome ? 0.5f : 3f);
                Vector4 track = new Vector4(0f, 0f, 0f, 0.35f);
                Vector4 fill = theme.FlatChrome
                    ? theme.ButtonSelectedBorderColor
                    : new Vector4(0.45f, 0.72f, 1.0f, 0.95f);

                if (theme.FlatChrome)
                {
                    float radius = barH * 0.5f;
                    renderer.DrawRoundedRect(new Vector2(x, barY), new Vector2(barW, barH), track, radius, BlendMode.Alpha);
                    float fillW = barW * gp;
                    if (fillW > 0.5f)
                        renderer.DrawRoundedRect(new Vector2(x, barY), new Vector2(fillW, barH), fill, Math.Min(radius, fillW * 0.5f), BlendMode.Alpha);
                }
                else
                {
                    renderer.DrawRect(new Vector2(x, barY), new Vector2(barW, ProgressBarHeight), track, null, BlendMode.Alpha);
                    float fillW = barW * gp;
                    if (fillW > 0.5f)
                        renderer.DrawRect(new Vector2(x, barY), new Vector2(fillW, ProgressBarHeight), fill, null, BlendMode.Alpha);
                    renderer.DrawRectOutline(new Vector2(x, barY), new Vector2(barW, ProgressBarHeight),
                        new Vector4(1f, 1f, 1f, 0.18f), 1f);
                }

                x += barW + 8f;
                // Average % — per-job mini labels live in the jobs line text.
                string pct = $"{(int)Math.Round(gp * 100.0)}%";
                drawFont.DrawString(renderer, pct, new Vector2(x, y), scale, textColor * new Vector4(1f, 1f, 1f, 0.85f));
                x += drawFont.MeasureString(pct, scale).X + 4f;
            }

            _jobsHitMaxX = Math.Max(_jobsHitMinX + 80f, x);

            if (!string.IsNullOrEmpty(_rightText))
            {
                Vector2 rightSize = MeasureCached(drawFont, _rightText, scale, ref _rightMeasure);
                float rx = Size.X - rightSize.X - 10f;
                drawFont.DrawString(renderer, _rightText, new Vector2(rx, y), scale, textColor * new Vector4(1f, 1f, 1f, 0.75f));
            }

            if (contentHot)
                Tooltip = "Content Drawer  Ctrl+Space";
            else
                Tooltip = "Double-click to open Editor Jobs";

            base.OnRender(renderer, font);
        }
    }
}
