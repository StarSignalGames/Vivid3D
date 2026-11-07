using System;
using System.Collections.Generic;
using System.Text;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Core;
using Virtual3D.Draw;

namespace Virtual3D.UI
{
    /// <summary>
    /// Floating list of editor jobs (name, status, %, progress bar). Opened from the status bar.
    /// IWindow scroll kicks in when the list is taller than the viewport.
    /// </summary>
    public class IEditorJobsWindow : IWindow
    {
        private readonly IVBox _list;
        private readonly TextLabel _emptyLabel;
        private readonly List<EngineJobProgress.Entry> _scratch = new(8);
        private readonly Dictionary<int, IEditorJobRow> _rows = new();
        private readonly StringBuilder _sigBuilder = new(64);
        private string _lastLayoutSig = "";

        public IEditorJobsWindow()
        {
            Title = "Editor Jobs";
            ShowCloseButton = true;
            IsResizable = true;
            NoDockingAllowed = true;
            CanBeOSWindow = false;
            // Leave BackgroundColor unset so IWindow uses theme.BackgroundColor.
            Size = new Vector2(380, 260);

            _list = new IVBox
            {
                Name = "JobsList",
                StretchWidth = true,
                AutoSizeChildren = false,
                Interval = 6,
                Padding = new Vector4(12, 10, 12, 10),
                Size = new Vector2(356, 200)
            };

            _emptyLabel = new TextLabel
            {
                Text = "No editor jobs",
                Size = new Vector2(0, 28),
                TextScale = 0.75f,
                HorizontalAlignment = UIAlignment.Center,
                LabelTextStyle = LabelTextStyle.Hint
            };
            _list.AddChild(_emptyLabel);
            AddChild(_list);
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            // Keep body in sync with active theme (light/dark).
            var theme = GameUI.GetActiveTheme(OwnerUI) ?? GameUI.CurrentTheme;
            if (theme != null)
            {
                Vector4 bg = theme.BackgroundColor;
                // Window fill needs solid alpha for readability over the scene.
                BackgroundColor = new Vector4(bg.X, bg.Y, bg.Z, 1f);
            }

            RefreshJobs();
            base.OnUpdate(args);
        }

        private void RefreshJobs()
        {
            EngineJobProgress.CopyListed(_scratch);

            _sigBuilder.Clear();
            for (int i = 0; i < _scratch.Count; i++)
            {
                var e = _scratch[i];
                _sigBuilder.Append(e.Id).Append(':').Append(e.Active ? '1' : '0').Append(';');
                if (!_rows.TryGetValue(e.Id, out var row))
                {
                    row = new IEditorJobRow { Size = new Vector2(0, 48) };
                    _rows[e.Id] = row;
                }
                row.Apply(e);
            }
            string sig = _sigBuilder.ToString();
            if (sig != _lastLayoutSig)
            {
                _lastLayoutSig = sig;
                RebuildListOrder();
            }

            float contentW = Math.Max(120f, Size.X - 8f);
            _list.Size = new Vector2(contentW, Math.Max(_list.GetContentHeight(), 40f));
            foreach (var kv in _rows)
                kv.Value.Size = new Vector2(Math.Max(80f, contentW - 24f), 48f);
            _emptyLabel.Size = new Vector2(Math.Max(80f, contentW - 24f), 28f);
        }

        private void RebuildListOrder()
        {
            var toRemove = new List<UIControl>();
            foreach (var c in _list.Children)
            {
                if (c is UIControl ui)
                    toRemove.Add(ui);
            }
            for (int i = 0; i < toRemove.Count; i++)
                _list.RemoveChild(toRemove[i]);

            if (_scratch.Count == 0)
            {
                _list.AddChild(_emptyLabel);
                return;
            }

            for (int i = 0; i < _scratch.Count; i++)
            {
                if (_rows.TryGetValue(_scratch[i].Id, out var row))
                    _list.AddChild(row);
            }
        }
    }

    /// <summary>Single job row: name + status, percent, progress bar (theme-aware).</summary>
    public class IEditorJobRow : UIControl
    {
        private string _name = "";
        private string _status = "";
        private float _progress;
        private bool _active;

        // Percentage label cache: rebuilt only when the displayed percent or the font changes.
        private int _pctValue = int.MinValue;
        private Font? _pctFont;
        private string _pctText = "";
        private Vector2 _pctSize;
        private bool _failed;

        public IEditorJobRow()
        {
            CanBeEdited = false;
            Size = new Vector2(200, 48);
        }

        public void Apply(in EngineJobProgress.Entry e)
        {
            _name = e.Name ?? "Job";
            _status = e.Status ?? "";
            _progress = MathHelper.Clamp(e.Progress, 0f, 1f);
            _active = e.Active;
            _failed = e.Failed;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.GetActiveTheme(OwnerUI) ?? GameUI.CurrentTheme;
            Font? drawFont = font ?? GameUI.GetActiveFont(OwnerUI) ?? GameUI.CurrentFont;
            if (drawFont == null || theme == null)
            {
                base.OnRender(renderer, font);
                return;
            }

            Vector4 plate = RowPlate(theme, _active);
            renderer.DrawRect(Vector2.Zero, Size, plate, null, BlendMode.Alpha);

            const float scale = 0.72f;
            Vector4 nameCol = WithAlpha(theme.TextColor, _active ? 1f : 0.72f);
            Vector4 statusCol = _failed
                ? new Vector4(0.90f, 0.30f, 0.28f, 1f)
                : WithAlpha(theme.HintTextColor, _active ? 0.95f : 0.75f);
            Vector4 pctCol = nameCol;

            drawFont.DrawString(renderer, _name, new Vector2(10f, 6f + drawFont.Ascent * scale), scale, nameCol);

            int pctValue = (int)Math.Round(_progress * 100.0);
            if (pctValue != _pctValue || !ReferenceEquals(drawFont, _pctFont))
            {
                _pctValue = pctValue;
                _pctFont = drawFont;
                _pctText = $"{pctValue}%";
                _pctSize = drawFont.MeasureString(_pctText, scale);
            }
            string pct = _pctText;
            Vector2 pctSize = _pctSize;
            drawFont.DrawString(renderer, pct,
                new Vector2(Size.X - pctSize.X - 10f, 6f + drawFont.Ascent * scale), scale, pctCol);

            if (!string.IsNullOrEmpty(_status))
            {
                string st = _status.Length > 42 ? _status[..40] + "…" : _status;
                drawFont.DrawString(renderer, st,
                    new Vector2(10f, 22f + drawFont.Ascent * (scale * 0.9f)), scale * 0.9f, statusCol);
            }

            float barH = 5f;
            float barY = Size.Y - barH - 5f;
            float barX = 10f;
            float barW = Math.Max(8f, Size.X - 20f);
            Vector4 track = WithAlpha(theme.TextColor, 0.12f);
            Vector4 fill = _failed
                ? new Vector4(0.85f, 0.35f, 0.3f, 0.95f)
                : _active
                    ? WithAlpha(theme.HubAccentColor, 0.95f)
                    : WithAlpha(theme.HintTextColor, 0.85f);
            renderer.DrawRect(new Vector2(barX, barY), new Vector2(barW, barH), track, null, BlendMode.Alpha);
            float fw = barW * _progress;
            if (fw > 0.5f)
                renderer.DrawRect(new Vector2(barX, barY), new Vector2(fw, barH), fill, null, BlendMode.Alpha);

            base.OnRender(renderer, font);
        }

        private static Vector4 RowPlate(UITheme theme, bool active)
        {
            // Prefer theme tree stripes; fall back to background tint.
            Vector4 a = theme.TreeBright.W > 0.01f ? theme.TreeBright : theme.BackgroundColor;
            Vector4 b = theme.TreeDark.W > 0.01f ? theme.TreeDark : theme.BackgroundColor;
            Vector4 basePlate = active ? a : b;
            // Solid-ish plate so text contrast is stable over the scene.
            float alpha = active ? 0.98f : 0.92f;
            return new Vector4(basePlate.X, basePlate.Y, basePlate.Z, alpha);
        }

        private static Vector4 WithAlpha(Vector4 c, float a)
            => new Vector4(c.X, c.Y, c.Z, MathHelper.Clamp(a, 0f, 1f));
    }
}
