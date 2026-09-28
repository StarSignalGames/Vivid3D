using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using StbImageSharp;
using Virtual3D.Documents;
using Virtual3D.Draw;
using Virtual3D.UI;
using Font = Virtual3D.Draw.Font;

namespace VirtualReader.UI
{
    public sealed class PageView : UIControl
    {
        public const float Pad = 28f;
        /// <summary>Extra screens above/below the viewport that still draw (glyph budget).</summary>
        private const float DrawOverscanScreens = 0.35f;
        /// <summary>Extra screens that keep decoded pixels / GPU textures resident.</summary>
        private const float MediaKeepScreens = 1.25f;
        public static Vector4 LinkColor => GameUI.CurrentTheme.DocLinkColor;

        private readonly ILabel _emptyTitle;
        private readonly ILabel _emptyBody;
        private readonly IScrollContainer _scroller;
        private readonly DocumentFlow _flow;
        private readonly Dictionary<string, Tex2D> _textures = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DecodedPixels> _decoded = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _loading = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _failed = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _loadGate = new();
        private int _loadEpoch;
        private MX? _doc;
        private string? _pendingScrollId;

        public Action<string>? OnNavigate { get; set; }

        public PageView()
        {
            AcceptsChildren = true;
            ClipsContent = true;
            BackgroundColor = new Vector4(0.14f, 0.14f, 0.16f, 1.0f);

            _emptyTitle = new ILabel("No document open")
            {
                FontSize = 28,
                VerticalCenter = false
            };
            _emptyBody = new ILabel("Open an .mx document to begin.")
            {
                Muted = true,
                VerticalCenter = false,
                TextScale = 0.90f
            };

            _flow = new DocumentFlow(this);
            _scroller = new IScrollContainer { AllowScrolling = true, IsVisible = false };
            _scroller.SetContent(_flow);

            AddChild(_emptyTitle);
            AddChild(_emptyBody);
            AddChild(_scroller);
        }

        public void ShowNoDocument()
        {
            RetireGpuTextures();
            _doc = null;
            _flow.ClearBlocks();
            _scroller.IsVisible = false;
            _emptyTitle.IsVisible = true;
            _emptyBody.IsVisible = true;
            _emptyTitle.Text = "No document open";
            _emptyBody.Text = "Open an .mx document to begin.";
        }

        public void ShowPage(MX document, MxPage page, string? scrollToBlockId = null)
        {
            // Always drop previous page media — only the new page's visible band is loaded.
            RetireGpuTextures();
            _doc = document;
            _emptyTitle.IsVisible = false;
            _emptyBody.IsVisible = false;
            _scroller.IsVisible = true;
            _flow.Build(document, page);
            _pendingScrollId = scrollToBlockId;
            _scroller.Scroller.Value = 0f;
            // Visible-band decode/upload happens after the first Layout in OnUpdate.
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            var theme = GameUI.CurrentTheme;
            BackgroundColor = theme.DocPageBgColor;
            _emptyTitle.TextColor = theme.DocTextColor;
            _emptyBody.TextColor = theme.DocMutedTextColor;
            _emptyBody.Muted = false;

            if (_scroller.IsVisible)
            {
                _scroller.Position = Vector2.Zero;
                _scroller.Size = Size;
                _flow.Layout(Math.Max(0, _scroller.ContentViewportWidth));
                _scroller.UpdateLayout();

                if (!string.IsNullOrWhiteSpace(_pendingScrollId))
                {
                    float y = _flow.FindBlockY(_pendingScrollId);
                    if (y >= 0f)
                        _scroller.ScrollToContentY(y, 32f);
                    _pendingScrollId = null;
                }

                SyncVisibleMediaBand();
            }
            else
            {
                _emptyTitle.Position = new Vector2(Pad, Pad);
                _emptyTitle.Size = new Vector2(Math.Max(0, Size.X - Pad * 2f), 40f);
                _emptyBody.Position = new Vector2(Pad, Pad + 48f);
                _emptyBody.Size = new Vector2(Math.Max(0, Size.X - Pad * 2f), 28f);
            }
        }

        public override bool OnMouseWheel(Vector2 scroll)
        {
            if (_scroller.IsVisible)
                return _scroller.OnMouseWheel(scroll);
            return base.OnMouseWheel(scroll);
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            renderer.DrawRect(Vector2.Zero, Size, theme.DocPageBgColor, null);
            renderer.DrawRectOutline(Vector2.Zero, Size, theme.DocBorderColor, 1.0f);

            var children = Children;
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] is UIControl uiChild && uiChild.IsVisible)
                    uiChild.Render(renderer, font);
            }
        }

        internal bool IsImageLoading(string mediaId)
        {
            lock (_loadGate)
                return _loading.Contains(mediaId) && !_textures.ContainsKey(mediaId);
        }

        /// <summary>
        /// CPU-decoded or uploaded pixel size without starting a new decode (for layout).
        /// </summary>
        internal bool TryPeekImageSize(string mediaId, out int width, out int height)
        {
            width = 0;
            height = 0;
            if (string.IsNullOrWhiteSpace(mediaId))
                return false;

            if (_textures.TryGetValue(mediaId, out var tex) && tex.Width > 0 && tex.Height > 0)
            {
                width = tex.Width;
                height = tex.Height;
                return true;
            }

            lock (_loadGate)
            {
                if (_decoded.TryGetValue(mediaId, out var decoded))
                {
                    width = decoded.Width;
                    height = decoded.Height;
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// CPU-decoded pixel size; queues decode when missing (visible-band path).
        /// </summary>
        internal bool TryGetDecodedSize(string mediaId, out int width, out int height)
        {
            if (TryPeekImageSize(mediaId, out width, out height))
                return true;
            if (_doc == null || string.IsNullOrWhiteSpace(mediaId))
                return false;
            lock (_loadGate)
            {
                if (!_loading.Contains(mediaId) && !_failed.Contains(mediaId))
                    QueueImageLoad(mediaId, _loadEpoch);
            }
            return false;
        }

        internal Tex2D? GetTexture(string mediaId)
        {
            if (_doc == null || string.IsNullOrWhiteSpace(mediaId))
                return null;
            if (_textures.TryGetValue(mediaId, out var existing))
                return existing;

            DecodedPixels decoded;
            lock (_loadGate)
            {
                if (!_decoded.TryGetValue(mediaId, out decoded))
                {
                    if (!_loading.Contains(mediaId) && !_failed.Contains(mediaId))
                        QueueImageLoad(mediaId, _loadEpoch);
                    return null;
                }
                _decoded.Remove(mediaId);
            }

            try
            {
                var tex = Tex2D.CreateUiIcon(decoded.Width, decoded.Height, decoded.Data);
                tex.Path = _doc.FindMedia(mediaId)?.Name ?? mediaId;
                _textures[mediaId] = tex;
                return tex;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[PageView] Failed to upload media '{mediaId}': {ex.Message}");
                lock (_loadGate)
                    _failed.Add(mediaId);
                return null;
            }
        }

        internal void Navigate(string href) => OnNavigate?.Invoke(href);

        /// <summary>
        /// Decode/upload images that intersect the keep band; free GPU + CPU media outside it.
        /// </summary>
        private void SyncVisibleMediaBand()
        {
            if (_doc == null)
                return;

            _flow.GetContentViewport(MediaKeepScreens, out float keepTop, out float keepBottom);
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool relayout = false;

            foreach (var block in _flow.Blocks)
            {
                if (block is not ImageView image)
                    continue;
                string mediaId = image.MediaId;
                if (string.IsNullOrWhiteSpace(mediaId))
                    continue;
                if (!IntersectsBand(block.Position.Y, block.Size.Y, keepTop, keepBottom))
                    continue;

                keep.Add(mediaId);
                if (TryGetDecodedSize(mediaId, out int dw, out int dh) && image.LayoutSizeOutOfDate(dw, dh))
                    relayout = true;
                // Upload when decode finished so the next draw has a texture.
                GetTexture(mediaId);
            }

            EvictMediaOutside(keep);

            if (relayout)
            {
                _flow.InvalidateLayout();
                _flow.Layout(Math.Max(0, _scroller.ContentViewportWidth));
                _scroller.UpdateLayout();
            }
        }

        private void EvictMediaOutside(HashSet<string> keep)
        {
            List<string>? dropTex = null;
            List<string>? dropDecoded = null;

            foreach (var key in _textures.Keys)
            {
                if (keep.Contains(key))
                    continue;
                dropTex ??= new List<string>();
                dropTex.Add(key);
            }

            lock (_loadGate)
            {
                foreach (var key in _decoded.Keys)
                {
                    if (keep.Contains(key))
                        continue;
                    dropDecoded ??= new List<string>();
                    dropDecoded.Add(key);
                }
                if (dropDecoded != null)
                {
                    foreach (var key in dropDecoded)
                        _decoded.Remove(key);
                }
            }

            if (dropTex == null || dropTex.Count == 0)
                return;

            var dying = new List<Tex2D>(dropTex.Count);
            foreach (var key in dropTex)
            {
                if (_textures.Remove(key, out var tex))
                    dying.Add(tex);
            }

            WaitGpuIdle();
            foreach (var tex in dying)
            {
                try { tex.Dispose(); }
                catch (Exception ex) { Console.WriteLine($"[PageView] Texture dispose: {ex.Message}"); }
            }
        }

        private void QueueImageLoad(string mediaId, int epoch)
        {
            lock (_loadGate)
            {
                if (_textures.ContainsKey(mediaId) || _decoded.ContainsKey(mediaId)
                    || _loading.Contains(mediaId) || _failed.Contains(mediaId))
                    return;
                _loading.Add(mediaId);
            }

            var doc = _doc;
            if (doc == null)
                return;

            Task.Run(() =>
            {
                try
                {
                    byte[]? data = doc.LoadMediaBytes(mediaId);
                    if (data == null || data.Length == 0)
                        throw new InvalidOperationException("empty media");

                    using var ms = new System.IO.MemoryStream(data);
                    var image = ImageResult.FromStream(ms, ColorComponents.RedGreenBlueAlpha);
                    var decoded = new DecodedPixels(image.Width, image.Height, image.Data);

                    lock (_loadGate)
                    {
                        _loading.Remove(mediaId);
                        if (epoch != _loadEpoch)
                            return;
                        _decoded[mediaId] = decoded;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[PageView] Failed to decode media '{mediaId}': {ex.Message}");
                    lock (_loadGate)
                    {
                        _loading.Remove(mediaId);
                        if (epoch == _loadEpoch)
                            _failed.Add(mediaId);
                    }
                }
            });
        }

        private void RetireGpuTextures()
        {
            Interlocked.Increment(ref _loadEpoch);
            lock (_loadGate)
            {
                _decoded.Clear();
                _loading.Clear();
                _failed.Clear();
            }

            if (_textures.Count == 0)
                return;

            var dying = new List<Tex2D>(_textures.Values);
            _textures.Clear();
            WaitGpuIdle();
            foreach (var tex in dying)
            {
                try { tex.Dispose(); }
                catch (Exception ex) { Console.WriteLine($"[PageView] Texture dispose: {ex.Message}"); }
            }
        }

        private static bool IntersectsBand(float y, float height, float bandTop, float bandBottom)
            => y + height >= bandTop && y <= bandBottom;

        private static void WaitGpuIdle()
        {
            try
            {
                if (Virtual3D.Graphics.Graphics.IsInitialized)
                    Virtual3D.Graphics.Graphics.API.WaitIdle();
                else
                    Virtual3D.Vulkan.VulkanEngine.Context?.SafeDeviceWaitIdle();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[PageView] GPU wait before texture free: {ex.Message}");
            }
        }

        private readonly struct DecodedPixels
        {
            public DecodedPixels(int width, int height, byte[] data)
            {
                Width = width;
                Height = height;
                Data = data;
            }

            public int Width { get; }
            public int Height { get; }
            public byte[] Data { get; }
        }

        private sealed class DocumentFlow : UIControl
        {
            private readonly PageView _owner;
            private readonly List<BlockView> _blocks = new();
            private float _laidOutWidth = -1f;
            private bool _layoutDirty = true;

            public IReadOnlyList<BlockView> Blocks => _blocks;

            public DocumentFlow(PageView owner)
            {
                _owner = owner;
                AcceptsChildren = true;
            }

            public void ClearBlocks()
            {
                _blocks.Clear();
                _layoutDirty = true;
                _laidOutWidth = -1f;
                var snapshot = new List<UIControl>();
                foreach (var child in Children)
                    snapshot.Add(child);
                foreach (var child in snapshot)
                    RemoveChild(child);
            }

            public void InvalidateLayout() => _layoutDirty = true;

            public void Build(MX document, MxPage page)
            {
                ClearBlocks();
                foreach (var block in page.Blocks)
                {
                    var view = CreateView(document, block);
                    if (view == null)
                        continue;
                    view.BlockId = block.Id;
                    _blocks.Add(view);
                    AddChild(view);
                }
            }

            public void Layout(float width)
            {
                if (!_layoutDirty && Math.Abs(width - _laidOutWidth) < 0.5f)
                    return;

                float inner = Math.Max(0, width - Pad * 2f);
                float y = Pad;
                foreach (var block in _blocks)
                {
                    block.Position = new Vector2(Pad, y);
                    float h = block.MeasureHeight(inner);
                    block.Size = new Vector2(inner, h);
                    y += h + block.GapAfter;
                }
                Size = new Vector2(width, Math.Max(y + Pad, 1f));
                _laidOutWidth = width;
                _layoutDirty = false;
            }

            public float FindBlockY(string? id)
            {
                if (string.IsNullOrWhiteSpace(id))
                    return -1f;
                foreach (var block in _blocks)
                {
                    if (string.Equals(block.BlockId, id, StringComparison.OrdinalIgnoreCase))
                        return block.Position.Y;
                }
                return -1f;
            }

            /// <summary>
            /// Content-space Y range currently covering the scroll viewport (+ overscan screens).
            /// </summary>
            public void GetContentViewport(float overscanScreens, out float viewTop, out float viewBottom)
            {
                float viewH = Math.Max(1f, _owner._scroller.Size.Y);
                float scrollTop = -Position.Y;
                float pad = viewH * Math.Max(0f, overscanScreens);
                viewTop = scrollTop - pad;
                viewBottom = scrollTop + viewH + pad;
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                if (BackgroundColor.W > 0)
                    renderer.DrawRect(Vector2.Zero, Size, BackgroundColor, null);

                GetContentViewport(DrawOverscanScreens, out float viewTop, out float viewBottom);
                for (int i = 0; i < _blocks.Count; i++)
                {
                    var block = _blocks[i];
                    if (!block.IsVisible)
                        continue;
                    if (!IntersectsBand(block.Position.Y, block.Size.Y, viewTop, viewBottom))
                        continue;
                    block.Render(renderer, font);
                }
            }

            public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
            {
                // Huge pages (Updates Info) have thousands of blocks — only tick the keep band.
                GetContentViewport(MediaKeepScreens, out float viewTop, out float viewBottom);
                for (int i = 0; i < _blocks.Count; i++)
                {
                    var block = _blocks[i];
                    if (!block.IsVisible)
                        continue;
                    if (!IntersectsBand(block.Position.Y, block.Size.Y, viewTop, viewBottom))
                        continue;
                    block.OnUpdate(args);
                }
            }

            private BlockView? CreateView(MX document, MxBlock block) => block switch
            {
                MxHeadingBlock heading => new HeadingView(heading),
                MxParagraphBlock para => new ParagraphView(para, _owner),
                MxTableBlock table => new TableView(table),
                MxImageBlock image => new ImageView(image, _owner),
                MxLinkBlock link => new LinkView(link, _owner),
                MxListBlock list => new DocListView(list, _owner),
                MxQuoteBlock quote => new QuoteView(quote),
                MxCalloutBlock callout => new CalloutView(callout),
                MxCodeBlock code => new CodeView(code),
                MxRuleBlock => new RuleView(),
                _ => new ParagraphView(new MxParagraphBlock { Text = $"[Unsupported block '{block.Type}']" }, _owner)
            };
        }

        private abstract class BlockView : UIControl
        {
            public string? BlockId { get; set; }
            public virtual float GapAfter => 12f;
            public abstract float MeasureHeight(float width);

            public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
            {
                ApplyDocTheme(GameUI.CurrentTheme);
                base.OnUpdate(args);
            }

            protected virtual void ApplyDocTheme(UITheme theme) { }
        }

        private sealed class HeadingView : BlockView
        {
            private readonly int _level;
            private readonly ICleverText _label;

            public HeadingView(MxHeadingBlock block)
            {
                AcceptsChildren = true;
                _level = Math.Clamp(block.Level, 1, 6);
                _label = new ICleverText
                {
                    Text = block.Text,
                    TextScale = _level switch { 1 => 1.35f, 2 => 1.12f, 3 => 0.98f, _ => 0.90f },
                    LineSpacing = 4f,
                    VerticalAlignment = VAlignment.Top
                };
                AddChild(_label);
            }

            protected override void ApplyDocTheme(UITheme theme)
            {
                _label.TextColor = theme.DocTextColor;
            }

            public override float GapAfter => _level <= 2 ? 14f : _level == 3 ? 10f : 6f;

            public override float MeasureHeight(float width)
            {
                _label.Position = Vector2.Zero;
                _label.Size = new Vector2(width, 8);
                float h = Math.Max(20f, _label.GetContentHeight());
                _label.Size = new Vector2(width, h);
                return h;
            }
        }

        private sealed class ParagraphView : BlockView
        {
            private readonly ICleverText? _plain;
            private readonly InlineView? _rich;

            public ParagraphView(MxParagraphBlock block, PageView owner)
            {
                AcceptsChildren = true;
                if (block.Inlines.Count > 0)
                {
                    _rich = new InlineView(block.Inlines, owner);
                    AddChild(_rich);
                }
                else
                {
                    _plain = new ICleverText
                    {
                        Text = block.Text,
                        TextScale = 0.88f,
                        VerticalAlignment = VAlignment.Top
                    };
                    AddChild(_plain);
                }
            }

            protected override void ApplyDocTheme(UITheme theme)
            {
                if (_plain != null)
                    _plain.TextColor = theme.DocTextColor;
            }

            public override float MeasureHeight(float width)
            {
                if (_rich != null)
                {
                    _rich.Position = Vector2.Zero;
                    float h = _rich.MeasureHeight(width);
                    _rich.Size = new Vector2(width, h);
                    return h;
                }

                _plain!.Position = Vector2.Zero;
                _plain.Size = new Vector2(width, 8);
                float ph = Math.Max(18f, _plain.GetContentHeight());
                _plain.Size = new Vector2(width, ph);
                return ph;
            }
        }

        private sealed class InlineView : UIControl
        {
            private readonly List<MxInline> _inlines;
            private readonly PageView _owner;
            private readonly List<(Vector4 Rect, string Href)> _hits = new();
            private float _lastWidth;
            private float _measuredHeight = 20f;

            public InlineView(List<MxInline> inlines, PageView owner)
            {
                _inlines = inlines;
                _owner = owner;
                CursorKind = UICursorKind.Hand;
            }

            public float MeasureHeight(float width)
            {
                _lastWidth = width;
                var font = GameUI.CurrentFont;
                if (font == null)
                    return 20f;
                const float scale = 0.88f;
                float lineH = font.Height * scale + 2f;
                float x = 0, y = 0;
                int lines = 1;
                foreach (var span in _inlines)
                {
                    foreach (string word in SplitWords(span.Text))
                    {
                        float w = font.MeasureString(word, scale).X;
                        if (x > 0 && x + w > width)
                        {
                            x = 0;
                            y += lineH;
                            lines++;
                        }
                        x += w;
                    }
                }
                _measuredHeight = Math.Max(lineH, lines * lineH);
                return _measuredHeight;
            }

            public override void OnMouseDown(MouseButton button)
            {
                base.OnMouseDown(button);
                if (button != MouseButton.Left)
                    return;
                foreach (var hit in _hits)
                {
                    if (LocalMouseHit.X >= hit.Rect.X && LocalMouseHit.X <= hit.Rect.X + hit.Rect.Z
                        && LocalMouseHit.Y >= hit.Rect.Y && LocalMouseHit.Y <= hit.Rect.Y + hit.Rect.W)
                    {
                        _owner.Navigate(hit.Href);
                        return;
                    }
                }
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                _hits.Clear();
                font ??= GameUI.CurrentFont;
                if (font == null)
                    return;

                const float scale = 0.88f;
                float lineH = font.Height * scale + 2f;
                float x = 0, y = font.Ascent * scale;
                float width = Size.X > 0 ? Size.X : _lastWidth;

                foreach (var span in _inlines)
                {
                    var theme = GameUI.CurrentTheme;
                    Vector4 color = theme.DocLinkColor;
                    if (string.IsNullOrEmpty(span.Link))
                    {
                        if (span.Code)
                            color = theme.DocCodeTextColor;
                        else
                            color = string.IsNullOrWhiteSpace(span.Color) ? theme.DocTextColor : ParseColor(span.Color);
                    }
                    if (span.Bold)
                        color = new Vector4(color.X, color.Y, color.Z, 1f);

                    foreach (string word in SplitWords(span.Text))
                    {
                        float w = font.MeasureString(word, scale).X;
                        if (x > 0 && x + w > width)
                        {
                            x = 0;
                            y += lineH;
                        }

                        font.DrawString(renderer, word, new Vector2(x, y), scale, color);
                        if (!string.IsNullOrEmpty(span.Link))
                        {
                            renderer.DrawRect(new Vector2(x, y + 2), new Vector2(w, 1), color, null);
                            _hits.Add((new Vector4(x, y - font.Ascent * scale, w, lineH), span.Link!));
                        }
                        x += w;
                    }
                }
            }
        }

        private sealed class TableView : BlockView
        {
            private readonly MxTableBlock _table;

            public TableView(MxTableBlock table)
            {
                _table = table;
            }

            public override float MeasureHeight(float width)
            {
                int cols = ColumnCount();
                if (cols <= 0)
                    return 8f;
                var font = GameUI.CurrentFont;
                if (font == null)
                    return 24f * (1 + _table.Rows.Count);
                float colW = Math.Max(20f, width / cols - 12f);
                float h = CellHeight(font, _table.Header, cols, colW);
                foreach (var row in _table.Rows)
                    h += CellHeight(font, row, cols, colW);
                return Math.Max(h, 8f);
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                font ??= GameUI.CurrentFont;
                int cols = ColumnCount();
                if (cols <= 0 || font == null)
                    return;

                float colW = Size.X / cols;
                float innerW = Math.Max(16f, colW - 12f);
                var theme = GameUI.CurrentTheme;
                var headerBg = theme.DocTableHeaderBgColor;
                var altBg = theme.DocTableAltRowBgColor;
                var border = theme.DocTableBorderColor;

                float y = 0f;
                float headerH = CellHeight(font, _table.Header, cols, innerW);
                renderer.DrawRect(Vector2.Zero, new Vector2(Size.X, headerH), headerBg, null);
                DrawRow(renderer, font, _table.Header, cols, 0f, colW, innerW);
                y = headerH;

                for (int r = 0; r < _table.Rows.Count; r++)
                {
                    var row = _table.Rows[r];
                    float rh = CellHeight(font, row, cols, innerW);
                    if ((r % 2) == 1)
                        renderer.DrawRect(new Vector2(0, y), new Vector2(Size.X, rh), altBg, null);
                    DrawRow(renderer, font, row, cols, y, colW, innerW);
                    y += rh;
                }

                renderer.DrawRectOutline(Vector2.Zero, Size, border, 1f);
                for (int c = 1; c < cols; c++)
                    renderer.DrawRect(new Vector2(c * colW, 0), new Vector2(1, Size.Y), border, null);
            }

            private int ColumnCount()
            {
                int cols = _table.Header.Count;
                foreach (var row in _table.Rows)
                    cols = Math.Max(cols, row.Count);
                return cols;
            }

            private static float CellHeight(Font font, IReadOnlyList<string> cells, int cols, float innerW)
            {
                const float scale = 0.72f;
                float lineH = font.Height * scale + 2f;
                int maxLines = 1;
                for (int c = 0; c < cols; c++)
                {
                    string text = c < cells.Count ? cells[c] : "";
                    maxLines = Math.Max(maxLines, Math.Max(1, WrapLines(font, text, scale, innerW).Count));
                }
                return Math.Max(22f, maxLines * lineH + 10f);
            }

            private static void DrawRow(Draw2D renderer, Font font, IReadOnlyList<string> cells, int cols, float y, float colW, float innerW)
            {
                const float scale = 0.72f;
                float lineH = font.Height * scale + 2f;
                for (int c = 0; c < cols; c++)
                {
                    string text = c < cells.Count ? cells[c] : "";
                    var lines = WrapLines(font, text, scale, innerW);
                    float x = c * colW + 6f;
                    float ty = y + font.Ascent * scale + 5f;
                    foreach (string line in lines)
                    {
                        font.DrawString(renderer, line, new Vector2(x, ty), scale, GameUI.CurrentTheme.DocTableTextColor);
                        ty += lineH;
                    }
                }
            }
        }

        private sealed class ImageView : BlockView
        {
            private readonly MxImageBlock _block;
            private readonly IImage _image;
            private readonly ILabel _caption;
            private readonly PageView _owner;
            private int _layoutPixelW;
            private int _layoutPixelH;

            public string MediaId => _block.Media ?? "";

            public ImageView(MxImageBlock block, PageView owner)
            {
                _block = block;
                _owner = owner;
                AcceptsChildren = true;
                _image = new IImage { KeepAspectRatio = true, ShowBorder = true };
                _caption = new ILabel(block.Caption ?? block.Alt ?? "")
                {
                    Muted = true,
                    VerticalCenter = false,
                    TextScale = 0.75f
                };
                AddChild(_image);
                AddChild(_caption);
            }

            /// <summary>True when decoded pixels differ from the size used in the last MeasureHeight.</summary>
            public bool LayoutSizeOutOfDate(int pixelW, int pixelH)
                => pixelW > 0 && pixelH > 0 && (_layoutPixelW != pixelW || _layoutPixelH != pixelH);

            protected override void ApplyDocTheme(UITheme theme)
            {
                _caption.TextColor = theme.DocMutedTextColor;
                _caption.Muted = false;
            }

            public override float MeasureHeight(float width)
            {
                // Prefer known pixel size for layout; never queue decode or GPU upload here
                // (full-page layout would otherwise pull every image on open).
                float maxW = _block.MaxWidth > 0 ? Math.Min(width, _block.MaxWidth) : Math.Min(width, 520f);
                float imgH = 140f;

                if (_owner.TryPeekImageSize(_block.Media ?? "", out int pw, out int ph) && pw > 0 && ph > 0)
                {
                    _layoutPixelW = pw;
                    _layoutPixelH = ph;
                    imgH = maxW * (ph / (float)pw);
                    _image.Size = new Vector2(maxW, imgH);
                    if (_owner._textures.TryGetValue(_block.Media ?? "", out var tex))
                    {
                        _image.Image = tex;
                        _image.IsVisible = true;
                    }
                    else
                    {
                        _image.Image = null;
                        _image.IsVisible = false;
                    }
                }
                else
                {
                    _layoutPixelW = 0;
                    _layoutPixelH = 0;
                    _image.Size = new Vector2(maxW, imgH);
                    _image.Image = null;
                    _image.IsVisible = false;
                }

                _image.Position = Vector2.Zero;
                float capH = string.IsNullOrWhiteSpace(_caption.Text) ? 0f : 22f;
                _caption.Position = new Vector2(0, imgH + 4);
                _caption.Size = new Vector2(width, capH);
                return imgH + capH + 4;
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                var tex = _owner.GetTexture(_block.Media ?? "");
                if (tex != null)
                {
                    _image.Image = tex;
                    _image.IsVisible = true;
                }

                if (_image.Image == null)
                {
                    var theme = GameUI.CurrentTheme;
                    Vector4 bg = theme.DocImagePlaceholderBgColor;
                    Vector4 border = theme.DocBorderColor;
                    renderer.DrawRoundedRect(_image.Position, _image.Size, bg, 6f);
                    renderer.DrawRoundedRectOutline(_image.Position, _image.Size, border, 6f, 1f);
                    font ??= GameUI.CurrentFont;
                    string label = _owner.IsImageLoading(_block.Media ?? "") ? "Image Loading" : "Image unavailable";
                    if (font != null)
                    {
                        const float scale = 0.82f;
                        var size = font.MeasureString(label, scale);
                        var pos = _image.Position + new Vector2(
                            MathF.Max(8f, (_image.Size.X - size.X) * 0.5f),
                            _image.Size.Y * 0.5f + font.Ascent * scale * 0.15f);
                        font.DrawString(renderer, label, pos, scale, theme.DocMutedTextColor);
                    }
                }

                base.OnRender(renderer, font);
            }
        }

        private sealed class LinkView : BlockView
        {
            private readonly string _href;
            private readonly PageView _owner;
            private readonly ICleverText _label;

            public LinkView(MxLinkBlock block, PageView owner)
            {
                _href = block.Href;
                _owner = owner;
                AcceptsChildren = true;
                CursorKind = UICursorKind.Hand;
                _label = new ICleverText
                {
                    Text = block.Text,
                    TextScale = 0.90f,
                    TextColor = LinkColor,
                    VerticalAlignment = VAlignment.Top,
                    CursorKind = UICursorKind.Hand
                };
                _label.OnClick = () => _owner.Navigate(_href);
                AddChild(_label);
            }

            protected override void ApplyDocTheme(UITheme theme)
            {
                _label.TextColor = theme.DocLinkColor;
            }

            public override float MeasureHeight(float width)
            {
                _label.Position = Vector2.Zero;
                _label.Size = new Vector2(width, 8);
                float h = Math.Max(22f, _label.GetContentHeight());
                _label.Size = new Vector2(width, h);
                return h;
            }
        }

        private sealed class DocListView : BlockView
        {
            private readonly MxListBlock _block;
            private readonly PageView _owner;
            private readonly List<(Vector4 Rect, string Href)> _hits = new();

            public DocListView(MxListBlock block, PageView owner)
            {
                _block = block;
                _owner = owner;
            }

            public override float MeasureHeight(float width)
            {
                var font = GameUI.CurrentFont;
                if (font == null)
                    return Math.Max(20f, CountItems(_block.Items) * 22f);
                const float scale = 0.82f;
                float lineH = font.Height * scale + 4f;
                float y = 0f;
                MeasureItems(font, _block.Items, 0, width, scale, lineH, ref y);
                return Math.Max(20f, y);
            }

            public override void OnMouseDown(MouseButton button)
            {
                base.OnMouseDown(button);
                if (button != MouseButton.Left)
                    return;
                foreach (var hit in _hits)
                {
                    if (LocalMouseHit.X >= hit.Rect.X && LocalMouseHit.X <= hit.Rect.X + hit.Rect.Z
                        && LocalMouseHit.Y >= hit.Rect.Y && LocalMouseHit.Y <= hit.Rect.Y + hit.Rect.W)
                    {
                        _owner.Navigate(hit.Href);
                        return;
                    }
                }
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                _hits.Clear();
                font ??= GameUI.CurrentFont;
                if (font == null)
                    return;
                const float scale = 0.82f;
                float y = font.Ascent * scale;
                int n = 1;
                DrawItems(renderer, font, _block.Items, 0, ref n, ref y, scale);
            }

            private void DrawItems(Draw2D renderer, Font font, List<MxListItem> items, int depth, ref int n, ref float y, float scale)
            {
                float lineH = font.Height * scale + 4f;
                float textW = Math.Max(40f, Size.X - depth * 16f - 28f);
                foreach (var item in items)
                {
                    float x = depth * 16f;
                    string bullet = _block.Ordered ? $"{n}." : "•";
                    n++;
                    var lines = WrapLines(font, item.Text ?? "", scale, textW);
                    if (lines.Count == 0)
                        lines.Add("");
                    var theme = GameUI.CurrentTheme;
                    font.DrawString(renderer, bullet, new Vector2(x, y), scale, theme.DocListBulletColor);
                    Vector4 color = string.IsNullOrEmpty(item.Link) ? theme.DocTextColor : theme.DocLinkColor;
                    float textX = x + 22f;
                    float lineY = y;
                    foreach (string line in lines)
                    {
                        font.DrawString(renderer, line, new Vector2(textX, lineY), scale, color);
                        if (!string.IsNullOrEmpty(item.Link))
                            renderer.DrawRect(new Vector2(textX, lineY + 2), new Vector2(font.MeasureString(line, scale).X, 1), color, null);
                        lineY += lineH;
                    }
                    if (!string.IsNullOrEmpty(item.Link))
                        _hits.Add((new Vector4(x, y - font.Ascent * scale, Size.X, lines.Count * lineH), item.Link!));
                    y = lineY + 6f;
                    if (item.Children.Count > 0)
                        DrawItems(renderer, font, item.Children, depth + 1, ref n, ref y, scale);
                }
            }

            private static void MeasureItems(Font font, List<MxListItem> items, int depth, float width, float scale, float lineH, ref float y)
            {
                float textW = Math.Max(40f, width - depth * 16f - 28f);
                foreach (var item in items)
                {
                    int lines = Math.Max(1, WrapLines(font, item.Text ?? "", scale, textW).Count);
                    y += lines * lineH + 6f;
                    if (item.Children.Count > 0)
                        MeasureItems(font, item.Children, depth + 1, width, scale, lineH, ref y);
                }
            }

            private static int CountItems(List<MxListItem> items)
            {
                int n = 0;
                foreach (var item in items)
                    n += 1 + CountItems(item.Children);
                return n;
            }
        }

        private sealed class QuoteView : BlockView
        {
            private readonly ICleverText _text;

            public QuoteView(MxQuoteBlock block)
            {
                AcceptsChildren = true;
                _text = new ICleverText
                {
                    Text = block.Text,
                    TextScale = 0.88f,
                    PaddingLeft = 16,
                    VerticalAlignment = VAlignment.Top
                };
                AddChild(_text);
            }

            protected override void ApplyDocTheme(UITheme theme)
            {
                _text.TextColor = theme.DocQuoteTextColor;
            }

            public override float MeasureHeight(float width)
            {
                _text.Position = Vector2.Zero;
                _text.Size = new Vector2(width, 8);
                float h = Math.Max(28f, _text.GetContentHeight());
                _text.Size = new Vector2(width, h);
                return h;
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                var theme = GameUI.CurrentTheme;
                renderer.DrawRect(Vector2.Zero, new Vector2(3, Size.Y), theme.DocQuoteBarColor, null);
                renderer.DrawRect(new Vector2(3, 0), new Vector2(Size.X - 3, Size.Y), theme.DocQuoteBgColor, null);
                base.OnRender(renderer, font);
            }
        }

        private sealed class CalloutView : BlockView
        {
            private readonly MxCalloutBlock _block;
            private readonly ICleverText _text;

            public CalloutView(MxCalloutBlock block)
            {
                _block = block;
                AcceptsChildren = true;
                _text = new ICleverText
                {
                    Text = block.Text,
                    TextScale = 0.88f,
                    PaddingLeft = 12,
                    PaddingTop = 8,
                    PaddingRight = 12,
                    PaddingBottom = 8,
                    VerticalAlignment = VAlignment.Top
                };
                AddChild(_text);
            }

            protected override void ApplyDocTheme(UITheme theme)
            {
                _text.TextColor = theme.DocCalloutTextColor;
            }

            public override float MeasureHeight(float width)
            {
                _text.Position = Vector2.Zero;
                _text.Size = new Vector2(width, 8);
                float h = Math.Max(36f, _text.GetContentHeight());
                _text.Size = new Vector2(width, h);
                return h;
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                var theme = GameUI.CurrentTheme;
                Vector4 bg = _block.Kind.ToLowerInvariant() switch
                {
                    "warning" or "error" => theme.DocCalloutWarningBgColor,
                    "success" => theme.DocCalloutSuccessBgColor,
                    _ => theme.DocCalloutInfoBgColor
                };
                renderer.DrawRoundedRect(Vector2.Zero, Size, bg, 6f);
                base.OnRender(renderer, font);
            }
        }

        private sealed class CodeView : BlockView
        {
            private readonly ICleverText _text;

            public CodeView(MxCodeBlock block)
            {
                AcceptsChildren = true;
                _text = new ICleverText
                {
                    Text = block.Text,
                    TextScale = 0.80f,
                    PaddingLeft = 10,
                    PaddingTop = 8,
                    PaddingRight = 10,
                    PaddingBottom = 8,
                    VerticalAlignment = VAlignment.Top
                };
                AddChild(_text);
            }

            protected override void ApplyDocTheme(UITheme theme)
            {
                _text.TextColor = theme.DocCodeTextColor;
            }

            public override float MeasureHeight(float width)
            {
                _text.Position = Vector2.Zero;
                _text.Size = new Vector2(width, 8);
                float h = Math.Max(32f, _text.GetContentHeight());
                _text.Size = new Vector2(width, h);
                return h;
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                renderer.DrawRoundedRect(Vector2.Zero, Size, GameUI.CurrentTheme.DocCodeBgColor, 4f);
                base.OnRender(renderer, font);
            }
        }

        private sealed class RuleView : BlockView
        {
            public override float MeasureHeight(float width) => 12f;

            public override void OnRender(Draw2D renderer, Font? font)
            {
                renderer.DrawRect(new Vector2(0, Size.Y * 0.5f), new Vector2(Size.X, 1), GameUI.CurrentTheme.DocRuleColor, null);
            }
        }

        private static List<string> WrapLines(Font font, string text, float scale, float maxW)
        {
            var lines = new List<string>();
            if (string.IsNullOrEmpty(text))
            {
                lines.Add("");
                return lines;
            }

            var current = new System.Text.StringBuilder();
            foreach (string word in SplitWords(text))
            {
                string trial = current.Length == 0 ? word.TrimStart() : current.ToString() + word;
                if (current.Length > 0 && font.MeasureString(trial, scale).X > maxW)
                {
                    lines.Add(current.ToString());
                    current.Clear();
                    current.Append(word.TrimStart());
                }
                else
                {
                    if (current.Length == 0)
                        current.Append(word.TrimStart());
                    else
                        current.Append(word);
                }
            }
            if (current.Length > 0)
                lines.Add(current.ToString());
            if (lines.Count == 0)
                lines.Add(text);
            return lines;
        }

        private static IEnumerable<string> SplitWords(string text)
        {
            if (string.IsNullOrEmpty(text))
                yield break;
            int i = 0;
            while (i < text.Length)
            {
                int start = i;
                if (char.IsWhiteSpace(text[i]))
                {
                    while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
                    yield return text.Substring(start, i - start);
                }
                else
                {
                    while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
                    yield return text.Substring(start, i - start);
                }
            }
        }

        private static Vector4 ParseColor(string hex)
        {
            string h = hex.Trim().TrimStart('#');
            if (h.Length >= 6
                && byte.TryParse(h.AsSpan(0, 2), System.Globalization.NumberStyles.HexNumber, null, out byte r)
                && byte.TryParse(h.AsSpan(2, 2), System.Globalization.NumberStyles.HexNumber, null, out byte g)
                && byte.TryParse(h.AsSpan(4, 2), System.Globalization.NumberStyles.HexNumber, null, out byte b))
            {
                return new Vector4(r / 255f, g / 255f, b / 255f, 1f);
            }
            return GameUI.CurrentTheme.DocTextColor;
        }
    }
}
