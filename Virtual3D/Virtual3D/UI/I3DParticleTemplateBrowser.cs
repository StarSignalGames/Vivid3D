using System;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using Virtual3D.Draw.Particles;
using Virtual3D.UI;
using Font = Virtual3D.Draw.Font;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Left-side template browser for the 3D particle FX editor.
    /// Drag templates onto the preview to instantiate GPU emitters.
    /// </summary>
    public sealed class I3DParticleTemplateBrowser : IWindow
    {
        private readonly TemplateListView _list;
        private ParticleTemplateLibrary _library;

        public Action<ParticleTemplate>? OnTemplateDoubleClick;

        public I3DParticleTemplateBrowser()
        {
            Title = Loc.T("Templates");
            GlassTitleBar = false;
            GlassContent = false;
            ClipsContent = true;

            _library = ParticleTemplateLibrary.LoadOrCreateDefault(saveIfMissing: true);

            _list = new TemplateListView();
            AddChild(_list);
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            _list.Position = Vector2.Zero;
            _list.Size = Size;
        }

        private sealed class TemplateListView : UIControl
        {
            private readonly IScrollContainer _scroller;
            private readonly TemplateListContent _content;
            private ParticleTemplateLibrary _lib;
            private int _hoverIndex = -1;
            private string _search = "";
            private readonly Dictionary<string, bool> _collapsed = new(StringComparer.OrdinalIgnoreCase);

            public TemplateListView()
            {
                AcceptsChildren = true;
                BackgroundColor = new Vector4(0.08f, 0.08f, 0.10f, 1.0f);

                var searchBox = new TextInput
                {
                    Placeholder = Loc.T("Search templates..."),
                    Size = new Vector2(10, 26),
                    TextScale = 0.75f,
                    Tooltip = Loc.T("Filter templates")
                };
                searchBox.OnTextChanged = (text) =>
                {
                    _search = text ?? "";
                    _content.RebuildEntries();
                };
                AddChild(searchBox);

                _scroller = new IScrollContainer { AllowScrolling = true, Position = Vector2.Zero };
                _content = new TemplateListContent(this);
                _scroller.SetContent(_content);
                AddChild(_scroller);
                _lib = ParticleTemplateLibrary.LoadOrCreateDefault(saveIfMissing: true);
                _content.RebuildEntries();
            }

            public override void OnUpdate(FrameEventArgs args)
            {
                base.OnUpdate(args);
                float searchH = 30f;
                var search = Children.OfType<TextInput>().FirstOrDefault();
                if (search != null)
                {
                    search.Position = new Vector2(6, 4);
                    search.Size = new Vector2(Size.X - 12, 26);
                }

                _scroller.Position = new Vector2(0, searchH);
                _scroller.Size = new Vector2(Size.X, Math.Max(0, Size.Y - searchH));
                _content.Size = new Vector2(Size.X, _content.Size.Y);
                _scroller.UpdateLayout();
            }

            public override bool OnMouseWheel(Vector2 scroll) => _scroller.OnMouseWheel(scroll);

            public override void OnRender(Draw2D renderer, Font? font)
            {
                if (BackgroundColor.W > 0)
                    renderer.DrawRect(Vector2.Zero, Size, BackgroundColor, null);
                renderer.DrawRectOutline(Vector2.Zero, Size, new Vector4(0.2f, 0.2f, 0.25f, 1.0f), 1.0f);
                foreach (var c in Children)
                    if (c is UIControl u && u.IsVisible) u.Render(renderer, font);
            }

            private sealed class TemplateListContent : UIControl
            {
                private readonly TemplateListView _parent;
                public float ItemHeight { get; set; } = 32f;
                private readonly List<Entry> _entries = new();

                private struct Entry
                {
                    public bool IsHeader;
                    public string Category;
                    public ParticleTemplate? Template;
                }

                public TemplateListContent(TemplateListView parent)
                {
                    _parent = parent;
                    AcceptsChildren = false;
                }

                public void RebuildEntries()
                {
                    _entries.Clear();
                    var templates = _parent._lib?.Templates ?? new List<ParticleTemplate>();

                    string q = (_parent._search ?? "").Trim();
                    bool searching = !string.IsNullOrEmpty(q);

                    IEnumerable<ParticleTemplate> filtered = templates
                        .Where(t => t != null && !t.IsHiddenFromBrowser);
                    if (searching)
                    {
                        filtered = filtered.Where(t =>
                            t.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                            t.Id.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                            (t.Category ?? "").Contains(q, StringComparison.OrdinalIgnoreCase));
                    }

                    foreach (var grp in filtered
                                 .GroupBy(t => string.IsNullOrWhiteSpace(t.Category) ? "Misc" : t.Category)
                                 .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
                    {
                        _entries.Add(new Entry { IsHeader = true, Category = grp.Key, Template = null });

                        bool collapsed = _parent._collapsed.TryGetValue(grp.Key, out bool c) && c;
                        if (collapsed) continue;

                        foreach (var t in grp.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
                            _entries.Add(new Entry { IsHeader = false, Category = grp.Key, Template = t });
                    }

                    Size = new Vector2(Size.X, Math.Max(1, _entries.Count) * ItemHeight);
                }

                private void UpdateHover()
                {
                    int count = _entries.Count;
                    _parent._hoverIndex = (int)(LocalMouseHit.Y / ItemHeight);
                    if (_parent._hoverIndex < 0 || _parent._hoverIndex >= count)
                        _parent._hoverIndex = -1;
                }

                public override void OnMouseMove(Vector2 pos) { base.OnMouseMove(pos); UpdateHover(); }
                public override void OnMouseLeave() { base.OnMouseLeave(); _parent._hoverIndex = -1; }

                public override void OnMouseDown(MouseButton button)
                {
                    UpdateHover();
                    if (button == MouseButton.Left && _parent._hoverIndex >= 0 && _parent._hoverIndex < _entries.Count)
                    {
                        var e = _entries[_parent._hoverIndex];
                        if (e.IsHeader)
                        {
                            bool collapsed = _parent._collapsed.TryGetValue(e.Category, out bool c) && c;
                            _parent._collapsed[e.Category] = !collapsed;
                            RebuildEntries();
                        }
                        else if (e.Template != null)
                        {
                            // IMPORTANT: drag is armed on the control that received the mouse event.
                            // Setting DragContent on the parent won't work with the built-in drag logic.
                            DragContent = new DragContent
                            {
                                Text = e.Template.Name,
                                FilePath = e.Template.Id,
                                Extension = ".p3dtemplate"
                            };
                        }
                    }
                    base.OnMouseDown(button);
                }

                public override void OnMouseUp(MouseButton button)
                {
                    base.OnMouseUp(button);
                    DragContent = null;
                }

                public override void OnDoubleClick(MouseButton button)
                {
                    base.OnDoubleClick(button);
                    if (button != MouseButton.Left) return;
                    UpdateHover();
                    if (_parent._hoverIndex < 0 || _parent._hoverIndex >= _entries.Count)
                        return;

                    // Optional: double-click to spawn at origin (useful when not dragging).
                    var e = _entries[_parent._hoverIndex];
                    if (!e.IsHeader && e.Template != null && _parent.Parent is I3DParticleTemplateBrowser browser)
                        browser.OnTemplateDoubleClick?.Invoke(e.Template);
                }

                public override void OnRender(Draw2D renderer, Font? font)
                {
                    Font? f = font ?? GameUI.CurrentFont;
                    float ih = ItemHeight;
                    int count = _entries.Count;

                    for (int i = 0; i < count; i++)
                    {
                        var entry = _entries[i];
                        Vector2 pos = new(0, i * ih);
                        Vector2 size = new(Size.X, ih);

                        bool hover = i == _parent._hoverIndex;
                        Vector4 bg;
                        if (entry.IsHeader)
                            bg = hover ? new Vector4(0.14f, 0.14f, 0.18f, 1.0f) : new Vector4(0.12f, 0.12f, 0.15f, 1.0f);
                        else
                            bg = hover ? new Vector4(0.16f, 0.16f, 0.20f, 1.0f) : new Vector4(0.10f, 0.10f, 0.12f, 1.0f);
                        renderer.DrawRect(pos, size, bg, null);
                        renderer.DrawRect(new Vector2(pos.X, pos.Y + ih - 1), new Vector2(size.X, 1), new Vector4(0.18f, 0.18f, 0.22f, 1.0f), null);

                        if (f == null) continue;

                        if (entry.IsHeader)
                        {
                            bool collapsed = _parent._collapsed.TryGetValue(entry.Category, out bool c) && c;
                            string arrow = collapsed ? "▶" : "▼";
                            float scale = 0.82f;
                            float textY = pos.Y + (ih - f.Height * scale) * 0.5f + f.Ascent * scale;
                            f.DrawString(renderer, $"{arrow} {entry.Category}", new Vector2(10, textY), scale, new Vector4(0.85f, 0.85f, 0.92f, 1.0f));
                        }
                        else if (entry.Template != null)
                        {
                            var t = entry.Template;
                            string tag = t.VisualType switch
                            {
                                ParticleTemplateVisualType.Quad => "Quad",
                                ParticleTemplateVisualType.Ribbon => t.TipDriven ? "Trail" : "Ribbon",
                                ParticleTemplateVisualType.Lightning => "Lightning",
                                ParticleTemplateVisualType.ForceField => "Shield",
                                ParticleTemplateVisualType.Afterburner => "AB",
                                ParticleTemplateVisualType.Composite => "FX",
                                _ => "?"
                            };
                            float scale = 0.82f;
                            float textY = pos.Y + (ih - f.Height * scale) * 0.5f + f.Ascent * scale;
                            f.DrawString(renderer, t.Name, new Vector2(18, textY), scale, Vector4.One);
                            f.DrawString(renderer, tag, new Vector2(Size.X - 70, textY), 0.74f, new Vector4(0.60f, 0.60f, 0.70f, 1.0f));
                        }
                    }
                }
            }
        }
    }
}

