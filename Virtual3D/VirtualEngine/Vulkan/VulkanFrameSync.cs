using System;
using Silk.NET.Vulkan;

namespace Virtual3D.Vulkan
{
    /// <summary>
    /// Single timeline semaphore coordinating compute → raster → RT → post-process per frame slot.
    /// Replaces binary semaphore chains and the PP stale-signal drain workaround.
    /// </summary>
    public unsafe class VulkanFrameSync : IDisposable
    {
        private readonly Vk _vk;
        private readonly Device _device;
        private ulong _nextValue = 1;

        private readonly ulong[] _computeComplete = new ulong[2];
        private readonly ulong[] _rasterComplete = new ulong[2];
        private readonly ulong[] _rtComplete = new ulong[2];
        private readonly ulong[] _ppComplete = new ulong[2];
        private readonly ulong[] _presentationReady = new ulong[2];
        /// <summary>True when <see cref="ReservePresentationReady"/> owns the slot (FSR must signal it).</summary>
        private readonly bool[] _presentationReserved = new bool[2];

        public Silk.NET.Vulkan.Semaphore TimelineSemaphore { get; private set; }

        public VulkanFrameSync(Vk vk, Device device)
        {
            _vk = vk;
            _device = device;

            var timelineType = new SemaphoreTypeCreateInfo
            {
                SType = StructureType.SemaphoreTypeCreateInfo,
                SemaphoreType = SemaphoreType.Timeline,
            };

            var createInfo = new SemaphoreCreateInfo
            {
                SType = StructureType.SemaphoreCreateInfo,
                PNext = &timelineType,
            };

            Silk.NET.Vulkan.Semaphore timeline;
            if (_vk.CreateSemaphore(_device, &createInfo, null, out timeline) != Result.Success)
                throw new Exception("Failed to create frame timeline semaphore.");
            TimelineSemaphore = timeline;
        }

        public ulong AllocateSignalValue() => _nextValue++;

        public void SetComputeComplete(int frameIdx, ulong value) => _computeComplete[frameIdx] = value;
        public void SetRasterComplete(int frameIdx, ulong value) => _rasterComplete[frameIdx] = value;
        public void SetRtComplete(int frameIdx, ulong value) => _rtComplete[frameIdx] = value;
        public void SetPpComplete(int frameIdx, ulong value) => _ppComplete[frameIdx] = value;
        public void SetPresentationReady(int frameIdx, ulong value) => _presentationReady[frameIdx] = value;

        public ulong ComputeComplete(int frameIdx) => _computeComplete[frameIdx];
        public ulong RasterComplete(int frameIdx) => _rasterComplete[frameIdx];
        public ulong RtComplete(int frameIdx) => _rtComplete[frameIdx];
        public ulong PpComplete(int frameIdx) => _ppComplete[frameIdx];
        public ulong PresentationReady(int frameIdx) => _presentationReady[frameIdx];
        public bool IsPresentationReserved(int frameIdx) => _presentationReserved[frameIdx];

        /// <summary>
        /// Pre-allocate <see cref="PresentationReady"/> for this slot so the other ping-pong
        /// slot can timeline-wait before FSR submits (closes the PP→FSR defer gap hang).
        /// </summary>
        public ulong ReservePresentationReady(int frameIdx)
        {
            ulong value = AllocateSignalValue();
            _presentationReady[frameIdx] = value;
            _presentationReserved[frameIdx] = true;
            return value;
        }

        /// <summary>
        /// FSR-owned present signal (not PP-aliased). Other-slot raster must wait this value.
        /// </summary>
        public void SetPresentationReadyFromFsr(int frameIdx, ulong value)
        {
            _presentationReady[frameIdx] = value;
            _presentationReserved[frameIdx] = true;
        }

        /// <summary>Host-signal a timeline value (e.g. FSR skipped after a present reserve).</summary>
        public void HostSignal(ulong value)
        {
            if (value == 0 || TimelineSemaphore.Handle == 0)
                return;
            // Never re-signal a value the GPU/host already reached — that wedges AMD queues
            // (delete-RT / exception paths used to HostSignal after FSR already signaled).
            ulong current = 0;
            if (_vk.GetSemaphoreCounterValue(_device, TimelineSemaphore, &current) == Result.Success
                && value <= current)
                return;
            var info = new SemaphoreSignalInfo
            {
                SType = StructureType.SemaphoreSignalInfo,
                Semaphore = TimelineSemaphore,
                Value = value,
            };
            _vk.SignalSemaphore(_device, &info);
        }

        /// <summary>
        /// Set presentation ready only when the slot has no pre-reserved FSR value.
        /// PP must not overwrite <see cref="ReservePresentationReady"/> or FSR/other-slot waits diverge.
        /// </summary>
        public void SetPresentationReadyIfUnreserved(int frameIdx, ulong value)
        {
            if (_presentationReserved[frameIdx])
                return;
            _presentationReady[frameIdx] = value;
        }

        /// <summary>Clears per-slot bookkeeping before a new frame records into <paramref name="frameIdx"/>.</summary>
        public void BeginFrameSlot(int frameIdx)
        {
            _computeComplete[frameIdx] = 0;
            _rasterComplete[frameIdx] = 0;
            _rtComplete[frameIdx] = 0;
            _ppComplete[frameIdx] = 0;
            _presentationReady[frameIdx] = 0;
            _presentationReserved[frameIdx] = false;
        }

        /// <summary>
        /// After <c>vkDeviceWaitIdle</c>, clear all slot wait values so SceneView does not
        /// wait on pre-idle timeline signals that will never be observed as "new" completions.
        /// Does not reset <see cref="_nextValue"/> (timeline values are monotonic forever).
        /// </summary>
        public void ResetSlotBookkeeping()
        {
            for (int i = 0; i < 2; i++)
            {
                _computeComplete[i] = 0;
                _rasterComplete[i] = 0;
                _rtComplete[i] = 0;
                _ppComplete[i] = 0;
                _presentationReady[i] = 0;
                _presentationReserved[i] = false;
            }
        }

        public static SemaphoreSubmitInfo TimelineWait(
            Silk.NET.Vulkan.Semaphore semaphore, ulong value, PipelineStageFlags2 stage) =>
            new()
            {
                SType = StructureType.SemaphoreSubmitInfo,
                Semaphore = semaphore,
                Value = value,
                StageMask = stage,
            };

        public static SemaphoreSubmitInfo TimelineSignal(Silk.NET.Vulkan.Semaphore semaphore, ulong value) =>
            new()
            {
                SType = StructureType.SemaphoreSubmitInfo,
                Semaphore = semaphore,
                Value = value,
                StageMask = PipelineStageFlags2.AllCommandsBit,
            };

        public void Dispose()
        {
            if (TimelineSemaphore.Handle != 0)
            {
                _vk.DestroySemaphore(_device, TimelineSemaphore, null);
                TimelineSemaphore = default;
            }
        }
    }
}
