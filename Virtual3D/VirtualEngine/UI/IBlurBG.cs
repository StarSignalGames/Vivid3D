using System;
using System.Collections.Generic;
using System.ComponentModel;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.Core;
using Virtual3D.Draw;
using Format = Silk.NET.Vulkan.Format;

namespace Virtual3D.UI
{
    /// <summary>
    /// Blurs whatever is already drawn under this control's rectangle.
    /// An optional alpha map limits the effect to texels whose alpha is greater than 0.1.
    /// </summary>
    public class IBlurBG : UIControl
    {
        private const byte AlphaCutoffByte = 26; // ceil(0.1 * 255)

        public override Vector2 DefaultSize => new Vector2(128, 128);

        private string _alphaMapTexturePath = "";
        private Tex2D? _alphaMap;
        private Tex2D? _capture;
        private Tex2D? _line;
        private const int PyramidLevels = 8;
        private readonly Tex2D?[] _mips = new Tex2D?[PyramidLevels];
        private bool _maskDirty = true;
        private bool _blurParentShape = true;
        private NRect? _opaqueUv;
        private List<NRect> _restoreSpans = new();
        private int _maskCacheW, _maskCacheH;
        private float _maskCacheRadius;
        private Vector2 _maskCacheParentSize;
        private Vector2 _maskCacheLocalPos;
        private Vector2 _maskCacheLocalSize;
        private Vector2 _captureContentUv0 = Vector2.Zero;
        private Vector2 _captureContentUv1 = Vector2.One;

        public override bool IsCosmeticBackdrop => true;

        public IBlurBG()
        {
            CanBeEdited = true;
            AcceptsChildren = false;
            Size = DefaultSize;
            IsVisible = true;
            IsEnabled = true;
            BackgroundColor = Vector4.Zero;
        }

        [ShowInEditor]
        [Category("Appearance")]
        [Description("How strongly the backdrop is blurred (0 = none, 2 = strongest frosted glass).")]
        [Range(0f, 2f)]
        public float BlurFactor { get; set; } = 0.45f;

        [ShowInEditor]
        [Category("Appearance")]
        [DisplayName("Blur Parent Shape")]
        [Description("Clip the blur to the parent's visible outline (window rounded corners, etc.), not a raw rectangle.")]
        public bool BlurParentShape
        {
            get => _blurParentShape;
            set
            {
                if (_blurParentShape == value)
                    return;
                _blurParentShape = value;
                _maskDirty = true;
            }
        }

        [ShowInEditor]
        [Category("Appearance")]
        [DisplayName("Alpha Map")]
        [Description("Optional mask. Only regions with alpha greater than 0.1 are blurred.")]
        public string AlphaMapTexturePath
        {
            get => _alphaMapTexturePath;
            set
            {
                _alphaMapTexturePath = value ?? "";
                _maskDirty = true;
                if (string.IsNullOrWhiteSpace(_alphaMapTexturePath))
                {
                    _alphaMap = null;
                    return;
                }

                try
                {
                    _alphaMap = ResourceManager.LoadTexture(_alphaMapTexturePath, forGuiPreview: true);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[IBlurBG] Failed to load Alpha Map '{_alphaMapTexturePath}': {ex.Message}");
                    _alphaMap = null;
                }
            }
        }

        [Browsable(false)]
        public Tex2D? AlphaMap => _alphaMap;

        public override void OnPreRender(Draw2D renderer, Font? font)
        {
            if (Size.X >= 1f && Size.Y >= 1f && BlurFactor > 0.001f)
                TryDrawBackdropBlur(renderer);
        }

        public override void Dispose()
        {
            _capture?.Dispose();
            _capture = null;
            _line?.Dispose();
            _line = null;
            for (int i = 0; i < _mips.Length; i++)
            {
                _mips[i]?.Dispose();
                _mips[i] = null;
            }
            base.Dispose();
        }

        private void TryDrawBackdropBlur(Draw2D renderer)
        {
            if (!renderer.CanCaptureSwapchainBackdrop)
                return;

            if (_alphaMap != null)
                RebuildMaskCacheIfNeeded();
            else
            {
                _opaqueUv = null;
                _restoreSpans.Clear();
            }

            NRect effectUv = _opaqueUv ?? new NRect(0f, 0f, 1f, 1f);
            float fx = effectUv.X0 * Size.X;
            float fy = effectUv.Y0 * Size.Y;
            float fw = (effectUv.X1 - effectUv.X0) * Size.X;
            float fh = (effectUv.Y1 - effectUv.Y0) * Size.Y;
            if (fw < 1f || fh < 1f)
                return;

            float factor = Math.Clamp(BlurFactor, 0f, 2f);
            Vector2 screen0 = renderer.ProjectToScreen(fx, fy);
            Vector2 screen1 = renderer.ProjectToScreen(fx + fw, fy + fh);
            float screenScale = Math.Max(
                Math.Abs(screen1.X - screen0.X) / Math.Max(1f, fw),
                Math.Abs(screen1.Y - screen0.Y) / Math.Max(1f, fh));
            var localPos = new Vector2(fx, fy);
            var localSize = new Vector2(fw, fh);
            DrawGaussian(renderer, localPos, localSize, factor, screenScale);

            if (_restoreSpans.Count == 0 || _capture == null)
                return;

            for (int i = 0; i < _restoreSpans.Count; i++)
            {
                NRect span = _restoreSpans[i];
                float x = span.X0 * Size.X;
                float y = span.Y0 * Size.Y;
                float w = (span.X1 - span.X0) * Size.X;
                float h = (span.Y1 - span.Y0) * Size.Y;
                if (w < 0.5f || h < 0.5f)
                    continue;

                float uvX0 = MathHelper.Lerp(_captureContentUv0.X, _captureContentUv1.X,
                    (span.X0 - effectUv.X0) / (effectUv.X1 - effectUv.X0));
                float uvY0 = MathHelper.Lerp(_captureContentUv0.Y, _captureContentUv1.Y,
                    (span.Y0 - effectUv.Y0) / (effectUv.Y1 - effectUv.Y0));
                float uvX1 = MathHelper.Lerp(_captureContentUv0.X, _captureContentUv1.X,
                    (span.X1 - effectUv.X0) / (effectUv.X1 - effectUv.X0));
                float uvY1 = MathHelper.Lerp(_captureContentUv0.Y, _captureContentUv1.Y,
                    (span.Y1 - effectUv.Y0) / (effectUv.Y1 - effectUv.Y0));

                renderer.DrawRect(
                    new Vector2(x, y),
                    new Vector2(w, h),
                    Vector4.One,
                    _capture,
                    new Vector2(uvX0, uvY0),
                    new Vector2(uvX1, uvY1),
                    BlendMode.Solid);
            }
        }

        /// <summary>
        /// Separable Gaussian at half-res: capture → downsample → dense H/V pass(es) in an
        /// offscreen RT → bilinear upsample to the control (no second swapchain readback).
        /// Stronger BlurFactor adds another H/V round instead of a sparse huge kernel.
        /// </summary>
        private void DrawGaussian(Draw2D renderer, Vector2 pos, Vector2 size, float factor, float screenScale)
        {
            float minScreen = Math.Max(8f, Math.Min(size.X, size.Y) * Math.Max(screenScale, 0.25f));
            // Fallback-only estimate (legacy full-res path).
            float sigmaScreen = Math.Max(0.75f, (factor / 2f) * minScreen * 0.35f);
            int pad = Math.Clamp((int)MathF.Ceiling(4f + factor * 6f), 2, 24);
            if (!TryCaptureLocalRect(renderer, pos, size, pad) || _capture == null)
                return;

            // Half-res working buffer (quarter looked blocky when upscaled). Cap for huge panels.
            const int down = 2;
            int srcW = Math.Max(1, _capture.Width);
            int srcH = Math.Max(1, _capture.Height);
            int blurW = Math.Max(1, (srcW + down - 1) / down);
            int blurH = Math.Max(1, (srcH + down - 1) / down);
            const int maxBlurDim = 768;
            if (blurW > maxBlurDim || blurH > maxBlurDim)
            {
                float s = maxBlurDim / (float)Math.Max(blurW, blurH);
                blurW = Math.Max(1, (int)MathF.Ceiling(blurW * s));
                blurH = Math.Max(1, (int)MathF.Ceiling(blurH * s));
            }

            Format rtFormat = _capture.VulkanTexture?.Format ?? Format.B8G8R8A8Unorm;
            _mips[0] ??= new Tex2D();
            _mips[1] ??= new Tex2D();
            if (!renderer.TryDownsampleUiTexture(
                    _capture, _mips[0]!, blurW, blurH, _captureContentUv0, _captureContentUv1))
            {
                DrawGaussianFallbackFullRes(renderer, pos, size, sigmaScreen);
                return;
            }

            // Dense per-pass sigma (shader clamps to ~6). Extra frost = more passes, not wider gaps.
            float t = Math.Clamp(factor / 2f, 0f, 1f);
            float sigmaTex = MathHelper.Lerp(1.1f, 5.0f, t);
            int iterations = factor > 1.15f ? 2 : 1;

            _line ??= new Tex2D();
            _line.EnsureGpuColorTarget((uint)blurW, (uint)blurH, rtFormat);
            _mips[1]!.EnsureGpuColorTarget((uint)blurW, (uint)blurH, rtFormat);
            if (_line.VulkanTexture == null || _mips[1]!.VulkanTexture == null)
            {
                DrawGaussianFallbackFullRes(renderer, pos, size, sigmaScreen);
                return;
            }

            Matrix4 inv = Matrix4.Identity;
            Matrix4 cur = renderer.CurrentTransform;
            if (cur != Matrix4.Identity)
            {
                try { inv = Matrix4.Invert(cur); }
                catch { inv = Matrix4.Identity; }
            }

            Tex2D src = _mips[0]!;
            Tex2D dst = _mips[1]!;
            bool ok = true;
            renderer.PushTransform(inv);
            try
            {
                for (int iter = 0; iter < iterations && ok; iter++)
                {
                    // H: src → _line
                    ok = TrySeparablePass(renderer, src, _line, blurW, blurH, sigmaTex, horizontal: true);
                    if (!ok)
                        break;
                    // V: _line → dst
                    ok = TrySeparablePass(renderer, _line, dst, blurW, blurH, sigmaTex, horizontal: false);
                    if (!ok)
                        break;
                    // Result is in dst; swap so the next round (or final blit) reads from src.
                    (src, dst) = (dst, src);
                }
            }
            finally
            {
                renderer.PopTransform();
            }

            if (!ok)
            {
                DrawGaussianFallbackFullRes(renderer, pos, size, sigmaScreen);
                return;
            }

            // Bilinear upsample of the low-res blur — smooth, and cheaper than a full-res V pass.
            renderer.DrawRect(pos, size, Vector4.One, src, BlendMode.Solid);
        }

        /// <summary>One separable Gaussian pass into an offscreen UI color target (caller owns transform).</summary>
        private static bool TrySeparablePass(
            Draw2D renderer, Tex2D source, Tex2D target, int width, int height, float sigma, bool horizontal)
        {
            if (source?.VulkanTexture == null || target?.VulkanTexture == null)
                return false;
            if (!renderer.TryPushUiColorTarget(target))
                return false;
            try
            {
                renderer.PushScissor(Vector2.Zero, new Vector2(width, height));
                try
                {
                    float amount = horizontal ? -2f : -3f;
                    renderer.DrawBlurred(
                        Vector2.Zero, new Vector2(width, height), Vector4.One, source,
                        sigma, amount, BlendMode.Solid, 0f, Vector2.Zero, Vector2.One);
                }
                finally
                {
                    renderer.PopScissor();
                }
            }
            finally
            {
                renderer.PopUiColorTarget();
            }
            return true;
        }

        /// <summary>Legacy path: H to swapchain + second capture + V (only if offscreen RT push fails).</summary>
        private void DrawGaussianFallbackFullRes(Draw2D renderer, Vector2 pos, Vector2 size, float sigma)
        {
            if (_capture == null)
                return;

            renderer.DrawBlurred(
                pos, size, Vector4.One, _capture, sigma, -2f, BlendMode.Solid, 0f,
                _captureContentUv0, _captureContentUv1);

            _line ??= new Tex2D();
            if (!TryCaptureLocalRect(renderer, pos, size, 1, ref _line, out Vector2 uv0, out Vector2 uv1))
                return;

            renderer.DrawBlurred(
                pos, size, Vector4.One, _line, sigma, -3f, BlendMode.Solid, 0f, uv0, uv1);
        }

        private bool TryCaptureLocalRect(Draw2D renderer, Vector2 localPos, Vector2 localSize, int padPx)
            => TryCaptureLocalRect(renderer, localPos, localSize, padPx, ref _capture, out _captureContentUv0, out _captureContentUv1);

        private bool TryCaptureLocalRect(Draw2D renderer, Vector2 localPos, Vector2 localSize, int padPx, ref Tex2D? destination, out Vector2 uv0, out Vector2 uv1)
        {
            uv0 = Vector2.Zero;
            uv1 = Vector2.One;
            Vector2 p0 = renderer.ProjectToScreen(localPos.X, localPos.Y);
            Vector2 p1 = renderer.ProjectToScreen(localPos.X + localSize.X, localPos.Y);
            Vector2 p2 = renderer.ProjectToScreen(localPos.X, localPos.Y + localSize.Y);
            Vector2 p3 = renderer.ProjectToScreen(localPos.X + localSize.X, localPos.Y + localSize.Y);

            float minX = MathF.Min(MathF.Min(p0.X, p1.X), MathF.Min(p2.X, p3.X));
            float minY = MathF.Min(MathF.Min(p0.Y, p1.Y), MathF.Min(p2.Y, p3.Y));
            float maxX = MathF.Max(MathF.Max(p0.X, p1.X), MathF.Max(p2.X, p3.X));
            float maxY = MathF.Max(MathF.Max(p0.Y, p1.Y), MathF.Max(p2.Y, p3.Y));

            int contentX = (int)MathF.Floor(minX);
            int contentY = (int)MathF.Floor(minY);
            int contentW = Math.Max(1, (int)MathF.Ceiling(maxX - minX));
            int contentH = Math.Max(1, (int)MathF.Ceiling(maxY - minY));

            // ProjectToScreen is Y-up (UI y=0 → bottom of the framebuffer). Vulkan copies
            // with Y=0 at the top, so invert or the capture slides the opposite way.
            int fbW = renderer.CurrentWidth;
            int fbH = renderer.CurrentHeight;
            if (fbH > 0)
                contentY = fbH - contentY - contentH;

            int x = contentX - padPx;
            int y = contentY - padPx;
            int w = contentW + padPx * 2;
            int h = contentH + padPx * 2;

            if (fbW > 0)
            {
                int x1 = Math.Min(fbW, x + w);
                int y1 = Math.Min(fbH, y + h);
                x = Math.Max(0, x);
                y = Math.Max(0, y);
                w = Math.Max(1, x1 - x);
                h = Math.Max(1, y1 - y);
            }

            destination ??= new Tex2D();
            if (!renderer.TryCaptureSwapchainRegion(x, y, w, h, destination))
                return false;

            // The texture may be larger than this copy (reused allocation). UVs are in that image.
            float tw = Math.Max(1f, destination.Width);
            float th = Math.Max(1f, destination.Height);
            uv0 = new Vector2((contentX - x) / tw, (contentY - y) / th);
            uv1 = new Vector2((contentX + contentW - x) / tw, (contentY + contentH - y) / th);
            return true;
        }

        private void RebuildMaskCacheIfNeeded()
        {
            UIControl? shape = BlurParentShape ? FindShapeSource() : null;
            float shapeRadius = shape?.VisualCornerRadius ?? 0f;
            bool useShape = shape != null && shapeRadius > 0.5f;
            bool useAlpha = _alphaMap != null;

            if (!useShape && !useAlpha)
            {
                _opaqueUv = null;
                _restoreSpans.Clear();
                _maskDirty = false;
                return;
            }

            int mw = useAlpha ? Math.Max(1, _alphaMap!.Width) : Math.Clamp((int)MathF.Ceiling(Size.X), 8, 2048);
            int mh = useAlpha ? Math.Max(1, _alphaMap!.Height) : Math.Clamp((int)MathF.Ceiling(Size.Y), 8, 2048);
            Vector2 parentSize = shape?.Size ?? Vector2.Zero;

            if (!_maskDirty
                && _maskCacheW == mw && _maskCacheH == mh
                && MathF.Abs(_maskCacheRadius - shapeRadius) < 0.01f
                && (_maskCacheParentSize - parentSize).LengthSquared < 0.25f
                && (_maskCacheLocalPos - Position).LengthSquared < 0.25f
                && (_maskCacheLocalSize - Size).LengthSquared < 0.25f)
                return;

            _maskDirty = false;
            _maskCacheW = mw;
            _maskCacheH = mh;
            _maskCacheRadius = shapeRadius;
            _maskCacheParentSize = parentSize;
            _maskCacheLocalPos = Position;
            _maskCacheLocalSize = Size;
            _opaqueUv = null;
            _restoreSpans.Clear();

            byte[]? alphaPixels = null;
            int aw = 0, ah = 0;
            if (useAlpha)
            {
                try
                {
                    alphaPixels = _alphaMap!.GetPixelData();
                    aw = Math.Max(1, _alphaMap.Width);
                    ah = Math.Max(1, _alphaMap.Height);
                    if (alphaPixels == null || alphaPixels.Length < aw * ah * 4)
                        alphaPixels = null;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[IBlurBG] Alpha map pixels failed: {ex.Message}");
                    alphaPixels = null;
                }
            }

            Matrix4? toShape = null;
            if (useShape)
                toShape = GetWorldMatrix() * shape!.GetWorldMatrix().Inverted();

            int minX = mw, minY = mh, maxX = -1, maxY = -1;
            var rowClear = new List<(int X0, int X1)>[mh];

            for (int row = 0; row < mh; row++)
            {
                var clear = new List<(int, int)>();
                int x = 0;
                while (x < mw)
                {
                    if (SampleMaskInside(x, row, mw, mh, alphaPixels, aw, ah, useShape, shape, shapeRadius, toShape))
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (row < minY) minY = row;
                        if (row > maxY) maxY = row;
                        x++;
                        continue;
                    }

                    int x0 = x;
                    while (x < mw && !SampleMaskInside(x, row, mw, mh, alphaPixels, aw, ah, useShape, shape, shapeRadius, toShape))
                        x++;
                    clear.Add((x0, x));
                }

                rowClear[row] = clear;
            }

            if (maxX < minX)
                return;

            _opaqueUv = new NRect(
                minX / (float)mw,
                minY / (float)mh,
                (maxX + 1) / (float)mw,
                (maxY + 1) / (float)mh);

            for (int row = minY; row <= maxY; row++)
            {
                List<(int X0, int X1)> clear = rowClear[row];
                for (int i = 0; i < clear.Count; i++)
                {
                    int x0 = Math.Max(clear[i].X0, minX);
                    int x1 = Math.Min(clear[i].X1, maxX + 1);
                    if (x1 <= x0)
                        continue;

                    _restoreSpans.Add(new NRect(
                        x0 / (float)mw,
                        row / (float)mh,
                        x1 / (float)mw,
                        (row + 1) / (float)mh));
                }
            }

            MergeRestoreSpans();
        }

        private bool SampleMaskInside(
            int x, int y, int mw, int mh,
            byte[]? alphaPixels, int aw, int ah,
            bool useShape, UIControl? shape, float shapeRadius, Matrix4? toShape)
        {
            if (alphaPixels != null)
            {
                int ax = Math.Clamp(x * aw / mw, 0, aw - 1);
                int ay = Math.Clamp(y * ah / mh, 0, ah - 1);
                if (alphaPixels[(ay * aw + ax) * 4 + 3] <= AlphaCutoffByte)
                    return false;
            }

            if (!useShape || shape == null || toShape == null)
                return alphaPixels != null;

            float lx = (x + 0.5f) / mw * Size.X;
            float ly = (y + 0.5f) / mh * Size.Y;
            Vector4 local = new Vector4(lx, ly, 0f, 1f) * toShape.Value;
            if (MathF.Abs(local.W) > 1e-6f)
            {
                local.X /= local.W;
                local.Y /= local.W;
            }

            return RoundedRectCoverage(local.X, local.Y, shape.Size.X, shape.Size.Y, shapeRadius) > 0.1f;
        }

        private UIControl? FindShapeSource()
        {
            for (UIControl? p = Parent; p != null; p = p.Parent)
            {
                if (p.VisualCornerRadius > 0.5f)
                    return p;
            }

            return Parent;
        }

        private static float RoundedRectCoverage(float x, float y, float w, float h, float radius)
        {
            if (w < 1f || h < 1f)
                return 0f;

            // Same SDF / AA as ShadersVK/rounded_rect.frag
            Vector2 p = new Vector2(x - w * 0.5f, y - h * 0.5f);
            Vector2 b = new Vector2(MathF.Max(0f, w * 0.5f - 1f), MathF.Max(0f, h * 0.5f - 1f));
            float r = MathF.Min(radius, MathF.Min(b.X, b.Y));
            Vector2 q = new Vector2(MathF.Abs(p.X) - b.X + r, MathF.Abs(p.Y) - b.Y + r);
            float outside = MathF.Sqrt(MathF.Max(q.X, 0f) * MathF.Max(q.X, 0f) + MathF.Max(q.Y, 0f) * MathF.Max(q.Y, 0f));
            float d = outside + MathF.Min(MathF.Max(q.X, q.Y), 0f) - r;
            return Smoothstep(1f, -1f, d);
        }

        private static float Smoothstep(float edge0, float edge1, float x)
        {
            if (MathF.Abs(edge1 - edge0) < 1e-6f)
                return x < edge0 ? 0f : 1f;
            float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        private void MergeRestoreSpans()
        {
            if (_restoreSpans.Count < 2)
                return;

            _restoreSpans.Sort((a, b) =>
            {
                int c = a.X0.CompareTo(b.X0);
                if (c != 0) return c;
                c = a.X1.CompareTo(b.X1);
                if (c != 0) return c;
                return a.Y0.CompareTo(b.Y0);
            });

            var merged = new List<NRect>(_restoreSpans.Count);
            NRect cur = _restoreSpans[0];
            for (int i = 1; i < _restoreSpans.Count; i++)
            {
                NRect n = _restoreSpans[i];
                bool sameX = MathF.Abs(n.X0 - cur.X0) < 1e-5f && MathF.Abs(n.X1 - cur.X1) < 1e-5f;
                if (sameX && MathF.Abs(n.Y0 - cur.Y1) < 1e-5f)
                {
                    cur.Y1 = n.Y1;
                    continue;
                }

                merged.Add(cur);
                cur = n;
            }

            merged.Add(cur);
            _restoreSpans = merged;
        }

        private struct NRect
        {
            public float X0, Y0, X1, Y1;

            public NRect(float x0, float y0, float x1, float y1)
            {
                X0 = x0;
                Y0 = y0;
                X1 = x1;
                Y1 = y1;
            }
        }
    }
}
