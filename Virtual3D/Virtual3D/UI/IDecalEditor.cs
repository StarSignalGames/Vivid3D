using System;
using System.IO;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.UI;
using VirtualEditor.Localization;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.UI
{
    /// <summary>Decal painter panel — current albedo/normal and brush size.</summary>
    public class IDecalEditor : IWindow
    {
        private static IDecalEditor? _instance;

        public static IDecalEditor GetOrCreate()
        {
            if (_instance == null)
                _instance = new IDecalEditor();
            return _instance;
        }

        private readonly DecalEditorPanel _panel;

        private IDecalEditor()
        {
            Title = Loc.T("Decal Editor");
            Size = new Vector2(320, 360);
            ShowCloseButton = true;
            IsResizable = true;
            EnableScrollbar = false;
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.15f, 1f);

            _panel = new DecalEditorPanel();
            AddChild(_panel);
        }

        public void RefreshFromGlobals() => _panel.SyncFromGlobals();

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

    internal class DecalEditorPanel : UIControl
    {
        private const float LabelWidth = 100f;
        private const float RowHeight = 24f;
        private const float PreviewSize = 128f;
        private const float SizeMin = 0.05f;
        private const float SizeMax = 16f;

        private IScrollContainer _scroller = null!;
        private IVBox _content = null!;
        private ISlider _sizeSlider = null!;
        private NumberInput _sizeInput = null!;
        private DecalTextureSlot _albedoSlot = null!;
        private DecalTextureSlot _normalSlot = null!;
        private float _layoutWidth;
        private bool _syncingSizeUi;

        public DecalEditorPanel()
        {
            CanBeEdited = true;
            AcceptsChildren = true;

            _scroller = new IScrollContainer { AllowScrolling = true, Position = Vector2.Zero };
            _content = new IVBox { Padding = new Vector4(5, 5, 5, 20), Interval = 2, AutoSizeChildren = false };
            _scroller.SetContent(_content);
            AddChild(_scroller);
            BuildUI();
            SyncFromGlobals();
        }

        public override float GetContentHeight() => Size.Y > 0 ? Size.Y : 100f;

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

            float expected = MapToSlider(EditorGlobals.DecalBrushSize, SizeMin, SizeMax);
            if (!_syncingSizeUi && Math.Abs(_sizeSlider.Value - expected) > 0.001f)
            {
                _syncingSizeUi = true;
                _sizeSlider.Value = expected;
                _sizeInput.SetValue(EditorGlobals.DecalBrushSize, notify: false);
                _syncingSizeUi = false;
            }

            _albedoSlot.SetTexture(EditorGlobals.DecalAlbedoPreview);
            _normalSlot.SetTexture(EditorGlobals.DecalNormalPreview);
        }

        public void SyncFromGlobals()
        {
            _syncingSizeUi = true;
            _sizeSlider.Value = MapToSlider(EditorGlobals.DecalBrushSize, SizeMin, SizeMax);
            _sizeInput.SetValue(EditorGlobals.DecalBrushSize, notify: false);
            _syncingSizeUi = false;
            _albedoSlot.SetTexture(EditorGlobals.DecalAlbedoPreview);
            _normalSlot.SetTexture(EditorGlobals.DecalNormalPreview);
        }

        private void RelayoutForWidth(float w)
        {
            if (w <= 0 || Math.Abs(w - _layoutWidth) < 0.5f) return;
            _layoutWidth = w;

            foreach (var child in _content.Children)
            {
                if (child.Size.Y > 0)
                    child.Size = new Vector2(w, child.Size.Y);
            }

            float valueW = Math.Max(80f, w - LabelWidth - 10);
            _sizeSlider.Size = new Vector2(Math.Max(40f, valueW - 60f), 22);
            _sizeInput.Position = new Vector2(LabelWidth + 5 + _sizeSlider.Size.X + 5, 1);
        }

        private void BuildUI()
        {
            float w = 310f;
            _layoutWidth = w;

            AddHeader(Loc.T("Brush"), w);
            AddSizeRow(w);

            AddHeader(Loc.T("Textures"), w);
            AddTextureRow(w, Loc.T("Albedo"), isNormal: false, out _albedoSlot);
            AddTextureRow(w, Loc.T("Normal Map"), isNormal: true, out _normalSlot);
        }

        private void AddHeader(string title, float width)
        {
            if (_content.Children.Count > 0)
                _content.AddChild(new UIControl { Size = new Vector2(width, 4), CanFocus = false, IsEnabled = false });

            _content.AddChild(new TextLabel
            {
                Text = title,
                Size = new Vector2(width, 22),
                TextScale = 0.75f,
                TextColor = GameUI.CurrentTheme.TextColor
            });
        }

        private void AddSizeRow(float width)
        {
            var row = new UIControl { Size = new Vector2(width, RowHeight), CanBeEdited = true };
            row.AddChild(new TextLabel
            {
                Text = Loc.T("Size"),
                Position = new Vector2(5, 3),
                Size = new Vector2(LabelWidth - 10, 18),
                TextScale = 0.68f,
                TextColor = GameUI.CurrentTheme.TextColor
            });

            float valueW = width - LabelWidth - 10;
            _sizeSlider = new ISlider
            {
                Value = MapToSlider(EditorGlobals.DecalBrushSize, SizeMin, SizeMax),
                Size = new Vector2(Math.Max(40f, valueW - 60f), 22),
                Position = new Vector2(LabelWidth + 5, 1)
            };
            _sizeSlider.OnValueChanged = v =>
            {
                if (_syncingSizeUi) return;
                float size = MapFromSlider(v, SizeMin, SizeMax);
                EditorGlobals.DecalBrushSize = size;
                _syncingSizeUi = true;
                _sizeInput.SetValue(size, notify: false);
                _syncingSizeUi = false;
            };

            _sizeInput = new NumberInput
            {
                Value = EditorGlobals.DecalBrushSize,
                Min = SizeMin,
                Max = SizeMax,
                Size = new Vector2(55, 22),
                Position = new Vector2(LabelWidth + 5 + _sizeSlider.Size.X + 5, 1),
                TextScale = 0.70f,
                CanFocus = true
            };
            _sizeInput.OnTextChanged = text =>
            {
                if (_syncingSizeUi) return;
                if (!float.TryParse(text, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float size))
                    return;
                size = Math.Clamp(size, SizeMin, SizeMax);
                EditorGlobals.DecalBrushSize = size;
                _syncingSizeUi = true;
                _sizeSlider.Value = MapToSlider(size, SizeMin, SizeMax);
                _syncingSizeUi = false;
            };

            row.AddChild(_sizeSlider);
            row.AddChild(_sizeInput);
            _content.AddChild(row);
        }

        private void AddTextureRow(float width, string label, bool isNormal, out DecalTextureSlot slot)
        {
            float rowH = PreviewSize + 8f;
            var row = new UIControl { Size = new Vector2(width, rowH), CanBeEdited = true };
            row.AddChild(new TextLabel
            {
                Text = label,
                Position = new Vector2(5, 8),
                Size = new Vector2(LabelWidth - 10, 18),
                TextScale = 0.68f,
                TextColor = GameUI.CurrentTheme.TextColor
            });

            slot = new DecalTextureSlot(isNormal)
            {
                Size = new Vector2(PreviewSize, PreviewSize),
                Position = new Vector2(LabelWidth + 5, 4)
            };
            row.AddChild(slot);
            _content.AddChild(row);
        }

        private static float MapToSlider(float value, float min, float max) =>
            Math.Clamp((value - min) / Math.Max(max - min, 1e-5f), 0f, 1f);

        private static float MapFromSlider(float t, float min, float max) =>
            min + Math.Clamp(t, 0f, 1f) * (max - min);
    }

    internal class DecalTextureSlot : UIControl
    {
        private static readonly string[] ImageExts = { ".png", ".jpg", ".jpeg", ".tga", ".bmp", ".hdr" };

        private readonly bool _isNormal;
        private Tex2D? _texture;
        private bool _isDragOver;

        public DecalTextureSlot(bool isNormal)
        {
            _isNormal = isNormal;
            CanBeEdited = true;
            Size = new Vector2(128, 128);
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

            if (data is not DragContent dc || !IsImageExt(dc.Extension))
                return;

            string path = ResourceManager.NormalizePath(dc.FilePath);
            var tex = ResourceManager.LoadTexture(path);
            _texture = tex;

            if (_isNormal)
            {
                EditorGlobals.DecalNormalPath = path;
                EditorGlobals.DecalNormalPreview = tex;
            }
            else
            {
                EditorGlobals.DecalAlbedoPath = path;
                EditorGlobals.DecalAlbedoPreview = tex;
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            // Keep a fixed square preview regardless of parent stretch.
            Size = new Vector2(128, 128);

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
                string hint = _isNormal ? Loc.T("Drop normal (optional)") : Loc.T("Drop albedo");
                font.DrawString(renderer, hint, new Vector2(6, Size.Y * 0.5f - 6), 0.5f,
                    new Vector4(0.55f, 0.55f, 0.58f, 1f));
            }

            if (_texture != null && font != null && !string.IsNullOrEmpty(_texture.Path))
            {
                string name = Path.GetFileName(_texture.Path);
                if (name.Length > 16) name = name[..13] + "...";
                font.DrawString(renderer, name, new Vector2(4, Size.Y - 14), 0.45f, Vector4.One);
            }
        }

        private static bool IsImageExt(string ext)
        {
            foreach (var e in ImageExts)
                if (string.Equals(ext, e, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }
    }
}
