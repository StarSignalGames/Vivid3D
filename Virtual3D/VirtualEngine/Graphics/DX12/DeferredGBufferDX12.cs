using System;
using OpenTK.Mathematics;
using Virtual3D.Draw;

namespace Virtual3D.Graphics.DX12
{
    /// <summary>
    /// DX12-owned deferred GBuffer + post targets (HAL textures allocated via GraphicsAPIDX12).
    /// </summary>
    public sealed class DeferredGBufferDX12 : IDeferredGBuffer
    {
        private readonly GraphicsAPIDX12 _api;
        private readonly List<IDisposable> _owned = new();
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
        /// <summary>Full-res cinematic SSR UAV (Color is sampled as input).</summary>
        public Texture SsrColor { get; private set; } = null!;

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
        public TextureView SsrColorView => SsrColor.DefaultView;
        public TextureView HalfAlbedoView => HalfAlbedo.DefaultView;
        public TextureView HalfNormalView => HalfNormal.DefaultView;
        public TextureView HalfVelocityView => HalfVelocity.DefaultView;
        public TextureView HalfLinearDepthView => HalfLinearDepth.DefaultView;
        public TextureView HalfResolveColorView => HalfResolveColor.DefaultView;
        public TextureView HalfLitView => HalfLit.DefaultView;

        public uint LinearDepthMipCount { get; private set; }

        public DeferredGBufferDX12(GraphicsAPIDX12 api)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
        }

        public TextureView? GetLinearDepthMipView(uint mip)
            => mip < (uint)_linearDepthMipViews.Length ? _linearDepthMipViews[mip] : null;

        public void Resize(uint width, uint height)
        {
            width = Math.Max(1u, width);
            height = Math.Max(1u, height);
            if (width == Width && height == Height && Color != null)
                return;

            DisposeOwned();
            Width = width;
            Height = height;
            HalfWidth = Math.Max(1u, width / 2);
            HalfHeight = Math.Max(1u, height / 2);
            Epoch++;

            LinearDepthMipCount = 1;
            uint mipW = width;
            uint mipH = height;
            while (mipW > 1 || mipH > 1)
            {
                LinearDepthMipCount++;
                mipW = Math.Max(1u, mipW / 2);
                mipH = Math.Max(1u, mipH / 2);
                if (LinearDepthMipCount >= 16) break;
            }

            Color = Alloc(width, height, GPUFormat.R16G16B16A16Sfloat, TextureUsage.Sampled | TextureUsage.ColorAttachment | TextureUsage.Storage | TextureUsage.TransferDst | TextureUsage.TransferSrc);
            Albedo = Alloc(width, height, GPUFormat.R16G16B16A16Sfloat, TextureUsage.Sampled | TextureUsage.ColorAttachment);
            Normal = Alloc(width, height, GPUFormat.R16G16B16A16Sfloat, TextureUsage.Sampled | TextureUsage.ColorAttachment);
            Velocity = Alloc(width, height, GPUFormat.R16G16B16A16Sfloat, TextureUsage.Sampled | TextureUsage.ColorAttachment);
            LinearDepth = Alloc(width, height, GPUFormat.R32Sfloat, TextureUsage.Sampled | TextureUsage.Storage | TextureUsage.ColorAttachment, LinearDepthMipCount);
            Vis = Alloc(width, height, GPUFormat.R32G32Uint, TextureUsage.Sampled | TextureUsage.ColorAttachment);
            Depth = Alloc(width, height, GPUFormat.D32Sfloat, TextureUsage.DepthStencil | TextureUsage.Sampled);
            Gtao = Alloc(HalfWidth, HalfHeight, GPUFormat.R16Sfloat, TextureUsage.Sampled | TextureUsage.Storage);
            SdrColor = Alloc(width, height, GPUFormat.R8G8B8A8Unorm, TextureUsage.Sampled | TextureUsage.ColorAttachment | TextureUsage.TransferSrc);
            SsrColor = Alloc(width, height, GPUFormat.R16G16B16A16Sfloat, TextureUsage.Sampled | TextureUsage.Storage | TextureUsage.TransferSrc);

            HalfAlbedo = Alloc(HalfWidth, HalfHeight, GPUFormat.R16G16B16A16Sfloat, TextureUsage.Sampled | TextureUsage.ColorAttachment);
            HalfNormal = Alloc(HalfWidth, HalfHeight, GPUFormat.R16G16B16A16Sfloat, TextureUsage.Sampled | TextureUsage.ColorAttachment);
            HalfVelocity = Alloc(HalfWidth, HalfHeight, GPUFormat.R16G16B16A16Sfloat, TextureUsage.Sampled | TextureUsage.ColorAttachment);
            HalfLinearDepth = Alloc(HalfWidth, HalfHeight, GPUFormat.R32Sfloat, TextureUsage.Sampled | TextureUsage.ColorAttachment);
            HalfResolveColor = Alloc(HalfWidth, HalfHeight, GPUFormat.R16G16B16A16Sfloat, TextureUsage.Sampled | TextureUsage.ColorAttachment | TextureUsage.Storage);
            HalfLit = Alloc(HalfWidth, HalfHeight, GPUFormat.R16G16B16A16Sfloat, TextureUsage.Sampled | TextureUsage.ColorAttachment);

            _linearDepthMipViews = new TextureView[LinearDepthMipCount];
            for (uint i = 0; i < LinearDepthMipCount; i++)
            {
                var view = _api.CreateTextureView(LinearDepth, new TextureViewDesc
                {
                    Format = GPUFormat.R32Sfloat,
                    BaseMipLevel = i,
                    MipCount = 1,
                    BaseArrayLayer = 0,
                    LayerCount = 1
                });
                _linearDepthMipViews[i] = view;
                _owned.Add(view);
            }
        }

        private Texture Alloc(uint w, uint h, GPUFormat format, TextureUsage usage, uint mips = 1)
        {
            var tex = _api.CreateTexture(new TextureDesc
            {
                Width = w,
                Height = h,
                Depth = 1,
                MipLevels = Math.Max(1u, mips),
                ArrayLayers = 1,
                Format = format,
                Usage = usage,
                Dimension = TextureDimension.Tex2D
            });
            _owned.Add(tex);
            return tex;
        }

        private void DisposeOwned()
        {
            for (int i = _owned.Count - 1; i >= 0; i--)
                _owned[i].Dispose();
            _owned.Clear();
            _linearDepthMipViews = Array.Empty<TextureView?>();
        }

        public void Dispose()
        {
            DisposeOwned();
        }
    }

    /// <summary>
    /// DX12 IRenderContext: owns GBuffer, samplers, frame timeline, and immediate execute.
    /// </summary>
    public sealed class RenderContextDX12 : IRenderContext, IDisposable
    {
        private readonly GraphicsAPIDX12 _api;
        private readonly DeferredGBufferDX12 _gbuffer;
        private readonly Sampler _linear;
        private readonly Sampler _nearest;
        private readonly Sampler _hiz;
        private readonly TimelineSemaphoreDX12 _timeline;
        private readonly Fence[] _ppFences;
        private bool _disposed;

        public static RenderContextDX12? Current { get; private set; }

        public GraphicsAPI Graphics => _api;
        public IDeferredGBuffer GBuffer => _gbuffer;
        public DeferredGBufferDX12 Deferred => _gbuffer;
        public Sampler LinearSampler => _linear;
        public Sampler NearestSampler => _nearest;
        public Sampler HiZSampler => _hiz;
        public GPUBuffer? LightBuffer { get; set; }
        public DescriptorSet? TextureTableSet { get; set; }
        public DescriptorSetLayout? TextureTableLayout { get; set; }

        public Matrix4 PrevViewProj { get; set; }
        public Matrix4 PrevView { get; set; }
        public Vector3 PrevCamPos { get; set; }
        public Vector3 CurrentCamPos { get; set; }

        public TimelineSemaphore FrameTimelineSemaphore => _timeline;

        public RenderContextDX12(GraphicsAPIDX12 api, uint width, uint height)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            _gbuffer = new DeferredGBufferDX12(api);
            _gbuffer.Resize(width, height);

            _linear = api.CreateSampler(new SamplerDesc
            {
                MagFilter = FilterMode.Linear,
                MinFilter = FilterMode.Linear,
                MipFilter = FilterMode.Linear,
                AddressU = AddressMode.ClampToEdge,
                AddressV = AddressMode.ClampToEdge,
                AddressW = AddressMode.ClampToEdge
            });
            _nearest = api.CreateSampler(new SamplerDesc
            {
                MagFilter = FilterMode.Nearest,
                MinFilter = FilterMode.Nearest,
                MipFilter = FilterMode.Nearest,
                AddressU = AddressMode.ClampToEdge,
                AddressV = AddressMode.ClampToEdge,
                AddressW = AddressMode.ClampToEdge
            });
            _hiz = api.CreateSampler(new SamplerDesc
            {
                MagFilter = FilterMode.Nearest,
                MinFilter = FilterMode.Nearest,
                MipFilter = FilterMode.Nearest,
                AddressU = AddressMode.ClampToEdge,
                AddressV = AddressMode.ClampToEdge,
                AddressW = AddressMode.ClampToEdge
            });

            _timeline = new TimelineSemaphoreDX12(api.Device, 0);
            _ppFences = new Fence[Math.Max(1, (int)api.MaxFramesInFlight)];
            for (int i = 0; i < _ppFences.Length; i++)
                _ppFences[i] = api.CreateFence(new FenceDesc { Signaled = true });

            Current = this;
        }

        private Tex2D? _sdrOutputTex;

        public Tex2D SdrOutputTex
        {
            get
            {
                var gb = _gbuffer;
                if (_sdrOutputTex == null || _sdrOutputTex.Width != (int)gb.Width || _sdrOutputTex.Height != (int)gb.Height
                    || !ReferenceEquals(_sdrOutputTex.HalTexture, gb.SdrColor))
                {
                    _sdrOutputTex?.Dispose();
                    _sdrOutputTex = new Tex2D(gb.SdrColor);
                }
                return _sdrOutputTex;
            }
        }

        public Fence? GetPostProcessFence(int frameIndex)
        {
            if (_ppFences.Length == 0) return null;
            int idx = frameIndex % _ppFences.Length;
            if (idx < 0) idx += _ppFences.Length;
            return _ppFences[idx];
        }

        public ulong GetRenderFinishedTimelineValue(int frameIndex)
            => _timeline.CompletedValue;

        public void ExecuteImmediate(Action<CommandBuffer> record) => _api.ExecuteImmediate(QueueKind.Graphics, record);

        public void Resize(uint width, uint height) => _gbuffer.Resize(width, height);

        public void Dispose()
        {
            if (_disposed) return;
            if (ReferenceEquals(Current, this))
                Current = null;
            _sdrOutputTex?.Dispose();
            _sdrOutputTex = null;
            LightBuffer?.Dispose();
            foreach (var f in _ppFences) f.Dispose();
            _timeline.Dispose();
            _hiz.Dispose();
            _nearest.Dispose();
            _linear.Dispose();
            _gbuffer.Dispose();
            _disposed = true;
        }
    }
}
