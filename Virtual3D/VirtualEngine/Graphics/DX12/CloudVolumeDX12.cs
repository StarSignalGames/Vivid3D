using System;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Virtual3D.Draw;

namespace Virtual3D.Graphics.DX12
{
    /// <summary>
    /// DX12 volumetric clouds: compute density bake, half-res raymarch, temporal
    /// accumulate, HDR composite, and cloud->ground shadow cookie projection.
    /// Mirrors <see cref="Virtual3D.Draw.VulkanCloudVolume"/> exactly (same maths),
    /// scoped to the DX12 HAL. Ground-shadow "apply" (terrain darken) and the old
    /// screen-space god-ray pipelines are intentionally not ported (Vulkan keeps
    /// them off by default too / superseded by the cloud-shaft raymarch).
    /// </summary>
    public sealed unsafe class CloudVolumeDX12 : IDisposable
    {
        public const int DensityResolution = 128;
        public const int BlueNoiseSize = 64;
        public const int ShadowMapResolution = 1024;

        private readonly GraphicsAPIDX12 _api;
        private Sampler? _sampler;

        private DescriptorPool? _pool;
        private DescriptorSetLayout? _bakeLayout;
        private DescriptorSetLayout? _raymarchLayout;
        private DescriptorSetLayout? _temporalLayout;
        private DescriptorSetLayout? _compositeLayout;
        private DescriptorSetLayout? _shadowProjectLayout;
        private PipelineState? _bakePipeline;
        private PipelineState? _raymarchPipeline;
        private PipelineState? _temporalPipeline;
        private PipelineState? _compositePipeline;
        private PipelineState? _shadowProjectPipeline;

        private DescriptorSet? _bakeSet;
        private DescriptorSet? _raymarchSet;
        private DescriptorSet? _temporalSet;
        private DescriptorSet? _compositeSet;
        private DescriptorSet? _shadowProjectSet;

        private Texture? _density;
        private Texture? _blueNoise;
        private Texture? _quarterCurrent;
        private Texture? _quarterDepth;
        private Texture? _quarterAccum;
        private Texture? _quarterHistory;
        private Texture? _shadowMap;

        private int _fullW, _fullH, _quarterW, _quarterH;
        private int _lastBakeRevision = int.MinValue;
        private int _lastTemporalRevision = int.MinValue;
        private const int DensityShaderVersion = 5;
        private int _appliedDensityShaderVersion = -1;
        private bool _historyValid;
        private bool _pipelinesReady;
        private bool _densityReady;
        private bool _shadowReady;
        private Matrix4 _prevViewProj = Matrix4.Identity;

        [StructLayout(LayoutKind.Sequential)]
        private struct BakePush
        {
            public Vector3 Center; public float Coverage;
            public Vector3 HalfExtents; public float DensityScale;
            public uint Seed;
            public float Pad0, Pad1, Pad2;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RaymarchPush
        {
            public Matrix4 InvView;
            public Matrix4 InvProj;
            public Vector3 CamPos; public float Near;
            public Vector3 Center; public float Far;
            public Vector3 HalfExtents; public float Absorption;
            public Vector3 SunDir; public float Scattering;
            public Vector3 WindOffset; public float PhaseG;
            public Vector2 Resolution; public float DensityScale; public float MaxSteps;
            public Vector3 MoonDir; public float NightFactor;
            public Vector3 MoonRadiance; public float SunIntensity;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TemporalPush
        {
            public Matrix4 InvView;
            public Matrix4 InvProj;
            public Matrix4 PrevViewProj;
            public Vector3 CamPos; public float HistoryWeight;
            public Vector2 QuarterResolution; public int ResetHistory; public float Pad0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ShadowProjectPush
        {
            public Vector3 Center; public float Absorption;
            public Vector3 HalfExtents; public float DensityScale;
            public Vector3 SunDir; public float Scattering;
            public Vector3 WindOffset; public float Pad0;
        }

        public CloudVolumeDX12(GraphicsAPIDX12 api)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            InitPipelines();
            CreateBlueNoise();
            CreateDensityVolume();
        }

        public bool PipelinesReady => _pipelinesReady;

        /// <summary>Projected cloud->ground transmittance cookie (R16F), ready after RecordShadowProject.</summary>
        public bool CloudShadowReady => _shadowReady && _shadowMap != null;
        public Texture? CloudShadowMap => _shadowMap;

        private void InitPipelines()
        {
            try
            {
                _sampler = _api.CreateSampler(SamplerDesc.LinearClamp);

                _bakeLayout = _api.CreateDescriptorSetLayout(new[]
                {
                    new DescriptorBinding { Binding = 0, Type = DescriptorType.StorageImage, Count = 1, Stages = ShaderStage.Compute },
                });
                _raymarchLayout = _api.CreateDescriptorSetLayout(new[]
                {
                    new DescriptorBinding { Binding = 0, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 1, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 2, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 3, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 4, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 5, Type = DescriptorType.StorageImage, Count = 1, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 6, Type = DescriptorType.StorageImage, Count = 1, Stages = ShaderStage.Compute },
                });
                _temporalLayout = _api.CreateDescriptorSetLayout(new[]
                {
                    new DescriptorBinding { Binding = 0, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 1, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 2, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 3, Type = DescriptorType.StorageImage, Count = 1, Stages = ShaderStage.Compute },
                });
                _compositeLayout = _api.CreateDescriptorSetLayout(new[]
                {
                    new DescriptorBinding { Binding = 0, Type = DescriptorType.StorageImage, Count = 1, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 1, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                });
                _shadowProjectLayout = _api.CreateDescriptorSetLayout(new[]
                {
                    new DescriptorBinding { Binding = 0, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 1, Type = DescriptorType.StorageImage, Count = 1, Stages = ShaderStage.Compute },
                });

                _pool = _api.CreateDescriptorPool(new DescriptorPoolDesc
                {
                    MaxSets = 16,
                    PoolSizes = new[]
                    {
                        new DescriptorPoolSize { Type = DescriptorType.StorageImage, Count = 24 },
                        new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, Count = 48 },
                    }
                });

                _bakePipeline = CreateCompute("cloud_density_bake.comp.hlsl", _bakeLayout, (uint)sizeof(BakePush));
                _raymarchPipeline = CreateCompute("cloud_raymarch.comp.hlsl", _raymarchLayout, (uint)sizeof(RaymarchPush));
                _temporalPipeline = CreateCompute("cloud_temporal.comp.hlsl", _temporalLayout, (uint)sizeof(TemporalPush));
                _compositePipeline = CreateCompute("cloud_composite.comp.hlsl", _compositeLayout, 0);
                _shadowProjectPipeline = CreateCompute("cloud_shadow_project.comp.hlsl", _shadowProjectLayout, (uint)sizeof(ShadowProjectPush));

                _bakeSet = _pool.Allocate(_bakeLayout);
                _raymarchSet = _pool.Allocate(_raymarchLayout);
                _temporalSet = _pool.Allocate(_temporalLayout);
                _compositeSet = _pool.Allocate(_compositeLayout);
                _shadowProjectSet = _pool.Allocate(_shadowProjectLayout);

                CreateShadowMap();
                _pipelinesReady = true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Clouds/DX12] Pipeline init failed: {ex.Message}");
                _pipelinesReady = false;
            }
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

        private DescriptorWrite Sampled(uint binding, TextureView view) => new()
        {
            Binding = binding,
            Type = DescriptorType.CombinedImageSampler,
            ImageView = view,
            Sampler = _sampler,
            ImageState = ResourceState.ShaderRead
        };

        private static DescriptorWrite Storage(uint binding, TextureView view) => new()
        {
            Binding = binding,
            Type = DescriptorType.StorageImage,
            ImageView = view,
            ImageState = ResourceState.ShaderWrite
        };

        private void CreateDensityVolume()
        {
            _density?.Dispose();
            _density = _api.CreateTexture(new TextureDesc
            {
                Width = DensityResolution,
                Height = DensityResolution,
                Depth = DensityResolution,
                MipLevels = 1,
                ArrayLayers = 1,
                Format = GPUFormat.R16Sfloat,
                Usage = TextureUsage.Sampled | TextureUsage.Storage,
                Dimension = TextureDimension.Tex3D
            });
            _densityReady = false;
            _lastBakeRevision = int.MinValue;
        }

        private void CreateShadowMap()
        {
            _shadowMap?.Dispose();
            _shadowMap = _api.CreateTexture(new TextureDesc
            {
                Width = ShadowMapResolution,
                Height = ShadowMapResolution,
                Depth = 1,
                MipLevels = 1,
                ArrayLayers = 1,
                Format = GPUFormat.R16Sfloat,
                Usage = TextureUsage.Sampled | TextureUsage.Storage,
                Dimension = TextureDimension.Tex2D
            });
            _shadowReady = false;
        }

        private void CreateBlueNoise()
        {
            const int n = BlueNoiseSize;
            byte[] rgba = new byte[n * n * 4];
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    float v = Fract(52.9829189f * Fract(0.06711056f * x + 0.00583715f * y));
                    uint h = (uint)(x * 374761393 + y * 668265263 + 1013904223);
                    h = (h ^ (h >> 13)) * 1274126177;
                    float h01 = (h & 0xFFFF) / 65535f;
                    v = Fract(v + h01 * 0.37f);
                    byte b = (byte)(v * 255f);
                    int idx = (y * n + x) * 4;
                    rgba[idx + 0] = b;
                    rgba[idx + 1] = b;
                    rgba[idx + 2] = b;
                    rgba[idx + 3] = 255;
                }
            }

            _blueNoise = _api.CreateTexture(new TextureDesc
            {
                Width = (uint)n,
                Height = (uint)n,
                Depth = 1,
                MipLevels = 1,
                ArrayLayers = 1,
                Format = GPUFormat.R8G8B8A8Unorm,
                Usage = TextureUsage.Sampled | TextureUsage.TransferDst,
                Dimension = TextureDimension.Tex2D
            });
            _blueNoise.UploadRGBA8(rgba);
        }

        private static float Fract(float x) => x - MathF.Floor(x);

        public void EnsureTargets(int fullW, int fullH)
        {
            fullW = Math.Max(1, fullW);
            fullH = Math.Max(1, fullH);
            int qw = Math.Max(1, (fullW + 1) / 2);
            int qh = Math.Max(1, (fullH + 1) / 2);
            if (_fullW == fullW && _fullH == fullH && _quarterCurrent != null)
                return;

            _fullW = fullW;
            _fullH = fullH;
            _quarterW = qw;
            _quarterH = qh;

            _quarterCurrent?.Dispose();
            _quarterDepth?.Dispose();
            _quarterAccum?.Dispose();
            _quarterHistory?.Dispose();

            _quarterCurrent = AllocQuarter(GPUFormat.R16G16B16A16Sfloat, TextureUsage.Sampled | TextureUsage.Storage);
            _quarterDepth = AllocQuarter(GPUFormat.R16Sfloat, TextureUsage.Sampled | TextureUsage.Storage);
            _quarterAccum = AllocQuarter(GPUFormat.R16G16B16A16Sfloat, TextureUsage.Sampled | TextureUsage.Storage | TextureUsage.TransferSrc | TextureUsage.TransferDst);
            _quarterHistory = AllocQuarter(GPUFormat.R16G16B16A16Sfloat, TextureUsage.Sampled | TextureUsage.Storage | TextureUsage.TransferSrc | TextureUsage.TransferDst);

            _historyValid = false;
            Console.WriteLine($"[Clouds/DX12] Targets {_fullW}x{_fullH} (cloud res {_quarterW}x{_quarterH}).");
        }

        private Texture AllocQuarter(GPUFormat format, TextureUsage usage) => _api.CreateTexture(new TextureDesc
        {
            Width = (uint)_quarterW,
            Height = (uint)_quarterH,
            Depth = 1,
            MipLevels = 1,
            ArrayLayers = 1,
            Format = format,
            Usage = usage,
            Dimension = TextureDimension.Tex2D
        });

        public void EnsureDensityBaked(CommandBuffer cmd)
        {
            if (!_pipelinesReady || _density == null) return;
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

            _api.UpdateDescriptorSet(_bakeSet!, new[] { Storage(0, _density.StorageView) });

            cmd.TransitionTexture(_density, ResourceState.Undefined, ResourceState.ShaderWrite);
            cmd.BindComputePipeline(_bakePipeline!);
            cmd.BindDescriptorSet(PipelineBindPoint.Compute, _bakePipeline!, 0, _bakeSet!);
            cmd.PushConstants(_bakePipeline!, ShaderStage.Compute, 0, (uint)sizeof(BakePush), &push);
            uint g = (DensityResolution + 7u) / 8u;
            uint gz = (DensityResolution + 3u) / 4u;
            cmd.Dispatch(g, g, gz);
            cmd.TransitionTexture(_density, ResourceState.ShaderWrite, ResourceState.ShaderRead);

            _densityReady = true;
            _lastBakeRevision = CloudSettings.BakeRevision;
            _appliedDensityShaderVersion = DensityShaderVersion;
            _historyValid = false;
            _shadowReady = false;
            Console.WriteLine(
                $"[Clouds/DX12] Density volume baked (seed={CloudSettings.Seed}, cov={CloudSettings.Coverage:F2}, " +
                $"dens={CloudSettings.DensityScale:F3}, rev={CloudSettings.BakeRevision}).");
        }

        /// <summary>Project density -> 2D cloud shadow map (call after density bake, before deferred).</summary>
        public void RecordShadowProject(CommandBuffer cmd, Vector3 sunDir)
        {
            if (!_pipelinesReady || !_densityReady || _density == null || _shadowMap == null)
                return;

            cmd.TransitionTexture(_shadowMap, ResourceState.Undefined, ResourceState.ShaderWrite);

            _api.UpdateDescriptorSet(_shadowProjectSet!, new[]
            {
                Sampled(0, _density.SampledView),
                Storage(1, _shadowMap.StorageView)
            });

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

            cmd.BindComputePipeline(_shadowProjectPipeline!);
            cmd.BindDescriptorSet(PipelineBindPoint.Compute, _shadowProjectPipeline!, 0, _shadowProjectSet!);
            cmd.PushConstants(_shadowProjectPipeline!, ShaderStage.Compute, 0, (uint)sizeof(ShadowProjectPush), &push);
            uint g = ((uint)ShadowMapResolution + 7u) / 8u;
            cmd.Dispatch(g, g, 1);

            cmd.TransitionTexture(_shadowMap, ResourceState.ShaderWrite, ResourceState.ShaderRead);
            _shadowReady = true;
        }

        /// <summary>Record half-res raymarch + temporal. Call after deferred lighting, before skybox.</summary>
        public void RecordRaymarchAndTemporal(
            CommandBuffer cmd,
            Matrix4 viewProj,
            Matrix4 invView,
            Matrix4 invProj,
            Vector3 camPos,
            float nearPlane,
            float farPlane,
            TextureView linearDepthView,
            TextureView transmittanceView,
            TextureView multiScatterView,
            Vector3 sunDir,
            float sunIntensity,
            Vector3 moonDir,
            float moonIntensity,
            Vector3 moonTint,
            float nightFactor,
            float historyWeight,
            bool forceResetHistory)
        {
            if (!_pipelinesReady || !_densityReady || _density == null || _quarterCurrent == null)
                return;

            bool resetHistory = forceResetHistory || !_historyValid || _lastTemporalRevision != CloudSettings.TemporalRevision;
            _lastTemporalRevision = CloudSettings.TemporalRevision;

            // --- Raymarch ---
            cmd.TransitionTexture(_quarterCurrent, ResourceState.Undefined, ResourceState.ShaderWrite);
            cmd.TransitionTexture(_quarterDepth!, ResourceState.Undefined, ResourceState.ShaderWrite);

            _api.UpdateDescriptorSet(_raymarchSet!, new[]
            {
                Sampled(0, _density.SampledView),
                Sampled(1, _blueNoise!.SampledView),
                Sampled(2, linearDepthView),
                Sampled(3, transmittanceView),
                Sampled(4, multiScatterView),
                Storage(5, _quarterCurrent.StorageView),
                Storage(6, _quarterDepth!.StorageView)
            });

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

            cmd.BindComputePipeline(_raymarchPipeline!);
            cmd.BindDescriptorSet(PipelineBindPoint.Compute, _raymarchPipeline!, 0, _raymarchSet!);
            cmd.PushConstants(_raymarchPipeline!, ShaderStage.Compute, 0, (uint)sizeof(RaymarchPush), &rmPush);
            cmd.Dispatch(((uint)_quarterW + 7) / 8, ((uint)_quarterH + 7) / 8, 1);

            cmd.TransitionTexture(_quarterCurrent, ResourceState.ShaderWrite, ResourceState.ShaderRead);
            cmd.TransitionTexture(_quarterDepth!, ResourceState.ShaderWrite, ResourceState.ShaderRead);
            cmd.TransitionTexture(_quarterAccum!, ResourceState.Undefined, ResourceState.ShaderWrite);

            // --- Temporal ---
            _api.UpdateDescriptorSet(_temporalSet!, new[]
            {
                Sampled(0, _quarterCurrent.SampledView),
                Sampled(1, _quarterHistory!.SampledView),
                Sampled(2, _quarterDepth!.SampledView),
                Storage(3, _quarterAccum!.StorageView)
            });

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

            cmd.BindComputePipeline(_temporalPipeline!);
            cmd.BindDescriptorSet(PipelineBindPoint.Compute, _temporalPipeline!, 0, _temporalSet!);
            cmd.PushConstants(_temporalPipeline!, ShaderStage.Compute, 0, (uint)sizeof(TemporalPush), &tPush);
            cmd.Dispatch(((uint)_quarterW + 7) / 8, ((uint)_quarterH + 7) / 8, 1);

            // Copy accum -> history for next frame.
            cmd.TransitionTexture(_quarterAccum!, ResourceState.ShaderWrite, ResourceState.TransferSrc);
            cmd.TransitionTexture(_quarterHistory!, ResourceState.ShaderRead, ResourceState.TransferDst);
            cmd.CopyTextureSubresource(_quarterAccum!, 0, 0, _quarterHistory!, 0, 0);
            cmd.TransitionTexture(_quarterAccum!, ResourceState.TransferSrc, ResourceState.ShaderRead);
            cmd.TransitionTexture(_quarterHistory!, ResourceState.TransferDst, ResourceState.ShaderRead);

            _prevViewProj = viewProj;
            _historyValid = true;
        }

        /// <summary>Composite temporally accumulated clouds over HDR color (after skybox).</summary>
        public void RecordComposite(CommandBuffer cmd, Texture hdrTexture, TextureView hdrView)
        {
            if (!_pipelinesReady || !_historyValid || _quarterAccum == null)
                return;

            _api.UpdateDescriptorSet(_compositeSet!, new[]
            {
                Storage(0, hdrView),
                Sampled(1, _quarterAccum.SampledView)
            });

            cmd.TransitionTexture(hdrTexture, ResourceState.Undefined, ResourceState.ShaderWrite);
            cmd.BindComputePipeline(_compositePipeline!);
            cmd.BindDescriptorSet(PipelineBindPoint.Compute, _compositePipeline!, 0, _compositeSet!);
            cmd.Dispatch(((uint)_fullW + 7) / 8, ((uint)_fullH + 7) / 8, 1);
            cmd.TransitionTexture(hdrTexture, ResourceState.ShaderWrite, ResourceState.ShaderRead);
        }

        public void Dispose()
        {
            _quarterCurrent?.Dispose();
            _quarterDepth?.Dispose();
            _quarterAccum?.Dispose();
            _quarterHistory?.Dispose();
            _shadowMap?.Dispose();
            _density?.Dispose();
            _blueNoise?.Dispose();

            _bakePipeline?.Dispose();
            _raymarchPipeline?.Dispose();
            _temporalPipeline?.Dispose();
            _compositePipeline?.Dispose();
            _shadowProjectPipeline?.Dispose();

            _bakeLayout?.Dispose();
            _raymarchLayout?.Dispose();
            _temporalLayout?.Dispose();
            _compositeLayout?.Dispose();
            _shadowProjectLayout?.Dispose();

            DescriptorPoolDX12.ReleaseSet(_bakeSet);
            DescriptorPoolDX12.ReleaseSet(_raymarchSet);
            DescriptorPoolDX12.ReleaseSet(_temporalSet);
            DescriptorPoolDX12.ReleaseSet(_compositeSet);
            DescriptorPoolDX12.ReleaseSet(_shadowProjectSet);

            _pool?.Dispose();
            _sampler?.Dispose();
        }
    }
}
