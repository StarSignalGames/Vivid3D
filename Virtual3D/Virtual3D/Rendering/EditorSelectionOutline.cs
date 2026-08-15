using System;
using System.IO;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using VkImage = Silk.NET.Vulkan.Image;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Vulkan;
using Virtual3D.World;
using Vk = Silk.NET.Vulkan.Vk;
using VirtualEditor;

namespace VirtualEditor.Rendering
{
    /// <summary>
    /// Editor-only depth-edge outline: renders an isolated depth buffer for the selected node,
    /// then composites a green edge outline onto the color buffer.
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
        }

        private Pipeline _pipeline;
        private PipelineLayout _pipelineLayout;
        private DescriptorSetLayout _descriptorLayout;
        private DescriptorSet _descriptorSet;
        private Sampler _sampler;
        private bool _initialized;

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
        public float DepthThreshold { get; set; } = DefaultDepthThreshold;

        public void Apply(VulkanRTManager rt, GraphNode? selectedNode, CameraComponent camera)
        {
            if (selectedNode == null || ProjectInfo.CurrentRunMode == RunMode.Playing)
                return;

            Span<int> selectedEntities = stackalloc int[MaxSelectedEntities];
            int selectedCount = CollectRenderableEntityIds(selectedNode, selectedEntities);
            Apply(rt, camera, selectedEntities.Slice(0, selectedCount));
        }

        public void Apply(VulkanRTManager rt, CameraComponent camera, ReadOnlySpan<int> selectedEntityIds)
        {
            if (selectedEntityIds.Length == 0 || ProjectInfo.CurrentRunMode == RunMode.Playing)
                return;

            int selectedCount = Math.Min(selectedEntityIds.Length, MaxSelectedEntities);
            Span<int> selectedEntities = stackalloc int[selectedCount];
            selectedEntityIds.Slice(0, selectedCount).CopyTo(selectedEntities);

            if (selectedCount == 0)
                return;

            if (!_initialized)
                InitPipelines(rt);

            int width = rt.RenderWidth;
            int height = rt.RenderHeight;
            if (width <= 0 || height <= 0)
                return;

            EnsureSelectionDepthTargets(rt, width, height);

            VkImage colorImage = ResolveCompositeColorImage(rt);
            if (colorImage.Handle == 0)
                return;

            ImageView colorView = ResolveCompositeColorView(rt, colorImage);
            // Null ImageViews crash the Vulkan loader with ExecutionEngineException
            // (managed-to-native) inside vkUpdateDescriptorSets.
            if (colorView.Handle == 0 || _selectionDepthView.Handle == 0 ||
                _descriptorSet.Handle == 0 || _sampler.Handle == 0)
                return;

            Matrix4 view = camera.GetViewMatrix();
            Matrix4 proj = camera.GetProjectionMatrix();
            var raster = VulkanRasterManager.Instance;
            var registry = GameRenderer.Current?.World?.Registry;

            int[] selectedEntityArray = new int[selectedCount];
            selectedEntities.Slice(0, selectedCount).CopyTo(selectedEntityArray);

            int frameIdx = (Virtual3D.Draw.GameRenderer.Current as Virtual3D.Draw.GameRenderer)?.LastSubmitFrameIndex ?? 0;

            // Present thread must not vkWaitForFences raster/PP fences — overlapped
            // RenderECS resets those. Skip unless GPU is already idle, and never pass
            // a scene fence into ExecuteOneTimeCommands.
            var renderer = Virtual3D.Draw.GameRenderer.Current as Virtual3D.Draw.GameRenderer;
            if (renderer != null && !renderer.IsGpuFrameComplete())
                return;

            rt.ExecuteOneTimeCommands(cmd =>
            {
                EnsureSelectionDepthStencilAttachmentLayout(cmd, rt);

                raster.RenderEditorSelectionDepth(
                    cmd,
                    selectedEntityArray,
                    _selectionDepthView,
                    _selectionDepthImage,
                    _selectionDepthStencilImage,
                    _selectionDepthStencilView,
                    view,
                    proj,
                    registry,
                    frameIdx);

                UpdateDescriptors(rt, colorView);

                var push = new OutlinePushConstants
                {
                    InvResolution = new Vector2(1.0f / width, 1.0f / height),
                    DepthThreshold = DepthThreshold,
                    DepthClear = SelectionDepthClear,
                    OutlineColor = OutlineColor
                };
                OutlinePushConstants[] pushBox = { push };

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

                var set = _descriptorSet;
                rt.Context.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _pipelineLayout, 0, 1, &set, 0, null);
                fixed (OutlinePushConstants* pPush = pushBox)
                    rt.Context.Vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(OutlinePushConstants), pPush);
                rt.Context.Vk.CmdDispatch(cmd, (uint)((width + 7) / 8), (uint)((height + 7) / 8), 1);

                var restore = new ImageMemoryBarrier
                {
                    SType = StructureType.ImageMemoryBarrier,
                    SrcAccessMask = AccessFlags.ShaderWriteBit,
                    DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.TransferReadBit,
                    OldLayout = Silk.NET.Vulkan.ImageLayout.General,
                    NewLayout = Silk.NET.Vulkan.ImageLayout.General,
                    Image = colorImage,
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
                };
                VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 1, &restore);
            });
        }

        private void EnsureSelectionDepthTargets(VulkanRTManager rt, int width, int height)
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

            rt.ExecuteOneTimeCommands(cmd =>
            {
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
                VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 2, barriers);
            });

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

        private static VkImage ResolveCompositeColorImage(VulkanRTManager rt)
        {
            if (GameRenderer.Current != null && GameRenderer.Current.HasAnyRTNodes && rt.HybridHdrImage.Handle != 0)
                return rt.HybridHdrImage;
            return rt.RenderColorImage;
        }

        private static ImageView ResolveCompositeColorView(VulkanRTManager rt, VkImage colorImage)
        {
            if (colorImage.Handle != 0 && colorImage.Handle == rt.HybridHdrImage.Handle && rt.HybridHdrView.Handle != 0)
                return rt.HybridHdrView;
            return rt.RenderColorView;
        }

        private void UpdateDescriptors(VulkanRTManager rt, ImageView colorView)
        {
            if (_descriptorSet.Handle == 0 || colorView.Handle == 0 ||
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
                DstSet = _descriptorSet,
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageImage,
                PImageInfo = &images[0]
            };
            writes[1] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _descriptorSet,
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

            _descriptorSet = rt.AllocatePublicSet(_descriptorLayout);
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
