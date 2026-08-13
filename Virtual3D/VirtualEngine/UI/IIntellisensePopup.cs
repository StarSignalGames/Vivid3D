using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using Virtual3D.Input;
using System;
using System.Collections.Generic;

namespace Virtual3D.UI
{
    /// <summary>
    /// VS-style intellisense dropdown. Overlaid on the code editor at the cursor position.
    /// Renders a filtered, scrollable list of completion items.
    /// Parent (ICodeView) routes keyboard events here while the popup is open.
    /// </summary>
    public class IIntellisensePopup : UIControl
    {
        // ── Layout constants ─────────────────────────────────────────────────
        private const float RowHeight    = 22f;
        private const float GlyphWidth   = 22f;
        private const float Padding      = 6f;
        private const float MaxVisible   = 10f;
        private const float PopupWidth   = 340f;
        private const float DetailMaxW   = 120f;

        // ── State ────────────────────────────────────────────────────────────
        private List<CodeCompletionItem> _items = new();
        private int    _selectedIndex  = 0;
        private int    _scrollOffset   = 0;   // first visible row index
        private string _filter         = "";

        /// <summary>All completions before filtering.</summary>
        private List<CodeCompletionItem> _allItems = new();

        // ── Callbacks ────────────────────────────────────────────────────────
        /// <summary>Called when the user accepts a completion (Enter/Tab/click).</summary>
        public Action<CodeCompletionItem>? OnAccept;
        /// <summary>Called when the user dismisses the popup (Escape, focus loss).</summary>
        public Action? OnDismiss;

        public IIntellisensePopup()
        {
            IsInternal = true;
            ClipsContent = false;
        }

        // ── Public API ───────────────────────────────────────────────────────

        public void Open(List<CodeCompletionItem> items, Vector2 screenPos, string filter = "")
        {
            _allItems = items;
            _filter   = filter;
            ApplyFilter();
            _selectedIndex = 0;
            _scrollOffset  = 0;

            Position   = screenPos;
            float visibleCount = Math.Min(_items.Count, MaxVisible);
            Size       = new Vector2(PopupWidth, visibleCount * RowHeight + Padding * 2);
            IsVisible  = _items.Count > 0;
        }

        public void UpdateFilter(string filter)
        {
            _filter = filter;
            ApplyFilter();
            _selectedIndex = 0;
            _scrollOffset  = 0;
            float visibleCount = Math.Min(_items.Count, MaxVisible);
            Size = new Vector2(PopupWidth, visibleCount * RowHeight + Padding * 2);
            IsVisible = _items.Count > 0;
        }

        public void Close()
        {
            IsVisible = false;
            OnDismiss?.Invoke();
        }

        public CodeCompletionItem? SelectedItem =>
            (_selectedIndex >= 0 && _selectedIndex < _items.Count)
                ? _items[_selectedIndex] : null;

        // ── Keyboard routing ─────────────────────────────────────────────────
        /// <summary>
        /// Called by ICodeView before passing keys to the editor.
        /// Returns true if this popup consumed the key.
        /// </summary>
        public bool HandleKey(Keys key)
        {
            if (!IsVisible) return false;

            switch (key)
            {
                case Keys.Up:
                    if (_selectedIndex > 0) _selectedIndex--;
                    else _selectedIndex = _items.Count - 1;
                    EnsureVisible();
                    return true;

                case Keys.Down:
                    if (_selectedIndex < _items.Count - 1) _selectedIndex++;
                    else _selectedIndex = 0;
                    EnsureVisible();
                    return true;

                case Keys.PageUp:
                    _selectedIndex = Math.Max(0, _selectedIndex - (int)MaxVisible);
                    EnsureVisible();
                    return true;

                case Keys.PageDown:
                    _selectedIndex = Math.Min(_items.Count - 1, _selectedIndex + (int)MaxVisible);
                    EnsureVisible();
                    return true;

                case Keys.Enter:
                case Keys.Tab:
                    AcceptSelected();
                    return true;

                case Keys.Escape:
                    Close();
                    return true;

                default:
                    return false;
            }
        }

        // ── Rendering ────────────────────────────────────────────────────────
        public override void OnRender(Draw2D renderer, Font? font)
        {
            if (!IsVisible || _items.Count == 0) return;

            var theme = GameUI.CurrentTheme;

            // Shadow
            renderer.DrawRect(new Vector2(3, 3), Size, new Vector4(0, 0, 0, 0.5f), null, BlendMode.Alpha);

            // Background
            renderer.DrawRect(Vector2.Zero, Size, new Vector4(0.12f, 0.13f, 0.16f, 0.97f), null);
            renderer.DrawRectOutline(Vector2.Zero, Size, new Vector4(0.3f, 0.5f, 0.9f, 0.7f), 1f);

            if (font == null) return;

            int visibleCount = (int)Math.Min(_items.Count - _scrollOffset, MaxVisible);
            for (int i = 0; i < visibleCount; i++)
            {
                int itemIdx = _scrollOffset + i;
                var item    = _items[itemIdx];
                bool sel    = itemIdx == _selectedIndex;

                float rowY = Padding + i * RowHeight;

                // Selected row highlight
                if (sel)
                {
                    renderer.DrawRect(new Vector2(1, rowY - 1),
                        new Vector2(Size.X - 2, RowHeight + 1),
                        new Vector4(0.25f, 0.42f, 0.75f, 0.85f), null, BlendMode.Alpha);
                }

                // Kind glyph cell (coloured background + letter)
                Vector4 glyphBg = item.KindColor * new Vector4(0.25f, 0.25f, 0.25f, 1f);
                renderer.DrawRect(new Vector2(Padding, rowY + 2),
                    new Vector2(GlyphWidth - 4, RowHeight - 4), glyphBg, null);
                font.DrawString(renderer, item.KindGlyph,
                    new Vector2(Padding + 3, rowY + (RowHeight - font.Height * 0.75f) * 0.5f + font.Ascent * 0.75f),
                    0.75f, item.KindColor);

                // Completion name
                float nameX = Padding + GlyphWidth + 2;
                float availW = Size.X - nameX - DetailMaxW - Padding;
                Vector4 nameColor = sel ? Vector4.One : new Vector4(0.90f, 0.90f, 0.95f, 1f);
                DrawClipped(renderer, font, item.Name, nameX, rowY, availW, 0.78f, nameColor);

                // Detail text (faded, right-aligned)
                if (!string.IsNullOrEmpty(item.Detail))
                {
                    Vector4 detailColor = new Vector4(0.5f, 0.6f, 0.5f, 0.9f);
                    float detailX = Size.X - Padding - font.MeasureString(item.Detail, 0.68f).X;
                    detailX = Math.Max(nameX + availW + 4, detailX);
                    DrawClipped(renderer, font, item.Detail, detailX, rowY, DetailMaxW, 0.68f, detailColor);
                }
            }

            // Scrollbar track (if needed)
            if (_items.Count > (int)MaxVisible)
            {
                float trackH = Size.Y - Padding * 2;
                float thumbH = trackH * (MaxVisible / _items.Count);
                float thumbY = Padding + trackH * (_scrollOffset / (float)_items.Count);
                renderer.DrawRect(new Vector2(Size.X - 5, Padding), new Vector2(3, trackH),
                    new Vector4(0.2f, 0.2f, 0.2f, 0.6f), null);
                renderer.DrawRect(new Vector2(Size.X - 5, thumbY), new Vector2(3, thumbH),
                    new Vector4(0.5f, 0.6f, 0.9f, 0.8f), null);
            }
        }

        public override bool ProcessInput(bool inputConsumed = false)
        {
            if (!IsVisible) return false;
            UpdateLocalMouseHit();

            // Mouse click to select / accept
            if (!inputConsumed && GameInput.IsButtonPressed((int)MouseButton.Left))
            {
                Vector2 mouse = LocalMouseHit;
                if (mouse.X >= 0 && mouse.X <= Size.X && mouse.Y >= Padding && mouse.Y <= Size.Y - Padding)
                {
                    int row = (int)((mouse.Y - Padding) / RowHeight);
                    int idx = _scrollOffset + row;
                    if (idx >= 0 && idx < _items.Count)
                    {
                        _selectedIndex = idx;
                        AcceptSelected();
                        return true;
                    }
                }
            }

            // Mouse wheel scrolling
            return base.ProcessInput(inputConsumed);
        }

        public override bool OnMouseWheel(Vector2 delta)
        {
            int maxScroll = Math.Max(0, _items.Count - (int)MaxVisible);
            _scrollOffset = Math.Clamp(_scrollOffset - (int)delta.Y, 0, maxScroll);
            return true;
        }

        // ── Private helpers ──────────────────────────────────────────────────

        private void ApplyFilter()
        {
            if (string.IsNullOrEmpty(_filter))
            {
                _items = new List<CodeCompletionItem>(_allItems);
            }
            else
            {
                _items = _allItems.FindAll(it =>
                    it.Name.StartsWith(_filter, StringComparison.OrdinalIgnoreCase));
            }
        }

        private void AcceptSelected()
        {
            var item = SelectedItem;
            IsVisible = false;
            if (item != null) OnAccept?.Invoke(item);
        }

        private void EnsureVisible()
        {
            if (_selectedIndex < _scrollOffset)
                _scrollOffset = _selectedIndex;
            int maxOffset = Math.Max(0, _items.Count - (int)MaxVisible);
            if (_selectedIndex >= _scrollOffset + (int)MaxVisible)
                _scrollOffset = Math.Min(_selectedIndex - (int)MaxVisible + 1, maxOffset);
        }

        private static void DrawClipped(
            Draw2D renderer, Font font, string text,
            float x, float rowY, float maxW, float scale, Vector4 color)
        {
            // Simple character-by-character truncation with ellipsis
            float measured = font.MeasureString(text, scale).X;
            if (measured <= maxW)
            {
                font.DrawString(renderer, text,
                    new Vector2(x, rowY + (RowHeight - font.Height * scale) * 0.5f + font.Ascent * scale),
                    scale, color);
                return;
            }
            // Truncate
            string ellipsis = "…";
            float ellW = font.MeasureString(ellipsis, scale).X;
            string clipped = text;
            while (clipped.Length > 0 && font.MeasureString(clipped, scale).X + ellW > maxW)
                clipped = clipped.Substring(0, clipped.Length - 1);
            font.DrawString(renderer, clipped + ellipsis,
                new Vector2(x, rowY + (RowHeight - font.Height * scale) * 0.5f + font.Ascent * scale),
                scale, color);
        }
    }
}
