using System;
using System.Collections.Generic;
using System.Linq;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Silk.NET.Vulkan.Extensions.EXT;
using Silk.NET.Core;
using Silk.NET.Core.Native;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Core;

namespace Virtual3D.Draw
{
    public unsafe class VulkanRTContext : IDisposable
    {
        private Vk _vk;
        private Instance _instance;
        private PhysicalDevice _physicalDevice;
        private Device _device;
        private Queue _queue;
        private uint _queueFamilyIndex;
        private Queue _computeQueue;
        private uint _computeQueueFamilyIndex;
        private readonly object _queueLock = new object();
 
        public object QueueLock => _queueLock;

        // Extensions
        private KhrRayTracingPipeline _rtPipeline;
        private KhrAccelerationStructure _asExtension;
        private KhrPushDescriptor? _pushDescriptor;
        private ExtMeshShader? _meshShaderExtension;
        private Vulkan.VulkanFrameSync? _frameSync;
        private ExtDebugUtils _debugUtils;
        private DebugUtilsMessengerEXT _debugMessenger;
 
        public void SafeSubmit(
            CommandBuffer commandBuffer,
            Fence fence = default,
            ReadOnlySpan<Silk.NET.Vulkan.Semaphore> waitSemaphores = default,
            ReadOnlySpan<PipelineStageFlags2> waitStages = default,
            ReadOnlySpan<Silk.NET.Vulkan.Semaphore> signalSemaphores = default)
        {
            lock (_queueLock)
            {
                Vulkan.VulkanSubmit.SubmitCommandBuffer(_vk, _queue, fence, commandBuffer, waitSemaphores, waitStages, signalSemaphores);
            }
        }

        public void SafeSubmit(
            CommandBuffer commandBuffer,
            Fence fence,
            ReadOnlySpan<SemaphoreSubmitInfo> waitInfos,
            ReadOnlySpan<SemaphoreSubmitInfo> signalInfos)
        {
            lock (_queueLock)
            {
                Vulkan.VulkanSubmit.SubmitCommandBuffer(_vk, _queue, fence, commandBuffer, waitInfos, signalInfos);
            }
        }

        public void SafeSubmitCompute(
            CommandBuffer commandBuffer,
            Fence fence = default,
            ReadOnlySpan<Silk.NET.Vulkan.Semaphore> waitSemaphores = default,
            ReadOnlySpan<PipelineStageFlags2> waitStages = default,
            ReadOnlySpan<Silk.NET.Vulkan.Semaphore> signalSemaphores = default)
        {
            lock (_queueLock)
            {
                Vulkan.VulkanSubmit.SubmitCommandBuffer(_vk, _computeQueue, fence, commandBuffer, waitSemaphores, waitStages, signalSemaphores);
            }
        }

        public void SafeSubmitCompute(
            CommandBuffer commandBuffer,
            Fence fence,
            ReadOnlySpan<SemaphoreSubmitInfo> waitInfos,
            ReadOnlySpan<SemaphoreSubmitInfo> signalInfos)
        {
            lock (_queueLock)
            {
                Vulkan.VulkanSubmit.SubmitCommandBuffer(_vk, _computeQueue, fence, commandBuffer, waitInfos, signalInfos);
            }
        }

        public void SafeWaitIdle()
        {
            lock (_queueLock)
            {
                _vk.QueueWaitIdle(_queue);
            }
        }

        public void SafeDeviceWaitIdle()
        {
            lock (_queueLock)
            {
                _vk.DeviceWaitIdle(_device);
            }
            // vkDeviceWaitIdle completes all GPU work but does NOT reset timeline semaphore
            // bookkeeping. Stale wait values then make every SceneView frame stall (~8 FPS).
            _frameSync?.ResetSlotBookkeeping();
        }
 
        public Vk Vk => _vk;
        public Instance Instance => _instance;
        public Device Device => _device;
        public PhysicalDevice PhysicalDevice => _physicalDevice;
        public Queue Queue => _queue;
        public uint QueueFamilyIndex => _queueFamilyIndex;
        public Queue ComputeQueue => _computeQueue;
        public uint ComputeQueueFamilyIndex => _computeQueueFamilyIndex;
        public KhrRayTracingPipeline RTPipeline => _rtPipeline;
        public KhrAccelerationStructure ASExtension => _asExtension;
        public KhrPushDescriptor? PushDescriptor => _pushDescriptor;
        public ExtMeshShader? MeshShaderExtension => _meshShaderExtension;
        public Vulkan.VulkanFrameSync FrameSync => _frameSync!;

        public bool SupportsSynchronization2 { get; private set; }
        public bool SupportsUnifiedImageLayouts { get; private set; }
        public bool SupportsExtendedDynamicState3 { get; private set; }
        public bool SupportsPresentWait { get; private set; }
        public bool SupportsBufferMarker { get; private set; }
        public bool SupportsExtendedDynamicState { get; private set; }
        public bool SupportsExtendedDynamicState2 { get; private set; }
        public bool SupportsMeshShaders { get; private set; }
        public bool SupportsTaskShaders { get; private set; }
        public bool SupportsDepthClipEnable { get; private set; }
        public bool SupportsDepthClamp { get; private set; }
        /// <summary>VK_EXT/NV_ray_tracing_invocation_reorder + feature (hitObject / reorderThread in rt_gen).</summary>
        public bool SupportsInvocationReorder { get; private set; }
        /// <summary>True when SER was enabled via the NV alias instead of EXT.</summary>
        public bool SupportsInvocationReorderNv { get; private set; }

        public unsafe void SubmitBarriers(
            CommandBuffer cmd,
            DependencyFlags dependencyFlags,
            uint memoryBarrierCount, MemoryBarrier* pMemoryBarriers,
            uint bufferMemoryBarrierCount, BufferMemoryBarrier* pBufferMemoryBarriers,
            uint imageMemoryBarrierCount, ImageMemoryBarrier* pImageMemoryBarriers)
        {
            Vulkan.VulkanSync.SubmitBarriers(_vk, cmd, dependencyFlags,
                memoryBarrierCount, pMemoryBarriers,
                bufferMemoryBarrierCount, pBufferMemoryBarriers,
                imageMemoryBarrierCount, pImageMemoryBarriers);
        }

        public VulkanRTContext()
        {
            _vk = Vk.GetApi();
            CreateInstance();
            SetupDebugMessenger();
            PickPhysicalDevice();
            CreateLogicalDevice();
            LoadExtensions();
        }

        private void CreateInstance()
        {
            var appInfo = new ApplicationInfo
            {
                SType = StructureType.ApplicationInfo,
                PApplicationName = (byte*)SilkMarshal.StringToPtr("Virtual3D Engine"),
                ApplicationVersion = new Version32(1, 0, 0),
                PEngineName = (byte*)SilkMarshal.StringToPtr("Virtual3D"),
                EngineVersion = new Version32(1, 0, 0),
                ApiVersion = Vk.Version13
            };

            var extensions = new List<string>
            {
                KhrGetPhysicalDeviceProperties2.ExtensionName,
                "VK_EXT_debug_utils"
            };
            // Optional: HDR color spaces (scRGB / HDR10). Missing on some ICDs — try, don't require.
            // Colour spaces are an extension of the surface extension, so the surface one must be listed too
            // (VUID-vkCreateInstance-ppEnabledExtensionNames-01388). Headless devices never get it from GLFW.
            if (!extensions.Contains("VK_KHR_surface", StringComparer.Ordinal))
                extensions.Add("VK_KHR_surface");
            extensions.Add("VK_EXT_swapchain_colorspace");
            foreach (string extension in GLFW.GetRequiredInstanceExtensions())
            {
                if (!extensions.Contains(extension, StringComparer.Ordinal))
                    extensions.Add(extension);
            }

            var layers = new List<string>();
            #if DEBUG
            layers.Add("VK_LAYER_KHRONOS_validation");
            #endif
            // Release A/B: set V3D_VK_VALIDATION=1 to enable the same layer Debug uses
            // (if hang disappears → sync race; if not → elsewhere).
            string? validationEnv = Environment.GetEnvironmentVariable("V3D_VK_VALIDATION");
            if (!string.IsNullOrEmpty(validationEnv) &&
                (validationEnv == "1" || validationEnv.Equals("true", StringComparison.OrdinalIgnoreCase)) &&
                !layers.Contains("VK_LAYER_KHRONOS_validation"))
            {
                layers.Add("VK_LAYER_KHRONOS_validation");
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[Vulkan] V3D_VK_VALIDATION=1 — enabling VK_LAYER_KHRONOS_validation (Release A/B)");
            }

            var pExtensions = (byte**)SilkMarshal.StringArrayToPtr(extensions);
            var pLayers = (byte**)SilkMarshal.StringArrayToPtr(layers);

            var createInfo = new InstanceCreateInfo
            {
                SType = StructureType.InstanceCreateInfo,
                PApplicationInfo = &appInfo,
                EnabledExtensionCount = (uint)extensions.Count,
                PpEnabledExtensionNames = pExtensions,
                EnabledLayerCount = (uint)layers.Count,
                PpEnabledLayerNames = pLayers
            };

            Result instResult = _vk.CreateInstance(&createInfo, null, out _instance);
            if (instResult != Result.Success && extensions.Remove("VK_EXT_swapchain_colorspace"))
            {
                for (int i = 0; i < extensions.Count; i++) SilkMarshal.Free((IntPtr)pExtensions[i]);
                SilkMarshal.Free((IntPtr)pExtensions);
                pExtensions = (byte**)SilkMarshal.StringArrayToPtr(extensions);
                createInfo.EnabledExtensionCount = (uint)extensions.Count;
                createInfo.PpEnabledExtensionNames = pExtensions;
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[Vulkan] VK_EXT_swapchain_colorspace unavailable — HDR surface color spaces disabled.");
                instResult = _vk.CreateInstance(&createInfo, null, out _instance);
            }

            if (instResult != Result.Success)
            {
                throw new Exception("Failed to create Vulkan instance.");
            }

            for (int i = 0; i < extensions.Count; i++) SilkMarshal.Free((IntPtr)pExtensions[i]);
            SilkMarshal.Free((IntPtr)pExtensions);
            for (int i = 0; i < layers.Count; i++) SilkMarshal.Free((IntPtr)pLayers[i]);
            SilkMarshal.Free((IntPtr)pLayers);
            SilkMarshal.Free((IntPtr)appInfo.PApplicationName);
            SilkMarshal.Free((IntPtr)appInfo.PEngineName);
        }

        private void SetupDebugMessenger()
        {
            if (!_vk.TryGetInstanceExtension(_instance, out _debugUtils)) return;

            var createInfo = new DebugUtilsMessengerCreateInfoEXT
            {
                SType = StructureType.DebugUtilsMessengerCreateInfoExt,
                MessageSeverity = DebugUtilsMessageSeverityFlagsEXT.VerboseBitExt |
                                  DebugUtilsMessageSeverityFlagsEXT.WarningBitExt |
                                  DebugUtilsMessageSeverityFlagsEXT.ErrorBitExt,
                MessageType = DebugUtilsMessageTypeFlagsEXT.GeneralBitExt |
                              DebugUtilsMessageTypeFlagsEXT.ValidationBitExt |
                              DebugUtilsMessageTypeFlagsEXT.PerformanceBitExt,
                PfnUserCallback = (DebugUtilsMessengerCallbackFunctionEXT)DebugCallback
            };

            _debugUtils.CreateDebugUtilsMessenger(_instance, &createInfo, null, out _debugMessenger);
        }

        private static volatile bool _suppressVulkanDebugThrows;

        private static uint DebugCallback(DebugUtilsMessageSeverityFlagsEXT severity, DebugUtilsMessageTypeFlagsEXT type, DebugUtilsMessengerCallbackDataEXT* pCallbackData, void* pUserData)
        {
            string message = SilkMarshal.PtrToString((IntPtr)pCallbackData->PMessage);
            string formatted = $"[Vulkan Debug] {severity}: {message}";
            
            Console.WriteLine(formatted);
            System.Diagnostics.Trace.WriteLine(formatted);
            System.Diagnostics.Debug.WriteLine(formatted);

            if (severity >= DebugUtilsMessageSeverityFlagsEXT.ErrorBitExt)
            {
                Console.WriteLine("--- CRITICAL VULKAN ERROR ---");
                Console.WriteLine("Call Stack to Culprit:");
                Console.WriteLine(Environment.StackTrace);

                if (_suppressVulkanDebugThrows)
                    return Vk.False;

                if (System.Diagnostics.Debugger.IsAttached)
                {
                    
                    
                     System.Diagnostics.Debugger.Break();
                }
                else
                {
                    // If no debugger, throw so it crashes with info     fr
                    throw new Exception(formatted); 
                }   
            }

            return Vk.False;    
        }

        private void PickPhysicalDevice()
        {
            uint deviceCount = 0;
            _vk.EnumeratePhysicalDevices(_instance, &deviceCount, null);
            if (deviceCount == 0) throw new Exception("No Vulkan-capable GPUs found.");

            var devices = stackalloc PhysicalDevice[(int)deviceCount];
            _vk.EnumeratePhysicalDevices(_instance, &deviceCount, devices);

            for (int i = 0; i < deviceCount; i++)
            {
                if (IsDeviceSuitable(devices[i]))
                {
                    _physicalDevice = devices[i];
                    break;
                }
            }

            if (_physicalDevice.Handle == 0) throw new Exception("No suitable Ray Tracing GPU found.");
        }

        private bool IsDeviceSuitable(PhysicalDevice device)
        {
            var caps = Vulkan.VulkanDeviceCapabilities.Probe(_vk, device);
            return caps.MeetsMinimumRequirements;
        }

        private Vulkan.VulkanDeviceCapabilities.ProbeResult _deviceCaps;
        private Vulkan.VulkanDeviceCapabilities.OptionalFeatureSupport _optionalFeatures;

        private bool _vrsSupported = false;
        private Extent2D _vrsTexelSize;
        public bool VRSSupported => _vrsSupported;
        public Extent2D VRSTexelSize => _vrsTexelSize;
        public bool SupportsFillModeNonSolid { get; private set; }

        private void CreateLogicalDevice()
        {
            _suppressVulkanDebugThrows = true;
            try
            {
                CreateLogicalDeviceCore();
            }
            finally
            {
                _suppressVulkanDebugThrows = false;
            }
        }

        private void CreateLogicalDeviceCore()
        {
            _deviceCaps = Vulkan.VulkanDeviceCapabilities.Probe(_vk, _physicalDevice);
            _optionalFeatures = Vulkan.VulkanDeviceCapabilities.ProbeOptionalFeatures(_vk, _physicalDevice, _deviceCaps);
            _vk.GetPhysicalDeviceFeatures(_physicalDevice, out var supportedFeatures);
            SupportsBufferMarker = _deviceCaps.HasBufferMarker;
            // Unified layouts collapse barriers to GENERAL, but most DescriptorImageInfo writes
            // still declare SHADER_READ_ONLY_OPTIMAL (Draw2D splash, materials, shadows, …).
            // Keep classic layouts until descriptors call VulkanSync.NormalizeLayout end-to-end.
            SupportsUnifiedImageLayouts = false;
            if (_optionalFeatures.UnifiedImageLayouts)
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[Vulkan] VK_KHR_unified_image_layouts available — deferred (descriptor layouts not migrated).");
            SupportsExtendedDynamicState3 = _optionalFeatures.SupportsExtendedDynamicState3;
            // Enabling VK_KHR_present_wait on the device makes some Windows ICDs pace
            // QueuePresent to vblank even when WaitForPresent is never called — never
            // enable it alongside PreferUncappedPresent (Mailbox), or FPS swings constantly.
            SupportsPresentWait = _optionalFeatures.SupportsPresentWait
                && Virtual3D.Vulkan.VulkanSwapchain.PresentPacingFramesBack > 0
                && !Virtual3D.Vulkan.VulkanSwapchain.PreferUncappedPresent;
            SupportsMeshShaders = _optionalFeatures.SupportsMeshShaderPipeline;
            SupportsTaskShaders = _optionalFeatures.SupportsTaskMeshShaderPipeline;
            SupportsDepthClipEnable = _optionalFeatures.DepthClipEnable;
            SupportsFillModeNonSolid = supportedFeatures.FillModeNonSolid;
            SupportsDepthClamp = supportedFeatures.DepthClamp;
            SupportsInvocationReorder = _optionalFeatures.RayTracingInvocationReorder;
            SupportsInvocationReorderNv = _optionalFeatures.RayTracingInvocationReorderUseNv;

            // Find queue family
            uint queueFamilyCount = 0;
            _vk.GetPhysicalDeviceQueueFamilyProperties(_physicalDevice, &queueFamilyCount, null);
            var queueFamilies = stackalloc QueueFamilyProperties[(int)queueFamilyCount];
            _vk.GetPhysicalDeviceQueueFamilyProperties(_physicalDevice, &queueFamilyCount, queueFamilies);

            PhysicalDeviceProperties deviceProps;
            _vk.GetPhysicalDeviceProperties(_physicalDevice, out deviceProps);
            SampleCountFlags colorSamples = deviceProps.Limits.FramebufferColorSampleCounts;
            SampleCountFlags depthSamples = deviceProps.Limits.FramebufferDepthSampleCounts;
            SampleCountFlags supported = colorSamples & depthSamples;
            int mask = 1;
            if ((supported & SampleCountFlags.Count2Bit) != 0) mask |= 2;
            if ((supported & SampleCountFlags.Count4Bit) != 0) mask |= 4;
            if ((supported & SampleCountFlags.Count8Bit) != 0) mask |= 8;
            GameRenderer.SupportedMsaaSampleMask = mask;
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[Vulkan] MSAA sample mask: 0x{mask:X} (color={colorSamples}, depth={depthSamples})");

            PhysicalDeviceMemoryProperties memProps;
            _vk.GetPhysicalDeviceMemoryProperties(_physicalDevice, out memProps);
            ulong deviceLocalHeap = 0;
            for (uint hi = 0; hi < memProps.MemoryHeapCount; hi++)
            {
                if ((memProps.MemoryHeaps[(int)hi].Flags & MemoryHeapFlags.DeviceLocalBit) != 0)
                    deviceLocalHeap = Math.Max(deviceLocalHeap, memProps.MemoryHeaps[(int)hi].Size);
            }

            GpuGraphicsCaps.CaptureFromVulkan(
                deviceProps.Limits.MaxImageDimension2D,
                deviceProps.Limits.MaxImageDimensionCube,
                deviceLocalHeap,
                mask);
            EngineSettings.ClampUnsupportedToGpu();
            EngineSettings.ApplyAntiAliasing();

            _queueFamilyIndex = uint.MaxValue;
            _computeQueueFamilyIndex = uint.MaxValue;
            for (uint i = 0; i < queueFamilyCount; i++)
            {
                if (queueFamilies[i].QueueFlags.HasFlag(QueueFlags.GraphicsBit | QueueFlags.ComputeBit))
                {
                    _queueFamilyIndex = i;
                    break;
                }
            }

            for (uint i = 0; i < queueFamilyCount; i++)
            {
                if (queueFamilies[i].QueueFlags.HasFlag(QueueFlags.ComputeBit) && !queueFamilies[i].QueueFlags.HasFlag(QueueFlags.GraphicsBit))
                {
                    _computeQueueFamilyIndex = i;
                    break;
                }
            }
            if (_computeQueueFamilyIndex == uint.MaxValue)
            {
                _computeQueueFamilyIndex = _queueFamilyIndex;
            }

            float* priorities = stackalloc float[2] { 1.0f, 1.0f };
            var queueCreateInfos = new List<DeviceQueueCreateInfo>();

            if (_computeQueueFamilyIndex != _queueFamilyIndex)
            {
                queueCreateInfos.Add(new DeviceQueueCreateInfo
                {
                    SType = StructureType.DeviceQueueCreateInfo,
                    QueueFamilyIndex = _queueFamilyIndex,
                    QueueCount = 1,
                    PQueuePriorities = priorities
                });
                queueCreateInfos.Add(new DeviceQueueCreateInfo
                {
                    SType = StructureType.DeviceQueueCreateInfo,
                    QueueFamilyIndex = _computeQueueFamilyIndex,
                    QueueCount = 1,
                    PQueuePriorities = priorities
                });
            }
            else
            {
                uint qCount = Math.Min(queueFamilies[(int)_queueFamilyIndex].QueueCount, 2);
                queueCreateInfos.Add(new DeviceQueueCreateInfo
                {
                    SType = StructureType.DeviceQueueCreateInfo,
                    QueueFamilyIndex = _queueFamilyIndex,
                    QueueCount = qCount,
                    PQueuePriorities = priorities
                });
            }

            if (_deviceCaps.HasFragmentShadingRate)
            {
                var fsRateProps = new PhysicalDeviceFragmentShadingRatePropertiesKHR
                {
                    SType = StructureType.PhysicalDeviceFragmentShadingRatePropertiesKhr
                };
                var props2 = new PhysicalDeviceProperties2
                {
                    SType = StructureType.PhysicalDeviceProperties2,
                    PNext = &fsRateProps
                };
                _vk.GetPhysicalDeviceProperties2(_physicalDevice, &props2);
                _vrsTexelSize = fsRateProps.MinFragmentShadingRateAttachmentTexelSize;
                if (_vrsTexelSize.Width == 0 || _vrsTexelSize.Height == 0)
                {
                    _vrsTexelSize = new Extent2D(8, 8);
                }
                _vrsSupported = true;
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[Vulkan] VRS Supported. Texel size: {_vrsTexelSize.Width}x{_vrsTexelSize.Height}");
            }
            else
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[Vulkan] VRS NOT supported on this device.");
            }

            var extensions = new List<string>
            {
                KhrRayTracingPipeline.ExtensionName,
                KhrAccelerationStructure.ExtensionName,
                KhrDeferredHostOperations.ExtensionName,
                KhrBufferDeviceAddress.ExtensionName,
                "VK_KHR_timeline_semaphore",
                "VK_KHR_push_descriptor",
                "VK_KHR_16bit_storage",
                "VK_KHR_shader_float16_int8",
                "VK_KHR_get_memory_requirements2",
                KhrSwapchain.ExtensionName
            };

            if (SupportsInvocationReorder)
            {
                extensions.Add(SupportsInvocationReorderNv
                    ? Vulkan.VulkanDeviceCapabilities.RayTracingInvocationReorderNv
                    : Vulkan.VulkanDeviceCapabilities.RayTracingInvocationReorder);
            }
            if (_deviceCaps.HasBufferMarker)
                extensions.Add(Vulkan.VulkanDeviceCapabilities.BufferMarkerAmd);
            if (_vrsSupported)
                extensions.Add("VK_KHR_fragment_shading_rate");
            if (_optionalFeatures.ExtendedDynamicState && _deviceCaps.HasExtendedDynamicState)
                extensions.Add(Vulkan.VulkanDeviceCapabilities.ExtendedDynamicState);
            if (_optionalFeatures.ExtendedDynamicState2 && _deviceCaps.HasExtendedDynamicState2)
                extensions.Add(Vulkan.VulkanDeviceCapabilities.ExtendedDynamicState2);
            if (SupportsUnifiedImageLayouts)
                extensions.Add(Vulkan.VulkanDeviceCapabilities.UnifiedImageLayouts);
            if (SupportsExtendedDynamicState3)
                extensions.Add(Vulkan.VulkanDeviceCapabilities.ExtendedDynamicState3);
            if (SupportsPresentWait)
            {
                extensions.Add(Vulkan.VulkanDeviceCapabilities.PresentWait);
                extensions.Add(Vulkan.VulkanDeviceCapabilities.PresentId);
            }
            if (SupportsMeshShaders)
                extensions.Add(Vulkan.VulkanDeviceCapabilities.MeshShaderExt);
            if (SupportsDepthClipEnable)
                extensions.Add(Vulkan.VulkanDeviceCapabilities.DepthClipEnable);

            var depthClipEnableFeatures = new PhysicalDeviceDepthClipEnableFeaturesEXT
            {
                SType = StructureType.PhysicalDeviceDepthClipEnableFeaturesExt,
                DepthClipEnable = SupportsDepthClipEnable,
            };

            var unifiedLayoutsFeatures = new PhysicalDeviceUnifiedImageLayoutsFeaturesKHR
            {
                SType = StructureType.PhysicalDeviceUnifiedImageLayoutsFeaturesKhr,
                UnifiedImageLayouts = SupportsUnifiedImageLayouts,
            };

            var eds3Features = new PhysicalDeviceExtendedDynamicState3FeaturesEXT
            {
                SType = StructureType.PhysicalDeviceExtendedDynamicState3FeaturesExt,
                ExtendedDynamicState3DepthClampEnable = _optionalFeatures.ExtendedDynamicState3DepthClampEnable,
                ExtendedDynamicState3PolygonMode = _optionalFeatures.ExtendedDynamicState3PolygonMode,
                ExtendedDynamicState3RasterizationSamples = _optionalFeatures.ExtendedDynamicState3RasterizationSamples,
                ExtendedDynamicState3ColorBlendEnable = _optionalFeatures.ExtendedDynamicState3ColorBlendEnable,
                ExtendedDynamicState3ColorBlendEquation = _optionalFeatures.ExtendedDynamicState3ColorBlendEquation,
                ExtendedDynamicState3ColorWriteMask = _optionalFeatures.ExtendedDynamicState3ColorWriteMask,
                ExtendedDynamicState3DepthClipEnable = _optionalFeatures.ExtendedDynamicState3DepthClipEnable,
            };

            var meshShaderFeatures = new PhysicalDeviceMeshShaderFeaturesEXT
            {
                SType = StructureType.PhysicalDeviceMeshShaderFeaturesExt,
                MeshShader = SupportsMeshShaders,
                TaskShader = SupportsTaskShaders,
            };

            var eds2Features = new PhysicalDeviceExtendedDynamicState2FeaturesEXT
            {
                SType = StructureType.PhysicalDeviceExtendedDynamicState2FeaturesExt,
                ExtendedDynamicState2 = _optionalFeatures.ExtendedDynamicState2,
                ExtendedDynamicState2LogicOp = _optionalFeatures.ExtendedDynamicState2LogicOp,
                PNext = SupportsExtendedDynamicState3 ? &eds3Features : null,
            };

            var edsFeatures = new PhysicalDeviceExtendedDynamicStateFeaturesEXT
            {
                SType = StructureType.PhysicalDeviceExtendedDynamicStateFeaturesExt,
                ExtendedDynamicState = _optionalFeatures.ExtendedDynamicState,
                PNext = _optionalFeatures.ExtendedDynamicState2 ? &eds2Features : (SupportsExtendedDynamicState3 ? &eds3Features : null),
            };

            void* dynamicStateChain = null;
            if (_optionalFeatures.ExtendedDynamicState)
                dynamicStateChain = &edsFeatures;
            else if (_optionalFeatures.ExtendedDynamicState2)
                dynamicStateChain = &eds2Features;
            else if (SupportsExtendedDynamicState3)
                dynamicStateChain = &eds3Features;

            // Features
            void* optionalFeatureChain = dynamicStateChain;
            if (SupportsDepthClipEnable)
            {
                depthClipEnableFeatures.PNext = optionalFeatureChain;
                optionalFeatureChain = &depthClipEnableFeatures;
            }
            if (SupportsUnifiedImageLayouts)
            {
                unifiedLayoutsFeatures.PNext = optionalFeatureChain;
                optionalFeatureChain = &unifiedLayoutsFeatures;
            }
            if (SupportsMeshShaders)
            {
                meshShaderFeatures.PNext = optionalFeatureChain;
                optionalFeatureChain = &meshShaderFeatures;
            }

            var features13 = new PhysicalDeviceVulkan13Features
            {
                SType = StructureType.PhysicalDeviceVulkan13Features,
                Synchronization2 = true,
                DynamicRendering = true,
                Maintenance4 = _optionalFeatures.Maintenance4,
                SubgroupSizeControl = true,
                ComputeFullSubgroups = true,
                ShaderDemoteToHelperInvocation = true,
                PNext = optionalFeatureChain,
            };

            var features12 = new PhysicalDeviceVulkan12Features
            {
                SType = StructureType.PhysicalDeviceVulkan12Features,
                BufferDeviceAddress = true,
                DescriptorIndexing = true,
                DescriptorBindingSampledImageUpdateAfterBind = true,
                DescriptorBindingStorageBufferUpdateAfterBind = true,
                DescriptorBindingUniformBufferUpdateAfterBind = true,
                DescriptorBindingStorageImageUpdateAfterBind = true,
                DescriptorBindingPartiallyBound = true,
                RuntimeDescriptorArray = true,
                ScalarBlockLayout = true,
                ShaderSampledImageArrayNonUniformIndexing = true,
                TimelineSemaphore = true,
                ShaderFloat16 = true,
                DrawIndirectCount = true,
                PNext = &features13
            };

            // shadow_indirect.vert uses GL_ARB_shader_draw_parameters (gl_DrawIDARB) —
            // SPIR-V DrawParameters requires Vulkan 1.1 shaderDrawParameters enabled.
            var supported11 = new PhysicalDeviceVulkan11Features
            {
                SType = StructureType.PhysicalDeviceVulkan11Features
            };
            var features2For11 = new PhysicalDeviceFeatures2
            {
                SType = StructureType.PhysicalDeviceFeatures2,
                PNext = &supported11
            };
            _vk.GetPhysicalDeviceFeatures2(_physicalDevice, &features2For11);
            if (!supported11.ShaderDrawParameters)
            {
                Console.WriteLine("[Vulkan] WARNING: shaderDrawParameters unsupported — shadow_indirect.vert may fail to create.");
            }

            var features11 = new PhysicalDeviceVulkan11Features
            {
                SType = StructureType.PhysicalDeviceVulkan11Features,
                StorageBuffer16BitAccess = true,
                UniformAndStorageBuffer16BitAccess = true,
                ShaderDrawParameters = supported11.ShaderDrawParameters,
                PNext = &features12
            };

            var rtFeatures = new PhysicalDeviceRayTracingPipelineFeaturesKHR
            {
                SType = StructureType.PhysicalDeviceRayTracingPipelineFeaturesKhr,
                RayTracingPipeline = true,
                PNext = &features11
            };

            var asFeatures = new PhysicalDeviceAccelerationStructureFeaturesKHR
            {
                SType = StructureType.PhysicalDeviceAccelerationStructureFeaturesKhr,
                AccelerationStructure = true,
                PNext = &rtFeatures
            };

            var serFeatures = new PhysicalDeviceRayTracingInvocationReorderFeaturesEXT
            {
                // EXT=1000581000, NV=1000490000 — wrong sType silently drops the feature bit.
                SType = SupportsInvocationReorderNv
                    ? Vulkan.VulkanDeviceCapabilities.RayTracingInvocationReorderFeaturesNvSType
                    : Vulkan.VulkanDeviceCapabilities.RayTracingInvocationReorderFeaturesExtSType,
                RayTracingInvocationReorder = SupportsInvocationReorder,
                PNext = &asFeatures
            };

            var fsRateFeatures = new PhysicalDeviceFragmentShadingRateFeaturesKHR
            {
                SType = StructureType.PhysicalDeviceFragmentShadingRateFeaturesKhr,
                PipelineFragmentShadingRate = true,
                AttachmentFragmentShadingRate = true,
                PNext = SupportsInvocationReorder ? &serFeatures : &asFeatures
            };

            var pExtensions = (byte**)SilkMarshal.StringArrayToPtr(extensions);

            var deviceFeatures = new PhysicalDeviceFeatures
            {
                SamplerAnisotropy  = true,
                ShaderInt64        = true,
                ShaderInt16        = true,
                GeometryShader     = true,
                MultiDrawIndirect  = true,  // Required for vkCmdDrawIndexedIndirect with drawCount > 1
                DrawIndirectFirstInstance = true,  // Required for firstInstance > 0 in indirect draws
                IndependentBlend   = true,  // Required for different blend states per color attachment
                FillModeNonSolid   = SupportsFillModeNonSolid,
                // Point-light cube faces: clamp depth when near/far clip is disabled so large
                // floor triangles that pass the light still rasterize instead of cutting rectangles.
                DepthClamp         = SupportsDepthClamp,
            };

            var presentIdFeatures = new PhysicalDevicePresentIdFeaturesKHR
            {
                SType = (StructureType)1000292000, // PhysicalDevicePresentIdFeaturesKHR
                PresentId = SupportsPresentWait,
            };
            var presentWaitFeatures = new PhysicalDevicePresentWaitFeaturesKHR
            {
                SType = StructureType.PhysicalDevicePresentWaitFeaturesKhr,
                PresentWait = SupportsPresentWait,
            };

            void* devicePNext = _vrsSupported
                ? &fsRateFeatures
                : (SupportsInvocationReorder ? &serFeatures : &asFeatures);
            if (SupportsPresentWait)
            {
                presentIdFeatures.PNext = devicePNext;
                presentWaitFeatures.PNext = &presentIdFeatures;
                devicePNext = &presentWaitFeatures;
            }

            var pQueueCreateInfos = stackalloc DeviceQueueCreateInfo[queueCreateInfos.Count];
            for (int i = 0; i < queueCreateInfos.Count; i++) pQueueCreateInfos[i] = queueCreateInfos[i];

            var createInfo = new DeviceCreateInfo
            {
                SType = StructureType.DeviceCreateInfo,
                QueueCreateInfoCount = (uint)queueCreateInfos.Count,
                PQueueCreateInfos = pQueueCreateInfos,
                EnabledExtensionCount = (uint)extensions.Count,
                PpEnabledExtensionNames = pExtensions,
                PEnabledFeatures = &deviceFeatures,
                PNext = devicePNext
            };

            if (_vk.CreateDevice(_physicalDevice, &createInfo, null, out _device) != Result.Success)
            {
                Console.WriteLine("[Vulkan] Device create failed; retrying with conservative feature set.");
                SupportsUnifiedImageLayouts = false;
                SupportsExtendedDynamicState3 = false;
                SupportsPresentWait = false;
                SupportsMeshShaders = false;
                SupportsTaskShaders = false;
                SupportsInvocationReorder = false;
                SupportsInvocationReorderNv = false;
                serFeatures.RayTracingInvocationReorder = false;
                fsRateFeatures.PNext = &asFeatures;
                extensions.RemoveAll(e =>
                    e == Vulkan.VulkanDeviceCapabilities.UnifiedImageLayouts
                    || e == Vulkan.VulkanDeviceCapabilities.ExtendedDynamicState3
                    || e == Vulkan.VulkanDeviceCapabilities.PresentWait
                    || e == Vulkan.VulkanDeviceCapabilities.PresentId
                    || e == Vulkan.VulkanDeviceCapabilities.MeshShaderExt
                    || e == Vulkan.VulkanDeviceCapabilities.RayTracingInvocationReorder
                    || e == Vulkan.VulkanDeviceCapabilities.RayTracingInvocationReorderNv);

                unifiedLayoutsFeatures.UnifiedImageLayouts = false;
                eds3Features = default;
                eds3Features.SType = StructureType.PhysicalDeviceExtendedDynamicState3FeaturesExt;
                eds2Features.ExtendedDynamicState2LogicOp = false;
                eds2Features.PNext = null;
                edsFeatures.PNext = _optionalFeatures.ExtendedDynamicState2 ? &eds2Features : null;
                dynamicStateChain = _optionalFeatures.ExtendedDynamicState ? &edsFeatures
                    : (_optionalFeatures.ExtendedDynamicState2 ? &eds2Features : null);
                meshShaderFeatures.MeshShader = false;
                meshShaderFeatures.TaskShader = false;
                meshShaderFeatures.PNext = null;
                optionalFeatureChain = dynamicStateChain;
                if (SupportsDepthClipEnable)
                {
                    depthClipEnableFeatures.PNext = optionalFeatureChain;
                    optionalFeatureChain = &depthClipEnableFeatures;
                }
                if (SupportsUnifiedImageLayouts)
                {
                    unifiedLayoutsFeatures.PNext = optionalFeatureChain;
                    optionalFeatureChain = &unifiedLayoutsFeatures;
                }
                if (SupportsMeshShaders)
                {
                    meshShaderFeatures.PNext = optionalFeatureChain;
                    optionalFeatureChain = &meshShaderFeatures;
                }
                features13.PNext = optionalFeatureChain;
                devicePNext = _vrsSupported
                    ? &fsRateFeatures
                    : (SupportsInvocationReorder ? &serFeatures : &asFeatures);

                for (int i = 0; i < extensions.Count; i++) SilkMarshal.Free((IntPtr)pExtensions[i]);
                SilkMarshal.Free((IntPtr)pExtensions);
                pExtensions = (byte**)SilkMarshal.StringArrayToPtr(extensions);
                createInfo.EnabledExtensionCount = (uint)extensions.Count;
                createInfo.PpEnabledExtensionNames = pExtensions;
                createInfo.PNext = devicePNext;

                if (_vk.CreateDevice(_physicalDevice, &createInfo, null, out _device) != Result.Success)
                    throw new Exception("Failed to create Vulkan logical device.");
            }

            SupportsSynchronization2 = true;
            SupportsExtendedDynamicState = _optionalFeatures.ExtendedDynamicState;
            SupportsExtendedDynamicState2 = _optionalFeatures.ExtendedDynamicState2;

            if (SupportsUnifiedImageLayouts)
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[Vulkan] VK_KHR_unified_image_layouts enabled.");
            else if (_deviceCaps.HasUnifiedImageLayouts && !_optionalFeatures.UnifiedImageLayouts)
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[Vulkan] VK_KHR_unified_image_layouts advertised but not supported by driver.");
            if (SupportsExtendedDynamicState3)
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[Vulkan] VK_EXT_extended_dynamic_state3 enabled.");
            else if (_deviceCaps.HasExtendedDynamicState3 && !_optionalFeatures.SupportsExtendedDynamicState3)
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[Vulkan] VK_EXT_extended_dynamic_state3 advertised but no usable features reported.");
            if (_optionalFeatures.ExtendedDynamicState2 && !_optionalFeatures.ExtendedDynamicState2LogicOp)
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[Vulkan] VK_EXT_extended_dynamic_state2 enabled (logic op not supported on this GPU).");
            if (SupportsPresentWait)
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[Vulkan] VK_KHR_present_wait enabled.");
            else if (_deviceCaps.HasPresentWait || _deviceCaps.HasPresentId)
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[Vulkan] VK_KHR_present_wait/id not enabled (driver feature bits unavailable).");
            if (SupportsMeshShaders)
                Console.WriteLine(SupportsTaskShaders
                    ? "[Vulkan] VK_EXT_mesh_shader enabled (mesh+task)."
                    : "[Vulkan] VK_EXT_mesh_shader enabled (mesh only).");
            else if (_deviceCaps.HasMeshShader)
                Console.WriteLine(_optionalFeatures.Maintenance4
                    ? "[Vulkan] VK_EXT_mesh_shader advertised but required feature bits were unavailable."
                    : "[Vulkan] VK_EXT_mesh_shader advertised but maintenance4 was not enabled/supported.");
            if (!_deviceCaps.HasBufferMarker)
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[Vulkan] VK_AMD_buffer_marker not available (optional).");
            if (SupportsInvocationReorder)
            {
                string serExt = SupportsInvocationReorderNv
                    ? Vulkan.VulkanDeviceCapabilities.RayTracingInvocationReorderNv
                    : Vulkan.VulkanDeviceCapabilities.RayTracingInvocationReorder;
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[Vulkan] {serExt} enabled (SER).");
                EngineDiagnostics.PrintEditor($"[Vulkan] {serExt} enabled (SER).");
            }
            else if (_deviceCaps.HasRayTracingInvocationReorder)
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[Vulkan] ray_tracing_invocation_reorder advertised but feature bit unavailable.");
                EngineDiagnostics.PrintEditor("[Vulkan] SER extension present but feature bit unavailable.");
            }
            else
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[Vulkan] ray_tracing_invocation_reorder not available (optional).");
                EngineDiagnostics.PrintEditor("[Vulkan] SER not available on this GPU (optional).");
            }

            for (int i = 0; i < extensions.Count; i++) SilkMarshal.Free((IntPtr)pExtensions[i]);
            SilkMarshal.Free((IntPtr)pExtensions);

            _vk.GetDeviceQueue(_device, _queueFamilyIndex, 0, out _queue);
            uint computeQueueIndex = (_computeQueueFamilyIndex == _queueFamilyIndex && queueFamilies[(int)_queueFamilyIndex].QueueCount > 1) ? 1u : 0u;
            _vk.GetDeviceQueue(_device, _computeQueueFamilyIndex, computeQueueIndex, out _computeQueue);

            Vulkan.VulkanSync.ConfigureDeviceFeatures(deviceFeatures, rayTracingPipeline: true);
            Vulkan.VulkanSync.ConfigureUnifiedImageLayouts(SupportsUnifiedImageLayouts);
            if (SupportsUnifiedImageLayouts)
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[Vulkan] Barrier layouts collapsed to General (unified image layouts).");
        }

        private void LoadExtensions()
        {
            if (!_vk.TryGetDeviceExtension(_instance, _device, out _rtPipeline)) throw new Exception("RT Pipeline extension not found.");
            if (!_vk.TryGetDeviceExtension(_instance, _device, out _asExtension)) throw new Exception("AS extension not found.");
            _vk.TryGetDeviceExtension(_instance, _device, out _pushDescriptor);
            if (SupportsMeshShaders)
                _vk.TryGetDeviceExtension(_instance, _device, out _meshShaderExtension);
            _frameSync = new Vulkan.VulkanFrameSync(_vk, _device);
        }

        public void Dispose()
        {
            _frameSync?.Dispose();
            if (_debugMessenger.Handle != 0)
            {
                _debugUtils.DestroyDebugUtilsMessenger(_instance, _debugMessenger, null);
            }
            _vk.DestroyDevice(_device, null);
            _vk.DestroyInstance(_instance, null);
        }

        public uint FindMemoryType(uint typeFilter, MemoryPropertyFlags properties)
        {
            PhysicalDeviceMemoryProperties memProperties;
            _vk.GetPhysicalDeviceMemoryProperties(_physicalDevice, out memProperties);

            for (uint i = 0; i < memProperties.MemoryTypeCount; i++)
            {
                if ((typeFilter & (1 << (int)i)) != 0 && (memProperties.MemoryTypes[(int)i].PropertyFlags & properties) == properties)
                {
                    return i;
                }
            }
            throw new Exception("Failed to find suitable memory type!");
        }
    }
}
