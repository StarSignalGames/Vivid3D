using System;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;
using DxFormat = Silk.NET.DXGI.Format;
using DxClearValue = Silk.NET.Direct3D12.ClearValue;

namespace Virtual3D.Graphics.DX12
{
    /// <summary>
    /// Direct3D 12 texture backed by a committed ID3D12Resource. The default view is an SRV
    /// allocated in the device's shader-visible CBV_SRV_UAV heap for sampled/storage textures.
    /// </summary>
    public unsafe sealed class TextureDX12 : Texture
    {
        private readonly GraphicsAPIDX12 _api;
        internal ComPtr<ID3D12Resource> Resource;
        private readonly uint _width;
        private readonly uint _height;
        private readonly uint _depth;
        private readonly uint _mipLevels;
        private readonly GPUFormat _format;
        private readonly TextureUsage _usage;
        private readonly TextureDimension _dimension;
        private readonly TextureViewDX12 _defaultView;
        private readonly DescriptorAllocation _defaultAlloc;
        private TextureViewDX12? _sampledView;
        private DescriptorAllocation? _sampledAlloc;
        private TextureViewDX12? _storageView;
        private DescriptorAllocation? _storageAlloc;
        private readonly bool _defaultIsRtv;
        private readonly bool _defaultIsDsv;
        private readonly bool _defaultIsSrv;
        private readonly uint _arrayLayers;
        internal ResourceStates CurrentState;
        private bool _disposed;

        public override nint NativeHandle => _disposed ? 0 : (nint)Resource.Handle;
        public override nint NativeViewHandle => _defaultView.NativeHandle;
        public bool IsDisposed => _disposed;
        public override uint Width => _width;
        public override uint Height => _height;
        public override uint Depth => _depth;
        public override uint MipLevels => _mipLevels;
        public override GPUFormat Format => _format;
        public override TextureUsage Usage => _usage;
        public override TextureDimension Dimension => _dimension;
        public override ulong Id => (ulong)(nint)Resource.Handle;
        public override TextureView DefaultView => _defaultView;
        public override TextureView SampledView => _sampledView ?? _defaultView;
        public override TextureView StorageView => _storageView ?? _defaultView;
        internal uint ArrayLayers => _arrayLayers;
        internal GpuDescriptorHandle DefaultSrvGpu => (_sampledAlloc ?? _defaultAlloc).Gpu;
        internal DescriptorAllocation DefaultAllocation => _sampledAlloc ?? _defaultAlloc;

        internal TextureDX12(GraphicsAPIDX12 api, in TextureDesc desc)
        {
            _api = api;
            _width = Math.Max(1u, desc.Width);
            _height = Math.Max(1u, desc.Height);
            _depth = Math.Max(1u, desc.Depth);
            _mipLevels = Math.Max(1u, desc.MipLevels);
            _format = desc.Format;
            _usage = desc.Usage;
            _dimension = desc.Dimension;
            _arrayLayers = _dimension == TextureDimension.Cube
                ? Math.Max(6u, desc.ArrayLayers)
                : Math.Max(1u, desc.ArrayLayers);

            var resourceDesc = new ResourceDesc
            {
                Dimension = _dimension == TextureDimension.Tex3D ? ResourceDimension.ResourceDimensionTexture3D : ResourceDimension.ResourceDimensionTexture2D,
                Alignment = 0,
                Width = _width,
                Height = _height,
                DepthOrArraySize = (ushort)(_dimension == TextureDimension.Tex3D ? _depth : _arrayLayers),
                MipLevels = (ushort)_mipLevels,
                Format = DX12Conversions.ResourceFormatFor(_format, _usage),
                SampleDesc = new Silk.NET.DXGI.SampleDesc(1, 0),
                Layout = TextureLayout.TextureLayoutUnknown,
                Flags = DX12Conversions.ToDxResourceFlags(_usage)
            };

            bool isRtv = (_usage & TextureUsage.ColorAttachment) != 0;
            bool isDsv = (_usage & TextureUsage.DepthStencil) != 0;

            var heapProps = new HeapProperties { Type = Silk.NET.Direct3D12.HeapType.HeapTypeDefault };

            DxClearValue clearValue = default;
            DxClearValue* pClear = null;
            if (isRtv)
            {
                CurrentState = ResourceStates.ResourceStateRenderTarget;
                clearValue.Format = DX12Conversions.ToDx(_format);
                // Default optimized clear; actual ClearRenderTargetView values may still differ slightly.
                clearValue.Anonymous.Color[0] = 0f;
                clearValue.Anonymous.Color[1] = 0f;
                clearValue.Anonymous.Color[2] = 0f;
                clearValue.Anonymous.Color[3] = 0f;
                pClear = &clearValue;
            }
            else if (isDsv)
            {
                CurrentState = ResourceStates.ResourceStateDepthWrite;
                clearValue.Format = DX12Conversions.DsvFormatFor(_format);
                clearValue.Anonymous.DepthStencil.Depth = 1f;
                clearValue.Anonymous.DepthStencil.Stencil = 0;
                pClear = &clearValue;
            }
            else
            {
                CurrentState = ResourceStates.ResourceStateCommon;
            }

            int hr = api.Device.CreateCommittedResource(&heapProps, HeapFlags.HeapFlagNone, &resourceDesc, CurrentState, pClear, out Resource);
            SilkMarshal.ThrowHResult(hr);

            _defaultIsRtv = isRtv;
            _defaultIsDsv = isDsv;
            _defaultIsSrv = false;

            if (isDsv)
            {
                _defaultAlloc = api.DsvHeap.Allocate();
                var dsvDesc = new DepthStencilViewDesc
                {
                    Format = DX12Conversions.DsvFormatFor(_format)
                };
                if (_arrayLayers > 1 || _dimension == TextureDimension.Cube)
                {
                    // Full-resource DSV on an array/cube must use TEXTURE2DARRAY (enum value 4).
                    dsvDesc.ViewDimension = (DsvDimension)4;
                    dsvDesc.Anonymous.Texture2DArray.MipSlice = 0;
                    dsvDesc.Anonymous.Texture2DArray.FirstArraySlice = 0;
                    dsvDesc.Anonymous.Texture2DArray.ArraySize = _arrayLayers;
                }
                else
                {
                    dsvDesc.ViewDimension = DsvDimension.DsvDimensionTexture2D;
                    dsvDesc.Anonymous.Texture2D.MipSlice = 0;
                }
                api.Device.Handle->CreateDepthStencilView(Resource.Handle, &dsvDesc, _defaultAlloc.Cpu);
                _defaultView = new TextureViewDX12(this, _defaultAlloc, _format, isDepth: true, isRtv: false);
            }
            else if (isRtv)
            {
                _defaultAlloc = api.RtvHeap.Allocate();
                var rtvDesc = new RenderTargetViewDesc
                {
                    Format = DX12Conversions.ToDx(_format),
                    ViewDimension = RtvDimension.RtvDimensionTexture2D
                };
                rtvDesc.Anonymous.Texture2D.MipSlice = 0;
                rtvDesc.Anonymous.Texture2D.PlaneSlice = 0;
                api.Device.Handle->CreateRenderTargetView(Resource.Handle, &rtvDesc, _defaultAlloc.Cpu);
                _defaultView = new TextureViewDX12(this, _defaultAlloc, _format, isDepth: false, isRtv: true);
            }
            else
            {
                // Sampled and/or storage without attachment: default view is SRV.
                _defaultAlloc = api.CbvSrvUavHeap.Allocate();
                _defaultIsSrv = true;
                CreateSrvInto(_defaultAlloc);
                _defaultView = new TextureViewDX12(this, _defaultAlloc, _format, isDepth: false, isRtv: false);
            }

            if ((_usage & TextureUsage.Sampled) != 0 && (isRtv || isDsv))
            {
                _sampledAlloc = api.CbvSrvUavHeap.Allocate();
                CreateSrvInto(_sampledAlloc.Value);
                _sampledView = new TextureViewDX12(this, _sampledAlloc.Value, _format, isDepth: false, isRtv: false);
            }

            if ((_usage & TextureUsage.Storage) != 0)
            {
                _storageAlloc = api.CbvSrvUavHeap.Allocate();
                CreateUavInto(_storageAlloc.Value);
                _storageView = new TextureViewDX12(this, _storageAlloc.Value, _format, isDepth: false, isRtv: false, isStorage: true);
            }
        }

        private void CreateSrvInto(DescriptorAllocation alloc)
        {
            var srvDesc = new ShaderResourceViewDesc
            {
                Format = DX12Conversions.SrvFormatFor(_format),
                Shader4ComponentMapping = 0x1688
            };
            if (_dimension == TextureDimension.Cube)
            {
                srvDesc.ViewDimension = (SrvDimension)9; // D3D12_SRV_DIMENSION_TEXTURECUBE (5 is TEXTURE2DARRAY!)
                srvDesc.Anonymous.TextureCube.MostDetailedMip = 0;
                srvDesc.Anonymous.TextureCube.MipLevels = Math.Max(1u, _mipLevels);
                srvDesc.Anonymous.TextureCube.ResourceMinLODClamp = 0f;
            }
            else if (_dimension == TextureDimension.Tex3D)
            {
                srvDesc.ViewDimension = SrvDimension.SrvDimensionTexture3D;
                srvDesc.Anonymous.Texture3D.MostDetailedMip = 0;
                srvDesc.Anonymous.Texture3D.MipLevels = _mipLevels;
                srvDesc.Anonymous.Texture3D.ResourceMinLODClamp = 0f;
            }
            else
            {
                srvDesc.ViewDimension = SrvDimension.SrvDimensionTexture2D;
                srvDesc.Anonymous.Texture2D.MostDetailedMip = 0;
                srvDesc.Anonymous.Texture2D.MipLevels = _mipLevels;
                srvDesc.Anonymous.Texture2D.PlaneSlice = 0;
                srvDesc.Anonymous.Texture2D.ResourceMinLODClamp = 0f;
            }
            _api.Device.Handle->CreateShaderResourceView(Resource.Handle, &srvDesc, alloc.Cpu);
        }

        private void CreateUavInto(DescriptorAllocation alloc)
        {
            var uavDesc = new UnorderedAccessViewDesc
            {
                Format = DX12Conversions.ToDx(_format)
            };
            if (_dimension == TextureDimension.Cube || _arrayLayers > 1)
            {
                uavDesc.ViewDimension = (UavDimension)5; // TEXTURE2DARRAY
                uavDesc.Anonymous.Texture2DArray.MipSlice = 0;
                uavDesc.Anonymous.Texture2DArray.FirstArraySlice = 0;
                uavDesc.Anonymous.Texture2DArray.ArraySize = _arrayLayers;
                uavDesc.Anonymous.Texture2DArray.PlaneSlice = 0;
            }
            else if (_dimension == TextureDimension.Tex3D)
            {
                // D3D12_UAV_DIMENSION_TEXTURE3D == 8
                uavDesc.ViewDimension = (UavDimension)8;
                uavDesc.Anonymous.Texture3D.MipSlice = 0;
                uavDesc.Anonymous.Texture3D.FirstWSlice = 0;
                uavDesc.Anonymous.Texture3D.WSize = _depth;
            }
            else
            {
                uavDesc.ViewDimension = UavDimension.UavDimensionTexture2D;
                uavDesc.Anonymous.Texture2D.MipSlice = 0;
                uavDesc.Anonymous.Texture2D.PlaneSlice = 0;
            }
            _api.Device.Handle->CreateUnorderedAccessView(Resource.Handle, null, &uavDesc, alloc.Cpu);
        }

        public override void UploadRGBA8(ReadOnlySpan<byte> pixels)
        {
            ThrowIfDisposed();
            UploadRGBA8Mip(0, _width, _height, pixels);
            if (_mipLevels > 1 && _dimension == TextureDimension.Tex2D && _format == GPUFormat.R8G8B8A8Unorm)
                GenerateBoxMipsRGBA8(pixels);
        }

        /// <summary>CPU box-filter mip chain (matches VulkanTexture GenerateMipmaps for material maps).</summary>
        private void GenerateBoxMipsRGBA8(ReadOnlySpan<byte> mip0)
        {
            uint w = _width, h = _height;
            byte[] prev = mip0.Slice(0, (int)(w * h * 4u)).ToArray();
            for (uint mip = 1; mip < _mipLevels; mip++)
            {
                uint nw = Math.Max(1u, w / 2u);
                uint nh = Math.Max(1u, h / 2u);
                var next = new byte[nw * nh * 4u];
                for (uint y = 0; y < nh; y++)
                {
                    for (uint x = 0; x < nw; x++)
                    {
                        uint x0 = Math.Min(x * 2u, w - 1);
                        uint y0 = Math.Min(y * 2u, h - 1);
                        uint x1 = Math.Min(x0 + 1, w - 1);
                        uint y1 = Math.Min(y0 + 1, h - 1);
                        for (int c = 0; c < 4; c++)
                        {
                            int sum = prev[(y0 * w + x0) * 4 + c]
                                    + prev[(y0 * w + x1) * 4 + c]
                                    + prev[(y1 * w + x0) * 4 + c]
                                    + prev[(y1 * w + x1) * 4 + c];
                            next[(y * nw + x) * 4 + c] = (byte)(sum / 4);
                        }
                    }
                }
                UploadRGBA8Mip(mip, nw, nh, next);
                prev = next;
                w = nw;
                h = nh;
            }
        }

        private void UploadRGBA8Mip(uint mipLevel, uint width, uint height, ReadOnlySpan<byte> pixels)
        {
            ThrowIfDisposed();
            ulong expected = (ulong)width * height * 4u;
            if ((ulong)pixels.Length < expected)
                throw new ArgumentException($"Expected at least {expected} bytes of RGBA8 data for mip {mipLevel}.", nameof(pixels));

            const uint rowAlign = 256;
            uint srcRowBytes = width * 4u;
            uint dstRowPitch = (srcRowBytes + rowAlign - 1) & ~(rowAlign - 1);
            ulong uploadSize = (ulong)dstRowPitch * height;

            var heapProps = new HeapProperties { Type = Silk.NET.Direct3D12.HeapType.HeapTypeUpload };
            var uploadDesc = new ResourceDesc
            {
                Dimension = ResourceDimension.ResourceDimensionBuffer,
                Alignment = 0,
                Width = uploadSize,
                Height = 1,
                DepthOrArraySize = 1,
                MipLevels = 1,
                Format = DxFormat.FormatUnknown,
                SampleDesc = new Silk.NET.DXGI.SampleDesc(1, 0),
                Layout = TextureLayout.TextureLayoutRowMajor,
                Flags = ResourceFlags.ResourceFlagNone
            };

            ComPtr<ID3D12Resource> upload = default;
            int hr = _api.Device.CreateCommittedResource(&heapProps, HeapFlags.HeapFlagNone, &uploadDesc, ResourceStates.ResourceStateGenericRead, null, out upload);
            SilkMarshal.ThrowHResult(hr);

            void* mapped = null;
            upload.Handle->Map(0, (Silk.NET.Direct3D12.Range*)null, &mapped);
            fixed (byte* pSrc = pixels)
            {
                for (uint y = 0; y < height; y++)
                {
                    System.Buffer.MemoryCopy(
                        pSrc + (ulong)y * srcRowBytes,
                        (byte*)mapped + (ulong)y * dstRowPitch,
                        dstRowPitch,
                        srcRowBytes);
                }
            }
            upload.Handle->Unmap(0, (Silk.NET.Direct3D12.Range*)null);

            ID3D12Resource* uploadPtr = upload.Handle;
            ID3D12Resource* dstPtr = Resource.Handle;
            DxFormat format = DX12Conversions.ToDx(_format);
            uint rowPitch = dstRowPitch;
            uint mip = mipLevel;
            uint copyW = width;
            uint copyH = height;
            var before = CurrentState;

            _api.ExecuteImmediate(QueueKind.Graphics, cmd =>
            {
                var cmdDx = (CommandBufferDX12)cmd;
                var srcLocation = new TextureCopyLocation
                {
                    PResource = uploadPtr,
                    Type = TextureCopyType.TextureCopyTypePlacedFootprint
                };
                srcLocation.Anonymous.PlacedFootprint = new PlacedSubresourceFootprint
                {
                    Offset = 0,
                    Footprint = new SubresourceFootprint
                    {
                        Format = format,
                        Width = copyW,
                        Height = copyH,
                        Depth = 1,
                        RowPitch = rowPitch
                    }
                };
                var dstLocation = new TextureCopyLocation
                {
                    PResource = dstPtr,
                    Type = TextureCopyType.TextureCopyTypeSubresourceIndex
                };
                dstLocation.Anonymous.SubresourceIndex = mip;

                cmdDx.TransitionResource(dstPtr, before, ResourceStates.ResourceStateCopyDest);
                cmdDx.NativeList.Handle->CopyTextureRegion(&dstLocation, 0, 0, 0, &srcLocation, (Box*)null);
                cmdDx.TransitionResource(dstPtr, ResourceStates.ResourceStateCopyDest, ResourceStates.ResourceStateAllShaderResource);
            });
            CurrentState = ResourceStates.ResourceStateAllShaderResource;

            upload.Dispose();
        }

        public override void UploadFloatRGBA(ReadOnlySpan<float> pixels)
        {
            ThrowIfDisposed();
            ulong expectedFloats = (ulong)_width * _height * 4u;
            if ((ulong)pixels.Length < expectedFloats)
                throw new ArgumentException($"Expected at least {expectedFloats} floats of RGBA32F data.", nameof(pixels));

            const uint rowAlign = 256;
            uint srcRowBytes = _width * 16u;
            uint dstRowPitch = (srcRowBytes + rowAlign - 1) & ~(rowAlign - 1);
            ulong uploadSize = (ulong)dstRowPitch * _height;

            var heapProps = new HeapProperties { Type = Silk.NET.Direct3D12.HeapType.HeapTypeUpload };
            var uploadDesc = new ResourceDesc
            {
                Dimension = ResourceDimension.ResourceDimensionBuffer,
                Alignment = 0,
                Width = uploadSize,
                Height = 1,
                DepthOrArraySize = 1,
                MipLevels = 1,
                Format = DxFormat.FormatUnknown,
                SampleDesc = new Silk.NET.DXGI.SampleDesc(1, 0),
                Layout = TextureLayout.TextureLayoutRowMajor,
                Flags = ResourceFlags.ResourceFlagNone
            };

            ComPtr<ID3D12Resource> upload = default;
            int hr = _api.Device.CreateCommittedResource(&heapProps, HeapFlags.HeapFlagNone, &uploadDesc, ResourceStates.ResourceStateGenericRead, null, out upload);
            SilkMarshal.ThrowHResult(hr);

            void* mapped = null;
            upload.Handle->Map(0, (Silk.NET.Direct3D12.Range*)null, &mapped);
            fixed (float* pSrc = pixels)
            {
                byte* srcBytes = (byte*)pSrc;
                for (uint y = 0; y < _height; y++)
                {
                    System.Buffer.MemoryCopy(
                        srcBytes + (ulong)y * srcRowBytes,
                        (byte*)mapped + (ulong)y * dstRowPitch,
                        dstRowPitch,
                        srcRowBytes);
                }
            }
            upload.Handle->Unmap(0, (Silk.NET.Direct3D12.Range*)null);

            ID3D12Resource* uploadPtr = upload.Handle;
            ID3D12Resource* dstPtr = Resource.Handle;
            DxFormat format = DX12Conversions.ToDx(_format);
            uint width = _width;
            uint height = _height;
            uint rowPitch = dstRowPitch;
            var before = CurrentState;

            _api.ExecuteImmediate(QueueKind.Graphics, cmd =>
            {
                var cmdDx = (CommandBufferDX12)cmd;
                var srcLocation = new TextureCopyLocation
                {
                    PResource = uploadPtr,
                    Type = TextureCopyType.TextureCopyTypePlacedFootprint
                };
                srcLocation.Anonymous.PlacedFootprint = new PlacedSubresourceFootprint
                {
                    Offset = 0,
                    Footprint = new SubresourceFootprint
                    {
                        Format = format,
                        Width = width,
                        Height = height,
                        Depth = 1,
                        RowPitch = rowPitch
                    }
                };
                var dstLocation = new TextureCopyLocation
                {
                    PResource = dstPtr,
                    Type = TextureCopyType.TextureCopyTypeSubresourceIndex
                };
                dstLocation.Anonymous.SubresourceIndex = 0;

                cmdDx.TransitionResource(dstPtr, before, ResourceStates.ResourceStateCopyDest);
                cmdDx.NativeList.Handle->CopyTextureRegion(&dstLocation, 0, 0, 0, &srcLocation, (Box*)null);
                cmdDx.TransitionResource(dstPtr, ResourceStates.ResourceStateCopyDest, ResourceStates.ResourceStateAllShaderResource);
            });
            CurrentState = ResourceStates.ResourceStateAllShaderResource;

            upload.Dispose();
        }

        public override void Dispose()
        {
            if (_disposed)
                return;

            _storageView?.Dispose();
            if (_storageAlloc is { } st)
                _api.CbvSrvUavHeap.Free(st);

            _sampledView?.Dispose();
            if (_sampledAlloc is { } sa)
                _api.CbvSrvUavHeap.Free(sa);

            _defaultView.Dispose();
            if (_defaultIsDsv)
                _api.DsvHeap.Free(_defaultAlloc);
            else if (_defaultIsRtv)
                _api.RtvHeap.Free(_defaultAlloc);
            else
                _api.CbvSrvUavHeap.Free(_defaultAlloc);

            Resource.Dispose();
            _disposed = true;
            GC.SuppressFinalize(this);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(TextureDX12));
        }
    }
}
