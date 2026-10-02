using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;
using Silk.NET.DXGI;
using DxFormat = Silk.NET.DXGI.Format;

namespace Virtual3D.Graphics.DX12
{
    /// <summary>
    /// Direct3D 12 GraphicsAPI implementation (Silk.NET.Direct3D12 / DXGI).
    /// DeviceHandle is ID3D12Device*; InstanceHandle is IDXGIFactory4*.
    /// </summary>
    public unsafe sealed class GraphicsAPIDX12 : GraphicsAPI
    {
        private const uint DxgiUsageRenderTargetOutput = 0x00000020;
        private const uint SwapChainBufferCount = 3;
        private const uint RtvHeapCapacity = 256;
        private const uint DsvHeapCapacity = 64;
        private const uint CbvSrvUavHeapCapacity = 8192;
        private const uint SamplerHeapCapacity = 2048;

        private D3D12 _d3d12 = null!;
        private DXGI _dxgi = null!;
        private ComPtr<IDXGIFactory4> _factory;
        private ComPtr<ID3D12Device10> _device;
        private ComPtr<ID3D12CommandQueue> _queue;
        private ComPtr<IDXGISwapChain3> _swapchain;
        private ComPtr<ID3D12InfoQueue> _infoQueue;

        private ComPtr<ID3D12Resource>[] _backBuffers = Array.Empty<ComPtr<ID3D12Resource>>();
        private DescriptorAllocation[] _backBufferRtvs = Array.Empty<DescriptorAllocation>();
        private ResourceStates[] _backBufferStates = Array.Empty<ResourceStates>();
        private readonly Dictionary<nuint, int> _rtvPtrToBackBuffer = new();

        private ComPtr<ID3D12Fence> _frameFence;
        private System.Threading.ManualResetEvent _frameFenceEvent = new(false);
        private ulong _nextFenceValue = 1;
        private ulong[] _frameSlotFenceValues = Array.Empty<ulong>();

        private DescriptorHeapAllocatorDX12? _rtvHeap;
        private DescriptorHeapAllocatorDX12? _dsvHeap;
        private DescriptorHeapAllocatorDX12? _cbvSrvUavHeap;
        private DescriptorHeapAllocatorDX12? _samplerHeap;

        private NativeWindowHandle _window;
        private uint _width;
        private uint _height;
        private uint _maxFramesInFlight = 3;
        private uint _currentBackBufferIndex;
        private bool _initialized;
        private bool _disposed;
        private bool _debugLayerEnabled;

        private TimelineSemaphoreDX12? _frameTimelineSemaphore;
        private FrameTimelineDX12? _frameTimeline;

        // Transient root-CBV scratch for large "push constants" (256-byte aligned bump allocator).
        private const ulong PushCbvRingSize = 1024 * 1024;
        private ComPtr<ID3D12Resource> _pushCbvRing;
        private void* _pushCbvMapped;
        private ulong _pushCbvOffset;
        private readonly object _pushCbvLock = new();

        internal D3D12 D3D12Api => _d3d12;
        internal ComPtr<ID3D12Device10> Device => _device;
        internal ComPtr<ID3D12CommandQueue> Queue => _queue;
        internal DescriptorHeapAllocatorDX12 RtvHeap => _rtvHeap!;
        internal DescriptorHeapAllocatorDX12 DsvHeap => _dsvHeap!;
        internal DescriptorHeapAllocatorDX12 CbvSrvUavHeap => _cbvSrvUavHeap!;
        internal DescriptorHeapAllocatorDX12 SamplerHeap => _samplerHeap!;

        public override GraphicsBackend Backend => GraphicsBackend.DX12;
        public override nint DeviceHandle => (nint)_device.Handle;
        public override nint InstanceHandle => (nint)_factory.Handle;
        public override uint FramebufferWidth => _width;
        public override uint FramebufferHeight => _height;
        public override uint MaxFramesInFlight => _maxFramesInFlight;
        public override uint CurrentFrameIndex => _currentBackBufferIndex;

        public override GraphicsDeviceCaps Caps => new GraphicsDeviceCaps
        {
            AsyncCompute = false,
            RayTracing = false,
            MeshShaders = false,
            ExtendedDynamicState = true,
            VariableRateShading = false,
            TimelineSemaphores = true,
            PushDescriptors = false,
            ShaderDeviceAddress = true
        };

        public override bool HasAsyncCompute => false;

        public override FrameTimeline FrameSync => _frameTimeline ?? throw new InvalidOperationException("GraphicsAPIDX12 is not initialized.");

        public override ColorTargetInfo CurrentColorTarget
        {
            get
            {
                if (_backBufferRtvs.Length == 0)
                    throw new InvalidOperationException("DX12 swapchain has no backbuffer RTVs.");
                uint idx = _currentBackBufferIndex % (uint)_backBufferRtvs.Length;
                return new ColorTargetInfo
                {
                    ViewHandle = (nint)_backBufferRtvs[idx].Cpu.Ptr,
                    Width = _width,
                    Height = _height
                };
            }
        }

        public override ColorTargetInfo GetSwapchainColorTarget(uint imageIndex) => new ColorTargetInfo
        {
            ViewHandle = (nint)_backBufferRtvs[imageIndex % (uint)_backBufferRtvs.Length].Cpu.Ptr,
            Width = _width,
            Height = _height
        };

        public override void Initialize(NativeWindowHandle window, in SwapchainDesc swapchain)
        {
            ThrowIfDisposed();
            if (_initialized)
                throw new InvalidOperationException("GraphicsAPIDX12 is already initialized.");

            _window = window;
            _width = Math.Max(1u, swapchain.Width);
            _height = Math.Max(1u, swapchain.Height);
            // Must match swapchain buffer count so per-frame UI VBOs/CBs align with backbuffer fencing.
            _maxFramesInFlight = SwapChainBufferCount;

            _d3d12 = D3D12.GetApi();
            _dxgi = DXGI.GetApi();

            uint factoryFlags = 0;
            DX12Debug.TryEnableDebugLayer(_d3d12, out _debugLayerEnabled, ref factoryFlags);

            int hr = _dxgi.CreateDXGIFactory2(factoryFlags, out _factory);
            SilkMarshal.ThrowHResult(hr);

            using var adapter = PickAdapter();
            // Prefer 12_1 / 12_0 for SM 6.6 shaders (compute derivatives, bindless). Fall back to 11_0.
            ComPtr<ID3D12Device> deviceBase = default;
            hr = _d3d12.CreateDevice(adapter, Silk.NET.Core.Native.D3DFeatureLevel.Level121, out deviceBase);
            if (hr < 0)
                hr = _d3d12.CreateDevice(adapter, Silk.NET.Core.Native.D3DFeatureLevel.Level120, out deviceBase);
            if (hr < 0)
                hr = _d3d12.CreateDevice(adapter, Silk.NET.Core.Native.D3DFeatureLevel.Level110, out deviceBase);
            SilkMarshal.ThrowHResult(hr);
            Console.WriteLine($"[GraphicsAPIDX12] Device created (adapter ok, SM 6.6 shader target).");
            hr = deviceBase.Handle->QueryInterface(out _device);
            deviceBase.Dispose();
            SilkMarshal.ThrowHResult(hr);

            if (_debugLayerEnabled)
                _infoQueue = DX12Debug.TryAttachInfoQueue(_device.Handle, breakOnError: true);

            var queueDesc = new CommandQueueDesc
            {
                Type = CommandListType.CommandListTypeDirect,
                Priority = 0,
                Flags = CommandQueueFlags.CommandQueueFlagNone,
                NodeMask = 0
            };
            hr = _device.CreateCommandQueue(&queueDesc, out _queue);
            SilkMarshal.ThrowHResult(hr);

            _rtvHeap = new DescriptorHeapAllocatorDX12(_device, DescriptorHeapType.DescriptorHeapTypeRtv, RtvHeapCapacity, false);
            _dsvHeap = new DescriptorHeapAllocatorDX12(_device, DescriptorHeapType.DescriptorHeapTypeDsv, DsvHeapCapacity, false);
            _cbvSrvUavHeap = new DescriptorHeapAllocatorDX12(_device, DescriptorHeapType.DescriptorHeapTypeCbvSrvUav, CbvSrvUavHeapCapacity, true);
            _samplerHeap = new DescriptorHeapAllocatorDX12(_device, DescriptorHeapType.DescriptorHeapTypeSampler, SamplerHeapCapacity, true);

            hr = _device.CreateFence(0, FenceFlags.FenceFlagNone, out _frameFence);
            SilkMarshal.ThrowHResult(hr);

            _frameSlotFenceValues = new ulong[SwapChainBufferCount];
            _frameTimelineSemaphore = new TimelineSemaphoreDX12(_device, 0);
            _frameTimeline = new FrameTimelineDX12(_frameTimelineSemaphore, (int)_maxFramesInFlight);

            CreateSwapchain();

            EnsurePushCbvRing();

            _initialized = true;
        }

        /// <summary>Dump D3D12 InfoQueue messages (no-op if debug layer was not enabled).</summary>
        public void DumpDebugMessages(string reason) => DX12Debug.DumpInfoQueue(_infoQueue, reason);

        private void EnsurePushCbvRing()
        {
            if (_pushCbvRing.Handle != null)
                return;

            var heapProps = new HeapProperties { Type = Silk.NET.Direct3D12.HeapType.HeapTypeUpload };
            var desc = new ResourceDesc
            {
                Dimension = ResourceDimension.ResourceDimensionBuffer,
                Alignment = 0,
                Width = PushCbvRingSize,
                Height = 1,
                DepthOrArraySize = 1,
                MipLevels = 1,
                Format = DxFormat.FormatUnknown,
                SampleDesc = new SampleDesc(1, 0),
                Layout = TextureLayout.TextureLayoutRowMajor,
                Flags = ResourceFlags.ResourceFlagNone
            };
            int hr = _device.CreateCommittedResource(
                &heapProps, HeapFlags.HeapFlagNone, &desc,
                ResourceStates.ResourceStateGenericRead, null, out _pushCbvRing);
            SilkMarshal.ThrowHResult(hr);

            void* mapped = null;
            _pushCbvRing.Handle->Map(0, (Silk.NET.Direct3D12.Range*)null, &mapped);
            _pushCbvMapped = mapped;
            _pushCbvOffset = 0;
        }

        /// <summary>Reset the transient push-CBV bump pointer (safe after the prior GPU frame has completed).</summary>
        internal void ResetPushCbvBump()
        {
            lock (_pushCbvLock)
                _pushCbvOffset = 0;
        }

        /// <summary>
        /// Copy <paramref name="sizeBytes"/> of push data into the upload ring (256-aligned) and
        /// return a GPU virtual address suitable for Set*RootConstantBufferView.
        /// </summary>
        internal ulong WriteTransientRootCbv(void* data, uint sizeBytes)
        {
            EnsurePushCbvRing();
            uint aligned = (Math.Max(1u, sizeBytes) + 255u) & ~255u;
            ulong offset;
            lock (_pushCbvLock)
            {
                if (_pushCbvOffset + aligned > PushCbvRingSize)
                    _pushCbvOffset = 0;
                offset = _pushCbvOffset;
                _pushCbvOffset += aligned;
            }

            Buffer.MemoryCopy(data, (byte*)_pushCbvMapped + offset, aligned, sizeBytes);
            // Zero pad to aligned size so leftover bytes are deterministic.
            if (aligned > sizeBytes)
                new Span<byte>((byte*)_pushCbvMapped + offset + sizeBytes, (int)(aligned - sizeBytes)).Clear();

            return _pushCbvRing.Handle->GetGPUVirtualAddress() + offset;
        }

        private ComPtr<IDXGIAdapter1> PickAdapter()
        {
            ComPtr<IDXGIAdapter1> fallback = default;
            bool haveFallback = false;

            for (uint i = 0; ; i++)
            {
                ComPtr<IDXGIAdapter1> adapter = default;
                int hr = _factory.Handle->EnumAdapters1(i, ref adapter);
                if (hr < 0)
                    break;

                AdapterDesc1 desc;
                adapter.Handle->GetDesc1(&desc);
                bool isSoftware = ((AdapterFlag)desc.Flags & AdapterFlag.AdapterFlagSoftware) != 0;

                if (!isSoftware)
                {
                    if (haveFallback)
                        fallback.Dispose();
                    return adapter;
                }

                if (!haveFallback)
                {
                    fallback = adapter;
                    haveFallback = true;
                }
                else
                {
                    adapter.Dispose();
                }
            }

            if (haveFallback)
                return fallback;

            throw new InvalidOperationException("No DXGI adapter available for Direct3D 12.");
        }

        private void CreateSwapchain()
        {
            var desc = new SwapChainDesc1
            {
                Width = _width,
                Height = _height,
                Format = DxFormat.FormatR8G8B8A8Unorm,
                Stereo = false,
                SampleDesc = new SampleDesc(1, 0),
                BufferUsage = DxgiUsageRenderTargetOutput,
                BufferCount = SwapChainBufferCount,
                Scaling = Scaling.ScalingStretch,
                SwapEffect = SwapEffect.SwapEffectFlipDiscard,
                AlphaMode = Silk.NET.DXGI.AlphaMode.AlphaModeUnspecified,
                Flags = 0
            };

            IDXGISwapChain1* rawSwapchain1 = null;
            int hr = _factory.Handle->CreateSwapChainForHwnd(
                (IUnknown*)_queue.Handle,
                _window.Handle,
                &desc,
                null,
                null,
                &rawSwapchain1);
            SilkMarshal.ThrowHResult(hr);

            ComPtr<IDXGISwapChain1> swapchain1 = default;
            swapchain1.Handle = rawSwapchain1;

            hr = swapchain1.Handle->QueryInterface(out _swapchain);
            SilkMarshal.ThrowHResult(hr);
            swapchain1.Dispose();

            CreateBackBufferViews();
            _currentBackBufferIndex = _swapchain.Handle->GetCurrentBackBufferIndex();
        }

        private void CreateBackBufferViews()
        {
            ReleaseBackBufferViews();

            _backBuffers = new ComPtr<ID3D12Resource>[SwapChainBufferCount];
            _backBufferRtvs = new DescriptorAllocation[SwapChainBufferCount];
            _backBufferStates = new ResourceStates[SwapChainBufferCount];

            for (uint i = 0; i < SwapChainBufferCount; i++)
            {
                ComPtr<ID3D12Resource> resource = default;
                int hr = _swapchain.Handle->GetBuffer(i, out resource);
                SilkMarshal.ThrowHResult(hr);
                _backBuffers[i] = resource;

                var alloc = _rtvHeap!.Allocate();
                _backBufferRtvs[i] = alloc;
                _backBufferStates[i] = ResourceStates.ResourceStateCommon;

                var rtvDesc = new RenderTargetViewDesc
                {
                    Format = DxFormat.FormatR8G8B8A8Unorm,
                    ViewDimension = RtvDimension.RtvDimensionTexture2D
                };
                rtvDesc.Anonymous.Texture2D.MipSlice = 0;
                rtvDesc.Anonymous.Texture2D.PlaneSlice = 0;
                _device.Handle->CreateRenderTargetView(resource.Handle, &rtvDesc, alloc.Cpu);

                _rtvPtrToBackBuffer[alloc.Cpu.Ptr] = (int)i;
            }
        }

        private void ReleaseBackBufferViews()
        {
            for (int i = 0; i < _backBuffers.Length; i++)
                _backBuffers[i].Dispose();
            foreach (var alloc in _backBufferRtvs)
                _rtvHeap?.Free(alloc);
            _rtvPtrToBackBuffer.Clear();
            _backBuffers = Array.Empty<ComPtr<ID3D12Resource>>();
            _backBufferRtvs = Array.Empty<DescriptorAllocation>();
            _backBufferStates = Array.Empty<ResourceStates>();
        }

        /// <summary>
        /// Returns the current resource state / raw resource pointer for a swapchain RTV handle so
        /// <see cref="CommandBufferDX12"/> can transition it correctly on Begin/EndColorPass.
        /// Returns false for offscreen / non-swapchain view handles.
        /// </summary>
        internal bool TryGetBackBuffer(nint rtvHandle, out ID3D12Resource* resource, out int index)
        {
            if (_rtvPtrToBackBuffer.TryGetValue((nuint)rtvHandle, out int idx))
            {
                resource = _backBuffers[idx].Handle;
                index = idx;
                return true;
            }
            resource = null;
            index = -1;
            return false;
        }

        internal ResourceStates GetBackBufferState(int index) => _backBufferStates[index];
        internal void SetBackBufferState(int index, ResourceStates state) => _backBufferStates[index] = state;

        public override void ResizeSwapchain(uint width, uint height)
        {
            EnsureInitialized();
            width = Math.Max(1u, width);
            height = Math.Max(1u, height);
            if (width == _width && height == _height && _backBuffers.Length > 0)
                return;

            WaitIdle();

            _width = width;
            _height = height;

            ReleaseBackBufferViews();
            int hr = _swapchain.Handle->ResizeBuffers(SwapChainBufferCount, _width, _height, DxFormat.FormatR8G8B8A8Unorm, 0);
            SilkMarshal.ThrowHResult(hr);
            CreateBackBufferViews();
            _currentBackBufferIndex = _swapchain.Handle->GetCurrentBackBufferIndex();
        }

        public override bool BeginFrame()
        {
            EnsureInitialized();

            _currentBackBufferIndex = _swapchain.Handle->GetCurrentBackBufferIndex();
            ulong waitValue = _frameSlotFenceValues[_currentBackBufferIndex % _frameSlotFenceValues.Length];
            WaitFrameFence(waitValue);
            _frameTimeline?.BeginFrameSlot((int)_currentBackBufferIndex);
            // DXGI FlipDiscard leaves the acquired backbuffer undefined; UI must clear once per frame
            // (Vulkan clears in TransitionSwapchainImage). Without this, hover layout shifts expose
            // garbage pixels that look like controls flickering.
            BackBufferNeedsClear = true;
            return true;
        }

        /// <summary>True until the first swapchain color pass this frame consumes the clear.</summary>
        internal bool BackBufferNeedsClear { get; private set; }

        /// <summary>Returns whether the caller should clear the backbuffer, then clears the flag.</summary>
        internal bool ConsumeBackBufferClear()
        {
            if (!BackBufferNeedsClear)
                return false;
            BackBufferNeedsClear = false;
            return true;
        }

        /// <summary>Blocks until the main frame fence reaches <paramref name="value"/> (0 = no-op).</summary>
        internal void WaitForFenceValue(ulong value) => WaitFrameFence(value);

        private void WaitFrameFence(ulong value)
        {
            if (value == 0 || _frameFence.Handle->GetCompletedValue() >= value)
                return;
            _frameFenceEvent.Reset();
            _frameFence.Handle->SetEventOnCompletion(value, (void*)_frameFenceEvent.SafeWaitHandle.DangerousGetHandle());
            // Bound wait so a GPU hang surfaces as a timeout instead of freezing the editor forever.
            if (!_frameFenceEvent.WaitOne(TimeSpan.FromSeconds(8)))
            {
                DX12Debug.DumpInfoQueue(_infoQueue, "FenceTimeout8s");
                DX12Debug.ReportDeviceRemoved(_device.Handle, _infoQueue, unchecked((int)0x887A0005));
                throw new TimeoutException($"DX12 GPU fence wait timed out after 8s (waiting for {value}, completed={_frameFence.Handle->GetCompletedValue()}).");
            }
        }

        public override void Submit(CommandBuffer commandBuffer)
        {
            EnsureInitialized();
            var cmd = (CommandBufferDX12)commandBuffer;
            var list = cmd.NativeList;
            ID3D12CommandList* asList = (ID3D12CommandList*)list.Handle;
            _queue.Handle->ExecuteCommandLists(1, &asList);

            ulong signalValue = _nextFenceValue++;
            _queue.Handle->Signal(_frameFence.Handle, signalValue);
            cmd.LastSubmittedFenceValue = signalValue;
            _frameSlotFenceValues[_currentBackBufferIndex % _frameSlotFenceValues.Length] = signalValue;
        }

        public override void Submit(in SubmitInfo info)
        {
            EnsureInitialized();
            var cmd = (CommandBufferDX12)info.CommandBuffer;
            var list = cmd.NativeList;
            ID3D12CommandList* asList = (ID3D12CommandList*)list.Handle;

            if (info.Waits != null)
            {
                foreach (var wait in info.Waits)
                {
                    if (wait.Timeline is TimelineSemaphoreDX12 tl)
                        tl.Wait(wait.Value);
                }
            }

            _queue.Handle->ExecuteCommandLists(1, &asList);

            ulong signalValue = _nextFenceValue++;
            _queue.Handle->Signal(_frameFence.Handle, signalValue);
            cmd.LastSubmittedFenceValue = signalValue;
            _frameSlotFenceValues[_currentBackBufferIndex % _frameSlotFenceValues.Length] = signalValue;

            if (info.Signals != null)
            {
                foreach (var signal in info.Signals)
                {
                    if (signal.Timeline is TimelineSemaphoreDX12 tl)
                        tl.SignalOnQueue(_queue, signal.Value == 0 ? signalValue : signal.Value);
                }
            }

            if (info.CpuFence is FenceDX12 cpuFence)
            {
                _queue.Handle->Signal(cpuFence.Handle.Handle, 1);
            }
        }

        public override void EndFrame()
        {
            EnsureInitialized();
            int hr = _swapchain.Handle->Present(1, 0);
            if (hr < 0)
            {
                DX12Debug.ReportDeviceRemoved(_device.Handle, _infoQueue, hr);
                SilkMarshal.ThrowHResult(hr);
            }
            _currentBackBufferIndex = _swapchain.Handle->GetCurrentBackBufferIndex();
        }

        public override void WaitIdle()
        {
            EnsureInitialized();
            ulong value = _nextFenceValue++;
            _queue.Handle->Signal(_frameFence.Handle, value);
            WaitFrameFence(value);
        }

        public override void WaitFence(Fence fence, ulong timeoutNs = ulong.MaxValue)
        {
            var f = (FenceDX12)fence;
            uint timeoutMs = timeoutNs == ulong.MaxValue ? uint.MaxValue : (uint)Math.Min(timeoutNs / 1_000_000ul, uint.MaxValue);
            f.Wait(1, timeoutMs);
        }

        public override bool IsFenceSignaled(Fence fence)
        {
            // DX12 CPU fences used by this HAL are treated as ready; WaitFence is a no-op reset path.
            _ = fence;
            return true;
        }

        public override void ResetFence(Fence fence)
        {
            // D3D12 fences don't need an explicit reset the way Vulkan fences do; nothing to do here.
            _ = fence;
        }

        public override void WaitTimeline(TimelineSemaphore semaphore, ulong value)
        {
            ((TimelineSemaphoreDX12)semaphore).Wait(value);
        }

        public override void ExecuteImmediate(QueueKind queue, Action<CommandBuffer> record)
        {
            EnsureInitialized();
            using var pool = new CommandPoolDX12(this, queue);
            var cmd = (CommandBufferDX12)pool.AllocatePrimary();
            cmd.Begin();
            record(cmd);
            cmd.End();
            Submit(cmd);
            WaitFrameFence(cmd.LastSubmittedFenceValue);
            cmd.Dispose();
        }

        public override void ExecuteComputeAndWait(Action<CommandBuffer> record, QueueKind queue = QueueKind.Compute)
        {
            // DX12 path: submit and wait on that command list's fence value (no full-device idle beyond the queue signal).
            EnsureInitialized();
            using var pool = new CommandPoolDX12(this, queue);
            var cmd = (CommandBufferDX12)pool.AllocatePrimary();
            cmd.Begin();
            record(cmd);
            cmd.End();
            Submit(cmd);
            WaitFrameFence(cmd.LastSubmittedFenceValue);
            cmd.Dispose();
        }

        public override CommandBuffer CreateCommandBuffer()
        {
            EnsureInitialized();
            ComPtr<ID3D12CommandAllocator> allocator = default;
            int hr = _device.CreateCommandAllocator(CommandListType.CommandListTypeDirect, out allocator);
            SilkMarshal.ThrowHResult(hr);
            return CreateCommandListFromAllocator(allocator, QueueKind.Graphics, ownsAllocator: true);
        }

        internal CommandBufferDX12 CreateCommandListFromAllocator(ComPtr<ID3D12CommandAllocator> allocator, QueueKind queue, bool ownsAllocator = false)
        {
            var type = queue == QueueKind.Compute ? CommandListType.CommandListTypeCompute : CommandListType.CommandListTypeDirect;
            ComPtr<ID3D12GraphicsCommandList> list = default;
            int hr = _device.CreateCommandList(0, type, allocator, default(ComPtr<ID3D12PipelineState>), out list);
            SilkMarshal.ThrowHResult(hr);
            list.Handle->Close();
            return new CommandBufferDX12(this, allocator, list, ownsAllocator);
        }

        public override GPUBuffer CreateBuffer(ulong sizeBytes, GPUBufferUsage usage, GPUMemoryUsage memory)
        {
            EnsureInitialized();
            if (sizeBytes == 0)
                throw new ArgumentOutOfRangeException(nameof(sizeBytes));
            return new GPUBufferDX12(this, sizeBytes, usage, memory);
        }

        public override Texture CreateTexture2D(uint width, uint height)
            => CreateTexture2D(width, height, generateMips: false);

        public Texture CreateTexture2D(uint width, uint height, bool generateMips)
        {
            EnsureInitialized();
            uint mips = 1;
            if (generateMips)
            {
                uint m = Math.Max(width, height);
                mips = (uint)Math.Floor(Math.Log2(m)) + 1;
            }
            return new TextureDX12(this, new TextureDesc
            {
                Width = width,
                Height = height,
                Depth = 1,
                MipLevels = mips,
                ArrayLayers = 1,
                Format = GPUFormat.R8G8B8A8Unorm,
                Usage = TextureUsage.Sampled | TextureUsage.TransferDst,
                Dimension = TextureDimension.Tex2D
            });
        }

        public override PipelineState Create2DPipeline(PipelineKind2D kind)
        {
            EnsureInitialized();
            return new PipelineStateDX12(this, kind);
        }

        public override GPUBuffer CreateBuffer(in BufferDesc desc)
        {
            EnsureInitialized();
            var usage = desc.Usage.HasFlag(GPUBufferUsageFlags.Index) ? GPUBufferUsage.Index
                : desc.Usage.HasFlag(GPUBufferUsageFlags.Uniform) ? GPUBufferUsage.Uniform
                : (desc.Usage & GPUBufferUsageFlags.Staging) == GPUBufferUsageFlags.Staging ? GPUBufferUsage.Staging
                : GPUBufferUsage.Vertex;
            return new GPUBufferDX12(this, desc.SizeBytes, usage, desc.Memory) { UsageFlagsOverride = desc.Usage };
        }

        public override Texture CreateTexture(in TextureDesc desc)
        {
            EnsureInitialized();
            return new TextureDX12(this, desc);
        }

        public override TextureView CreateTextureView(Texture texture, in TextureViewDesc desc)
        {
            EnsureInitialized();
            return new TextureViewDX12(this, (TextureDX12)texture, desc);
        }

        public override Sampler CreateSampler(in SamplerDesc desc)
        {
            EnsureInitialized();
            return new SamplerDX12(this, desc);
        }

        public override Fence CreateFence(in FenceDesc desc)
        {
            EnsureInitialized();
            return new FenceDX12(_device, desc.Signaled);
        }

        public override TimelineSemaphore CreateTimelineSemaphore()
        {
            EnsureInitialized();
            return new TimelineSemaphoreDX12(_device);
        }

        public override CommandPool CreateCommandPool(QueueKind queue, bool resettable = true)
        {
            EnsureInitialized();
            _ = resettable;
            return new CommandPoolDX12(this, queue);
        }

        public override ShaderModule CreateShaderModule(ReadOnlySpan<byte> bytecode)
        {
            EnsureInitialized();
            return new ShaderModuleDX12(bytecode);
        }

        public override DescriptorSetLayout CreateDescriptorSetLayout(ReadOnlySpan<DescriptorBinding> bindings)
        {
            EnsureInitialized();
            return new DescriptorSetLayoutDX12(bindings);
        }

        public override DescriptorPool CreateDescriptorPool(in DescriptorPoolDesc desc)
        {
            EnsureInitialized();
            return new DescriptorPoolDX12(this, desc);
        }

        public override void UpdateDescriptorSet(DescriptorSet set, ReadOnlySpan<DescriptorWrite> writes)
        {
            EnsureInitialized();
            var dxSet = (DescriptorSetDX12)set;
            foreach (var write in writes)
            {
                if (write.Type == DescriptorType.Sampler)
                {
                    if (!dxSet.Layout.SamplerOffsets.TryGetValue(write.Binding, out uint offset))
                        continue;
                    var dst = dxSet.SamplerAllocs[offset + write.ArrayElement];
                    // Shader-visible sampler heaps are CPU-write-only — CreateSampler into the slot.
                    if (write.Sampler is SamplerDX12 samplerDx)
                        samplerDx.CreateInto(dst.Cpu);
                    else
                        throw new InvalidOperationException(
                            $"DX12 descriptor write binding {write.Binding}: Sampler requires a SamplerDX12 instance.");
                }
                else
                {
                    if (!dxSet.Layout.CbvSrvUavOffsets.TryGetValue(write.Binding, out uint offset))
                        continue;
                    var dst = dxSet.CbvSrvUavAllocs[offset + write.ArrayElement];

                    if (write.Type is DescriptorType.UniformBuffer or DescriptorType.StorageBuffer)
                    {
                        ulong address = write.Buffer is GPUBufferDX12 bufDx
                            ? bufDx.GpuVirtualAddress + write.BufferOffset
                            : 0;
                        ulong range = write.BufferRange != 0 ? write.BufferRange : (write.Buffer?.SizeBytes ?? 0);
                        if (write.Type == DescriptorType.UniformBuffer)
                        {
                            var cbvDesc = new ConstantBufferViewDesc
                            {
                                BufferLocation = address,
                                SizeInBytes = (uint)((range + 255ul) & ~255ul)
                            };
                            _device.Handle->CreateConstantBufferView(&cbvDesc, dst.Cpu);
                        }
                        else if (write.Writable)
                        {
                            ID3D12Resource* res = write.Buffer is GPUBufferDX12 bufDxUav ? bufDxUav.Resource.Handle : null;
                            uint stride = write.StructureStride;
                            var uavDesc = new UnorderedAccessViewDesc
                            {
                                Format = stride == 0 ? DxFormat.FormatR32Typeless : DxFormat.FormatUnknown,
                                ViewDimension = UavDimension.UavDimensionBuffer
                            };
                            if (stride == 0)
                            {
                                uavDesc.Anonymous.Buffer.FirstElement = write.BufferOffset / 4;
                                uavDesc.Anonymous.Buffer.NumElements = (uint)(range / 4);
                                uavDesc.Anonymous.Buffer.StructureByteStride = 0;
                                uavDesc.Anonymous.Buffer.CounterOffsetInBytes = 0;
                                uavDesc.Anonymous.Buffer.Flags = BufferUavFlags.BufferUavFlagRaw;
                            }
                            else
                            {
                                uavDesc.Anonymous.Buffer.FirstElement = stride > 0 ? write.BufferOffset / stride : 0;
                                uavDesc.Anonymous.Buffer.NumElements = stride > 0 ? (uint)(range / stride) : 0;
                                uavDesc.Anonymous.Buffer.StructureByteStride = stride;
                                uavDesc.Anonymous.Buffer.CounterOffsetInBytes = 0;
                                uavDesc.Anonymous.Buffer.Flags = BufferUavFlags.BufferUavFlagNone;
                            }
                            _device.Handle->CreateUnorderedAccessView(res, null, &uavDesc, dst.Cpu);
                        }
                        else
                        {
                            ID3D12Resource* res = write.Buffer is GPUBufferDX12 bufDx2 ? bufDx2.Resource.Handle : null;
                            uint stride = write.StructureStride;
                            var srvDesc = new ShaderResourceViewDesc
                            {
                                Format = stride == 0 ? DxFormat.FormatR32Typeless : DxFormat.FormatUnknown,
                                ViewDimension = SrvDimension.SrvDimensionBuffer,
                                Shader4ComponentMapping = 0x1688
                            };
                            if (stride == 0)
                            {
                                srvDesc.Anonymous.Buffer.FirstElement = write.BufferOffset / 4;
                                srvDesc.Anonymous.Buffer.NumElements = (uint)(range / 4);
                                srvDesc.Anonymous.Buffer.StructureByteStride = 0;
                                srvDesc.Anonymous.Buffer.Flags = BufferSrvFlags.BufferSrvFlagRaw;
                            }
                            else
                            {
                                srvDesc.Anonymous.Buffer.FirstElement = write.BufferOffset / stride;
                                srvDesc.Anonymous.Buffer.NumElements = (uint)(range / stride);
                                srvDesc.Anonymous.Buffer.StructureByteStride = stride;
                                srvDesc.Anonymous.Buffer.Flags = BufferSrvFlags.BufferSrvFlagNone;
                            }
                            _device.Handle->CreateShaderResourceView(res, &srvDesc, dst.Cpu);
                        }
                    }
                    else
                    {
                        // Shader-visible CBV_SRV_UAV heaps are CPU-write-only: never CopyDescriptors
                        // from texture SRV/UAV slots — recreate the view into the set's descriptor.
                        TextureViewDX12? viewDx = write.ImageView as TextureViewDX12;
                        if (viewDx == null && write.ImageView is TextureView tv && tv.Texture is TextureDX12 texFallback)
                        {
                            // Prefer Sampled/Storage when a non-DX12 view type somehow appears.
                            viewDx = (write.Type == DescriptorType.StorageImage
                                ? texFallback.StorageView
                                : texFallback.SampledView) as TextureViewDX12;
                        }
                        if (viewDx == null)
                        {
                            throw new InvalidOperationException(
                                $"DX12 descriptor write binding {write.Binding}: {write.Type} requires a TextureViewDX12.");
                        }

                        // Attachment views cannot be copied; recreate SRV/UAV from the same subresource desc.
                        bool asStorage = write.Type == DescriptorType.StorageImage;
                        if ((viewDx.IsRenderTargetView || viewDx.IsDepthView) && !asStorage)
                        {
                            var tex = (TextureDX12)viewDx.Texture;
                            if (tex.SampledView is not TextureViewDX12 sampledDx)
                            {
                                throw new InvalidOperationException(
                                    $"DX12 descriptor write binding {write.Binding}: sampled view missing for '{tex.Format}'.");
                            }
                            viewDx = sampledDx;
                        }
                        else if ((viewDx.IsRenderTargetView || viewDx.IsDepthView) && asStorage)
                        {
                            var tex = (TextureDX12)viewDx.Texture;
                            if (tex.StorageView is not TextureViewDX12 storageDx)
                            {
                                throw new InvalidOperationException(
                                    $"DX12 descriptor write binding {write.Binding}: storage view missing for '{tex.Format}'.");
                            }
                            viewDx = storageDx;
                        }

                        viewDx.WriteShaderVisibleInto(this, dst.Cpu, asStorage);
                    }
                }
            }
        }

        public override PipelineState CreateGraphicsPipeline(in GraphicsPipelineDesc desc)
        {
            EnsureInitialized();
            return PipelineStateDX12.CreateGraphics(this, desc);
        }

        public override PipelineState CreateComputePipeline(in ComputePipelineDesc desc)
        {
            EnsureInitialized();
            return PipelineStateDX12.CreateCompute(this, desc);
        }

        public override void Dispose()
        {
            if (_disposed)
                return;

            if (_initialized)
            {
                try { WaitIdle(); } catch { /* best effort */ }

                ReleaseBackBufferViews();
                _swapchain.Dispose();
                _frameFence.Dispose();
                _frameFenceEvent.Dispose();
                _frameTimeline?.Dispose();
                _frameTimelineSemaphore?.Dispose();
                if (_pushCbvRing.Handle != null)
                {
                    _pushCbvRing.Handle->Unmap(0, (Silk.NET.Direct3D12.Range*)null);
                    _pushCbvMapped = null;
                    _pushCbvRing.Dispose();
                }
                _rtvHeap?.Dispose();
                _dsvHeap?.Dispose();
                _cbvSrvUavHeap?.Dispose();
                _samplerHeap?.Dispose();
                _queue.Dispose();
                _infoQueue.Dispose();
                _device.Dispose();
                _factory.Dispose();
                _initialized = false;
            }

            _disposed = true;
            GC.SuppressFinalize(this);
        }

        private void EnsureInitialized()
        {
            ThrowIfDisposed();
            if (!_initialized)
                throw new InvalidOperationException("GraphicsAPIDX12 is not initialized.");
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(GraphicsAPIDX12));
        }
    }
}
