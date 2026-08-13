using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;

namespace Virtual3D.Graphics.DX12
{
    /// <summary>Single descriptor slot handed out by a <see cref="DescriptorHeapAllocatorDX12"/>.</summary>
    internal readonly struct DescriptorAllocation
    {
        public readonly uint Index;
        public readonly CpuDescriptorHandle Cpu;
        public readonly GpuDescriptorHandle Gpu;

        public DescriptorAllocation(uint index, CpuDescriptorHandle cpu, GpuDescriptorHandle gpu)
        {
            Index = index;
            Cpu = cpu;
            Gpu = gpu;
        }
    }

    /// <summary>
    /// Bump allocator (with a small free list for reuse) over a single ID3D12DescriptorHeap.
    /// Used for the RTV/DSV heaps (CPU only) and the shader-visible CBV_SRV_UAV / Sampler heaps.
    /// </summary>
    internal sealed unsafe class DescriptorHeapAllocatorDX12 : IDisposable
    {
        private ComPtr<ID3D12DescriptorHeap> _heap;
        private readonly uint _incrementSize;
        private readonly uint _capacity;
        private uint _nextFree;
        private readonly Stack<uint> _freeList = new();
        private readonly CpuDescriptorHandle _cpuStart;
        private readonly GpuDescriptorHandle _gpuStart;
        private readonly object _lock = new();
        private bool _disposed;

        public DescriptorHeapType HeapType { get; }
        public bool ShaderVisible { get; }
        public uint IncrementSize => _incrementSize;
        public ComPtr<ID3D12DescriptorHeap> Heap => _heap;

        public DescriptorHeapAllocatorDX12(ComPtr<ID3D12Device10> device, DescriptorHeapType type, uint capacity, bool shaderVisible)
        {
            HeapType = type;
            _capacity = capacity;
            ShaderVisible = shaderVisible;

            var desc = new DescriptorHeapDesc
            {
                Type = type,
                NumDescriptors = capacity,
                Flags = shaderVisible ? DescriptorHeapFlags.DescriptorHeapFlagShaderVisible : DescriptorHeapFlags.DescriptorHeapFlagNone,
                NodeMask = 0
            };

            int hr = device.CreateDescriptorHeap(&desc, out _heap);
            SilkMarshal.ThrowHResult(hr);

            _incrementSize = device.Handle->GetDescriptorHandleIncrementSize(type);
            _cpuStart = _heap.Handle->GetCPUDescriptorHandleForHeapStart();
            _gpuStart = shaderVisible ? _heap.Handle->GetGPUDescriptorHandleForHeapStart() : default;
        }

        public DescriptorAllocation Allocate()
        {
            lock (_lock)
            {
                uint index;
                if (_freeList.Count > 0)
                {
                    index = _freeList.Pop();
                }
                else
                {
                    if (_nextFree >= _capacity)
                        throw new InvalidOperationException($"DescriptorHeapAllocatorDX12({HeapType}) exhausted its {_capacity} slots.");
                    index = _nextFree++;
                }

                var cpu = new CpuDescriptorHandle { Ptr = _cpuStart.Ptr + index * _incrementSize };
                var gpu = ShaderVisible ? new GpuDescriptorHandle { Ptr = _gpuStart.Ptr + (ulong)index * _incrementSize } : default;
                return new DescriptorAllocation(index, cpu, gpu);
            }
        }

        /// <summary>
        /// Allocate <paramref name="count"/> consecutive descriptor slots.
        /// Required for root descriptor tables: OffsetInDescriptorsFromTableStart assumes
        /// contiguous heap indices from the table base. Non-contiguous Allocate() + free-list
        /// reuse made set bindings (UAV/CBV at offset 1+) point at the wrong descriptors.
        /// </summary>
        public DescriptorAllocation[] AllocateContiguous(uint count)
        {
            if (count == 0)
                return Array.Empty<DescriptorAllocation>();
            lock (_lock)
            {
                // Prefer reclaiming consecutive free-list indices (ReleaseSet returns slots one-by-one).
                if (_freeList.Count >= count)
                {
                    var sorted = _freeList.ToArray();
                    Array.Sort(sorted);
                    for (int start = 0; start + count <= sorted.Length; start++)
                    {
                        bool contiguous = true;
                        for (uint k = 1; k < count; k++)
                        {
                            if (sorted[start + (int)k] != sorted[start] + k)
                            {
                                contiguous = false;
                                break;
                            }
                        }
                        if (!contiguous)
                            continue;

                        uint baseIndex = sorted[start];
                        var used = new HashSet<uint>();
                        for (uint k = 0; k < count; k++)
                            used.Add(baseIndex + k);
                        _freeList.Clear();
                        foreach (uint idx in sorted)
                        {
                            if (!used.Contains(idx))
                                _freeList.Push(idx);
                        }

                        var reused = new DescriptorAllocation[count];
                        for (uint i = 0; i < count; i++)
                        {
                            uint index = baseIndex + i;
                            var cpu = new CpuDescriptorHandle { Ptr = _cpuStart.Ptr + index * _incrementSize };
                            var gpu = ShaderVisible ? new GpuDescriptorHandle { Ptr = _gpuStart.Ptr + (ulong)index * _incrementSize } : default;
                            reused[i] = new DescriptorAllocation(index, cpu, gpu);
                        }
                        return reused;
                    }
                }

                // Contiguous blocks from the bump region when free-list has no run of `count`.
                if (_nextFree + count > _capacity)
                    throw new InvalidOperationException(
                        $"DescriptorHeapAllocatorDX12({HeapType}) cannot allocate {count} contiguous slots (next={_nextFree}, free={_freeList.Count}, capacity={_capacity}).");

                var result = new DescriptorAllocation[count];
                for (uint i = 0; i < count; i++)
                {
                    uint index = _nextFree++;
                    var cpu = new CpuDescriptorHandle { Ptr = _cpuStart.Ptr + index * _incrementSize };
                    var gpu = ShaderVisible ? new GpuDescriptorHandle { Ptr = _gpuStart.Ptr + (ulong)index * _incrementSize } : default;
                    result[i] = new DescriptorAllocation(index, cpu, gpu);
                }
                return result;
            }
        }

        public void Free(DescriptorAllocation allocation)
        {
            lock (_lock)
                _freeList.Push(allocation.Index);
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _heap.Dispose();
            _disposed = true;
        }
    }

    internal sealed unsafe class FenceDX12 : Fence
    {
        internal ComPtr<ID3D12Fence> Handle;
        private readonly ManualResetEvent _event = new(false);
        private bool _disposed;

        public override nint NativeHandle => (nint)Handle.Handle;

        internal FenceDX12(ComPtr<ID3D12Device10> device, bool signaled)
        {
            ulong initial = signaled ? 1ul : 0ul;
            int hr = device.CreateFence(initial, FenceFlags.FenceFlagNone, out Handle);
            SilkMarshal.ThrowHResult(hr);
        }

        internal void Signal(ulong value) => Handle.Handle->Signal(value);
        internal ulong CompletedValue => Handle.Handle->GetCompletedValue();

        internal void Wait(ulong value, uint timeoutMs = uint.MaxValue)
        {
            if (Handle.Handle->GetCompletedValue() >= value)
                return;
            _event.Reset();
            Handle.Handle->SetEventOnCompletion(value, (void*)_event.SafeWaitHandle.DangerousGetHandle());
            _event.WaitOne((int)Math.Min(timeoutMs, int.MaxValue));
        }

        public override void Dispose()
        {
            if (_disposed)
                return;
            Handle.Dispose();
            _event.Dispose();
            _disposed = true;
            GC.SuppressFinalize(this);
        }
    }

    /// <summary>
    /// D3D12 fences are already monotonic counters, so they double as our HAL "timeline semaphore".
    /// </summary>
    internal sealed unsafe class TimelineSemaphoreDX12 : TimelineSemaphore
    {
        internal ComPtr<ID3D12Fence> Handle;
        private long _lastAllocated;
        private readonly ManualResetEvent _event = new(false);
        private bool _disposed;

        public override nint NativeHandle => (nint)Handle.Handle;

        internal TimelineSemaphoreDX12(ComPtr<ID3D12Device10> device, ulong initialValue = 0)
        {
            int hr = device.CreateFence(initialValue, FenceFlags.FenceFlagNone, out Handle);
            SilkMarshal.ThrowHResult(hr);
            _lastAllocated = (long)initialValue;
        }

        internal ulong AllocateValue() => (ulong)Interlocked.Increment(ref _lastAllocated);

        internal ulong CompletedValue => Handle.Handle->GetCompletedValue();

        internal void SignalOnQueue(ComPtr<ID3D12CommandQueue> queue, ulong value) => queue.Handle->Signal(Handle.Handle, value);

        internal void Wait(ulong value)
        {
            if (Handle.Handle->GetCompletedValue() >= value)
                return;
            _event.Reset();
            Handle.Handle->SetEventOnCompletion(value, (void*)_event.SafeWaitHandle.DangerousGetHandle());
            _event.WaitOne();
        }

        public override void Dispose()
        {
            if (_disposed)
                return;
            Handle.Dispose();
            _event.Dispose();
            _disposed = true;
            GC.SuppressFinalize(this);
        }
    }

    internal sealed unsafe class CommandPoolDX12 : CommandPool
    {
        private readonly GraphicsAPIDX12 _api;
        private ComPtr<ID3D12CommandAllocator> _allocator;
        private readonly QueueKind _queue;
        private readonly List<CommandBufferDX12> _allocated = new();
        private bool _disposed;

        public override QueueKind Queue => _queue;
        internal ComPtr<ID3D12CommandAllocator> Allocator => _allocator;

        internal CommandPoolDX12(GraphicsAPIDX12 api, QueueKind queue)
        {
            _api = api;
            _queue = queue;
            var type = queue == QueueKind.Compute ? CommandListType.CommandListTypeCompute : CommandListType.CommandListTypeDirect;
            int hr = api.Device.CreateCommandAllocator(type, out _allocator);
            SilkMarshal.ThrowHResult(hr);
        }

        public override CommandBuffer AllocatePrimary()
        {
            var cmd = _api.CreateCommandListFromAllocator(_allocator, _queue);
            _allocated.Add(cmd);
            return cmd;
        }

        public override void Reset()
        {
            _allocator.Reset();
        }

        public override void Dispose()
        {
            if (_disposed)
                return;
            foreach (var cmd in _allocated)
                cmd.Dispose();
            _allocated.Clear();
            _allocator.Dispose();
            _disposed = true;
            GC.SuppressFinalize(this);
        }
    }

    internal sealed unsafe class ShaderModuleDX12 : ShaderModule
    {
        private void* _data;
        private int _length;
        private bool _disposed;

        public override nint NativeHandle => (nint)_data;
        internal int Length => _length;
        internal void* DataPtr => _data;

        internal ShaderModuleDX12(ReadOnlySpan<byte> bytecode)
        {
            _length = bytecode.Length;
            _data = NativeMemory.Alloc((nuint)Math.Max(1, bytecode.Length));
            bytecode.CopyTo(new Span<byte>(_data, bytecode.Length));
        }

        internal Silk.NET.Direct3D12.ShaderBytecode AsBytecode() => new Silk.NET.Direct3D12.ShaderBytecode
        {
            PShaderBytecode = _data,
            BytecodeLength = (nuint)_length
        };

        public override void Dispose()
        {
            if (_disposed)
                return;
            if (_data != null)
            {
                NativeMemory.Free(_data);
                _data = null;
            }
            _disposed = true;
            GC.SuppressFinalize(this);
        }
    }

    internal sealed unsafe class SamplerDX12 : Sampler
    {
        private readonly GraphicsAPIDX12 _api;
        private readonly SamplerDesc _desc;
        private DescriptorAllocation _alloc;
        private bool _disposed;

        public override nint NativeHandle => (nint)_alloc.Cpu.Ptr;
        internal CpuDescriptorHandle CpuHandle => _alloc.Cpu;
        internal GpuDescriptorHandle GpuHandle => _alloc.Gpu;

        internal SamplerDX12(GraphicsAPIDX12 api, in SamplerDesc desc)
        {
            _api = api;
            _desc = desc;
            _alloc = api.SamplerHeap.Allocate();
            CreateInto(_alloc.Cpu);
        }

        /// <summary>
        /// Shader-visible sampler heaps are CPU-write-only — recreate into a set slot instead of CopyDescriptors.
        /// </summary>
        internal void CreateInto(CpuDescriptorHandle dst)
        {
            var d3dDesc = new Silk.NET.Direct3D12.SamplerDesc
            {
                Filter = DX12Conversions.ToDxFilter(_desc.MagFilter, _desc.MinFilter, _desc.MipFilter, _desc.MaxAnisotropy),
                AddressU = DX12Conversions.ToDx(_desc.AddressU),
                AddressV = DX12Conversions.ToDx(_desc.AddressV),
                AddressW = DX12Conversions.ToDx(_desc.AddressW),
                MipLODBias = 0f,
                MaxAnisotropy = (uint)Math.Max(1f, _desc.MaxAnisotropy),
                ComparisonFunc = _desc.CompareEnable ? DX12Conversions.ToDx(_desc.CompareOp) : ComparisonFunc.ComparisonFuncNever,
                MinLOD = _desc.MinLod,
                MaxLOD = _desc.MaxLod <= 0f ? float.MaxValue : _desc.MaxLod
            };
            d3dDesc.BorderColor[0] = 0f;
            d3dDesc.BorderColor[1] = 0f;
            d3dDesc.BorderColor[2] = 0f;
            d3dDesc.BorderColor[3] = 0f;
            _api.Device.Handle->CreateSampler(&d3dDesc, dst);
        }

        public override void Dispose()
        {
            if (_disposed)
                return;
            _api.SamplerHeap.Free(_alloc);
            _disposed = true;
            GC.SuppressFinalize(this);
        }
    }

    /// <summary>
    /// Wraps a single CPU descriptor (RTV, DSV, or SRV) describing a view onto a <see cref="TextureDX12"/>.
    /// </summary>
    internal sealed unsafe class TextureViewDX12 : TextureView
    {
        private readonly GraphicsAPIDX12? _api;
        private readonly TextureDX12 _texture;
        private readonly GPUFormat _format;
        private readonly TextureViewDesc _viewDesc;
        private readonly bool _ownsAllocation;
        private DescriptorAllocation _alloc;
        private readonly DescriptorHeapAllocatorDX12? _sourceHeap;
        private bool _disposed;

        public override nint NativeHandle => (nint)_alloc.Cpu.Ptr;
        public override Texture Texture => _texture;
        public override GPUFormat Format => _format;

        internal CpuDescriptorHandle CpuHandle => _alloc.Cpu;
        internal GpuDescriptorHandle GpuHandle => _alloc.Gpu;
        /// <summary>Shader-visible CBV_SRV_UAV heap index for ResourceDescriptorHeap bindless.</summary>
        internal uint BindlessHeapIndex => _alloc.Index;
        internal bool IsDepthView { get; }
        internal bool IsRenderTargetView { get; }
        internal bool IsStorageView { get; }

        /// <summary>Wraps an externally-owned descriptor (e.g. the texture's own default SRV slot).</summary>
        internal TextureViewDX12(TextureDX12 texture, DescriptorAllocation alloc, GPUFormat format, bool isDepth, bool isRtv, bool isStorage = false)
        {
            _texture = texture;
            _format = format;
            _alloc = alloc;
            _ownsAllocation = false;
            IsDepthView = isDepth;
            IsRenderTargetView = isRtv;
            IsStorageView = isStorage;
            _viewDesc = new TextureViewDesc
            {
                Format = format,
                BaseMipLevel = 0,
                MipCount = texture.MipLevels,
                BaseArrayLayer = 0,
                LayerCount = texture.ArrayLayers,
                AsStorage = isStorage,
                DepthAspect = isDepth
            };
        }

        internal TextureViewDX12(GraphicsAPIDX12 api, TextureDX12 texture, in TextureViewDesc desc)
        {
            _api = api;
            _texture = texture;
            _format = desc.Format != GPUFormat.Undefined ? desc.Format : texture.Format;
            _viewDesc = desc;
            if (_viewDesc.Format == GPUFormat.Undefined)
                _viewDesc.Format = _format;

            bool wantsDepth = desc.DepthAspect || (texture.Usage & TextureUsage.DepthStencil) != 0;
            bool wantsColorAttachment = (texture.Usage & TextureUsage.ColorAttachment) != 0 && !wantsDepth;

            if (wantsDepth)
            {
                _sourceHeap = api.DsvHeap;
                _alloc = _sourceHeap.Allocate();
                _ownsAllocation = true;
                IsDepthView = true;
                var dsvDesc = new DepthStencilViewDesc
                {
                    Format = DX12Conversions.DsvFormatFor(_format)
                };
                // Cube/array resources always need TEXTURE2DARRAY DSVs — even for a single face
                // (BaseArrayLayer==0, LayerCount==1). Plain TEXTURE2D on a 6-layer resource TDRs.
                if (texture.Dimension == TextureDimension.Cube
                    || desc.LayerCount > 1
                    || desc.BaseArrayLayer > 0
                    || (texture.Depth > 1 && texture.Dimension != TextureDimension.Tex3D))
                {
                    // D3D12_DSV_DIMENSION_TEXTURE2DARRAY == 4
                    dsvDesc.ViewDimension = (DsvDimension)4;
                    dsvDesc.Anonymous.Texture2DArray.MipSlice = desc.BaseMipLevel;
                    dsvDesc.Anonymous.Texture2DArray.FirstArraySlice = desc.BaseArrayLayer;
                    dsvDesc.Anonymous.Texture2DArray.ArraySize = Math.Max(1u, desc.LayerCount == 0 ? 1u : desc.LayerCount);
                }
                else
                {
                    dsvDesc.ViewDimension = DsvDimension.DsvDimensionTexture2D;
                    dsvDesc.Anonymous.Texture2D.MipSlice = desc.BaseMipLevel;
                }
                api.Device.Handle->CreateDepthStencilView((ID3D12Resource*)texture.NativeHandle, &dsvDesc, _alloc.Cpu);
            }
            else if (wantsColorAttachment)
            {
                _sourceHeap = api.RtvHeap;
                _alloc = _sourceHeap.Allocate();
                _ownsAllocation = true;
                IsRenderTargetView = true;
                var rtvDesc = new RenderTargetViewDesc
                {
                    Format = DX12Conversions.ToDx(_format),
                    ViewDimension = RtvDimension.RtvDimensionTexture2D
                };
                rtvDesc.Anonymous.Texture2D.MipSlice = desc.BaseMipLevel;
                rtvDesc.Anonymous.Texture2D.PlaneSlice = 0;
                api.Device.Handle->CreateRenderTargetView((ID3D12Resource*)texture.NativeHandle, &rtvDesc, _alloc.Cpu);
            }
            else if (desc.AsStorage)
            {
                // UAV path (IBL cubes as Texture2DArray, BRDF LUT as Texture2D).
                // Only when AsStorage is explicit — do NOT treat LayerCount>1 Sampled cubes as UAVs
                // (that broke CubeSrvMip and made CombinedImageSampler writes emit UAVs into SRV slots).
                _sourceHeap = api.CbvSrvUavHeap;
                _alloc = _sourceHeap.Allocate();
                _ownsAllocation = true;
                IsStorageView = true;
                WriteUav(api, _alloc.Cpu, in desc);
            }
            else
            {
                _sourceHeap = api.CbvSrvUavHeap;
                _alloc = _sourceHeap.Allocate();
                _ownsAllocation = true;
                WriteSrv(api, _alloc.Cpu, in desc);
            }
        }

        /// <summary>
        /// Shader-visible CBV_SRV_UAV heaps are CPU-write-only, so descriptor-set slots must be filled
        /// with Create*View — never CopyDescriptors from another shader-visible descriptor.
        /// </summary>
        internal void WriteShaderVisibleInto(GraphicsAPIDX12 api, CpuDescriptorHandle dst, bool asStorage)
        {
            var desc = _viewDesc;
            if (desc.Format == GPUFormat.Undefined)
                desc.Format = _format;
            // Honor the caller's intent. CombinedImageSampler writes pass asStorage=false and must
            // create an SRV even if this view was allocated on a Storage-capable texture.
            if (asStorage)
                WriteUav(api, dst, in desc);
            else
                WriteSrv(api, dst, in desc);
        }

        private void WriteSrv(GraphicsAPIDX12 api, CpuDescriptorHandle dst, in TextureViewDesc desc)
        {
            if (_texture is TextureDX12 texDx && texDx.IsDisposed)
                throw new ObjectDisposedException(nameof(TextureDX12), "Cannot create SRV for a disposed texture.");
            if (_texture.NativeHandle == 0)
                throw new InvalidOperationException("Cannot create SRV: texture native handle is null.");

            var srvDesc = new ShaderResourceViewDesc
            {
                Format = DX12Conversions.SrvFormatFor(desc.Format != GPUFormat.Undefined ? desc.Format : _format),
                Shader4ComponentMapping = 0x1688 // D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING
            };
            uint mipCount = desc.MipCount == 0 ? _texture.MipLevels : desc.MipCount;
            if (_texture.Dimension == TextureDimension.Cube && desc.AsTexture2DArray)
            {
                // Reliable SampleLevel LOD path — TextureCube SampleLevel often sticks at mip0 on DX12.
                uint remaining = mipCount == 0
                    ? Math.Max(1u, _texture.MipLevels - desc.BaseMipLevel)
                    : Math.Min(mipCount, Math.Max(1u, _texture.MipLevels - desc.BaseMipLevel));
                if (remaining == 0) remaining = 1;
                uint layers = Math.Max(1u, desc.LayerCount == 0 ? _texture.ArrayLayers : desc.LayerCount);
                srvDesc.ViewDimension = (SrvDimension)5; // TEXTURE2DARRAY
                srvDesc.Anonymous.Texture2DArray.MostDetailedMip = desc.BaseMipLevel;
                srvDesc.Anonymous.Texture2DArray.MipLevels = remaining;
                srvDesc.Anonymous.Texture2DArray.FirstArraySlice = desc.BaseArrayLayer;
                srvDesc.Anonymous.Texture2DArray.ArraySize = layers;
                srvDesc.Anonymous.Texture2DArray.PlaneSlice = 0;
                srvDesc.Anonymous.Texture2DArray.ResourceMinLODClamp = 0f;
            }
            else if (_texture.Dimension == TextureDimension.Cube)
            {
                // D3D12_SRV_DIMENSION_TEXTURECUBE == 9 (5 is TEXTURE2DARRAY — leaves ArraySize=0)
                srvDesc.ViewDimension = (SrvDimension)9;
                srvDesc.Anonymous.TextureCube.MostDetailedMip = desc.BaseMipLevel;
                // Explicit mip count (not -1): avoids ResourceMinLODClamp ambiguity per MSDN
                // when MostDetailedMip and clamp are both set. Required for SampleLevel(roughness*7).
                uint remaining = mipCount == 0
                    ? Math.Max(1u, _texture.MipLevels - desc.BaseMipLevel)
                    : Math.Min(mipCount, Math.Max(1u, _texture.MipLevels - desc.BaseMipLevel));
                if (remaining == 0) remaining = 1;
                srvDesc.Anonymous.TextureCube.MipLevels = remaining;
                srvDesc.Anonymous.TextureCube.ResourceMinLODClamp = 0f;
            }
            else if (_texture.Dimension == TextureDimension.Tex3D)
            {
                srvDesc.ViewDimension = SrvDimension.SrvDimensionTexture3D;
                srvDesc.Anonymous.Texture3D.MostDetailedMip = desc.BaseMipLevel;
                srvDesc.Anonymous.Texture3D.MipLevels = mipCount;
                srvDesc.Anonymous.Texture3D.ResourceMinLODClamp = 0f;
            }
            else if (desc.LayerCount > 1 || desc.BaseArrayLayer > 0)
            {
                srvDesc.ViewDimension = (SrvDimension)5; // TEXTURE2DARRAY
                srvDesc.Anonymous.Texture2DArray.MostDetailedMip = desc.BaseMipLevel;
                srvDesc.Anonymous.Texture2DArray.MipLevels = mipCount;
                srvDesc.Anonymous.Texture2DArray.FirstArraySlice = desc.BaseArrayLayer;
                srvDesc.Anonymous.Texture2DArray.ArraySize = Math.Max(1u, desc.LayerCount);
                srvDesc.Anonymous.Texture2DArray.PlaneSlice = 0;
                srvDesc.Anonymous.Texture2DArray.ResourceMinLODClamp = 0f;
            }
            else
            {
                srvDesc.ViewDimension = SrvDimension.SrvDimensionTexture2D;
                srvDesc.Anonymous.Texture2D.MostDetailedMip = desc.BaseMipLevel;
                srvDesc.Anonymous.Texture2D.MipLevels = mipCount;
                srvDesc.Anonymous.Texture2D.PlaneSlice = 0;
                srvDesc.Anonymous.Texture2D.ResourceMinLODClamp = 0f;
            }
            api.Device.Handle->CreateShaderResourceView((ID3D12Resource*)_texture.NativeHandle, &srvDesc, dst);
        }

        private void WriteUav(GraphicsAPIDX12 api, CpuDescriptorHandle dst, in TextureViewDesc desc)
        {
            var uavDesc = new UnorderedAccessViewDesc
            {
                Format = DX12Conversions.ToDx(desc.Format != GPUFormat.Undefined ? desc.Format : _format)
            };
            uint layers = Math.Max(1u, desc.LayerCount == 0 ? 1u : desc.LayerCount);
            if (_texture.Dimension == TextureDimension.Tex3D)
            {
                // D3D12_UAV_DIMENSION_TEXTURE3D == 8
                uavDesc.ViewDimension = (UavDimension)8;
                uavDesc.Anonymous.Texture3D.MipSlice = desc.BaseMipLevel;
                uavDesc.Anonymous.Texture3D.FirstWSlice = 0;
                uavDesc.Anonymous.Texture3D.WSize = _texture.Depth;
            }
            else if (_texture.Dimension == TextureDimension.Cube || layers > 1)
            {
                // D3D12_UAV_DIMENSION_TEXTURE2DARRAY == 5 (6 is TEXTURE2DMS — caused DEVICE_REMOVED)
                uavDesc.ViewDimension = (UavDimension)5;
                uavDesc.Anonymous.Texture2DArray.MipSlice = desc.BaseMipLevel;
                uavDesc.Anonymous.Texture2DArray.FirstArraySlice = desc.BaseArrayLayer;
                uavDesc.Anonymous.Texture2DArray.ArraySize = _texture.Dimension == TextureDimension.Cube && layers < 6
                    ? 6u
                    : layers;
                uavDesc.Anonymous.Texture2DArray.PlaneSlice = 0;
            }
            else
            {
                uavDesc.ViewDimension = UavDimension.UavDimensionTexture2D;
                uavDesc.Anonymous.Texture2D.MipSlice = desc.BaseMipLevel;
                uavDesc.Anonymous.Texture2D.PlaneSlice = 0;
            }
            api.Device.Handle->CreateUnorderedAccessView((ID3D12Resource*)_texture.NativeHandle, null, &uavDesc, dst);
        }

        public override void Dispose()
        {
            if (_disposed)
                return;
            if (_ownsAllocation && _sourceHeap != null)
                _sourceHeap.Free(_alloc);
            _disposed = true;
            GC.SuppressFinalize(this);
        }
    }

    internal sealed class DescriptorSetLayoutDX12 : DescriptorSetLayout
    {
        internal readonly DescriptorBinding[] Bindings;
        internal readonly uint CbvSrvUavCount;
        internal readonly uint SamplerCount;
        /// <summary>Offset (in descriptors, within this set's own table) for each binding index.</summary>
        internal readonly Dictionary<uint, uint> CbvSrvUavOffsets = new();
        internal readonly Dictionary<uint, uint> SamplerOffsets = new();
        private bool _disposed;

        public override nint NativeHandle => 1;

        internal DescriptorSetLayoutDX12(ReadOnlySpan<DescriptorBinding> bindings)
        {
            Bindings = bindings.ToArray();
            uint cbvSrvUav = 0;
            uint sampler = 0;
            foreach (var b in Bindings)
            {
                uint count = Math.Max(1u, b.Count);
                if (b.Type == DescriptorType.Sampler)
                {
                    SamplerOffsets[b.Binding] = sampler;
                    sampler += count;
                }
                else
                {
                    CbvSrvUavOffsets[b.Binding] = cbvSrvUav;
                    cbvSrvUav += count;
                }
            }
            CbvSrvUavCount = cbvSrvUav;
            SamplerCount = sampler;
        }

        public override void Dispose()
        {
            _disposed = true;
        }
    }

    internal sealed class DescriptorPoolDX12 : DescriptorPool
    {
        private readonly GraphicsAPIDX12 _api;
        private bool _disposed;

        public override nint NativeHandle => 1;

        internal DescriptorPoolDX12(GraphicsAPIDX12 api, in DescriptorPoolDesc desc)
        {
            _api = api;
            _ = desc; // Backed by the device-global shader-visible heaps; no separate pool storage needed.
        }

        public override DescriptorSet Allocate(DescriptorSetLayout layout)
        {
            var layoutDx = (DescriptorSetLayoutDX12)layout;
            return new DescriptorSetDX12(_api, layoutDx);
        }

        public override void Dispose()
        {
            _disposed = true;
        }

        /// <summary>Return set descriptor slots to the global heaps (DX12 pools are virtual).</summary>
        internal static void ReleaseSet(DescriptorSet? set)
        {
            if (set is DescriptorSetDX12 dx)
                dx.Release();
        }
    }

    internal sealed class DescriptorSetDX12 : DescriptorSet
    {
        internal readonly DescriptorSetLayoutDX12 Layout;
        internal readonly DescriptorAllocation[] CbvSrvUavAllocs;
        internal readonly DescriptorAllocation[] SamplerAllocs;
        internal readonly GraphicsAPIDX12 Api;

        public override nint NativeHandle => CbvSrvUavAllocs.Length > 0 ? (nint)CbvSrvUavAllocs[0].Gpu.Ptr : 0;
        internal GpuDescriptorHandle CbvSrvUavBaseGpu => CbvSrvUavAllocs.Length > 0 ? CbvSrvUavAllocs[0].Gpu : default;
        internal GpuDescriptorHandle SamplerBaseGpu => SamplerAllocs.Length > 0 ? SamplerAllocs[0].Gpu : default;

        internal DescriptorSetDX12(GraphicsAPIDX12 api, DescriptorSetLayoutDX12 layout)
        {
            Api = api;
            Layout = layout;
            // Contiguous heap slots so root-table OffsetInDescriptorsFromTableStart is valid.
            CbvSrvUavAllocs = layout.CbvSrvUavCount > 0
                ? api.CbvSrvUavHeap.AllocateContiguous(layout.CbvSrvUavCount)
                : Array.Empty<DescriptorAllocation>();

            SamplerAllocs = layout.SamplerCount > 0
                ? api.SamplerHeap.AllocateContiguous(layout.SamplerCount)
                : Array.Empty<DescriptorAllocation>();
        }

        internal void Release()
        {
            foreach (var a in CbvSrvUavAllocs)
                Api.CbvSrvUavHeap.Free(a);
            foreach (var a in SamplerAllocs)
                Api.SamplerHeap.Free(a);
        }
    }

    internal sealed class FrameTimelineDX12 : FrameTimeline
    {
        private readonly TimelineSemaphoreDX12 _semaphore;
        private readonly int _frameCount;
        private readonly ulong[] _compute;
        private readonly ulong[] _raster;
        private readonly ulong[] _rt;
        private readonly ulong[] _pp;
        private readonly ulong[] _presentation;
        private ulong _nextValue;
        private bool _disposed;

        public override TimelineSemaphore Semaphore => _semaphore;

        internal FrameTimelineDX12(TimelineSemaphoreDX12 semaphore, int frameCount)
        {
            _semaphore = semaphore;
            _frameCount = Math.Max(1, frameCount);
            _compute = new ulong[_frameCount];
            _raster = new ulong[_frameCount];
            _rt = new ulong[_frameCount];
            _pp = new ulong[_frameCount];
            _presentation = new ulong[_frameCount];
        }

        public override ulong AllocateSignalValue() => Interlocked.Increment(ref _nextValue);

        public override void BeginFrameSlot(int frameIdx)
        {
            int i = frameIdx % _frameCount;
            _compute[i] = 0;
            _raster[i] = 0;
            _rt[i] = 0;
            _pp[i] = 0;
            _presentation[i] = 0;
        }

        public override void SetComputeComplete(int frameIdx, ulong value) => _compute[frameIdx % _frameCount] = value;
        public override void SetRasterComplete(int frameIdx, ulong value) => _raster[frameIdx % _frameCount] = value;
        public override void SetRtComplete(int frameIdx, ulong value) => _rt[frameIdx % _frameCount] = value;
        public override void SetPpComplete(int frameIdx, ulong value) => _pp[frameIdx % _frameCount] = value;
        public override void SetPresentationReady(int frameIdx, ulong value) => _presentation[frameIdx % _frameCount] = value;

        public override ulong ComputeComplete(int frameIdx) => _compute[frameIdx % _frameCount];
        public override ulong RasterComplete(int frameIdx) => _raster[frameIdx % _frameCount];
        public override ulong RtComplete(int frameIdx) => _rt[frameIdx % _frameCount];
        public override ulong PpComplete(int frameIdx) => _pp[frameIdx % _frameCount];
        public override ulong PresentationReady(int frameIdx) => _presentation[frameIdx % _frameCount];

        public override void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            GC.SuppressFinalize(this);
        }
    }
}
