using System;
using Silk.NET.Vulkan;
using Virtual3D.Vulkan;

namespace Virtual3D.Graphics.Vulkan
{
    /// <summary>
    /// Vulkan 2D pipeline wrapping <see cref="VulkanPipeline"/>.
    /// </summary>
    public unsafe sealed class PipelineStateVK : PipelineState
    {
        private readonly GraphicsAPIVK? _api;
        private VulkanPipeline? _pipeline;
        private Pipeline _vkPipeline;
        private PipelineLayout _vkLayout;
        private readonly bool _ownsRawHandles;
        private readonly PipelineBindPoint _bindPoint;
        private readonly PipelineKind2D _kind;
        private bool _disposed;

        public override nint NativeHandle => (nint)(long)(_pipeline?.Handle.Handle ?? _vkPipeline.Handle);
        public override nint NativeLayoutHandle => (nint)(long)(_pipeline?.Layout.Handle ?? _vkLayout.Handle);
        public override PipelineBindPoint BindPoint => _bindPoint;
        public override PipelineKind2D Kind => _kind;

        internal Pipeline VkPipeline => _pipeline?.Handle ?? _vkPipeline;
        internal PipelineLayout VkLayout => _pipeline?.Layout ?? _vkLayout;
        internal bool Bindless => _pipeline?.Bindless ?? false;
        internal VulkanPipeline Inner => _pipeline
            ?? throw new InvalidOperationException("This pipeline is not backed by VulkanPipeline.");

        internal PipelineStateVK(VulkanPipeline pipeline, PipelineKind2D kind)
        {
            _pipeline = pipeline;
            _kind = kind;
            _bindPoint = PipelineBindPoint.Graphics;
        }

        internal PipelineStateVK(GraphicsAPIVK api, Pipeline pipeline, PipelineLayout layout, PipelineBindPoint bindPoint)
            : this(api, pipeline, layout, bindPoint, ownsHandles: true)
        {
        }

        private PipelineStateVK(GraphicsAPIVK? api, Pipeline pipeline, PipelineLayout layout, PipelineBindPoint bindPoint, bool ownsHandles)
        {
            _api = api;
            _vkPipeline = pipeline;
            _vkLayout = layout;
            _bindPoint = bindPoint;
            _ownsRawHandles = ownsHandles;
        }

        internal static PipelineStateVK WrapExisting(Pipeline pipeline, PipelineLayout layout, PipelineBindPoint bindPoint, bool ownsHandles = false)
            => new(ownsHandles ? throw new ArgumentException("An API owner is required when ownsHandles is true.", nameof(ownsHandles)) : null,
                pipeline, layout, bindPoint, ownsHandles);

        public override void Dispose()
        {
            if (_disposed)
                return;
            _pipeline?.Dispose();
            if (_ownsRawHandles)
            {
                if (_vkPipeline.Handle != 0) _api!.Context.Vk.DestroyPipeline(_api.Context.Device, _vkPipeline, null);
                if (_vkLayout.Handle != 0) _api!.Context.Vk.DestroyPipelineLayout(_api.Context.Device, _vkLayout, null);
            }
            _pipeline = null;
            _vkPipeline = default;
            _vkLayout = default;
            _disposed = true;
            GC.SuppressFinalize(this);
        }
    }
}
