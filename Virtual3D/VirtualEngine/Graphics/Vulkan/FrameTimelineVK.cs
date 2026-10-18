using System;
using Virtual3D.Vulkan;

namespace Virtual3D.Graphics.Vulkan
{
    /// <summary>
    /// HAL view of the engine frame timeline. When attached to a running VulkanEngine,
    /// wraps <see cref="Draw.VulkanRTContext.FrameSync"/> without owning it.
    /// </summary>
    public sealed class FrameTimelineVK : FrameTimeline
    {
        private readonly VulkanFrameSync _sync;
        private readonly TimelineSemaphoreVK _semaphore;
        private readonly bool _ownsSync;

        public override TimelineSemaphore Semaphore => _semaphore;

        /// <summary>Wrap an existing engine timeline (preferred for AttachExisting).</summary>
        internal FrameTimelineVK(Draw.VulkanRTContext context, VulkanFrameSync existingSync)
        {
            _sync = existingSync;
            _ownsSync = false;
            _semaphore = new TimelineSemaphoreVK(context, _sync.TimelineSemaphore, ownsHandle: false);
        }

        /// <summary>Create a dedicated timeline (standalone Initialize path).</summary>
        internal FrameTimelineVK(Draw.VulkanRTContext context)
        {
            _sync = new VulkanFrameSync(context.Vk, context.Device);
            _ownsSync = true;
            _semaphore = new TimelineSemaphoreVK(context, _sync.TimelineSemaphore, ownsHandle: true);
        }

        internal VulkanFrameSync NativeSync => _sync;

        public override ulong AllocateSignalValue() => _sync.AllocateSignalValue();
        public override void BeginFrameSlot(int frameIdx) => _sync.BeginFrameSlot(frameIdx);
        public override void SetComputeComplete(int frameIdx, ulong value) => _sync.SetComputeComplete(frameIdx, value);
        public override void SetRasterComplete(int frameIdx, ulong value) => _sync.SetRasterComplete(frameIdx, value);
        public override void SetRtComplete(int frameIdx, ulong value) => _sync.SetRtComplete(frameIdx, value);
        public override void SetPpComplete(int frameIdx, ulong value) => _sync.SetPpComplete(frameIdx, value);
        public override void SetPresentationReady(int frameIdx, ulong value) => _sync.SetPresentationReady(frameIdx, value);
        public override void SetPresentationReadyIfUnreserved(int frameIdx, ulong value)
            => _sync.SetPresentationReadyIfUnreserved(frameIdx, value);
        public override ulong ComputeComplete(int frameIdx) => _sync.ComputeComplete(frameIdx);
        public override ulong RasterComplete(int frameIdx) => _sync.RasterComplete(frameIdx);
        public override ulong RtComplete(int frameIdx) => _sync.RtComplete(frameIdx);
        public override ulong PpComplete(int frameIdx) => _sync.PpComplete(frameIdx);
        public override ulong PresentationReady(int frameIdx) => _sync.PresentationReady(frameIdx);

        public override void Dispose()
        {
            if (_ownsSync)
                _sync.Dispose();
        }
    }
}
