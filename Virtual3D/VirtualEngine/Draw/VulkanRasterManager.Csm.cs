using System;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.Core;
using Virtual3D.ECS;
using Virtual3D.Graphics.Vulkan;
using Virtual3D.World;

namespace Virtual3D.Draw
{
    public unsafe partial class VulkanRasterManager
    {
        private static readonly int DirectionalCsmEntryBytes = 352; // 4×mat4 + 6×vec4
        private static readonly int DirectionalCsmSlotCount = MaxShadowSlots;
        private static readonly ulong DirectionalCsmBufferBytes = (ulong)(DirectionalCsmSlotCount * DirectionalCsmEntryBytes);

        /// <summary>GPU-side sun shadow matrix. One full-atlas bake; the extra cascades repeat it.</summary>
        public struct DirectionalCsmEntry
        {
            public Matrix4 CascadeViewProj0;
            public Matrix4 CascadeViewProj1;
            public Matrix4 CascadeViewProj2;
            public Matrix4 CascadeViewProj3;
            /// <summary>View-space split distances. A baked sun mask sets these far enough that the shader never fades the bake.</summary>
            public Vector4 Splits;
            /// <summary>X/Y = atlas tile size (1 = full map). Z = cascade count. W = 1 when valid.</summary>
            public Vector4 Info;
            /// <summary>X = world units/texel, Y = inverse light-space depth range, Z = ShadowBias (world-unit scale).</summary>
            public Vector4 CascadeParams0;
            public Vector4 CascadeParams1;
            public Vector4 CascadeParams2;
            public Vector4 CascadeParams3;
        }

        private Virtual3D.Graphics.GPUBuffer? _directionalCsmBuffer;
        private readonly DirectionalCsmEntry[] _directionalCsmCpu = new DirectionalCsmEntry[MaxShadowSlots];
        private bool _directionalCsmDirty = true;

        /// <summary>
        /// One world-fixed sun depth of static casters. Camera motion does not invalidate it.
        /// Dynamic casters are composited on top only when their pose changes.
        /// </summary>
        private struct SunShadowMaskState
        {
            public bool Valid;
            public Vector3 LightDir;
            public uint GeometryEpoch;
            public uint Resolution;
            public uint DynamicsPose;
            public Matrix4 View;
            public Matrix4 Proj;
            public float WorldTexel;
            public float InverseDepthRange;
        }

        private readonly SunShadowMaskState[] _sunShadowMask = new SunShadowMaskState[MaxShadowSlots];
        /// <summary>While set, the sun bake draws every static caster in the mask, including ones far from the camera.</summary>
        private bool _sunShadowMaskBake;

        private void EnsureDirectionalCsmBuffer()
        {
            ulong size = DirectionalCsmBufferBytes;
            if (_directionalCsmBuffer != null && _directionalCsmBuffer.SizeBytes >= size)
                return;

            _directionalCsmBuffer?.Dispose();
            _directionalCsmBuffer = CreateBuffer(
                size,
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            _directionalCsmDirty = true;
        }

        private void UploadDirectionalCsmBuffer()
        {
            if (!_directionalCsmDirty || _directionalCsmBuffer == null)
                return;

            ulong size = DirectionalCsmBufferBytes;
            fixed (DirectionalCsmEntry* src = _directionalCsmCpu)
                _directionalCsmBuffer.Write(0, src, size);
            _directionalCsmDirty = false;
        }

        private void UpdateDirectionalCsmDescriptors(int frameIdx)
        {
            EnsureDirectionalCsmBuffer();
            UploadDirectionalCsmBuffer();
            if (_directionalCsmBuffer == null)
                return;

            var bCsm = new DescriptorBufferInfo
            {
                Buffer = ((GPUBufferVK)_directionalCsmBuffer).Inner.Buffer,
                Offset = 0,
                Range = Vk.WholeSize
            };
            for (int pass = 0; pass < 2; pass++)
            {
                int slot = pass == 0 ? frameIdx : (frameIdx ^ 1);
                if (slot < 0 || slot > 1 || _shadowDescriptorSets[slot].Handle == 0)
                    continue;
                var write = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = _shadowDescriptorSets[slot],
                    DstBinding = 7,
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.StorageBuffer,
                    PBufferInfo = &bCsm
                };
                UpdateDeferredDescriptorSet(_shadowDescriptorSets[slot], new ReadOnlySpan<WriteDescriptorSet>(&write, 1));
            }
        }

        private static void FillWorldAabbCorners(in BoundingBox aabb, Span<Vector3> corners)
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

        private static void BuildCascadeViewProjFromSnap(
            Vector3 lightDir,
            Vector3 up,
            Matrix4 zRemap,
            uint cascadeTexelRes,
            float centerR,
            float centerU,
            float half,
            float originD,
            float depthRange,
            out Matrix4 shadowView,
            out Matrix4 shadowProj,
            out float worldTexel,
            out float inverseDepthRange)
        {
            Vector3 right = Vector3.Normalize(Vector3.Cross(up, lightDir));
            Vector3 shadowUp = Vector3.Normalize(Vector3.Cross(lightDir, right));
            Vector3 shadowOrigin = right * centerR + shadowUp * centerU + lightDir * originD;
            shadowView = Matrix4.LookAt(shadowOrigin, shadowOrigin + lightDir, shadowUp);
            float range = Math.Max(depthRange, 1f);
            inverseDepthRange = 1f / range;
            worldTexel = (2f * half) / Math.Max(cascadeTexelRes, 1u);
            shadowProj = Matrix4.CreateOrthographicOffCenter(-half, half, -half, half, 0.1f, range) * zRemap;
        }

        private void InvalidateCsmStaticCache(int slot)
        {
            if (slot < 0 || slot >= MaxShadowSlots)
                return;
            if (slot < _sunShadowMask.Length)
                _sunShadowMask[slot] = default;
        }

        private void CopyCsmDepthTile(
            CommandBuffer cmd,
            Image src,
            ref ImageLayout srcLayout,
            Image dst,
            ref ImageLayout dstLayout,
            int srcX,
            int srcY,
            int dstX,
            int dstY,
            int width,
            int height)
        {
            if (width <= 0 || height <= 0)
                return;

            if (srcLayout != ImageLayout.TransferSrcOptimal)
            {
                TransitionImageLayout(cmd, src, Format.D32Sfloat, srcLayout, ImageLayout.TransferSrcOptimal, ImageAspectFlags.DepthBit);
                srcLayout = ImageLayout.TransferSrcOptimal;
            }
            if (dstLayout != ImageLayout.TransferDstOptimal)
            {
                TransitionImageLayout(cmd, dst, Format.D32Sfloat, dstLayout, ImageLayout.TransferDstOptimal, ImageAspectFlags.DepthBit);
                dstLayout = ImageLayout.TransferDstOptimal;
            }

            var region = new ImageCopy
            {
                SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.DepthBit, 0, 0, 1),
                SrcOffset = new Offset3D(srcX, srcY, 0),
                DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.DepthBit, 0, 0, 1),
                DstOffset = new Offset3D(dstX, dstY, 0),
                Extent = new Extent3D((uint)width, (uint)height, 1)
            };
            ImageLayout srcCopy = Vulkan.VulkanSync.NormalizeLayout(ImageLayout.TransferSrcOptimal);
            ImageLayout dstCopy = Vulkan.VulkanSync.NormalizeLayout(ImageLayout.TransferDstOptimal);
            _vk.CmdCopyImage(cmd, src, srcCopy, dst, dstCopy, 1, &region);
        }

        private void DrawCsmCastersFiltered(
            CommandBuffer cmd,
            ImageView depthView,
            Image image,
            ref ImageLayout layout,
            in ShadowPushConstants push,
            ECSRegistry registry,
            float csmFar,
            int tileX,
            int tileY,
            uint cascadeSize,
            PointShadowCasterFilter filter,
            bool clearTile,
            ReadOnlySpan<Rect2D> scissors,
            uint imageEdge)
        {
            if (layout != ImageLayout.DepthStencilAttachmentOptimal)
            {
                TransitionImageLayout(cmd, image, Format.D32Sfloat, layout, ImageLayout.DepthStencilAttachmentOptimal, ImageAspectFlags.DepthBit);
                layout = ImageLayout.DepthStencilAttachmentOptimal;
            }

            var depthAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = depthView,
                ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
                LoadOp = AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store,
                ClearValue = new ClearValue { DepthStencil = new ClearDepthStencilValue(1.0f, 0) }
            };
            var renderingInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D(
                    Math.Max(imageEdge, (uint)(tileX + cascadeSize)),
                    Math.Max(imageEdge, (uint)(tileY + cascadeSize)))),
                LayerCount = 1,
                PDepthAttachment = &depthAttachment
            };
            BeginHalRendering(cmd, &renderingInfo);
            if (clearTile)
            {
                var clearAttach = new ClearAttachment
                {
                    AspectMask = ImageAspectFlags.DepthBit,
                    ClearValue = new ClearValue { DepthStencil = new ClearDepthStencilValue(1.0f, 0) }
                };
                var clearRect = new ClearRect
                {
                    Rect = new Rect2D(new Offset2D(tileX, tileY), new Extent2D(cascadeSize, cascadeSize)),
                    BaseArrayLayer = 0,
                    LayerCount = 1
                };
                _vk.CmdClearAttachments(cmd, 1, &clearAttach, 1, &clearRect);
            }
            Hal(cmd).BindPipeline(_halShadow2DPipeline);
            var texDS = _rt.TextureDescriptorSet;
            BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halShadow2DPipeline, 0, 1, &texDS);

            var savedFilter = _pointShadowCasterFilter;
            _pointShadowCasterFilter = filter;

            if (scissors.Length == 0)
            {
                var viewport = new Viewport(tileX, tileY, cascadeSize, cascadeSize, 0, 1);
                var scissor = new Rect2D(new Offset2D(tileX, tileY), new Extent2D(cascadeSize, cascadeSize));
                SetViewport(cmd, in viewport);
                SetScissor(cmd, in scissor);
                if (!DrawDirectionalCascadeIndirect(cmd, push, registry))
                    DrawShadowCastersECS(cmd, push, registry, _rt.CurrentCamPos, csmFar);
            }
            else
            {
                for (int s = 0; s < scissors.Length; s++)
                {
                    var sc = scissors[s];
                    if (sc.Extent.Width == 0 || sc.Extent.Height == 0)
                        continue;
                    var viewport = new Viewport(tileX, tileY, cascadeSize, cascadeSize, 0, 1);
                    SetViewport(cmd, in viewport);
                    SetScissor(cmd, in sc);
                    if (!DrawDirectionalCascadeIndirect(cmd, push, registry))
                        DrawShadowCastersECS(cmd, push, registry, _rt.CurrentCamPos, csmFar);
                }
            }

            _pointShadowCasterFilter = savedFilter;
            Hal(cmd).EndRendering();
        }

        private bool CsmSceneHasDynamicCasters(ECSRegistry registry)
        {
            EnsureShadowCasterEntityList(registry);
            for (int i = 0; i < _shadowCasterEntitiesScratch.Count; i++)
            {
                if (registry.Renderables[_shadowCasterEntitiesScratch[i]].MovementType == MovementType.Dynamic)
                    return true;
            }
            return false;
        }

        private void RenderDirectionalCsmShadows(
            CommandBuffer cmd,
            int slot,
            uint shadowRes,
            in ELight light,
            int entityIdx,
            ECSRegistry registry,
            Vector3 lightDir,
            Vector3 up,
            Matrix4 zRemap)
        {
            if (slot < 0 || slot >= _directionalCsmCpu.Length || slot >= _sunShadowMask.Length)
            {
                Console.WriteLine($"[SunMask] Skipping directional shadow: slot {slot} out of range.");
                return;
            }

            ref var mask = ref _sunShadowMask[slot];
            bool hasDynamics = CsmSceneHasDynamicCasters(registry);
            // Only Dynamic pose invalidates the dynamic composite; Static moves never rebuild.
            uint poseSerial = GameGraph.ShadowDynamicPoseSerial;
            bool lightMatches = mask.Valid && Vector3.Dot(mask.LightDir, lightDir) >= 0.997f;
            bool rebuild = !lightMatches
                || mask.GeometryEpoch != _shadowGeometryEpoch
                || mask.Resolution != shadowRes;
            bool dynamicsDirty = hasDynamics && mask.DynamicsPose != poseSerial;
            if (!rebuild && !dynamicsDirty)
            {
                // Bake is warm — still refresh ShadowBias into cascade params (sample-time only).
                WriteSunMaskCsmEntry(slot, entityIdx, registry, mask.View, mask.Proj, mask.WorldTexel, mask.InverseDepthRange);
                return;
            }

            var map2D = EnsureShadow2DMap(slot, shadowRes);
            var cacheMap = EnsureCsmStaticCacheMap(slot, shadowRes);
            ImageLayout workingLayout = _shadow2DLayouts[slot];
            ImageLayout cacheLayout = _csmStaticCacheLayouts[slot];

            Matrix4 useView;
            Matrix4 useProj;
            float worldTexel;
            float invDepth;
            if (rebuild)
            {
                FitSunShadowMask(registry, lightDir, up,
                    out float centerR, out float centerU, out float half,
                    out float originD, out float depthRange);
                BuildCascadeViewProjFromSnap(
                    lightDir, up, zRemap, shadowRes,
                    centerR, centerU, half, originD, depthRange,
                    out useView, out useProj, out worldTexel, out invDepth);

                var pushStatic = new ShadowPushConstants
                {
                    Model = Matrix4.Identity,
                    View = useView,
                    Proj = useProj,
                    LightPos = _rt.CurrentCamPos,
                    FarPlane = Math.Max(depthRange, 1f),
                    LightType = 1
                };
                _sunShadowMaskBake = true;
                try
                {
                    DrawCsmCastersFiltered(cmd, cacheMap.DepthView, cacheMap.Image, ref cacheLayout,
                        pushStatic, registry, pushStatic.FarPlane, 0, 0, shadowRes,
                        PointShadowCasterFilter.StaticOpaque, clearTile: true, ReadOnlySpan<Rect2D>.Empty, shadowRes);
                }
                finally
                {
                    _sunShadowMaskBake = false;
                }

                CopyCsmDepthTile(cmd, cacheMap.Image, ref cacheLayout, map2D.Image, ref workingLayout,
                    0, 0, 0, 0, (int)shadowRes, (int)shadowRes);

                mask.Valid = true;
                mask.LightDir = lightDir;
                mask.GeometryEpoch = _shadowGeometryEpoch;
                mask.Resolution = shadowRes;
                mask.View = useView;
                mask.Proj = useProj;
                mask.WorldTexel = worldTexel;
                mask.InverseDepthRange = invDepth;
                Console.WriteLine(
                    $"[SunMask] baked static sun slot={slot} res={shadowRes} coverage={half * 2f:F0}m texel={worldTexel * 100f:F1}cm");
            }
            else
            {
                useView = mask.View;
                useProj = mask.Proj;
                worldTexel = mask.WorldTexel;
                invDepth = mask.InverseDepthRange;
                CopyCsmDepthTile(cmd, cacheMap.Image, ref cacheLayout, map2D.Image, ref workingLayout,
                    0, 0, 0, 0, (int)shadowRes, (int)shadowRes);
            }

            if (hasDynamics)
            {
                var pushDyn = new ShadowPushConstants
                {
                    Model = Matrix4.Identity,
                    View = useView,
                    Proj = useProj,
                    LightPos = _rt.CurrentCamPos,
                    FarPlane = 1f / Math.Max(invDepth, 1e-6f),
                    LightType = 1
                };
                DrawCsmCastersFiltered(cmd, map2D.DepthView, map2D.Image, ref workingLayout,
                    pushDyn, registry, pushDyn.FarPlane, 0, 0, shadowRes,
                    PointShadowCasterFilter.DynamicOpaque, clearTile: false, ReadOnlySpan<Rect2D>.Empty, shadowRes);
            }

            mask.DynamicsPose = poseSerial;
            _shadow2DLayouts[slot] = workingLayout;
            _csmStaticCacheLayouts[slot] = cacheLayout;

            WriteSunMaskCsmEntry(slot, entityIdx, registry, useView, useProj, worldTexel, invDepth);

            if (workingLayout != ImageLayout.ShaderReadOnlyOptimal)
            {
                TransitionImageLayout(cmd, map2D.Image, Format.D32Sfloat, workingLayout, ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.DepthBit);
                _shadow2DLayouts[slot] = ImageLayout.ShaderReadOnlyOptimal;
            }

            _shadowsDirty[0] = true;
            _shadowsDirty[1] = true;
            var transform = registry.Transforms[entityIdx];
            StoreShadowMapCache(slot, light, transform, shadowRes);
        }

        private void WriteSunMaskCsmEntry(
            int slot,
            int entityIdx,
            ECSRegistry registry,
            Matrix4 useView,
            Matrix4 useProj,
            float worldTexel,
            float invDepth)
        {
            const float noFade = 1.0e7f;
            Matrix4 viewProj = useView * useProj;
            var ecsLight = registry.Lights[entityIdx];
            float shadowBias = ecsLight.ShadowBias > 1e-6f ? ecsLight.ShadowBias : 0.005f;
            var parms = new Vector4(worldTexel, invDepth, shadowBias, noFade);
            ref var csmEntry = ref _directionalCsmCpu[slot];
            bool changed = csmEntry.Info.W < 0.5f
                || csmEntry.CascadeParams0 != parms
                || csmEntry.CascadeViewProj0 != viewProj;
            if (changed)
            {
                csmEntry.CascadeViewProj0 = viewProj;
                csmEntry.CascadeViewProj1 = viewProj;
                csmEntry.CascadeViewProj2 = viewProj;
                csmEntry.CascadeViewProj3 = viewProj;
                csmEntry.Splits = new Vector4(noFade, noFade, noFade, noFade);
                csmEntry.Info = new Vector4(1f, 1f, 1f, 1f);
                csmEntry.CascadeParams0 = parms;
                csmEntry.CascadeParams1 = parms;
                csmEntry.CascadeParams2 = parms;
                csmEntry.CascadeParams3 = parms;
                _directionalCsmDirty = true;
            }

            ecsLight.ShadowView = viewProj;
            ecsLight.ShadowProj = Matrix4.Identity;
            _lastShadowView[slot] = ecsLight.ShadowView;
            _lastShadowProj[slot] = ecsLight.ShadowProj;
            registry.Lights[entityIdx] = ecsLight;
        }

        /// <summary>
        /// Fit one orthographic sun map to static caster bounds. The window does not follow the camera.
        /// </summary>
        private void FitSunShadowMask(
            ECSRegistry registry,
            Vector3 lightDir,
            Vector3 up,
            out float centerR,
            out float centerU,
            out float half,
            out float originD,
            out float depthRange)
        {
            EnsureShadowCasterEntityList(registry);
            Vector3 right = Vector3.Normalize(Vector3.Cross(up, lightDir));
            Vector3 shadowUp = Vector3.Normalize(Vector3.Cross(lightDir, right));

            bool any = false;
            float minR = 0f, maxR = 0f, minU = 0f, maxU = 0f, minD = 0f, maxD = 0f;
            Span<Vector3> corners = stackalloc Vector3[8];
            for (int i = 0; i < _shadowCasterEntitiesScratch.Count; i++)
            {
                int entity = _shadowCasterEntitiesScratch[i];
                ref var renderable = ref registry.Renderables[entity];
                if (renderable.MovementType == MovementType.Dynamic)
                    continue;
                var aabb = ResolveShadowCasterWorldAabb(renderable, registry.Transforms[entity]);
                if (SunShadowMaskSkipVolume(aabb))
                    continue;
                FillWorldAabbCorners(aabb, corners);
                for (int c = 0; c < 8; c++)
                {
                    float r = Vector3.Dot(corners[c], right);
                    float u = Vector3.Dot(corners[c], shadowUp);
                    float d = Vector3.Dot(corners[c], lightDir);
                    if (!any)
                    {
                        minR = maxR = r;
                        minU = maxU = u;
                        minD = maxD = d;
                        any = true;
                    }
                    else
                    {
                        minR = MathF.Min(minR, r);
                        maxR = MathF.Max(maxR, r);
                        minU = MathF.Min(minU, u);
                        maxU = MathF.Max(maxU, u);
                        minD = MathF.Min(minD, d);
                        maxD = MathF.Max(maxD, d);
                    }
                }
            }

            if (!any)
            {
                Vector3 cam = _rt.CurrentCamPos;
                centerR = Vector3.Dot(cam, right);
                centerU = Vector3.Dot(cam, shadowUp);
                half = 64f;
                originD = Vector3.Dot(cam, lightDir) - 80f;
                depthRange = 200f;
                return;
            }

            const float xyPad = 4f;
            const float depthPad = 16f;
            centerR = (minR + maxR) * 0.5f;
            centerU = (minU + maxU) * 0.5f;
            half = MathF.Max(maxR - minR, maxU - minU) * 0.5f + xyPad;
            half = MathF.Max(half, 8f);
            originD = minD - depthPad;
            depthRange = MathF.Max((maxD - originD) + depthPad, 32f);
        }

        /// <summary>
        /// Atmosphere / ocean / huge thin ground pads must not inflate the sun map —
        /// coarse texels are what leak light through interior wall seams.
        /// </summary>
        private static bool SunShadowMaskSkipVolume(in BoundingBox aabb)
        {
            float dx = aabb.Max.X - aabb.Min.X;
            float dy = aabb.Max.Y - aabb.Min.Y;
            float dz = aabb.Max.Z - aabb.Min.Z;
            if (dx > 2000f && dy > 2000f && dz > 2000f)
                return true;
            // Thin but kilometer-scale slabs (terrain, water) dominate XY coverage.
            if (dy < 4f && dx * dz > 200_000f)
                return true;
            return false;
        }
    }
}
