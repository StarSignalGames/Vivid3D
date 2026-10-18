using System;
using System.Collections.Generic;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;

namespace Virtual3D.Vulkan
{
    /// <summary>
    /// Probes optional device extensions/features before logical device creation.
    /// </summary>
    public static unsafe class VulkanDeviceCapabilities
    {
        public const string DepthClipEnable = "VK_EXT_depth_clip_enable";
        public const string UnifiedImageLayouts = "VK_KHR_unified_image_layouts";
        public const string ExtendedDynamicState = "VK_EXT_extended_dynamic_state";
        public const string ExtendedDynamicState2 = "VK_EXT_extended_dynamic_state2";
        public const string ExtendedDynamicState3 = "VK_EXT_extended_dynamic_state3";
        public const string PresentWait = "VK_KHR_present_wait";
        public const string PresentId = "VK_KHR_present_id";
        public const string BufferMarkerAmd = "VK_AMD_buffer_marker";
        public const string MeshShaderExt = "VK_EXT_mesh_shader";
        public const string RayTracingInvocationReorder = "VK_EXT_ray_tracing_invocation_reorder";
        public const string RayTracingInvocationReorderNv = "VK_NV_ray_tracing_invocation_reorder";
        // EXT and NV use different sTypes — 1000490000 is NV; EXT is 1000581000.
        public const StructureType RayTracingInvocationReorderFeaturesExtSType = (StructureType)1000581000;
        public const StructureType RayTracingInvocationReorderFeaturesNvSType = (StructureType)1000490000;

        public readonly struct ProbeResult
        {
            public bool HasExtension(string name) => Extensions.Contains(name);

            public HashSet<string> Extensions { get; init; }
            public bool HasRayTracing { get; init; }
            public bool HasAccelerationStructure { get; init; }
            public bool HasDynamicRendering { get; init; }
            public bool HasMemoryRequirements2 { get; init; }
            public bool HasFragmentShadingRate { get; init; }
            public bool HasBufferMarker { get; init; }
            public bool HasUnifiedImageLayouts { get; init; }
            public bool HasExtendedDynamicState { get; init; }
            public bool HasExtendedDynamicState2 { get; init; }
            public bool HasExtendedDynamicState3 { get; init; }
            public bool HasPresentWait { get; init; }
            public bool HasPresentId { get; init; }
            public bool HasMeshShader { get; init; }
            public bool HasDepthClipEnable { get; init; }
            public bool HasRayTracingInvocationReorderExt { get; init; }
            public bool HasRayTracingInvocationReorderNv { get; init; }
            public bool HasRayTracingInvocationReorder =>
                HasRayTracingInvocationReorderExt || HasRayTracingInvocationReorderNv;

            public bool MeetsMinimumRequirements =>
                HasRayTracing && HasAccelerationStructure && HasDynamicRendering && HasMemoryRequirements2;
        }

        /// <summary>
        /// Feature bits reported by the driver for optional extensions (via vkGetPhysicalDeviceFeatures2).
        /// Only enable an extension when the corresponding feature bit is true.
        /// </summary>
        public readonly struct OptionalFeatureSupport
        {
            public bool ExtendedDynamicState { get; init; }
            public bool ExtendedDynamicState2 { get; init; }
            public bool ExtendedDynamicState2LogicOp { get; init; }
            public bool Maintenance4 { get; init; }

            public bool UnifiedImageLayouts { get; init; }
            public bool PresentWait { get; init; }
            public bool PresentId { get; init; }
            public bool MeshShader { get; init; }
            public bool TaskShader { get; init; }
            public bool RayTracingInvocationReorder { get; init; }
            /// <summary>Prefer enabling EXT; NV only when EXT is absent.</summary>
            public bool RayTracingInvocationReorderUseNv { get; init; }

            public bool ExtendedDynamicState3DepthClampEnable { get; init; }
            public bool ExtendedDynamicState3PolygonMode { get; init; }
            public bool ExtendedDynamicState3RasterizationSamples { get; init; }
            public bool ExtendedDynamicState3ColorBlendEnable { get; init; }
            public bool ExtendedDynamicState3ColorBlendEquation { get; init; }
            public bool ExtendedDynamicState3ColorWriteMask { get; init; }
            public bool ExtendedDynamicState3DepthClipEnable { get; init; }
            public bool DepthClipEnable { get; init; }

            public bool SupportsPresentWait => PresentWait && PresentId;
            public bool SupportsMeshShaderPipeline => MeshShader && Maintenance4;
            public bool SupportsTaskMeshShaderPipeline => MeshShader && TaskShader && Maintenance4;

            public bool SupportsExtendedDynamicState3 =>
                ExtendedDynamicState3DepthClampEnable
                || ExtendedDynamicState3PolygonMode
                || ExtendedDynamicState3RasterizationSamples
                || ExtendedDynamicState3ColorBlendEnable
                || ExtendedDynamicState3ColorBlendEquation
                || ExtendedDynamicState3ColorWriteMask
                || ExtendedDynamicState3DepthClipEnable;
        }

        public static ProbeResult Probe(Vk vk, PhysicalDevice device)
        {
            uint extensionCount = 0;
            vk.EnumerateDeviceExtensionProperties(device, (byte*)null, &extensionCount, null);
            var available = stackalloc ExtensionProperties[(int)extensionCount];
            vk.EnumerateDeviceExtensionProperties(device, (byte*)null, &extensionCount, available);

            var names = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < extensionCount; i++)
                names.Add(Silk.NET.Core.Native.SilkMarshal.PtrToString((IntPtr)available[i].ExtensionName) ?? string.Empty);

            return new ProbeResult
            {
                Extensions = names,
                HasRayTracing = names.Contains(KhrRayTracingPipeline.ExtensionName),
                HasAccelerationStructure = names.Contains(KhrAccelerationStructure.ExtensionName),
                HasDynamicRendering = names.Contains("VK_KHR_dynamic_rendering"),
                HasMemoryRequirements2 = names.Contains("VK_KHR_get_memory_requirements2"),
                HasFragmentShadingRate = names.Contains("VK_KHR_fragment_shading_rate"),
                HasBufferMarker = names.Contains(BufferMarkerAmd),
                HasUnifiedImageLayouts = names.Contains(UnifiedImageLayouts),
                HasExtendedDynamicState = names.Contains(ExtendedDynamicState),
                HasExtendedDynamicState2 = names.Contains(ExtendedDynamicState2),
                HasExtendedDynamicState3 = names.Contains(ExtendedDynamicState3),
                HasPresentWait = names.Contains(PresentWait),
                HasPresentId = names.Contains(PresentId),
                HasMeshShader = names.Contains(MeshShaderExt),
                HasDepthClipEnable = names.Contains(DepthClipEnable),
                HasRayTracingInvocationReorderExt = names.Contains(RayTracingInvocationReorder),
                HasRayTracingInvocationReorderNv = names.Contains(RayTracingInvocationReorderNv),
            };
        }

        public static OptionalFeatureSupport ProbeOptionalFeatures(Vk vk, PhysicalDevice device, in ProbeResult extensions)
        {
            var eds = new PhysicalDeviceExtendedDynamicStateFeaturesEXT
            {
                SType = StructureType.PhysicalDeviceExtendedDynamicStateFeaturesExt,
            };
            var eds2 = new PhysicalDeviceExtendedDynamicState2FeaturesEXT
            {
                SType = StructureType.PhysicalDeviceExtendedDynamicState2FeaturesExt,
            };
            var presentWait = new PhysicalDevicePresentWaitFeaturesKHR
            {
                SType = StructureType.PhysicalDevicePresentWaitFeaturesKhr,
            };
            var presentId = new PhysicalDevicePresentIdFeaturesKHR
            {
                SType = (StructureType)1000292000, // PhysicalDevicePresentIdFeaturesKHR
            };
            var unified = new PhysicalDeviceUnifiedImageLayoutsFeaturesKHR
            {
                SType = StructureType.PhysicalDeviceUnifiedImageLayoutsFeaturesKhr,
            };
            var eds3 = new PhysicalDeviceExtendedDynamicState3FeaturesEXT
            {
                SType = StructureType.PhysicalDeviceExtendedDynamicState3FeaturesExt,
            };
            var meshShader = new PhysicalDeviceMeshShaderFeaturesEXT
            {
                SType = StructureType.PhysicalDeviceMeshShaderFeaturesExt,
            };
            var depthClipEnable = new PhysicalDeviceDepthClipEnableFeaturesEXT
            {
                SType = StructureType.PhysicalDeviceDepthClipEnableFeaturesExt,
            };
            // Prefer EXT sType; NV alias struct is binary-compatible (one Bool32 feature).
            var ser = new PhysicalDeviceRayTracingInvocationReorderFeaturesEXT
            {
                SType = extensions.HasRayTracingInvocationReorderExt
                    ? RayTracingInvocationReorderFeaturesExtSType
                    : RayTracingInvocationReorderFeaturesNvSType,
            };
            var vulkan13 = new PhysicalDeviceVulkan13Features
            {
                SType = StructureType.PhysicalDeviceVulkan13Features,
            };

            void* chainTail = null;

            vulkan13.PNext = chainTail;
            chainTail = &vulkan13;

            if (extensions.HasRayTracingInvocationReorder)
            {
                ser.PNext = chainTail;
                chainTail = &ser;
            }

            if (extensions.HasDepthClipEnable)
            {
                depthClipEnable.PNext = chainTail;
                chainTail = &depthClipEnable;
            }

            if (extensions.HasMeshShader)
            {
                meshShader.PNext = chainTail;
                chainTail = &meshShader;
            }

            if (extensions.HasExtendedDynamicState3)
            {
                eds3.PNext = chainTail;
                chainTail = &eds3;
            }

            if (extensions.HasUnifiedImageLayouts)
            {
                unified.PNext = chainTail;
                chainTail = &unified;
            }

            if (extensions.HasPresentId)
            {
                presentId.PNext = chainTail;
                chainTail = &presentId;
            }

            if (extensions.HasPresentWait)
            {
                presentWait.PNext = chainTail;
                chainTail = &presentWait;
            }

            eds2.PNext = chainTail;
            chainTail = &eds2;
            eds.PNext = chainTail;
            chainTail = &eds;

            var features2 = new PhysicalDeviceFeatures2
            {
                SType = StructureType.PhysicalDeviceFeatures2,
                PNext = chainTail,
            };
            vk.GetPhysicalDeviceFeatures2(device, &features2);

            return new OptionalFeatureSupport
            {
                ExtendedDynamicState = eds.ExtendedDynamicState,
                ExtendedDynamicState2 = eds2.ExtendedDynamicState2,
                ExtendedDynamicState2LogicOp = eds2.ExtendedDynamicState2LogicOp,
                Maintenance4 = vulkan13.Maintenance4,
                UnifiedImageLayouts = extensions.HasUnifiedImageLayouts && unified.UnifiedImageLayouts,
                PresentWait = extensions.HasPresentWait && presentWait.PresentWait,
                PresentId = extensions.HasPresentId && presentId.PresentId,
                MeshShader = extensions.HasMeshShader && meshShader.MeshShader,
                TaskShader = extensions.HasMeshShader && meshShader.TaskShader,
                RayTracingInvocationReorder = extensions.HasRayTracingInvocationReorder && ser.RayTracingInvocationReorder,
                RayTracingInvocationReorderUseNv = !extensions.HasRayTracingInvocationReorderExt
                    && extensions.HasRayTracingInvocationReorderNv
                    && ser.RayTracingInvocationReorder,
                ExtendedDynamicState3DepthClampEnable = extensions.HasExtendedDynamicState3 && eds3.ExtendedDynamicState3DepthClampEnable,
                ExtendedDynamicState3PolygonMode = extensions.HasExtendedDynamicState3 && eds3.ExtendedDynamicState3PolygonMode,
                ExtendedDynamicState3RasterizationSamples = extensions.HasExtendedDynamicState3 && eds3.ExtendedDynamicState3RasterizationSamples,
                ExtendedDynamicState3ColorBlendEnable = extensions.HasExtendedDynamicState3 && eds3.ExtendedDynamicState3ColorBlendEnable,
                ExtendedDynamicState3ColorBlendEquation = extensions.HasExtendedDynamicState3 && eds3.ExtendedDynamicState3ColorBlendEquation,
                ExtendedDynamicState3ColorWriteMask = extensions.HasExtendedDynamicState3 && eds3.ExtendedDynamicState3ColorWriteMask,
                ExtendedDynamicState3DepthClipEnable = extensions.HasExtendedDynamicState3 && eds3.ExtendedDynamicState3DepthClipEnable,
                DepthClipEnable = extensions.HasDepthClipEnable && depthClipEnable.DepthClipEnable,
            };
        }
    }
}
