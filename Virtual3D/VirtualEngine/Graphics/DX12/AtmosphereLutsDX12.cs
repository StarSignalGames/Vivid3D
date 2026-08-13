using System;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.Graphics;

namespace Virtual3D.Graphics.DX12
{
    /// <summary>
    /// DX12 Bruneton atmosphere LUT baker + clear-sky SH diffuse + rare env cubemap for specular IBL.
    /// Mirrors <see cref="VulkanAtmosphereLuts"/> for the DX12 HAL path.
    /// </summary>
    public sealed unsafe class AtmosphereLutsDX12 : IAtmosphereProvider, IDisposable
    {
        public const int TransmittanceWidth = 256;
        public const int TransmittanceHeight = 64;
        public const int MultiScatterSize = 32;
        public const int EnvCubeSize = 128;
        public const ulong SkyShBufferBytesConst = 160;

        private readonly GraphicsAPIDX12 _api;
        private Sampler? _sampler;
        private DescriptorPool? _lutPool;
        private DescriptorPool? _iblPool;
        private DescriptorSetLayout? _storeOnlyLayout;
        private DescriptorSetLayout? _sampleStoreLayout;
        private DescriptorSetLayout? _skyShLayout;
        private DescriptorSetLayout? _skyCubeLayout;
        private PipelineState? _transmittancePipeline;
        private PipelineState? _multiScatterPipeline;
        private PipelineState? _skyShPipeline;
        private PipelineState? _skyCubePipeline;
        private DescriptorSet? _skyShSet;
        private DescriptorSet? _transmittanceSet;
        private DescriptorSet? _multiScatterSet;
        private DescriptorSet? _skyCubeSet;
        private bool _shDescriptorsReady;

        private GPUBuffer? _shBuffer;
        private Texture? _transmittance;
        private Texture? _multiScatter;
        private Texture? _envCube;

        public Texture? Transmittance => _transmittance;
        public Texture? MultiScatter => _multiScatter;
        public Texture? EnvCube => _envCube;
        public bool LutsReady { get; private set; }
        public GPUBuffer? SkyShBuffer => _shBuffer;
        public nint SkyShNativeHandle => _shBuffer?.NativeHandle ?? 0;
        public ulong SkyShBufferBytes => SkyShBufferBytesConst;
        public bool SkyShReady { get; private set; }
        public Sampler? LutSampler => _sampler;

        [StructLayout(LayoutKind.Sequential)]
        private struct SkyCubePush
        {
            public Vector3 SunDir;
            public float SunIntensity;
            public Vector3 MoonDir;
            public float MoonIntensity;
            public Vector3 MoonTint;
            public float MoonPhase;
            public float NightFactor;
            public float StarSeed;
            public float Pad0;
            public float Pad1;
        }

        public AtmosphereLutsDX12(GraphicsAPIDX12 api)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            InitPipelines();
        }

        private void InitPipelines()
        {
            try
            {
                _sampler = _api.CreateSampler(new SamplerDesc
                {
                    MinFilter = FilterMode.Linear,
                    MagFilter = FilterMode.Linear,
                    MipFilter = FilterMode.Linear,
                    AddressU = AddressMode.ClampToEdge,
                    AddressV = AddressMode.ClampToEdge,
                    AddressW = AddressMode.ClampToEdge
                });

                _storeOnlyLayout = _api.CreateDescriptorSetLayout(new[]
                {
                    new DescriptorBinding { Binding = 0, Type = DescriptorType.StorageImage, Count = 1, Stages = ShaderStage.Compute },
                });
                _sampleStoreLayout = _api.CreateDescriptorSetLayout(new[]
                {
                    new DescriptorBinding { Binding = 0, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 1, Type = DescriptorType.StorageImage, Count = 1, Stages = ShaderStage.Compute },
                });
                _skyShLayout = _api.CreateDescriptorSetLayout(new[]
                {
                    new DescriptorBinding { Binding = 0, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 1, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                    // Writable → DX12 UAV (u2) for RWStructuredBuffer in atmosphere_sky_sh.comp.hlsl.
                    // Without this the root sig binds an SRV and CreateComputePipelineState fails,
                    // which aborted the whole AtmosphereLutsDX12 ctor before LUTs could bake.
                    new DescriptorBinding { Binding = 2, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Compute, Writable = true },
                });
                _skyCubeLayout = _api.CreateDescriptorSetLayout(new[]
                {
                    new DescriptorBinding { Binding = 0, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 1, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 2, Type = DescriptorType.StorageImage, Count = 1, Stages = ShaderStage.Compute },
                });

                _lutPool = _api.CreateDescriptorPool(new DescriptorPoolDesc
                {
                    MaxSets = 32,
                    PoolSizes = new[]
                    {
                        new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, Count = 32 },
                        new DescriptorPoolSize { Type = DescriptorType.StorageImage, Count = 16 },
                        new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, Count = 8 },
                    }
                });
                _iblPool = _api.CreateDescriptorPool(new DescriptorPoolDesc
                {
                    MaxSets = 16,
                    PoolSizes = new[]
                    {
                        new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, Count = 16 },
                        new DescriptorPoolSize { Type = DescriptorType.StorageImage, Count = 8 },
                    }
                });

                uint pushBytes = (uint)sizeof(SkyCubePush);
                // Bake LUTs first so a SH PSO failure cannot block transmittance/multiscatter.
                _transmittancePipeline = CreateCompute("atmosphere_transmittance.comp.hlsl", _storeOnlyLayout, 0);
                _multiScatterPipeline = CreateCompute("atmosphere_multiscatter.comp.hlsl", _sampleStoreLayout, 0);
                _skyCubePipeline = CreateCompute("atmosphere_sky_cube.comp.hlsl", _skyCubeLayout, pushBytes);
                try
                {
                    _skyShPipeline = CreateCompute("atmosphere_sky_sh.comp.hlsl", _skyShLayout, pushBytes);
                    _shBuffer = _api.CreateBuffer(SkyShBufferBytesConst, GPUBufferUsage.Storage, GPUMemoryUsage.DeviceLocal);
                }
                catch (Exception shEx)
                {
                    // SH is optional for visible Bruneton skybox — LUTs + env cube still work.
                    Console.WriteLine($"[PbrSky/DX12] Sky SH pipeline unavailable (diffuse falls back): {shEx.Message}");
                    _skyShPipeline = null;
                    _shBuffer = null;
                }
            }
            catch
            {
                // Failed ctor must not leak sampler heap slots (retry storms exhausted 512 samplers).
                DisposePartialInit();
                throw;
            }
        }

        private void DisposePartialInit()
        {
            DescriptorPoolDX12.ReleaseSet(_transmittanceSet);
            DescriptorPoolDX12.ReleaseSet(_multiScatterSet);
            DescriptorPoolDX12.ReleaseSet(_skyCubeSet);
            DescriptorPoolDX12.ReleaseSet(_skyShSet);
            _transmittanceSet = null;
            _multiScatterSet = null;
            _skyCubeSet = null;
            _skyShSet = null;
            _transmittancePipeline?.Dispose();
            _multiScatterPipeline?.Dispose();
            _skyShPipeline?.Dispose();
            _skyCubePipeline?.Dispose();
            _storeOnlyLayout?.Dispose();
            _sampleStoreLayout?.Dispose();
            _skyShLayout?.Dispose();
            _skyCubeLayout?.Dispose();
            _lutPool?.Dispose();
            _iblPool?.Dispose();
            _shBuffer?.Dispose();
            _sampler?.Dispose();
            _transmittancePipeline = null;
            _multiScatterPipeline = null;
            _skyShPipeline = null;
            _skyCubePipeline = null;
            _storeOnlyLayout = null;
            _sampleStoreLayout = null;
            _skyShLayout = null;
            _skyCubeLayout = null;
            _lutPool = null;
            _iblPool = null;
            _shBuffer = null;
            _sampler = null;
        }

        private PipelineState CreateCompute(string shader, DescriptorSetLayout layout, uint pushBytes)
        {
            byte[] cs = DX12ShaderCompiler.LoadOrCompile(shader, DX12ShaderCompiler.ShaderKind.Compute);
            var ranges = pushBytes > 0
                ? new[] { new PushConstantRangeDesc { Stages = ShaderStage.Compute, Offset = 0, Size = pushBytes } }
                : Array.Empty<PushConstantRangeDesc>();
            return _api.CreateComputePipeline(new ComputePipelineDesc
            {
                CS = _api.CreateShaderModule(cs),
                SetLayouts = new[] { layout },
                PushConstants = ranges
            });
        }

        public void EnsureLuts()
        {
            if (LutsReady && _transmittance != null && _multiScatter != null)
                return;

            InvalidateShDescriptors();
            _transmittance?.Dispose();
            _multiScatter?.Dispose();

            _transmittance = _api.CreateTexture(new TextureDesc
            {
                Width = TransmittanceWidth,
                Height = TransmittanceHeight,
                Depth = 1,
                MipLevels = 1,
                ArrayLayers = 1,
                Format = GPUFormat.R16G16B16A16Sfloat,
                Usage = TextureUsage.Sampled | TextureUsage.Storage,
                Dimension = TextureDimension.Tex2D
            });
            _multiScatter = _api.CreateTexture(new TextureDesc
            {
                Width = MultiScatterSize,
                Height = MultiScatterSize,
                Depth = 1,
                MipLevels = 1,
                ArrayLayers = 1,
                Format = GPUFormat.R16G16B16A16Sfloat,
                Usage = TextureUsage.Sampled | TextureUsage.Storage,
                Dimension = TextureDimension.Tex2D
            });

            BakeTransmittance();
            BakeMultiScatter();
            LutsReady = true;
            Console.WriteLine("[PbrSky/DX12] Atmosphere LUTs baked.");
        }

        private void BakeTransmittance()
        {
            _transmittanceSet ??= _lutPool!.Allocate(_storeOnlyLayout!);
            _api.UpdateDescriptorSet(_transmittanceSet, new[]
            {
                new DescriptorWrite
                {
                    Binding = 0,
                    Type = DescriptorType.StorageImage,
                    ImageView = _transmittance!.StorageView,
                    ImageState = ResourceState.ShaderWrite
                }
            });
            var set = _transmittanceSet;
            _api.ExecuteImmediate(QueueKind.Graphics, cmd =>
            {
                cmd.TransitionTexture(_transmittance, ResourceState.Undefined, ResourceState.ShaderWrite);
                cmd.BindComputePipeline(_transmittancePipeline!);
                cmd.BindDescriptorSet(PipelineBindPoint.Compute, _transmittancePipeline!, 0, set);
                cmd.Dispatch((uint)(TransmittanceWidth + 7) / 8, (uint)(TransmittanceHeight + 7) / 8, 1);
                cmd.TransitionTexture(_transmittance, ResourceState.ShaderWrite, ResourceState.ShaderRead);
            });
        }

        private void BakeMultiScatter()
        {
            _multiScatterSet ??= _lutPool!.Allocate(_sampleStoreLayout!);
            _api.UpdateDescriptorSet(_multiScatterSet, new[]
            {
                new DescriptorWrite
                {
                    Binding = 0,
                    Type = DescriptorType.CombinedImageSampler,
                    ImageView = _transmittance!.SampledView,
                    Sampler = _sampler,
                    ImageState = ResourceState.ShaderRead
                },
                new DescriptorWrite
                {
                    Binding = 1,
                    Type = DescriptorType.StorageImage,
                    ImageView = _multiScatter!.StorageView,
                    ImageState = ResourceState.ShaderWrite
                }
            });
            var set = _multiScatterSet;
            _api.ExecuteImmediate(QueueKind.Graphics, cmd =>
            {
                cmd.TransitionTexture(_multiScatter, ResourceState.Undefined, ResourceState.ShaderWrite);
                cmd.BindComputePipeline(_multiScatterPipeline!);
                cmd.BindDescriptorSet(PipelineBindPoint.Compute, _multiScatterPipeline!, 0, set);
                cmd.Dispatch((uint)(MultiScatterSize + 7) / 8, (uint)(MultiScatterSize + 7) / 8, 1);
                cmd.TransitionTexture(_multiScatter, ResourceState.ShaderWrite, ResourceState.ShaderRead);
            });
        }

        private void EnsureShDescriptors()
        {
            if (_shDescriptorsReady || _transmittance == null || _multiScatter == null || _shBuffer == null)
                return;
            _skyShSet ??= _lutPool!.Allocate(_skyShLayout!);
            _api.UpdateDescriptorSet(_skyShSet, new[]
            {
                new DescriptorWrite
                {
                    Binding = 0,
                    Type = DescriptorType.CombinedImageSampler,
                    ImageView = _transmittance.SampledView,
                    Sampler = _sampler,
                    ImageState = ResourceState.ShaderRead
                },
                new DescriptorWrite
                {
                    Binding = 1,
                    Type = DescriptorType.CombinedImageSampler,
                    ImageView = _multiScatter.SampledView,
                    Sampler = _sampler,
                    ImageState = ResourceState.ShaderRead
                },
                new DescriptorWrite
                {
                    Binding = 2,
                    Type = DescriptorType.StorageBuffer,
                    Buffer = _shBuffer,
                    BufferRange = SkyShBufferBytesConst,
                    StructureStride = (uint)SkyShBufferBytesConst,
                    Writable = true
                }
            });
            _shDescriptorsReady = true;
        }

        private void InvalidateShDescriptors()
        {
            // Keep the set allocated; just mark dirty so EnsureShDescriptors re-writes bindings.
            _shDescriptorsReady = false;
        }

        /// <summary>
        /// Record clear-sky → SH L2 into the frame command buffer (no flush/idle).
        /// </summary>
        public void RecordSkyDiffuseSh(CommandBuffer cmd, in PbrSkyAstronomy.CelestialState celestial)
        {
            if (_skyShPipeline == null || _shBuffer == null)
                return;

            EnsureLuts();
            EnsureShDescriptors();
            if (_skyShSet == null)
                return;

            var push = MakePush(celestial, exposureOrStarSeed: 16f, iblSafe: false);
            cmd.BindComputePipeline(_skyShPipeline);
            cmd.BindDescriptorSet(PipelineBindPoint.Compute, _skyShPipeline, 0, _skyShSet);
            cmd.PushConstants(_skyShPipeline, ShaderStage.Compute, 0, (uint)sizeof(SkyCubePush), &push);
            cmd.Dispatch(1, 1, 1);
            // Compute UAV write → later SRV read in deferred lighting (same as Vulkan compute→compute barrier).
            cmd.MemoryBarrier(PipelineStageMask.ComputeShader, PipelineStageMask.ComputeShader,
                ResourceState.ShaderWrite, ResourceState.ShaderRead);
            SkyShReady = true;
        }

        /// <summary>Clear-sky env cubemap for specular prefilter (IBL-safe: no stars, clamp).</summary>
        public Texture BakeEnvCubemap(in PbrSkyAstronomy.CelestialState celestial)
        {
            EnsureLuts();

            _envCube?.Dispose();
            uint mips = (uint)Math.Floor(Math.Log2(EnvCubeSize)) + 1;
            _envCube = _api.CreateTexture(new TextureDesc
            {
                Width = EnvCubeSize,
                Height = EnvCubeSize,
                Depth = 1,
                MipLevels = mips,
                ArrayLayers = 6,
                Format = GPUFormat.R16G16B16A16Sfloat,
                Usage = TextureUsage.Sampled | TextureUsage.Storage | TextureUsage.TransferSrc | TextureUsage.TransferDst,
                Dimension = TextureDimension.Cube
            });

            var uav = _api.CreateTextureView(_envCube, new TextureViewDesc
            {
                Format = _envCube.Format,
                BaseMipLevel = 0,
                MipCount = 1,
                BaseArrayLayer = 0,
                LayerCount = 6,
                AsStorage = true
            });

            // Reuse one sky-cube set — never Release+Allocate (contiguous heap bump leak).
            _skyCubeSet ??= _iblPool!.Allocate(_skyCubeLayout!);
            _api.UpdateDescriptorSet(_skyCubeSet, new[]
            {
                new DescriptorWrite
                {
                    Binding = 0,
                    Type = DescriptorType.CombinedImageSampler,
                    ImageView = _transmittance!.SampledView,
                    Sampler = _sampler,
                    ImageState = ResourceState.ShaderRead
                },
                new DescriptorWrite
                {
                    Binding = 1,
                    Type = DescriptorType.CombinedImageSampler,
                    ImageView = _multiScatter!.SampledView,
                    Sampler = _sampler,
                    ImageState = ResourceState.ShaderRead
                },
                new DescriptorWrite
                {
                    Binding = 2,
                    Type = DescriptorType.StorageImage,
                    ImageView = uav,
                    ImageState = ResourceState.ShaderWrite
                }
            });

            var push = MakePush(celestial, exposureOrStarSeed: PbrSkySettings.StarSeed, iblSafe: true);
            byte* pushBytes = stackalloc byte[sizeof(SkyCubePush)];
            *(SkyCubePush*)pushBytes = push;
            var skyCubeSet = _skyCubeSet;
            _api.ExecuteImmediate(QueueKind.Graphics, cmd =>
            {
                cmd.TransitionTexture(_envCube, ResourceState.Undefined, ResourceState.ShaderWrite);
                cmd.BindComputePipeline(_skyCubePipeline!);
                cmd.BindDescriptorSet(PipelineBindPoint.Compute, _skyCubePipeline!, 0, skyCubeSet);
                cmd.PushConstants(_skyCubePipeline!, ShaderStage.Compute, 0, (uint)sizeof(SkyCubePush), pushBytes);
                uint gx = (EnvCubeSize + 7) / 8;
                cmd.Dispatch(gx, gx, 6);
                cmd.TransitionTexture(_envCube, ResourceState.ShaderWrite, ResourceState.ShaderRead);
            });

            uav.Dispose();
            // Mip0 alone is enough for skybox Sample(); prefilter bake regenerates its own chain.
            try
            {
                IBLProcessorDX12.GenerateCubeMipmapsPublic(_envCube);
            }
            catch (Exception mipEx)
            {
                Console.WriteLine(
                    $"[PbrSky/DX12] Env cube mip gen failed (mip0 still valid): {mipEx.GetType().Name}: {mipEx.Message}");
            }
            return _envCube;
        }

        private static SkyCubePush MakePush(in PbrSkyAstronomy.CelestialState celestial, float exposureOrStarSeed, bool iblSafe)
        {
            return new SkyCubePush
            {
                SunDir = celestial.SunDir,
                SunIntensity = Math.Max(celestial.SunLightIntensity / 4.5f, celestial.SunElevation > -0.05f ? 0.35f : 0f),
                MoonDir = celestial.MoonDir,
                MoonIntensity = celestial.MoonElevation > 0f
                    ? Math.Max(celestial.MoonLightIntensity * 4f, 0.3f)
                    : 0f,
                MoonTint = celestial.MoonLightColor,
                MoonPhase = celestial.MoonPhase,
                NightFactor = celestial.NightFactor,
                StarSeed = exposureOrStarSeed,
                Pad0 = iblSafe ? 1f : 0f,
                Pad1 = 0f
            };
        }

        public void Dispose()
        {
            _shDescriptorsReady = false;
            DescriptorPoolDX12.ReleaseSet(_transmittanceSet);
            DescriptorPoolDX12.ReleaseSet(_multiScatterSet);
            DescriptorPoolDX12.ReleaseSet(_skyCubeSet);
            DescriptorPoolDX12.ReleaseSet(_skyShSet);
            _transmittanceSet = null;
            _multiScatterSet = null;
            _skyCubeSet = null;
            _skyShSet = null;

            _transmittance?.Dispose();
            _multiScatter?.Dispose();
            _envCube?.Dispose();
            _shBuffer?.Dispose();
            _transmittance = null;
            _multiScatter = null;
            _envCube = null;
            _shBuffer = null;
            LutsReady = false;
            SkyShReady = false;

            _transmittancePipeline?.Dispose();
            _multiScatterPipeline?.Dispose();
            _skyShPipeline?.Dispose();
            _skyCubePipeline?.Dispose();
            _storeOnlyLayout?.Dispose();
            _sampleStoreLayout?.Dispose();
            _skyShLayout?.Dispose();
            _skyCubeLayout?.Dispose();
            _lutPool?.Dispose();
            _iblPool?.Dispose();
            _sampler?.Dispose();
        }
    }
}
