using System;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Virtual3D.Core;
using Virtual3D.Vulkan;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Vulkan volumetric clouds: compute density bake, quarter-res raymarch,
    /// temporal accumulate, and HDR composite. Bruneton LUT lighting only.
    /// </summary>
    public sealed unsafe class VulkanCloudVolume : IDisposable
    {
        public const int DensityResolution = 128;
        public const int BlueNoiseSize = 64;

        private readonly VulkanRTContext _ctx;
        private readonly Sampler _sampler;

        public const int ShadowMapResolution = 1024;

        private DescriptorPool _pool;
        private DescriptorSetLayout _bakeLayout;
        private DescriptorSetLayout _raymarchLayout;
        private DescriptorSetLayout _temporalLayout;
        private DescriptorSetLayout _compositeLayout;
        private DescriptorSetLayout _shadowProjectLayout;
        private DescriptorSetLayout _shadowApplyLayout;
        private DescriptorSetLayout _godRaysOcclusionLayout;
        private DescriptorSetLayout _godRaysRadialLayout;
        private DescriptorSetLayout _godRaysCompositeLayout;
        private PipelineLayout _bakePipeLayout;
        private PipelineLayout _raymarchPipeLayout;
        private PipelineLayout _temporalPipeLayout;
        private PipelineLayout _compositePipeLayout;
        private PipelineLayout _shadowProjectPipeLayout;
        private PipelineLayout _shadowApplyPipeLayout;
        private PipelineLayout _godRaysOcclusionPipeLayout;
        private PipelineLayout _godRaysRadialPipeLayout;
        private PipelineLayout _godRaysCompositePipeLayout;
        private Pipeline _bakePipeline;
        private Pipeline _raymarchPipeline;
        private Pipeline _temporalPipeline;
        private Pipeline _compositePipeline;
        private Pipeline _shadowProjectPipeline;
        private Pipeline _shadowApplyPipeline;
        private Pipeline _godRaysOcclusionPipeline;
        private Pipeline _godRaysRadialPipeline;
        private Pipeline _godRaysCompositePipeline;

        private DescriptorSet _bakeSet;
        private DescriptorSet _shadowProjectSet;
        private readonly DescriptorSet[] _raymarchSets = new DescriptorSet[2];
        private readonly DescriptorSet[] _temporalSets = new DescriptorSet[2];
        private readonly DescriptorSet[] _compositeSets = new DescriptorSet[2];
        private readonly DescriptorSet[] _shadowApplySets = new DescriptorSet[2];
        private readonly DescriptorSet[] _godRaysOcclusionSets = new DescriptorSet[2];
        private readonly DescriptorSet[] _godRaysRadialSets = new DescriptorSet[2];
        private readonly DescriptorSet[] _godRaysCompositeSets = new DescriptorSet[2];
        private int _frameSlot;

        private Image _densityImage;
        private DeviceMemory _densityMemory;
        private ImageView _densityView;
        private ImageLayout _densityLayout = ImageLayout.Undefined;

        private Image _blueNoiseImage;
        private DeviceMemory _blueNoiseMemory;
        private ImageView _blueNoiseView;

        private Image _quarterCurrent;
        private DeviceMemory _quarterCurrentMemory;
        private ImageView _quarterCurrentView;
        private Image _quarterDepth;
        private DeviceMemory _quarterDepthMemory;
        private ImageView _quarterDepthView;
        private Image _quarterAccum;
        private DeviceMemory _quarterAccumMemory;
        private ImageView _quarterAccumView;
        private Image _quarterHistory;
        private DeviceMemory _quarterHistoryMemory;
        private ImageView _quarterHistoryView;

        private Image _shadowMap;
        private DeviceMemory _shadowMapMemory;
        private ImageView _shadowMapView;
        private ImageLayout _shadowMapLayout = ImageLayout.Undefined;
        private bool _shadowReady;

        private Image _godrayOcclusion;
        private DeviceMemory _godrayOcclusionMemory;
        private ImageView _godrayOcclusionView;
        private Image _godrayShafts;
        private DeviceMemory _godrayShaftsMemory;
        private ImageView _godrayShaftsView;

        private int _fullW, _fullH, _quarterW, _quarterH;
        private int _lastBakeRevision = int.MinValue;
        private int _lastTemporalRevision = int.MinValue;
        private const int DensityShaderVersion = 5;
        private int _appliedDensityShaderVersion = -1;
        private bool _historyValid;
        private bool _pipelinesReady;
        private bool _densityReady;
        private Matrix4 _prevViewProj = Matrix4.Identity;
        private int _frameCounter;

        [StructLayout(LayoutKind.Sequential)]
        private struct BakePush
        {
            public Vector3 Center;
            public float Coverage;
            public Vector3 HalfExtents;
            public float DensityScale;
            public uint Seed;
            public float Pad0, Pad1, Pad2;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RaymarchPush
        {
            public Matrix4 InvView;
            public Matrix4 InvProj;
            public Vector3 CamPos;
            public float Near;
            public Vector3 Center;
            public float Far;
            public Vector3 HalfExtents;
            public float Absorption;
            public Vector3 SunDir;
            public float Scattering;
            public Vector3 WindOffset;
            public float PhaseG;
            public Vector2 Resolution;
            public float DensityScale;
            public float MaxSteps;
            public Vector3 MoonDir;
            public float NightFactor;
            public Vector3 MoonRadiance;
            public float SunIntensity;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TemporalPush
        {
            public Matrix4 InvView;
            public Matrix4 InvProj;
            public Matrix4 PrevViewProj;
            public Vector3 CamPos;
            public float HistoryWeight;
            public Vector2 QuarterResolution;
            public int ResetHistory;
            public float Pad0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ShadowProjectPush
        {
            public Vector3 Center;
            public float Absorption;
            public Vector3 HalfExtents;
            public float DensityScale;
            public Vector3 SunDir;
            public float Scattering;
            public Vector3 WindOffset;
            public float Pad0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ShadowApplyPush
        {
            public Matrix4 InvView;
            public Matrix4 InvProj;
            public Vector3 CamPos;
            public float Near;
            public Vector3 Center;
            public float Far;
            public Vector3 HalfExtents;
            public float Strength;
            public Vector3 SunDir;
            public float DensityScale;
            public Vector3 WindOffset;
            public float Absorption;
            public float Scattering;
            public float Pad0, Pad1, Pad2;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GodRaysOcclusionPush
        {
            public Vector2 SunUv;
            public float Near;
            public float Far;
            public float SunRadius;
            public float Aspect;
            public float Pad0;
            public float Pad1;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GodRaysRadialPush
        {
            public Vector2 SunUv;
            public float Density;
            public float Weight;
            public float Decay;
            public float Exposure;
            public float Intensity;
            public float Pad0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GodRaysCompositePush
        {
            public Vector3 SunColor;
            public float Near;
            public float Far;
            public float Aspect;
            public Vector2 SunUv;
        }

        public VulkanCloudVolume(VulkanRTContext ctx, Sampler sampler)
        {
            _ctx = ctx;
            _sampler = sampler;
            InitPipelines();
            CreateBlueNoise();
            CreateDensityVolume();
        }

        public bool PipelinesReady => _pipelinesReady;

        /// <summary>Projected cloud→ground transmittance cookie (R16F), ready after RecordShadowProject.</summary>
        public bool CloudShadowReady => _shadowReady && _shadowMapView.Handle != 0;
        public ImageView CloudShadowMapView => _shadowMapView;

        /// <summary>Temporally accumulated quarter-res cloud color+opacity (after raymarch).</summary>
        public ImageView CloudAccumView => _quarterAccumView;
        public bool CloudAccumReady => _historyValid && _quarterAccumView.Handle != 0;

        private void InitPipelines()
        {
            try
            {
                // Bake: storage 3D
                var bakeBind = new DescriptorSetLayoutBinding
                {
                    Binding = 0,
                    DescriptorType = DescriptorType.StorageImage,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.ComputeBit
                };
                _bakeLayout = CreateSetLayout(&bakeBind, 1);
                _bakePipeLayout = CreatePipeLayout(_bakeLayout, (uint)sizeof(BakePush));
                _bakePipeline = CreateCompute("cloud_density_bake.comp.spv", _bakePipeLayout);

                // Raymarch: 5 sampled + 2 storage
                var rmBinds = stackalloc DescriptorSetLayoutBinding[7];
                for (int i = 0; i < 5; i++)
                {
                    rmBinds[i] = new DescriptorSetLayoutBinding
                    {
                        Binding = (uint)i,
                        DescriptorType = DescriptorType.CombinedImageSampler,
                        DescriptorCount = 1,
                        StageFlags = ShaderStageFlags.ComputeBit
                    };
                }
                rmBinds[5] = new DescriptorSetLayoutBinding
                {
                    Binding = 5,
                    DescriptorType = DescriptorType.StorageImage,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.ComputeBit
                };
                rmBinds[6] = new DescriptorSetLayoutBinding
                {
                    Binding = 6,
                    DescriptorType = DescriptorType.StorageImage,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.ComputeBit
                };
                _raymarchLayout = CreateSetLayout(rmBinds, 7);
                _raymarchPipeLayout = CreatePipeLayout(_raymarchLayout, (uint)sizeof(RaymarchPush));
                _raymarchPipeline = CreateCompute("cloud_raymarch.comp.spv", _raymarchPipeLayout);

                // Temporal: 3 sampled + 1 storage
                var tBinds = stackalloc DescriptorSetLayoutBinding[4];
                for (int i = 0; i < 3; i++)
                {
                    tBinds[i] = new DescriptorSetLayoutBinding
                    {
                        Binding = (uint)i,
                        DescriptorType = DescriptorType.CombinedImageSampler,
                        DescriptorCount = 1,
                        StageFlags = ShaderStageFlags.ComputeBit
                    };
                }
                tBinds[3] = new DescriptorSetLayoutBinding
                {
                    Binding = 3,
                    DescriptorType = DescriptorType.StorageImage,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.ComputeBit
                };
                _temporalLayout = CreateSetLayout(tBinds, 4);
                _temporalPipeLayout = CreatePipeLayout(_temporalLayout, (uint)sizeof(TemporalPush));
                _temporalPipeline = CreateCompute("cloud_temporal.comp.spv", _temporalPipeLayout);

                // Composite: storage HDR + sampled cloud
                var cBinds = stackalloc DescriptorSetLayoutBinding[2];
                cBinds[0] = new DescriptorSetLayoutBinding
                {
                    Binding = 0,
                    DescriptorType = DescriptorType.StorageImage,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.ComputeBit
                };
                cBinds[1] = new DescriptorSetLayoutBinding
                {
                    Binding = 1,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.ComputeBit
                };
                _compositeLayout = CreateSetLayout(cBinds, 2);
                _compositePipeLayout = CreatePipeLayout(_compositeLayout, 0);
                _compositePipeline = CreateCompute("cloud_composite.comp.spv", _compositePipeLayout);

                // Shadow project: density sample + storage shadow map
                var spBinds = stackalloc DescriptorSetLayoutBinding[2];
                spBinds[0] = new DescriptorSetLayoutBinding
                {
                    Binding = 0,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.ComputeBit
                };
                spBinds[1] = new DescriptorSetLayoutBinding
                {
                    Binding = 1,
                    DescriptorType = DescriptorType.StorageImage,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.ComputeBit
                };
                _shadowProjectLayout = CreateSetLayout(spBinds, 2);
                _shadowProjectPipeLayout = CreatePipeLayout(_shadowProjectLayout, (uint)sizeof(ShadowProjectPush));
                _shadowProjectPipeline = CreateCompute("cloud_shadow_project.comp.spv", _shadowProjectPipeLayout);

                // Shadow apply: HDR storage + depth + shadow map
                var saBinds = stackalloc DescriptorSetLayoutBinding[3];
                saBinds[0] = new DescriptorSetLayoutBinding
                {
                    Binding = 0,
                    DescriptorType = DescriptorType.StorageImage,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.ComputeBit
                };
                saBinds[1] = new DescriptorSetLayoutBinding
                {
                    Binding = 1,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.ComputeBit
                };
                saBinds[2] = new DescriptorSetLayoutBinding
                {
                    Binding = 2,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.ComputeBit
                };
                _shadowApplyLayout = CreateSetLayout(saBinds, 3);
                _shadowApplyPipeLayout = CreatePipeLayout(_shadowApplyLayout, (uint)sizeof(ShadowApplyPush));
                _shadowApplyPipeline = CreateCompute("cloud_shadow_apply.comp.spv", _shadowApplyPipeLayout);

                // God ray pipelines disabled — keep fields/Dispose paths for callers.
                CreatePool();
                _bakeSet = AllocSet(_bakeLayout);
                _shadowProjectSet = AllocSet(_shadowProjectLayout);
                for (int i = 0; i < 2; i++)
                {
                    _raymarchSets[i] = AllocSet(_raymarchLayout);
                    _temporalSets[i] = AllocSet(_temporalLayout);
                    _compositeSets[i] = AllocSet(_compositeLayout);
                    _shadowApplySets[i] = AllocSet(_shadowApplyLayout);
                }
                CreateShadowMap();
                _pipelinesReady = true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Clouds] Pipeline init failed: {ex.Message}");
                _pipelinesReady = false;
            }
        }

        private DescriptorSetLayout CreateSetLayout(DescriptorSetLayoutBinding* binds, uint count)
        {
            var info = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = count,
                PBindings = binds
            };
            _ctx.Vk.CreateDescriptorSetLayout(_ctx.Device, &info, null, out var layout);
            return layout;
        }

        private PipelineLayout CreatePipeLayout(DescriptorSetLayout setLayout, uint pushBytes)
        {
            var dsl = setLayout;
            var info = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = &dsl
            };
            PushConstantRange range = default;
            if (pushBytes > 0)
            {
                range = new PushConstantRange
                {
                    StageFlags = ShaderStageFlags.ComputeBit,
                    Offset = 0,
                    Size = pushBytes
                };
                info.PushConstantRangeCount = 1;
                info.PPushConstantRanges = &range;
            }
            _ctx.Vk.CreatePipelineLayout(_ctx.Device, &info, null, out var pl);
            return pl;
        }

        private Pipeline CreateCompute(string shaderName, PipelineLayout layout)
        {
            byte[] code = VulkanShaderCompiler.LoadShaderBytes(shaderName);
            fixed (byte* pCode = code)
            {
                var modInfo = new ShaderModuleCreateInfo
                {
                    SType = StructureType.ShaderModuleCreateInfo,
                    CodeSize = (nuint)code.Length,
                    PCode = (uint*)pCode
                };
                _ctx.Vk.CreateShaderModule(_ctx.Device, &modInfo, null, out var module);
                byte* namePtr = (byte*)SilkMarshal.StringToPtr("main");
                var stage = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = ShaderStageFlags.ComputeBit,
                    Module = module,
                    PName = namePtr
                };
                var pipeInfo = new ComputePipelineCreateInfo
                {
                    SType = StructureType.ComputePipelineCreateInfo,
                    Stage = stage,
                    Layout = layout
                };
                _ctx.Vk.CreateComputePipelines(_ctx.Device, default, 1, &pipeInfo, null, out var pipeline);
                _ctx.Vk.DestroyShaderModule(_ctx.Device, module, null);
                SilkMarshal.Free((nint)namePtr);
                return pipeline;
            }
        }

        private void CreatePool()
        {
            var sizes = stackalloc DescriptorPoolSize[2];
            sizes[0] = new DescriptorPoolSize { Type = DescriptorType.StorageImage, DescriptorCount = 48 };
            sizes[1] = new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = 128 };
            var info = new DescriptorPoolCreateInfo
            {
                SType = StructureType.DescriptorPoolCreateInfo,
                MaxSets = 40,
                PoolSizeCount = 2,
                PPoolSizes = sizes
            };
            _ctx.Vk.CreateDescriptorPool(_ctx.Device, &info, null, out _pool);
        }

        private DescriptorSet AllocSet(DescriptorSetLayout layout)
        {
            var dsl = layout;
            var alloc = new DescriptorSetAllocateInfo
            {
                SType = StructureType.DescriptorSetAllocateInfo,
                DescriptorPool = _pool,
                DescriptorSetCount = 1,
                PSetLayouts = &dsl
            };
            var res = _ctx.Vk.AllocateDescriptorSets(_ctx.Device, &alloc, out var set);
            if (res != Result.Success)
                throw new InvalidOperationException("VulkanCloudVolume: descriptor alloc failed.");
            return set;
        }

        private void CreateDensityVolume()
        {
            DestroyImage(ref _densityView, ref _densityImage, ref _densityMemory);
            uint res = DensityResolution;
            CreateImage3D(res, res, res, Format.R16Sfloat,
                ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit,
                out _densityImage, out _densityMemory, out _densityView);
            _densityLayout = ImageLayout.Undefined;
            _densityReady = false;
            _lastBakeRevision = int.MinValue;
        }

        private void CreateShadowMap()
        {
            DestroyImage(ref _shadowMapView, ref _shadowMap, ref _shadowMapMemory);
            uint res = ShadowMapResolution;
            CreateImage2D(res, res, Format.R16Sfloat,
                ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit,
                out _shadowMap, out _shadowMapMemory, out _shadowMapView);
            _shadowMapLayout = ImageLayout.Undefined;
            _shadowReady = false;
            OneShot(cmd =>
            {
                Transition(cmd, _shadowMap, ImageLayout.Undefined, ImageLayout.ShaderReadOnlyOptimal);
                _shadowMapLayout = ImageLayout.ShaderReadOnlyOptimal;
            });
        }

        private void CreateBlueNoise()
        {
            byte[] data = new byte[BlueNoiseSize * BlueNoiseSize];
            // Interleaved-gradient + spatialize for a tiled jitter texture
            for (int y = 0; y < BlueNoiseSize; y++)
            {
                for (int x = 0; x < BlueNoiseSize; x++)
                {
                    float v = Fract(52.9829189f * Fract(0.06711056f * x + 0.00583715f * y));
                    // Extra hash mix for less structured look
                    uint h = (uint)(x * 374761393 + y * 668265263 + 1013904223);
                    h = (h ^ (h >> 13)) * 1274126177;
                    float h01 = (h & 0xFFFF) / 65535f;
                    v = Fract(v + h01 * 0.37f);
                    data[y * BlueNoiseSize + x] = (byte)(v * 255f);
                }
            }

            CreateImage2D((uint)BlueNoiseSize, (uint)BlueNoiseSize, Format.R8Unorm,
                ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit,
                out _blueNoiseImage, out _blueNoiseMemory, out _blueNoiseView);

            UploadR8(_blueNoiseImage, (uint)BlueNoiseSize, (uint)BlueNoiseSize, data);
        }

        private static float Fract(float x) => x - MathF.Floor(x);

        public void EnsureTargets(int fullW, int fullH)
        {
            fullW = Math.Max(1, fullW);
            fullH = Math.Max(1, fullH);
            // Half-res march (was quarter) — sharper edges, less sparse flicker.
            int qw = Math.Max(1, (fullW + 1) / 2);
            int qh = Math.Max(1, (fullH + 1) / 2);
            if (_fullW == fullW && _fullH == fullH && _quarterW == qw && _quarterCurrent.Handle != 0)
                return;

            _fullW = fullW;
            _fullH = fullH;
            _quarterW = qw;
            _quarterH = qh;

            DestroyImage(ref _quarterCurrentView, ref _quarterCurrent, ref _quarterCurrentMemory);
            DestroyImage(ref _quarterDepthView, ref _quarterDepth, ref _quarterDepthMemory);
            DestroyImage(ref _quarterAccumView, ref _quarterAccum, ref _quarterAccumMemory);
            DestroyImage(ref _quarterHistoryView, ref _quarterHistory, ref _quarterHistoryMemory);
            DestroyImage(ref _godrayOcclusionView, ref _godrayOcclusion, ref _godrayOcclusionMemory);
            DestroyImage(ref _godrayShaftsView, ref _godrayShafts, ref _godrayShaftsMemory);

            var usage = ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit;
            // Accum/history need TRANSFER for the post-temporal copy (accum → history).
            var historyUsage = usage | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit;
            CreateImage2D((uint)qw, (uint)qh, Format.R16G16B16A16Sfloat, usage,
                out _quarterCurrent, out _quarterCurrentMemory, out _quarterCurrentView);
            CreateImage2D((uint)qw, (uint)qh, Format.R16Sfloat, usage,
                out _quarterDepth, out _quarterDepthMemory, out _quarterDepthView);
            CreateImage2D((uint)qw, (uint)qh, Format.R16G16B16A16Sfloat, historyUsage,
                out _quarterAccum, out _quarterAccumMemory, out _quarterAccumView);
            CreateImage2D((uint)qw, (uint)qh, Format.R16G16B16A16Sfloat, historyUsage,
                out _quarterHistory, out _quarterHistoryMemory, out _quarterHistoryView);
            // God ray targets not allocated (pipelines disabled).

            OneShot(cmd =>
            {
                Transition(cmd, _quarterCurrent, ImageLayout.Undefined, ImageLayout.General);
                Transition(cmd, _quarterDepth, ImageLayout.Undefined, ImageLayout.General);
                Transition(cmd, _quarterAccum, ImageLayout.Undefined, ImageLayout.General);
                Transition(cmd, _quarterHistory, ImageLayout.Undefined, ImageLayout.ShaderReadOnlyOptimal);
            });

            _historyValid = false;
            Console.WriteLine($"[Clouds] Targets {_fullW}x{_fullH} (cloud res {_quarterW}x{_quarterH}).");
        }

        public void EnsureDensityBaked(CommandBuffer cmd)
        {
            if (!_pipelinesReady) return;
            if (_densityReady
                && _lastBakeRevision == CloudSettings.BakeRevision
                && _appliedDensityShaderVersion == DensityShaderVersion)
                return;

            var push = new BakePush
            {
                Center = CloudSettings.Center,
                Coverage = CloudSettings.Coverage,
                HalfExtents = CloudSettings.HalfExtents,
                DensityScale = CloudSettings.DensityScale,
                Seed = unchecked((uint)CloudSettings.Seed)
            };

            var set = _bakeSet;
            var img = new DescriptorImageInfo
            {
                ImageView = _densityView,
                ImageLayout = ImageLayout.General
            };
            var write = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageImage,
                PImageInfo = &img
            };
            _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 1, &write, 0, null);

            Transition(cmd, _densityImage, _densityLayout, ImageLayout.General);
            _densityLayout = ImageLayout.General;
            var ds = set;
            _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _bakePipeline);
            _ctx.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _bakePipeLayout, 0, 1, &ds, 0, null);
            _ctx.Vk.CmdPushConstants(cmd, _bakePipeLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(BakePush), &push);
            uint g = (DensityResolution + 7u) / 8u;
            uint gz = (DensityResolution + 3u) / 4u;
            _ctx.Vk.CmdDispatch(cmd, g, g, gz);
            Transition(cmd, _densityImage, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal);
            _densityLayout = ImageLayout.ShaderReadOnlyOptimal;

            _densityReady = true;
            _lastBakeRevision = CloudSettings.BakeRevision;
            _appliedDensityShaderVersion = DensityShaderVersion;
            _historyValid = false;
            _shadowReady = false;
            Console.WriteLine($"[Clouds] Density volume baked (seed={CloudSettings.Seed}, rev={CloudSettings.BakeRevision}).");
        }

        /// <summary>
        /// Project density → 2D cloud shadow map (call after density bake, before deferred).
        /// </summary>
        public void RecordShadowProject(CommandBuffer cmd, Vector3 sunDir)
        {
            if (!_pipelinesReady || !_densityReady || _shadowMap.Handle == 0)
                return;

            Transition(cmd, _shadowMap, _shadowMapLayout, ImageLayout.General);
            _shadowMapLayout = ImageLayout.General;

            var imgs = stackalloc DescriptorImageInfo[2];
            imgs[0] = Sampled(_densityView, ImageLayout.ShaderReadOnlyOptimal);
            imgs[1] = new DescriptorImageInfo { ImageView = _shadowMapView, ImageLayout = ImageLayout.General };

            var writes = stackalloc WriteDescriptorSet[2];
            writes[0] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _shadowProjectSet,
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &imgs[0]
            };
            writes[1] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _shadowProjectSet,
                DstBinding = 1,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageImage,
                PImageInfo = &imgs[1]
            };
            _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 2, writes, 0, null);

            var push = new ShadowProjectPush
            {
                Center = CloudSettings.Center,
                Absorption = Math.Max(CloudSettings.Absorption, 0.001f),
                HalfExtents = CloudSettings.HalfExtents,
                DensityScale = Math.Max(CloudSettings.DensityScale, 0.02f),
                SunDir = sunDir.LengthSquared > 1e-8f ? Vector3.Normalize(sunDir) : new Vector3(0, 1, 0),
                Scattering = Math.Max(CloudSettings.Scattering, 0.05f),
                WindOffset = CloudSettings.WindOffset
            };

            var ds = _shadowProjectSet;
            _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _shadowProjectPipeline);
            _ctx.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _shadowProjectPipeLayout, 0, 1, &ds, 0, null);
            _ctx.Vk.CmdPushConstants(cmd, _shadowProjectPipeLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(ShadowProjectPush), &push);
            uint g = ((uint)ShadowMapResolution + 7u) / 8u;
            _ctx.Vk.CmdDispatch(cmd, g, g, 1);

            Transition(cmd, _shadowMap, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal);
            _shadowMapLayout = ImageLayout.ShaderReadOnlyOptimal;
            _shadowReady = true;
        }

        /// <summary>Darken HDR under cloud shadows (post-deferred, uses linear depth).</summary>
        public void RecordShadowApply(
            CommandBuffer cmd,
            Image hdrImage,
            ImageView hdrView,
            ImageView linearDepthView,
            Matrix4 invView,
            Matrix4 invProj,
            Vector3 camPos,
            float nearPlane,
            float farPlane,
            Vector3 sunDir,
            float dayFactor)
        {
            if (!_pipelinesReady || !_densityReady || CloudSettings.ShadowStrength < 1e-3f)
                return;
            if (_fullW <= 0 || _fullH <= 0)
                return;

            // Deferred wrote HDR via color attachments — must drain before compute RMW.
            BarrierHdrAfterShading(cmd, hdrImage);

            var set = _shadowApplySets[_frameSlot];
            var imgs = stackalloc DescriptorImageInfo[3];
            imgs[0] = new DescriptorImageInfo { ImageView = hdrView, ImageLayout = ImageLayout.General };
            imgs[1] = Sampled(linearDepthView, ImageLayout.General);
            imgs[2] = Sampled(_densityView, ImageLayout.ShaderReadOnlyOptimal);

            var writes = stackalloc WriteDescriptorSet[3];
            writes[0] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageImage,
                PImageInfo = &imgs[0]
            };
            writes[1] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = 1,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &imgs[1]
            };
            writes[2] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = 2,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &imgs[2]
            };
            _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 3, writes, 0, null);

            var push = new ShadowApplyPush
            {
                InvView = invView,
                InvProj = invProj,
                CamPos = camPos,
                Near = nearPlane,
                Center = CloudSettings.Center,
                Far = farPlane,
                HalfExtents = CloudSettings.HalfExtents,
                Strength = Math.Max(Math.Clamp(CloudSettings.ShadowStrength, 0f, 1f), 0.85f)
                           * Math.Clamp(dayFactor, 0f, 1f),
                SunDir = sunDir.LengthSquared > 1e-8f ? Vector3.Normalize(sunDir) : new Vector3(0, 1, 0),
                DensityScale = Math.Max(CloudSettings.DensityScale, 0.04f),
                WindOffset = CloudSettings.WindOffset,
                Absorption = Math.Max(CloudSettings.Absorption, 0.004f),
                Scattering = Math.Max(CloudSettings.Scattering, 0.15f)
            };

            var ds = set;
            _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _shadowApplyPipeline);
            _ctx.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _shadowApplyPipeLayout, 0, 1, &ds, 0, null);
            _ctx.Vk.CmdPushConstants(cmd, _shadowApplyPipeLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(ShadowApplyPush), &push);
            _ctx.Vk.CmdDispatch(cmd, ((uint)_fullW + 7) / 8, ((uint)_fullH + 7) / 8, 1);

            // Make sure bloom / later passes see the darkened HDR.
            BarrierHdrAfterCompute(cmd, hdrImage);
        }

        /// <summary>
        /// Fragment/color-attachment writes → compute storage RMW on the HDR target.
        /// </summary>
        private void BarrierHdrAfterShading(CommandBuffer cmd, Image hdrImage)
        {
            var barrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.General,
                Image = hdrImage,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                SrcAccessMask = AccessFlags.ColorAttachmentWriteBit | AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit
            };
            _ctx.Vk.CmdPipelineBarrier(cmd,
                PipelineStageFlags.ColorAttachmentOutputBit | PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit,
                PipelineStageFlags.ComputeShaderBit,
                0, 0, null, 0, null, 1, &barrier);
        }

        private void BarrierHdrAfterCompute(CommandBuffer cmd, Image hdrImage)
        {
            var barrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.General,
                Image = hdrImage,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentReadBit
            };
            _ctx.Vk.CmdPipelineBarrier(cmd,
                PipelineStageFlags.ComputeShaderBit,
                PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ColorAttachmentOutputBit,
                0, 0, null, 0, null, 1, &barrier);
        }

        /// <summary>
        /// GPU Gems 3 volumetric light scattering: occlusion mask → radial blur → additive composite.
        /// </summary>
        public void RecordGodRays(
            CommandBuffer cmd,
            Image hdrImage,
            ImageView hdrView,
            ImageView linearDepthView,
            Vector2 sunUv,
            Vector3 sunColor,
            float dayFactor,
            float nearPlane,
            float farPlane)
        {
            return;
        }

        /// <summary>
        /// Record quarter-res raymarch + temporal. Call after deferred lighting, before skybox.
        /// </summary>
        public void RecordRaymarchAndTemporal(
            CommandBuffer cmd,
            Matrix4 viewProj,
            Matrix4 invView,
            Matrix4 invProj,
            Vector3 camPos,
            float nearPlane,
            float farPlane,
            ImageView linearDepthView,
            ImageView transmittanceView,
            ImageView multiScatterView,
            Vector3 sunDir,
            float sunIntensity,
            Vector3 moonDir,
            float moonIntensity,
            Vector3 moonTint,
            float nightFactor,
            float historyWeight,
            bool forceResetHistory)
        {
            if (!_pipelinesReady || !_densityReady || _quarterCurrent.Handle == 0)
                return;

            bool resetHistory = forceResetHistory || !_historyValid || _lastTemporalRevision != CloudSettings.TemporalRevision;
            _lastTemporalRevision = CloudSettings.TemporalRevision;
            _frameCounter++;
            _frameSlot = (_frameSlot + 1) & 1;

            // --- Raymarch ---
            Transition(cmd, _quarterCurrent, ImageLayout.Undefined, ImageLayout.General);
            Transition(cmd, _quarterDepth, ImageLayout.Undefined, ImageLayout.General);

            var rmSet = _raymarchSets[_frameSlot];
            var rmImgs = stackalloc DescriptorImageInfo[7];
            rmImgs[0] = Sampled(_densityView, ImageLayout.ShaderReadOnlyOptimal);
            rmImgs[1] = Sampled(_blueNoiseView, ImageLayout.ShaderReadOnlyOptimal);
            rmImgs[2] = Sampled(linearDepthView, ImageLayout.General);
            rmImgs[3] = Sampled(transmittanceView, ImageLayout.ShaderReadOnlyOptimal);
            rmImgs[4] = Sampled(multiScatterView, ImageLayout.ShaderReadOnlyOptimal);
            rmImgs[5] = new DescriptorImageInfo { ImageView = _quarterCurrentView, ImageLayout = ImageLayout.General };
            rmImgs[6] = new DescriptorImageInfo { ImageView = _quarterDepthView, ImageLayout = ImageLayout.General };

            var rmWrites = stackalloc WriteDescriptorSet[7];
            for (int i = 0; i < 5; i++)
            {
                rmWrites[i] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = rmSet,
                    DstBinding = (uint)i,
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    PImageInfo = &rmImgs[i]
                };
            }
            rmWrites[5] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = rmSet,
                DstBinding = 5,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageImage,
                PImageInfo = &rmImgs[5]
            };
            rmWrites[6] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = rmSet,
                DstBinding = 6,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageImage,
                PImageInfo = &rmImgs[6]
            };
            _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 7, rmWrites, 0, null);

            var rmPush = new RaymarchPush
            {
                InvView = invView,
                InvProj = invProj,
                CamPos = camPos,
                Near = nearPlane,
                Center = CloudSettings.Center,
                Far = farPlane,
                HalfExtents = CloudSettings.HalfExtents,
                Absorption = CloudSettings.Absorption,
                SunDir = sunDir.LengthSquared > 1e-8f ? Vector3.Normalize(sunDir) : new Vector3(0, 1, 0),
                Scattering = CloudSettings.Scattering,
                WindOffset = CloudSettings.WindOffset,
                PhaseG = CloudSettings.PhaseG,
                Resolution = new Vector2(_quarterW, _quarterH),
                DensityScale = CloudSettings.DensityScale,
                MaxSteps = CloudSettings.EffectiveMaxSteps(),
                MoonDir = moonDir.LengthSquared > 1e-8f ? Vector3.Normalize(moonDir) : new Vector3(0, 1, 0),
                NightFactor = Math.Clamp(nightFactor, 0f, 1f),
                MoonRadiance = moonTint * Math.Max(moonIntensity, 0f),
                SunIntensity = Math.Max(sunIntensity, 0.05f)
            };

            var ds = rmSet;
            _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _raymarchPipeline);
            _ctx.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _raymarchPipeLayout, 0, 1, &ds, 0, null);
            _ctx.Vk.CmdPushConstants(cmd, _raymarchPipeLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(RaymarchPush), &rmPush);
            _ctx.Vk.CmdDispatch(cmd, ((uint)_quarterW + 7) / 8, ((uint)_quarterH + 7) / 8, 1);

            // Make current readable for temporal
            Transition(cmd, _quarterCurrent, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal);
            Transition(cmd, _quarterDepth, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal);
            Transition(cmd, _quarterAccum, ImageLayout.Undefined, ImageLayout.General);

            // --- Temporal ---
            var tSet = _temporalSets[_frameSlot];
            var tImgs = stackalloc DescriptorImageInfo[4];
            tImgs[0] = Sampled(_quarterCurrentView, ImageLayout.ShaderReadOnlyOptimal);
            tImgs[1] = Sampled(_quarterHistoryView, ImageLayout.ShaderReadOnlyOptimal);
            tImgs[2] = Sampled(_quarterDepthView, ImageLayout.ShaderReadOnlyOptimal);
            tImgs[3] = new DescriptorImageInfo { ImageView = _quarterAccumView, ImageLayout = ImageLayout.General };

            var tWrites = stackalloc WriteDescriptorSet[4];
            for (int i = 0; i < 3; i++)
            {
                tWrites[i] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = tSet,
                    DstBinding = (uint)i,
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    PImageInfo = &tImgs[i]
                };
            }
            tWrites[3] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = tSet,
                DstBinding = 3,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageImage,
                PImageInfo = &tImgs[3]
            };
            _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 4, tWrites, 0, null);

            var tPush = new TemporalPush
            {
                InvView = invView,
                InvProj = invProj,
                PrevViewProj = _prevViewProj,
                CamPos = camPos,
                HistoryWeight = Math.Clamp(historyWeight, 0f, 0.98f),
                QuarterResolution = new Vector2(_quarterW, _quarterH),
                ResetHistory = resetHistory ? 1 : 0
            };

            ds = tSet;
            _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _temporalPipeline);
            _ctx.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _temporalPipeLayout, 0, 1, &ds, 0, null);
            _ctx.Vk.CmdPushConstants(cmd, _temporalPipeLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(TemporalPush), &tPush);
            _ctx.Vk.CmdDispatch(cmd, ((uint)_quarterW + 7) / 8, ((uint)_quarterH + 7) / 8, 1);

            // Copy accum → history for next frame (via layout transition + blit-like image copy)
            Transition(cmd, _quarterAccum, ImageLayout.General, ImageLayout.TransferSrcOptimal);
            Transition(cmd, _quarterHistory, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferDstOptimal);
            var region = new ImageCopy
            {
                SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                Extent = new Extent3D((uint)_quarterW, (uint)_quarterH, 1)
            };
            _ctx.Vk.CmdCopyImage(cmd, _quarterAccum, ImageLayout.TransferSrcOptimal,
                _quarterHistory, ImageLayout.TransferDstOptimal, 1, &region);
            Transition(cmd, _quarterAccum, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal);
            Transition(cmd, _quarterHistory, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);

            _prevViewProj = viewProj;
            _historyValid = true;
        }

        /// <summary>Composite temporally accumulated clouds over HDR color (after skybox).</summary>
        public void RecordComposite(CommandBuffer cmd, Image hdrImage, ImageView hdrView)
        {
            if (!_pipelinesReady || !_historyValid || _quarterAccum.Handle == 0)
                return;

            // Ensure HDR is GENERAL for storage read/write
            Transition(cmd, hdrImage, ImageLayout.General, ImageLayout.General);

            var set = _compositeSets[_frameSlot];
            var imgs = stackalloc DescriptorImageInfo[2];
            imgs[0] = new DescriptorImageInfo { ImageView = hdrView, ImageLayout = ImageLayout.General };
            imgs[1] = Sampled(_quarterAccumView, ImageLayout.ShaderReadOnlyOptimal);

            var writes = stackalloc WriteDescriptorSet[2];
            writes[0] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageImage,
                PImageInfo = &imgs[0]
            };
            writes[1] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = 1,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &imgs[1]
            };
            _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 2, writes, 0, null);

            var ds = set;
            _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _compositePipeline);
            _ctx.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _compositePipeLayout, 0, 1, &ds, 0, null);
            _ctx.Vk.CmdDispatch(cmd, ((uint)_fullW + 7) / 8, ((uint)_fullH + 7) / 8, 1);

            // Memory barrier so tonemap can read HDR
            var barrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.General,
                Image = hdrImage,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ColorAttachmentReadBit
            };
            _ctx.Vk.CmdPipelineBarrier(cmd,
                PipelineStageFlags.ComputeShaderBit,
                PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ColorAttachmentOutputBit,
                0, 0, null, 0, null, 1, &barrier);
        }

        private DescriptorImageInfo Sampled(ImageView view, ImageLayout layout) =>
            new DescriptorImageInfo { Sampler = _sampler, ImageView = view, ImageLayout = layout };

        private void CreateImage2D(uint w, uint h, Format format, ImageUsageFlags usage,
            out Image image, out DeviceMemory memory, out ImageView view)
        {
            var imgInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type2D,
                Format = format,
                Extent = new Extent3D(w, h, 1),
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = SampleCountFlags.Count1Bit,
                Tiling = ImageTiling.Optimal,
                Usage = usage
            };
            _ctx.Vk.CreateImage(_ctx.Device, &imgInfo, null, out image);
            _ctx.Vk.GetImageMemoryRequirements(_ctx.Device, image, out var reqs);
            var alloc = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = reqs.Size,
                MemoryTypeIndex = _ctx.FindMemoryType(reqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
            };
            _ctx.Vk.AllocateMemory(_ctx.Device, &alloc, null, out memory);
            _ctx.Vk.BindImageMemory(_ctx.Device, image, memory, 0);
            try
            {
                ResourceLoadTrace.NoteGpuResource($"cloud.Image2D {w}x{h} {format}", (long)reqs.Size, "cloud", replaceLive: false);
            }
            catch { /* ignore */ }
            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = image,
                ViewType = ImageViewType.Type2D,
                Format = format,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out view);
        }

        private void CreateImage3D(uint w, uint h, uint d, Format format, ImageUsageFlags usage,
            out Image image, out DeviceMemory memory, out ImageView view)
        {
            var imgInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type3D,
                Format = format,
                Extent = new Extent3D(w, h, d),
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = SampleCountFlags.Count1Bit,
                Tiling = ImageTiling.Optimal,
                Usage = usage
            };
            _ctx.Vk.CreateImage(_ctx.Device, &imgInfo, null, out image);
            _ctx.Vk.GetImageMemoryRequirements(_ctx.Device, image, out var reqs);
            var alloc = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = reqs.Size,
                MemoryTypeIndex = _ctx.FindMemoryType(reqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
            };
            _ctx.Vk.AllocateMemory(_ctx.Device, &alloc, null, out memory);
            _ctx.Vk.BindImageMemory(_ctx.Device, image, memory, 0);
            try
            {
                ResourceLoadTrace.NoteGpuResourceLive($"cloud.DensityVolume {w}x{h}x{d} {format}", (long)reqs.Size, "cloud density");
            }
            catch { /* ignore */ }
            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = image,
                ViewType = ImageViewType.Type3D,
                Format = format,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            _ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out view);
        }

        private void UploadR8(Image image, uint w, uint h, byte[] data)
        {
            ulong size = (ulong)data.Length;
            using var staging = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, size,
                BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            fixed (byte* p = data)
                staging.CopyFrom(p, size);

            OneShot(cmd =>
            {
                Transition(cmd, image, ImageLayout.Undefined, ImageLayout.TransferDstOptimal);
                var region = new BufferImageCopy
                {
                    BufferOffset = 0,
                    BufferRowLength = 0,
                    BufferImageHeight = 0,
                    ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                    ImageExtent = new Extent3D(w, h, 1)
                };
                _ctx.Vk.CmdCopyBufferToImage(cmd, staging.Buffer, image, ImageLayout.TransferDstOptimal, 1, &region);
                Transition(cmd, image, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);
            });
        }

        private void Transition(CommandBuffer cmd, Image image, ImageLayout oldL, ImageLayout newL)
        {
            AccessFlags src = 0, dst = 0;
            PipelineStageFlags srcStage = PipelineStageFlags.TopOfPipeBit;
            PipelineStageFlags dstStage = PipelineStageFlags.BottomOfPipeBit;

            if (oldL == ImageLayout.General || oldL == ImageLayout.ShaderReadOnlyOptimal)
            {
                src = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit;
                srcStage = PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.FragmentShaderBit;
            }
            if (oldL == ImageLayout.TransferSrcOptimal || oldL == ImageLayout.TransferDstOptimal)
            {
                src = AccessFlags.TransferReadBit | AccessFlags.TransferWriteBit;
                srcStage = PipelineStageFlags.TransferBit;
            }

            if (newL == ImageLayout.General)
            {
                dst = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit;
                dstStage = PipelineStageFlags.ComputeShaderBit;
            }
            else if (newL == ImageLayout.ShaderReadOnlyOptimal)
            {
                dst = AccessFlags.ShaderReadBit;
                dstStage = PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.FragmentShaderBit;
            }
            else if (newL == ImageLayout.TransferSrcOptimal)
            {
                dst = AccessFlags.TransferReadBit;
                dstStage = PipelineStageFlags.TransferBit;
            }
            else if (newL == ImageLayout.TransferDstOptimal)
            {
                dst = AccessFlags.TransferWriteBit;
                dstStage = PipelineStageFlags.TransferBit;
            }

            var barrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = oldL == ImageLayout.Undefined ? ImageLayout.Undefined : oldL,
                NewLayout = newL,
                Image = image,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                SrcAccessMask = src,
                DstAccessMask = dst
            };
            // When old is Undefined, clear src
            if (oldL == ImageLayout.Undefined)
            {
                barrier.OldLayout = ImageLayout.Undefined;
                barrier.SrcAccessMask = 0;
                srcStage = PipelineStageFlags.TopOfPipeBit;
            }
            _ctx.Vk.CmdPipelineBarrier(cmd, srcStage, dstStage, 0, 0, null, 0, null, 1, &barrier);
        }

        private void OneShot(Action<CommandBuffer> record)
        {
            var poolInfo = new CommandPoolCreateInfo
            {
                SType = StructureType.CommandPoolCreateInfo,
                QueueFamilyIndex = _ctx.QueueFamilyIndex,
                Flags = CommandPoolCreateFlags.TransientBit
            };
            _ctx.Vk.CreateCommandPool(_ctx.Device, &poolInfo, null, out var pool);
            var allocInfo = new CommandBufferAllocateInfo
            {
                SType = StructureType.CommandBufferAllocateInfo,
                CommandPool = pool,
                Level = CommandBufferLevel.Primary,
                CommandBufferCount = 1
            };
            _ctx.Vk.AllocateCommandBuffers(_ctx.Device, &allocInfo, out var cmd);
            var begin = new CommandBufferBeginInfo
            {
                SType = StructureType.CommandBufferBeginInfo,
                Flags = CommandBufferUsageFlags.OneTimeSubmitBit
            };
            _ctx.Vk.BeginCommandBuffer(cmd, &begin);
            record(cmd);
            _ctx.Vk.EndCommandBuffer(cmd);
            var submit = new SubmitInfo
            {
                SType = StructureType.SubmitInfo,
                CommandBufferCount = 1,
                PCommandBuffers = &cmd
            };
            lock (_ctx.QueueLock)
            {
                _ctx.Vk.QueueSubmit(_ctx.Queue, 1, &submit, default);
                _ctx.Vk.QueueWaitIdle(_ctx.Queue);
            }
            _ctx.Vk.DestroyCommandPool(_ctx.Device, pool, null);
        }

        private void DestroyImage(ref ImageView view, ref Image image, ref DeviceMemory memory)
        {
            if (view.Handle != 0) { _ctx.Vk.DestroyImageView(_ctx.Device, view, null); view = default; }
            if (image.Handle != 0) { _ctx.Vk.DestroyImage(_ctx.Device, image, null); image = default; }
            if (memory.Handle != 0) { _ctx.Vk.FreeMemory(_ctx.Device, memory, null); memory = default; }
        }

        public void Dispose()
        {
            DestroyImage(ref _quarterCurrentView, ref _quarterCurrent, ref _quarterCurrentMemory);
            DestroyImage(ref _quarterDepthView, ref _quarterDepth, ref _quarterDepthMemory);
            DestroyImage(ref _quarterAccumView, ref _quarterAccum, ref _quarterAccumMemory);
            DestroyImage(ref _quarterHistoryView, ref _quarterHistory, ref _quarterHistoryMemory);
            DestroyImage(ref _godrayOcclusionView, ref _godrayOcclusion, ref _godrayOcclusionMemory);
            DestroyImage(ref _godrayShaftsView, ref _godrayShafts, ref _godrayShaftsMemory);
            DestroyImage(ref _shadowMapView, ref _shadowMap, ref _shadowMapMemory);
            DestroyImage(ref _densityView, ref _densityImage, ref _densityMemory);
            DestroyImage(ref _blueNoiseView, ref _blueNoiseImage, ref _blueNoiseMemory);

            if (_bakePipeline.Handle != 0) _ctx.Vk.DestroyPipeline(_ctx.Device, _bakePipeline, null);
            if (_raymarchPipeline.Handle != 0) _ctx.Vk.DestroyPipeline(_ctx.Device, _raymarchPipeline, null);
            if (_temporalPipeline.Handle != 0) _ctx.Vk.DestroyPipeline(_ctx.Device, _temporalPipeline, null);
            if (_compositePipeline.Handle != 0) _ctx.Vk.DestroyPipeline(_ctx.Device, _compositePipeline, null);
            if (_shadowProjectPipeline.Handle != 0) _ctx.Vk.DestroyPipeline(_ctx.Device, _shadowProjectPipeline, null);
            if (_shadowApplyPipeline.Handle != 0) _ctx.Vk.DestroyPipeline(_ctx.Device, _shadowApplyPipeline, null);
            if (_godRaysOcclusionPipeline.Handle != 0) _ctx.Vk.DestroyPipeline(_ctx.Device, _godRaysOcclusionPipeline, null);
            if (_godRaysRadialPipeline.Handle != 0) _ctx.Vk.DestroyPipeline(_ctx.Device, _godRaysRadialPipeline, null);
            if (_godRaysCompositePipeline.Handle != 0) _ctx.Vk.DestroyPipeline(_ctx.Device, _godRaysCompositePipeline, null);
            if (_bakePipeLayout.Handle != 0) _ctx.Vk.DestroyPipelineLayout(_ctx.Device, _bakePipeLayout, null);
            if (_raymarchPipeLayout.Handle != 0) _ctx.Vk.DestroyPipelineLayout(_ctx.Device, _raymarchPipeLayout, null);
            if (_temporalPipeLayout.Handle != 0) _ctx.Vk.DestroyPipelineLayout(_ctx.Device, _temporalPipeLayout, null);
            if (_compositePipeLayout.Handle != 0) _ctx.Vk.DestroyPipelineLayout(_ctx.Device, _compositePipeLayout, null);
            if (_shadowProjectPipeLayout.Handle != 0) _ctx.Vk.DestroyPipelineLayout(_ctx.Device, _shadowProjectPipeLayout, null);
            if (_shadowApplyPipeLayout.Handle != 0) _ctx.Vk.DestroyPipelineLayout(_ctx.Device, _shadowApplyPipeLayout, null);
            if (_godRaysOcclusionPipeLayout.Handle != 0) _ctx.Vk.DestroyPipelineLayout(_ctx.Device, _godRaysOcclusionPipeLayout, null);
            if (_godRaysRadialPipeLayout.Handle != 0) _ctx.Vk.DestroyPipelineLayout(_ctx.Device, _godRaysRadialPipeLayout, null);
            if (_godRaysCompositePipeLayout.Handle != 0) _ctx.Vk.DestroyPipelineLayout(_ctx.Device, _godRaysCompositePipeLayout, null);
            if (_bakeLayout.Handle != 0) _ctx.Vk.DestroyDescriptorSetLayout(_ctx.Device, _bakeLayout, null);
            if (_raymarchLayout.Handle != 0) _ctx.Vk.DestroyDescriptorSetLayout(_ctx.Device, _raymarchLayout, null);
            if (_temporalLayout.Handle != 0) _ctx.Vk.DestroyDescriptorSetLayout(_ctx.Device, _temporalLayout, null);
            if (_compositeLayout.Handle != 0) _ctx.Vk.DestroyDescriptorSetLayout(_ctx.Device, _compositeLayout, null);
            if (_shadowProjectLayout.Handle != 0) _ctx.Vk.DestroyDescriptorSetLayout(_ctx.Device, _shadowProjectLayout, null);
            if (_shadowApplyLayout.Handle != 0) _ctx.Vk.DestroyDescriptorSetLayout(_ctx.Device, _shadowApplyLayout, null);
            if (_godRaysOcclusionLayout.Handle != 0) _ctx.Vk.DestroyDescriptorSetLayout(_ctx.Device, _godRaysOcclusionLayout, null);
            if (_godRaysRadialLayout.Handle != 0) _ctx.Vk.DestroyDescriptorSetLayout(_ctx.Device, _godRaysRadialLayout, null);
            if (_godRaysCompositeLayout.Handle != 0) _ctx.Vk.DestroyDescriptorSetLayout(_ctx.Device, _godRaysCompositeLayout, null);
            if (_pool.Handle != 0) _ctx.Vk.DestroyDescriptorPool(_ctx.Device, _pool, null);
        }
    }
}
