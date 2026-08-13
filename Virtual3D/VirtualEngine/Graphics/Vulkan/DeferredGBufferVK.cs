using System;
using Silk.NET.Vulkan;
using Virtual3D.Draw;
using Virtual3D.Graphics;

namespace Virtual3D.Graphics.Vulkan
{
    /// <summary>
    /// Vulkan-backed deferred GBuffer exposing HAL <see cref="Texture"/> / <see cref="TextureView"/> handles.
    /// Owns allocation via <see cref="GraphicsAPI.CreateTexture"/> when possible; otherwise wraps RT-owned images.
    /// </summary>
    public sealed class DeferredGBufferVK : IDeferredGBuffer
    {
        private readonly GraphicsAPIVK _api;
        private readonly List<IDisposable> _owned = new();
        private TextureVK?[] _mipViewsHost = Array.Empty<TextureVK?>();
        private TextureView?[] _linearDepthMipViews = Array.Empty<TextureView?>();

        public uint Width { get; private set; }
        public uint Height { get; private set; }
        public uint HalfWidth { get; private set; }
        public uint HalfHeight { get; private set; }
        public uint Epoch { get; private set; }

        public Texture Color { get; private set; } = null!;
        public Texture Albedo { get; private set; } = null!;
        public Texture Normal { get; private set; } = null!;
        public Texture Velocity { get; private set; } = null!;
        public Texture LinearDepth { get; private set; } = null!;
        public Texture Vis { get; private set; } = null!;
        public Texture Depth { get; private set; } = null!;
        public Texture Gtao { get; private set; } = null!;
        public Texture SdrColor { get; private set; } = null!;

        public Texture HalfAlbedo { get; private set; } = null!;
        public Texture HalfNormal { get; private set; } = null!;
        public Texture HalfVelocity { get; private set; } = null!;
        public Texture HalfLinearDepth { get; private set; } = null!;
        public Texture HalfResolveColor { get; private set; } = null!;
        public Texture HalfLit { get; private set; } = null!;

        public TextureView ColorView => Color.DefaultView;
        public TextureView AlbedoView => Albedo.DefaultView;
        public TextureView NormalView => Normal.DefaultView;
        public TextureView VelocityView => Velocity.DefaultView;
        public TextureView LinearDepthView => LinearDepth.DefaultView;
        public TextureView VisView => Vis.DefaultView;
        public TextureView DepthView => Depth.DefaultView;
        public TextureView GtaoView => Gtao.DefaultView;
        public TextureView SdrColorView => SdrColor.DefaultView;

        public TextureView HalfAlbedoView => HalfAlbedo.DefaultView;
        public TextureView HalfNormalView => HalfNormal.DefaultView;
        public TextureView HalfVelocityView => HalfVelocity.DefaultView;
        public TextureView HalfLinearDepthView => HalfLinearDepth.DefaultView;
        public TextureView HalfResolveColorView => HalfResolveColor.DefaultView;
        public TextureView HalfLitView => HalfLit.DefaultView;

        public uint LinearDepthMipCount { get; private set; }

        public DeferredGBufferVK(GraphicsAPIVK api) => _api = api ?? throw new ArgumentNullException(nameof(api));

        public TextureView? GetLinearDepthMipView(uint mip)
            => mip < (uint)_linearDepthMipViews.Length ? _linearDepthMipViews[mip] : null;

        /// <summary>
        /// Rebuild HAL wraps from VulkanRTManager's current image/view handles (non-owning).
        /// Call after <see cref="VulkanRTManager.Resize"/> recreates targets.
        /// </summary>
        public void SyncFrom(VulkanRTManager rt)
        {
            DisposeWraps();
            Width = (uint)Math.Max(1, rt.RenderWidth);
            Height = (uint)Math.Max(1, rt.RenderHeight);
            HalfWidth = (uint)Math.Max(1, rt.HalfRenderWidth);
            HalfHeight = (uint)Math.Max(1, rt.HalfRenderHeight);
            Epoch = rt.RenderTargetEpoch;
            LinearDepthMipCount = rt.MainLinearDepthMipLevels;

            Color = Wrap(rt.RenderColorImage, rt.RenderColorView, Width, Height, Format.R16G16B16A16Sfloat);
            Albedo = Wrap(rt.MainAlbedoImage, rt.MainAlbedoView, Width, Height, Format.R16G16B16A16Sfloat);
            Normal = Wrap(rt.MainNormalImage, rt.MainNormalView, Width, Height, Format.R16G16B16A16Sfloat);
            Velocity = Wrap(rt.MainVelocityImage, rt.MainVelocityView, Width, Height, Format.R16G16B16A16Sfloat);
            LinearDepth = Wrap(rt.MainLinearDepthImage, rt.MainLinearDepthView, Width, Height, Format.R32Sfloat,
                mipLevels: LinearDepthMipCount, usage: TextureUsage.Sampled | TextureUsage.Storage | TextureUsage.ColorAttachment);
            Vis = Wrap(rt.MainVisImage, rt.MainVisView, Width, Height, Format.R32G32Uint);
            Depth = Wrap(rt.MainDepthImage, rt.MainDepthView, Width, Height, Format.D32Sfloat,
                usage: TextureUsage.DepthStencil | TextureUsage.Sampled, depthAspect: true);
            Gtao = Wrap(rt.GtaoImage, rt.GtaoView, Math.Max(1u, Width / 2), Math.Max(1u, Height / 2), Format.R16Sfloat,
                usage: TextureUsage.Sampled | TextureUsage.Storage);
            SdrColor = Wrap(rt.MainSdrColorImage, rt.MainSdrColorView, (uint)Math.Max(1, rt.Width), (uint)Math.Max(1, rt.Height), Format.R8G8B8A8Unorm);

            HalfAlbedo = Wrap(rt.HalfAlbedoImage, rt.HalfAlbedoView, HalfWidth, HalfHeight, Format.R16G16B16A16Sfloat);
            HalfNormal = Wrap(rt.HalfNormalImage, rt.HalfNormalView, HalfWidth, HalfHeight, Format.R16G16B16A16Sfloat);
            HalfVelocity = Wrap(rt.HalfVelocityImage, rt.HalfVelocityView, HalfWidth, HalfHeight, Format.R16G16B16A16Sfloat);
            HalfLinearDepth = Wrap(rt.HalfLinearDepthImage, rt.HalfLinearDepthView, HalfWidth, HalfHeight, Format.R32Sfloat);
            HalfResolveColor = Wrap(rt.HalfResolveColorImage, rt.HalfResolveColorView, HalfWidth, HalfHeight, Format.R16G16B16A16Sfloat);
            HalfLit = Wrap(rt.HalfLitImage, rt.HalfLitView, HalfWidth, HalfHeight, Format.R16G16B16A16Sfloat);

            var mipViews = rt.MainLinearDepthMipViews;
            _linearDepthMipViews = new TextureView[mipViews.Length];
            _mipViewsHost = new TextureVK?[mipViews.Length];
            for (int i = 0; i < mipViews.Length; i++)
            {
                uint mw = Math.Max(1u, Width >> i);
                uint mh = Math.Max(1u, Height >> i);
                var tex = TextureVK.WrapRaw(_api, rt.MainLinearDepthImage, mipViews[i], mw, mh, Format.R32Sfloat, 1,
                    TextureUsage.Sampled | TextureUsage.Storage);
                _mipViewsHost[i] = tex;
                _linearDepthMipViews[i] = tex.DefaultView;
                _owned.Add(tex);
            }
        }

        private Texture Wrap(Image image, ImageView view, uint w, uint h, Format format,
            uint mipLevels = 1, TextureUsage usage = TextureUsage.Sampled | TextureUsage.ColorAttachment, bool depthAspect = false)
        {
            var tex = TextureVK.WrapRaw(_api, image, view, w, h, format, mipLevels, usage, depthAspect);
            _owned.Add(tex);
            return tex;
        }

        private void DisposeWraps()
        {
            for (int i = _owned.Count - 1; i >= 0; i--)
                _owned[i].Dispose();
            _owned.Clear();
            _linearDepthMipViews = Array.Empty<TextureView?>();
            _mipViewsHost = Array.Empty<TextureVK?>();
        }

        public void Dispose()
        {
            DisposeWraps();
        }
    }
}
