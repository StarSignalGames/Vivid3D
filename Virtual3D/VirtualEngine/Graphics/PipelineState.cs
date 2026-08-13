using System;

namespace Virtual3D.Graphics
{
    /// <summary>
    /// Abstract graphics or compute pipeline state.
    /// </summary>
    public abstract class PipelineState : IDisposable
    {
        /// <summary>Raw native pipeline handle (VkPipeline / ID3D12PipelineState*).</summary>
        public abstract nint NativeHandle { get; }

        /// <summary>Raw layout / root signature handle (VkPipelineLayout / ID3D12RootSignature*).</summary>
        public abstract nint NativeLayoutHandle { get; }

        public abstract PipelineBindPoint BindPoint { get; }

        /// <summary>2D Draw2D kind when created via Create2DPipeline; otherwise Default.</summary>
        public virtual PipelineKind2D Kind => PipelineKind2D.Default;

        public abstract void Dispose();
    }
}
