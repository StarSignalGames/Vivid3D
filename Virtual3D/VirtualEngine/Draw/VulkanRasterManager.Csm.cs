using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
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

        /// <summary>GPU-side cascade view-proj matrices and split distances (one entry per shadow slot).</summary>
        public struct DirectionalCsmEntry
        {
            public Matrix4 CascadeViewProj0;
            public Matrix4 CascadeViewProj1;
            public Matrix4 CascadeViewProj2;
            public Matrix4 CascadeViewProj3;
            /// <summary>View-space split distances for cascades 0..2; cascade 3 covers the remainder.</summary>
            public Vector4 Splits;
            /// <summary>X/Y = 0.5 (each cascade occupies half the atlas axis); W = 1 when valid.</summary>
            public Vector4 Info;
            /// <summary>X = world units/texel, Y = inverse light-space depth range, Z/W = covered view-depth interval.</summary>
            public Vector4 CascadeParams0;
            public Vector4 CascadeParams1;
            public Vector4 CascadeParams2;
            public Vector4 CascadeParams3;
        }

        private readonly List<Vector3> _cascadeBoundsScratch = new(128);
        private static int _csmDebugCounter;
        /// <summary>Round-robin clock for far-cascade hybrid updates (Crytek/Flax pattern).</summary>
        private uint _csmHybridClock;
        /// <summary>Per shadow-slot × cascade primed bits (force first draw of each cascade).</summary>
        private readonly uint[] _csmCascadePrimedMask = new uint[MaxShadowSlots];
        private Virtual3D.Graphics.GPUBuffer? _directionalCsmBuffer;
        private readonly DirectionalCsmEntry[] _directionalCsmCpu = new DirectionalCsmEntry[MaxShadowSlots];
        private bool _directionalCsmDirty = true;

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

            var bCsm = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_directionalCsmBuffer).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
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

        /// <summary>
        /// Expand cascade light-space bounds beyond the camera sub-frustum.
        /// Includes all casters closer than splitFar — they can shadow receivers in this cascade
        /// even when the camera sees them in a nearer cascade (fixes mountain→valley self-shadow).
        /// </summary>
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
            // Per-cascade blocker range keeps near cascades tight; last cascade pulls in all visible casters.
            // Non-last cascades still need out-of-split blockers that cast into this slice.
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
                // Behind-camera corners of a huge terrain AABB used to inflate every cascade.
                if (viewDepth < 0.05f || viewDepth > blockerMaxDepth)
                    return;
                points.Add(worldPos);
            }

            EnsureShadowCasterEntityList(registry);
            Span<Vector3> corners = stackalloc Vector3[8];
            for (int i = 0; i < _shadowCasterEntitiesScratch.Count; i++)
            {
                int e = _shadowCasterEntitiesScratch[i];
                ref var renderable = ref registry.Renderables[e];
                if (renderable.Mesh == null)
                    continue;

                ref var transform = ref registry.Transforms[e];
                var worldAabb = ResolveShadowCasterWorldAabb(renderable, transform);
                if (!ShadowCascadeFit.TryGetCascadeCasterCorners(worldAabb, frustumCorners, corners, out int cornerCount))
                    continue;

                for (int c = 0; c < cornerCount; c++)
                {
                    TryAddBlockerPoint(corners[c]);
                    TryAddReceiverPoint(corners[c]);
                }
            }
        }

        private void ComputeCascadeViewProj(
            ECSRegistry registry,
            ReadOnlySpan<Vector3> frustumPoints,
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
            if (frustumPoints.Length == 0)
            {
                shadowView = Matrix4.Identity;
                shadowProj = Matrix4.Identity;
                return;
            }

            Vector3 right = Vector3.Normalize(Vector3.Cross(up, lightDir));
            Vector3 shadowUp = Vector3.Normalize(Vector3.Cross(lightDir, right));

            // Stable sphere fit: XY comes only from the receiver frustum. Casters
            // may extend Z but can never inflate texel density in XY.
            ShadowCascadeFit.FitCascadeOrtho(
                frustumPoints, lightDir, right, shadowUp, cascadeTexelRes,
                out float centerR, out float centerU, out float half, out float minD, out float maxD,
                fitRadiusPadFraction, fitRadiusPadTexels);

            worldTexel = (2f * half) / Math.Max(cascadeTexelRes, 1u);

            // Include every caster whose light-space XY projection overlaps this
            // receiver tile. Directional rays preserve light-space XY, so this is
            // the complete conservative blocker test at every sun angle.
            float receiverMinD = minD;
            float receiverMaxD = maxD;
            float xyPad = Math.Max(worldTexel * 4f, half * 0.02f);
            EnsureShadowCasterEntityList(registry);
            Span<Vector3> corners = stackalloc Vector3[8];
            for (int i = 0; i < _shadowCasterEntitiesScratch.Count; i++)
            {
                int entity = _shadowCasterEntitiesScratch[i];
                ref var renderable = ref registry.Renderables[entity];
                if (renderable.Mesh == null)
                    continue;

                var aabb = ResolveShadowCasterWorldAabb(renderable, registry.Transforms[entity]);
                FillWorldAabbCorners(aabb, corners);
                float minR = float.MaxValue, maxR = float.MinValue;
                float minU = float.MaxValue, maxU = float.MinValue;
                float casterMinD = float.MaxValue, casterMaxD = float.MinValue;
                for (int c = 0; c < 8; c++)
                {
                    Vector3 p = corners[c];
                    float r = Vector3.Dot(p, right);
                    float u = Vector3.Dot(p, shadowUp);
                    float d = Vector3.Dot(p, lightDir);
                    minR = Math.Min(minR, r); maxR = Math.Max(maxR, r);
                    minU = Math.Min(minU, u); maxU = Math.Max(maxU, u);
                    casterMinD = Math.Min(casterMinD, d);
                    casterMaxD = Math.Max(casterMaxD, d);
                }

                if (maxR < centerR - half - xyPad || minR > centerR + half + xyPad
                    || maxU < centerU - half - xyPad || minU > centerU + half + xyPad)
                    continue;
                // Light travels in +lightDir. Only upstream/intersecting casters
                // can shadow this receiver slab.
                if (casterMinD > receiverMaxD + xyPad)
                    continue;

                minD = Math.Min(minD, casterMinD);
                maxD = Math.Max(maxD, Math.Min(casterMaxD, receiverMaxD + half));
            }

            // Place the light camera before the nearest caster. The previous
            // midpoint/pullback formula could leave minD behind the near plane
            // whenever the caster span was large.
            float nearPad = Math.Max(worldTexel * 6f, 2f);
            float originD = minD - nearPad;
            Vector3 shadowOrigin = right * centerR + shadowUp * centerU + lightDir * originD;
            Vector3 shadowTarget = shadowOrigin + lightDir;
            shadowView = Matrix4.LookAt(shadowOrigin, shadowTarget, shadowUp);
            float depthRange = Math.Max((maxD - originD) + nearPad, 1f);
            inverseDepthRange = 1f / depthRange;
            shadowProj = Matrix4.CreateOrthographicOffCenter(
                -half, half, -half, half, 0.1f, depthRange) * zRemap;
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
            if (slot < 0 || slot >= _directionalCsmCpu.Length)
            {
                Console.WriteLine($"[CSM] Skipping directional shadow: slot {slot} out of range (max {_directionalCsmCpu.Length}).");
                return;
            }

            DirectionalShadowProfile profile = EngineSettings.GetDirectionalShadowProfile();
            int cascadeCount = Math.Clamp(profile.CascadeCount, 1, 4);
            // Atlas size is this light's Shadow Quality (already GPU- and settings-capped).
            // The profile still owns cascade count, splits, and the update schedule.

            // Light-dir change invalidates cached far cascades (hybrid schedule).
            if (slot < _lastShadowLightDir.Length
                && _shadowMapValid[slot]
                && Vector3.Dot(lightDir, _lastShadowLightDir[slot]) < 0.9999f)
            {
                _csmCascadePrimedMask[slot] = 0;
            }
            if (slot < _lastShadowLightRes.Length
                && _shadowMapValid[slot]
                && _lastShadowLightRes[slot] != shadowRes)
            {
                _csmCascadePrimedMask[slot] = 0;
            }

            var map2D = EnsureShadow2DMap(slot, shadowRes);
            var shadowOldLayout = _shadow2DLayouts[slot];
            TransitionImageLayout(cmd, map2D.Image, Format.D32Sfloat, shadowOldLayout, ImageLayout.DepthStencilAttachmentOptimal, ImageAspectFlags.DepthBit);
            _shadow2DLayouts[slot] = ImageLayout.DepthStencilAttachmentOptimal;

            float nearPlane = Math.Max(_currentNear, 0.1f);
            float cameraFar = Math.Max(_currentFar, nearPlane + 1f);
            float requestedMax = GameRenderer.DirectionalCsmMaxDistance;
            float csmFar = requestedMax > nearPlane
                ? Math.Min(cameraFar, requestedMax)
                : cameraFar;

            Span<float> splits = stackalloc float[cascadeCount];
            // PSSM from a 0.1m near collapses the first splits; use a 1m shadow-near for
            // split distribution while cascade 0 still covers from the true near plane.
            float splitNearPlane = Math.Max(nearPlane, 1.0f);
            ComputeCascadeSplitDistances(splitNearPlane, csmFar, cascadeCount, profile.SplitLambda, splits);
            // Pull the nearest cascade in so feet/character contact shadows get more texels/meter.
            if (cascadeCount > 0)
                splits[0] = Math.Min(splits[0], nearPlane + profile.Cascade0MaxDistance);
            for (int i = 1; i < cascadeCount; i++)
                splits[i] = Math.Max(splits[i], splits[i - 1] + 1f);

            _csmDebugCounter++;
            if (_csmDebugCounter % 600 == 0)
            {
                var splitStr = new System.Text.StringBuilder();
                for (int si = 0; si < cascadeCount; si++)
                {
                    if (si > 0) splitStr.Append(',');
                    splitStr.Append(splits[si].ToString("F1"));
                }
                Console.WriteLine(
                    $"[CSM] quality={EngineSettings.Current.ShadowQuality} far={csmFar:F0} splits=[{splitStr}] " +
                    $"atlas={shadowRes} tile={shadowRes / 2} maxDist={GameRenderer.DirectionalCsmMaxDistance:F0}");
            }

            Span<Vector3> frustumCorners = stackalloc Vector3[8];
            var cascadeViewProj = new Matrix4[cascadeCount];
            var cascadeViews = new Matrix4[cascadeCount];
            var cascadeProjs = new Matrix4[cascadeCount];
            var cascadeWorldTexel = new float[cascadeCount];
            var cascadeInvDepthRange = new float[cascadeCount];
            var cascadeCoveredNear = new float[cascadeCount];
            uint cascadeSize = shadowRes / 2;

            // Seed from last frame so skipped far cascades keep stable VPs (hybrid cache).
            ref var prevCsm = ref _directionalCsmCpu[slot];
            cascadeViewProj[0] = prevCsm.CascadeViewProj0;
            if (cascadeCount > 1) cascadeViewProj[1] = prevCsm.CascadeViewProj1;
            if (cascadeCount > 2) cascadeViewProj[2] = prevCsm.CascadeViewProj2;
            if (cascadeCount > 3) cascadeViewProj[3] = prevCsm.CascadeViewProj3;

            // Near cascade every frame. Far cascades round-robin (Crytek/Flax).
            // Redrawing all four every frame was a full extra geometry pass each.
            bool updateAll = profile.UpdateAllCascadesEveryFrame && !GameRenderer.EditorViewportNavigating;
            uint updateMask = updateAll
                ? (1u << cascadeCount) - 1u
                : SelectHybridCsmCascadeMask(slot, cascadeCount);
            _csmHybridClock++;

            for (int c = 0; c < cascadeCount; c++)
            {
                if ((updateMask & (1u << c)) == 0)
                    continue;

                float nominalNear = c == 0 ? nearPlane : splits[c - 1];
                // Render overlap into the farther cascade so filtering can blend
                // before the split instead of switching after it.
                float splitNear = c == 0
                    ? nearPlane
                    : Math.Max(nearPlane, nominalNear - (nominalNear - (c > 1 ? splits[c - 2] : nearPlane)) * 0.12f);
                float splitFar = splits[c];
                ComputeSplitFrustumCornersWorld(_currentView, _currentProj, splitNear, splitFar, frustumCorners);
                ComputeCascadeViewProj(
                    registry, frustumCorners,
                    lightDir, up, zRemap, cascadeSize,
                    out cascadeViews[c], out cascadeProjs[c],
                    out cascadeWorldTexel[c], out cascadeInvDepthRange[c],
                    profile.FitRadiusPadFraction, profile.FitRadiusPadTexels);
                cascadeCoveredNear[c] = splitNear;
                cascadeViewProj[c] = cascadeViews[c] * cascadeProjs[c];
            }

            // Load previous atlas so skipped cascades keep their depth; clear only updated tiles.
            bool clearWholeAtlas = updateMask == ((1u << cascadeCount) - 1)
                || (_csmCascadePrimedMask[slot] & ((1u << cascadeCount) - 1)) != ((1u << cascadeCount) - 1);
            var depthAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = map2D.DepthView,
                ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
                LoadOp = clearWholeAtlas ? AttachmentLoadOp.Clear : AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store,
                ClearValue = new ClearValue { DepthStencil = new ClearDepthStencilValue(1.0f, 0) }
            };
            var renderingInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D(shadowRes, shadowRes)),
                LayerCount = 1,
                PDepthAttachment = &depthAttachment
            };
            BeginHalRendering(cmd, &renderingInfo);

            for (int c = 0; c < cascadeCount; c++)
            {
                if ((updateMask & (1u << c)) == 0)
                    continue;

                int col = c % 2;
                int row = c / 2;

                if (!clearWholeAtlas)
                {
                    var clearAttach = new ClearAttachment
                    {
                        AspectMask = ImageAspectFlags.DepthBit,
                        ClearValue = new ClearValue { DepthStencil = new ClearDepthStencilValue(1.0f, 0) }
                    };
                    var clearRect = new ClearRect
                    {
                        Rect = new Rect2D(
                            new Offset2D((int)(col * cascadeSize), (int)(row * cascadeSize)),
                            new Extent2D(cascadeSize, cascadeSize)),
                        BaseArrayLayer = 0,
                        LayerCount = 1
                    };
                    _vk.CmdClearAttachments(cmd, 1, &clearAttach, 1, &clearRect);
                }

                Hal(cmd).BindPipeline(_halShadow2DPipeline);
                var texDS = _rt.TextureDescriptorSet;
                BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halShadow2DPipeline, 0, 1, &texDS);

                var viewport = new Viewport(col * cascadeSize, row * cascadeSize, cascadeSize, cascadeSize, 0, 1);
                var scissor = new Rect2D(new Offset2D((int)(col * cascadeSize), (int)(row * cascadeSize)), new Extent2D(cascadeSize, cascadeSize));
                SetViewport(cmd, in viewport);
                SetScissor(cmd, in scissor);

                var push = new ShadowPushConstants
                {
                    Model = Matrix4.Identity,
                    View = cascadeViews[c],
                    Proj = cascadeProjs[c],
                    LightPos = _rt.CurrentCamPos,
                    FarPlane = csmFar,
                    LightType = 1
                };
                if (!DrawShadowMapIndirect(cmd, push))
                    DrawShadowCastersECS(cmd, push, registry, _rt.CurrentCamPos, csmFar);

                _csmCascadePrimedMask[slot] |= 1u << c;
            }

            Hal(cmd).EndRendering();

            // Preserve params for skipped cascades from previous CPU entry.
            float[] prevWorldTexel = { prevCsm.CascadeParams0.X, prevCsm.CascadeParams1.X, prevCsm.CascadeParams2.X, prevCsm.CascadeParams3.X };
            float[] prevInvDepth = { prevCsm.CascadeParams0.Y, prevCsm.CascadeParams1.Y, prevCsm.CascadeParams2.Y, prevCsm.CascadeParams3.Y };
            float[] prevCoveredNear = { prevCsm.CascadeParams0.Z, prevCsm.CascadeParams1.Z, prevCsm.CascadeParams2.Z, prevCsm.CascadeParams3.Z };
            for (int c = 0; c < cascadeCount; c++)
            {
                if ((updateMask & (1u << c)) != 0)
                    continue;
                cascadeWorldTexel[c] = prevWorldTexel[c];
                cascadeInvDepthRange[c] = prevInvDepth[c];
                cascadeCoveredNear[c] = prevCoveredNear[c];
            }

            ref var csmEntry = ref _directionalCsmCpu[slot];
            csmEntry.CascadeViewProj0 = cascadeViewProj[0];
            csmEntry.CascadeViewProj1 = cascadeViewProj[Math.Min(1, cascadeCount - 1)];
            csmEntry.CascadeViewProj2 = cascadeViewProj[Math.Min(2, cascadeCount - 1)];
            csmEntry.CascadeViewProj3 = cascadeViewProj[Math.Min(3, cascadeCount - 1)];
            csmEntry.Splits = new Vector4(
                cascadeCount > 0 ? splits[0] : csmFar,
                cascadeCount > 1 ? splits[1] : csmFar,
                cascadeCount > 2 ? splits[2] : csmFar,
                csmFar);
            csmEntry.Info = new Vector4(0.5f, 0.5f, cascadeCount, 1f);
            csmEntry.CascadeParams0 = new Vector4(
                cascadeWorldTexel[0], cascadeInvDepthRange[0], cascadeCoveredNear[0], splits[0]);
            csmEntry.CascadeParams1 = new Vector4(
                cascadeWorldTexel[Math.Min(1, cascadeCount - 1)],
                cascadeInvDepthRange[Math.Min(1, cascadeCount - 1)],
                cascadeCoveredNear[Math.Min(1, cascadeCount - 1)],
                splits[Math.Min(1, cascadeCount - 1)]);
            csmEntry.CascadeParams2 = new Vector4(
                cascadeWorldTexel[Math.Min(2, cascadeCount - 1)],
                cascadeInvDepthRange[Math.Min(2, cascadeCount - 1)],
                cascadeCoveredNear[Math.Min(2, cascadeCount - 1)],
                splits[Math.Min(2, cascadeCount - 1)]);
            csmEntry.CascadeParams3 = new Vector4(
                cascadeWorldTexel[Math.Min(3, cascadeCount - 1)],
                cascadeInvDepthRange[Math.Min(3, cascadeCount - 1)],
                cascadeCoveredNear[Math.Min(3, cascadeCount - 1)],
                splits[Math.Min(3, cascadeCount - 1)]);
            _directionalCsmDirty = true;

            // Keep ECS light ShadowView in sync for any legacy paths / debug.
            var ecsLight = registry.Lights[entityIdx];
            ecsLight.ShadowView = cascadeViewProj[0];
            ecsLight.ShadowProj = Matrix4.Identity;
            _lastShadowView[slot] = ecsLight.ShadowView;
            _lastShadowProj[slot] = ecsLight.ShadowProj;
            registry.Lights[entityIdx] = ecsLight;

            TransitionImageLayout(cmd, map2D.Image, Format.D32Sfloat, ImageLayout.DepthStencilAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.DepthBit);
            _shadow2DLayouts[slot] = ImageLayout.ShaderReadOnlyOptimal;

            _shadowsDirty[0] = true;
            _shadowsDirty[1] = true;
            var transform = registry.Transforms[entityIdx];
            StoreShadowMapCache(slot, light, transform, shadowRes);
        }

        /// <summary>
        /// Hybrid CSM schedule: cascade 0 every frame; one far cascade round-robin.
        /// Unprimed cascades always update (Concinity/Flax pattern).
        /// </summary>
        private uint SelectHybridCsmCascadeMask(int slot, int cascadeCount)
        {
            cascadeCount = Math.Clamp(cascadeCount, 1, 4);
            uint all = (1u << cascadeCount) - 1;
            uint mask = 1u; // near cascade every frame
            if (cascadeCount > 1)
            {
                uint farCount = (uint)(cascadeCount - 1);
                int far = 1 + (int)(_csmHybridClock % farCount);
                mask |= 1u << far;
            }
            uint primed = slot >= 0 && slot < _csmCascadePrimedMask.Length
                ? _csmCascadePrimedMask[slot]
                : 0u;
            uint unprimed = all & ~primed;
            return (mask | unprimed) & all;
        }
    }
}
