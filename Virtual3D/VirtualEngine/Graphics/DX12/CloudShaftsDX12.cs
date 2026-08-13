using System;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;

namespace Virtual3D.Graphics.DX12
{
    /// <summary>
    /// DX12 volumetric cloud light shafts: a per-pixel forward raymarch through open
    /// air that samples the existing cloud shadow cookie (a real light-space
    /// transmittance map baked from the actual cloud density volume) at each 3D
    /// sample point. Mirrors <see cref="Virtual3D.Draw.VulkanCloudShafts"/> exactly
    /// (same maths) - no separate screen-space mask, no temporal accumulation to
    /// ghost. The cookie is bound through a small private descriptor set/CBV owned
    /// by this class (DX12 has no shared froxel/ground-apply consumer yet, so there
    /// is no need to touch the deferred lighting shadow set).
    /// </summary>
    public sealed unsafe class CloudShaftsDX12 : IDisposable
    {
        private const int ScaleDiv = 2;

        private readonly GraphicsAPIDX12 _api;
        private bool _ready;

        private Sampler? _sampler;
        private DescriptorPool? _pool;
        private DescriptorSetLayout? _marchSetLayout;
        private DescriptorSetLayout? _cookieSetLayout;
        private DescriptorSetLayout? _resolveSetLayout;
        private PipelineState? _marchPipeline;
        private PipelineState? _resolvePipeline;
        private DescriptorSet? _marchSet;
        private DescriptorSet? _cookieSet;
        private DescriptorSet? _resolveSet;

        private GPUBuffer? _cookieParamsBuffer;
        private Texture? _dummyCookie;
        private Texture? _march;
        private int _shaftW, _shaftH;

        [StructLayout(LayoutKind.Sequential)]
        private struct MarchPush
        {
            public Matrix4 InvView;
            public Matrix4 InvProj;
            public Vector3 CamPos; public float NearPlane;
            public Vector3 SunDirFar; public float MaxMarchDistance;
            public Vector3 SunColor; public float Intensity;
            public float CookieContrast, PhaseG, HazeSigma, ParamsPad;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ResolvePush
        {
            public Vector2 Resolution;
            public float NearPlane;
            public float FarPlane;
        }

        [StructLayout(LayoutKind.Explicit, Size = 48)]
        private struct CloudShadowParams
        {
            [FieldOffset(0)] public Vector3 Center;
            [FieldOffset(12)] public float Strength;
            [FieldOffset(16)] public Vector3 HalfExtents;
            [FieldOffset(28)] public float Pad0;
            [FieldOffset(32)] public Vector3 SunDir;
            [FieldOffset(44)] public float Pad1;
        }

        public CloudShaftsDX12(GraphicsAPIDX12 api)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            try
            {
                InitPipelines();
                _ready = true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CloudShafts/DX12] Init failed: {ex.Message}");
                _ready = false;
            }
        }

        public bool Ready => _ready;

        private void InitPipelines()
        {
            _sampler = _api.CreateSampler(SamplerDesc.LinearClamp);

            _marchSetLayout = _api.CreateDescriptorSetLayout(new[]
            {
                new DescriptorBinding { Binding = 0, Type = DescriptorType.StorageImage, Count = 1, Stages = ShaderStage.Compute },
                new DescriptorBinding { Binding = 1, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
            });
            _cookieSetLayout = _api.CreateDescriptorSetLayout(new[]
            {
                new DescriptorBinding { Binding = 0, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                new DescriptorBinding { Binding = 1, Type = DescriptorType.UniformBuffer, Count = 1, Stages = ShaderStage.Compute },
            });
            _resolveSetLayout = _api.CreateDescriptorSetLayout(new[]
            {
                new DescriptorBinding { Binding = 0, Type = DescriptorType.StorageImage, Count = 1, Stages = ShaderStage.Compute },
                new DescriptorBinding { Binding = 1, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                new DescriptorBinding { Binding = 2, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
            });

            _pool = _api.CreateDescriptorPool(new DescriptorPoolDesc
            {
                MaxSets = 8,
                PoolSizes = new[]
                {
                    new DescriptorPoolSize { Type = DescriptorType.StorageImage, Count = 8 },
                    new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, Count = 8 },
                    new DescriptorPoolSize { Type = DescriptorType.UniformBuffer, Count = 4 },
                }
            });

            _marchPipeline = _api.CreateComputePipeline(new ComputePipelineDesc
            {
                CS = _api.CreateShaderModule(DX12ShaderCompiler.LoadOrCompile("cloud_shaft_march.comp.hlsl", DX12ShaderCompiler.ShaderKind.Compute)),
                SetLayouts = new[] { _marchSetLayout, _cookieSetLayout },
                PushConstants = new[] { new PushConstantRangeDesc { Stages = ShaderStage.Compute, Offset = 0, Size = (uint)sizeof(MarchPush) } }
            });
            _resolvePipeline = _api.CreateComputePipeline(new ComputePipelineDesc
            {
                CS = _api.CreateShaderModule(DX12ShaderCompiler.LoadOrCompile("cloud_shaft_resolve.comp.hlsl", DX12ShaderCompiler.ShaderKind.Compute)),
                SetLayouts = new[] { _resolveSetLayout },
                PushConstants = new[] { new PushConstantRangeDesc { Stages = ShaderStage.Compute, Offset = 0, Size = (uint)sizeof(ResolvePush) } }
            });

            _marchSet = _pool.Allocate(_marchSetLayout);
            _cookieSet = _pool.Allocate(_cookieSetLayout);
            _resolveSet = _pool.Allocate(_resolveSetLayout);

            // DX12 CBVs require SizeInBytes to be a multiple of 256; the HAL rounds the
            // descriptor range up, so the underlying buffer must be at least that large.
            const ulong cookieCbvBytes = 256;
            _cookieParamsBuffer = _api.CreateBuffer(cookieCbvBytes, GPUBufferUsage.Uniform, GPUMemoryUsage.HostVisible);

            _dummyCookie = _api.CreateTexture(new TextureDesc
            {
                Width = 1, Height = 1, Depth = 1, MipLevels = 1, ArrayLayers = 1,
                Format = GPUFormat.R16Sfloat,
                Usage = TextureUsage.Sampled,
                Dimension = TextureDimension.Tex2D
            });

            Console.WriteLine("[CloudShafts/DX12] Ready (volumetric raymarch via cloud shadow cookie).");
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

        private void EnsureShaftTargets(int fullW, int fullH)
        {
            int w = Math.Max(1, fullW / ScaleDiv);
            int h = Math.Max(1, fullH / ScaleDiv);
            if (_march != null && _shaftW == w && _shaftH == h)
                return;

            _march?.Dispose();
            _shaftW = w;
            _shaftH = h;
            _march = _api.CreateTexture(new TextureDesc
            {
                Width = (uint)w,
                Height = (uint)h,
                Depth = 1,
                MipLevels = 1,
                ArrayLayers = 1,
                Format = GPUFormat.R16G16B16A16Sfloat,
                Usage = TextureUsage.Sampled | TextureUsage.Storage,
                Dimension = TextureDimension.Tex2D
            });
        }

        public void Record(
            CommandBuffer cmd,
            Texture hdrTexture,
            TextureView hdrView,
            TextureView linearDepthView,
            Texture? cloudShadowMap,
            bool cloudShadowReady,
            Vector3 cloudShadowCenter,
            Vector3 cloudShadowHalfExtents,
            Vector3 cloudShadowSunDir,
            float cloudShadowStrength,
            Matrix4 invView,
            Matrix4 invProj,
            Vector3 camPos,
            float nearPlane,
            float farPlane,
            Vector3 sunDirToward,
            Vector3 sunColor,
            float intensity,
            float cookieContrast,
            float phaseG,
            float hazeSigma,
            float maxMarchDistance,
            int renderWidth,
            int renderHeight)
        {
            if (!Ready || intensity < 1e-4f)
                return;
            if (renderWidth <= 0 || renderHeight <= 0)
                return;

            EnsureShaftTargets(renderWidth, renderHeight);
            if (_march == null)
                return;

            bool cookieReady = cloudShadowReady && cloudShadowMap != null;
            TextureView cookieView = cookieReady ? cloudShadowMap!.SampledView : _dummyCookie!.SampledView;
            float effectiveStrength = cookieReady ? cloudShadowStrength : 0f;

            var cookieParams = new CloudShadowParams
            {
                Center = cloudShadowCenter,
                Strength = effectiveStrength,
                HalfExtents = cloudShadowHalfExtents,
                SunDir = cloudShadowSunDir.LengthSquared > 1e-8f ? Vector3.Normalize(cloudShadowSunDir) : new Vector3(0, 1, 0)
            };
            _cookieParamsBuffer!.Write(0, &cookieParams, (ulong)sizeof(CloudShadowParams));

            _api.UpdateDescriptorSet(_cookieSet!, new[]
            {
                Sampled(0, cookieView),
                new DescriptorWrite
                {
                    Binding = 1,
                    Type = DescriptorType.UniformBuffer,
                    Buffer = _cookieParamsBuffer,
                    BufferRange = _cookieParamsBuffer.SizeBytes
                }
            });

            cmd.TransitionTexture(_march, ResourceState.Undefined, ResourceState.ShaderWrite);
            _api.UpdateDescriptorSet(_marchSet!, new[]
            {
                Storage(0, _march.StorageView),
                Sampled(1, linearDepthView)
            });

            var marchPush = new MarchPush
            {
                InvView = invView,
                InvProj = invProj,
                CamPos = camPos,
                NearPlane = nearPlane,
                SunDirFar = sunDirToward,
                MaxMarchDistance = Math.Max(maxMarchDistance, 100f),
                SunColor = sunColor,
                Intensity = intensity,
                CookieContrast = Math.Max(cookieContrast, 1f),
                PhaseG = Math.Clamp(phaseG, 0f, 0.95f),
                HazeSigma = Math.Max(hazeSigma, 0f),
                ParamsPad = 0f
            };

            cmd.BindComputePipeline(_marchPipeline!);
            cmd.BindDescriptorSet(PipelineBindPoint.Compute, _marchPipeline!, 0, _marchSet!);
            cmd.BindDescriptorSet(PipelineBindPoint.Compute, _marchPipeline!, 1, _cookieSet!);
            cmd.PushConstants(_marchPipeline!, ShaderStage.Compute, 0, (uint)sizeof(MarchPush), &marchPush);
            cmd.Dispatch(((uint)_shaftW + 7u) / 8u, ((uint)_shaftH + 7u) / 8u, 1);
            cmd.TransitionTexture(_march, ResourceState.ShaderWrite, ResourceState.ShaderRead);

            _api.UpdateDescriptorSet(_resolveSet!, new[]
            {
                Storage(0, hdrView),
                Sampled(1, _march.SampledView),
                Sampled(2, linearDepthView)
            });

            var resolvePush = new ResolvePush
            {
                Resolution = new Vector2(renderWidth, renderHeight),
                NearPlane = nearPlane,
                FarPlane = farPlane
            };

            cmd.TransitionTexture(hdrTexture, ResourceState.Undefined, ResourceState.ShaderWrite);
            cmd.BindComputePipeline(_resolvePipeline!);
            cmd.BindDescriptorSet(PipelineBindPoint.Compute, _resolvePipeline!, 0, _resolveSet!);
            cmd.PushConstants(_resolvePipeline!, ShaderStage.Compute, 0, (uint)sizeof(ResolvePush), &resolvePush);
            cmd.Dispatch(((uint)renderWidth + 7u) / 8u, ((uint)renderHeight + 7u) / 8u, 1);
            cmd.TransitionTexture(hdrTexture, ResourceState.ShaderWrite, ResourceState.ShaderRead);
        }

        public void Dispose()
        {
            _march?.Dispose();
            _dummyCookie?.Dispose();
            _cookieParamsBuffer?.Dispose();

            _marchPipeline?.Dispose();
            _resolvePipeline?.Dispose();
            _marchSetLayout?.Dispose();
            _cookieSetLayout?.Dispose();
            _resolveSetLayout?.Dispose();

            DescriptorPoolDX12.ReleaseSet(_marchSet);
            DescriptorPoolDX12.ReleaseSet(_cookieSet);
            DescriptorPoolDX12.ReleaseSet(_resolveSet);

            _pool?.Dispose();
            _sampler?.Dispose();
        }
    }
}
