using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.Core;
using Virtual3D.ECS;
using Virtual3D.World;

namespace Virtual3D.Draw
{
    public unsafe partial class VulkanRasterManager
    {
        private readonly List<VulkanShadowCubemap> _shadowStaticCubemaps = new();
        private readonly List<ImageLayout> _shadowStaticCubemapLayouts = new();
        private readonly uint[] _pointStaticFaceHash = new uint[MaxShadowSlots * 6];
        private readonly bool[] _pointStaticFaceValid = new bool[MaxShadowSlots * 6];
        private readonly uint[] _pointDynamicFaceHash = new uint[MaxShadowSlots * 6];
        private readonly bool[] _pointDynamicFaceValid = new bool[MaxShadowSlots * 6];
        private readonly uint[] _pointStaticLightHash = new uint[MaxShadowSlots];
        private readonly bool[] _pointStaticLightValid = new bool[MaxShadowSlots];
        private readonly uint[] _pointDynamicLightHash = new uint[MaxShadowSlots];
        private readonly bool[] _pointDynamicLightValid = new bool[MaxShadowSlots];

        private long _psLogStamp;
        private int _psFrames;
        private int _psStaticFaces;
        private int _psDynamicFaces;
        private int _psBruteFaces;
        private int _psDirRedraws;
        private int _psSpotRedraws;
        private int _psSkipped;
        private int _psStaticFirst;
        private int _psStaticLight;
        private int _psStaticCaster;
        private int _psDynFirst;
        private int _psDynLight;
        private int _psDynCaster;
        private int _psDraws;
        private long _psIndices;
        private int _psLastStaticCasterFaces;
        private int _psLastDynamicCasterFaces;
        private readonly StringBuilder _psLights = new();

        private struct PointCasterHash
        {
            public uint Full;
            public uint Light;
            public uint Casters;
            public int Count;
        }

        private VulkanShadowCubemap EnsureStaticShadowCubemap(int slot, uint size)
        {
            while (_shadowStaticCubemaps.Count <= slot)
            {
                _shadowStaticCubemaps.Add(CreateShadowCubemap(size));
                _shadowStaticCubemapLayouts.Add(ImageLayout.Undefined);
            }

            if (_shadowStaticCubemaps[slot].Size != size)
            {
                DestroyShadowCubemap(_shadowStaticCubemaps[slot]);
                _shadowStaticCubemaps[slot] = CreateShadowCubemap(size);
                _shadowStaticCubemapLayouts[slot] = ImageLayout.Undefined;
                ClearPointFaceSlot(_pointStaticFaceValid, _pointStaticFaceHash, slot);
                _pointStaticLightValid[slot] = false;
                _shadowsDirty[0] = true;
                _shadowsDirty[1] = true;
            }

            return _shadowStaticCubemaps[slot];
        }

        /// <summary>
        /// Static point light: one cube of <see cref="MovementType.Static"/> casters and one cube of
        /// <see cref="MovementType.Dynamic"/> casters. A face is cleared and redrawn only when its
        /// hash changes (a caster in that face moved, entered, or left, or the light moved).
        /// </summary>
        private void RenderSplitPointShadowCubes(
            CommandBuffer cmd,
            int slot,
            uint shadowRes,
            Vector3 lightPos,
            float far,
            Matrix4 zRemap,
            ECSRegistry registry)
        {
            if (slot < 0 || slot >= MaxShadowSlots)
                return;

            var dynamicCube = EnsureShadowCubemap(slot, shadowRes);
            var staticCube = EnsureStaticShadowCubemap(slot, shadowRes);
            EnsureShadowCasterEntityList(registry);

            float shadowFar = far * PointShadowFarScale;
            var proj = Matrix4.CreatePerspectiveFieldOfView(MathHelper.PiOver2, 1.0f, PointShadowNearPlane, shadowFar) * zRemap;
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

            Span<Matrix4> faceView = stackalloc Matrix4[6];
            for (int f = 0; f < 6; f++)
                faceView[f] = Matrix4.LookAt(lightPos, targets[f], ups[f]);

            UpdatePointCubeFaces(cmd, slot, staticCube, _shadowStaticCubemapLayouts, _pointStaticFaceHash, _pointStaticFaceValid, faceView, proj, lightPos, far, shadowFar, shadowRes, registry, staticCasters: true);
            UpdatePointCubeFaces(cmd, slot, dynamicCube, _shadowCubemapLayouts, _pointDynamicFaceHash, _pointDynamicFaceValid, faceView, proj, lightPos, far, shadowFar, shadowRes, registry, staticCasters: false);

            // Cached path does not draw colored transmittance. Keep the color cube white.
            if (_shadowColorCubemapLayouts[slot] != ImageLayout.ShaderReadOnlyOptimal)
            {
                TransitionImageLayout(cmd, dynamicCube.ColorImage, Format.R16G16B16A16Sfloat, _shadowColorCubemapLayouts[slot], ImageLayout.TransferDstOptimal, ImageAspectFlags.ColorBit, 1, 6);
                ClearColorImageWhite(cmd, dynamicCube.ColorImage, 6);
                TransitionImageLayout(cmd, dynamicCube.ColorImage, Format.R16G16B16A16Sfloat, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.ColorBit, 1, 6);
                _shadowColorCubemapLayouts[slot] = ImageLayout.ShaderReadOnlyOptimal;
            }
        }

        /// <summary>
        /// Redraws only the faces whose caster hash changed. An unchanged face is left as-is,
        /// including a face that is already empty.
        /// </summary>
        private void UpdatePointCubeFaces(
            CommandBuffer cmd,
            int slot,
            VulkanShadowCubemap cube,
            List<ImageLayout> layouts,
            uint[] hashes,
            bool[] valid,
            ReadOnlySpan<Matrix4> faceView,
            Matrix4 proj,
            Vector3 lightPos,
            float far,
            float shadowFar,
            uint shadowRes,
            ECSRegistry registry,
            bool staticCasters)
        {
            Span<PointCasterHash> faceHash = stackalloc PointCasterHash[6];
            bool any = false;
            int casterFaces = 0;
            var filter = staticCasters ? PointShadowCasterFilter.StaticOpaque : PointShadowCasterFilter.DynamicOpaque;
            for (int f = 0; f < 6; f++)
            {
                int index = slot * 6 + f;
                faceHash[f] = HashPointCasters(registry, lightPos, far, staticCasters, faceView[f] * proj);
                casterFaces += faceHash[f].Count;
                if (!valid[index] || hashes[index] != faceHash[f].Full)
                    any = true;
            }

            if (staticCasters)
                _psLastStaticCasterFaces = casterFaces;
            else
                _psLastDynamicCasterFaces = casterFaces;

            if (!any)
                return;

            bool lightKnown = staticCasters ? _pointStaticLightValid[slot] : _pointDynamicLightValid[slot];
            uint prevLight = staticCasters ? _pointStaticLightHash[slot] : _pointDynamicLightHash[slot];
            bool lightMoved = lightKnown && prevLight != faceHash[0].Light;
            if (staticCasters)
            {
                _pointStaticLightHash[slot] = faceHash[0].Light;
                _pointStaticLightValid[slot] = true;
            }
            else
            {
                _pointDynamicLightHash[slot] = faceHash[0].Light;
                _pointDynamicLightValid[slot] = true;
            }

            TransitionImageLayout(cmd, cube.Image, Format.D32Sfloat, layouts[slot], ImageLayout.DepthStencilAttachmentOptimal, ImageAspectFlags.DepthBit, 1, 6);
            layouts[slot] = ImageLayout.DepthStencilAttachmentOptimal;
            for (int f = 0; f < 6; f++)
            {
                int index = slot * 6 + f;
                if (valid[index] && hashes[index] == faceHash[f].Full)
                    continue;
                DrawPointShadowFace(cmd, cube, f, shadowRes, AttachmentLoadOp.Clear, faceView[f], proj, lightPos, shadowFar, registry, filter);
                if (!valid[index])
                {
                    if (staticCasters) _psStaticFirst++;
                    else _psDynFirst++;
                }
                else if (lightMoved)
                {
                    if (staticCasters) _psStaticLight++;
                    else _psDynLight++;
                }
                else
                {
                    if (staticCasters) _psStaticCaster++;
                    else _psDynCaster++;
                }
                if (staticCasters) _psStaticFaces++;
                else _psDynamicFaces++;
                hashes[index] = faceHash[f].Full;
                valid[index] = true;
            }
            TransitionImageLayout(cmd, cube.Image, Format.D32Sfloat, ImageLayout.DepthStencilAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.DepthBit, 1, 6);
            layouts[slot] = ImageLayout.ShaderReadOnlyOptimal;
            _shadowsDirty[0] = true;
            _shadowsDirty[1] = true;
        }

        private void DrawPointShadowFace(
            CommandBuffer cmd,
            VulkanShadowCubemap cubemap,
            int face,
            uint shadowRes,
            AttachmentLoadOp load,
            Matrix4 view,
            Matrix4 proj,
            Vector3 lightPos,
            float shadowFar,
            ECSRegistry registry,
            PointShadowCasterFilter filter)
        {
            var depthAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = cubemap.FaceViews[face],
                ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
                LoadOp = load,
                StoreOp = AttachmentStoreOp.Store,
                ClearValue = new ClearValue { DepthStencil = new ClearDepthStencilValue(1.0f, 0) }
            };
            var depthOnlyInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D(shadowRes, shadowRes)),
                LayerCount = 1,
                PDepthAttachment = &depthAttachment
            };
            BeginHalRendering(cmd, &depthOnlyInfo);
            Hal(cmd).BindPipeline(_halShadowPipeline);
            var texDS = _rt.TextureDescriptorSet;
            BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halShadowPipeline, 0, 1, &texDS);
            var viewport = new Viewport(0, 0, shadowRes, shadowRes, 0, 1);
            SetViewport(cmd, in viewport);
            var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D(shadowRes, shadowRes));
            SetScissor(cmd, in scissor);
            var push = new ShadowPushConstants
            {
                Model = Matrix4.Identity,
                View = view,
                Proj = proj,
                LightPos = lightPos,
                FarPlane = shadowFar,
                LightType = 0
            };
            _pointShadowCasterFilter = filter;
            DrawShadowCastersECS(cmd, push, registry, lightPos, shadowFar / PointShadowFarScale);
            _pointShadowCasterFilter = PointShadowCasterFilter.SkipTranslucent;
            Hal(cmd).EndRendering();
        }

        private PointCasterHash HashPointCasters(ECSRegistry registry, Vector3 lightPos, float range, bool staticCasters, Matrix4? faceViewProj)
        {
            uint lightHash = 2166136261u;
            // Same 2.5 mm step the shadow-map cache uses, so a real light move dirties every face.
            lightHash = MixFloat(lightHash, QuantizeLight(lightPos.X));
            lightHash = MixFloat(lightHash, QuantizeLight(lightPos.Y));
            lightHash = MixFloat(lightHash, QuantizeLight(lightPos.Z));
            lightHash = MixFloat(lightHash, QuantizeLight(range));
            uint h = lightHash;
            int count = 0;
            if (faceViewProj.HasValue)
            {
                _shadowFrustum.Extract(faceViewProj.Value);
                _shadowFrustumKey = faceViewProj.Value;
            }

            // Sphere ∩ face frustum via caster BVH — skip city/bridge chunks outside the light.
            List<int> candidates;
            if (faceViewProj.HasValue)
            {
                candidates = GatherPointShadowCasterCandidates(registry, lightPos, range);
            }
            else
            {
                EnsureShadowCasterEntityList(registry);
                candidates = _shadowCasterEntitiesScratch;
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                int e = candidates[i];
                ref var renderable = ref registry.Renderables[e];
                if (!IsRasterShadowCaster(renderable))
                    continue;
                bool staticCaster = renderable.MovementType != MovementType.Dynamic;
                if (staticCaster != staticCasters)
                    continue;
                ref var transform = ref registry.Transforms[e];
                // BVH already applied sphere + frustum when faceViewProj is set.
                if (!faceViewProj.HasValue)
                {
                    var worldAabb = ResolveShadowCasterWorldAabb(renderable, transform);
                    if (!ShadowCasterIntersectsLightRange(lightPos, worldAabb, range, 0))
                        continue;
                }
                var m = transform.WorldMatrix;
                // 2 cm / ~1° steps. Bake noise must not dirty a face that would look the same.
                h = MixFloat(h, QuantizeCaster(m.M41));
                h = MixFloat(h, QuantizeCaster(m.M42));
                h = MixFloat(h, QuantizeCaster(m.M43));
                h = MixFloat(h, QuantizeCaster(m.M11));
                h = MixFloat(h, QuantizeCaster(m.M22));
                h = MixFloat(h, QuantizeCaster(m.M33));
                // Dynamic skeletal: hash coarse world AABB only — do NOT fold every bone matrix.
                // Idle blend/anim was dirtying all 6 faces every frame (88k-tri Guard × lights).
                // Root translation + AABB track patrol; silhouette can lag one step of bone motion.
                if (!staticCasters && renderable.IsSkeletal)
                {
                    var aabb = ResolveShadowCasterWorldAabb(renderable, transform);
                    h = MixFloat(h, QuantizeSkeletalShadowAabb(aabb.Min.X));
                    h = MixFloat(h, QuantizeSkeletalShadowAabb(aabb.Min.Y));
                    h = MixFloat(h, QuantizeSkeletalShadowAabb(aabb.Min.Z));
                    h = MixFloat(h, QuantizeSkeletalShadowAabb(aabb.Max.X));
                    h = MixFloat(h, QuantizeSkeletalShadowAabb(aabb.Max.Y));
                    h = MixFloat(h, QuantizeSkeletalShadowAabb(aabb.Max.Z));
                }
                h ^= (uint)e;
                count++;
            }
            return new PointCasterHash { Full = h, Light = lightHash, Casters = h ^ lightHash, Count = count };
        }

        private static float QuantizeCaster(float v)
        {
            const float step = 0.02f;
            return MathF.Round(v / step) * step;
        }

        /// <summary>5 cm steps — idle bone AABB jitter must not redraw point dynamic faces.</summary>
        private static float QuantizeSkeletalShadowAabb(float v)
        {
            const float step = 0.05f;
            return MathF.Round(v / step) * step;
        }

        private static float QuantizeLight(float v)
        {
            const float step = 0.0025f;
            return MathF.Round(v / step) * step;
        }

        /// <summary>
        /// Drop cached point-cube faces so the next shadow pass clears and redraws them.
        /// A held cube whose image was recreated, or last drawn mid-cinematic, samples as
        /// depth 0 and the lighting min() turns the light off.
        /// </summary>
        private void InvalidatePointSplitFaces()
        {
            Array.Clear(_pointStaticFaceValid);
            Array.Clear(_pointDynamicFaceValid);
            Array.Clear(_pointStaticLightValid);
            Array.Clear(_pointDynamicLightValid);
            for (int i = 0; i < _shadowMapValid.Length; i++)
                _shadowMapValid[i] = false;
            _shadowsDirty[0] = true;
            _shadowsDirty[1] = true;
        }

        private static void ClearPointFaceSlot(bool[] valid, uint[] hashes, int slot)
        {
            for (int f = 0; f < 6; f++)
            {
                int index = slot * 6 + f;
                if ((uint)index >= (uint)valid.Length)
                    continue;
                valid[index] = false;
                hashes[index] = 0;
            }
        }

        private bool _pointSplitCineWasActive;
        private RunMode _pointSplitRunMode = RunMode.Stopped;

        /// <summary>
        /// Fullscreen play recreates targets without discarding the CPU "cube is ready" bits.
        /// The opening cine then moves casters; if that pose is cached past the cine, the
        /// light stays in umbra until the editor reloads the scene.
        /// </summary>
        private void InvalidatePointSplitFacesOnPlayBoundary()
        {
            bool cineActive = GameManager.ActiveCinematic != null
                && GameManager.ActiveCinematic.State == CinePlaybackState.Playing;
            var runMode = ProjectInfo.CurrentRunMode;
            bool playEdge = runMode != _pointSplitRunMode
                && (runMode == RunMode.Playing || _pointSplitRunMode == RunMode.Playing);
            bool cineEnded = _pointSplitCineWasActive && !cineActive;
            _pointSplitCineWasActive = cineActive;
            _pointSplitRunMode = runMode;
            if (playEdge || cineEnded)
                InvalidatePointSplitFaces();
        }

        private bool PointSplitCubesReady(int slot)
        {
            if (slot < 0 || slot >= MaxShadowSlots)
                return false;
            for (int f = 0; f < 6; f++)
            {
                int index = slot * 6 + f;
                if (!_pointStaticFaceValid[index] || !_pointDynamicFaceValid[index])
                    return false;
            }
            return true;
        }

        /// <summary>
        /// Any <see cref="MovementType.Dynamic"/> caster must keep point-face hashing live so
        /// umbras track NavAgent / scripted movers every frame (not only skeletal roots).
        /// </summary>
        private bool HasDynamicPointShadowPose(ECSRegistry registry)
        {
            EnsureShadowCasterEntityList(registry);
            for (int i = 0; i < _shadowCasterEntitiesScratch.Count; i++)
            {
                ref var renderable = ref registry.Renderables[_shadowCasterEntitiesScratch[i]];
                if (renderable.MovementType == MovementType.Dynamic)
                    return true;
            }
            return false;
        }

        private void NotePointShadowDiagStart()
        {
            _psLights.Clear();
        }

        private void NotePointShadowLight(in ELight light, int slot, uint shadowRes, string path)
        {
            _psLights.Append("  slot ").Append(slot)
                .Append(' ').Append(light.Type)
                .Append(' ').Append(light.Mobility)
                .Append(" res=").Append(shadowRes)
                .Append(" range=").Append(light.Range.ToString("0.#"))
                .Append(" path=").Append(path)
                .AppendLine();
        }

        private void NotePointShadowBruteFaces(int faces) => _psBruteFaces += faces;
        private void NotePointShadowDirectional() => _psDirRedraws++;
        private void NotePointShadowSpot() => _psSpotRedraws++;
        private void NotePointShadowSkipped() => _psSkipped++;

        private void NotePointShadowDraw(uint indexCount)
        {
            _psDraws++;
            _psIndices += indexCount;
        }

        private void FlushPointShadowDiag()
        {
            long now = Stopwatch.GetTimestamp();
            if (_psLogStamp == 0)
                _psLogStamp = now;
            _psFrames++;
            if (now - _psLogStamp < Stopwatch.Frequency * 5)
                return;

            double sec = (now - _psLogStamp) / (double)Stopwatch.Frequency;
            double frames = Math.Max(_psFrames, 1);
            Console.WriteLine(
                $"[PointShadow] {sec:0.0}s frames={_psFrames} " +
                $"staticFaces/frame={_psStaticFaces / frames:0.00} " +
                $"dynamicFaces/frame={_psDynamicFaces / frames:0.00} " +
                $"bruteFaces/frame={_psBruteFaces / frames:0.00} " +
                $"dirRedraws/frame={_psDirRedraws / frames:0.00} " +
                $"spotRedraws/frame={_psSpotRedraws / frames:0.00} " +
                $"skipped/frame={_psSkipped / frames:0.00} " +
                $"draws/frame={_psDraws / frames:0.0} " +
                $"tris/frame={(_psIndices / 3.0) / frames:0}");
            Console.WriteLine(
                $"[PointShadow] dirty faces in window: static first={_psStaticFirst} light={_psStaticLight} casters={_psStaticCaster} | " +
                $"dynamic first={_psDynFirst} light={_psDynLight} casters={_psDynCaster}");
            Console.WriteLine(
                $"[PointShadow] last frame caster-faces static={_psLastStaticCasterFaces} dynamic={_psLastDynamicCasterFaces} " +
                $"vsm={UseVirtualShadowMaps}");
            if (_psLights.Length == 0)
                Console.WriteLine("[PointShadow] no shadow-casting lights");
            else
                Console.Write(_psLights.ToString());

            _psLogStamp = now;
            _psFrames = 0;
            _psStaticFaces = 0;
            _psDynamicFaces = 0;
            _psBruteFaces = 0;
            _psDirRedraws = 0;
            _psSpotRedraws = 0;
            _psSkipped = 0;
            _psStaticFirst = 0;
            _psStaticLight = 0;
            _psStaticCaster = 0;
            _psDynFirst = 0;
            _psDynLight = 0;
            _psDynCaster = 0;
            _psDraws = 0;
            _psIndices = 0;
        }

        private static uint MixFloat(uint h, float v)
        {
            uint bits = unchecked((uint)BitConverter.SingleToInt32Bits(v));
            return (h ^ bits) * 16777619u;
        }
    }
}
