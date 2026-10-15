using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using Virtual3D.Input;
using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace Virtual3D.UI
{
    public class Dropdown : UIControl
    {
        public List<string> Items { get; set; } = new List<string>();

        [Browsable(false)]
        public Action<int> OnItemSelected { get; set; }

        /// <summary>Index of the currently chosen item (−1 = none). Drawn with an outline.</summary>
        [Browsable(false)]
        public int SelectedIndex { get; set; } = -1;

        [ShowInEditor]
        [Category("Appearance")]
        public Vector4 HoverColor { get; set; } = new Vector4(0.35f, 0.55f, 0.95f, 0.4f);

        [ShowInEditor]
        [Category("Layout")]
        public float MaxHeight { get; set; } = 240.0f;

        private int _hoveredIndex = -1;
        private float _itemHeight = 30.0f;
        private IVerticalScroller _scroller;
        private float _scrollOffset = 0.0f;

        /// <summary>Row height for each dropdown entry.</summary>
        public float ItemHeight
        {
            get => _itemHeight;
            set => _itemHeight = Math.Max(20f, value);
        }

        /// <summary>Resets scroll position (call when opening).</summary>
        public void ResetScroll()
        {
            _scrollOffset = 0f;
            _scroller.Value = 0f;
        }

        /// <summary>
        /// Scroll so <paramref name="index"/> sits near the top/middle of the visible list.
        /// Call after Items and Size (or MaxHeight) are set when opening.
        /// </summary>
        public void ScrollToIndex(int index, float align = 0.35f)
        {
            if (index < 0 || index >= Items.Count)
            {
                ResetScroll();
                return;
            }

            float visibleHeight = Size.Y > 1f
                ? Size.Y
                : Math.Min(MaxHeight, Items.Count * _itemHeight + 2f);
            float totalHeight = Items.Count * _itemHeight;
            float maxScroll = Math.Max(0f, totalHeight - visibleHeight);
            float itemTop = index * _itemHeight;
            // align 0 = top of viewport, 0.5 = middle; default keeps selection near top-middle.
            _scrollOffset = Math.Clamp(itemTop - visibleHeight * Math.Clamp(align, 0f, 1f), 0f, maxScroll);
            _scroller.Value = maxScroll > 1e-4f ? _scrollOffset / maxScroll : 0f;
        }

        /// <summary>Ignore the opening click so the dropdown is not closed immediately.</summary>
        public bool SuppressOutsideClickOnce { get; set; }

        /// <summary>Raised when the dropdown is closed (selection, outside click, or <see cref="Close"/>).</summary>
        [Browsable(false)]
        public Action? OnClosed { get; set; }

        public Dropdown()
        {
            TextColor = GameUI.CurrentTheme.TextColor;
            BackgroundColor = Vector4.Zero; // Use custom gradient rendering
            ClipsContent = false; // We manually scissor items to avoid border-clipping
            _scroller = new IVerticalScroller
            {
                Size = new Vector2(15, 0), // Height updated in update/render
                IsVisible = false
            };
            _scroller.OnValueChanged = (val) =>
            {
                // Update scroll offset based on value
                float totalHeight = Items.Count * _itemHeight;
                float visibleHeight = Size.Y;
                float maxScroll = Math.Max(0, totalHeight - visibleHeight);
                _scrollOffset = val * maxScroll;
            };
            AddChild(_scroller);
        }

        public void Close()
        {
            IsVisible = false;
            IsEnabled = false;
            
            // Remove from whichever list it was in (Overlays or hierarchy)
            if (OwnerUI != null)
            {
                if (OwnerUI.Overlays.Contains(this)) OwnerUI.RemoveOverlay(this);
                else OwnerUI.RemoveControl(this);
            }
            if (Parent != null) Parent.RemoveChild(this);
            Parent = null; // Ensure parent link is broken for GC

            Action? closed = OnClosed;
            OnClosed = null;
            closed?.Invoke();
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button == MouseButton.Left)
            {
                if (_hoveredIndex >= 0 && _hoveredIndex < Items.Count)
                {
                    OnItemSelected?.Invoke(_hoveredIndex);
                    // Close after selection
                    Close();
                }
            }
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            // Auto-size height based on items + some padding for the bottom border
            float targetHeight = Math.Min(MaxHeight, Items.Count * _itemHeight + 2);
            if (Math.Abs(Size.Y - targetHeight) > 0.1f)
            {
                Size = new Vector2(Size.X, targetHeight);
            }

            base.OnUpdate(args);

            // Opening click hits the selector before this overlay exists, so ProcessInput
            // never sees that press. Clear the one-frame suppress here (input runs after
            // update) — same as ControlGroup — otherwise the *next* click is eaten and
            // the menu stays open until a second click.
            if (SuppressOutsideClickOnce)
                SuppressOutsideClickOnce = false;

            // Handle Mouse Wheel
            if (GameInput.MouseScrollDelta.Y != 0)
            {
                if (UpdateLocalMouseHit())
                {
                    float totalHeight = Items.Count * _itemHeight;
                    float visibleHeight = Size.Y;
                    
                    if (totalHeight > visibleHeight)
                    {
                        float scrollAmount = _itemHeight * 3; // Scroll 3 items per tick
                        _scrollOffset -= GameInput.MouseScrollDelta.Y * scrollAmount;
                        
                        float maxScroll = Math.Max(0, totalHeight - visibleHeight);
                        _scrollOffset = Math.Clamp(_scrollOffset, 0, maxScroll);
                        
                        // Update scroller value
                        _scroller.Value = _scrollOffset / maxScroll;
                    }
                }
            }

            // Screen boundary check: If we're an overlay, make sure we don't go off screen
            if (OwnerUI != null && OwnerUI.Overlays.Contains(this))
            {
                float screenW = OwnerUI.Size.X;
                float screenH = OwnerUI.Size.Y;
                Vector2 absPos = GetAbsolutePosition();
                
                if (absPos.X + Size.X > screenW)
                {
                    Position = new Vector2(Position.X - (absPos.X + Size.X - screenW) - 4, Position.Y);
                }
                if (absPos.Y + Size.Y > screenH)
                {
                    Position = new Vector2(Position.X, Position.Y - (absPos.Y + Size.Y - screenH) - 4);
                }
            }
        }

        public override bool ProcessInput(bool inputConsumed = false)
        {
            if (!IsVisible || !IsEnabled) return false;

            // Update hit-test state for the current frame
            bool isInside = UpdateLocalMouseHit();

            // 1. Give children (Items/Scroller) the first chance to handle input
            if (base.ProcessInput(inputConsumed))
            {
                return true;
            }

            // 2. Click-outside logic (only if not consumed by items).
            // SuppressOutsideClickOnce is cleared in OnUpdate — do not burn a real click on it.
            if (!inputConsumed && Virtual3D.Input.GameInput.IsButtonPressed((int)MouseButton.Left))
            {
                if (SuppressOutsideClickOnce)
                    return true;

                if (!isInside)
                {
                    // Check if we clicked the scroller (which might be outside the main dropdown size)
                    // Use IsMouseOver() which accounts for nested transformations and 3D projection.
                    bool onScroller = _scroller.IsVisible && _scroller.IsMouseOver();

                    if (!onScroller)
                    {
                        Close();
                        return true; // Consume the click that closed us
                    }
                }
            }

            return false;
        }

        public override void OnMouseMove(Vector2 position)
        {
            base.OnMouseMove(position);

            if (IsHovered)
            {
                // Exclude scroller area from hover
                float hoverWidth = Size.X - (_scroller.IsVisible ? _scroller.Size.X : 0);

                if (LocalMouseHit.X >= 0 && LocalMouseHit.X <= hoverWidth)
                {
                    float relativeY = LocalMouseHit.Y + _scrollOffset;
                    _hoveredIndex = (int)(relativeY / _itemHeight);
                    _hoveredIndex = Math.Clamp(_hoveredIndex, 0, Items.Count - 1);
                }
                else
                {
                    _hoveredIndex = -1;
                }
            }
            else
            {
                _hoveredIndex = -1;
            }
        }

        public override void OnMouseLeave()
        {
            base.OnMouseLeave();
            _hoveredIndex = -1;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            // Update scroller state before base.OnRender so it draws correctly
            float totalHeight = Items.Count * _itemHeight;
            if (totalHeight > Size.Y)
            {
                _scroller.IsVisible = true;
                _scroller.Position = new Vector2(Size.X - _scroller.Size.X, 0);
                _scroller.Size = new Vector2(_scroller.Size.X, Size.Y);
                float viewRatio = Size.Y / totalHeight;
                _scroller.ThumbSize = Math.Max(20, Size.Y * viewRatio);
            }
            else
            {
                _scroller.IsVisible = false;
                _scrollOffset = 0;
            }
            
            var theme = GameUI.CurrentTheme;
            bool flat = theme.FlatChrome;
            float panelRadius = flat ? 8f : 0f;
            if (flat)
            {
                renderer.DrawRoundedRect(new Vector2(0f, 3f), Size + new Vector2(0f, 2f),
                    new Vector4(0f, 0f, 0f, theme.IsLight ? 0.10f : 0.32f), panelRadius + 2f);
                renderer.DrawRoundedRect(Vector2.Zero, Size, theme.DropdownBgColorTop, panelRadius);
                renderer.DrawRoundedRectOutline(Vector2.Zero, Size, theme.DropdownBorderColor, panelRadius, 1f);
            }
            else
            {
                Vector4 topColor = theme.DropdownBgColorTop;
                Vector4 bottomColor = theme.DropdownBgColorBottom;
                renderer.DrawRectVerticalGradient(Vector2.Zero, Size, topColor, bottomColor, null);
                renderer.DrawRectOutline(Vector2.One, Size - Vector2.One * 2, theme.DropdownBorderColor, 1.0f);
            }

            // Push scissor for ITEMS ONLY (within the border)
            renderer.PushScissor(Vector2.One, Size - Vector2.One * 2);

            base.OnRender(renderer, font); // Draw Scroller

            if (font != null)
            {
                // Visibility range with extra padding
                int startIndex = (int)Math.Max(0, Math.Floor(_scrollOffset / _itemHeight));
                int endIndex = (int)Math.Min(Items.Count, Math.Ceiling((_scrollOffset + Size.Y) / _itemHeight));

                for (int i = startIndex; i < endIndex; i++)
                {
                    float itemY = i * _itemHeight - _scrollOffset;
                    Vector2 itemPos = new Vector2(0, itemY);
                    Vector2 itemSize = new Vector2(Size.X - (_scroller.IsVisible ? _scroller.Size.X : 0), _itemHeight);

                    if (itemY + _itemHeight <= 0f || itemY >= Size.Y - 1f)
                        continue;

                    bool isSelected = i == SelectedIndex;
                    bool isHovered = i == _hoveredIndex;

                    if (flat)
                    {
                        float pad = 4f;
                        Vector2 pillPos = new Vector2(itemPos.X + pad, itemPos.Y + 2f);
                        Vector2 pillSize = new Vector2(Math.Max(1f, itemSize.X - pad * 2f), Math.Max(1f, itemSize.Y - 4f));
                        float pillR = 5f;
                        Vector4 bar = theme.DropdownSelectionBarColor;
                        if (isSelected)
                        {
                            renderer.DrawRoundedRect(pillPos, pillSize, bar * new Vector4(1f, 1f, 1f, 0.18f), pillR, BlendMode.Alpha);
                            renderer.DrawRoundedRect(pillPos, new Vector2(3f, pillSize.Y), bar, 1.5f);
                        }
                        if (isHovered && !isSelected)
                            renderer.DrawRoundedRect(pillPos, pillSize, theme.DropdownHoverColor, pillR, BlendMode.Alpha);
                        else if (isHovered && isSelected)
                            renderer.DrawRoundedRect(pillPos, pillSize, bar * new Vector4(1f, 1f, 1f, 0.10f), pillR, BlendMode.Alpha);
                    }
                    else if (isSelected)
                    {
                        Vector4 bar = theme.DropdownSelectionBarColor;
                        Vector4 fill = bar * new Vector4(1f, 1f, 1f, 0.16f);
                        renderer.DrawRect(itemPos, itemSize, fill, null, BlendMode.Alpha);
                        renderer.DrawRect(itemPos, new Vector2(3, itemSize.Y), bar, null);
                        // Outline inset so it stays inside the scissor / next to the left bar
                        renderer.DrawRectOutline(
                            itemPos + new Vector2(3, 1),
                            new Vector2(Math.Max(1f, itemSize.X - 4), Math.Max(1f, itemSize.Y - 2)),
                            bar,
                            1.5f);
                    }

                    if (!flat)
                    {
                        if (isHovered && !isSelected)
                        {
                            renderer.DrawRect(itemPos, itemSize, theme.DropdownHoverColor, null, BlendMode.Alpha);
                            renderer.DrawRect(itemPos, new Vector2(3, itemSize.Y), theme.DropdownSelectionBarColor, null);
                        }
                        else if (isHovered && isSelected)
                        {
                            Vector4 bar = theme.DropdownSelectionBarColor;
                            renderer.DrawRect(itemPos, itemSize, bar * new Vector4(1f, 1f, 1f, 0.1f), null, BlendMode.Alpha);
                        }
                    }

                    // Draw Text with better padding
                    float textY = itemPos.Y + (_itemHeight - font.Height * TextScale) * 0.5f + font.Ascent * TextScale;
                    font.DrawString(renderer, Items[i], new Vector2(itemPos.X + 12, textY), TextScale, TextColor);
                }
            }

            renderer.PopScissor();
        }
    }
}
