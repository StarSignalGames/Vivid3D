using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.ECS;
using Virtual3D.Graphics;
using Virtual3D.World;

namespace Virtual3D.Graphics.DX12
{
    /// <summary>
    /// DX12 deferred raster parity slice:
    /// vis-style GBuffer → shadows → cluster generate/cull → clustered lighting (+IBL) → GTAO → SSR → tonemap.
    /// </summary>
    public unsafe sealed partial class RasterManagerDX12 : IRasterManager
    {
        private const int MaxLights = 16;
        private const int MaxShadowMaps = 16;
        private const int ClusterZ = 24;
        private const int MaxLightsPerCluster = 32; // Match VulkanRasterManager.ClusterMaxLightsPerCluster.

        // Explicit offsets match HLSL packoffset(cN). Do NOT use Sequential+Vector3 —
        // OpenTK / CLR padding can desync map indices from the shader and leave
        // roughness at the Assimp shininess fallback (~mirror).
        [StructLayout(LayoutKind.Explicit, Size = 256)]
        private struct GBufferPush
        {
            [FieldOffset(0)] public Matrix4 MVP;
            [FieldOffset(64)] public Matrix4 ModelView;
            [FieldOffset(128)] public Matrix4 NormalMV;
            // c12: albedo.xyz + roughness
            [FieldOffset(192)] public float AlbedoX;
            [FieldOffset(196)] public float AlbedoY;
            [FieldOffset(200)] public float AlbedoZ;
            [FieldOffset(204)] public float Roughness;
            // c13: metallic, ao, instanceId, flags
            [FieldOffset(208)] public float Metallic;
            [FieldOffset(212)] public float AO;
            [FieldOffset(216)] public uint InstanceId;
            [FieldOffset(220)] public uint Flags;
            // c14–c15: bindless map indices
            [FieldOffset(224)] public int AlbedoMapIdx;
            [FieldOffset(228)] public int NormalMapIdx;
            [FieldOffset(232)] public int MetallicMapIdx;
            [FieldOffset(236)] public int RoughnessMapIdx;
            [FieldOffset(240)] public int AOMapIdx;
            [FieldOffset(244)] public int MaterialFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ShadowPush
        {
            public Matrix4 MVP;
            public Matrix4 Model;
            public Vector3 LightPos;
            public float FarPlane;
            public int LightType;
            public int Pad0;
            public int Pad1;
            public int Pad2;
        }

        /// <summary>Matches shadow_vsm_tile.*.hlsl (256 B root CBV) — bias applied in VS like Vulkan shadow_bf.</summary>
        [StructLayout(LayoutKind.Explicit, Size = 256)]
        private struct VsmTileShadowPush
        {
            [FieldOffset(0)] public Matrix4 Model;
            [FieldOffset(64)] public Matrix4 View;
            [FieldOffset(128)] public Matrix4 Proj;
            [FieldOffset(192)] public Vector3 LightPos;
            [FieldOffset(204)] public float FarPlane;
            [FieldOffset(208)] public ulong VertexAddressPad;
            [FieldOffset(216)] public int AlbedoMapIdx;
            [FieldOffset(220)] public int LightType;
            [FieldOffset(224)] public Vector4 AlbedoColor;
            [FieldOffset(240)] public int VsmTilePass;
            [FieldOffset(244)] public uint VsmVirtTileXY;
            [FieldOffset(248)] public uint VsmVirtualParams;
        }

        // Must stay 256 bytes — matches HLSL c0–c15. Do NOT put fields past 256:
        // zeroed trailing bytes made PrefFilterHeapIdx==0 and SampleLevel hit the wrong SRV.
        [StructLayout(LayoutKind.Explicit, Size = 256)]
        private struct ClusterPush
        {
            [FieldOffset(0)] public Matrix4 InverseProjection;
            [FieldOffset(64)] public Matrix4 View;
            [FieldOffset(128)] public Matrix4 InverseView;
            [FieldOffset(192)] public Vector3 CamPos;
            [FieldOffset(204)] public float Near;
            [FieldOffset(208)] public float Far;
            [FieldOffset(212)] public int LightCount;
            [FieldOffset(212)] public float EnvironmentIntensity;
            [FieldOffset(216)] public Vector2 Resolution;
            [FieldOffset(224)] public Vector2 Jitter;
            // When FroxelGridZ<=0 these are unused by froxel — pack IBL bindless heap indices.
            [FieldOffset(232)] public float VolNear;
            [FieldOffset(236)] public float VolFar;
            [FieldOffset(240)] public int GridX;
            [FieldOffset(244)] public int GridY;
            [FieldOffset(248)] public int GridZ;
            // <=0: no froxel. -1: roughness debug overlay (epoch 26).
            [FieldOffset(252)] public int FroxelGridZ;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GtaoPush
        {
            public Matrix4 InvProjection;
            public Vector2 FullResolution;
            public float Radius;
            public float Intensity;
            public int Quality;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TonemapPush
        {
            public float Exposure;
            public float Contrast;
            public float Saturation;
            public float Pad0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SkyboxPush
        {
            public Matrix4 Projection;
            public Matrix4 View;
            public Vector2 Resolution;
            public int FroxelGridZ;
            /// <summary>0 = cubemap, 1 = solid EnvironmentColor, 2 = Bruneton PBR sky.</summary>
            public int EnvironmentMode;
            public Vector3 EnvironmentColor;
            public float EnvironmentColorPad;
            public Vector3 SunDir;
            public float SunDiscIntensity;
            public Vector3 MoonDir;
            public float MoonDiscIntensity;
            public Vector3 MoonTint;
            public float MoonPhase;
            public float NightFactor;
            public float StarSeed;
            public float NearPlane;
            public float FarPlane;
        }

        private readonly struct MeshGpu
        {
            public readonly GPUBuffer Vbo;
            public readonly GPUBuffer Ibo;
            public readonly int IndexCount;
            public MeshGpu(GPUBuffer vbo, GPUBuffer ibo, int indexCount)
            {
                Vbo = vbo; Ibo = ibo; IndexCount = indexCount;
            }
        }

        private readonly GraphicsAPIDX12 _api;
        private readonly RenderContextDX12 _ctx;
        private readonly Dictionary<int, MeshGpu> _meshCache = new();
        private readonly Dictionary<Tex2D, int> _materialTexHeapIndex = new();
        private bool _loggedMaterialTexImport;
        private bool _loggedPbrMaps;
        private bool _loggedFloorMaps;
        private bool _loggedIblBindless;
        private bool _loggedSkyboxSkip;
        private bool _loggedPbrSkyMode;
        private bool _loggedCsmOnce;
        private bool _loggedVsmOnce;
        private bool _skyboxFilledHdr;
        private Texture? _dummySkyLut2d;
        private Matrix4 _frameView;
        private Matrix4 _frameProj;
        private float _frameNear = 0.1f;
        private float _frameFar = 1000f;

        private PipelineState? _gbufferPipeline;
        private PipelineState? _shadowPipeline;
        private PipelineState? _vsmTileShadowPipeline;
        private PipelineState? _clusterGenPipeline;
        private PipelineState? _clusterCullPipeline;
        private PipelineState? _lightingPipeline;
        private PipelineState? _gtaoPipeline;
        private PipelineState? _tonemapPipeline;
        private PipelineState? _ssrPipeline;
        private PipelineState? _skyboxPipeline;
        private PipelineState? _gizmoPipeline;
        private PipelineState? _notesPipeline;
        private PipelineState? _meshEditWirePipeline;
        private PipelineState? _meshEditLinePipeline;
        private PipelineState? _meshEditPointPipeline;
        private PipelineState? _meshEditSolidPipeline;
        private string? _pipelineShaderStamp;

        private DescriptorSetLayout? _clusterGenLayout;
        private DescriptorSetLayout? _clusterCullLayout;
        private DescriptorSetLayout? _lightingGBufferLayout;
        private DescriptorSetLayout? _lightingClusterLayout;
        private DescriptorSetLayout? _lightingShadowLayout;
        private DescriptorSetLayout? _lightingCubeLayout;
        private DescriptorSetLayout? _lightingShadow2dLayout;
        private DescriptorSetLayout? _gtaoLayout;
        private DescriptorSetLayout? _tonemapLayout;
        private DescriptorSetLayout? _ssrLayout;
        private DescriptorSetLayout? _skyboxLayout;
        private DescriptorPool? _pool;

        private DescriptorSet? _clusterGenSet;
        private DescriptorSet? _clusterCullSet;
        private DescriptorSet? _lightingGBufferSet;
        private DescriptorSet? _lightingClusterSet;
        private DescriptorSet? _lightingShadowSet;
        private DescriptorSet? _lightingCubeSet;
        private DescriptorSet? _lightingShadow2dSet;
        private DescriptorSet? _gtaoSet;
        private DescriptorSet? _tonemapSet;
        private DescriptorSet? _ssrSet;
        private DescriptorSet? _skyboxSet;

        private GPUBuffer? _lightBuffer;
        private GPUBuffer? _clusterAabb;
        private GPUBuffer? _lightIndexList;
        private GPUBuffer? _clusterLightList;
        private GPUBuffer? _globalCounter;
        private GPUBuffer? _globalCounterStaging;

        private Texture? _irradiance;
        private Texture? _prefilter;
        private Texture? _brdfLut;
        private Texture? _envCube;
        private bool _ownsIblTextures = true;
        private ulong _skyboxBoundCubeId;
        private Texture? _skyboxBoundCube;
        private Texture? _froxel;
        // Single-mip cube SRVs 0..7 — Sample() ladder (DX12 SampleLevel on cubes is unreliable).
        private TextureView? _prefMip0View;
        private TextureView? _prefMip1View;
        private TextureView? _prefMip2View;
        private TextureView? _prefMip3View;
        private TextureView? _prefMip4View;
        private TextureView? _prefMip5View;
        private TextureView? _prefMip6View;
        private TextureView? _prefMip7View;
        private Texture? _prefMipSource;
        private readonly Texture?[] _shadowMaps = new Texture?[MaxShadowMaps];
        private readonly TextureView?[] _shadowSrvs = new TextureView?[MaxShadowMaps];

        private Vector3i _gridSize;
        private bool _clustersGenerated;
        private int _lastW, _lastH;
        private bool _disposed;

        public bool SceneHasEmissive { get; private set; }
        public int LastActiveTriangleCount { get; private set; }

        public RasterManagerDX12(GraphicsAPIDX12 api, RenderContextDX12 ctx)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            _ctx = ctx ?? throw new ArgumentNullException(nameof(ctx));
            EnsureIblAndFroxel();
            InitPipelines();
        }

        private void EnsureIblAndFroxel()
        {
            // No temp irr/pref/LUT cubes — wait for IBLProcessorDX12 bake, then SyncIblFromRenderer.
            // (Creating 16×16 with 8 mips is illegal in D3D12: max MipLevels for width 16 is 5.)
            _froxel ??= _api.CreateTexture(new TextureDesc
            {
                Width = 1, Height = 1, Depth = 1, MipLevels = 1, ArrayLayers = 1,
                Format = GPUFormat.R16G16B16A16Sfloat,
                Usage = TextureUsage.Sampled,
                Dimension = TextureDimension.Tex3D
            });
        }

        /// <summary>
        /// Tiny legal descriptor fillers so the lighting PSO can bind before the HDR bake finishes.
        /// Not soft IBL — <see cref="RecordLighting"/> forces envIntensity=0 until HasRealPrefilter.
        /// </summary>
        private void EnsureMinimalIblBinders()
        {
            if (_irradiance == null || IsDisposedTexture(_irradiance))
            {
                _irradiance = _api.CreateTexture(new TextureDesc
                {
                    Width = 1, Height = 1, Depth = 1, MipLevels = 1, ArrayLayers = 6,
                    Format = GPUFormat.R16G16B16A16Sfloat,
                    Usage = TextureUsage.Sampled,
                    Dimension = TextureDimension.Cube
                });
                _ownsIblTextures = true;
            }
            bool keepPbrProbe = GameRenderer.UsesPbrSky && GetPbrSkyLightingProbe() != null
                && ReferenceEquals(_prefilter, GetPbrSkyLightingProbe());
            if (!keepPbrProbe && (_prefilter == null || IsDisposedTexture(_prefilter) || _prefilter.MipLevels < 2))
            {
                // Drop illegal/short chains; keep a 1×1×1 binder until real probe arrives.
                // Never dispose clear-sky env/pref — StripHdr owns that swap.
                if (_ownsIblTextures && _prefilter != null && !IsDisposedTexture(_prefilter)
                    && !ReferenceEquals(_prefilter, _pbrSkyEnvTex)
                    && !ReferenceEquals(_prefilter, _pbrSkyPrefTex))
                    _prefilter.Dispose();
                if (_prefilter == null || IsDisposedTexture(_prefilter)
                    || (!ReferenceEquals(_prefilter, _pbrSkyEnvTex) && !ReferenceEquals(_prefilter, _pbrSkyPrefTex)
                        && _prefilter.MipLevels < 2))
                {
                    Texture? probe = GetPbrSkyLightingProbe();
                    if (probe != null)
                    {
                        _prefilter = probe;
                        _ownsIblTextures = false;
                    }
                    else
                    {
                        _prefilter = _api.CreateTexture(new TextureDesc
                        {
                            Width = 1, Height = 1, Depth = 1, MipLevels = 1, ArrayLayers = 6,
                            Format = GPUFormat.R16G16B16A16Sfloat,
                            Usage = TextureUsage.Sampled,
                            Dimension = TextureDimension.Cube
                        });
                        _ownsIblTextures = true;
                    }
                }
                DisposePrefMipViews();
            }
            if (_brdfLut == null || IsDisposedTexture(_brdfLut))
            {
                _brdfLut = _api.CreateTexture(new TextureDesc
                {
                    Width = 1, Height = 1, Depth = 1, MipLevels = 1, ArrayLayers = 1,
                    Format = GPUFormat.R16G16Sfloat,
                    Usage = TextureUsage.Sampled,
                    Dimension = TextureDimension.Tex2D
                });
                _ownsIblTextures = true;
            }
        }

        /// <summary>
        /// Drop borrowed GameRenderer irradiance/prefilter and bind 1×1 stubs.
        /// Kept for explicit teardown; lighting no longer calls this on EnableIBL=false
        /// (prefer real probes / env fallback so asphalt ambient matches SceneView).
        /// </summary>
        private void DetachProbesToMinimalStubs()
        {
            Texture? dropIrr = null;
            Texture? dropPref = null;

            if (_irradiance != null && !IsDisposedTexture(_irradiance))
            {
                bool borrowed = !_ownsIblTextures
                    || ReferenceEquals(_irradiance, GameRenderer.IrradianceMap?.HalTexture);
                bool oversizedStub = _ownsIblTextures && (_irradiance.Width > 1 || _irradiance.Height > 1);
                if (borrowed)
                    _irradiance = null;
                else if (oversizedStub)
                {
                    dropIrr = _irradiance;
                    _irradiance = null;
                }
            }

            if (_prefilter != null && !IsDisposedTexture(_prefilter)
                && !ReferenceEquals(_prefilter, _pbrSkyEnvTex)
                && !ReferenceEquals(_prefilter, _pbrSkyPrefTex))
            {
                bool borrowed = !_ownsIblTextures
                    || ReferenceEquals(_prefilter, GameRenderer.PrefilterMap?.HalTexture);
                bool realProbe = _prefilter.Width > 1 || _prefilter.MipLevels >= 2;
                if (borrowed)
                {
                    _prefilter = null;
                    DisposePrefMipViews();
                }
                else if (realProbe)
                {
                    dropPref = _prefilter;
                    _prefilter = null;
                    DisposePrefMipViews();
                }
            }

            dropIrr?.Dispose();
            dropPref?.Dispose();
            _ownsIblTextures = false;
            EnsureMinimalIblBinders();
        }

        /// <summary>Adopt real HDR IBL maps from <see cref="GameRenderer"/> when available.
        /// Never fall back to the raw env cube for irr/pref (sharp HDR sun). Soft stubs stay until probes exist.</summary>
        private void SyncIblFromRenderer()
        {
            var env = GameRenderer.EnvironmentMap?.HalTexture;
            var irr = GameRenderer.IrradianceMap?.HalTexture;
            var pref = GameRenderer.PrefilterMap?.HalTexture;
            var lut = GameRenderer.BrdfLUT?.HalTexture;

            if (env != null && !IsDisposedTexture(env))
            {
                if (!ReferenceEquals(_envCube, env))
                    _skyboxBoundCubeId = 0;
                _envCube = env;
            }
            else if (env != null && IsDisposedTexture(env))
            {
                env = null;
            }

            // Never bind the raw env cube as irradiance/prefilter on DX12.
            // Env is a sharp HDR — SampleLevel(roughness*7) still hits the sun texel and
            // paints the whole scene red. Keep soft stubs until real probes exist (skybox
            // continues to use env separately).
            // CRITICAL: reject 1-mip "prefilters" (sky stubs). Those make mip0==mip7 and
            // kill all roughness-based softening (see prefMips=1 / same heap index logs).
            Texture? newIrr = (irr != null && !IsDisposedTexture(irr)) ? irr : null;
            Texture? newPref = (pref != null && !IsDisposedTexture(pref) && pref.MipLevels >= 2) ? pref : null;
            Texture? newLut = (lut != null && !IsDisposedTexture(lut)) ? lut : null;

            // EnableIBL gates probe lighting via LightingEnvironmentIntensityPush + DetachProbes.
            // Skybox continues to use env separately.

            if (GameRenderer.UsesPbrSky)
            {
                // SH owns diffuse; accept clear-sky pref OR env (≤256), never HDR studio (≥512).
                newIrr = null;
                if (newPref != null)
                {
                    bool isPbrProbe = (_pbrSkyPrefTex != null && ReferenceEquals(newPref, _pbrSkyPrefTex))
                        || (_pbrSkyEnvTex != null && ReferenceEquals(newPref, _pbrSkyEnvTex))
                        || (newPref.Width >= 32 && newPref.Width <= 256);
                    if (!isPbrProbe)
                        newPref = null;
                }
            }

            if (pref != null && !IsDisposedTexture(pref) && pref.MipLevels < 2)
                Console.WriteLine($"[RasterManagerDX12] Ignoring 1-mip prefilter stub ({pref.Width}x{pref.MipLevels}) — keeping prior chain.");

            if (newIrr == null && newPref == null && newLut == null)
                return;

            bool changed = false;
            Texture? oldIrr = null, oldPref = null, oldLut = null;
            if (newIrr != null && !ReferenceEquals(_irradiance, newIrr))
            {
                if (_ownsIblTextures) oldIrr = _irradiance;
                _irradiance = newIrr;
                changed = true;
            }
            if (newPref != null && !ReferenceEquals(_prefilter, newPref))
            {
                if (_ownsIblTextures) oldPref = _prefilter;
                _prefilter = newPref;
                // Force single-mip view rebuild for Sample()-based IBL ladder.
                DisposePrefMipViews();
                _loggedIblBindless = false;
                changed = true;
            }
            if (newLut != null && !ReferenceEquals(_brdfLut, newLut))
            {
                if (_ownsIblTextures) oldLut = _brdfLut;
                _brdfLut = newLut;
                changed = true;
            }

            if (!changed)
                return;

            // Dispose after swap so a failed frame never binds freed SRVs.
            if (oldIrr != null && oldIrr != newIrr) oldIrr.Dispose();
            if (oldPref != null && oldPref != newPref) oldPref.Dispose();
            if (oldLut != null && oldLut != newLut) oldLut.Dispose();

            // Only release stub ownership once real GameRenderer probes (not env-only) arrive.
            if (irr != null || pref != null || lut != null)
                _ownsIblTextures = false;

            _iblFilled = true;
            _skyboxBoundCubeId = 0;
            Console.WriteLine(
                $"[RasterManagerDX12] Bound IBL maps (irr={_irradiance?.Width}x{_irradiance?.MipLevels}mips, " +
                $"pref={_prefilter?.Width}x{_prefilter?.MipLevels}mips, lut={_brdfLut?.Width}, " +
                $"realIrr={irr != null}, realPref={pref != null}).");
            if (_prefilter != null && _prefilter.MipLevels < 2)
                Console.WriteLine("[RasterManagerDX12] WARNING: prefilter has <2 mips — specular IBL will stay mirror-sharp.");
            else if (_prefilter != null && _prefilter.MipLevels >= 8)
                Console.WriteLine("[RasterManagerDX12] Prefilter has full mip chain — SampleLevel should soften with roughness.");
        }

        private Texture EnsureShadowMap(int slot, uint res)
        {
            var existing = _shadowMaps[slot];
            if (existing != null && existing.Width == res)
                return existing;
            existing?.Dispose();
            var tex = _api.CreateTexture(new TextureDesc
            {
                Width = res, Height = res, Depth = 1, MipLevels = 1, ArrayLayers = 1,
                Format = GPUFormat.D32Sfloat,
                Usage = TextureUsage.DepthStencil | TextureUsage.Sampled,
                Dimension = TextureDimension.Tex2D
            });
            _shadowMaps[slot] = tex;
            _shadowSrvs[slot] = tex.SampledView;
            return tex;
        }

        private void EnsureClusterBuffers(uint width, uint height)
        {
            _gridSize = new Vector3i(
                Math.Max(1, (int)Math.Ceiling(width / 16.0)),
                Math.Max(1, (int)Math.Ceiling(height / 16.0)),
                ClusterZ);
            if (_lastW == (int)width && _lastH == (int)height && _clusterAabb != null)
                return;

            _clusterAabb?.Dispose();
            _lightIndexList?.Dispose();
            _clusterLightList?.Dispose();
            _globalCounter?.Dispose();

            int total = _gridSize.X * _gridSize.Y * _gridSize.Z;
            _clusterAabb = _api.CreateBuffer((ulong)(total * 32), GPUBufferUsage.Storage, GPUMemoryUsage.DeviceLocal);
            _lightIndexList = _api.CreateBuffer((ulong)(total * MaxLightsPerCluster * 4), GPUBufferUsage.Storage, GPUMemoryUsage.DeviceLocal);
            _clusterLightList = _api.CreateBuffer((ulong)(total * 8), GPUBufferUsage.Storage, GPUMemoryUsage.DeviceLocal);
            _globalCounter = _api.CreateBuffer(4, GPUBufferUsage.Storage, GPUMemoryUsage.DeviceLocal);
            _globalCounterStaging ??= _api.CreateBuffer(4, GPUBufferUsage.Staging, GPUMemoryUsage.HostVisible);
            _clustersGenerated = false;
            _lastW = (int)width;
            _lastH = (int)height;
        }

        private static VertexLayout MeshVertexLayout() => new()
        {
            Bindings = new[] { new VertexBindingDesc { Binding = 0, Stride = (uint)Vertex.SizeInBytes } },
            Attributes = new[]
            {
                new VertexAttributeDesc { Location = 0, Binding = 0, Format = GPUFormat.R32G32B32Sfloat, Offset = 0, SemanticName = "POSITION", SemanticIndex = 0 },
                new VertexAttributeDesc { Location = 1, Binding = 0, Format = GPUFormat.R32Uint, Offset = 12, SemanticName = "NORMAL", SemanticIndex = 0 },
                new VertexAttributeDesc { Location = 2, Binding = 0, Format = GPUFormat.R32G32Sfloat, Offset = 16, SemanticName = "TEXCOORD", SemanticIndex = 0 },
                new VertexAttributeDesc { Location = 3, Binding = 0, Format = GPUFormat.R32Uint, Offset = 24, SemanticName = "TANGENT", SemanticIndex = 0 },
                new VertexAttributeDesc { Location = 4, Binding = 0, Format = GPUFormat.R32Uint, Offset = 28, SemanticName = "COLOR", SemanticIndex = 0 },
                new VertexAttributeDesc { Location = 5, Binding = 0, Format = GPUFormat.R32G32B32A32Sint, Offset = 32, SemanticName = "BLENDINDICES", SemanticIndex = 0 },
                new VertexAttributeDesc { Location = 6, Binding = 0, Format = GPUFormat.R32G32B32A32Sfloat, Offset = 48, SemanticName = "BLENDWEIGHT", SemanticIndex = 0 },
            }
        };

        private void InitPipelines()
        {
            string step = "start";
            try
            {
                step = "compile shaders";
                byte[] gbVs = DX12ShaderCompiler.LoadOrCompile("gbuffer_fill.vert.hlsl", DX12ShaderCompiler.ShaderKind.Vertex, bindless: true);
                byte[] gbPs = DX12ShaderCompiler.LoadOrCompile("gbuffer_fill.frag.hlsl", DX12ShaderCompiler.ShaderKind.Fragment, bindless: true);
                byte[] shVs = DX12ShaderCompiler.LoadOrCompile("shadow_mesh.vert.hlsl", DX12ShaderCompiler.ShaderKind.Vertex);
                byte[] shPs = DX12ShaderCompiler.LoadOrCompile("shadow_mesh.frag.hlsl", DX12ShaderCompiler.ShaderKind.Fragment);
                byte[] vsmTileVs = DX12ShaderCompiler.LoadOrCompile("shadow_vsm_tile.vert.hlsl", DX12ShaderCompiler.ShaderKind.Vertex);
                byte[] vsmTilePs = DX12ShaderCompiler.LoadOrCompile("shadow_vsm_tile.frag.hlsl", DX12ShaderCompiler.ShaderKind.Fragment);
                byte[] genCs = DX12ShaderCompiler.LoadOrCompile("cluster_generate.comp.hlsl", DX12ShaderCompiler.ShaderKind.Compute);
                byte[] cullCs = DX12ShaderCompiler.LoadOrCompile("cluster_cull.comp.hlsl", DX12ShaderCompiler.ShaderKind.Compute);
                byte[] litPs = DX12ShaderCompiler.LoadOrCompile("deferred_light_clustered.frag.hlsl", DX12ShaderCompiler.ShaderKind.Fragment, bindless: true);
                byte[] fullscreenVs = DX12ShaderCompiler.LoadOrCompile("fullscreen.vert.hlsl", DX12ShaderCompiler.ShaderKind.Vertex);
                byte[] gtaoCs = DX12ShaderCompiler.LoadOrCompile("gtao.comp.hlsl", DX12ShaderCompiler.ShaderKind.Compute);
                byte[] tonemapPs = DX12ShaderCompiler.LoadOrCompile("tonemap.frag.hlsl", DX12ShaderCompiler.ShaderKind.Fragment);
                byte[] ssrCs = DX12ShaderCompiler.LoadOrCompile("cinematic_ssr.comp.hlsl", DX12ShaderCompiler.ShaderKind.Compute);
                byte[] skyVs = DX12ShaderCompiler.LoadOrCompile("skybox.vert.hlsl", DX12ShaderCompiler.ShaderKind.Vertex);
                byte[] skyPs = DX12ShaderCompiler.LoadOrCompile("skybox.frag.hlsl", DX12ShaderCompiler.ShaderKind.Fragment);
                byte[] gizmoVs = DX12ShaderCompiler.LoadOrCompile("gizmo.vert.hlsl", DX12ShaderCompiler.ShaderKind.Vertex);
                byte[] gizmoPs = DX12ShaderCompiler.LoadOrCompile("gizmo.frag.hlsl", DX12ShaderCompiler.ShaderKind.Fragment);
                byte[] editVs = DX12ShaderCompiler.LoadOrCompile("overlay_edit.vert.hlsl", DX12ShaderCompiler.ShaderKind.Vertex);

                step = "descriptor layouts/pool";
                _clusterGenLayout = _api.CreateDescriptorSetLayout(new[]
                {
                    new DescriptorBinding { Binding = 1, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Compute, Writable = true },
                });
                _clusterCullLayout = _api.CreateDescriptorSetLayout(new[]
                {
                    new DescriptorBinding { Binding = 0, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Compute, Writable = false },
                    new DescriptorBinding { Binding = 1, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Compute, Writable = false },
                    new DescriptorBinding { Binding = 2, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Compute, Writable = true },
                    new DescriptorBinding { Binding = 3, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Compute, Writable = true },
                    new DescriptorBinding { Binding = 4, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Compute, Writable = true },
                });
                _lightingGBufferLayout = _api.CreateDescriptorSetLayout(new[]
                {
                    new DescriptorBinding { Binding = 0, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Fragment },
                    new DescriptorBinding { Binding = 1, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Fragment },
                    new DescriptorBinding { Binding = 2, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Fragment },
                    new DescriptorBinding { Binding = 3, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Fragment },
                    new DescriptorBinding { Binding = 4, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Fragment },
                    new DescriptorBinding { Binding = 5, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Fragment },
                    new DescriptorBinding { Binding = 6, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Fragment },
                    new DescriptorBinding { Binding = 7, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Fragment },
                    new DescriptorBinding { Binding = 8, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Fragment },
                    // Prefilter roughness ladder mips 0..7 — Sample() + lerp ≡ VK textureLod(r*7).
                    // DX12 SampleLevel on multi-mip cubes often sticks at mip0 (mirror-sharp IBL).
                    new DescriptorBinding { Binding = 9, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Fragment },
                    new DescriptorBinding { Binding = 10, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Fragment },
                    new DescriptorBinding { Binding = 11, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Fragment },
                    new DescriptorBinding { Binding = 12, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Fragment },
                    new DescriptorBinding { Binding = 13, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Fragment },
                    new DescriptorBinding { Binding = 14, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Fragment },
                    new DescriptorBinding { Binding = 15, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Fragment },
                    new DescriptorBinding { Binding = 16, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Fragment },
                    // PBR sky SH L2 (t17) — cannot reuse Vulkan's binding 9 (pref ladder occupies t9–t16).
                    new DescriptorBinding { Binding = 17, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Fragment, Writable = false },
                });
                _lightingClusterLayout = _api.CreateDescriptorSetLayout(new[]
                {
                    new DescriptorBinding { Binding = 0, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Fragment, Writable = false },
                    new DescriptorBinding { Binding = 2, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Fragment, Writable = false },
                    new DescriptorBinding { Binding = 3, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Fragment, Writable = false },
                });
                _lightingShadowLayout = _api.CreateDescriptorSetLayout(new[]
                {
                    // space2: VSM stubs (2-6) + directional CSM (7) — matches deferred_light_clustered
                    new DescriptorBinding { Binding = 2, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Fragment, Writable = false },
                    new DescriptorBinding { Binding = 3, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Fragment, Writable = false },
                    new DescriptorBinding { Binding = 4, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Fragment },
                    new DescriptorBinding { Binding = 5, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Fragment, Writable = false },
                    new DescriptorBinding { Binding = 6, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Fragment, Writable = false },
                    new DescriptorBinding { Binding = 7, Type = DescriptorType.StorageBuffer, Count = 1, Stages = ShaderStage.Fragment, Writable = false },
                });
                _lightingCubeLayout = _api.CreateDescriptorSetLayout(new[]
                {
                    new DescriptorBinding { Binding = 0, Type = DescriptorType.CombinedImageSampler, Count = MaxShadowMaps, Stages = ShaderStage.Fragment },
                });
                _lightingShadow2dLayout = _api.CreateDescriptorSetLayout(new[]
                {
                    new DescriptorBinding { Binding = 0, Type = DescriptorType.CombinedImageSampler, Count = MaxShadowMaps, Stages = ShaderStage.Fragment },
                });
                _gtaoLayout = _api.CreateDescriptorSetLayout(new[]
                {
                    new DescriptorBinding { Binding = 0, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 1, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 2, Type = DescriptorType.StorageImage, Count = 1, Stages = ShaderStage.Compute },
                });
                _tonemapLayout = _api.CreateDescriptorSetLayout(new[]
                {
                    new DescriptorBinding { Binding = 0, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Fragment },
                    new DescriptorBinding { Binding = 1, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Fragment },
                });
                _ssrLayout = _api.CreateDescriptorSetLayout(new[]
                {
                    new DescriptorBinding { Binding = 0, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 1, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 2, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 3, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 4, Type = DescriptorType.StorageImage, Count = 1, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 5, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 6, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 7, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                });
                _skyboxLayout = _api.CreateDescriptorSetLayout(new[]
                {
                    new DescriptorBinding { Binding = 0, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Fragment },
                    new DescriptorBinding { Binding = 1, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Fragment },
                    new DescriptorBinding { Binding = 2, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Fragment },
                    new DescriptorBinding { Binding = 3, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Fragment },
                });

                _pool = _api.CreateDescriptorPool(new DescriptorPoolDesc
                {
                    MaxSets = 80,
                    PoolSizes = new[]
                    {
                        new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, Count = 256 },
                        new DescriptorPoolSize { Type = DescriptorType.StorageImage, Count = 16 },
                        new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, Count = 96 },
                    }
                });
                _clusterGenSet = _pool.Allocate(_clusterGenLayout);
                _clusterCullSet = _pool.Allocate(_clusterCullLayout);
                _lightingGBufferSet = _pool.Allocate(_lightingGBufferLayout);
                _lightingClusterSet = _pool.Allocate(_lightingClusterLayout);
                _lightingShadowSet = _pool.Allocate(_lightingShadowLayout);
                _lightingCubeSet = _pool.Allocate(_lightingCubeLayout);
                _lightingShadow2dSet = _pool.Allocate(_lightingShadow2dLayout);
                _gtaoSet = _pool.Allocate(_gtaoLayout);
                _tonemapSet = _pool.Allocate(_tonemapLayout);
                _ssrSet = _pool.Allocate(_ssrLayout);
                _skyboxSet = _pool.Allocate(_skyboxLayout);

                step = "gbuffer pipeline";
                _gbufferPipeline = _api.CreateGraphicsPipeline(new GraphicsPipelineDesc
                {
                    VS = _api.CreateShaderModule(gbVs),
                    FS = _api.CreateShaderModule(gbPs),
                    ColorFormats = new[]
                    {
                        GPUFormat.R32G32Uint,
                        GPUFormat.R16G16B16A16Sfloat,
                        GPUFormat.R16G16B16A16Sfloat,
                        GPUFormat.R16G16B16A16Sfloat
                    },
                    DepthFormat = GPUFormat.D32Sfloat,
                    HasDepth = true,
                    DepthTest = true,
                    DepthWrite = true,
                    DepthCompare = CompareOp.Less,
                    // Match Vulkan vis parity: avoid Back-face cull until DX12 winding/Y is fully aligned.
                    Cull = CullMode.None,
                    Topology = PrimitiveTopology.TriangleList,
                    Blend = BlendState.Opaque,
                    VertexLayout = MeshVertexLayout(),
                    BindlessHeapIndexing = true,
                    PushConstants = new[]
                    {
                        new PushConstantRangeDesc { Stages = ShaderStage.Vertex | ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(GBufferPush) }
                    }
                });

                step = "shadow pipeline";
                _shadowPipeline = _api.CreateGraphicsPipeline(new GraphicsPipelineDesc
                {
                    VS = _api.CreateShaderModule(shVs),
                    FS = _api.CreateShaderModule(shPs),
                    ColorFormats = Array.Empty<GPUFormat>(),
                    DepthFormat = GPUFormat.D32Sfloat,
                    HasDepth = true,
                    DepthTest = true,
                    DepthWrite = true,
                    DepthCompare = CompareOp.Less,
                    Cull = CullMode.None,
                    Topology = PrimitiveTopology.TriangleList,
                    Blend = BlendState.Opaque,
                    VertexLayout = MeshVertexLayout(),
                    PushConstants = new[]
                    {
                        new PushConstantRangeDesc { Stages = ShaderStage.Vertex | ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(ShadowPush) }
                    }
                });
                step = "vsm tile shadow pipeline";
                _vsmTileShadowPipeline = _api.CreateGraphicsPipeline(new GraphicsPipelineDesc
                {
                    VS = _api.CreateShaderModule(vsmTileVs),
                    FS = _api.CreateShaderModule(vsmTilePs),
                    ColorFormats = Array.Empty<GPUFormat>(),
                    DepthFormat = GPUFormat.D32Sfloat,
                    HasDepth = true,
                    DepthTest = true,
                    DepthWrite = true,
                    DepthCompare = CompareOp.Less,
                    Cull = CullMode.None,
                    Topology = PrimitiveTopology.TriangleList,
                    Blend = BlendState.Opaque,
                    VertexLayout = MeshVertexLayout(),
                    PushConstants = new[]
                    {
                        new PushConstantRangeDesc { Stages = ShaderStage.Vertex | ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(VsmTileShadowPush) }
                    }
                });

                step = "cluster gen pipeline";
                _clusterGenPipeline = _api.CreateComputePipeline(new ComputePipelineDesc
                {
                    CS = _api.CreateShaderModule(genCs),
                    SetLayouts = new[] { _clusterGenLayout },
                    PushConstants = new[] { new PushConstantRangeDesc { Stages = ShaderStage.Compute, Offset = 0, Size = (uint)sizeof(ClusterPush) } }
                });
                step = "cluster cull pipeline";
                _clusterCullPipeline = _api.CreateComputePipeline(new ComputePipelineDesc
                {
                    CS = _api.CreateShaderModule(cullCs),
                    SetLayouts = new[] { _clusterCullLayout },
                    PushConstants = new[] { new PushConstantRangeDesc { Stages = ShaderStage.Compute, Offset = 0, Size = (uint)sizeof(ClusterPush) } }
                });
                step = "lighting pipeline";
                _lightingPipeline = _api.CreateGraphicsPipeline(new GraphicsPipelineDesc
                {
                    VS = _api.CreateShaderModule(fullscreenVs),
                    FS = _api.CreateShaderModule(litPs),
                    SetLayouts = new[]
                    {
                        _lightingGBufferLayout,
                        _lightingClusterLayout,
                        _lightingShadowLayout,
                        _lightingCubeLayout,
                        _lightingShadow2dLayout
                    },
                    ColorFormats = new[] { GPUFormat.R16G16B16A16Sfloat },
                    Topology = PrimitiveTopology.TriangleList,
                    Cull = CullMode.None,
                    DepthTest = false,
                    DepthWrite = false,
                    Blend = BlendState.Opaque,
                    // Bindless: SampleLevel prefilter via ResourceDescriptorHeap.
                    // Clamp+linear static samplers (not Wrap+aniso) — matches Vulkan BRDF LUT clamp.
                    BindlessHeapIndexing = true,
                    BindlessWrapAnisoSamplers = false,
                    PushConstants = new[] { new PushConstantRangeDesc { Stages = ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(ClusterPush) } }
                });
                step = "gtao pipeline";
                _gtaoPipeline = _api.CreateComputePipeline(new ComputePipelineDesc
                {
                    CS = _api.CreateShaderModule(gtaoCs),
                    SetLayouts = new[] { _gtaoLayout },
                    PushConstants = new[] { new PushConstantRangeDesc { Stages = ShaderStage.Compute, Offset = 0, Size = (uint)sizeof(GtaoPush) } }
                });
                step = "tonemap pipeline";
                _tonemapPipeline = _api.CreateGraphicsPipeline(new GraphicsPipelineDesc
                {
                    VS = _api.CreateShaderModule(fullscreenVs),
                    FS = _api.CreateShaderModule(tonemapPs),
                    SetLayouts = new[] { _tonemapLayout },
                    ColorFormats = new[] { GPUFormat.R8G8B8A8Unorm },
                    Topology = PrimitiveTopology.TriangleList,
                    Cull = CullMode.None,
                    DepthTest = false,
                    DepthWrite = false,
                    Blend = BlendState.Opaque,
                    PushConstants = new[] { new PushConstantRangeDesc { Stages = ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(TonemapPush) } }
                });
                step = "ssr pipeline";
                _ssrPipeline = _api.CreateComputePipeline(new ComputePipelineDesc
                {
                    CS = _api.CreateShaderModule(ssrCs),
                    SetLayouts = new[] { _ssrLayout },
                    PushConstants = new[] { new PushConstantRangeDesc { Stages = ShaderStage.Compute, Offset = 0, Size = (uint)sizeof(CinematicSSRConstants) } }
                });
                step = "skybox pipeline";
                _skyboxPipeline = _api.CreateGraphicsPipeline(new GraphicsPipelineDesc
                {
                    VS = _api.CreateShaderModule(skyVs),
                    FS = _api.CreateShaderModule(skyPs),
                    SetLayouts = new[] { _skyboxLayout },
                    ColorFormats = new[] { GPUFormat.R16G16B16A16Sfloat },
                    DepthFormat = GPUFormat.D32Sfloat,
                    HasDepth = true,
                    DepthTest = true,
                    DepthWrite = true,
                    DepthCompare = CompareOp.LessOrEqual,
                    // Fullscreen triangle sits at z = 1. Depth clip is unused.
                    DisableDepthClip = false,
                    Topology = PrimitiveTopology.TriangleList,
                    Cull = CullMode.None,
                    Blend = BlendState.Opaque,
                    PushConstants = new[]
                    {
                        new PushConstantRangeDesc { Stages = ShaderStage.Vertex | ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(SkyboxPush) }
                    }
                });
                step = "gizmo pipeline";
                // After tonemap into SDR — same as VK (HDR+ACES washes axis RGB).
                var gizmoLayout = new VertexLayout
                {
                    Bindings = new[] { new VertexBindingDesc { Binding = 0, Stride = (uint)Vertex.SizeInBytes } },
                    Attributes = new[]
                    {
                        new VertexAttributeDesc { Location = 0, Binding = 0, Format = GPUFormat.R32G32B32Sfloat, Offset = 0, SemanticName = "POSITION", SemanticIndex = 0 },
                        new VertexAttributeDesc { Location = 4, Binding = 0, Format = GPUFormat.R8G8B8A8Unorm, Offset = 28, SemanticName = "COLOR", SemanticIndex = 0 },
                    }
                };
                _gizmoPipeline = _api.CreateGraphicsPipeline(new GraphicsPipelineDesc
                {
                    VS = _api.CreateShaderModule(gizmoVs),
                    FS = _api.CreateShaderModule(gizmoPs),
                    SetLayouts = Array.Empty<DescriptorSetLayout>(),
                    VertexLayout = gizmoLayout,
                    ColorFormats = new[] { GPUFormat.R8G8B8A8Unorm },
                    HasDepth = false,
                    DepthTest = false,
                    DepthWrite = false,
                    Topology = PrimitiveTopology.TriangleList,
                    Cull = CullMode.None,
                    Blend = BlendState.Alpha,
                    PushConstants = new[]
                    {
                        new PushConstantRangeDesc { Stages = ShaderStage.Vertex, Offset = 0, Size = 64 }
                    }
                });
                step = "notes pipeline";
                _notesPipeline = _api.CreateGraphicsPipeline(new GraphicsPipelineDesc
                {
                    VS = _api.CreateShaderModule(gizmoVs),
                    FS = _api.CreateShaderModule(gizmoPs),
                    SetLayouts = Array.Empty<DescriptorSetLayout>(),
                    VertexLayout = gizmoLayout,
                    ColorFormats = new[] { GPUFormat.R8G8B8A8Unorm },
                    DepthFormat = GPUFormat.D32Sfloat,
                    HasDepth = true,
                    DepthTest = true,
                    DepthWrite = true,
                    DepthCompare = CompareOp.Less,
                    Topology = PrimitiveTopology.TriangleList,
                    Cull = CullMode.None,
                    Blend = BlendState.Opaque,
                    PushConstants = new[]
                    {
                        new PushConstantRangeDesc { Stages = ShaderStage.Vertex, Offset = 0, Size = 64 }
                    }
                });
                step = "mesh-edit overlay pipelines";
                var editPush = new[] { new PushConstantRangeDesc { Stages = ShaderStage.Vertex, Offset = 0, Size = 64 } };
                _meshEditWirePipeline = _api.CreateGraphicsPipeline(new GraphicsPipelineDesc
                {
                    VS = _api.CreateShaderModule(editVs),
                    FS = _api.CreateShaderModule(gizmoPs),
                    SetLayouts = Array.Empty<DescriptorSetLayout>(),
                    VertexLayout = gizmoLayout,
                    ColorFormats = new[] { GPUFormat.R8G8B8A8Unorm },
                    DepthFormat = GPUFormat.D32Sfloat,
                    HasDepth = true,
                    DepthTest = true,
                    DepthWrite = false,
                    DepthCompare = CompareOp.LessOrEqual,
                    Topology = PrimitiveTopology.TriangleList,
                    PolygonMode = PolygonMode.Line,
                    Cull = CullMode.None,
                    Blend = BlendState.Opaque,
                    DepthBiasEnable = true,
                    DepthBiasConstant = -0.5f,
                    DepthBiasSlope = 0f,
                    PushConstants = editPush
                });
                _meshEditLinePipeline = _api.CreateGraphicsPipeline(new GraphicsPipelineDesc
                {
                    VS = _api.CreateShaderModule(editVs),
                    FS = _api.CreateShaderModule(gizmoPs),
                    SetLayouts = Array.Empty<DescriptorSetLayout>(),
                    VertexLayout = gizmoLayout,
                    ColorFormats = new[] { GPUFormat.R8G8B8A8Unorm },
                    DepthFormat = GPUFormat.D32Sfloat,
                    HasDepth = true,
                    DepthTest = true,
                    DepthWrite = false,
                    DepthCompare = CompareOp.LessOrEqual,
                    Topology = PrimitiveTopology.LineList,
                    Cull = CullMode.None,
                    Blend = BlendState.Opaque,
                    DepthBiasEnable = true,
                    DepthBiasConstant = -0.5f,
                    DepthBiasSlope = 0f,
                    PushConstants = editPush
                });
                _meshEditPointPipeline = _api.CreateGraphicsPipeline(new GraphicsPipelineDesc
                {
                    VS = _api.CreateShaderModule(editVs),
                    FS = _api.CreateShaderModule(gizmoPs),
                    SetLayouts = Array.Empty<DescriptorSetLayout>(),
                    VertexLayout = gizmoLayout,
                    ColorFormats = new[] { GPUFormat.R8G8B8A8Unorm },
                    DepthFormat = GPUFormat.D32Sfloat,
                    HasDepth = true,
                    DepthTest = true,
                    DepthWrite = false,
                    DepthCompare = CompareOp.LessOrEqual,
                    Topology = PrimitiveTopology.PointList,
                    Cull = CullMode.None,
                    Blend = BlendState.Opaque,
                    DepthBiasEnable = true,
                    DepthBiasConstant = -0.5f,
                    DepthBiasSlope = 0f,
                    PushConstants = editPush
                });
                _meshEditSolidPipeline = _api.CreateGraphicsPipeline(new GraphicsPipelineDesc
                {
                    VS = _api.CreateShaderModule(editVs),
                    FS = _api.CreateShaderModule(gizmoPs),
                    SetLayouts = Array.Empty<DescriptorSetLayout>(),
                    VertexLayout = gizmoLayout,
                    ColorFormats = new[] { GPUFormat.R8G8B8A8Unorm },
                    DepthFormat = GPUFormat.D32Sfloat,
                    HasDepth = true,
                    DepthTest = true,
                    DepthWrite = false,
                    DepthCompare = CompareOp.LessOrEqual,
                    Topology = PrimitiveTopology.TriangleList,
                    Cull = CullMode.None,
                    Blend = BlendState.Alpha,
                    DepthBiasEnable = true,
                    DepthBiasConstant = -0.5f,
                    DepthBiasSlope = 0f,
                    PushConstants = editPush
                });

                step = "light buffer";
                _lightBuffer ??= _api.CreateBuffer((ulong)(MaxLights * sizeof(RTLight)), GPUBufferUsage.Vertex, GPUMemoryUsage.HostVisible);
                step = "bindless vis";
                InitBindlessVisPipelines();
                step = "ibl fill";
                SyncIblFromRenderer();
                EnsureIblFilled();
                _pipelineShaderStamp = ComputePipelineShaderStamp();
                string? litHash = DX12ShaderCompiler.TryGetSourceHash("deferred_light_clustered.frag.hlsl", DX12ShaderCompiler.ShaderKind.Fragment, bindless: true);
                Console.WriteLine($"[RasterManagerDX12] Pipelines ready. SHADER_DIR={DX12ShaderCompiler.SHADER_DIR}");
                Console.WriteLine($"[RasterManagerDX12] lit hash={(litHash != null && litHash.Length >= 16 ? litHash[..16] : litHash ?? "?")}…");
                Console.WriteLine($"[RasterManagerDX12] Bindless vis ready={_bindlessReady}");
                Console.WriteLine("[RasterManagerDX12] Deferred lighting ready (IBL: wait for real 512x8 bake, no temp stubs, epoch 31).");
                Console.WriteLine($"[RasterManagerDX12] Lighting push is root CBV={(_lightingPipeline as PipelineStateDX12)?.PushConstantsAreRootCbv} size={sizeof(ClusterPush)}");
                Console.WriteLine($"[RasterManagerDX12] GBuffer push is root CBV={(_gbufferPipeline as PipelineStateDX12)?.PushConstantsAreRootCbv} size={sizeof(GBufferPush)}");
                if (_gbufferPipeline is PipelineStateDX12 gbDx && !gbDx.PushConstantsAreRootCbv)
                    Console.WriteLine("[RasterManagerDX12] FATAL: GBuffer push must be root CBV — map indices sit past byte 128 and will be truncated.");
                Console.WriteLine($"[RasterManagerDX12] GBufferPush Roughness@204 RoughMapIdx@236 (expected)");
                Console.WriteLine("[RasterManagerDX12] Expect: SampleLevel(roughness*7) with real GBuffer (epoch 39).");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[RasterManagerDX12] Pipeline init failed at '{step}': {ex.GetType().Name}: {ex.Message}");
                try { _api.DumpDebugMessages($"PipelineInit:{step}"); } catch { /* best effort */ }
            }
        }

        private static string ComputePipelineShaderStamp()
        {
            // Core deferred IBL path — if any of these change, PSOs must be rebuilt.
            // (RasterManager lives for the whole editor session; play-mode restart alone does not.)
            string? lit = DX12ShaderCompiler.TryGetSourceHash("deferred_light_clustered.frag.hlsl", DX12ShaderCompiler.ShaderKind.Fragment, bindless: true);
            string? gb = DX12ShaderCompiler.TryGetSourceHash("gbuffer_fill.frag.hlsl", DX12ShaderCompiler.ShaderKind.Fragment, bindless: true);
            string? gbVs = DX12ShaderCompiler.TryGetSourceHash("gbuffer_fill.vert.hlsl", DX12ShaderCompiler.ShaderKind.Vertex, bindless: true);
            string? fs = DX12ShaderCompiler.TryGetSourceHash("fullscreen.vert.hlsl", DX12ShaderCompiler.ShaderKind.Vertex);
            string? skyVs = DX12ShaderCompiler.TryGetSourceHash("skybox.vert.hlsl", DX12ShaderCompiler.ShaderKind.Vertex);
            string? skyPs = DX12ShaderCompiler.TryGetSourceHash("skybox.frag.hlsl", DX12ShaderCompiler.ShaderKind.Fragment);
            string? visVs = DX12ShaderCompiler.TryGetSourceHash("vis_mesh.vert.hlsl", DX12ShaderCompiler.ShaderKind.Vertex);
            string? visPs = DX12ShaderCompiler.TryGetSourceHash("vis_mesh.frag.hlsl", DX12ShaderCompiler.ShaderKind.Fragment);
            string? resolvePs = DX12ShaderCompiler.TryGetSourceHash("vis_resolve_simple.frag.hlsl", DX12ShaderCompiler.ShaderKind.Fragment, bindless: true);
            string? gizmoVs = DX12ShaderCompiler.TryGetSourceHash("gizmo.vert.hlsl", DX12ShaderCompiler.ShaderKind.Vertex);
            string? gizmoPs = DX12ShaderCompiler.TryGetSourceHash("gizmo.frag.hlsl", DX12ShaderCompiler.ShaderKind.Fragment);
            string? vsmTileVs = DX12ShaderCompiler.TryGetSourceHash("shadow_vsm_tile.vert.hlsl", DX12ShaderCompiler.ShaderKind.Vertex);
            string? vsmTilePs = DX12ShaderCompiler.TryGetSourceHash("shadow_vsm_tile.frag.hlsl", DX12ShaderCompiler.ShaderKind.Fragment);
            string? vsmMark = DX12ShaderCompiler.TryGetSourceHash("vsm_mark.comp.hlsl", DX12ShaderCompiler.ShaderKind.Compute);
            return $"{lit}|{gb}|{gbVs}|{fs}|{skyVs}|{skyPs}|{visVs}|{visPs}|{resolvePs}|{gizmoVs}|{gizmoPs}|{vsmTileVs}|{vsmTilePs}|{vsmMark}";
        }

        private void ReloadPipelinesIfShadersChanged()
        {
            string stamp = ComputePipelineShaderStamp();
            if (_pipelineShaderStamp == null)
            {
                _pipelineShaderStamp = stamp;
                return;
            }
            if (string.Equals(_pipelineShaderStamp, stamp, StringComparison.Ordinal))
                return;

            Console.WriteLine("[RasterManagerDX12] HLSL sources changed — disposing & rebuilding graphics pipelines (hot-reload).");
            DisposePipelinesAndLayouts();
            InitPipelines();
            _pipelineShaderStamp = stamp;
            _loggedIblBindless = false;
            _loggedFloorMaps = false;
        }

        private void DisposePipelinesAndLayouts()
        {
            // Bindless sets live in _pool — tear them down before disposing the pool so reinit reallocates.
            DisposeBindlessVis(disposeMeshCaches: false);
            DisposeForwardResources();

            _ssrPipeline?.Dispose(); _ssrPipeline = null;
            _tonemapPipeline?.Dispose(); _tonemapPipeline = null;
            _skyboxPipeline?.Dispose(); _skyboxPipeline = null;
            _gizmoPipeline?.Dispose(); _gizmoPipeline = null;
            _notesPipeline?.Dispose(); _notesPipeline = null;
            _meshEditWirePipeline?.Dispose(); _meshEditWirePipeline = null;
            _meshEditLinePipeline?.Dispose(); _meshEditLinePipeline = null;
            _meshEditPointPipeline?.Dispose(); _meshEditPointPipeline = null;
            _meshEditSolidPipeline?.Dispose(); _meshEditSolidPipeline = null;
            _gtaoPipeline?.Dispose(); _gtaoPipeline = null;
            _lightingPipeline?.Dispose(); _lightingPipeline = null;
            _clusterCullPipeline?.Dispose(); _clusterCullPipeline = null;
            _clusterGenPipeline?.Dispose(); _clusterGenPipeline = null;
            _shadowPipeline?.Dispose(); _shadowPipeline = null;
            _vsmTileShadowPipeline?.Dispose(); _vsmTileShadowPipeline = null;
            _gbufferPipeline?.Dispose(); _gbufferPipeline = null;

            // ReleaseSet BEFORE nulling — AllocateContiguous bump never reclaims without free-list runs.
            DescriptorPoolDX12.ReleaseSet(_clusterGenSet);
            DescriptorPoolDX12.ReleaseSet(_clusterCullSet);
            DescriptorPoolDX12.ReleaseSet(_lightingGBufferSet);
            DescriptorPoolDX12.ReleaseSet(_lightingClusterSet);
            DescriptorPoolDX12.ReleaseSet(_lightingShadowSet);
            DescriptorPoolDX12.ReleaseSet(_lightingCubeSet);
            DescriptorPoolDX12.ReleaseSet(_lightingShadow2dSet);
            DescriptorPoolDX12.ReleaseSet(_gtaoSet);
            DescriptorPoolDX12.ReleaseSet(_tonemapSet);
            DescriptorPoolDX12.ReleaseSet(_ssrSet);
            DescriptorPoolDX12.ReleaseSet(_skyboxSet);
            _clusterGenSet = null;
            _clusterCullSet = null;
            _lightingGBufferSet = null;
            _lightingClusterSet = null;
            _lightingShadowSet = null;
            _lightingCubeSet = null;
            _lightingShadow2dSet = null;
            _gtaoSet = null;
            _tonemapSet = null;
            _ssrSet = null;
            _skyboxSet = null;

            _pool?.Dispose(); _pool = null;
            _ssrLayout?.Dispose(); _ssrLayout = null;
            _tonemapLayout?.Dispose(); _tonemapLayout = null;
            _skyboxLayout?.Dispose(); _skyboxLayout = null;
            _gtaoLayout?.Dispose(); _gtaoLayout = null;
            _lightingShadow2dLayout?.Dispose(); _lightingShadow2dLayout = null;
            _lightingCubeLayout?.Dispose(); _lightingCubeLayout = null;
            _lightingShadowLayout?.Dispose(); _lightingShadowLayout = null;
            _lightingClusterLayout?.Dispose(); _lightingClusterLayout = null;
            _lightingGBufferLayout?.Dispose(); _lightingGBufferLayout = null;
            _clusterCullLayout?.Dispose(); _clusterCullLayout = null;
            _clusterGenLayout?.Dispose(); _clusterGenLayout = null;
        }

        public void RenderFrame(CommandBuffer cmd, ECSRegistry? registry, in Matrix4 view, in Matrix4 proj, Vector3 camPos, float near, float far, bool enableGtao, bool enableSsr)
        {
            ReloadPipelinesIfShadersChanged();

            var gb = _ctx.Deferred;
            _ctx.CurrentCamPos = camPos;
            LastActiveTriangleCount = 0;
            EnsureClusterBuffers(gb.Width, gb.Height);
            // PBR sky LUT/IBL bake runs in PreparePbrSky() before this ExecuteImmediate.
            SyncIblFromRenderer();
            EnsureIblFilled();
            _frameView = view;
            _frameProj = proj;
            _frameNear = near;
            _frameFar = far;

            var zRemap = new Matrix4(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0.5f, 0, 0, 0, 0.5f, 1);
            var vulkanProj = proj * zRemap;
            if (registry != null)
                UploadLightsAndShadows(cmd, registry, camPos, view, vulkanProj, near, far);

            // Bindless vis → resolve required (classic GBuffer kept for reference, not used as fallback).
            if (registry != null)
            {
                if (!_bindlessReady)
                    throw new InvalidOperationException(
                        "[RasterManagerDX12] Bindless vis+resolve is required but pipelines are not ready.");
                if (!TryRecordBindlessVisAndResolve(cmd, registry, in view, in vulkanProj))
                    throw new InvalidOperationException(
                        "[RasterManagerDX12] Vis+resolve failed (recording returned false).");
            }

            if (enableGtao && _gtaoPipeline != null)
                RecordGtao(cmd, in vulkanProj);
            else
                ClearGtaoToOne(cmd);

            var invView = Matrix4.Invert(view);
            var invProj = Matrix4.Invert(vulkanProj);

            if (!GameRenderer.EmissiveBloomDebugViewActive)
                RecordCloudPrepare(cmd);

            // VSM after G-buffer depth is ready (matches VulkanRasterManager order).
            if (registry != null && Dx12VsmEnabled && _vsmShadowLightCount > 0)
                RenderVsmPipelineECS(cmd, registry, _vsmLightEntityIndices, invProj, invView, Vector2.Zero);

            RecordClusters(cmd, in view, in vulkanProj, camPos, near, far);
            RecordPbrSkyDiffuseSh(cmd);
            RecordLighting(cmd, in view, in vulkanProj, camPos, near, far);
            if (registry != null)
                RecordForwardPass(cmd, registry, in view, in vulkanProj, camPos, near, far);

            if (!GameRenderer.EmissiveBloomDebugViewActive)
                RecordCloudRaymarch(cmd, view, vulkanProj, invView, near, far);

            // Bruneton/env skybox on top of lighting sky fill (depth-tested).
            RecordSkybox(cmd, in view, in vulkanProj);

            if (!GameRenderer.EmissiveBloomDebugViewActive)
            {
                RecordCloudComposite(cmd);
                RecordCloudShafts(cmd, view, vulkanProj, invView, invProj, near, far);
            }

            if (enableSsr && _ssrPipeline != null)
                RecordSsr(cmd, in view, in vulkanProj);
            if (_tonemapPipeline != null)
            {
                RecordTonemap(cmd);
                // After tonemap into SDR so axis R/G/B stay display-referred (matches VK).
                if (!GameRenderer.EmissiveBloomDebugViewActive)
                    RecordGizmos(cmd, in view, in vulkanProj);
            }

            if (!_loggedFirstFrame)
            {
                _loggedFirstFrame = true;
                Console.WriteLine($"[RasterManagerDX12] First frame recorded ({gb.Width}x{gb.Height}, gtao={enableGtao}, ssr={enableSsr}, tris={LastActiveTriangleCount}).");
            }
        }

        private bool _loggedFirstFrame;

        private void UploadLightsAndShadows(CommandBuffer cmd, ECSRegistry registry, Vector3 camPos, in Matrix4 view, in Matrix4 vulkanProj, float near, float far)
        {
            var lights = new RTLight[MaxLights];
            for (int i = 0; i < MaxLights; i++)
                lights[i] = new RTLight { ShadowMapIdx = -1, ShadowView = Matrix4.Identity, ShadowProj = Matrix4.Identity };

            bool vsmEnabled = Dx12VsmEnabled;
            // Ensure VSM manager exists before descriptor updates so Pad2=1 never binds 1×1 stubs.
            if (vsmEnabled)
                EnsureVsmManager();

            int count = 0;
            int shadowSlot = 0;
            _vsmShadowLightCount = 0;
            _vsmLightEntityIndices.Clear();

            // Pass 1: assign ShadowMapIdx slots (matches Vulkan PreUpdateShadowsECS).
            int maxSlots = vsmEnabled ? Math.Min(MaxShadowMaps, (int)VsmSettings.MaxLights) : MaxShadowMaps;
            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (!registry.EntityActive[i] || (registry.ComponentMask[i] & ECSRegistry.MaskLight) == 0)
                    continue;
                ref var light = ref registry.Lights[i];
                if (light.Intensity <= 1e-5f)
                    continue;
                light.ShadowMapIdx = -1;
                light.ShadowView = Matrix4.Identity;
                light.ShadowProj = Matrix4.Identity;
                if (light.CastShadows && shadowSlot < maxSlots)
                {
                    light.ShadowMapIdx = shadowSlot++;
                    // VSM vs traditional — matches UsesDx12Vsm (Vulkan VsmPointLightsOnly parity).
                    bool usesVsm = UsesDx12Vsm(light.Type);
                    if (usesVsm)
                    {
                        _vsmShadowLightCount++;
                        _vsmLightEntityIndices.Add(i);
                    }
                }
            }

            shadowSlot = 0;
            for (int i = 0; i < registry.EntityCount && count < MaxLights; i++)
            {
                if (!registry.EntityActive[i] || (registry.ComponentMask[i] & ECSRegistry.MaskLight) == 0)
                    continue;
                ref var l = ref registry.Lights[i];
                if (l.Intensity <= 1e-5f)
                    continue;
                var pos = registry.Transforms[i].WorldMatrix.ExtractTranslation();
                int shadowIdx = l.ShadowMapIdx;
                Matrix4 shadowView = Matrix4.Identity;
                Matrix4 shadowProj = Matrix4.Identity;
                float invRes = 0;

                if (l.CastShadows && shadowIdx >= 0)
                {
                    uint res = (uint)EngineSettings.ResolveShadowMapPixels(
                        l.Type,
                        l.ShadowResolution > 0 ? l.ShadowResolution : 1024);
                    Vector3 lightDir = l.Direction.LengthSquared > 1e-6f ? Vector3.Normalize(l.Direction) : -Vector3.UnitZ;
                    Vector3 up = Math.Abs(Vector3.Dot(lightDir, Vector3.UnitY)) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;
                    float range = Math.Max(l.Range, 50f);
                    var zR = new Matrix4(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0.5f, 0, 0, 0, 0.5f, 1);

                    bool usesVsm = UsesDx12Vsm(l.Type);

                    if (usesVsm)
                    {
                        // VSM atlas owns depth; traditional cube/2D maps are skipped (Vulkan parity).
                        invRes = 1f / Math.Max(VsmSettings.PhysicalAtlasRes, 1u);
                        if (!_loggedVsmOnce)
                        {
                            _loggedVsmOnce = true;
                            Console.WriteLine(
                                $"[RasterManagerDX12] VSM active (atlas={VsmSettings.PhysicalAtlasRes}, pad2=1, pointOnly={GameRenderer.VsmPointLightsOnly}).");
                        }
                    }
                    else if (l.Type == Light3DType.Directional && GameRenderer.EnableDirectionalCSM)
                    {
                        res = (uint)Math.Clamp(
                            (int)res,
                            LightShadowQualityUtil.RetroPixels,
                            LightShadowQualityUtil.UltraPixels);
                        invRes = 1f / res;
                        RecordDirectionalCsm(cmd, registry, shadowIdx, res, lightDir, up, zR, near, far);
                        shadowView = _csmCpu[shadowIdx].CascadeViewProj0;
                        shadowProj = Matrix4.Identity;
                        if (!_loggedCsmOnce)
                        {
                            _loggedCsmOnce = true;
                            Console.WriteLine(
                                $"[RasterManagerDX12] Directional CSM active (atlas={res}, cascades={GameRenderer.DirectionalCascadeCount}, pad2=2).");
                        }
                    }
                    else if (l.Type == Light3DType.Point)
                    {
                        // Cubes only when VSM is off (EnableVirtualShadowMaps=false).
                        res = Math.Min(res, 2048u);
                        var cube = EnsureShadowCube(shadowIdx, res);
                        invRes = 1f / res;
                        RecordPointShadowCube(cmd, registry, cube, _shadowCubeFaceDsvs[shadowIdx]!, pos, Math.Max(l.Range, 1f), zR);
                    }
                    else if (l.Type == Light3DType.Directional || l.Type == Light3DType.Spot)
                    {
                        var map = EnsureShadowMap(shadowIdx, res);
                        invRes = 1f / res;
                        if (l.Type == Light3DType.Directional)
                        {
                            shadowView = Matrix4.LookAt(camPos - lightDir * range * 0.5f, camPos, up);
                            shadowProj = Matrix4.CreateOrthographic(range, range, 0.1f, range * 2f) * zR;
                        }
                        else
                        {
                            shadowView = Matrix4.LookAt(pos, pos + lightDir, up);
                            shadowProj = Matrix4.CreatePerspectiveFieldOfView(MathHelper.DegreesToRadians(Math.Max(l.OuterAngle * 2f, 1f)), 1f, 0.1f, Math.Max(l.Range, 1f)) * zR;
                        }
                        // Raster with combined VP; upload view/proj separately for Shadow2D sampling.
                        RecordShadowMap(cmd, registry, map, shadowView * shadowProj);
                    }

                    l.ShadowView = shadowView;
                    l.ShadowProj = shadowProj;
                }

                // Pad2: 0=traditional, 1=VSM, 2=CSM atlas
                int pad2 = 0;
                if (shadowIdx >= 0)
                {
                    if (l.Type == Light3DType.Directional && GameRenderer.EnableDirectionalCSM)
                        pad2 = 2;
                    else if (UsesDx12Vsm(l.Type))
                        pad2 = 1;
                }

                lights[count++] = new RTLight
                {
                    ShadowView = shadowView,
                    ShadowProj = shadowProj,
                    Position = pos,
                    Intensity = l.Intensity,
                    Color = l.Color,
                    Range = l.Range,
                    Direction = l.Direction,
                    Type = (int)l.Type,
                    InnerAngle = l.InnerAngle,
                    OuterAngle = l.OuterAngle,
                    ShadowMapIdx = shadowIdx,
                    IsVolumetric = l.EnableVolumetric ? 1 : 0,
                    HasSpecular = l.HasSpecular ? 1 : 0,
                    ShadowTexelSizeX = invRes,
                    ShadowTexelSizeY = invRes,
                    Pad2 = pad2
                };
            }

            if (_lightBuffer != null)
            {
                fixed (RTLight* p = lights)
                    _lightBuffer.Write(0, p, (ulong)(MaxLights * sizeof(RTLight)));
            }
            _forwardLightCount = count;

            UpdateShadowDescriptorSets();
        }

        private void UpdateShadowDescriptorSets()
        {
            if (_vsm != null)
            {
                UpdateVsmLightingDescriptors();
            }
            else
            {
                EnsureVsmStubs();
            }
            EnsureBuffer(ref _csmBuffer, (ulong)(MaxShadowMaps * sizeof(DirectionalCsmEntryDx)), GPUBufferUsage.Vertex);

            var fallback2d = _shadowSrvs[0] ?? EnsureShadowMap(0, 256).SampledView;
            // Tiny dummy cube so unused cube slots stay valid without a 256³ atlas alloc.
            var fallbackCube = _shadowCubeSrvs[0] ?? EnsureShadowCube(0, 4).SampledView;

            if (_lightingShadow2dSet != null)
            {
                var writes = new DescriptorWrite[MaxShadowMaps];
                for (int si = 0; si < MaxShadowMaps; si++)
                {
                    writes[si] = new DescriptorWrite
                    {
                        Binding = 0,
                        ArrayElement = (uint)si,
                        Type = DescriptorType.CombinedImageSampler,
                        ImageView = _shadowSrvs[si] ?? fallback2d,
                        Sampler = _ctx.LinearSampler,
                        ImageState = ResourceState.ShaderRead
                    };
                }
                _api.UpdateDescriptorSet(_lightingShadow2dSet, writes);
            }

            if (_lightingCubeSet != null)
            {
                var writes = new DescriptorWrite[MaxShadowMaps];
                for (int si = 0; si < MaxShadowMaps; si++)
                {
                    writes[si] = new DescriptorWrite
                    {
                        Binding = 0,
                        ArrayElement = (uint)si,
                        Type = DescriptorType.CombinedImageSampler,
                        ImageView = _shadowCubeSrvs[si] ?? fallbackCube,
                        Sampler = _ctx.LinearSampler,
                        ImageState = ResourceState.ShaderRead
                    };
                }
                _api.UpdateDescriptorSet(_lightingCubeSet, writes);
            }

            if (_lightingShadowSet != null && _vsm == null && _vsmPageStub != null && _vsmAtlasStub != null && _csmBuffer != null)
            {
                // Strides must match ShadersDX/Common/vsm_common.hlsli + directional_csm.hlsli
                const uint vsmPageStride = 16;
                const uint vsmGlobalsStride = 32;
                const uint vsmLightStride = 224; // std430 padded VsmLightDesc
                const uint vsmPointFaceStride = 128; // 2x float4x4
                _api.UpdateDescriptorSet(_lightingShadowSet, new[]
                {
                    new DescriptorWrite { Binding = 2, Type = DescriptorType.StorageBuffer, Buffer = _vsmPageStub, BufferRange = _vsmPageStub.SizeBytes, StructureStride = vsmPageStride, Writable = false },
                    new DescriptorWrite { Binding = 3, Type = DescriptorType.StorageBuffer, Buffer = _vsmLightStub!, BufferRange = _vsmLightStub!.SizeBytes, StructureStride = vsmLightStride, Writable = false },
                    new DescriptorWrite
                    {
                        Binding = 4,
                        Type = DescriptorType.CombinedImageSampler,
                        ImageView = _vsmAtlasStub.SampledView,
                        Sampler = _ctx.LinearSampler,
                        ImageState = ResourceState.ShaderRead
                    },
                    new DescriptorWrite { Binding = 5, Type = DescriptorType.StorageBuffer, Buffer = _vsmGlobalsStub!, BufferRange = _vsmGlobalsStub!.SizeBytes, StructureStride = vsmGlobalsStride, Writable = false },
                    new DescriptorWrite { Binding = 6, Type = DescriptorType.StorageBuffer, Buffer = _vsmPointFaceStub!, BufferRange = _vsmPointFaceStub!.SizeBytes, StructureStride = vsmPointFaceStride, Writable = false },
                    new DescriptorWrite { Binding = 7, Type = DescriptorType.StorageBuffer, Buffer = _csmBuffer, BufferRange = _csmBuffer.SizeBytes, StructureStride = (uint)sizeof(DirectionalCsmEntryDx), Writable = false },
                });
            }
        }

        private void RecordShadowMap(CommandBuffer cmd, ECSRegistry registry, Texture map, Matrix4 lightViewProj)
        {
            if (_shadowPipeline == null) return;
            cmd.TransitionTexture(map, ResourceState.Undefined, ResourceState.DepthAttachment);
            cmd.BeginRendering(new RenderPassDesc
            {
                Colors = Array.Empty<RenderAttachment>(),
                Depth = new RenderAttachment
                {
                    View = map.DefaultView,
                    State = ResourceState.DepthAttachment,
                    Load = LoadOp.Clear,
                    Store = StoreOp.Store,
                    Clear = ClearValue.DepthStencil(1f)
                },
                Width = map.Width,
                Height = map.Height,
                LayerCount = 1
            });
            // Positive viewport matches clustered Shadow2D ndc*0.5+0.5 sampling (same as CSM).
            cmd.SetViewport(Viewport.FromSize(map.Width, map.Height));
            cmd.SetScissor(ScissorRect.FromSize((int)map.Width, (int)map.Height));
            cmd.BindPipeline(_shadowPipeline);
            DrawShadowCasters(cmd, registry, lightViewProj);
            cmd.EndRendering();
            cmd.TransitionTexture(map, ResourceState.DepthAttachment, ResourceState.ShaderRead);
        }

        private void RecordGBuffer(CommandBuffer cmd, ECSRegistry? registry, in Matrix4 view, in Matrix4 vulkanProj)
        {
            var gb = _ctx.Deferred;
            cmd.TransitionTexture(gb.Vis, ResourceState.Undefined, ResourceState.ColorAttachment);
            cmd.TransitionTexture(gb.Albedo, ResourceState.Undefined, ResourceState.ColorAttachment);
            cmd.TransitionTexture(gb.Normal, ResourceState.Undefined, ResourceState.ColorAttachment);
            cmd.TransitionTexture(gb.Velocity, ResourceState.Undefined, ResourceState.ColorAttachment);
            cmd.TransitionTexture(gb.Depth, ResourceState.Undefined, ResourceState.DepthAttachment);

            cmd.BeginRendering(new RenderPassDesc
            {
                Colors = new[]
                {
                    new RenderAttachment { View = gb.VisView, State = ResourceState.ColorAttachment, Load = LoadOp.Clear, Store = StoreOp.Store, Clear = ClearValue.Color(0, 0, 0, 0) },
                    new RenderAttachment { View = gb.AlbedoView, State = ResourceState.ColorAttachment, Load = LoadOp.Clear, Store = StoreOp.Store, Clear = ClearValue.Color(0, 0, 0, 1) },
                    new RenderAttachment { View = gb.NormalView, State = ResourceState.ColorAttachment, Load = LoadOp.Clear, Store = StoreOp.Store, Clear = ClearValue.Color(0.5f, 0.5f, 1f, 0) },
                    new RenderAttachment { View = gb.VelocityView, State = ResourceState.ColorAttachment, Load = LoadOp.Clear, Store = StoreOp.Store, Clear = ClearValue.Color(0, 0, 0, 1) },
                },
                Depth = new RenderAttachment { View = gb.DepthView, State = ResourceState.DepthAttachment, Load = LoadOp.Clear, Store = StoreOp.Store, Clear = ClearValue.DepthStencil(1f) },
                Width = gb.Width,
                Height = gb.Height,
                LayerCount = 1
            });
            cmd.SetViewport(Viewport.FromSize(gb.Width, gb.Height));
            cmd.SetScissor(ScissorRect.FromSize((int)gb.Width, (int)gb.Height));

            if (_gbufferPipeline != null && registry != null)
            {
                cmd.BindPipeline(_gbufferPipeline);
                uint instanceId = 0;
                for (int i = 0; i < registry.EntityCount; i++)
                {
                    if (!registry.EntityActive[i] || (registry.ComponentMask[i] & ECSRegistry.MaskRenderable) == 0) continue;
                    ref var rend = ref registry.Renderables[i];
                    if (IsForwardRenderable(in rend)) continue;
                    if (rend.Mesh == null || rend.Mesh.IndexCount == 0) continue;
                    if ((registry.ComponentMask[i] & ECSRegistry.MaskTransform) == 0) continue;

                    var gpu = GetOrCreateMeshGpu(rend.Mesh);
                    var model = registry.Transforms[i].WorldMatrix;
                    var mvp = model * view * vulkanProj;
                    var modelView = model * view;
                    // Match Vulkan vis_resolve: shader does View * Transpose(Invert(model)).
                    // DX12 uploads OpenTK products as model*view / normalMatrix*view so that
                    // mul(M,v) matches GLSL (View*Model)*v under the shared byte layout.
                    var normalMatrix = Matrix4.Transpose(Matrix4.Invert(model));
                    var normalMV = normalMatrix * view;

                    Vector3 albedo = new(0.7f, 0.7f, 0.72f);
                    float metallic = 0.05f, roughness = 0.45f, ao = 1f;
                    int albedoMap = -1, normalMap = -1, metallicMap = -1, roughnessMap = -1, aoMap = -1;
                    int matFlags = 0;
                    if (rend.Material is MaterialPBR pbr)
                    {
                        albedo = pbr.AlbedoColor.Xyz;
                        metallic = pbr.Metallic;
                        roughness = pbr.Roughness;
                        ao = pbr.AO;
                        albedoMap = GetOrImportTexture(pbr.AlbedoMap);
                        normalMap = GetOrImportTexture(pbr.NormalMap);
                        metallicMap = GetOrImportTexture(pbr.MetallicMap);
                        roughnessMap = GetOrImportTexture(pbr.RoughnessMap);
                        aoMap = GetOrImportTexture(pbr.AOMap);
                        // Map replaces scalar in shader; keep factors only for missing-map fallback.
                        // Metallic default 0 is fine when a map is bound (REPLACE path).
                        if (pbr.RoughnessMap?.Path?.IndexOf("gloss", StringComparison.OrdinalIgnoreCase) >= 0)
                            matFlags |= MaterialFlags.InvertRoughness;
                        // Only invent gloss when no roughness map exists (Vulkan deferred parity).
                        else if (pbr.RoughnessMap == null && pbr.AlbedoMap?.Path != null)
                            TryBindGlossMap(pbr.AlbedoMap.Path, ref roughnessMap, ref matFlags);

                        if (pbr.RoughnessMap != null && roughnessMap < 0 && !pbr.RoughnessMap.IsLoading)
                            Console.WriteLine($"[RasterManagerDX12] WARNING: RoughnessMap failed to bind '{pbr.RoughnessMap.Path}'");
                        if (pbr.MetallicMap != null && metallicMap < 0 && !pbr.MetallicMap.IsLoading)
                            Console.WriteLine($"[RasterManagerDX12] WARNING: MetallicMap failed to bind '{pbr.MetallicMap.Path}'");

                        string roughPath = pbr.RoughnessMap?.Path ?? "";
                        bool isFloor = roughPath.IndexOf("Hexagon", StringComparison.OrdinalIgnoreCase) >= 0
                            || roughPath.IndexOf("ModernMetal", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (isFloor && !_loggedFloorMaps)
                        {
                            _loggedFloorMaps = true;
                            Console.WriteLine(
                                $"[RasterManagerDX12] FLOOR PBR maps: metalIdx={metallicMap} roughIdx={roughnessMap} " +
                                $"metalF={metallic:F2} roughF={roughness:F2} " +
                                $"metal='{System.IO.Path.GetFileName(pbr.MetallicMap?.Path)}' " +
                                $"rough='{System.IO.Path.GetFileName(pbr.RoughnessMap?.Path)}'");
                        }
                        else if (!_loggedPbrMaps && (metallicMap >= 0 || roughnessMap >= 0))
                        {
                            _loggedPbrMaps = true;
                            Console.WriteLine(
                                $"[RasterManagerDX12] PBR maps: metalIdx={metallicMap} roughIdx={roughnessMap} " +
                                $"metalF={metallic:F2} roughF={roughness:F2} " +
                                $"metal='{System.IO.Path.GetFileName(pbr.MetallicMap?.Path)}' " +
                                $"rough='{System.IO.Path.GetFileName(pbr.RoughnessMap?.Path)}'");
                        }
                    }
                    else if (rend.Material is MaterialSimple simple)
                    {
                        albedo = simple.Color.Xyz;
                        albedoMap = GetOrImportTexture(simple.DiffuseTexture);
                        normalMap = GetOrImportTexture(simple.NormalMap);
                    }
                    uint flags = 0;
                    if (rend.IsSkeletal) flags |= 1u;
                    if (!rend.EnvironmentMapping && !GameRenderer.UsesPbrSky)
                        flags |= 2u;

                    var push = new GBufferPush
                    {
                        MVP = mvp,
                        ModelView = modelView,
                        NormalMV = normalMV,
                        AlbedoX = albedo.X,
                        AlbedoY = albedo.Y,
                        AlbedoZ = albedo.Z,
                        Roughness = roughness,
                        Metallic = metallic,
                        AO = ao,
                        InstanceId = instanceId++,
                        Flags = flags,
                        AlbedoMapIdx = albedoMap,
                        NormalMapIdx = normalMap,
                        MetallicMapIdx = metallicMap,
                        RoughnessMapIdx = roughnessMap,
                        AOMapIdx = aoMap,
                        MaterialFlags = matFlags
                    };
                    cmd.PushConstants(_gbufferPipeline, ShaderStage.Vertex | ShaderStage.Fragment, 0, (uint)sizeof(GBufferPush), &push);
                    cmd.BindVertexBuffer(gpu.Vbo);
                    cmd.BindIndexBuffer(gpu.Ibo, 0, IndexType.UInt32);
                    cmd.DrawIndexed((uint)gpu.IndexCount);
                    LastActiveTriangleCount += gpu.IndexCount / 3;
                }
            }
            cmd.EndRendering();

            cmd.TransitionTexture(gb.Vis, ResourceState.ColorAttachment, ResourceState.ShaderRead);
            cmd.TransitionTexture(gb.Albedo, ResourceState.ColorAttachment, ResourceState.ShaderRead);
            cmd.TransitionTexture(gb.Normal, ResourceState.ColorAttachment, ResourceState.ShaderRead);
            cmd.TransitionTexture(gb.Velocity, ResourceState.ColorAttachment, ResourceState.ShaderRead);
            cmd.TransitionTexture(gb.Depth, ResourceState.DepthAttachment, ResourceState.ShaderRead);
        }

        private ClusterPush MakeClusterPush(in Matrix4 view, in Matrix4 vulkanProj, Vector3 camPos, float near, float far, int lightCount, float envIntensity)
        {
            var gb = _ctx.Deferred;
            // Offset 212 is shared: cluster shaders read int LightCount; lighting reads float EnvironmentIntensity.
            // Never write both — the second assignment would clobber the first.
            // True Invert(view) — same as Vulkan. Requires root-CBV push (256 bytes) so InverseView
            // at offset 128 is actually uploaded; root constants truncated it to identity and made
            // mul(uInverseView, N_vs) leave normals in view space (env stuck to the camera).
            var invView = Matrix4.Invert(view);
            var push = new ClusterPush
            {
                InverseProjection = Matrix4.Invert(vulkanProj),
                View = view,
                InverseView = invView,
                CamPos = camPos,
                Near = near,
                Far = far,
                Resolution = new Vector2(gb.Width, gb.Height),
                Jitter = Vector2.Zero,
                VolNear = near,
                VolFar = far,
                GridX = _gridSize.X,
                GridY = _gridSize.Y,
                GridZ = _gridSize.Z,
                FroxelGridZ = 0
            };
            if (envIntensity != 0f)
                push.EnvironmentIntensity = envIntensity;
            else
                push.LightCount = lightCount;
            return push;
        }

        private void RecordClusters(CommandBuffer cmd, in Matrix4 view, in Matrix4 vulkanProj, Vector3 camPos, float near, float far)
        {
            if (_clusterGenPipeline == null || _clusterCullPipeline == null || _clusterAabb == null || _lightBuffer == null)
                return;

            int lightCount = MaxLights;
            var push = MakeClusterPush(in view, in vulkanProj, camPos, near, far, lightCount, 0f);

            if (!_clustersGenerated)
            {
                _api.UpdateDescriptorSet(_clusterGenSet!, new[]
                {
                    new DescriptorWrite { Binding = 1, Type = DescriptorType.StorageBuffer, Buffer = _clusterAabb, BufferRange = _clusterAabb.SizeBytes, StructureStride = 32, Writable = true }
                });
                cmd.BindComputePipeline(_clusterGenPipeline);
                cmd.BindDescriptorSet(PipelineBindPoint.Compute, _clusterGenPipeline, 0, _clusterGenSet!);
                cmd.PushConstants(_clusterGenPipeline, ShaderStage.Compute, 0, (uint)sizeof(ClusterPush), &push);
                cmd.Dispatch((uint)_gridSize.X, (uint)_gridSize.Y, (uint)_gridSize.Z);
                _clustersGenerated = true;
            }

            // Reset global counter via copy in this command list (avoid nested ExecuteImmediate).
            uint zero = 0;
            _globalCounterStaging!.Write(0, &zero, 4);
            cmd.CopyBuffer(_globalCounterStaging, _globalCounter!, 0, 0, 4);

            _api.UpdateDescriptorSet(_clusterCullSet!, new[]
            {
                new DescriptorWrite { Binding = 0, Type = DescriptorType.StorageBuffer, Buffer = _lightBuffer, BufferRange = _lightBuffer.SizeBytes, StructureStride = (uint)sizeof(RTLight), Writable = false },
                new DescriptorWrite { Binding = 1, Type = DescriptorType.StorageBuffer, Buffer = _clusterAabb, BufferRange = _clusterAabb.SizeBytes, StructureStride = 32, Writable = false },
                new DescriptorWrite { Binding = 2, Type = DescriptorType.StorageBuffer, Buffer = _lightIndexList, BufferRange = _lightIndexList!.SizeBytes, StructureStride = 4, Writable = true },
                new DescriptorWrite { Binding = 3, Type = DescriptorType.StorageBuffer, Buffer = _clusterLightList, BufferRange = _clusterLightList!.SizeBytes, StructureStride = 8, Writable = true },
                new DescriptorWrite { Binding = 4, Type = DescriptorType.StorageBuffer, Buffer = _globalCounter, BufferRange = 4, StructureStride = 4, Writable = true },
            });
            cmd.BindComputePipeline(_clusterCullPipeline);
            cmd.BindDescriptorSet(PipelineBindPoint.Compute, _clusterCullPipeline, 0, _clusterCullSet!);
            cmd.PushConstants(_clusterCullPipeline, ShaderStage.Compute, 0, (uint)sizeof(ClusterPush), &push);
            cmd.Dispatch((uint)_gridSize.X, (uint)_gridSize.Y, (uint)_gridSize.Z);
        }

        private void RecordLighting(CommandBuffer cmd, in Matrix4 view, in Matrix4 vulkanProj, Vector3 camPos, float near, float far)
        {
            if (_lightingPipeline == null || _lightBuffer == null || _clusterLightList == null) return;
            var gb = _ctx.Deferred;

            // Ambient/IBL intensity is 0 when EnableIBL is off — detach probes so stubs cannot leak.
            float envIntensity = GameRenderer.LightingEnvironmentIntensityPush;

            SyncIblFromRenderer();
            if (GameRenderer.UsesPbrSky)
                StripHdrIblUnderPbrSky();
            if (!GameRenderer.EnableIBL)
                DetachProbesToMinimalStubs();
            if (!HasRealPrefilter)
                EnsureMinimalIblBinders(); // 1×1×1-mip legal descriptors only — not soft stubs
            if (_irradiance == null || _prefilter == null || _brdfLut == null || _froxel == null)
                return;

            EnsurePrefilterMipViews();
            var pref0 = _prefMip0View ?? _prefilter.SampledView;
            var pref1 = _prefMip1View ?? pref0;
            var pref2 = _prefMip2View ?? pref0;
            var pref3 = _prefMip3View ?? pref0;
            var pref4 = _prefMip4View ?? pref0;
            var pref5 = _prefMip5View ?? pref0;
            var pref6 = _prefMip6View ?? pref0;
            var pref7 = _prefMip7View ?? pref0;

            _api.UpdateDescriptorSet(_lightingGBufferSet!, new[]
            {
                Sampled(0, gb.Albedo.SampledView),
                Sampled(1, gb.Normal.SampledView),
                Sampled(2, gb.Velocity.SampledView),
                Sampled(3, gb.Depth.SampledView),
                Sampled(4, _irradiance.SampledView),
                Sampled(5, _prefilter.SampledView),
                Sampled(6, _brdfLut.SampledView),
                Sampled(7, _froxel.SampledView),
                Sampled(8, gb.Gtao.SampledView),
                Sampled(9, pref0),
                Sampled(10, pref1),
                Sampled(11, pref2),
                Sampled(12, pref3),
                Sampled(13, pref4),
                Sampled(14, pref5),
                Sampled(15, pref6),
                Sampled(16, pref7),
                new DescriptorWrite
                {
                    Binding = 17,
                    Type = DescriptorType.StorageBuffer,
                    Buffer = GetSkyShBufferForLighting(),
                    BufferRange = AtmosphereLutsDX12.SkyShBufferBytesConst,
                    StructureStride = (uint)AtmosphereLutsDX12.SkyShBufferBytesConst,
                    Writable = false
                },
            });
            // Full-mip irradiance; pref binding 5 unused by specular (ladder t9–t16).
            CopyTextureDefaultSrvIntoSet(_lightingGBufferSet!, 4, _irradiance);
            CopyTextureDefaultSrvIntoSet(_lightingGBufferSet!, 5, _prefilter);
            // Pref ladder: single-mip TextureCube SRVs (mip7 litmus-proven SampleLevel(0) path).
            uint lastMip = Math.Min(7u, _prefilter.MipLevels - 1);
            for (uint i = 0; i <= 7; i++)
                CopyCubeMipSrvIntoSet(_lightingGBufferSet!, 9 + i, _prefilter, Math.Min(i, lastMip));
            _api.UpdateDescriptorSet(_lightingClusterSet!, new[]
            {
                new DescriptorWrite { Binding = 0, Type = DescriptorType.StorageBuffer, Buffer = _lightBuffer, BufferRange = _lightBuffer.SizeBytes, StructureStride = (uint)sizeof(RTLight), Writable = false },
                new DescriptorWrite { Binding = 2, Type = DescriptorType.StorageBuffer, Buffer = _lightIndexList, BufferRange = _lightIndexList!.SizeBytes, StructureStride = 4, Writable = false },
                new DescriptorWrite { Binding = 3, Type = DescriptorType.StorageBuffer, Buffer = _clusterLightList, BufferRange = _clusterLightList.SizeBytes, StructureStride = 8, Writable = false },
            });

            // Lighting writes sky for depth>=1; clear only when no prior skybox fill.
            cmd.TransitionTexture(gb.Color, ResourceState.Undefined, ResourceState.ColorAttachment);
            cmd.BeginRendering(new RenderPassDesc
            {
                Colors = new[]
                {
                    new RenderAttachment
                    {
                        View = gb.ColorView,
                        State = ResourceState.ColorAttachment,
                        Load = LoadOp.Clear,
                        Store = StoreOp.Store,
                        Clear = ClearValue.Color(0.02f, 0.03f, 0.05f, 1f)
                    }
                },
                Width = gb.Width,
                Height = gb.Height,
                LayerCount = 1
            });
            cmd.SetViewport(Viewport.FromSize(gb.Width, gb.Height));
            cmd.SetScissor(ScissorRect.FromSize((int)gb.Width, (int)gb.Height));
            cmd.BindPipeline(_lightingPipeline);
            cmd.BindDescriptorSet(PipelineBindPoint.Graphics, _lightingPipeline, 0, _lightingGBufferSet!);
            cmd.BindDescriptorSet(PipelineBindPoint.Graphics, _lightingPipeline, 1, _lightingClusterSet!);
            if (_lightingShadowSet != null)
                cmd.BindDescriptorSet(PipelineBindPoint.Graphics, _lightingPipeline, 2, _lightingShadowSet);
            if (_lightingCubeSet != null)
                cmd.BindDescriptorSet(PipelineBindPoint.Graphics, _lightingPipeline, 3, _lightingCubeSet);
            if (_lightingShadow2dSet != null)
                cmd.BindDescriptorSet(PipelineBindPoint.Graphics, _lightingPipeline, 4, _lightingShadow2dSet);
            var push = MakeClusterPush(in view, in vulkanProj, camPos, near, far, MaxLights, envIntensity);
            // Epoch 37 litmus: full-mip prefilter for SampleLevel(roughness*7); forced r=1,m=1 in shader.
            int prefHeap = (_prefilter is TextureDX12 prefDx) ? (int)prefDx.DefaultAllocation.Index : -1;
            push.VolNear = prefHeap;
            push.VolFar = prefHeap;
            push.Jitter = Vector2.Zero;
            push.FroxelGridZ = 0;
            if (!_loggedIblBindless && HasRealPrefilter)
            {
                _loggedIblBindless = true;
                Console.WriteLine(
                    $"[RasterManagerDX12] IBL pref cube-ladder SampleLevel(0)+lerp(roughness*7) [mip7-litmus path]: " +
                    $"prefMips={_prefilter.MipLevels} prefSize={_prefilter.Width} heap={prefHeap}");
            }
            cmd.PushConstants(_lightingPipeline, ShaderStage.Fragment, 0, (uint)sizeof(ClusterPush), &push);
            cmd.Draw(3);
            cmd.EndRendering();
            cmd.TransitionTexture(gb.Color, ResourceState.ColorAttachment, ResourceState.ShaderRead);
        }

        private Texture EnsureDummySkyLut2d()
        {
            if (_dummySkyLut2d != null && !IsDisposedTexture(_dummySkyLut2d))
                return _dummySkyLut2d;
            _dummySkyLut2d = _api.CreateTexture(new TextureDesc
            {
                Width = 1, Height = 1, Depth = 1, MipLevels = 1, ArrayLayers = 1,
                Format = GPUFormat.R16G16B16A16Sfloat,
                Usage = TextureUsage.Sampled,
                Dimension = TextureDimension.Tex2D
            });
            return _dummySkyLut2d;
        }

        private void RecordSkybox(CommandBuffer cmd, in Matrix4 view, in Matrix4 vulkanProj)
        {
            _skyboxFilledHdr = false;
            if (_skyboxPipeline == null || _froxel == null)
                return;

            var gb = _ctx.Deferred;
            bool colorSky = GameRenderer.ActiveEnvironmentType == EnvironmentType.Color;
            bool pbrSky = GameRenderer.UsesPbrSky;
            var cel = PbrSkySettings.Current;

            // Prefer live baker; fall back to GameRenderer.Atmosphere if field was cleared.
            var atm = _atmosphereLuts
                ?? GameRenderer.Atmosphere as AtmosphereLutsDX12;
            Texture? trans = atm?.Transmittance;
            Texture? multi = atm?.MultiScatter;
            bool haveLuts = pbrSky
                && atm is { LutsReady: true }
                && trans != null && !IsDisposedTexture(trans)
                && multi != null && !IsDisposedTexture(multi);

            Texture? envHal = GameRenderer.EnvironmentMap?.HalTexture;
            Texture? skyCube = null;
            bool havePbrEnv = false;
            if (pbrSky)
            {
                Texture? atmEnv = atm?.EnvCube;
                if (_pbrSkyEnvTex != null && !IsDisposedTexture(_pbrSkyEnvTex) && _pbrSkyEnvTex.Width >= 32 && _pbrSkyEnvTex.Width <= 256)
                {
                    skyCube = _pbrSkyEnvTex;
                    havePbrEnv = true;
                }
                else if (atmEnv != null && !IsDisposedTexture(atmEnv) && atmEnv.Width >= 32 && atmEnv.Width <= 256)
                {
                    skyCube = atmEnv;
                    havePbrEnv = true;
                }
                else if (envHal != null && !IsDisposedTexture(envHal) && envHal.Width >= 32 && envHal.Width <= 256)
                {
                    skyCube = envHal;
                    havePbrEnv = true;
                }

                // Never fall back to studio HDR (≥512) under PbrSky — that was painting the teal HDR bg.
                if (skyCube == null)
                    skyCube = EnsureDummySkyLut2d(); // binding required; unused when mode==2

                if (skyCube == null)
                    return;
            }
            else if (!colorSky)
            {
                if (envHal != null && !IsDisposedTexture(envHal) && envHal.Width >= 32)
                    skyCube = envHal;
                else if (HasRealPrefilter)
                    skyCube = _prefilter;
                else if (_envCube != null && !IsDisposedTexture(_envCube))
                    skyCube = _envCube;
                if (skyCube == null)
                {
                    if (!_loggedSkyboxSkip)
                    {
                        _loggedSkyboxSkip = true;
                        Console.WriteLine(
                            $"[RasterManagerDX12] Skybox skipped: no cube " +
                            $"(envHal={envHal?.Width ?? 0}, pref={_prefilter?.Width ?? 0}x{_prefilter?.MipLevels ?? 0}, " +
                            $"_env={_envCube?.Width ?? 0}, pbrEnv={_pbrSkyEnvTex?.Width ?? 0})");
                    }
                    return;
                }
                _loggedSkyboxSkip = false;
            }
            else
            {
                skyCube = (envHal != null && !IsDisposedTexture(envHal)) ? envHal
                    : (_envCube != null && !IsDisposedTexture(_envCube) ? _envCube : _prefilter);
                if (skyCube == null)
                    return;
                _loggedSkyboxSkip = false;
            }

            // Color=1, Bruneton=2, cubemap=0.
            // Under PbrSky: Bruneton when LUTs exist; else clear-sky cube only (never studio HDR).
            int envMode = colorSky ? 1
                : haveLuts ? 2
                : (pbrSky && havePbrEnv) ? 0
                : pbrSky ? 1 // temporary dark-ish placeholder until LUTs; NOT HDR cubemap
                : 0;

            if (pbrSky && envMode == 1)
            {
                // Use near-black, not EnvironmentColor charcoal — signals "waiting for atmosphere".
                // Skybox still runs so lighting HDR fill cannot remain as the background.
            }

            // If PbrSky but LUTs missing, keep trying — don't stick on cubemap/HDR forever.
            if (pbrSky && !haveLuts)
                _loggedPbrSkyMode = false;

            if (pbrSky)
            {
                if (envMode == 2 && !_loggedPbrSkyMode)
                {
                    _loggedPbrSkyMode = true;
                    Console.WriteLine("[RasterManagerDX12] PBR Sky: Bruneton skybox mode 2 (atmosphere LUTs).");
                }
                else if (envMode == 0 && havePbrEnv && !_loggedPbrSkyMode)
                {
                    _loggedPbrSkyMode = true;
                    Console.WriteLine(
                        $"[RasterManagerDX12] PBR Sky: clear-sky cubemap ({skyCube!.Width}, luts pending).");
                }
                else if (envMode == 1 && !_loggedSkyboxSkip)
                {
                    _loggedSkyboxSkip = true;
                    Console.WriteLine(
                        $"[RasterManagerDX12] PBR Sky: waiting for LUTs (atm={atm != null}, " +
                        $"trans={trans?.Width ?? 0}, multi={multi?.Width ?? 0}, pbrEnv={havePbrEnv}).");
                }
                if (haveLuts)
                    _loggedSkyboxSkip = false;
            }

            Texture lutDummy = EnsureDummySkyLut2d();
            Texture transTex = haveLuts ? trans! : lutDummy;
            Texture multiTex = haveLuts ? multi! : lutDummy;

            _skyboxBoundCubeId = skyCube!.Id;
            _skyboxBoundCube = skyCube;
            _api.UpdateDescriptorSet(_skyboxSet!, new[]
            {
                Sampled(0, skyCube.SampledView),
                Sampled(1, _froxel.SampledView),
                Sampled(2, transTex.SampledView),
                Sampled(3, multiTex.SampledView),
            });
            CopyCubeMipSrvIntoSet(_skyboxSet!, 0, skyCube, 0);

            cmd.TransitionTexture(skyCube, ResourceState.Undefined, ResourceState.ShaderRead);
            if (haveLuts)
            {
                cmd.TransitionTexture(transTex, ResourceState.Undefined, ResourceState.ShaderRead);
                cmd.TransitionTexture(multiTex, ResourceState.Undefined, ResourceState.ShaderRead);
            }
            // After lighting — load HDR (already has pref-mip0 sky fill) and deepen with Bruneton.
            cmd.TransitionTexture(gb.Color, ResourceState.ShaderRead, ResourceState.ColorAttachment);
            cmd.TransitionTexture(gb.Depth, ResourceState.ShaderRead, ResourceState.DepthRead);
            cmd.BeginRendering(new RenderPassDesc
            {
                Colors = new[]
                {
                    new RenderAttachment
                    {
                        View = gb.ColorView,
                        State = ResourceState.ColorAttachment,
                        Load = LoadOp.Load,
                        Store = StoreOp.Store
                    }
                },
                Depth = new RenderAttachment
                {
                    View = gb.DepthView,
                    State = ResourceState.DepthRead,
                    Load = LoadOp.Load,
                    Store = StoreOp.Store
                },
                Width = gb.Width,
                Height = gb.Height,
                LayerCount = 1
            });
            cmd.SetViewport(Viewport.FromSize(gb.Width, gb.Height));
            cmd.SetScissor(ScissorRect.FromSize((int)gb.Width, (int)gb.Height));
            cmd.BindPipeline(_skyboxPipeline);
            cmd.BindDescriptorSet(PipelineBindPoint.Graphics, _skyboxPipeline, 0, _skyboxSet!);
            var push = new SkyboxPush
            {
                Projection = vulkanProj,
                View = SkyViewBasis(view),
                Resolution = new Vector2(gb.Width, gb.Height),
                FroxelGridZ = 0,
                EnvironmentMode = envMode,
                EnvironmentColor = envMode == 1
                    ? (pbrSky
                        ? new Vector3(0.02f, 0.03f, 0.05f) // waiting for LUTs — not studio HDR / charcoal
                        : EnvironmentColorUtil.ToHdrForTonemap(GameRenderer.EnvironmentColor))
                    : GameRenderer.EnvironmentColor,
                EnvironmentColorPad = 0f,
                SunDir = cel.SunDir,
                SunDiscIntensity = Math.Max(cel.SunLightIntensity / 4.5f, cel.SunElevation > -0.05f ? 0.4f : 0f),
                MoonDir = cel.MoonDir,
                MoonDiscIntensity = cel.MoonElevation > 0f
                    ? Math.Max(cel.MoonLightIntensity * 5f, 0.35f)
                    : 0f,
                MoonTint = cel.MoonLightColor,
                MoonPhase = cel.MoonPhase,
                NightFactor = cel.NightFactor,
                StarSeed = PbrSkySettings.StarSeed,
                NearPlane = Math.Max(GameRenderer.NearPlane, 0.05f),
                FarPlane = Math.Max(GameRenderer.FarPlane, GameRenderer.NearPlane + 1f)
            };
            cmd.PushConstants(_skyboxPipeline, ShaderStage.Vertex | ShaderStage.Fragment, 0, (uint)sizeof(SkyboxPush), &push);
            cmd.Draw(3);
            cmd.EndRendering();
            cmd.TransitionTexture(gb.Color, ResourceState.ColorAttachment, ResourceState.ShaderRead);
            cmd.TransitionTexture(gb.Depth, ResourceState.DepthRead, ResourceState.ShaderRead);
            _skyboxFilledHdr = true;
        }

        /// <summary>
        /// Rows are the camera right, up, and view-+Z axes. The sky vertex shader reads
        /// them as columns. The raw view matrix points that ray into the ground once pitched.
        /// </summary>
        private static Matrix4 SkyViewBasis(Matrix4 view)
        {
            Matrix4 inv = Matrix4.Invert(view.ClearTranslation());
            Vector3 right = inv.Row0.Xyz;
            Vector3 up = inv.Row1.Xyz;
            Vector3 back = inv.Row2.Xyz;
            right = right.LengthSquared > 1e-8f ? Vector3.Normalize(right) : Vector3.UnitX;
            up = up.LengthSquared > 1e-8f ? Vector3.Normalize(up) : Vector3.UnitY;
            back = back.LengthSquared > 1e-8f ? Vector3.Normalize(back) : Vector3.UnitZ;
            return new Matrix4(
                right.X, right.Y, right.Z, 0f,
                up.X, up.Y, up.Z, 0f,
                back.X, back.Y, back.Z, 0f,
                0f, 0f, 0f, 1f);
        }

        /// <summary>
        /// Scene notes on SDR after tonemap (not in HDR, so puddles/SSR cannot pick them up).
        /// Caller must leave SDR in ColorAttachment; this pass Load-blends then leaves it there.
        /// </summary>
        private void RecordSceneNotes(CommandBuffer cmd, in Matrix4 view, in Matrix4 vulkanProj)
        {
            RecordUnlitDepthOverlayMesh(cmd, in view, in vulkanProj, VulkanRasterManager.GetSceneNotesMesh?.Invoke());
            // Collision wires: capture + upsert on main, then depth-test like notes.
            VulkanRasterManager.CaptureCollisionBoxOverlay?.Invoke();
            var collision = VulkanRasterManager.GetCollisionBoxOverlayMesh?.Invoke();
            if (collision != null)
                UpsertMeshGpu(collision);
            RecordUnlitDepthOverlayMesh(cmd, in view, in vulkanProj, collision);

            VulkanRasterManager.CaptureMeshEditOverlay?.Invoke();
            VulkanRasterManager.EnumerateMeshEditOverlayMeshes(UpsertMeshGpu);
            RecordUnlitDepthOverlayMesh(cmd, in view, in vulkanProj, VulkanRasterManager.GetMeshEditOverlayWireMesh?.Invoke(), _meshEditWirePipeline);
            RecordUnlitDepthOverlayMesh(cmd, in view, in vulkanProj, VulkanRasterManager.GetMeshEditOverlayPointMesh?.Invoke(), _meshEditPointPipeline);
            RecordUnlitDepthOverlayMesh(cmd, in view, in vulkanProj, VulkanRasterManager.GetMeshEditOverlaySelectSolidMesh?.Invoke(), _meshEditSolidPipeline);
            RecordUnlitDepthOverlayMesh(cmd, in view, in vulkanProj, VulkanRasterManager.GetMeshEditOverlaySelectLineMesh?.Invoke(), _meshEditLinePipeline);
            RecordUnlitDepthOverlayMesh(cmd, in view, in vulkanProj, VulkanRasterManager.GetMeshEditOverlaySelectPointMesh?.Invoke(), _meshEditPointPipeline);
        }

        private void RecordUnlitDepthOverlayMesh(CommandBuffer cmd, in Matrix4 view, in Matrix4 vulkanProj, Mesh? mesh, PipelineState? pipeline = null)
        {
            pipeline ??= _notesPipeline;
            if (pipeline == null)
                return;
            if (mesh == null || mesh.IndexCount <= 0)
                return;

            var gb = _ctx.Deferred;
            cmd.TransitionTexture(gb.Depth, ResourceState.ShaderRead, ResourceState.DepthAttachment);
            cmd.BeginRendering(new RenderPassDesc
            {
                Colors = new[]
                {
                    new RenderAttachment
                    {
                        View = gb.SdrColorView,
                        State = ResourceState.ColorAttachment,
                        Load = LoadOp.Load,
                        Store = StoreOp.Store
                    }
                },
                Depth = new RenderAttachment
                {
                    View = gb.DepthView,
                    State = ResourceState.DepthAttachment,
                    Load = LoadOp.Load,
                    Store = StoreOp.Store
                },
                Width = gb.Width,
                Height = gb.Height,
                LayerCount = 1
            });
            cmd.SetViewport(Viewport.FromSize(gb.Width, gb.Height));
            cmd.SetScissor(ScissorRect.FromSize((int)gb.Width, (int)gb.Height));
            cmd.BindPipeline(pipeline);

            UpsertMeshGpu(mesh);
            if (_meshCache.TryGetValue(mesh.MeshId, out var gpu))
            {
                var mvp = view * vulkanProj;
                cmd.PushConstants(pipeline, ShaderStage.Vertex, 0, 64, &mvp);
                cmd.BindVertexBuffer(gpu.Vbo);
                cmd.BindIndexBuffer(gpu.Ibo, 0, IndexType.UInt32);
                cmd.DrawIndexed((uint)gpu.IndexCount);
            }
            cmd.EndRendering();
            cmd.TransitionTexture(gb.Depth, ResourceState.DepthAttachment, ResourceState.ShaderRead);
        }

        /// <summary>
        /// Build TextureCube SRVs for mips 0..7. Sample() + roughness lerp matches
        /// Vulkan textureLod(roughness*7) without DX12 SampleLevel-on-cube issues.
        /// </summary>
        private void EnsurePrefilterMipViews()
        {
            if (_prefilter == null || _prefilter.MipLevels < 2)
                return;
            if (ReferenceEquals(_prefMipSource, _prefilter)
                && _prefMip0View != null && _prefMip1View != null && _prefMip2View != null
                && _prefMip3View != null && _prefMip4View != null && _prefMip5View != null
                && _prefMip6View != null && _prefMip7View != null)
                return;

            DisposePrefMipViews();
            _prefMipSource = _prefilter;

            uint lastMip = Math.Min(7u, _prefilter.MipLevels - 1);
            _prefMip0View = CreatePrefMipView(0);
            _prefMip1View = CreatePrefMipView(Math.Min(1u, lastMip));
            _prefMip2View = CreatePrefMipView(Math.Min(2u, lastMip));
            _prefMip3View = CreatePrefMipView(Math.Min(3u, lastMip));
            _prefMip4View = CreatePrefMipView(Math.Min(4u, lastMip));
            _prefMip5View = CreatePrefMipView(Math.Min(5u, lastMip));
            _prefMip6View = CreatePrefMipView(Math.Min(6u, lastMip));
            _prefMip7View = CreatePrefMipView(lastMip);
            Console.WriteLine($"[RasterManagerDX12] Prefilter mip ladder ready (0..{lastMip}).");
        }

        private TextureView CreatePrefMipView(uint mip)
            => _api.CreateTextureView(_prefilter!, new TextureViewDesc
            {
                Format = _prefilter!.Format,
                BaseMipLevel = mip,
                MipCount = 1,
                BaseArrayLayer = 0,
                LayerCount = 6,
                AsStorage = false
            });

        private void DisposePrefMipViews()
        {
            _prefMip0View?.Dispose();
            _prefMip1View?.Dispose();
            _prefMip2View?.Dispose();
            _prefMip3View?.Dispose();
            _prefMip4View?.Dispose();
            _prefMip5View?.Dispose();
            _prefMip6View?.Dispose();
            _prefMip7View?.Dispose();
            _prefMip0View = null;
            _prefMip1View = null;
            _prefMip2View = null;
            _prefMip3View = null;
            _prefMip4View = null;
            _prefMip5View = null;
            _prefMip6View = null;
            _prefMip7View = null;
            _prefMipSource = null;
        }

        private DescriptorWrite Sampled(uint binding, TextureView view) => new()
        {
            Binding = binding,
            Type = DescriptorType.CombinedImageSampler,
            ImageView = view,
            Sampler = _ctx.LinearSampler,
            ImageState = ResourceState.ShaderRead
        };

        /// <summary>
        /// Copy a texture's default shader-visible SRV into a set binding.
        /// Used for IBL cubes so SampleLevel sees the full mip chain created at texture alloc.
        /// </summary>
        private void CopyTextureDefaultSrvIntoSet(DescriptorSet set, uint binding, Texture texture)
        {
            if (set is not DescriptorSetDX12 setDx || texture is not TextureDX12 texDx)
                return;
            if (!setDx.Layout.CbvSrvUavOffsets.TryGetValue(binding, out uint offset))
                return;
            if (offset >= (uint)setDx.CbvSrvUavAllocs.Length)
                return;

            var src = texDx.DefaultAllocation;
            var dst = setDx.CbvSrvUavAllocs[offset];
            // Shader-visible heaps are CPU-write-only — cannot CopyDescriptors between them.
            // Recreate an explicit full-mip cube/2D SRV into the destination slot.
            var srvDesc = new Silk.NET.Direct3D12.ShaderResourceViewDesc
            {
                Format = DX12Conversions.SrvFormatFor(texDx.Format),
                Shader4ComponentMapping = 0x1688
            };
            if (texDx.Dimension == TextureDimension.Cube)
            {
                srvDesc.ViewDimension = (Silk.NET.Direct3D12.SrvDimension)9;
                srvDesc.Anonymous.TextureCube.MostDetailedMip = 0;
                srvDesc.Anonymous.TextureCube.MipLevels = Math.Max(1u, texDx.MipLevels);
                srvDesc.Anonymous.TextureCube.ResourceMinLODClamp = 0f;
            }
            else
            {
                srvDesc.ViewDimension = Silk.NET.Direct3D12.SrvDimension.SrvDimensionTexture2D;
                srvDesc.Anonymous.Texture2D.MostDetailedMip = 0;
                srvDesc.Anonymous.Texture2D.MipLevels = Math.Max(1u, texDx.MipLevels);
                srvDesc.Anonymous.Texture2D.PlaneSlice = 0;
                srvDesc.Anonymous.Texture2D.ResourceMinLODClamp = 0f;
            }
            _api.Device.Handle->CreateShaderResourceView(texDx.Resource.Handle, &srvDesc, dst.Cpu);
            _ = src; // silence unused — we recreate rather than copy
        }

        /// <summary>
        /// Write a Texture2DArray SRV over a cubemap resource (6 faces × all mips).
        /// Required for reliable SampleLevel LOD — TextureCube.SampleLevel sticks at mip0 on DX12.
        /// </summary>
        private void CopyCubeAsArraySrvIntoSet(DescriptorSet set, uint binding, Texture texture)
        {
            if (set is not DescriptorSetDX12 setDx || texture is not TextureDX12 texDx)
                return;
            if (!setDx.Layout.CbvSrvUavOffsets.TryGetValue(binding, out uint offset))
                return;
            if (offset >= (uint)setDx.CbvSrvUavAllocs.Length)
                return;
            if (texDx.Dimension != TextureDimension.Cube || texDx.MipLevels < 1)
                return;

            var dst = setDx.CbvSrvUavAllocs[offset];
            var srvDesc = new Silk.NET.Direct3D12.ShaderResourceViewDesc
            {
                Format = DX12Conversions.SrvFormatFor(texDx.Format),
                Shader4ComponentMapping = 0x1688,
                ViewDimension = (Silk.NET.Direct3D12.SrvDimension)5 // TEXTURE2DARRAY
            };
            srvDesc.Anonymous.Texture2DArray.MostDetailedMip = 0;
            srvDesc.Anonymous.Texture2DArray.MipLevels = Math.Max(1u, texDx.MipLevels);
            srvDesc.Anonymous.Texture2DArray.FirstArraySlice = 0;
            srvDesc.Anonymous.Texture2DArray.ArraySize = 6;
            srvDesc.Anonymous.Texture2DArray.PlaneSlice = 0;
            srvDesc.Anonymous.Texture2DArray.ResourceMinLODClamp = 0f;
            _api.Device.Handle->CreateShaderResourceView(texDx.Resource.Handle, &srvDesc, dst.Cpu);
        }

        /// <summary>
        /// Write one prefilter mip as a Texture2DArray SRV (6 faces × 1 mip).
        /// Lighting samples with SampleLevel(..., 0) + DirectionToCubeUV — avoids DX12
        /// TextureCube.SampleLevel sticking at mip0.
        /// </summary>
        private void CopyCubeMipAsArraySrvIntoSet(DescriptorSet set, uint binding, Texture texture, uint mip)
        {
            if (set is not DescriptorSetDX12 setDx || texture is not TextureDX12 texDx)
                return;
            if (!setDx.Layout.CbvSrvUavOffsets.TryGetValue(binding, out uint offset))
                return;
            if (offset >= (uint)setDx.CbvSrvUavAllocs.Length)
                return;
            if (texDx.Dimension != TextureDimension.Cube || texDx.MipLevels < 1)
                return;

            uint clampedMip = Math.Min(mip, texDx.MipLevels - 1);
            var dst = setDx.CbvSrvUavAllocs[offset];
            var srvDesc = new Silk.NET.Direct3D12.ShaderResourceViewDesc
            {
                Format = DX12Conversions.SrvFormatFor(texDx.Format),
                Shader4ComponentMapping = 0x1688,
                ViewDimension = (Silk.NET.Direct3D12.SrvDimension)5 // TEXTURE2DARRAY
            };
            srvDesc.Anonymous.Texture2DArray.MostDetailedMip = clampedMip;
            srvDesc.Anonymous.Texture2DArray.MipLevels = 1;
            srvDesc.Anonymous.Texture2DArray.FirstArraySlice = 0;
            srvDesc.Anonymous.Texture2DArray.ArraySize = 6;
            srvDesc.Anonymous.Texture2DArray.PlaneSlice = 0;
            srvDesc.Anonymous.Texture2DArray.ResourceMinLODClamp = 0f;
            _api.Device.Handle->CreateShaderResourceView(texDx.Resource.Handle, &srvDesc, dst.Cpu);
        }

        /// <summary>
        /// Write a single-mip TextureCube SRV into a lighting set binding (legacy ladder).
        /// </summary>
        private void CopyCubeMipSrvIntoSet(DescriptorSet set, uint binding, Texture texture, uint mip)
        {
            if (set is not DescriptorSetDX12 setDx || texture is not TextureDX12 texDx)
                return;
            if (!setDx.Layout.CbvSrvUavOffsets.TryGetValue(binding, out uint offset))
                return;
            if (offset >= (uint)setDx.CbvSrvUavAllocs.Length)
                return;
            if (texDx.Dimension != TextureDimension.Cube || texDx.MipLevels < 1)
                return;

            uint clampedMip = Math.Min(mip, texDx.MipLevels - 1);
            var dst = setDx.CbvSrvUavAllocs[offset];
            var srvDesc = new Silk.NET.Direct3D12.ShaderResourceViewDesc
            {
                Format = DX12Conversions.SrvFormatFor(texDx.Format),
                Shader4ComponentMapping = 0x1688,
                ViewDimension = (Silk.NET.Direct3D12.SrvDimension)9 // TEXTURECUBE
            };
            srvDesc.Anonymous.TextureCube.MostDetailedMip = clampedMip;
            srvDesc.Anonymous.TextureCube.MipLevels = 1;
            srvDesc.Anonymous.TextureCube.ResourceMinLODClamp = 0f;
            _api.Device.Handle->CreateShaderResourceView(texDx.Resource.Handle, &srvDesc, dst.Cpu);
        }

        private MeshGpu GetOrCreateMeshGpu(Mesh mesh)
        {
            if (_meshCache.TryGetValue(mesh.MeshId, out var cached))
                return cached;
            ulong vbytes = (ulong)(mesh.VertexCount * Vertex.SizeInBytes);
            ulong ibytes = (ulong)(mesh.IndexCount * sizeof(uint));
            var vbo = _api.CreateBuffer(vbytes, GPUBufferUsage.Vertex, GPUMemoryUsage.HostVisible);
            var ibo = _api.CreateBuffer(ibytes, GPUBufferUsage.Index, GPUMemoryUsage.HostVisible);
            fixed (Vertex* vp = mesh.Vertices)
                vbo.Write(0, vp, vbytes);
            fixed (uint* ip = mesh.Indices)
                ibo.Write(0, ip, ibytes);
            var gpu = new MeshGpu(vbo, ibo, mesh.IndexCount);
            _meshCache[mesh.MeshId] = gpu;
            return gpu;
        }

        /// <summary>
        /// Ensure a material map has a DX12 SRV in the shader-visible heap and return its
        /// ResourceDescriptorHeap index (−1 if missing/unloadable). Mirrors VulkanRTManager.GetOrImportTexture.
        /// </summary>
        private int GetOrImportTexture(Tex2D? tex)
        {
            if (tex == null || tex.IsLoading)
                return -1;

            // Always ensure HAL+mips before serving a cached heap index. An early cache hit
            // used to skip EnsureMaterialHalTexture forever, leaving 1-mip SRVs (sharp dirt
            // at all distances). Vulkan ImportTextureInternal always builds a full chain.
            try
            {
                EnsureMaterialHalTexture(tex);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[RasterManagerDX12] EnsureMaterialHalTexture failed ({tex.Path ?? "unnamed"}): {ex.Message}");
                return -1;
            }

            if (tex.HalTexture is not TextureDX12 dx)
                return -1;

            if (_materialTexHeapIndex.TryGetValue(tex, out int existing))
            {
                // Heap index can go stale if the texture was rebuilt (1-mip → full chain).
                if (existing == (int)dx.DefaultAllocation.Index)
                    return existing;
                _materialTexHeapIndex.Remove(tex);
            }

            try
            {
                int heapIndex = (int)dx.DefaultAllocation.Index;
                _materialTexHeapIndex[tex] = heapIndex;
                if (!_loggedMaterialTexImport)
                {
                    _loggedMaterialTexImport = true;
                    Console.WriteLine(
                        $"[RasterManagerDX12] Material bindless textures active (first: '{tex.Path ?? "unnamed"}' → heap[{heapIndex}] mips={dx.MipLevels})");
                }
                string path = tex.Path ?? "";
                if (!_loggedFloorMaps && (path.IndexOf("Hexagon", StringComparison.OrdinalIgnoreCase) >= 0
                    || path.IndexOf("ModernMetal", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    Console.WriteLine(
                        $"[RasterManagerDX12] Floor tex '{System.IO.Path.GetFileName(path)}' " +
                        $"{dx.Width}x{dx.Height} mips={dx.MipLevels} heap[{heapIndex}]");
                }
                return heapIndex;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[RasterManagerDX12] GetOrImportTexture failed ({tex.Path ?? "unnamed"}): {ex.Message}");
                return -1;
            }
        }

        /// <summary>
        /// Specular-gloss assets often ship <c>_Glossiness</c> beside albedo with no roughness map.
        /// Mirrors VulkanRTManager's discovery so DX12 gets the same invert-roughness path.
        /// </summary>
        private void TryBindGlossMap(string albedoPath, ref int roughnessMapIdx, ref int matFlags)
        {
            try
            {
                string dir = System.IO.Path.GetDirectoryName(albedoPath) ?? "";
                string fn = System.IO.Path.GetFileNameWithoutExtension(albedoPath);
                string ext = System.IO.Path.GetExtension(albedoPath);
                string glossPath;
                if (fn.EndsWith("_Diffuse", StringComparison.OrdinalIgnoreCase))
                    glossPath = System.IO.Path.Combine(dir, fn.Substring(0, fn.Length - 8) + "_Glossiness" + ext);
                else if (fn.EndsWith("_Albedo", StringComparison.OrdinalIgnoreCase))
                    glossPath = System.IO.Path.Combine(dir, fn.Substring(0, fn.Length - 7) + "_Glossiness" + ext);
                else
                    glossPath = System.IO.Path.Combine(dir, fn + "_Glossiness" + ext);

                string? found = null;
                if (Virtual3D.Core.ResourceManager.VFileExists(glossPath))
                    found = glossPath;
                else
                {
                    string glossPath2 = glossPath.Replace("_Glossiness", "__Glossiness");
                    if (Virtual3D.Core.ResourceManager.VFileExists(glossPath2))
                        found = glossPath2;
                }
                if (found == null)
                    return;

                var glossTex = Virtual3D.Core.ResourceManager.LoadTexture(found);
                if (glossTex == null)
                    return;
                int idx = GetOrImportTexture(glossTex);
                if (idx < 0)
                    return;
                roughnessMapIdx = idx;
                matFlags |= MaterialFlags.InvertRoughness;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[RasterManagerDX12] Gloss map lookup failed: {ex.Message}");
            }
        }

        private void EnsureMaterialHalTexture(Tex2D tex)
        {
            // Rebuild 1-mip material maps with a full chain so SampleGrad+aniso matches Vulkan.
            if (tex.HalTexture is TextureDX12 existing
                && tex.GenerateMipmaps
                && existing.MipLevels < 2
                && existing.Width > 1
                && existing.Height > 1)
            {
                try { existing.Dispose(); } catch { /* ignore */ }
                tex.HalTexture = null;
                _materialTexHeapIndex.Remove(tex);
            }

            if (tex.HalTexture is TextureDX12)
                return;

            // Wrong-backend HalTexture (e.g. leftover) — replace for DX12.
            if (tex.HalTexture != null)
            {
                try { tex.HalTexture.Dispose(); } catch { /* ignore */ }
                tex.HalTexture = null;
            }

            tex.PrepareHalTexture(_api);
            if (tex.HalTexture is TextureDX12)
                return;

            // Prefer an explicit path reload over GetPixelData()'s zero-fill fallback
            // (which would cache a black SRV and look like "no textures").
            byte[]? pixels = null;
            int w = 0, h = 0;
            if (!string.IsNullOrEmpty(tex.Path))
            {
                try
                {
                    byte[]? encoded = Virtual3D.Core.ResourceManager.LoadVFileData(tex.Path);
                    if (encoded != null)
                    {
                        using var ms = new System.IO.MemoryStream(encoded);
                        var image = StbImageSharp.ImageResult.FromStream(ms, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
                        w = image.Width;
                        h = image.Height;
                        pixels = image.Data;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[RasterManagerDX12] Reload texture '{tex.Path}' failed: {ex.Message}");
                }
            }

            if (pixels == null || w <= 0 || h <= 0 || pixels.Length < w * h * 4)
                return;

            var hal = _api.CreateTexture2D((uint)w, (uint)h, generateMips: true);
            hal.UploadRGBA8(pixels.AsSpan(0, w * h * 4));
            tex.HalTexture = hal;
        }

        private void ClearGtaoToOne(CommandBuffer cmd)
        {
            if (_gtaoPipeline == null) return;
            RecordGtao(cmd, Matrix4.Identity, 0f);
        }

        private void RecordGtao(CommandBuffer cmd, in Matrix4 proj, float? intensityOverride = null)
        {
            var gb = _ctx.Deferred;
            cmd.TransitionTexture(gb.Gtao, ResourceState.Undefined, ResourceState.ShaderWrite);
            _api.UpdateDescriptorSet(_gtaoSet!, new[]
            {
                new DescriptorWrite { Binding = 0, Type = DescriptorType.CombinedImageSampler, ImageView = gb.Depth.SampledView, Sampler = _ctx.NearestSampler, ImageState = ResourceState.ShaderRead },
                new DescriptorWrite { Binding = 1, Type = DescriptorType.CombinedImageSampler, ImageView = gb.Normal.SampledView, Sampler = _ctx.LinearSampler, ImageState = ResourceState.ShaderRead },
                new DescriptorWrite { Binding = 2, Type = DescriptorType.StorageImage, ImageView = gb.Gtao.StorageView, ImageState = ResourceState.ShaderWrite },
            });
            cmd.BindComputePipeline(_gtaoPipeline!);
            cmd.BindDescriptorSet(PipelineBindPoint.Compute, _gtaoPipeline!, 0, _gtaoSet!);
            var push = new GtaoPush
            {
                InvProjection = Matrix4.Invert(proj),
                FullResolution = new Vector2(gb.Width, gb.Height),
                Radius = GameRenderer.GtaoRadius,
                Intensity = intensityOverride ?? GameRenderer.GtaoIntensity,
                Quality = GameRenderer.GtaoQuality
            };
            cmd.PushConstants(_gtaoPipeline!, ShaderStage.Compute, 0, (uint)sizeof(GtaoPush), &push);
            cmd.Dispatch((gb.Gtao.Width + 7) / 8, (gb.Gtao.Height + 7) / 8, 1);
            cmd.TransitionTexture(gb.Gtao, ResourceState.ShaderWrite, ResourceState.ShaderRead);
        }

        private void RecordSsr(CommandBuffer cmd, in Matrix4 view, in Matrix4 proj)
        {
            var gb = _ctx.Deferred;
            cmd.TransitionTexture(gb.SsrColor, ResourceState.Undefined, ResourceState.ShaderWrite);

            Texture lutDummy = EnsureDummySkyLut2d();
            var atm = _atmosphereLuts ?? GameRenderer.Atmosphere as AtmosphereLutsDX12;
            Texture? trans = atm?.Transmittance;
            Texture? multi = atm?.MultiScatter;
            bool haveLuts = trans != null && !IsDisposedTexture(trans) && multi != null && !IsDisposedTexture(multi);
            Texture transTex = haveLuts ? trans! : lutDummy;
            Texture multiTex = haveLuts ? multi! : lutDummy;

            Texture? skyCube = GameRenderer.EnvironmentMap?.HalTexture;
            if (skyCube == null || IsDisposedTexture(skyCube))
                skyCube = atm?.EnvCube;
            if (skyCube == null || IsDisposedTexture(skyCube))
                skyCube = _pbrSkyEnvTex;
            if (skyCube == null || IsDisposedTexture(skyCube))
                skyCube = _prefilter;
            if (skyCube == null || IsDisposedTexture(skyCube))
                skyCube = _envCube;
            if (skyCube == null || IsDisposedTexture(skyCube))
                skyCube = lutDummy;

            _api.UpdateDescriptorSet(_ssrSet!, new[]
            {
                Sampled(0, gb.Color.SampledView),
                Sampled(1, gb.Depth.SampledView),
                Sampled(2, gb.Normal.SampledView),
                Sampled(3, gb.Albedo.SampledView),
                new DescriptorWrite { Binding = 4, Type = DescriptorType.StorageImage, ImageView = gb.SsrColor.StorageView, ImageState = ResourceState.ShaderWrite },
                Sampled(5, skyCube.SampledView),
                Sampled(6, transTex.SampledView),
                Sampled(7, multiTex.SampledView),
            });
            cmd.BindComputePipeline(_ssrPipeline!);
            cmd.BindDescriptorSet(PipelineBindPoint.Compute, _ssrPipeline!, 0, _ssrSet!);
            var constants = new CinematicSSRConstants
            {
                uProjection = proj,
                uInvProjection = Matrix4.Invert(proj),
                uView = view,
                uIntensity = 1f,
                // 400 full-res steps stalls/TDR on DX12 first frames; keep a light default.
                uMaxSteps = 48,
                uThickness = 0.5f,
                uResolutionScale = 1f,
                uDebugMode = 0
            };
            CinematicSSR.FillSkyConstants(ref constants);
            cmd.PushConstants(_ssrPipeline!, ShaderStage.Compute, 0, (uint)sizeof(CinematicSSRConstants), &constants);
            cmd.Dispatch((gb.Width + 15) / 16, (gb.Height + 15) / 16, 1);
            cmd.TransitionTexture(gb.SsrColor, ResourceState.ShaderWrite, ResourceState.TransferSrc);
            cmd.TransitionTexture(gb.Color, ResourceState.ShaderRead, ResourceState.TransferDst);
            cmd.CopyTextureRegion(gb.SsrColor, ResourceState.TransferSrc, gb.Color, ResourceState.TransferDst, 0, 0, 0, 0, gb.Width, gb.Height);
            cmd.TransitionTexture(gb.Color, ResourceState.TransferDst, ResourceState.ShaderRead);
        }

        private void RecordTonemap(CommandBuffer cmd)
        {
            var gb = _ctx.Deferred;
            _api.UpdateDescriptorSet(_tonemapSet!, new[]
            {
                Sampled(0, gb.Color.SampledView),
                Sampled(1, gb.Gtao.SampledView),
            });
            cmd.TransitionTexture(gb.SdrColor, ResourceState.Undefined, ResourceState.ColorAttachment);
            cmd.BeginRendering(new RenderPassDesc
            {
                Colors = new[]
                {
                    new RenderAttachment
                    {
                        View = gb.SdrColorView,
                        State = ResourceState.ColorAttachment,
                        Load = LoadOp.Clear,
                        Store = StoreOp.Store,
                        Clear = ClearValue.Color(0, 0, 0, 1)
                    }
                },
                Width = gb.Width,
                Height = gb.Height,
                LayerCount = 1
            });
            cmd.SetViewport(Viewport.FromSize(gb.Width, gb.Height));
            cmd.SetScissor(ScissorRect.FromSize((int)gb.Width, (int)gb.Height));
            cmd.BindPipeline(_tonemapPipeline!);
            cmd.BindDescriptorSet(PipelineBindPoint.Graphics, _tonemapPipeline!, 0, _tonemapSet!);
            var tm = new TonemapPush { Exposure = 1f, Contrast = 1f, Saturation = 1f };
            cmd.PushConstants(_tonemapPipeline!, ShaderStage.Fragment, 0, (uint)sizeof(TonemapPush), &tm);
            cmd.Draw(3);
            cmd.EndRendering();
            // Leave SDR in ColorAttachment so gizmos can Load+blend on top.
            // RecordGizmos (or present path) transitions to ShaderRead when done.
        }

        private void RecordGizmos(CommandBuffer cmd, in Matrix4 view, in Matrix4 vulkanProj)
        {
            var gbEarly = _ctx.Deferred;
            if (_gizmoPipeline == null)
            {
                RecordSceneNotes(cmd, in view, in vulkanProj);
                cmd.TransitionTexture(gbEarly.SdrColor, ResourceState.ColorAttachment, ResourceState.ShaderRead);
                return;
            }

            var roots = VulkanRasterManager.GetGizmoRoots?.Invoke();
            if (roots == null || roots.Count == 0)
            {
                RecordSceneNotes(cmd, in view, in vulkanProj);
                cmd.TransitionTexture(gbEarly.SdrColor, ResourceState.ColorAttachment, ResourceState.ShaderRead);
                return;
            }

            var comps = new List<NodeComponent>();
            foreach (var root in roots.ToArray())
                CollectGizmoRenderablesRecursive(root, comps);
            if (comps.Count == 0)
            {
                RecordSceneNotes(cmd, in view, in vulkanProj);
                cmd.TransitionTexture(gbEarly.SdrColor, ResourceState.ColorAttachment, ResourceState.ShaderRead);
                return;
            }

            var gb = _ctx.Deferred;
            // Tonemap left SDR as ColorAttachment; keep Load so we overlay.
            cmd.BeginRendering(new RenderPassDesc
            {
                Colors = new[]
                {
                    new RenderAttachment
                    {
                        View = gb.SdrColorView,
                        State = ResourceState.ColorAttachment,
                        Load = LoadOp.Load,
                        Store = StoreOp.Store
                    }
                },
                Width = gb.Width,
                Height = gb.Height,
                LayerCount = 1
            });
            cmd.SetViewport(Viewport.FromSize(gb.Width, gb.Height));
            cmd.SetScissor(ScissorRect.FromSize((int)gb.Width, (int)gb.Height));
            cmd.BindPipeline(_gizmoPipeline);

            foreach (var comp in comps)
            {
                if (comp.Owner == null || !comp.IsVisible) continue;
                Mesh? mesh = null;
                if (comp is StaticMeshComponent sm) mesh = sm.Mesh;
                else if (comp is SkeletalMeshComponent sk) mesh = sk.Mesh;
                if (mesh == null || mesh.IndexCount <= 0) continue;

                // Gizmo meshes are rebuilt often — always refresh GPU copy for this MeshId.
                UpsertMeshGpu(mesh);
                var gpu = _meshCache[mesh.MeshId];

                var mvp = comp.Owner.WorldMatrix * view * vulkanProj;
                cmd.PushConstants(_gizmoPipeline, ShaderStage.Vertex, 0, 64, &mvp);
                cmd.BindVertexBuffer(gpu.Vbo);
                cmd.BindIndexBuffer(gpu.Ibo, 0, IndexType.UInt32);
                cmd.DrawIndexed((uint)gpu.IndexCount);
            }

            cmd.EndRendering();
            RecordSceneNotes(cmd, in view, in vulkanProj);
            cmd.TransitionTexture(gb.SdrColor, ResourceState.ColorAttachment, ResourceState.ShaderRead);
        }

        private static void CollectGizmoRenderablesRecursive(GraphNode node, List<NodeComponent> components)
        {
            if (!node.IsActive || !node.IsVisible) return;
            var kids = node.Children.ToArray();
            foreach (var child in kids)
            {
                if (child is NodeComponent comp
                    && comp.IsEnabled && comp.IsVisible
                    && (comp is StaticMeshComponent || comp is SkeletalMeshComponent))
                    components.Add(comp);
            }
            foreach (var child in kids)
            {
                if (child is GraphNode gn)
                    CollectGizmoRenderablesRecursive(gn, components);
            }
        }

        /// <summary>Upload or replace mesh GPU buffers (gizmos mutate geometry with a stable MeshId).</summary>
        private void UpsertMeshGpu(Mesh mesh)
        {
            ulong vbytes = (ulong)(mesh.VertexCount * Vertex.SizeInBytes);
            ulong ibytes = (ulong)(mesh.IndexCount * sizeof(uint));
            if (_meshCache.TryGetValue(mesh.MeshId, out var cached))
            {
                // Recreate if size changed; otherwise rewrite (interactive rings).
                if (cached.Vbo.SizeBytes >= vbytes && cached.Ibo.SizeBytes >= ibytes
                    && vbytes > 0 && ibytes > 0)
                {
                    fixed (Vertex* vp = mesh.Vertices)
                        cached.Vbo.Write(0, vp, vbytes);
                    fixed (uint* ip = mesh.Indices)
                        cached.Ibo.Write(0, ip, ibytes);
                    _meshCache[mesh.MeshId] = new MeshGpu(cached.Vbo, cached.Ibo, mesh.IndexCount);
                    _shadowGeometryEpoch++;
                    return;
                }
                cached.Vbo.Dispose();
                cached.Ibo.Dispose();
                _meshCache.Remove(mesh.MeshId);
            }
            GetOrCreateMeshGpu(mesh);
        }

        public void InvalidateResolveCaches() => _clustersGenerated = false;

        public void PrewarmGlobalMeshes(ECSRegistry registry)
        {
            if (registry == null) return;
            for (int i = 0; i < registry.EntityCount; i++)
            {
                if ((registry.ComponentMask[i] & ECSRegistry.MaskRenderable) == 0) continue;
                var mesh = registry.Renderables[i].Mesh;
                if (mesh != null) GetOrCreateMeshGpu(mesh);
            }
        }

        public void WaitForGpuIdle() => _api.WaitIdle();

        public void Dispose()
        {
            if (_disposed) return;
            DestroyVsmResources();
            DisposeClouds();
            DisposePbrSky();
            foreach (var kv in _meshCache)
            {
                kv.Value.Vbo.Dispose();
                kv.Value.Ibo.Dispose();
            }
            _meshCache.Clear();
            _materialTexHeapIndex.Clear();
            for (int i = 0; i < MaxShadowMaps; i++)
            {
                _shadowMaps[i]?.Dispose();
                _shadowMaps[i] = null;
                _shadowCubes[i]?.Dispose();
                _shadowCubes[i] = null;
                if (_shadowCubeFaceDsvs[i] != null)
                {
                    foreach (var v in _shadowCubeFaceDsvs[i]!)
                        v?.Dispose();
                    _shadowCubeFaceDsvs[i] = null;
                }
            }
            DisposeBindlessVis();
            DisposeForwardResources();
            _csmBuffer?.Dispose();
            _vsmPageStub?.Dispose();
            _vsmLightStub?.Dispose();
            _vsmGlobalsStub?.Dispose();
            _vsmPointFaceStub?.Dispose();
            _vsmAtlasStub?.Dispose();
            _iblFillPipeline?.Dispose();
            _iblFillLayout?.Dispose();
            _ssrPipeline?.Dispose();
            _tonemapPipeline?.Dispose();
            _skyboxPipeline?.Dispose();
            _gizmoPipeline?.Dispose();
            _notesPipeline?.Dispose();
            _meshEditWirePipeline?.Dispose();
            _meshEditLinePipeline?.Dispose();
            _meshEditPointPipeline?.Dispose();
            _meshEditSolidPipeline?.Dispose();
            _gtaoPipeline?.Dispose();
            _lightingPipeline?.Dispose();
            _clusterCullPipeline?.Dispose();
            _clusterGenPipeline?.Dispose();
            _shadowPipeline?.Dispose();
            _vsmTileShadowPipeline?.Dispose();
            _gbufferPipeline?.Dispose();
            _pool?.Dispose();
            _ssrLayout?.Dispose();
            _tonemapLayout?.Dispose();
            _skyboxLayout?.Dispose();
            _gtaoLayout?.Dispose();
            _lightingShadow2dLayout?.Dispose();
            _lightingCubeLayout?.Dispose();
            _lightingShadowLayout?.Dispose();
            _lightingClusterLayout?.Dispose();
            _lightingGBufferLayout?.Dispose();
            _clusterCullLayout?.Dispose();
            _clusterGenLayout?.Dispose();
            _lightBuffer?.Dispose();
            _clusterAabb?.Dispose();
            _lightIndexList?.Dispose();
            _clusterLightList?.Dispose();
            _globalCounter?.Dispose();
            _globalCounterStaging?.Dispose();
            DisposePrefMipViews();
            if (_ownsIblTextures)
            {
                _irradiance?.Dispose();
                _prefilter?.Dispose();
                _brdfLut?.Dispose();
            }
            _froxel?.Dispose();
            _dummySkyLut2d?.Dispose();
            _dummySkyLut2d = null;
            _disposed = true;
        }
    }
}
