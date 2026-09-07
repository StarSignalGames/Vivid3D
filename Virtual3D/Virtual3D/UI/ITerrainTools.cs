using Virtual3D.UI;
using Virtual3D.Draw;
using Virtual3D.World;
using VirtualEditor.Localization;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System;
using System.IO;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.UI
{
    /// <summary>Terrain editing panel — layout and styling match <see cref="IPropertiesEditor"/>.</summary>
    public class ITerrainTools : IWindow
    {
        // ---- Singleton -------------------------------------------------------
        private static ITerrainTools? _instance;

        /// <summary>
        /// Returns the single <see cref="ITerrainTools"/> instance, creating it if needed.
        /// Always use this instead of <c>new ITerrainTools()</c>.
        /// </summary>
        public static ITerrainTools GetOrCreate()
        {
            if (_instance == null)
                _instance = new ITerrainTools();
            return _instance;
        }

        // ---- Implementation --------------------------------------------------
        private readonly TerrainToolsPanel _panel;

        private ITerrainTools()
        {
            Title = Loc.T("Terrain Tools");
            Size = new Vector2(320, 520);
            ShowCloseButton = true;
            IsResizable = true;
            EnableScrollbar = false;
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.15f, 1f);

            _panel = new TerrainToolsPanel();
            AddChild(_panel);
        }

        public void RefreshLayers() => _panel.RefreshLayers();

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);

            float offset = GetContentOffset();
            float availW = Math.Max(0, Size.X - 2);
            float availH = Math.Max(0, Size.Y - offset - FooterHeight);
            if (availW <= 0 || availH <= 0) return;

            if (Math.Abs(_panel.Size.X - availW) > 0.5f || Math.Abs(_panel.Size.Y - availH) > 0.5f)
                _panel.Size = new Vector2(availW, availH);
        }
    }

    // ==========================================================================
    // Main panel
    // ==========================================================================

    internal class TerrainToolsPanel : UIControl
    {
        private const float LabelWidth = 120f;
        private const float RowHeight = 24f;
        private const float AssetRowHeight = 74f;
        private const float HeaderHeight = 28f;
        private const float RadiusMin = 0.1f;
        private const float RadiusMax = 8f;
        private const float UvScaleMin = 0.5f;
        private const float UvScaleMax = 256f;

        private IScrollContainer _scroller;
        private IVBox _content;
        private EnumSelector _editModeSelector;
        private ISlider _radiusSlider;
        private ISlider _strengthSlider;
        private ISlider _uvScaleSlider;
        private LayerDropdownButton _paintLayerDropdown;
        private UIControl? _paintLayerRow;
        private Action<int>? _onPaintLayerChanged;
        private int _lastSyncedPaintLayer = -1;
        private TerrainEditMode _lastBrushMode = EditorGlobals.TerrainBrushMode;
        private readonly TerrainLayerSection[] _layers = new TerrainLayerSection[TerrainData.MaxLayers];
        private readonly System.Collections.Generic.List<UIControl> _propRows = new();
        private readonly System.Collections.Generic.List<TerrainCategoryHeader> _categoryHeaders = new();
        private float _layoutWidth;

        public TerrainToolsPanel()
        {
            _onPaintLayerChanged = SetPaintLayer;
            CanBeEdited = true;
            AcceptsChildren = true;

            _scroller = new IScrollContainer { AllowScrolling = true, Position = Vector2.Zero };
            _content = new IVBox { Padding = new Vector4(5, 5, 5, 20), Interval = 2, AutoSizeChildren = false };
            _scroller.SetContent(_content);
            AddChild(_scroller);

            BuildUI();
        }

        public override float GetContentHeight()
        {
            // Fill the window content viewport; the internal scroller handles overflow.
            return Size.Y > 0 ? Size.Y : 100f;
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            if (Size.X <= 0 || Size.Y <= 0) return;

            _scroller.Size = Size;
            float w = _scroller.ContentViewportWidth;
            RelayoutForWidth(w);

            _content.RecalculateLayout();
            float contentH = _content.GetContentHeight();
            if (Math.Abs(_content.Size.X - w) > 0.5f || Math.Abs(_content.Size.Y - contentH) > 0.5f)
            {
                _content.Size = new Vector2(w, contentH);
                _scroller.UpdateLayout();
            }

            for (int i = 0; i < _layers.Length; i++)
                _layers[i].SyncPaintTarget();

            SyncUvScaleSlider();
            SyncBrushModeUi();
        }

        private void RelayoutForWidth(float w)
        {
            if (w <= 0 || Math.Abs(w - _layoutWidth) < 0.5f) return;
            _layoutWidth = w;

            float valueW = w - LabelWidth - 10;
            for (int i = 0; i < _categoryHeaders.Count; i++)
                _categoryHeaders[i].Size = new Vector2(w, _categoryHeaders[i].Size.Y);

            for (int i = 0; i < _propRows.Count; i++)
            {
                var row = _propRows[i];
                row.Size = new Vector2(w, row.Size.Y);
                if (row.Children.Count > 0 && row.Children[0] is TerrainPropRowBg bg)
                    bg.Size = row.Size;
            }

            if (_editModeSelector != null)
                _editModeSelector.Size = new Vector2(valueW, _editModeSelector.Size.Y);
            if (_paintLayerDropdown != null)
                _paintLayerDropdown.Size = new Vector2(valueW, _paintLayerDropdown.Size.Y);
            if (_radiusSlider != null)
                _radiusSlider.Size = new Vector2(valueW, _radiusSlider.Size.Y);
            if (_strengthSlider != null)
                _strengthSlider.Size = new Vector2(valueW, _strengthSlider.Size.Y);
            if (_uvScaleSlider != null)
                _uvScaleSlider.Size = new Vector2(valueW, _uvScaleSlider.Size.Y);

            for (int i = 0; i < _layers.Length; i++)
                _layers[i].SetLayoutWidth(w);
        }

        public void RefreshLayers()
        {
            var terrain = EditorGlobals.ActiveTerrain;
            for (int i = 0; i < TerrainData.MaxLayers; i++)
                _layers[i].Refresh(terrain);
            SyncUvScaleSlider(force: true);
        }

        private void BuildUI()
        {
            float w = 310f;
            _layoutWidth = w;

            AddCategoryHeader(Loc.T("Brush"), w);
            AddEditModeRow(w);
            AddPaintLayerRow(w);
            AddRadiusRow(w);
            AddStrengthRow(w);
            AddUvScaleRow(w);

            AddCategoryHeader(Loc.T("Layers"), w);
            for (int i = 0; i < TerrainData.MaxLayers; i++)
            {
                var section = new TerrainLayerSection(i, w, LabelWidth, AssetRowHeight, HeaderHeight, _onPaintLayerChanged);
                _layers[i] = section;
                _content.AddChild(section);
            }
        }

        private void AddCategoryHeader(string title, float width)
        {
            if (_content.Children.Count > 0)
                _content.AddChild(new UIControl { Size = new Vector2(width, 4), CanFocus = false, IsEnabled = false });

            var header = new TerrainCategoryHeader
            {
                Title = title,
                Size = new Vector2(width, HeaderHeight)
            };
            _categoryHeaders.Add(header);
            _content.AddChild(header);
        }

        private void AddEditModeRow(float width)
        {
            var row = MakeRow(width, RowHeight, out var bg);
            var label = MakeLabel(Loc.T("Edit Mode"), 15, (RowHeight - 18) / 2f);
            row.AddChild(label);

            _editModeSelector = new EnumSelector(typeof(TerrainEditMode))
            {
                ShowTypePrefix = false,
                SelectedValue = EditorGlobals.TerrainBrushMode,
                Size = new Vector2(width - LabelWidth - 10, 22),
                Position = new Vector2(LabelWidth + 5, 1)
            };
            _editModeSelector.OnValueChanged = val =>
            {
                if (val is TerrainEditMode mode)
                {
                    EditorGlobals.TerrainBrushMode = mode;
                    SyncBrushModeUi();
                }
            };
            row.AddChild(_editModeSelector);
            _propRows.Add(row);
            _content.AddChild(row);
        }

        private void AddPaintLayerRow(float width)
        {
            _paintLayerRow = MakeRow(width, RowHeight, out _);
            _propRows.Add(_paintLayerRow);
            _paintLayerRow.AddChild(MakeLabel(Loc.T("Paint Layer"), 15, 3));

            _paintLayerDropdown = new LayerDropdownButton
            {
                Size = new Vector2(width - LabelWidth - 10, 22),
                Position = new Vector2(LabelWidth + 5, 1)
            };
            _paintLayerDropdown.SetIndexSilent(Math.Clamp(EditorGlobals.TerrainActivePaintLayer, 0, TerrainData.MaxLayers - 1));
            _paintLayerDropdown.OnIndexSelected = layer => SetPaintLayer(layer);
            _paintLayerRow.AddChild(_paintLayerDropdown);
            _content.AddChild(_paintLayerRow);
            SyncBrushModeUi();
        }

        private void AddRadiusRow(float width)
        {
            var row = MakeRow(width, RowHeight, out _);
            row.AddChild(MakeLabel(Loc.T("Radius"), 15, 3));

            _radiusSlider = new ISlider
            {
                Value = MapToSlider(EditorGlobals.TerrainBrushRadius, RadiusMin, RadiusMax),
                Size = new Vector2(width - LabelWidth - 10, 22),
                Position = new Vector2(LabelWidth + 5, 1)
            };
            _radiusSlider.OnValueChanged = v =>
                EditorGlobals.TerrainBrushRadius = MapFromSlider(v, RadiusMin, RadiusMax);
            row.AddChild(_radiusSlider);
            _propRows.Add(row);
            _content.AddChild(row);
        }

        private TextLabel? _uvScaleLabel;

        private void AddUvScaleRow(float width)
        {
            var row = MakeRow(width, RowHeight, out _);
            _uvScaleLabel = MakeLabel(Loc.T("UV Scale (L0)"), 15, 3);
            row.AddChild(_uvScaleLabel);

            _uvScaleSlider = new ISlider
            {
                Value = MapToSlider(GetActiveLayerTileScale(), UvScaleMin, UvScaleMax),
                Size = new Vector2(width - LabelWidth - 10, 22),
                Position = new Vector2(LabelWidth + 5, 1)
            };
            _uvScaleSlider.OnValueChanged = v =>
                SetActiveLayerTileScale(MapFromSlider(v, UvScaleMin, UvScaleMax));
            row.AddChild(_uvScaleSlider);
            _propRows.Add(row);
            _content.AddChild(row);
        }

        private void AddStrengthRow(float width)
        {
            var row = MakeRow(width, RowHeight, out _);
            row.AddChild(MakeLabel(Loc.T("Strength"), 15, 3));

            _strengthSlider = new ISlider
            {
                Value = EditorGlobals.TerrainBrushStrength,
                Size = new Vector2(width - LabelWidth - 10, 22),
                Position = new Vector2(LabelWidth + 5, 1)
            };
            _strengthSlider.OnValueChanged = v => EditorGlobals.TerrainBrushStrength = v;
            row.AddChild(_strengthSlider);
            _propRows.Add(row);
            _content.AddChild(row);
        }

        private static UIControl MakeRow(float width, float height, out TerrainPropRowBg bg)
        {
            var row = new UIControl { Size = new Vector2(width, height), CanBeEdited = true };
            bg = new TerrainPropRowBg { LabelWidth = LabelWidth, Size = new Vector2(width, height) };
            row.AddChild(bg);
            return row;
        }

        private static TextLabel MakeLabel(string text, float x, float y) =>
            new TextLabel
            {
                Text = text,
                Position = new Vector2(x, y),
                Size = new Vector2(LabelWidth - 15, 18),
                TextScale = 0.68f,
                TextColor = GameUI.CurrentTheme.TextColor
            };

        private static float MapToSlider(float value, float min, float max) =>
            Math.Clamp((value - min) / Math.Max(max - min, 1e-5f), 0f, 1f);

        private static float MapFromSlider(float t, float min, float max) =>
            min + Math.Clamp(t, 0f, 1f) * (max - min);

        private static float GetActiveLayerTileScale()
        {
            var terrain = EditorGlobals.ActiveTerrain;
            if (terrain == null) return 4f;
            int layer = Math.Clamp(EditorGlobals.TerrainActivePaintLayer, 0, TerrainData.MaxLayers - 1);
            return terrain.Layers[layer].TileScale;
        }

        private static void SetActiveLayerTileScale(float scale)
        {
            var terrain = EditorGlobals.ActiveTerrain;
            if (terrain == null) return;
            int layer = Math.Clamp(EditorGlobals.TerrainActivePaintLayer, 0, TerrainData.MaxLayers - 1);
            terrain.Layers[layer].TileScale = Math.Clamp(scale, UvScaleMin, UvScaleMax);
        }

        private void SetPaintLayer(int layer)
        {
            layer = Math.Clamp(layer, 0, TerrainData.MaxLayers - 1);
            EditorGlobals.TerrainActivePaintLayer = layer;

            var terrain = EditorGlobals.ActiveTerrain;
            if (terrain != null)
                terrain.Layers[layer].IsActive = true;

            if (_paintLayerDropdown != null && _paintLayerDropdown.SelectedIndex != layer)
                _paintLayerDropdown.SetIndexSilent(layer);

            _lastSyncedPaintLayer = -1;
            SyncUvScaleSlider(force: true);
        }

        private void SyncBrushModeUi()
        {
            bool paintMode = EditorGlobals.TerrainBrushMode == TerrainEditMode.Paint;
            if (_paintLayerRow != null)
            {
                _paintLayerRow.IsVisible = paintMode;
                _paintLayerRow.Size = new Vector2(_layoutWidth > 0 ? _layoutWidth : _paintLayerRow.Size.X, paintMode ? RowHeight : 0f);
            }

            if (_lastBrushMode != EditorGlobals.TerrainBrushMode)
            {
                _lastBrushMode = EditorGlobals.TerrainBrushMode;
                _content.RecalculateLayout();
            }
        }

        private void SyncUvScaleSlider(bool force = false)
        {
            if (_uvScaleSlider == null) return;

            int paintLayer = EditorGlobals.TerrainActivePaintLayer;
            if (!force && paintLayer == _lastSyncedPaintLayer) return;

            _lastSyncedPaintLayer = paintLayer;
            _uvScaleSlider.Value = MapToSlider(GetActiveLayerTileScale(), UvScaleMin, UvScaleMax);

            if (_uvScaleLabel != null)
                _uvScaleLabel.Text = Loc.Tf("UV Scale (L{0})", paintLayer);
        }
    }

    // ==========================================================================
    // Properties-editor style helpers
    // ==========================================================================

    internal class TerrainCategoryHeader : UIControl
    {
        public string Title { get; set; } = "";

        public TerrainCategoryHeader()
        {
            CanFocus = false;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            Vector4 bgTop = theme.PropHeaderNormalColor;
            Vector4 bgBottom = new Vector4(bgTop.X * 0.82f, bgTop.Y * 0.82f, bgTop.Z * 0.82f, bgTop.W);

            renderer.DrawRectGradientVertical(Vector2.Zero, Size, bgTop, bgBottom, null, BlendMode.Solid);
            renderer.DrawRect(new Vector2(0, 0), new Vector2(3, Size.Y), theme.TabActiveHeaderLineColor, null, BlendMode.Solid);
            renderer.DrawRect(new Vector2(0, Size.Y - 1), new Vector2(Size.X, 1), theme.TabBarSeparatorColor, null, BlendMode.Solid);

            if (font != null)
            {
                float textY = (Size.Y - font.Height * 0.62f) * 0.5f + font.Ascent * 0.62f;
                font.DrawString(renderer, Title.ToUpperInvariant(), new Vector2(12, textY), 0.62f, theme.PropHeaderTextColor);
            }
        }
    }

    internal class TerrainPropRowBg : UIControl
    {
        public float LabelWidth { get; set; } = 120f;
        public bool IsDragOver { get; set; }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;

            if (_isHovered)
                renderer.DrawRect(Vector2.Zero, Size, new Vector4(0.4f, 0.6f, 1f, 0.08f), null);
            if (IsDragOver)
                renderer.DrawRect(Vector2.Zero, Size, new Vector4(0.2f, 0.6f, 1f, 0.2f), null);

            renderer.DrawRect(Vector2.Zero, new Vector2(LabelWidth, Size.Y), theme.PropRowLabelBgColor, null);
            renderer.DrawRect(new Vector2(LabelWidth, 0), new Vector2(Size.X - LabelWidth, Size.Y), theme.PropRowValueBgColor, null);
            renderer.DrawRect(new Vector2(LabelWidth, 0), new Vector2(1, Size.Y), new Vector4(0, 0, 0, 0.1f), null);
            renderer.DrawRect(new Vector2(0, Size.Y - 1), new Vector2(Size.X, 1), new Vector4(0, 0, 0, 0.05f), null);
        }
    }

    // ==========================================================================
    // Collapsible layer section
    // ==========================================================================

    internal class TerrainLayerSection : UIControl
    {
        private readonly int _layerIndex;
        private float _layoutWidth;
        private readonly float _labelWidth;
        private readonly float _assetRowHeight;
        private readonly float _headerHeight;

        private bool _expanded;
        private TerrainLayerHeader _header;
        private IVBox _rows;
        private TerrainTextureSlot _albedoSlot;
        private TerrainTextureSlot _normalSlot;
        private TerrainTextureSlot _specSlot;

        public TerrainLayerSection(int layerIndex, float width, float labelWidth, float assetRowHeight, float headerHeight, Action<int>? onPaintLayerSelected)
        {
            _layerIndex = layerIndex;
            _layoutWidth = width;
            _labelWidth = labelWidth;
            _assetRowHeight = assetRowHeight;
            _headerHeight = headerHeight;
            AcceptsChildren = true;
            CanFocus = false;

            _expanded = layerIndex == 0;

            _header = new TerrainLayerHeader(layerIndex, headerHeight)
            {
                Size = new Vector2(width, headerHeight),
                IsExpanded = _expanded
            };
            _header.OnToggle = () => SetExpanded(!_expanded);
            _header.OnSelectPaintTarget = () => onPaintLayerSelected?.Invoke(_layerIndex);
            _header.OnToggleActive = () =>
            {
                var terrain = EditorGlobals.ActiveTerrain;
                if (terrain == null) return;
                var layer = terrain.Layers[_layerIndex];
                layer.IsActive = !layer.IsActive;
                _header.IsActive = layer.IsActive;
            };
            AddChild(_header);

            _rows = new IVBox { Interval = 0, AutoSizeChildren = false, IsVisible = _expanded };
            _albedoSlot = AddTextureRow(Loc.T("Albedo"), TexSlot.Albedo);
            _normalSlot = AddTextureRow(Loc.T("Normal"), TexSlot.Normal);
            _specSlot   = AddTextureRow(Loc.T("Specular"), TexSlot.Specular);
            AddChild(_rows);

            ApplyLayout();
        }

        private TerrainTextureSlot AddTextureRow(string label, TexSlot slot)
        {
            var row = new UIControl { Size = new Vector2(_layoutWidth, _assetRowHeight), CanBeEdited = true };
            var bg = new TerrainPropRowBg { LabelWidth = _labelWidth, Size = row.Size };
            row.AddChild(bg);

            row.AddChild(new TextLabel
            {
                Text = label,
                Position = new Vector2(15, (_assetRowHeight - 18) / 2f),
                Size = new Vector2(_labelWidth - 15, 18),
                TextScale = 0.68f
            });

            var preview = new TerrainTextureSlot(_layerIndex, slot)
            {
                Position = new Vector2(_labelWidth + 5, 5),
                Size = new Vector2(64, 64)
            };
            row.AddChild(preview);
            _rows.AddChild(row);
            return preview;
        }

        public void Refresh(TerrainData? terrain)
        {
            if (terrain == null) return;
            var layer = terrain.Layers[_layerIndex];
            _header.IsActive = layer.IsActive;
            SyncPaintTarget();
            _albedoSlot.SetTexture(layer.AlbedoMap);
            _normalSlot.SetTexture(layer.NormalMap);
            _specSlot.SetTexture(layer.SpecularMap);
        }

        public void SyncPaintTarget() =>
            _header.IsPaintTarget = EditorGlobals.TerrainActivePaintLayer == _layerIndex;

        public void SetLayoutWidth(float width)
        {
            if (width <= 0 || Math.Abs(width - _layoutWidth) < 0.5f) return;
            _layoutWidth = width;
            _header.Size = new Vector2(width, _headerHeight);

            var rowChildren = _rows.Children;
            for (int i = 0; i < rowChildren.Count; i++)
            {
                if (rowChildren[i] is not UIControl row) continue;
                row.Size = new Vector2(width, _assetRowHeight);
                if (row.Children.Count > 0 && row.Children[0] is TerrainPropRowBg bg)
                    bg.Size = row.Size;
            }

            ApplyLayout();
        }

        private void SetExpanded(bool expanded)
        {
            _expanded = expanded;
            _header.IsExpanded = expanded;
            _rows.IsVisible = expanded;
            ApplyLayout();
        }

        private void ApplyLayout()
        {
            _header.Position = Vector2.Zero;
            float rowsH = _expanded ? _assetRowHeight * 3 : 0f;
            _rows.Position = new Vector2(0, _headerHeight);
            _rows.Size = new Vector2(_layoutWidth, rowsH);
            Size = new Vector2(_layoutWidth, _headerHeight + rowsH);
        }
    }

    internal class TerrainLayerHeader : UIControl
    {
        private readonly int _layerIndex;
        public bool IsExpanded { get; set; }
        public bool IsActive { get; set; }
        public bool IsPaintTarget { get; set; }
        public Action? OnToggle;
        public Action? OnSelectPaintTarget;
        public Action? OnToggleActive;

        public TerrainLayerHeader(int layerIndex, float height)
        {
            _layerIndex = layerIndex;
            Size = new Vector2(100, height);
            CanBeEdited = true;
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button != MouseButton.Left) return;

            if (LocalMouseHit.X < 22f)
                OnToggle?.Invoke();
            else if (LocalMouseHit.X >= 28f && LocalMouseHit.X < 44f)
                OnToggleActive?.Invoke();
            else
                OnSelectPaintTarget?.Invoke();
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            Vector4 bg = IsPaintTarget
                ? theme.PropHeaderHoverColor
                : theme.PropHeaderNormalColor;
            Vector4 bgBottom = new Vector4(bg.X * 0.85f, bg.Y * 0.85f, bg.Z * 0.85f, bg.W);

            renderer.DrawRectGradientVertical(Vector2.Zero, Size, bg, bgBottom, null, BlendMode.Solid);
            if (IsPaintTarget)
                renderer.DrawRect(new Vector2(0, 0), new Vector2(3, Size.Y), theme.TabActiveHeaderLineColor, null, BlendMode.Solid);
            renderer.DrawRect(new Vector2(0, Size.Y - 1), new Vector2(Size.X, 1), theme.TabBarSeparatorColor, null, BlendMode.Solid);

            // Layer enabled dot (click to toggle layer visibility in blend)
            var dotCol = IsActive
                ? new Vector4(0.3f, 0.85f, 0.4f, 1f)
                : new Vector4(0.35f, 0.35f, 0.38f, 1f);
            renderer.DrawRect(new Vector2(28, Size.Y * 0.5f - 5), new Vector2(10, 10), dotCol, null);
            renderer.DrawRectOutline(new Vector2(28, Size.Y * 0.5f - 5), new Vector2(10, 10), new Vector4(0, 0, 0, 0.35f), 1f);

            if (font != null)
            {
                float cy = (Size.Y - font.Height * 0.62f) * 0.5f + font.Ascent * 0.62f;
                DrawChevron(renderer, new Vector2(11, Size.Y * 0.5f), IsExpanded, theme.PropHeaderTextColor * new Vector4(1, 1, 1, 0.75f));

                string name = _layerIndex == 0 ? Loc.Tf("Layer {0} (Base)", _layerIndex) : Loc.Tf("Layer {0}", _layerIndex);
                font.DrawString(renderer, name, new Vector2(44, cy), 0.62f, theme.PropHeaderTextColor);

                if (IsPaintTarget && EditorGlobals.TerrainBrushMode == TerrainEditMode.Paint)
                {
                    string tag = Loc.T("PAINT");
                    float tagW = font.MeasureString(tag, 0.55f).X;
                    font.DrawString(renderer, tag, new Vector2(Size.X - tagW - 8, cy), 0.55f, theme.TabActiveHeaderLineColor);
                }
            }
        }

        private static void DrawChevron(Draw2D renderer, Vector2 center, bool expanded, Vector4 color)
        {
            if (expanded)
            {
                renderer.DrawLine(center + new Vector2(-4, -2), center + new Vector2(0, 2), color, 1.5f);
                renderer.DrawLine(center + new Vector2(0, 2), center + new Vector2(4, -2), color, 1.5f);
            }
            else
            {
                renderer.DrawLine(center + new Vector2(-2, -4), center + new Vector2(2, 0), color, 1.5f);
                renderer.DrawLine(center + new Vector2(2, 0), center + new Vector2(-2, 4), color, 1.5f);
            }
        }
    }

    // ==========================================================================
    // Texture slot (asset-preview style)
    // ==========================================================================

    internal enum TexSlot { Albedo, Normal, Specular }

    internal class TerrainTextureSlot : UIControl
    {
        private readonly int _layerIndex;
        private readonly TexSlot _slot;
        private Tex2D? _texture;
        private bool _isDragOver;

        private static readonly string[] ImageExts = { ".png", ".jpg", ".jpeg", ".tga", ".bmp", ".hdr" };

        public TerrainTextureSlot(int layerIndex, TexSlot slot)
        {
            _layerIndex = layerIndex;
            _slot = slot;
            CanBeEdited = true;
        }

        public void SetTexture(Tex2D? tex) => _texture = tex;

        public override void OnDragEnter(object data)
        {
            base.OnDragEnter(data);
            if (data is DragContent dc && IsImageExt(dc.Extension))
                _isDragOver = true;
        }

        public override void OnDragLeave(object data)
        {
            base.OnDragLeave(data);
            _isDragOver = false;
        }

        public override void OnDrop(object data)
        {
            base.OnDrop(data);
            _isDragOver = false;
            GameUI.EndDrag();

            if (data is not DragContent dc || !IsImageExt(dc.Extension)) return;

            var terrain = EditorGlobals.ActiveTerrain;
            if (terrain == null) return;

            var tex = new Tex2D(dc.FilePath);
            var layer = terrain.Layers[_layerIndex];
            switch (_slot)
            {
                case TexSlot.Albedo:   layer.AlbedoMap   = tex; break;
                case TexSlot.Normal:   layer.NormalMap   = tex; break;
                case TexSlot.Specular: layer.SpecularMap = tex; break;
            }
            _texture = tex;
            layer.UploadLayerMapTexture();
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var bg = _isDragOver ? new Vector4(0.2f, 0.45f, 0.7f, 0.35f) : new Vector4(0, 0, 0, 0.2f);
            renderer.DrawRect(Vector2.Zero, Size, bg, null);
            renderer.DrawRectOutline(Vector2.Zero, Size,
                _isDragOver ? new Vector4(0.45f, 0.7f, 1f, 1f) : new Vector4(1, 1, 1, 0.25f), 1f);

            if (_texture != null)
            {
                renderer.DrawRect(new Vector2(2), Size - new Vector2(4), Vector4.One, _texture);
            }
            else if (font != null)
            {
                font.DrawString(renderer, Loc.T("Drop"), new Vector2(Size.X * 0.5f - 14, Size.Y * 0.5f - 6), 0.55f,
                    new Vector4(0.55f, 0.55f, 0.58f, 1f));
            }

            if (_texture != null && font != null && !string.IsNullOrEmpty(_texture.Path))
            {
                string name = Path.GetFileName(_texture.Path);
                if (name.Length > 14) name = name[..11] + "...";
                font.DrawString(renderer, name, new Vector2(2, Size.Y - 12), 0.45f, Vector4.One);
            }
        }

        private static bool IsImageExt(string ext)
        {
            foreach (var e in ImageExts)
                if (ext == e) return true;
            return false;
        }
    }

    // ==========================================================================
    // Indexed-item dropdown button (paint layer selector)
    // ==========================================================================

    /// <summary>A button that shows a selected string label and opens a Dropdown popup on click.</summary>
    internal class LayerDropdownButton : UIControl
    {
        private static readonly string[] _layerLabels = { "0 (Base)", "1", "2", "3", "4", "5" };

        public int SelectedIndex { get; private set; } = 0;
        public Action<int>? OnIndexSelected { get; set; }

        private Dropdown? _activeDropdown;

        public LayerDropdownButton()
        {
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.14f, 1f);
        }

        public void SetIndexSilent(int idx)
        {
            SelectedIndex = Math.Clamp(idx, 0, _layerLabels.Length - 1);
        }

        public override void OnMouseDown(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton button)
        {
            base.OnMouseDown(button);
            if (button != OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left) return;

            // Toggle closed if already open
            if (_activeDropdown != null && _activeDropdown.Parent == this)
            {
                _activeDropdown.Close();
                _activeDropdown = null;
                return;
            }

            float itemH = 26f;
            float dropH = Math.Min(200f, _layerLabels.Length * itemH + 2f);
            _activeDropdown = new Dropdown
            {
                Position = new Vector2(0, Size.Y),
                Size = new Vector2(Size.X, dropH),
                Items = new System.Collections.Generic.List<string>(_layerLabels),
                TextScale = 0.68f,
                ItemHeight = itemH,
                SuppressOutsideClickOnce = true,
                SelectedIndex = SelectedIndex
            };
            _activeDropdown.ScrollToIndex(SelectedIndex);
            _activeDropdown.OnItemSelected = idx =>
            {
                SelectedIndex = idx;
                _activeDropdown = null;
                OnIndexSelected?.Invoke(idx);
            };

            // Use overlay (same as EnumSelector) so the popup isn't clipped by parent bounds.
            if (OwnerUI != null)
            {
                OwnerUI.AddOverlay(_activeDropdown);
                _activeDropdown.Parent = this; // inherit position context
            }
            else
            {
                AddChild(_activeDropdown);
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            renderer.DrawRect(Vector2.Zero, Size, BackgroundColor, null, BlendMode.Solid);
            renderer.DrawRectOutline(Vector2.Zero, Size, new Vector4(0.4f, 0.4f, 0.45f, 1f), 1f);

            if (font != null)
            {
                string label = SelectedIndex < _layerLabels.Length ? _layerLabels[SelectedIndex] : SelectedIndex.ToString();
                float textY = (Size.Y - font.Height * 0.68f) * 0.5f + font.Ascent * 0.68f;
                font.DrawString(renderer, label, new Vector2(6, textY), 0.68f, theme.TextColor);
                // Arrow
                font.DrawString(renderer, "▾", new Vector2(Size.X - 16, textY), 0.68f, new Vector4(0.6f, 0.6f, 0.65f, 1f));
            }
        }
    }
}
