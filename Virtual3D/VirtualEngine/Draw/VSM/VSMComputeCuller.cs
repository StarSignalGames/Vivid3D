using System;
using Silk.NET.Vulkan;

namespace Virtual3D.Draw.VSM
{
    /// <summary>Compute shaders for page allocation, instance culling, and indirect draw counts.</summary>
    public unsafe sealed class VSMComputeCuller
    {
        private readonly Vk _vk;
        private readonly Device _device;
        private Pipeline _allocate;
        private Pipeline _cull;
        private Pipeline _finalize;
        private PipelineLayout _allocateLayout;
        private PipelineLayout _cullLayout;
        private PipelineLayout _finalizeLayout;
        private DescriptorSetLayout _allocateSetLayout;
        private DescriptorSetLayout _cullSetLayout;
        private DescriptorSetLayout _finalizeSetLayout;
        private DescriptorPool _pool;
        private readonly DescriptorSet[] _allocateSets = new DescriptorSet[VSMLimits.Frames * 16];
        private readonly DescriptorSet[] _cullStaticSets = new DescriptorSet[VSMLimits.Frames * 16];
        private readonly DescriptorSet[] _cullDynamicSets = new DescriptorSet[VSMLimits.Frames * 16];
        private readonly DescriptorSet[] _finalizeSets = new DescriptorSet[VSMLimits.Frames * 16];
        /// <summary>Last buffer-handle fingerprint written per set. Rewriting a bound set mid-CB
        /// (e.g. two static Cull passes) invalidates the command buffer without UPDATE_AFTER_BIND.</summary>
        private readonly Dictionary<ulong, ulong> _setFingerprints = new();
        private bool _ready;

        private static int Slot(VSMDirectionalLight light) => light.Frame * 16 + light.LightId;

        public VSMComputeCuller(Vk vk, Device device)
        {
            _vk = vk;
            _device = device;
        }

        public void Ensure()
        {
            if (_ready)
                return;
            VSMShaders.CompileAll();
            _allocateSetLayout = Layout(11);
            _cullSetLayout = Layout(10);
            _finalizeSetLayout = Layout(4);
            const int slots = VSMLimits.Frames * 16;
            var poolSize = new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, DescriptorCount = (uint)(slots * (11 + 10 + 10 + 4)) };
            var poolInfo = new DescriptorPoolCreateInfo
            {
                SType = StructureType.DescriptorPoolCreateInfo,
                MaxSets = (uint)(slots * 4),
                PoolSizeCount = 1,
                PPoolSizes = &poolSize
            };
            _vk.CreateDescriptorPool(_device, &poolInfo, null, out _pool);
            AllocMany(_allocateSetLayout, _allocateSets);
            AllocMany(_cullSetLayout, _cullStaticSets);
            AllocMany(_cullSetLayout, _cullDynamicSets);
            AllocMany(_finalizeSetLayout, _finalizeSets);
            _allocateLayout = PipeLayout(_allocateSetLayout, (uint)sizeof(VSMAllocatePush));
            _cullLayout = PipeLayout(_cullSetLayout, (uint)sizeof(VSMCullPush));
            _finalizeLayout = PipeLayout(_finalizeSetLayout, 0);
            _allocate = ComputePipe(_allocateLayout, "vsm_page_allocate.comp.spv");
            _cull = ComputePipe(_cullLayout, "vsm_cull_indirect.comp.spv");
            _finalize = ComputePipe(_finalizeLayout, "vsm_page_finalize.comp.spv");
            _ready = true;
        }

        public void Allocate(CommandBuffer cmd, VSMDirectionalLight light, VSMPagePool pool, VulkanBuffer dynamics, VulkanBuffer dirty, VulkanBuffer fluxDirty, uint dynamicCount, uint dynamicMoved, uint forceStatic, uint dirtyCount)
        {
            Ensure();
            Write(_allocateSets[Slot(light)], new[]
            {
                light.PageTable!, light.Requests!, pool.FreeList, light.Counters!,
                light.StaticPageList!, light.DynamicPageList!, dynamics, light.ClearCommands!, dirty, fluxDirty,
                light.Marks!
            });
            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _allocate);
            var set = _allocateSets[Slot(light)];
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _allocateLayout, 0, 1, &set, 0, null);
            var push = new VSMAllocatePush
            {
                Orientation = new OpenTK.Mathematics.Vector4(light.Orientation, 0f),
                Right = new OpenTK.Mathematics.Vector4(light.Right, 0f),
                Up = new OpenTK.Mathematics.Vector4(light.Up, 0f),
                DynamicCount = dynamicCount,
                DynamicMoved = dynamicMoved,
                PageCount = VSMLimits.PagesPerLight,
                ForceStatic = forceStatic,
                DirtyCount = dirtyCount,
                PageBudget = light.FrameBudget
            };
            _vk.CmdPushConstants(cmd, _allocateLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(VSMAllocatePush), &push);
            _vk.CmdDispatch(cmd, 1, 1, 1);
        }

        public void Cull(CommandBuffer cmd, VSMDirectionalLight light, VSMPagePool pool, VulkanBuffer instances, uint instanceCount, bool dynamicPass, uint levelMin, uint levelMax, VulkanBuffer fluxRanges, uint rangeBase, uint useRanges, VulkanBuffer lodRanges)
        {
            Ensure();
            var cullSets = dynamicPass ? _cullDynamicSets : _cullStaticSets;
            Write(cullSets[Slot(light)], new[]
            {
                instances,
                light.Requests!,
                dynamicPass ? light.DynamicPageList! : light.StaticPageList!,
                light.Counters!,
                dynamicPass ? light.DynamicCommands! : light.StaticCommands!,
                dynamicPass ? light.DynamicRefs! : light.StaticRefs!,
                lodRanges,
                fluxRanges,
                dynamicPass ? light.DynamicLodCommands! : light.StaticLodCommands!,
                dynamicPass ? light.DynamicLodRefs! : light.StaticLodRefs!
            });
            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _cull);
            var set = cullSets[Slot(light)];
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _cullLayout, 0, 1, &set, 0, null);
            var push = new VSMCullPush
            {
                Right = new OpenTK.Mathematics.Vector4(light.Right, 0f),
                Up = new OpenTK.Mathematics.Vector4(light.Up, 0f),
                InstanceCount = instanceCount,
                DynamicPass = dynamicPass ? 1u : 0u,
                MaxCommands = VSMLimits.MaxCommands,
                LevelMin = levelMin,
                LevelMax = levelMax,
                RangeBase = rangeBase,
                UseRanges = useRanges
            };
            _vk.CmdPushConstants(cmd, _cullLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(VSMCullPush), &push);
            _vk.CmdDispatch(cmd, (instanceCount + 63u) / 64u, 1, 1);
        }

        public void FinalizePages(CommandBuffer cmd, VSMDirectionalLight light, VSMPagePool pool)
        {
            Ensure();
            Write(_finalizeSets[Slot(light)], new[] { light.PageTable!, light.StaticPageList!, light.DynamicPageList!, light.Counters! });
            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _finalize);
            var set = _finalizeSets[Slot(light)];
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _finalizeLayout, 0, 1, &set, 0, null);
            _vk.CmdDispatch(cmd, 1, 1, 1);
        }

        private void Write(DescriptorSet set, VulkanBuffer[] buffers)
        {
            ulong fp = (ulong)buffers.Length;
            for (int i = 0; i < buffers.Length; i++)
                fp = unchecked(fp * 1099511628211UL) ^ buffers[i].Buffer.Handle;
            if (_setFingerprints.TryGetValue(set.Handle, out ulong prev) && prev == fp)
                return;

            var infos = stackalloc DescriptorBufferInfo[buffers.Length];
            var writes = stackalloc WriteDescriptorSet[buffers.Length];
            for (int i = 0; i < buffers.Length; i++)
            {
                infos[i] = new DescriptorBufferInfo { Buffer = buffers[i].Buffer, Offset = 0, Range = Vk.WholeSize };
                writes[i] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = set,
                    DstBinding = (uint)i,
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.StorageBuffer,
                    PBufferInfo = &infos[i]
                };
            }
            _vk.UpdateDescriptorSets(_device, (uint)buffers.Length, writes, 0, null);
            _setFingerprints[set.Handle] = fp;
        }

        private DescriptorSetLayout Layout(uint bindings)
        {
            var items = stackalloc DescriptorSetLayoutBinding[(int)bindings];
            for (uint i = 0; i < bindings; i++)
            {
                items[i] = new DescriptorSetLayoutBinding
                {
                    Binding = i,
                    DescriptorType = DescriptorType.StorageBuffer,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.ComputeBit
                };
            }
            var info = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = bindings,
                PBindings = items
            };
            _vk.CreateDescriptorSetLayout(_device, &info, null, out var layout);
            return layout;
        }

        private void AllocMany(DescriptorSetLayout layout, DescriptorSet[] dst)
        {
            var layouts = stackalloc DescriptorSetLayout[dst.Length];
            for (int i = 0; i < dst.Length; i++)
                layouts[i] = layout;
            var info = new DescriptorSetAllocateInfo
            {
                SType = StructureType.DescriptorSetAllocateInfo,
                DescriptorPool = _pool,
                DescriptorSetCount = (uint)dst.Length,
                PSetLayouts = layouts
            };
            fixed (DescriptorSet* sets = dst)
                _vk.AllocateDescriptorSets(_device, &info, sets);
        }

        private PipelineLayout PipeLayout(DescriptorSetLayout set, uint pushBytes)
        {
            var sets = stackalloc DescriptorSetLayout[1] { set };
            var push = new PushConstantRange { StageFlags = ShaderStageFlags.ComputeBit, Offset = 0, Size = pushBytes };
            var info = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = sets,
                PushConstantRangeCount = pushBytes > 0 ? 1u : 0u,
                PPushConstantRanges = pushBytes > 0 ? &push : null
            };
            _vk.CreatePipelineLayout(_device, &info, null, out var layout);
            return layout;
        }

        private Pipeline ComputePipe(PipelineLayout layout, string spvName)
        {
            byte[] code = VulkanShaderCompiler.LoadShaderBytes(spvName);
            fixed (byte* p = code)
            {
                var moduleInfo = new ShaderModuleCreateInfo
                {
                    SType = StructureType.ShaderModuleCreateInfo,
                    CodeSize = (nuint)code.Length,
                    PCode = (uint*)p
                };
                _vk.CreateShaderModule(_device, &moduleInfo, null, out var module);
                var entry = Silk.NET.Core.Native.SilkMarshal.StringToPtr("main");
                var stage = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = ShaderStageFlags.ComputeBit,
                    Module = module,
                    PName = (byte*)entry
                };
                var info = new ComputePipelineCreateInfo
                {
                    SType = StructureType.ComputePipelineCreateInfo,
                    Stage = stage,
                    Layout = layout
                };
                Result created = _vk.CreateComputePipelines(_device, default, 1, &info, null, out var pipeline);
                if (created != Result.Success)
                    throw new InvalidOperationException(spvName + " (" + created + ")");
                _vk.DestroyShaderModule(_device, module, null);
                Silk.NET.Core.Native.SilkMarshal.Free(entry);
                return pipeline;
            }
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    public struct VSMAllocatePush
    {
        public OpenTK.Mathematics.Vector4 Orientation;
        public OpenTK.Mathematics.Vector4 Right;
        public OpenTK.Mathematics.Vector4 Up;
        public uint DynamicCount;
        public uint DynamicMoved;
        public uint PageCount;
        public uint ForceStatic;
        public uint DirtyCount;
        public uint PageBudget;
        public uint Pad2;
        public uint Pad3;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    public struct VSMCullPush
    {
        public OpenTK.Mathematics.Vector4 Right;
        public OpenTK.Mathematics.Vector4 Up;
        public uint InstanceCount;
        public uint DynamicPass;
        public uint MaxCommands;
        public uint LevelMin;
        public uint LevelMax;
        public uint RangeBase;
        public uint UseRanges;
    }
}
