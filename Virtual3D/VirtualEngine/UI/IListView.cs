using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Virtual3D.UI
{
    public class ListViewItemData
    {
        public string Label { get; set; } = "";
        public object? Tag { get; set; }
        public bool IsSelected { get; set; }
    }

    public class IListView : UIControl
    {
        private IScrollContainer _scroller;
        private ListViewContent _content;
        private List<ListViewItemData> _items = new List<ListViewItemData>();

        public IReadOnlyList<ListViewItemData> Items => _items;
        public int SelectedIndex { get; set; } = -1;
        public Action<int, object?>? OnSelectionChanged { get; set; }
        public Action<int, object?>? OnItemDoubleClicked { get; set; }

        public float ItemHeight { get; set; } = 30.0f;

        public IListView()
        {
            AcceptsChildren = true;
            _scroller = new IScrollContainer { AllowScrolling = true, Position = Vector2.Zero };
            _content = new ListViewContent(this);
            _scroller.SetContent(_content);
            AddChild(_scroller);
            
            BackgroundColor = new Vector4(0.08f, 0.08f, 0.1f, 1.0f);
        }

        public void AddItem(string text, object? tag = null)
        {
            _items.Add(new ListViewItemData { Label = text, Tag = tag });
            _content.UpdateHeight();
        }

        public void ClearItems()
        {
            _items.Clear();
            SelectedIndex = -1;
            _content.UpdateHeight();
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            _scroller.Size = Size;
            _content.Size = new Vector2(Size.X, _content.Size.Y);
            _scroller.UpdateLayout();
        }

        public override bool OnMouseWheel(Vector2 scroll)
        {
            return _scroller.OnMouseWheel(scroll);
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            if (BackgroundColor.W > 0)
            {
                renderer.DrawRect(Vector2.Zero, Size, BackgroundColor, null);
            }

            // Draw subtle border BEFORE children to avoid stencil contamination from nested child scissors
            renderer.DrawRectOutline(Vector2.Zero, Size, new Vector4(0.2f, 0.2f, 0.25f, 1.0f), 1.0f);

            // Manually render children to avoid base.OnRender drawing a sharp BackgroundColor rectangle
            var children = Children;
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] is UIControl uiChild && uiChild.IsVisible)
                {
                    uiChild.Render(renderer, font);
                }
            }
        }

        private class ListViewContent : UIControl
        {
            private IListView _parent;
            private int _hoverIndex = -1;

            public ListViewContent(IListView parent)
            {
                _parent = parent;
                AcceptsChildren = false;
            }

            public void UpdateHeight()
            {
                Size = new Vector2(Size.X, _parent.Items.Count * _parent.ItemHeight);
            }

            public override void OnMouseMove(Vector2 position)
            {
                base.OnMouseMove(position);
                UpdateHover();
            }

            private void UpdateHover()
            {
                _hoverIndex = (int)(LocalMouseHit.Y / _parent.ItemHeight);
                if (_hoverIndex < 0 || _hoverIndex >= _parent.Items.Count) _hoverIndex = -1;
            }

            public override void OnMouseLeave()
            {
                base.OnMouseLeave();
                _hoverIndex = -1;
            }

            public override void OnMouseDown(MouseButton button)
            {
                base.OnMouseDown(button);
                if (button == MouseButton.Left)
                {
                    UpdateHover();
                    if (_hoverIndex >= 0 && _hoverIndex < _parent.Items.Count)
                    {
                        _parent.SelectedIndex = _hoverIndex;
                        for (int i = 0; i < _parent._items.Count; i++) 
                            _parent._items[i].IsSelected = (i == _hoverIndex);
                        
                        _parent.OnSelectionChanged?.Invoke(_hoverIndex, _parent._items[_hoverIndex].Tag);
                    }
                }
            }

            public override void OnDoubleClick(MouseButton button)
            {
                base.OnDoubleClick(button);
                if (button == MouseButton.Left)
                {
                    UpdateHover();
                    if (_hoverIndex >= 0 && _hoverIndex < _parent.Items.Count)
                    {
                        _parent.OnItemDoubleClicked?.Invoke(_hoverIndex, _parent._items[_hoverIndex].Tag);
                    }
                }
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                float itemH = _parent.ItemHeight;
                Vector4 selectedCol = new Vector4(0.2f, 0.4f, 0.8f, 1.0f);
                Vector4 hoverCol = new Vector4(0.18f, 0.18f, 0.22f, 1.0f);
                Vector4 normalCol = new Vector4(0.1f, 0.1f, 0.12f, 1.0f);
                
                Font? drawFont = font ?? Virtual3D.UI.GameUI.CurrentFont;
                float textScale = 0.8f;

                for (int i = 0; i < _parent.Items.Count; i++)
                {
                    var item = _parent.Items[i];
                    Vector2 itemPos = new Vector2(0, i * itemH);
                    Vector2 itemSize = new Vector2(Size.X, itemH);

                    Vector4 bgCol = item.IsSelected ? selectedCol : (i == _hoverIndex ? hoverCol : normalCol);
                    renderer.DrawRect(itemPos, itemSize, bgCol, null);

                    if (item.IsSelected)
                    {
                        renderer.DrawRect(itemPos, new Vector2(3, itemH), new Vector4(0.4f, 0.7f, 1.0f, 1.0f), null);
                    }

                    if (drawFont != null)
                    {
                        float textY = itemPos.Y + (itemH - drawFont.Height * textScale) * 0.5f + drawFont.Ascent * textScale;
                        drawFont.DrawString(renderer, item.Label, new Vector2(itemPos.X + 10, textY), textScale, Vector4.One);
                    }
                }
            }
        }
    }
}
