using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using System;
using System.Collections.Generic;
using Virtual3D.Input;

namespace Virtual3D.UI
{
    public class ICategorySelector : UIControl
    {
        public class CategoryItem : UIControl
        {
            public string Label { get; set; } = "";
            public Action? OnSelect { get; set; }
            public bool IsSelected { get; set; }
            /// <summary>Group label. Clicks do not select it.</summary>
            public bool IsHeader { get; set; }
            public float Indent { get; set; }
            public string GroupKey { get; set; } = "";
            public bool Collapsed { get; set; }
            
            private ICheckbox? _checkbox;
            public ICheckbox? Checkbox 
            {
                get => _checkbox;
                set
                {
                    if (_checkbox != null) RemoveChild(_checkbox);
                    _checkbox = value;
                    if (_checkbox != null) AddChild(_checkbox);
                }
            }

            public CategoryItem()
            {
                Size = new Vector2(100, 30);
                CanBeEdited = false;
            }

            public override void OnMouseDown(MouseButton button)
            {
                if (button == MouseButton.Left)
                {
                    bool overCheckbox = false;
                    if (_checkbox != null)
                    {
                        Vector2 mousePos = LocalMouseHit;
                        if (mousePos.X >= _checkbox.Position.X && mousePos.X <= _checkbox.Position.X + _checkbox.Size.X &&
                            mousePos.Y >= _checkbox.Position.Y && mousePos.Y <= _checkbox.Position.Y + _checkbox.Size.Y)
                        {
                            overCheckbox = true;
                        }
                    }

                    if (!overCheckbox)
                    {
                        OnSelect?.Invoke();
                    }
                }
                base.OnMouseDown(button);
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                var theme = GameUI.GetActiveTheme(OwnerUI);
                if (theme.FlatChrome)
                {
                    if (!IsHeader && (IsSelected || _isHovered))
                    {
                        Vector4 fill = IsSelected
                            ? new Vector4(theme.TextColor.X, theme.TextColor.Y, theme.TextColor.Z, theme.IsLight ? 0.08f : 0.07f)
                            : theme.CategorySidebarHoverBgColor;
                        renderer.DrawRoundedRect(new Vector2(6f, 2f), new Vector2(Math.Max(1f, Size.X - 12f), Math.Max(1f, Size.Y - 4f)), fill, 6f);
                        if (IsSelected)
                            renderer.DrawRoundedRect(new Vector2(7f, 7f), new Vector2(2f, Math.Max(1f, Size.Y - 14f)), theme.ButtonSelectedBorderColor, 1f);
                    }
                }
                else
                {
                    if (!IsHeader)
                    {
                        Vector4 bgCol = IsSelected
                            ? theme.CategorySidebarSelectedBgColor
                            : (_isHovered ? theme.CategorySidebarHoverBgColor : theme.CategorySidebarIdleBgColor);
                        renderer.DrawRect(Vector2.Zero, Size, bgCol, null);
                    }
                    renderer.DrawLine(new Vector2(0, Size.Y - 1), new Vector2(Size.X, Size.Y - 1), theme.CategorySidebarSeparatorColor);
                }

                float textX = 10 + Indent;

                if (IsHeader)
                {
                    Vector4 mark = theme.CategorySidebarTextColor;
                    mark.W *= 0.7f;
                    float cy = Size.Y * 0.5f;
                    if (Collapsed)
                        renderer.DrawLine(new Vector2(textX, cy - 4f), new Vector2(textX + 5f, cy), mark, 1.4f);
                    else
                        renderer.DrawLine(new Vector2(textX, cy - 2f), new Vector2(textX + 5f, cy + 3f), mark, 1.4f);
                    textX += 12f;
                }
                
                if (_checkbox != null)
                {
                    _checkbox.Position = new Vector2(textX, (Size.Y - _checkbox.Size.Y) * 0.5f);
                    textX += _checkbox.Size.X + 8;
                }

                // Render children (checkbox)
                base.OnRender(renderer, font);

                Font? drawFont = theme?.Font ?? font ?? GameUI.CurrentFont;
                if (drawFont != null)
                {
                    float textScale = IsHeader ? 0.68f : 0.85f;
                    float textY = (Size.Y - drawFont.Height * textScale) * 0.5f + drawFont.Ascent * textScale;
                    Vector4 textColor = IsHeader
                        ? theme.PropListHeaderTextColor
                        : (IsSelected ? theme.CategorySidebarSelectedTextColor : theme.CategorySidebarTextColor);
                    drawFont.DrawString(renderer, IsHeader ? Label.ToUpperInvariant() : Label, new Vector2(textX, textY), textScale, textColor);
                }
            }
        }

        private IScrollContainer _scroller;
        private IVBox _container;
        private List<CategoryItem> _items = new List<CategoryItem>();
        public IReadOnlyList<CategoryItem> Items => _items;

        public bool ForceDisableScrollbar
        {
            get => _scroller.ForceDisableScrollbar;
            set { _scroller.ForceDisableScrollbar = value; _scroller.UpdateLayout(); }
        }

        public ICategorySelector()
        {
            _scroller = new IScrollContainer { AllowScrolling = true, Position = Vector2.Zero };
            _container = new IVBox { Interval = 0, Padding = new Vector4(0), AutoSizeChildren = false }; // Fixed height items
            _scroller.SetContent(_container);
            AddChild(_scroller);
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            
            // Fill available area
            if (_scroller.Size != Size)
            {
                _scroller.Size = Size;
            }

            // Sync container width to scroller
            float containerHeight = _container.GetContentHeight();
            if (_container.Size.X != Size.X || _container.Size.Y != containerHeight)
            {
                _container.Size = new Vector2(Size.X, containerHeight);
                foreach (var item in _items)
                {
                    item.Size = new Vector2(Size.X, item.Size.Y);
                }
            }
        }

        public CategoryItem AddHeader(string label, Action onToggle)
        {
            var item = new CategoryItem
            {
                Label = label,
                IsHeader = true,
                Size = new Vector2(Size.X, 26f)
            };
            item.OnSelect = onToggle;
            _items.Add(item);
            _container.AddChild(item);
            return item;
        }

        public CategoryItem AddItem(string label, Action onSelect)
        {
            var item = new CategoryItem { Label = label };
            item.OnSelect = () => {
                foreach (var i in _items) i.IsSelected = false;
                item.IsSelected = true;
                onSelect?.Invoke();
            };
            
            _items.Add(item);
            _container.AddChild(item);
            
            item.Size = new Vector2(Size.X, item.Size.Y);
            
            return item;
        }

        public void ClearItems()
        {
            _items.Clear();
            _container.ClearChildren();
        }
    }
}
