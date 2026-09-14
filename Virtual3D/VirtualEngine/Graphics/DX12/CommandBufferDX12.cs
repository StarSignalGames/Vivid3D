using System;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;
using Silk.NET.Maths;

namespace Virtual3D.Graphics.DX12
{
    /// <summary>
    /// Direct3D 12 command list wrapper (ID3D12GraphicsCommandList + its owning ID3D12CommandAllocator).
    /// </summary>
    public unsafe sealed class CommandBufferDX12 : CommandBuffer
    {
        private readonly GraphicsAPIDX12 _api;
        private ComPtr<ID3D12CommandAllocator> _allocator;
        private ComPtr<ID3D12GraphicsCommandList> _list;
        private readonly bool _ownsAllocator;
        private readonly QueueKind _queueKind;
        private bool _recording;
        private bool _disposed;

        private PipelineStateDX12? _boundPipeline;
        private uint[]? _boundVertexStrides;
        private ulong[]? _boundVertexOffsets;

        private bool _insideColorPass;
        private bool _activeIsBackBuffer;
        private int _activeBackBufferIndex = -1;
        private ID3D12Resource* _activeBackBufferResource;
        private CpuDescriptorHandle? _activeDsvHandle;

        internal ulong LastSubmittedFenceValue;

        public override nint NativeHandle => (nint)_list.Handle;
        internal ComPtr<ID3D12GraphicsCommandList> NativeList => _list;
        internal ComPtr<ID3D12CommandAllocator> NativeAllocator => _allocator;

        internal CommandBufferDX12(GraphicsAPIDX12 api, ComPtr<ID3D12CommandAllocator> allocator, ComPtr<ID3D12GraphicsCommandList> list, bool ownsAllocator, QueueKind queueKind = QueueKind.Graphics)
        {
            _api = api;
            _allocator = allocator;
            _list = list;
            _ownsAllocator = ownsAllocator;
            _queueKind = queueKind;
        }

        public override void Begin()
        {
            ThrowIfDisposed();
            if (LastSubmittedFenceValue > 0)
                _api.WaitForFenceValue(LastSubmittedFenceValue);

            _allocator.Handle->Reset();
            _list.Handle->Reset(_allocator.Handle, (ID3D12PipelineState*)null);
            _api.ResetPushCbvBump();

            ID3D12DescriptorHeap** heaps = stackalloc ID3D12DescriptorHeap*[2];
            heaps[0] = _api.CbvSrvUavHeap.Heap.Handle;
            heaps[1] = _api.SamplerHeap.Heap.Handle;
            _list.Handle->SetDescriptorHeaps(2, heaps);

            _boundPipeline = null;
            _boundVertexStrides = null;
            _boundVertexOffsets = null;
            _insideColorPass = false;
            _activeIsBackBuffer = false;
            _activeBackBufferIndex = -1;
            _activeDsvHandle = null;
            _recording = true;
        }

        public override void End()
        {
            ThrowIfDisposed();
            if (!_recording)
                return;
            _list.Handle->Close();
            _recording = false;
        }

        internal void TransitionResource(ID3D12Resource* resource, ResourceStates before, ResourceStates after)
        {
            if (before == after || resource == null)
                return;

            var barrier = new Silk.NET.Direct3D12.ResourceBarrier
            {
                Type = ResourceBarrierType.ResourceBarrierTypeTransition,
                Flags = ResourceBarrierFlags.ResourceBarrierFlagNone
            };
            barrier.Anonymous.Transition = new ResourceTransitionBarrier
            {
                PResource = resource,
                Subresource = 0xffffffff, // D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES
                StateBefore = before,
                StateAfter = after
            };
            _list.Handle->ResourceBarrier(1, &barrier);
        }

        public override void BeginColorPass(in ColorTargetInfo target, bool clear, float clearR, float clearG, float clearB, float clearA)
        {
            ThrowIfDisposed();

            var rtvCpu = new CpuDescriptorHandle { Ptr = (nuint)target.ViewHandle };

            _activeIsBackBuffer = _api.TryGetBackBuffer(target.ViewHandle, out var resource, out int bbIndex);
            if (_activeIsBackBuffer)
            {
                _activeBackBufferIndex = bbIndex;
                _activeBackBufferResource = resource;
                var before = _api.GetBackBufferState(bbIndex);
                TransitionResource(resource, before, ResourceStates.ResourceStateRenderTarget);
                _api.SetBackBufferState(bbIndex, ResourceStates.ResourceStateRenderTarget);
            }

            _list.Handle->OMSetRenderTargets(1, &rtvCpu, false, (CpuDescriptorHandle*)null);

            if (clear)
            {
                float* color = stackalloc float[4];
                color[0] = clearR;
                color[1] = clearG;
                color[2] = clearB;
                color[3] = clearA;
                _list.Handle->ClearRenderTargetView(rtvCpu, color, 0, (Box2D<int>*)null);
            }

            _insideColorPass = true;
        }

        public override void EndColorPass()
        {
            ThrowIfDisposed();
            if (_activeIsBackBuffer && _activeBackBufferResource != null)
            {
                TransitionResource(_activeBackBufferResource, ResourceStates.ResourceStateRenderTarget, ResourceStates.ResourceStateCommon);
                _api.SetBackBufferState(_activeBackBufferIndex, ResourceStates.ResourceStateCommon);
            }
            _activeIsBackBuffer = false;
            _activeBackBufferResource = null;
            _activeBackBufferIndex = -1;
            _insideColorPass = false;
        }

        public override void BeginRendering(in RenderPassDesc pass)
        {
            ThrowIfDisposed();
            int colorCount = pass.Colors?.Length ?? 0;
            CpuDescriptorHandle* rtvs = stackalloc CpuDescriptorHandle[Math.Max(1, colorCount)];

            for (int i = 0; i < colorCount; i++)
            {
                ref var color = ref pass.Colors![i];
                nint handle = color.View is TextureViewDX12 viewDx ? (nint)viewDx.CpuHandle.Ptr : color.ViewHandle;
                rtvs[i] = new CpuDescriptorHandle { Ptr = (nuint)handle };

                if (color.Load == LoadOp.Clear)
                {
                    float* c = stackalloc float[4];
                    c[0] = color.Clear.R; c[1] = color.Clear.G; c[2] = color.Clear.B; c[3] = color.Clear.A;
                    _list.Handle->ClearRenderTargetView(rtvs[i], c, 0, (Box2D<int>*)null);
                }
            }

            CpuDescriptorHandle* dsvPtr = null;
            if (pass.Depth is { } depth)
            {
                nint handle = depth.View is TextureViewDX12 depthViewDx ? (nint)depthViewDx.CpuHandle.Ptr : depth.ViewHandle;
                var dsv = new CpuDescriptorHandle { Ptr = (nuint)handle };
                _activeDsvHandle = dsv;
                if (depth.Load == LoadOp.Clear)
                {
                    _list.Handle->ClearDepthStencilView(dsv, ClearFlags.ClearFlagDepth, depth.Clear.Depth, (byte)depth.Clear.Stencil, 0, (Box2D<int>*)null);
                }
                dsvPtr = &dsv;
                _list.Handle->OMSetRenderTargets((uint)colorCount, colorCount > 0 ? rtvs : null, false, dsvPtr);
            }
            else
            {
                _activeDsvHandle = null;
                _list.Handle->OMSetRenderTargets((uint)colorCount, colorCount > 0 ? rtvs : null, false, (CpuDescriptorHandle*)null);
            }
        }

        public override void EndRendering()
        {
            ThrowIfDisposed();
            _activeDsvHandle = null;
        }

        public override void SetDepthTestEnable(bool enable) => throw new NotSupportedException("DX12: dynamic depth-test toggling requires a pipeline variant (not yet implemented).");
        public override void SetDepthWriteEnable(bool enable) => throw new NotSupportedException("DX12: dynamic depth-write toggling requires a pipeline variant (not yet implemented).");
        public override void SetCullMode(CullMode mode) => throw new NotSupportedException("DX12: dynamic cull-mode toggling requires a pipeline variant (not yet implemented).");

        public override void SetViewport(in Viewport viewport)
        {
            ThrowIfDisposed();
            var vp = new Silk.NET.Direct3D12.Viewport
            {
                TopLeftX = viewport.X,
                TopLeftY = viewport.Y,
                Width = viewport.Width,
                Height = viewport.Height,
                MinDepth = viewport.MinDepth,
                MaxDepth = viewport.MaxDepth
            };
            _list.Handle->RSSetViewports(1, &vp);

            // D3D12 always enables scissor testing; an unset/empty scissor discards all draws.
            // Support Vulkan-style negative height (Y flip): scissor covers the absolute rect.
            float x0 = viewport.X;
            float x1 = viewport.X + viewport.Width;
            float y0 = viewport.Y;
            float y1 = viewport.Y + viewport.Height;
            int left = (int)MathF.Floor(MathF.Min(x0, x1));
            int right = (int)MathF.Ceiling(MathF.Max(x0, x1));
            int top = (int)MathF.Floor(MathF.Min(y0, y1));
            int bottom = (int)MathF.Ceiling(MathF.Max(y0, y1));
            var rect = new Box2D<int>(left, top, Math.Max(left, right), Math.Max(top, bottom));
            _list.Handle->RSSetScissorRects(1, &rect);
        }

        public override void SetScissor(in ScissorRect scissor)
        {
            ThrowIfDisposed();
            int right = scissor.X + Math.Max(0, scissor.Width);
            int bottom = scissor.Y + Math.Max(0, scissor.Height);
            var rect = new Box2D<int>(scissor.X, scissor.Y, right, bottom);
            _list.Handle->RSSetScissorRects(1, &rect);
        }

        public override void BindPipeline(PipelineState pipeline)
        {
            ThrowIfDisposed();
            var dx = (PipelineStateDX12)pipeline;
            if (ReferenceEquals(_boundPipeline, dx))
                return;

            _list.Handle->SetPipelineState((ID3D12PipelineState*)dx.NativeHandle);
            _list.Handle->SetGraphicsRootSignature((ID3D12RootSignature*)dx.NativeLayoutHandle);
            _list.Handle->IASetPrimitiveTopology(dx.Topology);
            _boundPipeline = dx;
            _boundVertexStrides = dx.VertexStrides;
        }

        public override void BindComputePipeline(PipelineState pipeline)
        {
            ThrowIfDisposed();
            var dx = (PipelineStateDX12)pipeline;
            _list.Handle->SetPipelineState((ID3D12PipelineState*)dx.NativeHandle);
            _list.Handle->SetComputeRootSignature((ID3D12RootSignature*)dx.NativeLayoutHandle);
            _boundPipeline = dx;
        }

        public override void InvalidateGraphicsBindings()
        {
            _boundPipeline = null;
            _boundVertexStrides = null;
            _boundVertexOffsets = null;
        }

        public override void BindDescriptorSet(PipelineBindPoint point, PipelineState layoutOwner, uint setIndex, DescriptorSet set)
        {
            ThrowIfDisposed();
            var dxOwner = (PipelineStateDX12)layoutOwner;
            var dxSet = (DescriptorSetDX12)set;
            var mapping = dxOwner.GetSetMapping(setIndex);

            if (mapping.CbvSrvUavRootIndex >= 0 && dxSet.CbvSrvUavAllocs.Length > 0)
            {
                if (point == PipelineBindPoint.Compute)
                    _list.Handle->SetComputeRootDescriptorTable((uint)mapping.CbvSrvUavRootIndex, dxSet.CbvSrvUavBaseGpu);
                else
                    _list.Handle->SetGraphicsRootDescriptorTable((uint)mapping.CbvSrvUavRootIndex, dxSet.CbvSrvUavBaseGpu);
            }
            if (mapping.SamplerRootIndex >= 0 && dxSet.SamplerAllocs.Length > 0)
            {
                if (point == PipelineBindPoint.Compute)
                    _list.Handle->SetComputeRootDescriptorTable((uint)mapping.SamplerRootIndex, dxSet.SamplerBaseGpu);
                else
                    _list.Handle->SetGraphicsRootDescriptorTable((uint)mapping.SamplerRootIndex, dxSet.SamplerBaseGpu);
            }
        }

        public override void BindDescriptorSets(PipelineBindPoint point, PipelineState layoutOwner, uint firstSet, ReadOnlySpan<DescriptorSet> sets)
        {
            ThrowIfDisposed();
            for (int i = 0; i < sets.Length; i++)
                BindDescriptorSet(point, layoutOwner, firstSet + (uint)i, sets[i]);
        }

        public override void BindVertexBuffer(GPUBuffer buffer, ulong offset = 0) => BindVertexBuffer(0, buffer, offset);

        public override void BindVertexBuffer(uint slot, GPUBuffer buffer, ulong offset)
        {
            ThrowIfDisposed();
            var bufDx = (GPUBufferDX12)buffer;
            uint stride = _boundVertexStrides != null && slot < _boundVertexStrides.Length
                ? _boundVertexStrides[slot]
                : Vertex2D.Stride;

            var view = new VertexBufferView
            {
                BufferLocation = bufDx.GpuVirtualAddress + offset,
                SizeInBytes = (uint)(bufDx.SizeBytes - offset),
                StrideInBytes = stride
            };
            _list.Handle->IASetVertexBuffers(slot, 1, &view);
        }

        public override void BindIndexBuffer(GPUBuffer buffer, ulong offset = 0) => BindIndexBuffer(buffer, offset, IndexType.UInt16);

        public override void BindIndexBuffer(GPUBuffer buffer, ulong offset, IndexType indexType)
        {
            ThrowIfDisposed();
            var bufDx = (GPUBufferDX12)buffer;
            var view = new IndexBufferView
            {
                BufferLocation = bufDx.GpuVirtualAddress + offset,
                SizeInBytes = (uint)(bufDx.SizeBytes - offset),
                Format = indexType == IndexType.UInt32 ? Silk.NET.DXGI.Format.FormatR32Uint : Silk.NET.DXGI.Format.FormatR16Uint
            };
            _list.Handle->IASetIndexBuffer(&view);
        }

        public override void BindTexture(Texture texture, uint slot = 0)
        {
            ThrowIfDisposed();
            var texDx = (TextureDX12)texture;
            int rootIndex = _boundPipeline?.TextureTableRootIndex ?? 1;
            _list.Handle->SetGraphicsRootDescriptorTable((uint)rootIndex, texDx.DefaultSrvGpu);
        }

        public override void Draw(uint vertexCount, uint instanceCount = 1, uint firstVertex = 0, uint firstInstance = 0)
        {
            ThrowIfDisposed();
            _list.Handle->DrawInstanced(vertexCount, instanceCount, firstVertex, firstInstance);
        }

        public override void DrawIndexed(uint indexCount, uint instanceCount = 1, uint firstIndex = 0, int vertexOffset = 0, uint firstInstance = 0)
        {
            ThrowIfDisposed();
            _list.Handle->DrawIndexedInstanced(indexCount, instanceCount, firstIndex, vertexOffset, firstInstance);
        }

        public override void DrawIndirect(GPUBuffer buffer, ulong offset, uint drawCount, uint stride) => throw new NotSupportedException("DX12: indirect draws are not yet implemented.");
        public override void DrawIndexedIndirect(GPUBuffer buffer, ulong offset, uint drawCount, uint stride) => throw new NotSupportedException("DX12: indexed indirect draws are not yet implemented.");
        public override void DrawIndexedIndirectCount(GPUBuffer buffer, ulong offset, GPUBuffer countBuffer, ulong countOffset, uint maxDrawCount, uint stride) => throw new NotSupportedException("DX12: indirect draw-count is not yet implemented.");

        public override void Dispatch(uint groupCountX, uint groupCountY, uint groupCountZ)
        {
            ThrowIfDisposed();
            _list.Handle->Dispatch(groupCountX, groupCountY, groupCountZ);
        }

        public override void PushConstants(uint offsetBytes, uint sizeBytes, void* data)
        {
            ThrowIfDisposed();
            if (_boundPipeline == null)
                throw new InvalidOperationException("PushConstants requires a bound pipeline.");
            ApplyPushConstants(_boundPipeline, offsetBytes, sizeBytes, data);
        }

        public override void PushConstants(ShaderStage stages, uint offsetBytes, uint sizeBytes, void* data)
        {
            _ = stages;
            PushConstants(offsetBytes, sizeBytes, data);
        }

        public override void PushConstants(PipelineState layoutOwner, ShaderStage stages, uint offset, uint size, void* data)
        {
            _ = stages;
            ThrowIfDisposed();
            ApplyPushConstants((PipelineStateDX12)layoutOwner, offset, size, data);
        }

        private void ApplyPushConstants(PipelineStateDX12 dx, uint offsetBytes, uint sizeBytes, void* data)
        {
            if (dx.PushConstantsRootIndex < 0 || sizeBytes == 0 || data == null)
                return;

            if (dx.PushConstantsAreRootCbv)
            {
                // Root CBV replaces root constants when the 64-DWORD budget would be exceeded.
                // Offset>0 is uncommon; copy the whole region into a fresh aligned CBV slot.
                if (offsetBytes != 0)
                    throw new NotSupportedException("DX12 root-CBV push path requires offset 0.");
                ulong gpuAddress = _api.WriteTransientRootCbv(data, sizeBytes);
                if (dx.BindPoint == PipelineBindPoint.Compute)
                    _list.Handle->SetComputeRootConstantBufferView((uint)dx.PushConstantsRootIndex, gpuAddress);
                else
                    _list.Handle->SetGraphicsRootConstantBufferView((uint)dx.PushConstantsRootIndex, gpuAddress);
                return;
            }

            if (dx.BindPoint == PipelineBindPoint.Compute)
                _list.Handle->SetComputeRoot32BitConstants((uint)dx.PushConstantsRootIndex, sizeBytes / 4u, data, offsetBytes / 4u);
            else
                _list.Handle->SetGraphicsRoot32BitConstants((uint)dx.PushConstantsRootIndex, sizeBytes / 4u, data, offsetBytes / 4u);
        }

        public override void PipelineBarrier(ReadOnlySpan<Barrier> barriers)
        {
            ThrowIfDisposed();
            foreach (var b in barriers)
            {
                if (b.Texture is TextureDX12 texDx)
                {
                    var after = DX12Conversions.ToDx(b.After);
                    var before = texDx.CurrentState;
                    if (before != after)
                    {
                        TransitionResource(texDx.Resource.Handle, before, after);
                        texDx.CurrentState = after;
                    }
                }
                else if (b.Buffer is GPUBufferDX12 bufDx)
                {
                    // Prefer tracked state (same as textures) — caller Before is a hint only.
                    var after = DX12Conversions.ToDx(b.After);
                    var before = bufDx.CurrentState;
                    if (before != after)
                    {
                        TransitionResource(bufDx.Resource.Handle, before, after);
                        bufDx.CurrentState = after;
                    }
                }
            }
        }

        public override void TransitionTexture(Texture texture, ResourceState before, ResourceState after, uint baseMip = 0, uint mipCount = 1)
        {
            ThrowIfDisposed();
            _ = before;
            _ = baseMip;
            _ = mipCount;
            var texDx = (TextureDX12)texture;
            var dxAfter = DX12Conversions.ToDx(after);
            // Always transition from the tracked GPU state — callers often pass Undefined,
            // which would emit an invalid COMMON→X barrier on RTV/DSV resources and can hang the GPU.
            var dxBefore = texDx.CurrentState;
            if (dxBefore == dxAfter)
                return;
            TransitionResource(texDx.Resource.Handle, dxBefore, dxAfter);
            texDx.CurrentState = dxAfter;
        }

        public override void CopyBuffer(GPUBuffer src, GPUBuffer dst, ulong srcOffset, ulong dstOffset, ulong size)
        {
            ThrowIfDisposed();
            var srcDx = (GPUBufferDX12)src;
            var dstDx = (GPUBufferDX12)dst;

            // UPLOAD heaps stay GENERIC_READ; DEFAULT heaps need COPY_SOURCE / COPY_DEST.
            if (srcDx.MemoryUsage != GPUMemoryUsage.HostVisible
                && srcDx.CurrentState != ResourceStates.ResourceStateCopySource
                && srcDx.CurrentState != ResourceStates.ResourceStateGenericRead)
            {
                TransitionResource(srcDx.Resource.Handle, srcDx.CurrentState, ResourceStates.ResourceStateCopySource);
                srcDx.CurrentState = ResourceStates.ResourceStateCopySource;
            }
            if (dstDx.MemoryUsage != GPUMemoryUsage.HostVisible
                && dstDx.CurrentState != ResourceStates.ResourceStateCopyDest)
            {
                TransitionResource(dstDx.Resource.Handle, dstDx.CurrentState, ResourceStates.ResourceStateCopyDest);
                dstDx.CurrentState = ResourceStates.ResourceStateCopyDest;
            }

            _list.Handle->CopyBufferRegion(dstDx.Resource.Handle, dstOffset, srcDx.Resource.Handle, srcOffset, size);
        }

        public override void FillBuffer(GPUBuffer buffer, ulong offset, ulong size, uint data) => throw new NotSupportedException("DX12: FillBuffer requires a compute-shader fallback (not yet implemented).");

        public override void CopyBufferToTexture(GPUBuffer src, Texture dst, uint width, uint height, uint depth = 1, ulong srcOffset = 0, uint mipLevel = 0)
        {
            ThrowIfDisposed();
            var srcDx = (GPUBufferDX12)src;
            var dstDx = (TextureDX12)dst;

            // NOTE: assumes the source buffer's row pitch is already 256-byte aligned
            // (D3D12_TEXTURE_DATA_PITCH_ALIGNMENT). TextureDX12.UploadRGBA8 builds its own
            // aligned staging buffer instead of going through this path.
            uint bpp = DX12Conversions.FormatBytesPerPixel(dstDx.Format);
            uint rowPitch = (width * bpp + 255u) & ~255u;

            var srcLocation = new TextureCopyLocation
            {
                PResource = srcDx.Resource.Handle,
                Type = TextureCopyType.TextureCopyTypePlacedFootprint
            };
            srcLocation.Anonymous.PlacedFootprint = new PlacedSubresourceFootprint
            {
                Offset = srcOffset,
                Footprint = new SubresourceFootprint
                {
                    Format = DX12Conversions.ToDx(dstDx.Format),
                    Width = width,
                    Height = height,
                    Depth = depth,
                    RowPitch = rowPitch
                }
            };

            var dstLocation = new TextureCopyLocation
            {
                PResource = dstDx.Resource.Handle,
                Type = TextureCopyType.TextureCopyTypeSubresourceIndex
            };
            dstLocation.Anonymous.SubresourceIndex = mipLevel;

            _list.Handle->CopyTextureRegion(&dstLocation, 0, 0, 0, &srcLocation, (Box*)null);
        }

        public override void CopyTextureRegion(Texture src, ResourceState srcState, Texture dst, ResourceState dstState, int srcX, int srcY, int dstX, int dstY, uint width, uint height)
        {
            ThrowIfDisposed();
            var srcDx = (TextureDX12)src;
            var dstDx = (TextureDX12)dst;

            var srcLocation = new TextureCopyLocation { PResource = srcDx.Resource.Handle, Type = TextureCopyType.TextureCopyTypeSubresourceIndex };
            srcLocation.Anonymous.SubresourceIndex = 0;
            var dstLocation = new TextureCopyLocation { PResource = dstDx.Resource.Handle, Type = TextureCopyType.TextureCopyTypeSubresourceIndex };
            dstLocation.Anonymous.SubresourceIndex = 0;

            var box = new Box
            {
                Left = (uint)Math.Max(0, srcX),
                Top = (uint)Math.Max(0, srcY),
                Front = 0,
                Right = (uint)Math.Max(0, srcX) + width,
                Bottom = (uint)Math.Max(0, srcY) + height,
                Back = 1
            };
            _list.Handle->CopyTextureRegion(&dstLocation, (uint)Math.Max(0, dstX), (uint)Math.Max(0, dstY), 0, &srcLocation, &box);
        }

        public override void CopyTextureSubresource(Texture src, uint srcMip, uint srcLayer, Texture dst, uint dstMip, uint dstLayer)
        {
            ThrowIfDisposed();
            var srcDx = (TextureDX12)src;
            var dstDx = (TextureDX12)dst;
            uint srcIndex = srcMip + srcLayer * Math.Max(1u, srcDx.MipLevels);
            uint dstIndex = dstMip + dstLayer * Math.Max(1u, dstDx.MipLevels);

            var srcLocation = new TextureCopyLocation
            {
                PResource = srcDx.Resource.Handle,
                Type = TextureCopyType.TextureCopyTypeSubresourceIndex
            };
            srcLocation.Anonymous.SubresourceIndex = srcIndex;
            var dstLocation = new TextureCopyLocation
            {
                PResource = dstDx.Resource.Handle,
                Type = TextureCopyType.TextureCopyTypeSubresourceIndex
            };
            dstLocation.Anonymous.SubresourceIndex = dstIndex;
            _list.Handle->CopyTextureRegion(&dstLocation, 0, 0, 0, &srcLocation, (Box*)null);
        }

        public override void BlitTexture(Texture src, Texture dst, ResourceState srcState, ResourceState dstState) => throw new NotSupportedException("DX12: filtered blit requires a shader-based fallback (not yet implemented).");

        public override void ClearColorTexture(TextureView view, in ClearValue clear)
        {
            ThrowIfDisposed();
            var viewDx = (TextureViewDX12)view;
            float* color = stackalloc float[4];
            color[0] = clear.R; color[1] = clear.G; color[2] = clear.B; color[3] = clear.A;
            _list.Handle->ClearRenderTargetView(viewDx.CpuHandle, color, 0, (Box2D<int>*)null);
        }

        public override void ClearDepthTexture(TextureView view, float depth)
        {
            ThrowIfDisposed();
            var viewDx = (TextureViewDX12)view;
            _list.Handle->ClearDepthStencilView(viewDx.CpuHandle, ClearFlags.ClearFlagDepth, depth, 0, 0, (Box2D<int>*)null);
        }

        public override void ClearDepthImage(nint imageHandle, ResourceState layout, float depth, uint baseArrayLayer = 0, uint layerCount = 1)
        {
            ThrowIfDisposed();
            var handle = new CpuDescriptorHandle { Ptr = (nuint)imageHandle };
            _list.Handle->ClearDepthStencilView(handle, ClearFlags.ClearFlagDepth, depth, 0, 0, (Box2D<int>*)null);
        }

        public override void TransitionImage(nint imageHandle, ResourceState before, ResourceState after, bool depthAspect = false, uint baseMip = 0, uint mipCount = 1, uint baseLayer = 0, uint layerCount = 1)
        {
            ThrowIfDisposed();
            if (_api.TryGetBackBuffer(imageHandle, out var resource, out int idx))
            {
                TransitionResource(resource, DX12Conversions.ToDx(before), DX12Conversions.ToDx(after));
                _api.SetBackBufferState(idx, DX12Conversions.ToDx(after));
                return;
            }
            throw new NotSupportedException("DX12: TransitionImage requires a Texture-wrapped resource (raw view-handle lookup is only supported for swapchain images).");
        }

        public override void MemoryBarrier(PipelineStageMask srcStages, PipelineStageMask dstStages, ResourceState before, ResourceState after)
        {
            ThrowIfDisposed();
            _ = srcStages; _ = dstStages; _ = before; _ = after;
            // A zeroed UAV barrier (null pResource) is a global "wait for all UAV writes" barrier.
            var barrier = new Silk.NET.Direct3D12.ResourceBarrier
            {
                Type = ResourceBarrierType.ResourceBarrierTypeUav,
                Flags = ResourceBarrierFlags.ResourceBarrierFlagNone
            };
            _list.Handle->ResourceBarrier(1, &barrier);
        }

        public override void ClearDepthAttachment(float depth, int x = 0, int y = 0, int width = -1, int height = -1)
        {
            ThrowIfDisposed();
            if (_activeDsvHandle is not { } dsv)
                return;

            if (width < 0 || height < 0)
            {
                _list.Handle->ClearDepthStencilView(dsv, ClearFlags.ClearFlagDepth, depth, 0, 0, (Box2D<int>*)null);
            }
            else
            {
                var rect = new Box2D<int>(x, y, x + width, y + height);
                _list.Handle->ClearDepthStencilView(dsv, ClearFlags.ClearFlagDepth, depth, 0, 1, &rect);
            }
        }

        public override void ResetQueryPool(nint queryPoolHandle, uint firstQuery, uint queryCount) => throw new NotSupportedException("DX12: query pools are not yet implemented.");
        public override void WriteTimestamp(PipelineStageMask stage, nint queryPoolHandle, uint query) => throw new NotSupportedException("DX12: query pools are not yet implemented.");

        public override void Dispose()
        {
            if (_disposed)
                return;

            _list.Dispose();
            if (_ownsAllocator)
                _allocator.Dispose();

            _disposed = true;
            GC.SuppressFinalize(this);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(CommandBufferDX12));
        }
    }
}
