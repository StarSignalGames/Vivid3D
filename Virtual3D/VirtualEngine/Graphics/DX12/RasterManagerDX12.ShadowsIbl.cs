using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.ECS;
using Virtual3D.World;

namespace Virtual3D.Graphics.DX12
{
    /// <summary>Point cube shadows + directional CSM + IBL fill + VSM stubs.</summary>
    public unsafe sealed partial class RasterManagerDX12
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct DirectionalCsmEntryDx
        {
            public Matrix4 CascadeViewProj0;
            public Matrix4 CascadeViewProj1;
            public Matrix4 CascadeViewProj2;
            public Matrix4 CascadeViewProj3;
            public Vector4 Splits;
            public Vector4 Info; // xy atlas scale, z cascade count, w valid
            public Vector4 CascadeParams0;
            public Vector4 CascadeParams1;
            public Vector4 CascadeParams2;
            public Vector4 CascadeParams3;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IblFillPush
        {
            public Vector3 SkyColor;
            public uint Mode;
        }

        private readonly Texture?[] _shadowCubes = new Texture?[MaxShadowMaps];
        private readonly TextureView?[] _shadowCubeSrvs = new TextureView?[MaxShadowMaps];
        private readonly TextureView?[][] _shadowCubeFaceDsvs = new TextureView?[MaxShadowMaps][];
        private readonly DirectionalCsmEntryDx[] _csmCpu = new DirectionalCsmEntryDx[MaxShadowMaps];
        private GPUBuffer? _csmBuffer;
        private GPUBuffer? _vsmPageStub;
        private GPUBuffer? _vsmLightStub;
        private GPUBuffer? _vsmGlobalsStub;
        private GPUBuffer? _vsmPointFaceStub;
        private Texture? _vsmAtlasStub;
        private bool _iblFilled;
        private PipelineState? _iblFillPipeline;
        private DescriptorSetLayout? _iblFillLayout;
        private DescriptorSet? _iblFillSet;
        private TextureView? _iblIrrUav;
        private TextureView? _iblPrefUav;
        private TextureView? _iblBrdfUav;

        /// <summary>
        /// Wait for the background HDR bake — do not allocate temp IBL cubes.
        /// Lighting uses hemisphere ambient until real irr/pref/LUT are published.
        /// </summary>
        private void EnsureIblFilled()
        {
            SyncIblFromRenderer();
        }

        /// <summary>No temp placeholders — only adopt finished bake results.</summary>
        private void EnsureIblPlaceholdersAlive()
        {
            SyncIblFromRenderer();
        }

        private static bool IsDisposedTexture(Texture tex)
            => tex is TextureDX12 dx && dx.IsDisposed;

        /// <summary>
        /// True once a usable multi-mip (or clear-sky env) probe is bound for specular / sky fill.
        /// </summary>
        private bool HasRealPrefilter
        {
            get
            {
                if (_prefilter == null || IsDisposedTexture(_prefilter))
                    return false;
                if (GameRenderer.UsesPbrSky)
                {
                    // Clear-sky env/pref are 128²; accept env even if mip gen failed (mip0 is enough for sky).
                    if (_prefilter.Width < 32)
                        return false;
                    if (_pbrSkyPrefTex != null && ReferenceEquals(_prefilter, _pbrSkyPrefTex))
                        return _prefilter.MipLevels >= 2 || _prefilter.Width >= 64;
                    if (_pbrSkyEnvTex != null && ReferenceEquals(_prefilter, _pbrSkyEnvTex))
                        return true;
                    return _prefilter.Width >= 64 && _prefilter.Width <= 256;
                }
                return _prefilter.MipLevels >= 2 && _prefilter.Width >= 256;
            }
        }

        private Texture EnsureShadowCube(int slot, uint res)
        {
            var existing = _shadowCubes[slot];
            if (existing != null && existing.Width == res)
                return existing;
            existing?.Dispose();
            if (_shadowCubeFaceDsvs[slot] != null)
            {
                foreach (var v in _shadowCubeFaceDsvs[slot]!)
                    v?.Dispose();
            }

            var tex = _api.CreateTexture(new TextureDesc
            {
                Width = res, Height = res, Depth = 1, MipLevels = 1, ArrayLayers = 6,
                Format = GPUFormat.D32Sfloat,
                Usage = TextureUsage.DepthStencil | TextureUsage.Sampled,
                Dimension = TextureDimension.Cube
            });
            _shadowCubes[slot] = tex;
            _shadowCubeSrvs[slot] = tex.SampledView;
            var faces = new TextureView[6];
            for (uint f = 0; f < 6; f++)
            {
                faces[f] = _api.CreateTextureView(tex, new TextureViewDesc
                {
                    Format = GPUFormat.D32Sfloat,
                    BaseMipLevel = 0,
                    MipCount = 1,
                    BaseArrayLayer = f,
                    LayerCount = 1,
                    DepthAspect = true
                });
            }
            _shadowCubeFaceDsvs[slot] = faces;
            return tex;
        }

        private void RecordPointShadowCube(CommandBuffer cmd, ECSRegistry registry, Texture cube, TextureView[] faceDsvs, Vector3 lightPos, float far, Matrix4 zRemap)
        {
            if (_shadowPipeline == null) return;
            var proj = Matrix4.CreatePerspectiveFieldOfView(MathHelper.PiOver2, 1f, 0.1f, far * 1.5f) * zRemap;
            Vector3[] targets =
            {
                lightPos + Vector3.UnitX, lightPos - Vector3.UnitX,
                lightPos + Vector3.UnitY, lightPos - Vector3.UnitY,
                lightPos + Vector3.UnitZ, lightPos - Vector3.UnitZ
            };
            Vector3[] ups =
            {
                -Vector3.UnitY, -Vector3.UnitY,
                Vector3.UnitZ, -Vector3.UnitZ,
                -Vector3.UnitY, -Vector3.UnitY
            };

            cmd.TransitionTexture(cube, ResourceState.Undefined, ResourceState.DepthAttachment);
            for (int f = 0; f < 6; f++)
            {
                var view = Matrix4.LookAt(lightPos, targets[f], ups[f]);
                var lightVP = view * proj;
                cmd.BeginRendering(new RenderPassDesc
                {
                    Colors = Array.Empty<RenderAttachment>(),
                    Depth = new RenderAttachment
                    {
                        View = faceDsvs[f],
                        State = ResourceState.DepthAttachment,
                        Load = LoadOp.Clear,
                        Store = StoreOp.Store,
                        Clear = ClearValue.DepthStencil(1f)
                    },
                    Width = cube.Width,
                    Height = cube.Height,
                    LayerCount = 1
                });
                cmd.SetViewport(Viewport.FromSizeYFlipped(cube.Width, cube.Height));
                cmd.SetScissor(ScissorRect.FromSize((int)cube.Width, (int)cube.Height));
                cmd.BindPipeline(_shadowPipeline);
                // Match Vulkan point cubes: radial depth (lightType==0). ShadowPoint compares length/range.
                DrawShadowCasters(cmd, registry, lightVP, lightPos, far, lightType: 0);
                cmd.EndRendering();
            }
            cmd.TransitionTexture(cube, ResourceState.DepthAttachment, ResourceState.ShaderRead);
        }

        private readonly List<Vector3> _cascadeBoundsScratch = new(128);

        private void DrawShadowCasters(CommandBuffer cmd, ECSRegistry registry, Matrix4 lightViewProj,
            Vector3 lightPos = default, float farPlane = 1f, int lightType = 1)
        {
            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (!registry.EntityActive[i] || (registry.ComponentMask[i] & ECSRegistry.MaskRenderable) == 0) continue;
                ref var rend = ref registry.Renderables[i];
                if (!rend.CastShadows || rend.Mesh == null || rend.Mesh.IndexCount == 0) continue;
                if ((registry.ComponentMask[i] & ECSRegistry.MaskTransform) == 0) continue;
                var gpu = GetOrCreateMeshGpu(rend.Mesh);
                var model = registry.Transforms[i].WorldMatrix;
                var mvp = model * lightViewProj;
                var push = new ShadowPush
                {
                    MVP = mvp,
                    Model = model,
                    LightPos = lightPos,
                    FarPlane = farPlane,
                    LightType = lightType
                };
                cmd.PushConstants(_shadowPipeline!, ShaderStage.Vertex | ShaderStage.Fragment, 0, (uint)sizeof(ShadowPush), &push);
                cmd.BindVertexBuffer(gpu.Vbo);
                cmd.BindIndexBuffer(gpu.Ibo, 0, IndexType.UInt32);
                cmd.DrawIndexed((uint)gpu.IndexCount);
            }
        }

        private static void ComputeCascadeSplitDistances(float nearPlane, float farPlane, int cascadeCount, float lambda, Span<float> splits)
        {
            nearPlane = Math.Max(nearPlane, 0.01f);
            farPlane = Math.Max(farPlane, nearPlane + 0.01f);
            cascadeCount = Math.Max(cascadeCount, 1);

            for (int i = 0; i < cascadeCount; i++)
            {
                float p = (i + 1) / (float)cascadeCount;
                float logSplit = nearPlane * MathF.Pow(farPlane / nearPlane, p);
                float uniformSplit = nearPlane + (farPlane - nearPlane) * p;
                splits[i] = lambda * logSplit + (1f - lambda) * uniformSplit;
            }
        }

        private static void ComputeSplitFrustumCornersWorld(Matrix4 view, Matrix4 proj, float splitNear, float splitFar, Span<Vector3> corners)
        {
            splitNear = Math.Max(splitNear, 0.01f);
            splitFar = Math.Max(splitFar, splitNear + 0.01f);

            float invTanHalfFov = proj.M22;
            if (MathF.Abs(invTanHalfFov) < 1e-6f)
                invTanHalfFov = 1f;
            float tanHalfFov = 1f / invTanHalfFov;
            float aspect = proj.M22 / Math.Max(proj.M11, 1e-6f);

            float nearY = tanHalfFov * splitNear;
            float nearX = nearY * aspect;
            float farY = tanHalfFov * splitFar;
            float farX = farY * aspect;

            var invView = view.Inverted();
            ReadOnlySpan<Vector3> viewCorners = stackalloc Vector3[8]
            {
                new(-nearX, -nearY, -splitNear), new( nearX, -nearY, -splitNear),
                new(-nearX,  nearY, -splitNear), new( nearX,  nearY, -splitNear),
                new(-farX,  -farY, -splitFar),  new( farX,  -farY, -splitFar),
                new(-farX,   farY, -splitFar),  new( farX,   farY, -splitFar),
            };

            for (int i = 0; i < 8; i++)
                corners[i] = Vector3.TransformPosition(viewCorners[i], invView);
        }

        private static float ViewDepthFromWorld(Matrix4 view, Vector3 worldPos)
        {
            var v = view * new Vector4(worldPos, 1f);
            return -v.Z / Math.Max(v.W, 1e-6f);
        }

        private static void FillWorldAabbCorners(in Virtual3D.Core.BoundingBox aabb, Span<Vector3> corners)
        {
            var min = aabb.Min;
            var max = aabb.Max;
            int i = 0;
            for (int z = 0; z < 2; z++)
            {
                float pz = z == 0 ? min.Z : max.Z;
                for (int y = 0; y < 2; y++)
                {
                    float py = y == 0 ? min.Y : max.Y;
                    for (int x = 0; x < 2; x++)
                    {
                        float px = x == 0 ? min.X : max.X;
                        corners[i++] = new Vector3(px, py, pz);
                    }
                }
            }
        }

        private static Virtual3D.Core.BoundingBox ResolveShadowCasterWorldAabb(in ERenderable renderable, in ETransform transform)
        {
            var worldAabb = renderable.WorldAABB;
            if (renderable.IsSkeletal || (worldAabb.Min == Vector3.Zero && worldAabb.Max == Vector3.Zero))
            {
                worldAabb = renderable.Mesh!.LocalAABB.Transform(transform.WorldMatrix);
                if (renderable.IsSkeletal)
                {
                    Vector3 size = worldAabb.Max - worldAabb.Min;
                    float pad = Math.Max(Math.Max(size.X, Math.Max(size.Y, size.Z)) * 0.5f, 1.5f);
                    worldAabb.Min -= new Vector3(pad);
                    worldAabb.Max += new Vector3(pad);
                }
            }
            return worldAabb;
        }

        private void AppendCascadeSceneBounds(
            ECSRegistry registry,
            Matrix4 view,
            Matrix4 proj,
            float splitNear,
            float splitFar,
            float cameraFarPlane,
            bool isLastCascade,
            ReadOnlySpan<Vector3> frustumCorners,
            List<Vector3> points)
        {
            points.Clear();
            for (int i = 0; i < frustumCorners.Length; i++)
                points.Add(frustumCorners[i]);

            var viewProj = proj * view;
            float depthMin = splitNear * 0.75f;
            float depthMax = splitFar * 1.35f;
            float blockerMaxDepth = isLastCascade
                ? cameraFarPlane * 1.05f
                : Math.Min(Math.Max(splitFar * 2.5f, splitFar + 80f), cameraFarPlane * 1.05f);

            void TryAddReceiverPoint(Vector3 worldPos)
            {
                float viewDepth = ViewDepthFromWorld(view, worldPos);
                if (viewDepth < depthMin || viewDepth > depthMax)
                    return;

                var clip = viewProj * new Vector4(worldPos, 1f);
                if (MathF.Abs(clip.W) < 1e-6f)
                    return;

                float invW = 1f / clip.W;
                float ndcX = clip.X * invW;
                float ndcY = clip.Y * invW;
                if (ndcX < -2.25f || ndcX > 2.25f || ndcY < -2.25f || ndcY > 2.25f)
                    return;

                points.Add(worldPos);
            }

            void TryAddBlockerPoint(Vector3 worldPos)
            {
                float viewDepth = ViewDepthFromWorld(view, worldPos);
                if (viewDepth < 0.05f || viewDepth > blockerMaxDepth)
                    return;
                points.Add(worldPos);
            }

            Span<Vector3> corners = stackalloc Vector3[8];
            for (int e = 0; e < registry.EntityCount; e++)
            {
                if (!registry.EntityActive[e] || (registry.ComponentMask[e] & ECSRegistry.MaskRenderable) == 0)
                    continue;
                ref var renderable = ref registry.Renderables[e];
                if (!renderable.CastShadows || renderable.Mesh == null)
                    continue;
                if ((registry.ComponentMask[e] & ECSRegistry.MaskTransform) == 0)
                    continue;

                ref var transform = ref registry.Transforms[e];
                var worldAabb = ResolveShadowCasterWorldAabb(renderable, transform);
                if (!Virtual3D.Draw.ShadowCascadeFit.TryGetCascadeCasterCorners(worldAabb, frustumCorners, corners, out int cornerCount))
                    continue;

                for (int c = 0; c < cornerCount; c++)
                {
                    TryAddBlockerPoint(corners[c]);
                    TryAddReceiverPoint(corners[c]);
                }
            }
        }

        private static Vector3 SnapDirectionalShadowFocus(Vector3 focus, Vector3 lightDir, Vector3 up, float orthoSize, uint shadowRes)
        {
            float texelWorldSize = (2f * orthoSize) / Math.Max(shadowRes, 1u);
            if (texelWorldSize <= 1e-6f)
                return focus;

            Vector3 right = Vector3.Normalize(Vector3.Cross(up, lightDir));
            Vector3 shadowUp = Vector3.Normalize(Vector3.Cross(lightDir, right));
            float x = Vector3.Dot(focus, right);
            float y = Vector3.Dot(focus, shadowUp);
            float z = Vector3.Dot(focus, lightDir);
            x = MathF.Round(x / texelWorldSize) * texelWorldSize;
            y = MathF.Round(y / texelWorldSize) * texelWorldSize;
            z = MathF.Round(z / texelWorldSize) * texelWorldSize;
            return right * x + shadowUp * y + lightDir * z;
        }

        private void ComputeCascadeViewProj(
            ReadOnlySpan<Vector3> boundPoints,
            Vector3 lightDir,
            Vector3 up,
            Matrix4 zRemap,
            uint cascadeTexelRes,
            out Matrix4 shadowView,
            out Matrix4 shadowProj,
            out float worldTexel,
            out float inverseDepthRange,
            float fitRadiusPadFraction = 0.08f,
            float fitRadiusPadTexels = 2f)
        {
            worldTexel = 1f;
            inverseDepthRange = 1f;
            if (boundPoints.Length == 0)
            {
                shadowView = Matrix4.Identity;
                shadowProj = Matrix4.Identity;
                return;
            }

            Vector3 right = Vector3.Normalize(Vector3.Cross(up, lightDir));
            Vector3 shadowUp = Vector3.Normalize(Vector3.Cross(lightDir, right));

            Virtual3D.Draw.ShadowCascadeFit.FitCascadeOrtho(
                boundPoints, lightDir, right, shadowUp, cascadeTexelRes,
                out float centerR, out float centerU, out float half, out float minD, out float maxD,
                fitRadiusPadFraction, fitRadiusPadTexels);

            worldTexel = (2f * half) / Math.Max(cascadeTexelRes, 1u);
            float nearPad = Math.Max(worldTexel * 6f, 2f);
            float originD = minD - nearPad;
            Vector3 shadowOrigin = right * centerR + shadowUp * centerU + lightDir * originD;
            shadowView = Matrix4.LookAt(shadowOrigin, shadowOrigin + lightDir, shadowUp);
            float depthRange = Math.Max((maxD - originD) + nearPad, 1f);
            inverseDepthRange = 1f / depthRange;
            shadowProj = Matrix4.CreateOrthographicOffCenter(-half, half, -half, half, 0.1f, depthRange) * zRemap;
        }

        private void RecordDirectionalCsm(CommandBuffer cmd, ECSRegistry registry, int slot, uint shadowRes, Vector3 lightDir, Vector3 up, Matrix4 zRemap, float near, float far)
        {
            DirectionalShadowProfile profile = EngineSettings.GetDirectionalShadowProfile();
            int cascadeCount = Math.Clamp(profile.CascadeCount, 1, 4);
            // Atlas size is this light's Shadow Quality. The profile owns cascades and splits.
            var map = EnsureShadowMap(slot, shadowRes);
            uint tile = shadowRes / 2;

            float nearPlane = Math.Max(near, 0.1f);
            float cameraFar = Math.Max(far, nearPlane + 1f);
            float requestedMax = GameRenderer.DirectionalCsmMaxDistance;
            float csmFar = requestedMax > nearPlane ? Math.Min(cameraFar, requestedMax) : cameraFar;

            Span<float> splits = stackalloc float[cascadeCount];
            float splitNearPlane = Math.Max(nearPlane, 1.0f);
            ComputeCascadeSplitDistances(splitNearPlane, csmFar, cascadeCount, profile.SplitLambda, splits);
            if (cascadeCount > 0)
                splits[0] = Math.Min(splits[0], nearPlane + profile.Cascade0MaxDistance);
            for (int i = 1; i < cascadeCount; i++)
                splits[i] = Math.Max(splits[i], splits[i - 1] + 1f);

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
            cmd.BindPipeline(_shadowPipeline!);

            Span<Vector3> frustumCorners = stackalloc Vector3[8];
            var cascadeVP = new Matrix4[4];
            var cascadeTexel = new float[4];
            var cascadeInvDepth = new float[4];
            var cascadeNear = new float[4];

            for (int c = 0; c < cascadeCount; c++)
            {
                float nominalNear = c == 0 ? nearPlane : splits[c - 1];
                float splitNear = c == 0
                    ? nearPlane
                    : Math.Max(nearPlane, nominalNear - (nominalNear - (c > 1 ? splits[c - 2] : nearPlane)) * 0.12f);
                float splitFar = splits[c];
                ComputeSplitFrustumCornersWorld(_frameView, _frameProj, splitNear, splitFar, frustumCorners);
                bool isLastCascade = c == cascadeCount - 1;
                AppendCascadeSceneBounds(
                    registry, _frameView, _frameProj, splitNear, splitFar, csmFar, isLastCascade,
                    frustumCorners, _cascadeBoundsScratch);
                ComputeCascadeViewProj(
                    CollectionsMarshal.AsSpan(_cascadeBoundsScratch),
                    lightDir, up, zRemap, tile,
                    out var cascadeView, out var cascadeProj,
                    out cascadeTexel[c], out cascadeInvDepth[c],
                    profile.FitRadiusPadFraction, profile.FitRadiusPadTexels);
                cascadeNear[c] = splitNear;
                cascadeVP[c] = cascadeView * cascadeProj;

                int col = c % 2, row = c / 2;
                // D3D12 clip +Y maps to the top of a positive-height viewport; Vulkan clip +Y
                // maps to the bottom. Sampling uses Vulkan-style ndc*0.5+0.5 — flip Y at record
                // time with a negative-height viewport so UV polarity matches.
                cmd.SetViewport(new Viewport
                {
                    X = col * tile,
                    Y = (row + 1) * tile,
                    Width = tile,
                    Height = -(float)tile,
                    MinDepth = 0,
                    MaxDepth = 1
                });
                cmd.SetScissor(new ScissorRect { X = (int)(col * tile), Y = (int)(row * tile), Width = (int)tile, Height = (int)tile });
                DrawShadowCasters(cmd, registry, cascadeVP[c]);
            }
            cmd.EndRendering();
            cmd.TransitionTexture(map, ResourceState.DepthAttachment, ResourceState.ShaderRead);

            _csmCpu[slot] = new DirectionalCsmEntryDx
            {
                CascadeViewProj0 = cascadeVP[0],
                CascadeViewProj1 = cascadeVP[Math.Min(1, cascadeCount - 1)],
                CascadeViewProj2 = cascadeVP[Math.Min(2, cascadeCount - 1)],
                CascadeViewProj3 = cascadeVP[Math.Min(3, cascadeCount - 1)],
                Splits = new Vector4(
                    cascadeCount > 0 ? splits[0] : csmFar,
                    cascadeCount > 1 ? splits[1] : csmFar,
                    cascadeCount > 2 ? splits[2] : csmFar,
                    csmFar),
                Info = new Vector4(0.5f, 0.5f, cascadeCount, 1f),
                CascadeParams0 = new Vector4(cascadeTexel[0], cascadeInvDepth[0], cascadeNear[0], splits[0]),
                CascadeParams1 = new Vector4(cascadeTexel[Math.Min(1, cascadeCount - 1)], cascadeInvDepth[Math.Min(1, cascadeCount - 1)], cascadeNear[Math.Min(1, cascadeCount - 1)], splits[Math.Min(1, cascadeCount - 1)]),
                CascadeParams2 = new Vector4(cascadeTexel[Math.Min(2, cascadeCount - 1)], cascadeInvDepth[Math.Min(2, cascadeCount - 1)], cascadeNear[Math.Min(2, cascadeCount - 1)], splits[Math.Min(2, cascadeCount - 1)]),
                CascadeParams3 = new Vector4(cascadeTexel[Math.Min(3, cascadeCount - 1)], cascadeInvDepth[Math.Min(3, cascadeCount - 1)], cascadeNear[Math.Min(3, cascadeCount - 1)], splits[Math.Min(3, cascadeCount - 1)])
            };
            EnsureBuffer(ref _csmBuffer, (ulong)(MaxShadowMaps * sizeof(DirectionalCsmEntryDx)), GPUBufferUsage.Vertex);
            fixed (DirectionalCsmEntryDx* p = _csmCpu)
                _csmBuffer!.Write(0, p, (ulong)(MaxShadowMaps * sizeof(DirectionalCsmEntryDx)));
        }

        private void EnsureVsmStubs()
        {
            // Minimal stubs so deferred_light_clustered can bind space2 VSM resources (Pad2!=1 skips sampling).
            if (_vsmGlobalsStub != null) return;
            _vsmGlobalsStub = _api.CreateBuffer(64, GPUBufferUsage.Vertex, GPUMemoryUsage.HostVisible);
            _vsmPageStub = _api.CreateBuffer(256, GPUBufferUsage.Vertex, GPUMemoryUsage.HostVisible);
            _vsmLightStub = _api.CreateBuffer(256, GPUBufferUsage.Vertex, GPUMemoryUsage.HostVisible);
            _vsmPointFaceStub = _api.CreateBuffer(256, GPUBufferUsage.Vertex, GPUMemoryUsage.HostVisible);
            _vsmAtlasStub = _api.CreateTexture(new TextureDesc
            {
                Width = 1, Height = 1, Depth = 1, MipLevels = 1, ArrayLayers = 1,
                Format = GPUFormat.R32Sfloat,
                Usage = TextureUsage.Sampled,
                Dimension = TextureDimension.Tex2D
            });
        }
    }
}
