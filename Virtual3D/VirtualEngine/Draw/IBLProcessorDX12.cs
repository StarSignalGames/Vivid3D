using System;
using System.Runtime.InteropServices;
using Virtual3D.Core;
using Virtual3D.Graphics;
using Virtual3D.Graphics.DX12;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Progressive HDR → IBL bake for the DX12 HAL path (mirrors <see cref="IBLProcessor"/>).
    /// </summary>
    public static unsafe class IBLProcessorDX12
    {
        private static GraphicsAPI? _api;
        private static DescriptorPool? _pool;
        private static DescriptorSetLayout? _sampleStoreLayout;
        private static DescriptorSetLayout? _prefilterLayout;
        private static DescriptorSetLayout? _storeOnlyLayout;
        // Persistent sets — AllocateContiguous never reclaims freed slots, so alloc/release
        // per mip dispatch permanently burns the global CBV/SRV heap (and can cascade into
        // sampler-slot pressure when sets are rebuilt after failures).
        private static DescriptorSet? _sampleStoreSet;
        private static DescriptorSet? _prefilterSet;
        private static DescriptorSet? _storeOnlySet;
        private static PipelineState? _equiPipeline;
        private static PipelineState? _mipPipeline;
        private static PipelineState? _irradiancePipeline;
        private static PipelineState? _prefilterPipeline;
        private static PipelineState? _brdfPipeline;
        private static Sampler? _linearSampler;
        private static PrefilterParams _prefilterParamScratch;

        // 256 bytes → DX12 root CBV was unread on compute → all mips mirror-sharp.
        // Use 16-byte root 32-bit constants (same reliability as Vulkan push_constant).
        [StructLayout(LayoutKind.Sequential, Size = 16)]
        private struct PrefilterParams
        {
            public float Roughness;
            public float SourceResolution;
            public float MipIndex;
            public float EnvMipCount;
        }

        private const int MaxEnvMipLadder = 12;

        private static int _initEpoch;
        // 21: Karis per-sample env LOD via single-mip Texture2DArray ladder (VK textureLod parity).
        private const int RequiredInitEpoch = 21;
        private static int _bakedPrefContentEpoch;
        private const int RequiredPrefContentEpoch = 18; // 18: real Karis solid-angle LOD bake

        public static void Init(GraphicsAPI api)
        {
            if (api == null) return;
            // Recreate when API changes or bake layout epoch bumps (CBV prefilter, etc.).
            if (_api == api && _prefilterPipeline != null && _irradiancePipeline != null && _initEpoch == RequiredInitEpoch)
                return;

            // Don't mark init complete until every pipeline exists — a mid-Init failure
            // previously left equi/mip live and irradiance null, then bake crashed.
            var prevApi = _api;
            _api = api;
            try
            {
                _linearSampler?.Dispose();
                _linearSampler = api.CreateSampler(new SamplerDesc
                {
                    MinFilter = FilterMode.Linear,
                    MagFilter = FilterMode.Linear,
                    MipFilter = FilterMode.Linear,
                    AddressU = AddressMode.ClampToEdge,
                    AddressV = AddressMode.ClampToEdge,
                    AddressW = AddressMode.ClampToEdge
                });

                _pool = api.CreateDescriptorPool(new DescriptorPoolDesc
                {
                    MaxSets = 128,
                    PoolSizes = new[]
                    {
                        new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, Count = 64 },
                        new DescriptorPoolSize { Type = DescriptorType.StorageImage, Count = 64 },
                        new DescriptorPoolSize { Type = DescriptorType.UniformBuffer, Count = 32 },
                    }
                });

                _sampleStoreLayout = api.CreateDescriptorSetLayout(new[]
                {
                    new DescriptorBinding { Binding = 0, Type = DescriptorType.CombinedImageSampler, Count = 1, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 1, Type = DescriptorType.StorageImage, Count = 1, Stages = ShaderStage.Compute },
                });
                // Prefilter: t0..t11 env mip ladder + u1 dest (Karis textureLod without multi-mip SampleLevel).
                _prefilterLayout = api.CreateDescriptorSetLayout(new[]
                {
                    new DescriptorBinding { Binding = 0, Type = DescriptorType.CombinedImageSampler, Count = MaxEnvMipLadder, Stages = ShaderStage.Compute },
                    new DescriptorBinding { Binding = 1, Type = DescriptorType.StorageImage, Count = 1, Stages = ShaderStage.Compute },
                });
                _storeOnlyLayout = api.CreateDescriptorSetLayout(new[]
                {
                    new DescriptorBinding { Binding = 0, Type = DescriptorType.StorageImage, Count = 1, Stages = ShaderStage.Compute },
                });

                DescriptorPoolDX12.ReleaseSet(_sampleStoreSet);
                DescriptorPoolDX12.ReleaseSet(_prefilterSet);
                DescriptorPoolDX12.ReleaseSet(_storeOnlySet);
                _sampleStoreSet = _pool.Allocate(_sampleStoreLayout!);
                _prefilterSet = _pool.Allocate(_prefilterLayout!);
                _storeOnlySet = _pool.Allocate(_storeOnlyLayout!);

                _equiPipeline = CreateCompute("equi_to_cube.comp.hlsl", _sampleStoreLayout!, 0);
                _mipPipeline = CreateCompute("cube_mip_gen.comp.hlsl", _sampleStoreLayout!, 0);
                _irradiancePipeline = CreateCompute("irradiance.comp.hlsl", _sampleStoreLayout!, 0);
                // 16 bytes → root 32-bit constants (not 256-byte CBV).
                _prefilterPipeline = CreateCompute("prefilter.comp.hlsl", _prefilterLayout!, 16);
                _brdfPipeline = CreateCompute("brdf_lut.comp.hlsl", _storeOnlyLayout!, 0);
                _initEpoch = RequiredInitEpoch;
                _bakedPrefContentEpoch = 0; // force soft-mip rebake after pipeline recreate
                Console.WriteLine("[IBLProcessorDX12] Pipelines ready (prefilter: Karis env-mip ladder).");
            }
            catch
            {
                _api = prevApi;
                _equiPipeline = null;
                _mipPipeline = null;
                _irradiancePipeline = null;
                _prefilterPipeline = null;
                _brdfPipeline = null;
                _initEpoch = 0;
                throw;
            }
        }

        private static PipelineState CreateCompute(string shader, DescriptorSetLayout layout, uint pushBytes)
        {
            byte[] cs = DX12ShaderCompiler.LoadOrCompile(shader, DX12ShaderCompiler.ShaderKind.Compute);
            var ranges = pushBytes > 0
                ? new[] { new PushConstantRangeDesc { Stages = ShaderStage.Compute, Offset = 0, Size = pushBytes } }
                : Array.Empty<PushConstantRangeDesc>();
            return _api!.CreateComputePipeline(new ComputePipelineDesc
            {
                CS = _api.CreateShaderModule(cs),
                SetLayouts = new[] { layout },
                PushConstants = ranges
            });
        }

        public static IBLTask CreateTask(string sourcePath)
            => new IBLTask { SourcePath = sourcePath, State = IBLState.GeneratingEqui };

        public static bool Update(IBLTask task)
        {
            // Pick up epoch bumps (CBV prefilter, etc.) without requiring a full editor restart.
            if (_api != null)
                Init(_api);

            if (_api == null || _irradiancePipeline == null || _prefilterPipeline == null)
            {
                // Retry init — SceneView may have caught a prior Init failure and left pipelines null.
                if (_api == null && Virtual3D.Graphics.Graphics.IsInitialized)
                    Init(Virtual3D.Graphics.Graphics.API);
                else if (_api != null)
                    Init(_api);
                if (_api == null || _irradiancePipeline == null || _prefilterPipeline == null)
                    throw new InvalidOperationException("IBLProcessorDX12.Init must succeed before Update.");
            }

            // Stuck Finished-with-no-maps after a failed HDR load: restart equi once path is valid.
            if (task.State == IBLState.Finished
                && task.LoadFailed
                && task.EnvMapHal == null
                && !string.IsNullOrEmpty(task.SourcePath)
                && System.IO.File.Exists(task.SourcePath))
            {
                Console.WriteLine("[IBLProcessorDX12] Retrying HDR bake after prior LoadFailed...");
                task.LoadFailed = false;
                task.State = IBLState.GeneratingEqui;
            }
            // Keep the previous 8-mip cube bound until the new one is ready — never null out
            // GameRenderer.PrefilterMap here (that left RasterManager on a 1-mip sky stub).
            if (task.State == IBLState.Finished
                && _bakedPrefContentEpoch < RequiredPrefContentEpoch
                && task.EnvMapHal != null)
            {
                Console.WriteLine("[IBLProcessorDX12] Rebaking prefilter (soft mips / content epoch)...");
                task.State = IBLState.GeneratingPref;
            }

            if (task.State == IBLState.Finished) return true;

            switch (task.State)
            {
                case IBLState.GeneratingEqui:
                    Console.WriteLine("[IBLProcessorDX12] Generating cubemap...");
                    GenerateEquiToCube(task);
                    if (task.LoadFailed)
                    {
                        task.State = IBLState.Finished;
                        Console.WriteLine($"[IBLProcessorDX12] HDR load failed: {task.SourcePath}");
                        return false;
                    }
                    task.State = IBLState.GeneratingIrr;
                    break;

                case IBLState.GeneratingIrr:
                    Console.WriteLine("[IBLProcessorDX12] Generating irradiance...");
                    GenerateIrradiance(task);
                    task.State = IBLState.GeneratingPref;
                    break;

                case IBLState.GeneratingPref:
                    Console.WriteLine("[IBLProcessorDX12] Generating prefilter...");
                    GeneratePrefilter(task);
                    task.State = IBLState.GeneratingLUT;
                    break;

                case IBLState.GeneratingLUT:
                    Console.WriteLine("[IBLProcessorDX12] Generating BRDF LUT...");
                    GenerateBrdfLut(task);
                    task.State = IBLState.Finished;
                    Console.WriteLine("[IBLProcessorDX12] IBL bake complete.");
                    return true;
            }

            return false;
        }

        private static Texture CreateCube(uint size, uint mips, TextureUsage usage)
            => _api!.CreateTexture(new TextureDesc
            {
                Width = size,
                Height = size,
                Depth = 1,
                MipLevels = Math.Max(1u, mips),
                ArrayLayers = 6,
                Format = GPUFormat.R16G16B16A16Sfloat,
                Usage = usage,
                Dimension = TextureDimension.Cube
            });

        private static TextureView CubeUav(Texture tex, uint mip)
            => _api!.CreateTextureView(tex, new TextureViewDesc
            {
                Format = tex.Format,
                BaseMipLevel = mip,
                MipCount = 1,
                BaseArrayLayer = 0,
                LayerCount = 6,
                AsStorage = true
            });

        private static TextureView CubeSrvMip(Texture tex, uint mip, uint mipCount = 1)
            => _api!.CreateTextureView(tex, new TextureViewDesc
            {
                Format = tex.Format,
                BaseMipLevel = mip,
                MipCount = mipCount,
                BaseArrayLayer = 0,
                LayerCount = 6,
                AsStorage = false
            });

        private static void DispatchSampleStore(
            PipelineState pipeline,
            TextureView srcSrv,
            TextureView dstUav,
            uint groupsX, uint groupsY, uint groupsZ,
            Texture srcTex, Texture dstTex,
            void* pushData = null, uint pushSize = 0)
        {
            var set = _sampleStoreSet ?? throw new InvalidOperationException("IBLProcessorDX12 sample-store set missing.");
            _api!.UpdateDescriptorSet(set, new[]
            {
                new DescriptorWrite
                {
                    Binding = 0,
                    Type = DescriptorType.CombinedImageSampler,
                    ImageView = srcSrv,
                    Sampler = _linearSampler,
                    ImageState = ResourceState.ShaderRead
                },
                new DescriptorWrite
                {
                    Binding = 1,
                    Type = DescriptorType.StorageImage,
                    ImageView = dstUav,
                    ImageState = ResourceState.ShaderWrite
                },
            });

            _api.ExecuteImmediate(QueueKind.Graphics, cmd =>
            {
                cmd.TransitionTexture(srcTex, ResourceState.Undefined, ResourceState.ShaderRead);
                cmd.TransitionTexture(dstTex, ResourceState.Undefined, ResourceState.ShaderWrite);
                cmd.BindComputePipeline(pipeline);
                cmd.BindDescriptorSet(PipelineBindPoint.Compute, pipeline, 0, set);
                if (pushSize > 0 && pushData != null)
                    cmd.PushConstants(pipeline, ShaderStage.Compute, 0, pushSize, pushData);
                cmd.Dispatch(groupsX, groupsY, groupsZ);
                cmd.TransitionTexture(dstTex, ResourceState.ShaderWrite, ResourceState.ShaderRead);
            });
        }

        private static void DispatchPrefilterKaris(
            TextureView[] envMipViews,
            TextureView dstUav,
            uint groupsX, uint groupsY, uint groupsZ,
            Texture srcTex, Texture dstTex,
            PrefilterParams* pushData)
        {
            var set = _prefilterSet ?? throw new InvalidOperationException("IBLProcessorDX12 prefilter set missing.");
            var writes = new DescriptorWrite[MaxEnvMipLadder + 1];
            for (int i = 0; i < MaxEnvMipLadder; i++)
            {
                writes[i] = new DescriptorWrite
                {
                    Binding = 0,
                    ArrayElement = (uint)i,
                    Type = DescriptorType.CombinedImageSampler,
                    ImageView = envMipViews[i],
                    Sampler = _linearSampler,
                    ImageState = ResourceState.ShaderRead
                };
            }
            writes[MaxEnvMipLadder] = new DescriptorWrite
            {
                Binding = 1,
                Type = DescriptorType.StorageImage,
                ImageView = dstUav,
                ImageState = ResourceState.ShaderWrite
            };
            _api!.UpdateDescriptorSet(set, writes);

            _api.ExecuteImmediate(QueueKind.Graphics, cmd =>
            {
                cmd.TransitionTexture(srcTex, ResourceState.Undefined, ResourceState.ShaderRead);
                cmd.TransitionTexture(dstTex, ResourceState.Undefined, ResourceState.ShaderWrite);
                cmd.BindComputePipeline(_prefilterPipeline!);
                cmd.BindDescriptorSet(PipelineBindPoint.Compute, _prefilterPipeline!, 0, set);
                cmd.PushConstants(_prefilterPipeline!, ShaderStage.Compute, 0, 16, pushData);
                cmd.Dispatch(groupsX, groupsY, groupsZ);
                cmd.TransitionTexture(dstTex, ResourceState.ShaderWrite, ResourceState.ShaderRead);
            });
        }

        private static void GenerateEquiToCube(IBLTask task)
        {
            var hdr = new Tex2D(task.SourcePath);
            const int maxWaitMs = 120_000;
            int waited = 0;
            while (hdr.IsLoading)
            {
                if (waited >= maxWaitMs)
                {
                    Console.WriteLine($"[IBLProcessorDX12] HDR load timed out: {task.SourcePath}");
                    task.LoadFailed = true;
                    try { hdr.Dispose(); } catch { }
                    return;
                }
                System.Threading.Thread.Sleep(1);
                waited++;
            }
            if (hdr.Width <= 0 || hdr.Height <= 0)
            {
                Console.WriteLine($"[IBLProcessorDX12] HDR decode empty: {task.SourcePath}");
                task.LoadFailed = true;
                try { hdr.Dispose(); } catch { }
                return;
            }
            hdr.PrepareHalTexture(_api!);
            if (hdr.HalTexture == null)
            {
                task.LoadFailed = true;
                hdr.Dispose();
                Console.WriteLine($"[IBLProcessorDX12] HDR PrepareHalTexture failed: {task.SourcePath} ({hdr.Width}x{hdr.Height})");
                return;
            }
            Console.WriteLine($"[IBLProcessorDX12] HDR ready {hdr.Width}x{hdr.Height} format={hdr.HalTexture.Format}");

            // Match material TextureQuality (same tiers as Vulkan IBLProcessor).
            int res = EngineSettings.Current.TextureQuality switch
            {
                TextureQuality.Low => 256,
                TextureQuality.Mid => 512,
                TextureQuality.High => 512,
                _ => 1024
            };
            uint mips = (uint)Math.Floor(Math.Log2(res)) + 1;
            var env = CreateCube((uint)res, mips, TextureUsage.Sampled | TextureUsage.Storage | TextureUsage.TransferSrc | TextureUsage.TransferDst);
            var envUav = CubeUav(env, 0);

            DispatchSampleStore(
                _equiPipeline!,
                hdr.HalTexture.SampledView,
                envUav,
                (uint)res / 16, (uint)res / 16, 6,
                hdr.HalTexture, env);

            // Publish mip0 immediately so skybox/IBL can bind before mip-chain gen finishes.
            task.EnvMapHal = env;
            GameRenderer.EnvironmentMap = TexCube.FromHal(env);
            _api!.ExecuteImmediate(QueueKind.Graphics, cmd =>
            {
                cmd.TransitionTexture(env, ResourceState.Undefined, ResourceState.ShaderRead);
            });
            Console.WriteLine($"[IBLProcessorDX12] Env cube mip0 published ({env.Width}x{env.MipLevels}mips).");

            try
            {
                GenerateCubeMips(env, (uint)res, mips);
            }
            catch (Exception ex)
            {
                // Mip0 alone is enough for skybox; soft mips improve prefilter quality only.
                Console.WriteLine($"[IBLProcessorDX12] Env mip chain failed (skybox still has mip0): {ex.Message}");
            }

            hdr.Dispose();
            envUav.Dispose();
        }

        /// <summary>
        /// Filter mip chain into temporary single-mip cubes then copy back (avoids same-resource SRV+UAV).
        /// </summary>
        private static void GenerateCubeMips(Texture env, uint resolution, uint mipLevels)
        {
            if (mipLevels <= 1) return;

            uint size = resolution;
            for (uint mip = 1; mip < mipLevels; mip++)
            {
                uint nextSize = Math.Max(1u, size >> 1);
                var temp = CreateCube(nextSize, 1, TextureUsage.Sampled | TextureUsage.Storage | TextureUsage.TransferSrc);
                var srcView = CubeSrvMip(env, mip - 1, 1);
                var dstUav = CubeUav(temp, 0);

                uint gx = Math.Max(1u, (nextSize + 7) / 8);
                uint gy = Math.Max(1u, (nextSize + 7) / 8);
                DispatchSampleStore(_mipPipeline!, srcView, dstUav, gx, gy, 6, env, temp);

                _api!.ExecuteImmediate(QueueKind.Graphics, cmd =>
                {
                    cmd.TransitionTexture(temp, ResourceState.Undefined, ResourceState.TransferSrc);
                    cmd.TransitionTexture(env, ResourceState.Undefined, ResourceState.TransferDst);
                    for (uint face = 0; face < 6; face++)
                        cmd.CopyTextureSubresource(temp, 0, face, env, mip, face);
                    cmd.TransitionTexture(env, ResourceState.TransferDst, ResourceState.ShaderRead);
                });

                srcView.Dispose();
                dstUav.Dispose();
                temp.Dispose();
                size = nextSize;
            }
        }

        private static void GenerateIrradiance(IBLTask task)
        {
            const int res = 32;
            var irr = CreateCube((uint)res, 1, TextureUsage.Sampled | TextureUsage.Storage);
            var uav = CubeUav(irr, 0);
            DispatchSampleStore(
                _irradiancePipeline!,
                task.EnvMapHal!.SampledView,
                uav,
                (uint)res / 16, (uint)res / 16, 6,
                task.EnvMapHal, irr);
            task.IrradianceMapHal = irr;
            GameRenderer.IrradianceMap = TexCube.FromHal(irr);
            uav.Dispose();
            _api!.ExecuteImmediate(QueueKind.Graphics, cmd =>
            {
                cmd.TransitionTexture(irr, ResourceState.Undefined, ResourceState.ShaderRead);
            });
            Console.WriteLine($"[IBLProcessorDX12] Irradiance published ({irr.Width}).");
        }

        private static void GeneratePrefilter(IBLTask task)
        {
            const int res = 512;
            const uint mips = 8;
            var pref = CreateCube((uint)res, mips, TextureUsage.Sampled | TextureUsage.Storage);
            if (pref.MipLevels < 2)
                Console.WriteLine($"[IBLProcessorDX12] FATAL: CreateCube returned MipLevels={pref.MipLevels} (expected {mips})");
            float sourceRes = task.EnvMapHal!.Width;
            uint envMips = Math.Max(1u, task.EnvMapHal.MipLevels);

            // Single-mip env ladder for Karis textureLod (multi-mip SampleLevel sticks at mip0 on DX12).
            var envMipViews = new TextureView[MaxEnvMipLadder];
            for (int i = 0; i < MaxEnvMipLadder; i++)
            {
                uint mip = (uint)Math.Min(i, (int)envMips - 1);
                envMipViews[i] = _api!.CreateTextureView(task.EnvMapHal, new TextureViewDesc
                {
                    Format = task.EnvMapHal.Format,
                    BaseMipLevel = mip,
                    MipCount = 1,
                    BaseArrayLayer = 0,
                    LayerCount = 6,
                    AsStorage = false,
                    AsTexture2DArray = true
                });
            }

            try
            {
                for (uint m = 0; m < mips; m++)
                {
                    uint size = (uint)(res >> (int)m);
                    float roughness = m / (float)(mips - 1);
                    var uav = CubeUav(pref, m);
                    _prefilterParamScratch = new PrefilterParams
                    {
                        Roughness = roughness,
                        SourceResolution = sourceRes,
                        MipIndex = m,
                        EnvMipCount = envMips
                    };

                    uint gx = Math.Max(1u, (size + 15) / 16);
                    uint gy = Math.Max(1u, (size + 15) / 16);
                    PrefilterParams localParams = _prefilterParamScratch;
                    DispatchPrefilterKaris(
                        envMipViews,
                        uav,
                        gx, gy, 6,
                        task.EnvMapHal,
                        pref,
                        &localParams);
                    uav.Dispose();
                    Console.WriteLine(
                        $"[IBLProcessorDX12] Prefilter mip {m}/{mips - 1} size={size} roughness={roughness:F3} Karis envMips={envMips}");
                }
            }
            catch
            {
                pref.Dispose();
                throw;
            }
            finally
            {
                foreach (var v in envMipViews)
                    v?.Dispose();
            }

            var oldPref = task.PrefilterMapHal;
            task.PrefilterMapHal = pref;
            GameRenderer.PrefilterMap = TexCube.FromHal(pref);
            _bakedPrefContentEpoch = RequiredPrefContentEpoch;
            _api!.ExecuteImmediate(QueueKind.Graphics, cmd =>
            {
                cmd.TransitionTexture(pref, ResourceState.Undefined, ResourceState.ShaderRead);
            });
            if (oldPref != null && !ReferenceEquals(oldPref, pref))
            {
                try { oldPref.Dispose(); } catch { /* best effort */ }
            }
            Console.WriteLine($"[IBLProcessorDX12] Prefilter rebake complete ({pref.Width}x{pref.MipLevels}mips, published to GameRenderer).");
        }

        private static void GenerateBrdfLut(IBLTask task)
        {
            const int res = 512;
            var lut = _api!.CreateTexture(new TextureDesc
            {
                Width = (uint)res,
                Height = (uint)res,
                Depth = 1,
                MipLevels = 1,
                ArrayLayers = 1,
                Format = GPUFormat.R16G16Sfloat,
                Usage = TextureUsage.Sampled | TextureUsage.Storage,
                Dimension = TextureDimension.Tex2D
            });

            var set = _storeOnlySet ?? throw new InvalidOperationException("IBLProcessorDX12 store-only set missing.");
            _api.UpdateDescriptorSet(set, new[]
            {
                new DescriptorWrite
                {
                    Binding = 0,
                    Type = DescriptorType.StorageImage,
                    ImageView = lut.StorageView,
                    ImageState = ResourceState.ShaderWrite
                }
            });

            _api.ExecuteImmediate(QueueKind.Graphics, cmd =>
            {
                cmd.TransitionTexture(lut, ResourceState.Undefined, ResourceState.ShaderWrite);
                cmd.BindComputePipeline(_brdfPipeline!);
                cmd.BindDescriptorSet(PipelineBindPoint.Compute, _brdfPipeline!, 0, set);
                cmd.Dispatch((uint)res / 16, (uint)res / 16, 1);
                cmd.TransitionTexture(lut, ResourceState.ShaderWrite, ResourceState.ShaderRead);
            });

            task.BrdfLUTHal = lut;
        }

        /// <summary>
        /// Bake irradiance (optional) + prefilter from an existing env cubemap (PBR sky path).
        /// </summary>
        public static void BakeFilteredMapsFromEnv(IBLTask task, bool ensureBrdfLut = true, bool bakeIrradiance = true)
        {
            if (_api == null || task.EnvMapHal == null)
                throw new InvalidOperationException("IBLProcessorDX12 not ready or EnvMapHal missing.");

            Init(_api);

            if (bakeIrradiance)
            {
                task.IrradianceMapHal?.Dispose();
                task.IrradianceMapHal = null;
                GenerateIrradiance(task);
            }
            else
            {
                task.IrradianceMapHal?.Dispose();
                task.IrradianceMapHal = null;
            }

            task.PrefilterMapHal?.Dispose();
            task.PrefilterMapHal = null;
            GeneratePrefilter(task);

            if (ensureBrdfLut && task.BrdfLUTHal == null && GameRenderer.BrdfLUT?.HalTexture == null)
                GenerateBrdfLut(task);
            else if (ensureBrdfLut && task.BrdfLUTHal == null && GameRenderer.BrdfLUT?.HalTexture != null)
                task.BrdfLUTHal = null;

            task.State = IBLState.Finished;
        }

        /// <summary>Public mip-chain builder for clear-sky env cubes.</summary>
        public static void GenerateCubeMipmapsPublic(Texture env)
        {
            if (_api == null || env == null) return;
            Init(_api);
            GenerateCubeMips(env, env.Width, Math.Max(1u, env.MipLevels));
        }
    }
}
