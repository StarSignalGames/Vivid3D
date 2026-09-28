using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using Virtual3D.UI;
using Font = Virtual3D.Draw.Font;

namespace VirtualReader.UI
{
    public sealed class IndexTreeView : UIControl
    {
        public const float HeaderHeight = 28f;
        public const float ItemHeight = 26f;

        private readonly ILabel _header;
        private readonly IScrollContainer _scroller;
        private readonly TreeContent _content;
        private readonly List<IndexEntry> _roots = new();
        private readonly List<VisibleRow> _rows = new();

        public Action<IndexEntry?>? OnSelectionChanged { get; set; }
        public IndexEntry? Selected { get; private set; }

        public IndexTreeView()
        {
            AcceptsChildren = true;
            ClipsContent = true;
            BackgroundColor = new Vector4(0.10f, 0.10f, 0.12f, 1.0f);

            _header = new ILabel("Index")
            {
                Size = new Vector2(100, HeaderHeight),
                Position = Vector2.Zero,
                TextOffset = new Vector2(10, 0),
                VerticalCenter = true,
                TextScale = 0.85f
            };

            _content = new TreeContent(this);
            _scroller = new IScrollContainer
            {
                AllowScrolling = true,
                Position = new Vector2(0, HeaderHeight)
            };
            _scroller.SetContent(_content);

            AddChild(_header);
            AddChild(_scroller);
        }

        public void SetEntries(IEnumerable<IndexEntry> entries)
        {
            _roots.Clear();
            _roots.AddRange(entries);
            Selected = null;
            RebuildRows();
        }

        public void Clear()
        {
            _roots.Clear();
            Selected = null;
            RebuildRows();
        }

        public IndexEntry? Find(Func<IndexEntry, bool> match) => FindIn(_roots, match);

        public void SelectMatching(Func<IndexEntry, bool> match, bool notify = false)
        {
            var entry = Find(match);
            if (entry != null)
                Select(entry, notify);
        }

        private static IndexEntry? FindIn(List<IndexEntry> nodes, Func<IndexEntry, bool> match)
        {
            foreach (var node in nodes)
            {
                if (match(node))
                    return node;
                var child = FindIn(node.Children, match);
                if (child != null)
                    return child;
            }
            return null;
        }

        public void Select(IndexEntry? entry, bool notify = true)
        {
            if (Selected == entry)
                return;
            Selected = entry;
            if (notify)
                OnSelectionChanged?.Invoke(Selected);
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            var theme = GameUI.CurrentTheme;
            BackgroundColor = theme.DocIndexBgColor;
            _header.TextColor = theme.DocTextColor;
            _header.Size = new Vector2(Size.X, HeaderHeight);
            _scroller.Position = new Vector2(0, HeaderHeight);
            _scroller.Size = new Vector2(Size.X, Math.Max(0, Size.Y - HeaderHeight));
            _content.UpdateHeight();
            _scroller.UpdateLayout();
        }

        public override bool OnMouseWheel(Vector2 scroll)
        {
            return _scroller.OnMouseWheel(scroll);
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            renderer.DrawRect(Vector2.Zero, Size, theme.DocIndexBgColor, null);
            renderer.DrawRect(Vector2.Zero, new Vector2(Size.X, HeaderHeight), theme.DocIndexHeaderBgColor, null);
            renderer.DrawRect(new Vector2(0, HeaderHeight - 1), new Vector2(Size.X, 1), theme.DocBorderColor, null);
            renderer.DrawRectOutline(Vector2.Zero, Size, theme.DocBorderColor, 1.0f);

            var children = Children;
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] is UIControl uiChild && uiChild.IsVisible)
                    uiChild.Render(renderer, font);
            }
        }

        private void RebuildRows()
        {
            _rows.Clear();
            foreach (var root in _roots)
                Flatten(root, 0);
            _content.UpdateHeight();
        }

        private void Flatten(IndexEntry entry, int depth)
        {
            _rows.Add(new VisibleRow(entry, depth));
            if (!entry.IsExpanded || entry.Children.Count == 0)
                return;
            foreach (var child in entry.Children)
                Flatten(child, depth + 1);
        }

        private readonly struct VisibleRow
        {
            public readonly IndexEntry Entry;
            public readonly int Depth;

            public VisibleRow(IndexEntry entry, int depth)
            {
                Entry = entry;
                Depth = depth;
            }
        }

        private sealed class TreeContent : UIControl
        {
            private readonly IndexTreeView _owner;
            private int _hoverIndex = -1;

            public TreeContent(IndexTreeView owner)
            {
                _owner = owner;
                AcceptsChildren = false;
            }

            public void UpdateHeight()
            {
                Size = new Vector2(Size.X, Math.Max(ItemHeight, _owner._rows.Count * ItemHeight));
            }

            public override void OnMouseMove(Vector2 position)
            {
                base.OnMouseMove(position);
                UpdateHover();
            }

            public override void OnMouseLeave()
            {
                base.OnMouseLeave();
                _hoverIndex = -1;
            }

            public override void OnMouseDown(MouseButton button)
            {
                base.OnMouseDown(button);
                if (button != MouseButton.Left)
                    return;

                UpdateHover();
                if (_hoverIndex < 0 || _hoverIndex >= _owner._rows.Count)
                    return;

                var row = _owner._rows[_hoverIndex];
                float indent = row.Depth * 14f;
                if (row.Entry.Children.Count > 0 && LocalMouseHit.X >= indent && LocalMouseHit.X <= indent + 20f)
                {
                    row.Entry.IsExpanded = !row.Entry.IsExpanded;
                    _owner.RebuildRows();
                    return;
                }

                _owner.Select(row.Entry);
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                var theme = GameUI.CurrentTheme;
                Vector4 selectedCol = theme.DocIndexSelectedBgColor;
                Vector4 hoverCol = theme.DocIndexHoverBgColor;
                Vector4 accent = theme.DocIndexAccentColor;

                float scrollTop = -Position.Y;
                float viewH = _owner._scroller.Size.Y;
                float pad = ItemHeight * 2f;
                int first = Math.Max(0, (int)((scrollTop - pad) / ItemHeight));
                int last = Math.Min(_owner._rows.Count - 1, (int)((scrollTop + viewH + pad) / ItemHeight));

                for (int i = first; i <= last; i++)
                {
                    var row = _owner._rows[i];
                    var pos = new Vector2(0, i * ItemHeight);
                    bool selected = _owner.Selected == row.Entry;
                    if (selected)
                        renderer.DrawRect(pos, new Vector2(Size.X, ItemHeight), selectedCol, null);
                    else if (i == _hoverIndex)
                        renderer.DrawRect(pos, new Vector2(Size.X, ItemHeight), hoverCol, null);

                    if (selected)
                        renderer.DrawRect(pos, new Vector2(3, ItemHeight), accent, null);

                    float indent = row.Depth * 14f + 8f;
                    float textScale = 0.80f;
                    float textY = pos.Y + (ItemHeight - (font?.Height ?? 14) * textScale) * 0.5f + (font?.Ascent ?? 14) * textScale;

                    if (row.Entry.Children.Count > 0)
                    {
                        string indicator = row.Entry.IsExpanded ? "v" : ">";
                        font?.DrawString(renderer, indicator, new Vector2(indent, textY), textScale, theme.DocTextColor);
                        indent += 16f;
                    }
                    else
                    {
                        indent += 16f;
                    }

                    font?.DrawString(renderer, row.Entry.Title, new Vector2(indent, textY), textScale, theme.DocTextColor);
                }
            }

            private void UpdateHover()
            {
                _hoverIndex = (int)(LocalMouseHit.Y / ItemHeight);
                if (_hoverIndex < 0 || _hoverIndex >= _owner._rows.Count)
                    _hoverIndex = -1;
            }
        }
    }
}
