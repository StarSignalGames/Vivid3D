using System;

namespace Virtual3D.Graphics
{
    public abstract class Sampler : IDisposable
    {
        public abstract nint NativeHandle { get; }
        public abstract void Dispose();
    }

    public abstract class TextureView : IDisposable
    {
        public abstract nint NativeHandle { get; }
        public abstract Texture Texture { get; }
        public abstract GPUFormat Format { get; }
        public abstract void Dispose();
    }

    public abstract class ShaderModule : IDisposable
    {
        public abstract nint NativeHandle { get; }
        public abstract void Dispose();
    }

    public abstract class DescriptorSetLayout : IDisposable
    {
        public abstract nint NativeHandle { get; }
        public abstract void Dispose();
    }

    public abstract class DescriptorPool : IDisposable
    {
        public abstract nint NativeHandle { get; }
        public abstract DescriptorSet Allocate(DescriptorSetLayout layout);
        public abstract void Dispose();
    }

    public abstract class DescriptorSet
    {
        public abstract nint NativeHandle { get; }
    }

    public abstract class Fence : IDisposable
    {
        public abstract nint NativeHandle { get; }
        public abstract void Dispose();
    }

    public abstract class TimelineSemaphore : IDisposable
    {
        public abstract nint NativeHandle { get; }
        public abstract void Dispose();
    }

    public abstract class CommandPool : IDisposable
    {
        public abstract QueueKind Queue { get; }
        public abstract CommandBuffer AllocatePrimary();
        public abstract void Reset();
        public abstract void Dispose();
    }

    /// <summary>
    /// Per-frame timeline bookkeeping: compute → raster → RT → PP → presentation.
    /// </summary>
    public abstract class FrameTimeline : IDisposable
    {
        public abstract TimelineSemaphore Semaphore { get; }
        public abstract ulong AllocateSignalValue();
        public abstract void BeginFrameSlot(int frameIdx);
        public abstract void SetComputeComplete(int frameIdx, ulong value);
        public abstract void SetRasterComplete(int frameIdx, ulong value);
        public abstract void SetRtComplete(int frameIdx, ulong value);
        public abstract void SetPpComplete(int frameIdx, ulong value);
        public abstract void SetPresentationReady(int frameIdx, ulong value);
        /// <summary>Set presentation ready only if the slot has no pre-reserved value.</summary>
        public virtual void SetPresentationReadyIfUnreserved(int frameIdx, ulong value)
        {
            if (PresentationReady(frameIdx) != 0)
                return;
            SetPresentationReady(frameIdx, value);
        }
        public abstract ulong ComputeComplete(int frameIdx);
        public abstract ulong RasterComplete(int frameIdx);
        public abstract ulong RtComplete(int frameIdx);
        public abstract ulong PpComplete(int frameIdx);
        public abstract ulong PresentationReady(int frameIdx);
        public abstract void Dispose();
    }
}
