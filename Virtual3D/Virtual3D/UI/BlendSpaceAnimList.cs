using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using Virtual3D.UI;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Scrollable list of blend-space animation points with inline editing.
    /// </summary>
    public class BlendSpaceAnimList : UIControl
    {
        public const float HeaderHeight = 28f;
        public const float RowHeight = 36f;
        public const float RowInterval = 1f;

        public Action<IBlendSpaceEditor.BlendPoint>? OnPointSelected;
        public Action<IBlendSpaceEditor.BlendPoint>? OnPointDeleted;
        public Action<IBlendSpaceEditor.BlendPoint>? OnPointReplaceRequested;
        public Action<string>? OnAnimationFileDropped;

        private readonly IScrollContainer _scroller;
        private readonly IVBox _rows;
        private readonly List<AnimListRow> _rowControls = new();
        private List<IBlendSpaceEditor.BlendPoint> _points = new();
        private IBlendSpaceEditor.BlendPoint? _selectedPoint;

        public BlendSpaceAnimList()
        {
            AcceptsChildren = true;
            ClipsContent = true;
            BackgroundColor = Vector4.Zero;

            _rows = new IVBox
            {
                Interval = RowInterval,
                Padding = Vector4.Zero,
                AutoSizeChildren = false,
                StretchWidth = true
            };

            _scroller = new IScrollContainer
            {
                AllowScrolling = true,
                Position = new Vector2(0, HeaderHeight),
                BackgroundColor = Vector4.Zero
            };
            _scroller.SetContent(_rows);
            AddChild(_scroller);
        }

        public void SetPoints(
            IReadOnlyList<IBlendSpaceEditor.BlendPoint> points,
            IBlendSpaceEditor.BlendPoint? selectedPoint)
        {
            _points = points as List<IBlendSpaceEditor.BlendPoint> ?? new List<IBlendSpaceEditor.BlendPoint>(points);
            _selectedPoint = selectedPoint;
            RebuildRows();
        }

        public void SetSelectedPoint(IBlendSpaceEditor.BlendPoint? selectedPoint)
        {
            _selectedPoint = selectedPoint;
            foreach (var row in _rowControls)
                row.SetSelected(row.Point == selectedPoint);
        }

        public void RefreshCoordinates()
        {
            foreach (var row in _rowControls)
                row.SyncFromPoint();
        }

        private void RebuildRows()
        {
            _rows.ClearChildren();
            _rowControls.Clear();

            if (_points.Count == 0)
            {
                _rows.Size = new Vector2(_rows.Size.X, 0);
                _scroller.UpdateLayout();
                return;
            }

            float rowWidth = GetContentWidth();
            foreach (var point in _points)
            {
                var row = new AnimListRow(point, rowWidth, RowHeight)
                {
                    IsSelected = point == _selectedPoint
                };

                row.OnSelected = p =>
                {
                    _selectedPoint = p;
                    foreach (var other in _rowControls)
                        other.SetSelected(other.Point == p);
                    OnPointSelected?.Invoke(p);
                };

                row.OnDelete = p => OnPointDeleted?.Invoke(p);
                row.OnReplace = p => OnPointReplaceRequested?.Invoke(p);
                row.OnPositionChanged = (p, pos) =>
                {
                    p.Position = pos;
                };

                _rowControls.Add(row);
                _rows.AddChild(row);
            }

            UpdateScrollerLayout();
        }

        public override void OnDrop(object data)
        {
            base.OnDrop(data);
            if (data is DragContent drag && !drag.IsFolder)
            {
                string ext = drag.Extension.ToLowerInvariant();
                if (ext == ".fbx" || ext == ".v3dmesh")
                    OnAnimationFileDropped?.Invoke(drag.FilePath);
            }
        }

        private float GetContentWidth() => Math.Max(100f, Size.X - 18f);

        private void UpdateScrollerLayout()
        {
            float rowWidth = GetContentWidth();
            float contentHeight = _points.Count > 0
                ? _points.Count * RowHeight + Math.Max(0, _points.Count - 1) * RowInterval
                : 0f;

            _rows.Size = new Vector2(rowWidth, contentHeight);
            _scroller.Size = new Vector2(Size.X, Math.Max(0f, Size.Y - HeaderHeight));
            _scroller.Position = new Vector2(0, HeaderHeight);
            _scroller.UpdateLayout();
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            if (_rowControls.Count > 0)
            {
                float rowWidth = GetContentWidth();
                if (Math.Abs(_rowControls[0].Size.X - rowWidth) > 0.5f)
                {
                    foreach (var row in _rowControls)
                        row.SetWidth(rowWidth);
                    _rows.Size = new Vector2(rowWidth, _rows.Size.Y);
                }
            }

            UpdateScrollerLayout();
        }

        public override void OnRender(Draw2D renderer, Virtual3D.Draw.Font? font)
        {
            var theme = GameUI.CurrentTheme;
            Virtual3D.Draw.Font? drawFont = font ?? theme.Font ?? GameUI.CurrentFont;

            Vector4 bgTop = theme.PropRowLabelBgColor;
            Vector4 bgBottom = theme.PropRowValueBgColor;
            renderer.DrawRectGradientVertical(Vector2.Zero, Size, bgTop, bgBottom, null, BlendMode.Solid);
            renderer.DrawRectOutline(Vector2.Zero, Size, theme.InputBorderColor, 1f);

            // Header band
            Vector2 headerSize = new Vector2(Size.X, HeaderHeight);
            Vector4 headerTop = theme.PropHeaderNormalColor;
            Vector4 headerBottom = new Vector4(headerTop.X * 0.82f, headerTop.Y * 0.82f, headerTop.Z * 0.88f, headerTop.W);
            renderer.DrawRectGradientVertical(Vector2.Zero, headerSize, headerTop, headerBottom, null, BlendMode.Solid);
            renderer.DrawRect(new Vector2(0, 0), new Vector2(3, HeaderHeight), theme.TabActiveHeaderLineColor, null, BlendMode.Solid);
            renderer.DrawRect(new Vector2(0, HeaderHeight - 1), new Vector2(Size.X, 1), theme.TabBarSeparatorColor, null, BlendMode.Solid);

            if (drawFont != null)
            {
                float textScale = 0.58f;
                float textY = (HeaderHeight - drawFont.Height * textScale) * 0.5f + drawFont.Ascent * textScale;
                Vector4 headerText = theme.PropListHeaderTextColor;

                float contentW = GetContentWidth();
                var cols = GetColumnLayout(contentW);
                drawFont.DrawString(renderer, "ANIMATION", new Vector2(cols.NameX + 6, textY), textScale, headerText);
                drawFont.DrawString(renderer, "X", new Vector2(cols.XFieldX + 4, textY), textScale, headerText);
                drawFont.DrawString(renderer, "Y", new Vector2(cols.YFieldX + 4, textY), textScale, headerText);
                drawFont.DrawString(renderer, "DELETE", new Vector2(cols.DeleteX + 2, textY), textScale, headerText * new Vector4(1f, 0.75f, 0.75f, 1f));
                drawFont.DrawString(renderer, "REPLACE", new Vector2(cols.ReplaceX, textY), textScale, headerText);
            }

            if (_points.Count == 0 && drawFont != null)
            {
                float textScale = 0.68f;
                string hint = "No animation points yet. Use Add Animation Point.";
                Vector2 textSize = drawFont.MeasureString(hint, textScale);
                float y = HeaderHeight + (_scroller.Size.Y - drawFont.Height * textScale) * 0.5f;
                drawFont.DrawString(
                    renderer,
                    hint,
                    new Vector2((Size.X - textSize.X) * 0.5f, y),
                    textScale,
                    theme.TextColor * new Vector4(1f, 1f, 1f, 0.45f));
            }

            base.OnRender(renderer, font);
        }

        internal static ColumnLayout GetColumnLayout(float totalWidth)
        {
            const float pad = 4f;
            float inner = Math.Max(80f, totalWidth - pad * 2f - 18f);

            float nameW = inner * 0.34f;
            float coordW = inner * 0.13f;
            float btnW = inner * 0.17f;
            float x0 = pad;

            return new ColumnLayout
            {
                NameX = x0,
                NameW = nameW,
                XFieldX = x0 + nameW + 4f,
                XFieldW = coordW,
                YFieldX = x0 + nameW + 4f + coordW + 4f,
                YFieldW = coordW,
                DeleteX = x0 + nameW + 8f + coordW * 2f,
                DeleteW = btnW,
                ReplaceX = x0 + nameW + 12f + coordW * 2f + btnW,
                ReplaceW = btnW
            };
        }

        internal readonly struct ColumnLayout
        {
            public float NameX { get; init; }
            public float NameW { get; init; }
            public float XFieldX { get; init; }
            public float XFieldW { get; init; }
            public float YFieldX { get; init; }
            public float YFieldW { get; init; }
            public float DeleteX { get; init; }
            public float DeleteW { get; init; }
            public float ReplaceX { get; init; }
            public float ReplaceW { get; init; }
        }

        private sealed class AnimListRow : UIControl
        {
            public IBlendSpaceEditor.BlendPoint Point { get; }
            public Action<IBlendSpaceEditor.BlendPoint>? OnSelected;
            public Action<IBlendSpaceEditor.BlendPoint>? OnDelete;
            public Action<IBlendSpaceEditor.BlendPoint>? OnReplace;
            public Action<IBlendSpaceEditor.BlendPoint, Vector2>? OnPositionChanged;

            private readonly TextLabel _nameLabel;
            private readonly NumberInput _xInput;
            private readonly NumberInput _yInput;
            private readonly TextButton _deleteBtn;
            private readonly TextButton _replaceBtn;
            private bool _isSelected;

            public bool IsSelected
            {
                get => _isSelected;
                set => _isSelected = value;
            }

            public AnimListRow(IBlendSpaceEditor.BlendPoint point, float width, float height)
            {
                Point = point;
                Size = new Vector2(width, height);
                CanFocus = false;
                BackgroundColor = Vector4.Zero;

                var theme = GameUI.CurrentTheme;
                var cols = GetColumnLayout(width);

                _nameLabel = new TextLabel
                {
                    Text = point.AnimName,
                    Size = new Vector2(cols.NameW - 4f, height - 6f),
                    Position = new Vector2(cols.NameX + 6f, 3f),
                    TextScale = 0.68f,
                    TextColor = theme.TextColor
                };
                AddChild(_nameLabel);

                _xInput = CreateCoordInput(point.Position.X, cols.XFieldX, cols.XFieldW, height);
                _xInput.OnTextChanged = t =>
                {
                    if (double.TryParse(t, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out double v))
                    {
                        float clamped = Math.Clamp((float)v, -1f, 1f);
                        OnPositionChanged?.Invoke(Point, new Vector2(clamped, Point.Position.Y));
                    }
                };
                AddChild(_xInput);

                _yInput = CreateCoordInput(point.Position.Y, cols.YFieldX, cols.YFieldW, height);
                _yInput.OnTextChanged = t =>
                {
                    if (double.TryParse(t, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out double v))
                    {
                        float clamped = Math.Clamp((float)v, -1f, 1f);
                        OnPositionChanged?.Invoke(Point, new Vector2(Point.Position.X, clamped));
                    }
                };
                AddChild(_yInput);

                _deleteBtn = CreateActionButton("Delete", cols.DeleteX, cols.DeleteW, height,
                    new Vector4(0.55f, 0.18f, 0.18f, 1f), new Vector4(0.72f, 0.24f, 0.24f, 1f));
                _deleteBtn.OnClick = () => OnDelete?.Invoke(Point);
                AddChild(_deleteBtn);

                _replaceBtn = CreateActionButton("Replace", cols.ReplaceX, cols.ReplaceW, height,
                    theme.PropRowValueBgColor, theme.TabActiveHeaderLineColor * new Vector4(1f, 1f, 1f, 0.45f));
                _replaceBtn.OnClick = () => OnReplace?.Invoke(Point);
                AddChild(_replaceBtn);
            }

            private static NumberInput CreateCoordInput(float value, float x, float w, float height)
            {
                return new NumberInput
                {
                    Value = value,
                    Min = -1f,
                    Max = 1f,
                    DecimalPlaces = 2,
                    Size = new Vector2(w, height - 8f),
                    Position = new Vector2(x, 4f),
                    TextScale = 0.62f,
                    CanFocus = true
                };
            }

            private static TextButton CreateActionButton(
                string text, float x, float w, float height, Vector4 normal, Vector4 hover)
            {
                return new TextButton
                {
                    Text = text,
                    Size = new Vector2(w, height - 8f),
                    Position = new Vector2(x, 4f),
                    TextScale = 0.58f,
                    ShowBody = true,
                    IgnoreThemeTextures = true,
                    NormalColor = normal,
                    HoverColor = hover,
                    HorizontalAlignment = UIAlignment.Center
                };
            }

            public void SetWidth(float width)
            {
                Size = new Vector2(width, Size.Y);
                var cols = GetColumnLayout(width);

                _nameLabel.Size = new Vector2(cols.NameW - 4f, Size.Y - 6f);
                _nameLabel.Position = new Vector2(cols.NameX + 6f, 3f);

                _xInput.Size = new Vector2(cols.XFieldW, Size.Y - 8f);
                _xInput.Position = new Vector2(cols.XFieldX, 4f);

                _yInput.Size = new Vector2(cols.YFieldW, Size.Y - 8f);
                _yInput.Position = new Vector2(cols.YFieldX, 4f);

                _deleteBtn.Size = new Vector2(cols.DeleteW, Size.Y - 8f);
                _deleteBtn.Position = new Vector2(cols.DeleteX, 4f);

                _replaceBtn.Size = new Vector2(cols.ReplaceW, Size.Y - 8f);
                _replaceBtn.Position = new Vector2(cols.ReplaceX, 4f);
            }

            public void SetSelected(bool selected) => _isSelected = selected;

            public void SyncFromPoint()
            {
                _nameLabel.Text = Point.AnimName;
                _xInput.Value = Point.Position.X;
                _yInput.Value = Point.Position.Y;
            }

            public override void OnMouseDown(MouseButton button)
            {
                base.OnMouseDown(button);
                if (button == MouseButton.Left)
                    OnSelected?.Invoke(Point);
            }

            public override void OnRender(Draw2D renderer, Virtual3D.Draw.Font? font)
            {
                var theme = GameUI.CurrentTheme;
                Vector4 bg = _isSelected
                    ? theme.ContentItemSelectedBgBottom
                    : (IsHovered ? theme.PropHeaderHoverColor : theme.InputBgColor);

                renderer.DrawRect(Vector2.Zero, Size, bg, null, BlendMode.Solid);

                if (_isSelected)
                {
                    renderer.DrawRect(Vector2.Zero, new Vector2(3f, Size.Y), theme.TabActiveHeaderLineColor, null, BlendMode.Solid);
                    renderer.DrawRectOutline(Vector2.Zero, Size, theme.ContentItemSelectedOutline, 1f);
                }
                else if (IsHovered)
                {
                    renderer.DrawRectOutline(Vector2.Zero, Size, theme.ContentItemHoverOutline, 1f);
                }

                base.OnRender(renderer, font);
            }
        }
    }
}
