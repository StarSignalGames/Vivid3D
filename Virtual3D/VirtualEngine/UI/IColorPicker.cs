using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using System;

namespace Virtual3D.UI
{
    public class IColorPicker : IWindow
    {
        private Vector3 _hsv = new Vector3(0, 1, 1);
        private Vector4 _color = Vector4.One;
        /// <summary>
        /// Linear intensity scale above 1 so HDR emissive factors (e.g. 33,55,55) survive
        /// the LDR saturation/value square. Chromaticity is edited in 0–1 HSV; this multiplies back.
        /// </summary>
        private float _hdrScale = 1f;

        public Vector4 Color
        {
            get => _color;
            set
            {
                if (_color == value)
                    return;

                _color = value;
                float maxC = Math.Max(value.X, Math.Max(value.Y, value.Z));
                // Keep at least 1 so LDR colors stay unchanged; HDR stores scale separately.
                _hdrScale = Math.Max(maxC, 1f);
                Vector3 ldr = maxC > 1e-6f
                    ? new Vector3(value.X, value.Y, value.Z) / _hdrScale
                    : Vector3.Zero;
                _hsv = RGBToHSV(ldr);
                _hsv.Z = MathHelper.Clamp(_hsv.Z, 0f, 1f);
                SyncIntensityField();
                OnColorChanged?.Invoke(_color);
            }
        }

        public Action<Vector4>? OnColorChanged;

        private class ColorArea : UIControl
        {
            public Vector3 HSV { get; set; }
            public Action<float, float>? OnSelectionChanged;
            private bool _isDragging = false;

            public override void OnMouseDown(MouseButton button)
            {
                if (button == MouseButton.Left) { _isDragging = true; UpdateFromMouse(); }
            }

            public override void OnMouseMove(Vector2 position)
            {
                if (_isDragging && GameUI.MouseLockedControl == this) UpdateFromMouse();
            }

            public override void OnMouseUp(MouseButton button)
            {
                if (button == MouseButton.Left) _isDragging = false;
            }

            private void UpdateFromMouse()
            {
                float s = MathHelper.Clamp(LocalMouseHit.X / Size.X, 0, 1);
                float v = MathHelper.Clamp(1.0f - LocalMouseHit.Y / Size.Y, 0, 1);
                OnSelectionChanged?.Invoke(s, v);
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                Vector3 hueRGB = IColorPicker.HSVToRGB(new Vector3(HSV.X, 1, 1));
                renderer.DrawRectGradient(Vector2.Zero, Size, Vector4.One, new Vector4(hueRGB, 1.0f), null);
                renderer.DrawRectVerticalGradient(Vector2.Zero, Size, Vector4.Zero, new Vector4(0, 0, 0, 1), null);

                Vector2 indicator = new Vector2(HSV.Y * Size.X, (1.0f - HSV.Z) * Size.Y);
                renderer.DrawRectOutline(indicator - new Vector2(5, 5), new Vector2(10, 10), Vector4.One, 2.0f);
                renderer.DrawRectOutline(indicator - new Vector2(6, 6), new Vector2(12, 12), Vector4.Zero, 1.0f);
            }

            public override void ResetInteractionState()
            {
                base.ResetInteractionState();
                _isDragging = false;
            }
        }

        private class HueBar : UIControl
        {
            public float Hue { get; set; }
            public Action<float>? OnHueChanged;
            private bool _isDragging = false;

            public override void OnMouseDown(MouseButton button)
            {
                if (button == MouseButton.Left) { _isDragging = true; UpdateFromMouse(); }
            }

            public override void OnMouseMove(Vector2 position)
            {
                if (_isDragging && GameUI.MouseLockedControl == this) UpdateFromMouse();
            }

            public override void OnMouseUp(MouseButton button)
            {
                if (button == MouseButton.Left) _isDragging = false;
            }

            private void UpdateFromMouse()
            {
                float h = MathHelper.Clamp(LocalMouseHit.Y / Size.Y, 0, 1);
                OnHueChanged?.Invoke(h);
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                float hStep = Size.Y / 6.0f;
                Vector4[] colors = {
                    new Vector4(1,0,0,1), new Vector4(1,1,0,1), new Vector4(0,1,0,1),
                    new Vector4(0,1,1,1), new Vector4(0,0,1,1), new Vector4(1,0,1,1), new Vector4(1,0,0,1)
                };

                for (int i = 0; i < 6; i++)
                {
                    renderer.DrawRectVerticalGradient(new Vector2(0, i * hStep), new Vector2(Size.X, hStep), colors[i], colors[i + 1], null);
                }

                float sy = Hue * Size.Y;
                renderer.DrawRectOutline(new Vector2(-2, sy - 3), new Vector2(Size.X + 4, 6), Vector4.One, 2.0f);
                renderer.DrawRectOutline(new Vector2(-3, sy - 4), new Vector2(Size.X + 6, 8), Vector4.Zero, 1.0f);
            }

            public override void ResetInteractionState()
            {
                base.ResetInteractionState();
                _isDragging = false;
            }
        }

        private ColorArea _area = null!;
        private HueBar _hueBar = null!;
        private NumberInput? _intensityInput;

        public IColorPicker()
        {
            Title = "Color Picker";
            Size = new Vector2(240, 232);
            IsDraggable = true;
            ShowTitleBar = true;
            ShowCloseButton = true;

            var root = new IVBox
            {
                Size = new Vector2(Size.X, Size.Y - TitleBarHeight),
                Position = Vector2.Zero,
                Padding = new Vector4(10),
                Interval = 6,
                AutoSizeChildren = false
            };

            var content = new IHBox { Size = new Vector2(220, 160), Interval = 10, AutoSizeChildren = false };

            _area = new ColorArea { Size = new Vector2(180, 160), HSV = _hsv };
            _area.OnSelectionChanged = (s, v) => {
                _hsv.Y = s;
                _hsv.Z = v;
                UpdateColor();
            };

            _hueBar = new HueBar { Size = new Vector2(24, 160), Hue = _hsv.X };
            _hueBar.OnHueChanged = (h) => {
                _hsv.X = h;
                UpdateColor();
            };

            content.AddChild(_area);
            content.AddChild(_hueBar);
            root.AddChild(content);

            var intensityRow = new IHBox { Size = new Vector2(220, 24), Interval = 6, AutoSizeChildren = false };
            intensityRow.AddChild(new TextLabel
            {
                Text = "Intensity",
                Size = new Vector2(70, 24),
                TextScale = 0.7f,
                TextColor = GameUI.CurrentTheme.TextColor
            });
            _intensityInput = new NumberInput
            {
                Value = 1.0,
                Size = new Vector2(140, 24),
                TextScale = 0.7f,
                Min = 0f,
                Max = 256f,
                DecimalPlaces = 2,
                CanFocus = true
            };
            _intensityInput.OnTextChanged = _ =>
            {
                if (_intensityInput == null)
                    return;
                float scale = Math.Max(0f, (float)_intensityInput.Value);
                if (MathF.Abs(scale - _hdrScale) < 1e-4f)
                    return;
                _hdrScale = Math.Max(scale, 0f);
                UpdateColor();
            };
            intensityRow.AddChild(_intensityInput);
            root.AddChild(intensityRow);

            AddChild(root);
            SyncIntensityField();
        }

        private void SyncIntensityField()
        {
            if (_intensityInput == null)
                return;
            _intensityInput.SetValue(_hdrScale, notify: false);
        }

        private void UpdateColor()
        {
            Vector3 rgb = HSVToRGB(_hsv) * Math.Max(_hdrScale, 0f);
            _color = new Vector4(rgb, 1.0f);
            _area.HSV = _hsv;
            _hueBar.Hue = _hsv.X;
            SyncIntensityField();
            OnColorChanged?.Invoke(_color);
        }

        public static Vector3 RGBToHSV(Vector3 rgb)
        {
            float max = Math.Max(rgb.X, Math.Max(rgb.Y, rgb.Z));
            float min = Math.Min(rgb.X, Math.Min(rgb.Y, rgb.Z));
            float delta = max - min;

            float h = 0;
            if (delta > 0)
            {
                if (max == rgb.X) h = (rgb.Y - rgb.Z) / delta + (rgb.Y < rgb.Z ? 6 : 0);
                else if (max == rgb.Y) h = (rgb.Z - rgb.X) / delta + 2;
                else h = (rgb.X - rgb.Y) / delta + 4;
                h /= 6;
            }

            float s = (max == 0) ? 0 : delta / max;
            float v = max;

            return new Vector3(h, s, v);
        }

        public static Vector3 HSVToRGB(Vector3 hsv)
        {
            float h = hsv.X * 6;
            float s = hsv.Y;
            float v = hsv.Z;

            int i = (int)Math.Floor(h);
            float f = h - i;
            float p = v * (1 - s);
            float q = v * (1 - f * s);
            float t = v * (1 - (1 - f) * s);

            switch (i % 6)
            {
                case 0: return new Vector3(v, t, p);
                case 1: return new Vector3(q, v, p);
                case 2: return new Vector3(p, v, t);
                case 3: return new Vector3(p, q, v);
                case 4: return new Vector3(t, p, v);
                case 5: return new Vector3(v, p, q);
                default: return Vector3.Zero;
            }
        }
    }
}
