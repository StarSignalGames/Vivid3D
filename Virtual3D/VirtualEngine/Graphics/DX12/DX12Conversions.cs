using System;
using Silk.NET.Direct3D12;
using DxFormat = Silk.NET.DXGI.Format;

namespace Virtual3D.Graphics.DX12
{
    /// <summary>
    /// GPUFormat / ResourceState / usage conversions between the API-agnostic HAL types
    /// and Direct3D 12 (Silk.NET.Direct3D12 / Silk.NET.DXGI) native types.
    /// </summary>
    internal static class DX12Conversions
    {
        public static DxFormat ToDx(GPUFormat format) => format switch
        {
            GPUFormat.R8G8B8A8Unorm => DxFormat.FormatR8G8B8A8Unorm,
            GPUFormat.B8G8R8A8Unorm => DxFormat.FormatB8G8R8A8Unorm,
            GPUFormat.R16G16B16A16Sfloat => DxFormat.FormatR16G16B16A16Float,
            GPUFormat.R32G32B32A32Sfloat => DxFormat.FormatR32G32B32A32Float,
            GPUFormat.R32G32B32Sfloat => DxFormat.FormatR32G32B32Float,
            GPUFormat.R32G32Sfloat => DxFormat.FormatR32G32Float,
            GPUFormat.R32G32Uint => DxFormat.FormatR32G32Uint,
            GPUFormat.R32Uint => DxFormat.FormatR32Uint,
            GPUFormat.R32Sfloat => DxFormat.FormatR32Float,
            GPUFormat.R16Sfloat => DxFormat.FormatR16Float,
            GPUFormat.R16G16Sfloat => DxFormat.FormatR16G16Float,
            GPUFormat.R8Uint => DxFormat.FormatR8Uint,
            GPUFormat.R8Unorm => DxFormat.FormatR8Unorm,
            GPUFormat.A2B10G10R10UnormPack32 => DxFormat.FormatR10G10B10A2Unorm,
            GPUFormat.R32G32B32A32Sint => DxFormat.FormatR32G32B32A32Sint,
            GPUFormat.D32Sfloat => DxFormat.FormatD32Float,
            GPUFormat.D24UnormS8Uint => DxFormat.FormatD24UnormS8Uint,
            _ => DxFormat.FormatUnknown
        };

        public static GPUFormat FromDx(DxFormat format) => format switch
        {
            DxFormat.FormatR8G8B8A8Unorm => GPUFormat.R8G8B8A8Unorm,
            DxFormat.FormatB8G8R8A8Unorm => GPUFormat.B8G8R8A8Unorm,
            DxFormat.FormatR16G16B16A16Float => GPUFormat.R16G16B16A16Sfloat,
            DxFormat.FormatR32G32B32A32Float => GPUFormat.R32G32B32A32Sfloat,
            DxFormat.FormatR32G32B32Float => GPUFormat.R32G32B32Sfloat,
            DxFormat.FormatR32G32Float => GPUFormat.R32G32Sfloat,
            DxFormat.FormatR32G32Uint => GPUFormat.R32G32Uint,
            DxFormat.FormatR32Uint => GPUFormat.R32Uint,
            DxFormat.FormatR32Float => GPUFormat.R32Sfloat,
            DxFormat.FormatR16Float => GPUFormat.R16Sfloat,
            DxFormat.FormatR16G16Float => GPUFormat.R16G16Sfloat,
            DxFormat.FormatR8Uint => GPUFormat.R8Uint,
            DxFormat.FormatR8Unorm => GPUFormat.R8Unorm,
            DxFormat.FormatR10G10B10A2Unorm => GPUFormat.A2B10G10R10UnormPack32,
            DxFormat.FormatR32G32B32A32Sint => GPUFormat.R32G32B32A32Sint,
            DxFormat.FormatD32Float => GPUFormat.D32Sfloat,
            DxFormat.FormatD24UnormS8Uint => GPUFormat.D24UnormS8Uint,
            _ => GPUFormat.Undefined
        };

        /// <summary>True for the two depth formats that require a typeless resource format
        /// when a texture must be both a depth/stencil target and shader-sampled.</summary>
        public static bool IsDepthFormat(GPUFormat format) => format is GPUFormat.D32Sfloat or GPUFormat.D24UnormS8Uint;

        /// <summary>Resource-level format: typeless when the texture needs both DSV and SRV views.</summary>
        public static DxFormat ResourceFormatFor(GPUFormat format, TextureUsage usage)
        {
            bool needsTypeless = IsDepthFormat(format)
                && (usage & TextureUsage.DepthStencil) != 0
                && (usage & (TextureUsage.Sampled | TextureUsage.Storage)) != 0;
            if (!needsTypeless)
                return ToDx(format);

            return format switch
            {
                GPUFormat.D32Sfloat => DxFormat.FormatR32Typeless,
                GPUFormat.D24UnormS8Uint => DxFormat.FormatR24G8Typeless,
                _ => ToDx(format)
            };
        }

        public static DxFormat DsvFormatFor(GPUFormat format) => ToDx(format);

        public static DxFormat SrvFormatFor(GPUFormat format) => format switch
        {
            GPUFormat.D32Sfloat => DxFormat.FormatR32Float,
            GPUFormat.D24UnormS8Uint => DxFormat.FormatR24UnormX8Typeless,
            _ => ToDx(format)
        };

        public static ResourceStates ToDx(ResourceState state) => state switch
        {
            ResourceState.Undefined => ResourceStates.ResourceStateCommon,
            ResourceState.General => ResourceStates.ResourceStateUnorderedAccess,
            ResourceState.ShaderRead => ResourceStates.ResourceStateAllShaderResource,
            ResourceState.ShaderWrite => ResourceStates.ResourceStateUnorderedAccess,
            ResourceState.ColorAttachment => ResourceStates.ResourceStateRenderTarget,
            ResourceState.DepthAttachment => ResourceStates.ResourceStateDepthWrite,
            ResourceState.TransferSrc => ResourceStates.ResourceStateCopySource,
            ResourceState.TransferDst => ResourceStates.ResourceStateCopyDest,
            ResourceState.Present => ResourceStates.ResourceStateCommon,
            ResourceState.DepthRead => ResourceStates.ResourceStateDepthRead,
            _ => ResourceStates.ResourceStateCommon
        };

        public static ResourceFlags ToDxResourceFlags(TextureUsage usage)
        {
            ResourceFlags flags = ResourceFlags.ResourceFlagNone;
            if ((usage & TextureUsage.ColorAttachment) != 0) flags |= ResourceFlags.ResourceFlagAllowRenderTarget;
            if ((usage & TextureUsage.DepthStencil) != 0) flags |= ResourceFlags.ResourceFlagAllowDepthStencil;
            if ((usage & TextureUsage.Storage) != 0) flags |= ResourceFlags.ResourceFlagAllowUnorderedAccess;
            return flags;
        }

        public static Silk.NET.Core.Native.D3DPrimitiveTopology ToDx(PrimitiveTopology topology) => topology switch
        {
            PrimitiveTopology.TriangleStrip => Silk.NET.Core.Native.D3DPrimitiveTopology.D3DPrimitiveTopologyTrianglestrip,
            PrimitiveTopology.LineList => Silk.NET.Core.Native.D3DPrimitiveTopology.D3DPrimitiveTopologyLinelist,
            PrimitiveTopology.PointList => Silk.NET.Core.Native.D3DPrimitiveTopology.D3DPrimitiveTopologyPointlist,
            _ => Silk.NET.Core.Native.D3DPrimitiveTopology.D3DPrimitiveTopologyTrianglelist
        };

        public static PrimitiveTopologyType ToDxTopologyType(PrimitiveTopology topology) => topology switch
        {
            PrimitiveTopology.LineList => PrimitiveTopologyType.PrimitiveTopologyTypeLine,
            PrimitiveTopology.PointList => PrimitiveTopologyType.PrimitiveTopologyTypePoint,
            _ => PrimitiveTopologyType.PrimitiveTopologyTypeTriangle
        };

        public static Silk.NET.Direct3D12.CullMode ToDx(Virtual3D.Graphics.CullMode mode) => mode switch
        {
            Virtual3D.Graphics.CullMode.Front => Silk.NET.Direct3D12.CullMode.CullModeFront,
            Virtual3D.Graphics.CullMode.Back => Silk.NET.Direct3D12.CullMode.CullModeBack,
            Virtual3D.Graphics.CullMode.FrontAndBack => Silk.NET.Direct3D12.CullMode.CullModeBack,
            _ => Silk.NET.Direct3D12.CullMode.CullModeNone
        };

        public static FillMode ToDx(Virtual3D.Graphics.PolygonMode mode) => mode switch
        {
            Virtual3D.Graphics.PolygonMode.Line => FillMode.FillModeWireframe,
            _ => FillMode.FillModeSolid
        };

        public static ComparisonFunc ToDx(Virtual3D.Graphics.CompareOp op) => op switch
        {
            Virtual3D.Graphics.CompareOp.Never => ComparisonFunc.ComparisonFuncNever,
            Virtual3D.Graphics.CompareOp.Less => ComparisonFunc.ComparisonFuncLess,
            Virtual3D.Graphics.CompareOp.Equal => ComparisonFunc.ComparisonFuncEqual,
            Virtual3D.Graphics.CompareOp.LessOrEqual => ComparisonFunc.ComparisonFuncLessEqual,
            Virtual3D.Graphics.CompareOp.Greater => ComparisonFunc.ComparisonFuncGreater,
            _ => ComparisonFunc.ComparisonFuncAlways
        };

        public static Blend ToDx(BlendFactor factor) => factor switch
        {
            BlendFactor.Zero => Blend.BlendZero,
            BlendFactor.One => Blend.BlendOne,
            BlendFactor.SrcAlpha => Blend.BlendSrcAlpha,
            BlendFactor.OneMinusSrcAlpha => Blend.BlendInvSrcAlpha,
            BlendFactor.DstAlpha => Blend.BlendDestAlpha,
            BlendFactor.OneMinusDstAlpha => Blend.BlendInvDestAlpha,
            BlendFactor.SrcColor => Blend.BlendSrcColor,
            BlendFactor.OneMinusSrcColor => Blend.BlendInvSrcColor,
            BlendFactor.DstColor => Blend.BlendDestColor,
            BlendFactor.OneMinusDstColor => Blend.BlendInvDestColor,
            _ => Blend.BlendOne
        };

        public static Silk.NET.Direct3D12.BlendOp ToDx(Virtual3D.Graphics.BlendOp op) => op switch
        {
            Virtual3D.Graphics.BlendOp.Subtract => Silk.NET.Direct3D12.BlendOp.BlendOpSubtract,
            Virtual3D.Graphics.BlendOp.ReverseSubtract => Silk.NET.Direct3D12.BlendOp.BlendOpRevSubtract,
            Virtual3D.Graphics.BlendOp.Min => Silk.NET.Direct3D12.BlendOp.BlendOpMin,
            Virtual3D.Graphics.BlendOp.Max => Silk.NET.Direct3D12.BlendOp.BlendOpMax,
            _ => Silk.NET.Direct3D12.BlendOp.BlendOpAdd
        };

        public static Filter ToDxFilter(FilterMode mag, FilterMode min, FilterMode mip, float maxAnisotropy)
        {
            if (maxAnisotropy > 1f)
                return Filter.FilterAnisotropic;
            bool linear = mag == FilterMode.Linear || min == FilterMode.Linear || mip == FilterMode.Linear;
            return linear ? Filter.FilterMinMagMipLinear : Filter.FilterMinMagMipPoint;
        }

        public static TextureAddressMode ToDx(AddressMode mode) => mode switch
        {
            AddressMode.ClampToEdge => TextureAddressMode.TextureAddressModeClamp,
            AddressMode.ClampToBorder => TextureAddressMode.TextureAddressModeBorder,
            AddressMode.MirroredRepeat => TextureAddressMode.TextureAddressModeMirror,
            _ => TextureAddressMode.TextureAddressModeWrap
        };

        public static uint FormatBytesPerPixel(GPUFormat format) => format switch
        {
            GPUFormat.R16G16B16A16Sfloat => 8,
            GPUFormat.R32G32B32A32Sfloat => 16,
            GPUFormat.R32G32B32A32Sint => 16,
            GPUFormat.R32G32B32Sfloat => 12,
            GPUFormat.R32G32Sfloat => 8,
            GPUFormat.R32G32Uint => 8,
            GPUFormat.R16G16Sfloat => 4,
            GPUFormat.R32Uint => 4,
            GPUFormat.R32Sfloat => 4,
            GPUFormat.R16Sfloat => 2,
            GPUFormat.R8Uint or GPUFormat.R8Unorm => 1,
            GPUFormat.D32Sfloat => 4,
            GPUFormat.D24UnormS8Uint => 4,
            GPUFormat.R8G8B8A8Unorm => 4,
            GPUFormat.B8G8R8A8Unorm => 4,
            GPUFormat.A2B10G10R10UnormPack32 => 4,
            _ => 4
        };
    }
}
