using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using VkImage = Silk.NET.Vulkan.Image;
using Vivid3D.Core;
using Vivid3D.Draw;
using Vivid3D.Vulkan;
using Vivid3D.World;
using Vk = Silk.NET.Vulkan.Vk;
using VirtualEditor;

namespace VirtualEditor.Rendering
{
        /// <summary>
        /// Depth-edge outline: editor selection in edit mode, or play-mode hover for
        /// <see cref="GraphNode.Carryable"/> / <see cref="GraphNode.Pickupable"/> aim targets.
        /// </summary>
        public sealed unsafe class EditorSelectionOutline : IDisposable
        {
            private const int MaxSelectedEntities = 256;
            public const int MaxOutlineEntities = MaxSelectedEntities;
            private const float DefaultDepthThreshold = 0.0525f;
            private const float SelectionDepthClear = 10000.0f;

            [StructLayout(LayoutKind.Sequential)]
            private struct OutlinePushConstants
            {
                public Vector2 InvResolution;
                public float DepthThreshold;
                public float DepthClear;
                public Vector4 OutlineColor;
                public float EdgeRadius;
                public float Pad0;
                public float Pad1;
                public float Pad2;
            }

            private Pipeline _pipeline;
            private PipelineLayout _pipelineLayout;
            private DescriptorSetLayout _descriptorLayout;
            private DescriptorSet _descriptorSet;
            private readonly DescriptorSet[] _descriptorSets = new DescriptorSet[2];
            private Sampler _sampler;
            private bool _initialized;
            private readonly int[] _collectScratch = new int[MaxSelectedEntities];

            private VkImage _selectionDepthImage;
            private DeviceMemory _selectionDepthMemory;
            private ImageView _selectionDepthView;
            private VkImage _selectionDepthStencilImage;
            private DeviceMemory _selectionDepthStencilMemory;
            private ImageView _selectionDepthStencilView;
            private int _selectionDepthWidth;
            private int _selectionDepthHeight;
            private Silk.NET.Vulkan.ImageLayout _selectionDepthStencilLayout = Silk.NET.Vulkan.ImageLayout.Undefined;

            public Vector4 OutlineColor { get; set; } = new Vector4(0.1f, 1.0f, 0.2f, 1.0f);
            public Vector4 PlayHoverOutlineColor { get; set; } = new Vector4(0.95f, 0.9f, 0.35f, 1.0f);
            public float DepthThreshold { get; set; } = DefaultDepthThreshold;
            /// <summary>Neighbor sample radius in pixels. Editor stays at 1; play hover uses 2 (~2× thicker).</summary>
            public float PlayHoverEdgeRadius { get; set; } = 2f;

            public void CollectEntityIds(List<int> destination)
            {
                if (ProjectInfo.CurrentRunMode == RunMode.Playing)
                {
                    CollectPlayHoverEntityIds(destination);
                    return;
                }

                int count = ResolveOutlineEntityIds(_collectScratch);
                // A selection with more renderables than the outline budget (e.g. a background container with thousands of
                // sprites) would draw a truncated, meaningless outline and re-render hundreds of entities every frame: skip it.
                if (count >= _collectScratch.Length)
                    return;
                for (int i = 0; i < count; i++)
                    destination.Add(_collectScratch[i]);
            }

            private void CollectPlayHoverEntityIds(List<int> destination)
            {
                GraphNode? target = NodeInteractionSystem.PlayHoverOutlineTarget
                    ?? NodeInteractionSystem.CurrentTarget;
                if (target == null || !target.IsActive || !target.WantsPlayHoverOutline)
                    return;
                if (NodeInteractionSystem.IsPlayerNode(target))
                    return;

                int count = CollectRenderableEntityIds(target, _collectScratch);
                for (int i = 0; i < count; i++)
                    destination.Add(_collectScratch[i]);
            }

            /// <summary>
            /// Record selection depth + outline compute into the in-flight command buffer.
            /// Prefer calling this on HDR after post-process (or on the non-PP path before ACES)
            /// so bloom/anamorphic streaks do not smear the outline color.
            /// </summary>
            public void RecordInCommandBuffer(CommandBuffer cmd, Matrix4 view, Matrix4 proj, int frameIdx, List<int> selectedEntityIds)
            {
                if (selectedEntityIds.Count == 0)
                    return;

                var rt = VulkanRTManager.Current;
                if (rt == null)
                    return;

                if (!_initialized)
                    InitPipelines(rt);

                int width = rt.RenderWidth;
                int height = rt.RenderHeight;
                if (width <= 0 || height <= 0)
                    return;

                EnsureSelectionDepthTargets(rt, width, height, cmd);

                // Write the outline into whatever HDR present-resolve will sample. When hybrid
                // compose ran, that is HybridHdr — outlining RenderColor alone left the green
                // edge on a buffer that is never presented.
                bool useHybrid = rt.LastOutputIsHybrid && rt.HybridHdrImage.Handle != 0;
                VkImage colorImage = useHybrid ? rt.HybridHdrImage : rt.RenderColorImage;
                ImageView colorView = useHybrid ? rt.HybridHdrView : rt.RenderColorView;
                if (colorImage.Handle == 0 || colorView.Handle == 0 ||
                    _selectionDepthView.Handle == 0 || _sampler.Handle == 0)
                    return;

                int dsIdx = frameIdx & 1;
                if (_descriptorSets[dsIdx].Handle == 0)
                    return;

                var raster = VulkanRasterManager.Instance;
                var registry = GameRenderer.Current?.World?.Registry;

                EnsureSelectionDepthStencilAttachmentLayout(cmd, rt);

                raster.RenderEditorSelectionDepth(
                    cmd,
                    CollectionsMarshal.AsSpan(selectedEntityIds),
                    _selectionDepthView,
                    _selectionDepthImage,
                    _selectionDepthStencilImage,
                    _selectionDepthStencilView,
                    view,
                    proj,
                    registry,
                    dsIdx);

                UpdateDescriptors(rt, colorView, dsIdx);

                Vector4 color = ProjectInfo.CurrentRunMode == RunMode.Playing
                    ? PlayHoverOutlineColor
                    : OutlineColor;
                float edgeRadius = ProjectInfo.CurrentRunMode == RunMode.Playing
                    ? PlayHoverEdgeRadius
                    : 1f;

                var push = new OutlinePushConstants
                {
                    InvResolution = new Vector2(1.0f / width, 1.0f / height),
                    DepthThreshold = DepthThreshold,
                    DepthClear = SelectionDepthClear,
                    OutlineColor = color,
                    EdgeRadius = edgeRadius
                };

            var barriers = stackalloc ImageMemoryBarrier[2];
            barriers[0] = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentWriteBit | AccessFlags.TransferWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
                OldLayout = Silk.NET.Vulkan.ImageLayout.General,
                NewLayout = Silk.NET.Vulkan.ImageLayout.General,
                Image = colorImage,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            barriers[1] = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcAccessMask = AccessFlags.ColorAttachmentWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
                OldLayout = Silk.NET.Vulkan.ImageLayout.General,
                NewLayout = Silk.NET.Vulkan.ImageLayout.General,
                Image = _selectionDepthImage,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };

            VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 2, barriers);

            rt.Context.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _pipeline);

            var set = _descriptorSets[dsIdx];
            rt.Context.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _pipelineLayout, 0, 1, &set, 0, null);
            rt.Context.Vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(OutlinePushConstants), &push);
            rt.Context.Vk.CmdDispatch(cmd, (uint)((width + 7) / 8), (uint)((height + 7) / 8), 1);

            var restore = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ColorAttachmentWriteBit | AccessFlags.TransferReadBit,
                OldLayout = Silk.NET.Vulkan.ImageLayout.General,
                NewLayout = Silk.NET.Vulkan.ImageLayout.General,
                Image = colorImage,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 1, &restore);
        }

        private void EnsureSelectionDepthTargets(VulkanRTManager rt, int width, int height, CommandBuffer layoutCmd)
        {
            if (_selectionDepthImage.Handle != 0 && _selectionDepthWidth == width && _selectionDepthHeight == height)
                return;

            DestroySelectionDepthTargets(rt);

            _selectionDepthWidth = width;
            _selectionDepthHeight = height;

            (_selectionDepthImage, _selectionDepthMemory, _) = rt.CreatePublicInternalImage(
                (uint)width,
                (uint)height,
                Format.R32Sfloat,
                ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit);

            (_selectionDepthStencilImage, _selectionDepthStencilMemory, _) = rt.CreatePublicInternalImage(
                (uint)width,
                (uint)height,
                Format.D32Sfloat,
                ImageUsageFlags.DepthStencilAttachmentBit);

            _selectionDepthView = rt.CreatePublicView(_selectionDepthImage, Format.R32Sfloat);
            _selectionDepthStencilView = CreateDepthView(rt, _selectionDepthStencilImage);

            var barriers = stackalloc ImageMemoryBarrier[2];
            barriers[0] = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = Silk.NET.Vulkan.ImageLayout.Undefined,
                NewLayout = Silk.NET.Vulkan.ImageLayout.General,
                Image = _selectionDepthImage,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ColorAttachmentWriteBit
            };
            barriers[1] = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = Silk.NET.Vulkan.ImageLayout.Undefined,
                NewLayout = Silk.NET.Vulkan.ImageLayout.DepthStencilAttachmentOptimal,
                Image = _selectionDepthStencilImage,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1),
                DstAccessMask = AccessFlags.DepthStencilAttachmentWriteBit
            };
            VulkanSync.SubmitBarriers(rt.Context.Vk, layoutCmd, 0, 0, null, 0, null, 2, barriers);

            _selectionDepthStencilLayout = Silk.NET.Vulkan.ImageLayout.DepthStencilAttachmentOptimal;
        }

        private void EnsureSelectionDepthStencilAttachmentLayout(CommandBuffer cmd, VulkanRTManager rt)
        {
            if (_selectionDepthStencilLayout == Silk.NET.Vulkan.ImageLayout.DepthStencilAttachmentOptimal)
                return;

            var barrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = _selectionDepthStencilLayout,
                NewLayout = Silk.NET.Vulkan.ImageLayout.DepthStencilAttachmentOptimal,
                Image = _selectionDepthStencilImage,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1),
                SrcAccessMask = _selectionDepthStencilLayout == Silk.NET.Vulkan.ImageLayout.Undefined ? 0 : AccessFlags.DepthStencilAttachmentReadBit,
                DstAccessMask = AccessFlags.DepthStencilAttachmentWriteBit | AccessFlags.DepthStencilAttachmentReadBit
            };
            VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 1, &barrier);
            _selectionDepthStencilLayout = Silk.NET.Vulkan.ImageLayout.DepthStencilAttachmentOptimal;
        }

        private static ImageView CreateDepthView(VulkanRTManager rt, VkImage image)
        {
            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = image,
                ViewType = ImageViewType.Type2D,
                Format = Format.D32Sfloat,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1)
            };
            rt.Context.Vk.CreateImageView(rt.Context.Device, &viewInfo, null, out var view);
            return view;
        }

        private void DestroySelectionDepthTargets(VulkanRTManager? rt)
        {
            if (rt == null || _selectionDepthImage.Handle == 0)
                return;

            rt.DestroyPublicImage(_selectionDepthImage, _selectionDepthMemory, _selectionDepthView);
            rt.DestroyPublicImage(_selectionDepthStencilImage, _selectionDepthStencilMemory, _selectionDepthStencilView);
            _selectionDepthImage = default;
            _selectionDepthStencilImage = default;
            _selectionDepthWidth = 0;
            _selectionDepthHeight = 0;
            _selectionDepthStencilLayout = Silk.NET.Vulkan.ImageLayout.Undefined;
        }

        private void UpdateDescriptors(VulkanRTManager rt, ImageView colorView, int frameIdx)
        {
            int dsIdx = frameIdx & 1;
            var dest = _descriptorSets[dsIdx];
            if (dest.Handle == 0 || colorView.Handle == 0 ||
                _selectionDepthView.Handle == 0 || _sampler.Handle == 0)
                return;

            var vk = rt.Context.Vk;
            var device = rt.Context.Device;

            // Keep DescriptorImageInfo in stackalloc — Release JIT can reuse local struct
            // slots after taking &colorInfo, leaving PImageInfo dangling into vkUpdateDescriptorSets.
            var images = stackalloc DescriptorImageInfo[2];
            images[0] = new DescriptorImageInfo
            {
                ImageView = colorView,
                ImageLayout = Silk.NET.Vulkan.ImageLayout.General
            };
            images[1] = new DescriptorImageInfo
            {
                Sampler = _sampler,
                ImageView = _selectionDepthView,
                ImageLayout = Silk.NET.Vulkan.ImageLayout.General
            };

            var writes = stackalloc WriteDescriptorSet[2];
            writes[0] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = dest,
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageImage,
                PImageInfo = &images[0]
            };
            writes[1] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = dest,
                DstBinding = 1,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &images[1]
            };

            vk.UpdateDescriptorSets(device, 2, writes, 0, null);
        }

        private unsafe void InitPipelines(VulkanRTManager rt)
        {
            var vk = rt.Context.Vk;
            var device = rt.Context.Device;

            var samplerInfo = new SamplerCreateInfo
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = Filter.Nearest,
                MinFilter = Filter.Nearest,
                AddressModeU = SamplerAddressMode.ClampToEdge,
                AddressModeV = SamplerAddressMode.ClampToEdge,
                AddressModeW = SamplerAddressMode.ClampToEdge
            };
            vk.CreateSampler(device, &samplerInfo, null, out _sampler);

            var bindings = stackalloc DescriptorSetLayoutBinding[2];
            bindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[1] = new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };

            var layoutInfo = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = 2,
                PBindings = bindings
            };
            vk.CreateDescriptorSetLayout(device, &layoutInfo, null, out _descriptorLayout);

            var pushRange = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.ComputeBit,
                Offset = 0,
                Size = (uint)sizeof(OutlinePushConstants)
            };

            var setLayout = _descriptorLayout;
            var pipeLayoutInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = &setLayout,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &pushRange
            };
            vk.CreatePipelineLayout(device, &pipeLayoutInfo, null, out _pipelineLayout);

            VulkanShaderCompiler.ClearShaderPathCache();
            byte[] shaderCode = File.ReadAllBytes(ResolveShaderPath("editor_selection_outline.comp.spv"));
            var module = rt.CreatePublicShaderModule(shaderCode);
            var entryPoint = Silk.NET.Core.Native.SilkMarshal.StringToPtr("main");
            var stage = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.ComputeBit,
                Module = module,
                PName = (byte*)entryPoint
            };

            var pipeInfo = new ComputePipelineCreateInfo
            {
                SType = StructureType.ComputePipelineCreateInfo,
                Stage = stage,
                Layout = _pipelineLayout
            };
            vk.CreateComputePipelines(device, default, 1, &pipeInfo, null, out _pipeline);
            vk.DestroyShaderModule(device, module, null);
            Silk.NET.Core.Native.SilkMarshal.Free(entryPoint);
            if (_pipeline.Handle == 0)
                throw new InvalidOperationException("Failed to create editor selection outline compute pipeline.");

            _descriptorSets[0] = rt.AllocatePublicSet(_descriptorLayout);
            _descriptorSets[1] = rt.AllocatePublicSet(_descriptorLayout);
            _descriptorSet = _descriptorSets[0];
            _initialized = true;
        }

        private static string ResolveShaderPath(string filename)
        {
            string devSpv = Path.Combine(VulkanShaderCompiler.EDITOR_SHADER_DIR, filename);
            string devSrc = Path.Combine(VulkanShaderCompiler.EDITOR_SHADER_DIR, filename.Replace(".comp.spv", ".comp"));

            if (File.Exists(devSrc) && (!File.Exists(devSpv) || File.GetLastWriteTime(devSrc) > File.GetLastWriteTime(devSpv)))
                VulkanShaderCompiler.CompileShader(devSrc, devSpv, out _);

            string path = VulkanShaderCompiler.GetEditorShaderPath(filename);
            if (!File.Exists(path))
                throw new FileNotFoundException($"{filename} not found — rebuild YEditor or install Vulkan SDK.", path);
            return path;
        }

        /// <summary>
        /// Resolves which renderable entities should receive the selection outline.
        /// When the property editor target is pinned, outline follows that edit target instead of hover selection.
        /// Otherwise outlines every node in the multi-selection (and their visible mesh descendants).
        /// </summary>
        public static int ResolveOutlineEntityIds(Span<int> destination)
        {
            if (EditorGlobals.PropertyTargetPinned && EditorGlobals.PropertyTarget != null)
            {
                switch (EditorGlobals.PropertyTarget)
                {
                    case StaticMeshComponent:
                    case SkeletalMeshComponent:
                    {
                        var owner = (EditorGlobals.PropertyTarget as NodeComponent)?.Owner;
                        if (owner != null)
                            return CollectNodeLocalMeshEntityIds(owner, destination);
                        return CollectComponentEntityId(EditorGlobals.PropertyTarget as NodeComponent, destination);
                    }
                    case GraphNode gn:
                        return CollectRenderableEntityIds(gn, destination);
                    case Material mat when EditorGlobals.SelectedNode != null:
                        return CollectNodeLocalMeshesWithMaterial(EditorGlobals.SelectedNode, mat, destination);
                }
            }

            int count = 0;
            var selected = EditorGlobals.SelectedNodes;
            if (selected.Count > 0)
            {
                foreach (var node in selected)
                {
                    if (node == null || node is TerrainData)
                        continue;
                    CollectRenderableEntityIdsRecursive(node, destination, ref count);
                    if (count >= destination.Length)
                        break;
                }
                return count;
            }

            if (EditorGlobals.SelectedNode != null)
            {
                // Terrain nodes are large heightfield meshes; the depth-edge outline
                // is not meaningful on them and produces visual noise.
                if (EditorGlobals.SelectedNode is TerrainData)
                    return 0;
                return CollectRenderableEntityIds(EditorGlobals.SelectedNode, destination);
            }

            return 0;
        }

        public static int CollectNodeLocalMeshEntityIds(GraphNode node, Span<int> destination)
        {
            if (!node.IsVisible)
                return 0;

            int count = 0;
            foreach (var component in node.Components)
            {
                if (component is StaticMeshComponent sm && sm.Mesh != null && sm.EntityID >= 0)
                    AddUniqueEntity(destination, ref count, sm.EntityID);
                else if (component is SkeletalMeshComponent sk && sk.Mesh != null && sk.EntityID >= 0)
                    AddUniqueEntity(destination, ref count, sk.EntityID);
            }
            return count;
        }

        private static int CollectComponentEntityId(NodeComponent? component, Span<int> destination)
        {
            if (component == null)
                return 0;

            int count = 0;
            if (component is StaticMeshComponent sm && sm.Mesh != null && sm.EntityID >= 0)
                AddUniqueEntity(destination, ref count, sm.EntityID);
            else if (component is SkeletalMeshComponent sk && sk.Mesh != null && sk.EntityID >= 0)
                AddUniqueEntity(destination, ref count, sk.EntityID);
            return count;
        }

        private static int CollectNodeLocalMeshesWithMaterial(GraphNode node, Material material, Span<int> destination)
        {
            if (!node.IsVisible)
                return 0;

            int count = 0;
            foreach (var component in node.Components)
            {
                if (component is StaticMeshComponent sm && sm.Material == material && sm.Mesh != null && sm.EntityID >= 0)
                    AddUniqueEntity(destination, ref count, sm.EntityID);
                else if (component is SkeletalMeshComponent sk && sk.Material == material && sk.Mesh != null && sk.EntityID >= 0)
                    AddUniqueEntity(destination, ref count, sk.EntityID);
            }
            return count;
        }

        private static void AddUniqueEntity(Span<int> destination, ref int count, int entityId)
        {
            if (count >= destination.Length)
                return;
            if (!ContainsEntity(destination, count, entityId))
                destination[count++] = entityId;
        }

        public static int CollectRenderableEntityIds(GraphNode node, Span<int> destination)
        {
            int count = 0;
            CollectRenderableEntityIdsRecursive(node, destination, ref count);
            return count;
        }

        private static void CollectRenderableEntityIdsRecursive(GraphNode node, Span<int> destination, ref int count)
        {
            if (!node.IsVisible || count >= destination.Length)
                return;

            var staticMesh = node.GetComponent<StaticMeshComponent>();
            if (staticMesh?.Mesh != null && staticMesh.EntityID >= 0)
                AddUniqueEntity(destination, ref count, staticMesh.EntityID);

            var skelMesh = node.GetComponent<SkeletalMeshComponent>();
            if (skelMesh?.Mesh != null && skelMesh.EntityID >= 0)
                AddUniqueEntity(destination, ref count, skelMesh.EntityID);

            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                    CollectRenderableEntityIdsRecursive(gn, destination, ref count);
            }
        }

        private static bool ContainsEntity(Span<int> ids, int count, int entityId)
        {
            for (int i = 0; i < count; i++)
            {
                if (ids[i] == entityId)
                    return true;
            }
            return false;
        }

        public void Dispose()
        {
            var rt = VulkanRTManager.Current;
            DestroySelectionDepthTargets(rt);

            if (!_initialized || rt == null)
                return;

            var vk = rt.Context.Vk;
            var device = rt.Context.Device;
            if (_pipeline.Handle != 0) vk.DestroyPipeline(device, _pipeline, null);
            if (_pipelineLayout.Handle != 0) vk.DestroyPipelineLayout(device, _pipelineLayout, null);
            if (_descriptorLayout.Handle != 0) vk.DestroyDescriptorSetLayout(device, _descriptorLayout, null);
            if (_sampler.Handle != 0) vk.DestroySampler(device, _sampler, null);
            _initialized = false;
        }
    }
}
