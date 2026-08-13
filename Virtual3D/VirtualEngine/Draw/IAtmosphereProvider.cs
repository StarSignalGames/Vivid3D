using Virtual3D.Graphics;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Shared clear-sky atmosphere resources for PBR sky IBL, future volumetric clouds, etc.
    /// Clouds should sample these LUTs and <see cref="PbrSkySettings.Current"/> — never call IBL rebake APIs.
    /// </summary>
    public interface IAtmosphereProvider
    {
        /// <summary>Bruneton transmittance LUT (shader-read).</summary>
        Texture? Transmittance { get; }

        /// <summary>Multi-scatter LUT (shader-read).</summary>
        Texture? MultiScatter { get; }

        bool LutsReady { get; }

        /// <summary>
        /// HAL sky SH storage buffer (DX12). Null on Vulkan — use <see cref="SkyShNativeHandle"/> instead.
        /// </summary>
        GPUBuffer? SkyShBuffer { get; }

        /// <summary>Native buffer handle (VkBuffer / ID3D12Resource*) for backend descriptor binding.</summary>
        nint SkyShNativeHandle { get; }

        ulong SkyShBufferBytes { get; }

        /// <summary>True after at least one SH projection this session.</summary>
        bool SkyShReady { get; }

        /// <summary>Sampler used for atmosphere LUT sampling (shared with sky IBL).</summary>
        Sampler? LutSampler { get; }
    }
}
