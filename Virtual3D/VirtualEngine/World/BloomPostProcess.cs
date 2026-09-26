using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.Draw;
using Virtual3D.ECS;
using Virtual3D.Vulkan;

namespace Virtual3D.World
{
    /// <summary>
    /// Cinematic bloom: Jimenez mip pyramid + anamorphic horizontal streaks (Vulkan).
    /// Bright-pass only — not a whole-scene wash.
    /// </summary>
    public class BloomPostProcess : PostProcess
    {
        public override string Name => "Bloom";

        [Category("Bloom")]
        public float Threshold { get; set; } = 0.9f;

        [Category("Bloom")]
        [Description("Soft knee width as a fraction of Threshold (0-1). Lower = sharper bright-only cut.")]
        public float SoftKnee { get; set; } = 0.4f;

        [Category("Bloom")]
        [Description("Isotropic bloom strength added to the HDR scene.")]
        public float Intensity { get; set; } = 0.85f;

        [Category("Bloom")]
        [Description("Upsample scatter / softness. Higher = wider glow.")]
        public float Scatter { get; set; } = 1.15f;

        [Browsable(false)]
        public float BlurRadius { get => Scatter; set => Scatter = value; }

        [Category("Bloom")]
        [Description("Clamp bloom contribution per channel (0 = off). Reduces fireflies.")]
        public float ClampMax { get; set; } = 30f;

        [Category("Bloom")]
        [Description("Tint multiplied onto isotropic bloom before composite.")]
        public Vector3 Tint { get; set; } = new(1f, 1f, 1f);

        [Category("Anamorphic")]
        [Description("Horizontal streak strength (KinoStreak). 0 = off.")]
        public float AnamorphicIntensity { get; set; } = 0.3f;

        [Category("Anamorphic")]
        [Description("Upsample stretch / streak length (0–1, KinoStreak _Stretch).")]
        public float AnamorphicStretch { get; set; } = 0.75f;

        [Category("Anamorphic")]
        [Description("Tint for anamorphic streaks (Kino default cool).")]
        public Vector3 AnamorphicTint { get; set; } = new(0.55f, 0.55f, 1f);

        private static readonly IReadOnlyList<PostProcessPreset> _presets = new[]
        {
            new PostProcessPreset("Soft Sci-Fi", new()
            {
                ["Threshold"] = 0.9f, ["SoftKnee"] = 0.35f, ["Intensity"] = 0.7f, ["Scatter"] = 1.15f, ["ClampMax"] = 35f,
                ["AnamorphicIntensity"] = 0.55f, ["AnamorphicStretch"] = 0.75f,
                ["AnamorphicTint"] = new Vector3(0.55f, 0.55f, 1f), ["Tint"] = new Vector3(1f, 1f, 1.05f)
            }),
            new PostProcessPreset("Tactical Soft", new()
            {
                ["Threshold"] = 1.0f, ["SoftKnee"] = 0.3f, ["Intensity"] = 0.55f, ["Scatter"] = 1.05f, ["ClampMax"] = 28f,
                ["AnamorphicIntensity"] = 0.45f, ["AnamorphicStretch"] = 0.8f,
                ["AnamorphicTint"] = new Vector3(0.5f, 0.55f, 1f), ["Tint"] = new Vector3(1f, 1f, 1.08f)
            }),
            new PostProcessPreset("Arcade Neon", new()
            {
                ["Threshold"] = 0.8f, ["SoftKnee"] = 0.4f, ["Intensity"] = 0.9f, ["Scatter"] = 1.25f, ["ClampMax"] = 40f,
                ["AnamorphicIntensity"] = 0.7f, ["AnamorphicStretch"] = 0.7f,
                ["AnamorphicTint"] = new Vector3(0.7f, 0.85f, 1.15f), ["Tint"] = new Vector3(1.05f, 1f, 1.1f)
            }),
            new PostProcessPreset("Subtle Glow", new()
            {
                ["Threshold"] = 1.0f, ["SoftKnee"] = 0.35f, ["Intensity"] = 0.3f, ["Scatter"] = 0.95f, ["ClampMax"] = 20f,
                ["AnamorphicIntensity"] = 0.15f, ["AnamorphicStretch"] = 0.5f,
                ["AnamorphicTint"] = new Vector3(0.7f, 0.7f, 1f), ["Tint"] = new Vector3(1f, 1f, 1f)
            }),
            new PostProcessPreset("Soft Cinematic", new()
            {
                ["Threshold"] = 0.9f, ["SoftKnee"] = 0.45f, ["Intensity"] = 0.55f, ["Scatter"] = 1.15f, ["ClampMax"] = 25f,
                ["AnamorphicIntensity"] = 0.35f, ["AnamorphicStretch"] = 0.65f,
                ["AnamorphicTint"] = new Vector3(0.6f, 0.65f, 1f), ["Tint"] = new Vector3(1f, 1f, 1f)
            }),
            new PostProcessPreset("High Contrast", new()
            {
                ["Threshold"] = 1.15f, ["SoftKnee"] = 0.25f, ["Intensity"] = 0.5f, ["Scatter"] = 0.9f, ["ClampMax"] = 18f,
                ["AnamorphicIntensity"] = 0.4f, ["AnamorphicStretch"] = 0.65f,
                ["AnamorphicTint"] = new Vector3(0.55f, 0.55f, 1f), ["Tint"] = new Vector3(1f, 1f, 1f)
            }),
            new PostProcessPreset("Dreamy", new()
            {
                ["Threshold"] = 0.55f, ["SoftKnee"] = 0.7f, ["Intensity"] = 0.75f, ["Scatter"] = 1.45f, ["ClampMax"] = 30f,
                ["AnamorphicIntensity"] = 0.25f, ["AnamorphicStretch"] = 0.55f,
                ["AnamorphicTint"] = new Vector3(0.8f, 0.75f, 1f), ["Tint"] = new Vector3(1.05f, 1f, 1.05f)
            }),
            new PostProcessPreset("Overbright", new()
            {
                ["Threshold"] = 0.45f, ["SoftKnee"] = 0.75f, ["Intensity"] = 1.1f, ["Scatter"] = 1.6f, ["ClampMax"] = 45f,
                ["AnamorphicIntensity"] = 0.85f, ["AnamorphicStretch"] = 0.85f,
                ["AnamorphicTint"] = new Vector3(0.85f, 0.95f, 0.7f), ["Tint"] = new Vector3(1.1f, 1.05f, 0.9f)
            }),
        };
        public override IReadOnlyList<PostProcessPreset> Presets => _presets;

        // ── GL path ──────────────────────────────────────────────────────────
        private Shader? _thresholdShader;
        private Shader? _kawaseDownShader;
        private Shader? _kawaseUpShader;
        private Shader? _compositeShader;

        private RenderTarget2D[]? _pyramidDown;
        private RenderTarget2D[]? _pyramidUp;
        private const int LEVELS = 5;

        // ── Vulkan push constants (must match ShadersVK layouts) ─────────────
        [StructLayout(LayoutKind.Sequential)]
        private struct PrefilterPush
        {
            public int DstW, DstH;
            public float SrcTexelX, SrcTexelY;
            public float Threshold;
            public float SoftKnee;
            public float SkyDepthMax;
            public float Pad0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DownsamplePush
        {
            public int DstW, DstH;
            public float SrcTexelX, SrcTexelY;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct UpsamplePush
        {
            public int DstW, DstH;
            public float LowTexelX, LowTexelY;
            public float Scatter;
            public float Pad0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StreakPrefilterPush
        {
            public int DstW, DstH;
            public float SrcTexelX, SrcTexelY;
            public float Threshold;
            public float SkyDepthMax;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StreakDownsamplePush
        {
            public int DstW, DstH;
            public float SrcTexelX;
            public float Pad0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StreakUpsamplePush
        {
            public int DstW, DstH;
            public float LowTexelX;
            public float Stretch;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CompositePush
        {
            public int Width, Height;
            public float Intensity;
            public float ClampMax;
            public float TintR, TintG, TintB;
            public float Anamorphic;
            public float StreakTintR, StreakTintG, StreakTintB;
            public float StreakTexelX;
            public float Pad0;
        }

        private const int STREAK_MAX = 8;

        private Pipeline _prefilterPipeline, _downsamplePipeline, _upsamplePipeline;
        private Pipeline _streakPrefilterPipeline, _streakDownPipeline, _streakUpPipeline, _compositePipeline;
        private PipelineLayout _prefilterLayout, _downsampleLayout, _upsampleLayout;
        private PipelineLayout _streakPrefilterLayout, _streakDownLayout, _streakUpLayout, _compositeLayout;
        private DescriptorSetLayout _prefilterDsLayout, _downsampleDsLayout, _upsampleDsLayout;
        private DescriptorSetLayout _streakPrefilterDsLayout, _streakDownDsLayout, _streakUpDsLayout, _compositeDsLayout;
        private DescriptorSet[] _prefilterSets = new DescriptorSet[2];
        // Per-pass sets — MUST NOT reuse one set across multiple dispatches in the same command buffer
        // (Vulkan descriptor updates apply at execute time, so mid-CB updates corrupt earlier passes).
        private DescriptorSet[,] _downsampleSets = new DescriptorSet[2, LEVELS];
        private DescriptorSet[,] _upsampleSets = new DescriptorSet[2, LEVELS];
        private DescriptorSet[] _streakPrefilterSets = new DescriptorSet[2];
        private DescriptorSet[,] _streakDownSets = new DescriptorSet[2, STREAK_MAX];
        private DescriptorSet[,] _streakUpSets = new DescriptorSet[2, STREAK_MAX];
        private DescriptorSet[] _compositeSets = new DescriptorSet[2];
        private Sampler _sampler;

        // Dual-buffered mip pyramids [frame][level]
        private Image[,] _mipDown = new Image[2, LEVELS];
        private ImageView[,] _mipDownView = new ImageView[2, LEVELS];
        private DeviceMemory[,] _mipDownMem = new DeviceMemory[2, LEVELS];
        private Image[,] _mipUp = new Image[2, LEVELS];
        private ImageView[,] _mipUpView = new ImageView[2, LEVELS];
        private DeviceMemory[,] _mipUpMem = new DeviceMemory[2, LEVELS];
        // KinoStreak horizontal mip pyramid (half-height)
        private Image[,] _streakDown = new Image[2, STREAK_MAX];
        private ImageView[,] _streakDownView = new ImageView[2, STREAK_MAX];
        private DeviceMemory[,] _streakDownMem = new DeviceMemory[2, STREAK_MAX];
        private Image[,] _streakUp = new Image[2, STREAK_MAX];
        private ImageView[,] _streakUpView = new ImageView[2, STREAK_MAX];
        private DeviceMemory[,] _streakUpMem = new DeviceMemory[2, STREAK_MAX];
        private int[] _levelW = new int[LEVELS];
        private int[] _levelH = new int[LEVELS];
        private int[] _streakW = new int[STREAK_MAX];
        private int _streakH;
        private int _streakLevels;
        private int _fullW, _fullH;

        private long _loadedPrefilterTicks, _loadedDownsampleTicks, _loadedUpsampleTicks, _loadedCompositeTicks;
        private long _loadedStreakPrefilterTicks, _loadedStreakDownTicks, _loadedStreakUpTicks;

        public BloomPostProcess()
        {
            InitializeShaders();
        }

        private void InitializeShaders()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string vertPath = Path.Combine(baseDir, "Shaders/pp_vert.vert");
            string threshFragPath = Path.Combine(baseDir, "Shaders/pp_bloom_threshold.frag");
            string downFragPath = Path.Combine(baseDir, "Shaders/pp_kawase_down.frag");
            string upFragPath = Path.Combine(baseDir, "Shaders/pp_kawase_up.frag");
            string compFragPath = Path.Combine(baseDir, "Shaders/pp_bloom_composite.frag");

            try
            {
                if (File.Exists(vertPath) && File.Exists(threshFragPath))
                    _thresholdShader = new Shader(vertPath, threshFragPath);
                if (File.Exists(vertPath) && File.Exists(downFragPath))
                    _kawaseDownShader = new Shader(vertPath, downFragPath);
                if (File.Exists(vertPath) && File.Exists(upFragPath))
                    _kawaseUpShader = new Shader(vertPath, upFragPath);
                if (File.Exists(vertPath) && File.Exists(compFragPath))
                    _compositeShader = new Shader(vertPath, compFragPath);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[BloomPostProcess] GL shader init failed: {ex.Message}");
            }
        }

        public override void Resize(int width, int height)
        {
            base.Resize(width, height);

            if (_pyramidDown != null) foreach (var rt in _pyramidDown) rt?.Dispose();
            if (_pyramidUp != null) foreach (var rt in _pyramidUp) rt?.Dispose();

            _pyramidDown = new RenderTarget2D[LEVELS];
            _pyramidUp = new RenderTarget2D[LEVELS];

            int currW = Math.Max(1, width / 2);
            int currH = Math.Max(1, height / 2);

            for (int i = 0; i < LEVELS; i++)
            {
                _pyramidDown[i] = new RenderTarget2D(Math.Max(1, currW), Math.Max(1, currH));
                _pyramidUp[i] = new RenderTarget2D(Math.Max(1, currW), Math.Max(1, currH));
                currW = Math.Max(1, currW / 2);
                currH = Math.Max(1, currH / 2);
            }
        }

        public override void Apply(Draw2D renderer, RenderTarget2D source, RenderTarget2D? destination, Action<Draw2D, string>? maskRequest = null)
        {
            if (_pyramidDown == null || _pyramidUp == null || _thresholdShader == null || _kawaseDownShader == null || _kawaseUpShader == null || _compositeShader == null)
                return;

            _thresholdShader.SetFloat("uThreshold", Threshold);
            renderer.DrawFBOToFBO(source, _pyramidDown[0], _thresholdShader);

            for (int i = 0; i < LEVELS - 1; i++)
                renderer.DrawFBOToFBO(_pyramidDown[i], _pyramidDown[i + 1], _kawaseDownShader);

            _kawaseUpShader.SetFloat("uRadius", BlurRadius);
            renderer.DrawFBOToFBO(_pyramidDown[LEVELS - 1], _pyramidUp[LEVELS - 2], _kawaseUpShader);

            for (int i = LEVELS - 2; i > 0; i--)
            {
                renderer.DrawFBOToFBO(_pyramidDown[i], _pyramidUp[i - 1]);
                renderer.DrawFBOToFBO(_pyramidUp[i], _pyramidUp[i - 1], _kawaseUpShader, BlendMode.Additive);
            }

            if (destination != null)
                renderer.PushRenderTarget(destination);

            renderer.Begin();
            renderer.SetShader(_compositeShader);
            _compositeShader.SetFloat("uIntensity", Intensity);

            OpenTK.Graphics.OpenGL4.GL.ActiveTexture(OpenTK.Graphics.OpenGL4.TextureUnit.Texture1);
            OpenTK.Graphics.OpenGL4.GL.BindTexture(OpenTK.Graphics.OpenGL4.TextureTarget.Texture2D, _pyramidUp[0].Handle);
            _compositeShader.SetInt("texture0", 0);
            _compositeShader.SetInt("texture1", 1);

            renderer.DrawFBOToScreen(source);
            renderer.End();

            if (destination != null)
                renderer.PopRenderTarget();

            OpenTK.Graphics.OpenGL4.GL.ActiveTexture(OpenTK.Graphics.OpenGL4.TextureUnit.Texture0);
        }

        public override unsafe void ApplyVulkan(VulkanRTManager rt, CommandBuffer cmd, Image sourceImage, ImageView sourceView, Image dstImage, ImageView dstView, CameraComponent camera)
        {
            if (!Enabled) return;

            int width = rt.RenderWidth;
            int height = rt.RenderHeight;
            if (width <= 0 || height <= 0 || sourceImage.Handle == 0 || dstImage.Handle == 0)
            {
                CopyThrough(rt, cmd, sourceImage, dstImage, width, height);
                return;
            }

            int fIdx = rt.PostProcessFrameIndex & 1;
            int otherIdx = fIdx ^ 1;

            if (!EnsureVulkanPipelines(rt, otherIdx))
            {
                CopyThrough(rt, cmd, sourceImage, dstImage, width, height);
                return;
            }

            EnsureMipImages(rt, cmd, width, height, fIdx, otherIdx);

            if (_mipDown[fIdx, 0].Handle == 0 || _mipUp[fIdx, 0].Handle == 0)
            {
                CopyThrough(rt, cmd, sourceImage, dstImage, width, height);
                return;
            }
            if (_streakLevels > 0 && _streakDown[fIdx, 0].Handle == 0)
            {
                CopyThrough(rt, cmd, sourceImage, dstImage, width, height);
                return;
            }

            // Barriers: scene readable, bloom mip targets writable.
            // VulkanSync caps at 16 image barriers per SubmitBarriers call — batch accordingly.
            {
                const int bloomBarrierCount = 1 + LEVELS * 2; // 11
                var bloomBar = stackalloc ImageMemoryBarrier[bloomBarrierCount];
                bloomBar[0] = Barrier(sourceImage, AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentWriteBit, AccessFlags.ShaderReadBit);
                for (int i = 0; i < LEVELS; i++)
                {
                    bloomBar[1 + i] = Barrier(_mipDown[fIdx, i], AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit, AccessFlags.ShaderWriteBit);
                    bloomBar[1 + LEVELS + i] = Barrier(_mipUp[fIdx, i], AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit, AccessFlags.ShaderWriteBit);
                }
                VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, (uint)bloomBarrierCount, bloomBar);
            }
            // Streak pyramid: submit in chunks of ≤16
            {
                int streakBarrierCount = _streakLevels * 2;
                var streakBar = stackalloc ImageMemoryBarrier[Math.Max(streakBarrierCount, 1)];
                for (int i = 0; i < _streakLevels; i++)
                {
                    streakBar[i] = Barrier(_streakDown[fIdx, i], AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.TransferWriteBit, AccessFlags.ShaderWriteBit);
                    streakBar[_streakLevels + i] = Barrier(_streakUp[fIdx, i], AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.TransferWriteBit, AccessFlags.ShaderWriteBit);
                }
                const int maxBatch = 16;
                for (int offset = 0; offset < streakBarrierCount; offset += maxBatch)
                {
                    int count = Math.Min(maxBatch, streakBarrierCount - offset);
                    VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, (uint)count, streakBar + offset);
                }
            }

            // Depth for sky rejection — use the per-slot snapshot so overlapped raster
            // cannot clear MainLinearDepth under this PP CB (white rect flashes).
            ImageView depthView = rt.PostProcessLinearDepthView.Handle != 0
                ? rt.PostProcessLinearDepthView
                : (rt.MainLinearDepthView.Handle != 0 ? rt.MainLinearDepthView : sourceView);
            float skyDepthMax = 5000f;
            if (camera != null)
                skyDepthMax = Math.Max(camera.FarPlane * 0.95f, 100f);

            if (depthView.Handle != 0 && depthView.Handle != sourceView.Handle)
            {
                // Snapshot stays General; live MainLinearDepth may still need a barrier if used as fallback.
                if (depthView.Handle == rt.MainLinearDepthView.Handle && rt.MainLinearDepthImage.Handle != 0)
                {
                    var depthBar = Barrier(rt.MainLinearDepthImage, AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentWriteBit, AccessFlags.ShaderReadBit);
                    VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 1, &depthBar);
                }
            }

            // 1) Bloom prefilter: scene → mipDown[0] (sky excluded)
            UpdateColorDepthStorage(rt, _prefilterSets[fIdx], sourceView, depthView, _mipDownView[fIdx, 0]);
            rt.Context.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _prefilterPipeline);
            var pfSet = _prefilterSets[fIdx];
            rt.Context.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _prefilterLayout, 0, 1, &pfSet, 0, null);
            var pfPush = new PrefilterPush
            {
                DstW = _levelW[0],
                DstH = _levelH[0],
                SrcTexelX = 1f / width,
                SrcTexelY = 1f / height,
                Threshold = Threshold,
                SoftKnee = SoftKnee,
                SkyDepthMax = skyDepthMax
            };
            rt.Context.Vk.CmdPushConstants(cmd, _prefilterLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(PrefilterPush), &pfPush);
            rt.Context.Vk.CmdDispatch(cmd, (uint)(_levelW[0] + 7) / 8, (uint)(_levelH[0] + 7) / 8, 1);

            // 2) Bloom downsample chain
            var dsBar = stackalloc ImageMemoryBarrier[2];
            for (int i = 0; i < LEVELS - 1; i++)
            {
                dsBar[0] = Barrier(_mipDown[fIdx, i], AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit);
                dsBar[1] = Barrier(_mipDown[fIdx, i + 1], AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit, AccessFlags.ShaderWriteBit);
                VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 2, dsBar);

                UpdateSamplerStorage(rt, _downsampleSets[fIdx, i], _mipDownView[fIdx, i], _mipDownView[fIdx, i + 1]);
                rt.Context.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _downsamplePipeline);
                var dsSet = _downsampleSets[fIdx, i];
                rt.Context.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _downsampleLayout, 0, 1, &dsSet, 0, null);
                var dsPush = new DownsamplePush
                {
                    DstW = _levelW[i + 1],
                    DstH = _levelH[i + 1],
                    SrcTexelX = 1f / _levelW[i],
                    SrcTexelY = 1f / _levelH[i]
                };
                rt.Context.Vk.CmdPushConstants(cmd, _downsampleLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(DownsamplePush), &dsPush);
                rt.Context.Vk.CmdDispatch(cmd, (uint)(_levelW[i + 1] + 7) / 8, (uint)(_levelH[i + 1] + 7) / 8, 1);
            }

            // 3) Bloom upsample: seed from mipDown[LEVELS-1], write mipUp[LEVELS-2] … mipUp[0]
            var upBar = stackalloc ImageMemoryBarrier[3];
            for (int i = LEVELS - 2; i >= 0; i--)
            {
                ImageView lowView = i == LEVELS - 2 ? _mipDownView[fIdx, LEVELS - 1] : _mipUpView[fIdx, i + 1];
                Image lowImage = i == LEVELS - 2 ? _mipDown[fIdx, LEVELS - 1] : _mipUp[fIdx, i + 1];
                int lowW = i == LEVELS - 2 ? _levelW[LEVELS - 1] : _levelW[i + 1];
                int lowH = i == LEVELS - 2 ? _levelH[LEVELS - 1] : _levelH[i + 1];

                upBar[0] = Barrier(lowImage, AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit);
                upBar[1] = Barrier(_mipDown[fIdx, i], AccessFlags.ShaderWriteBit | AccessFlags.ShaderReadBit, AccessFlags.ShaderReadBit);
                upBar[2] = Barrier(_mipUp[fIdx, i], AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit, AccessFlags.ShaderWriteBit);
                VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 3, upBar);

                UpdateUpsampleDescriptors(rt, _upsampleSets[fIdx, i], lowView, _mipDownView[fIdx, i], _mipUpView[fIdx, i]);
                rt.Context.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _upsamplePipeline);
                var upSet = _upsampleSets[fIdx, i];
                rt.Context.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _upsampleLayout, 0, 1, &upSet, 0, null);
                var upPush = new UpsamplePush
                {
                    DstW = _levelW[i],
                    DstH = _levelH[i],
                    LowTexelX = 1f / lowW,
                    LowTexelY = 1f / lowH,
                    Scatter = Scatter
                };
                rt.Context.Vk.CmdPushConstants(cmd, _upsampleLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(UpsamplePush), &upPush);
                rt.Context.Vk.CmdDispatch(cmd, (uint)(_levelW[i] + 7) / 8, (uint)(_levelH[i] + 7) / 8, 1);
            }

            // 4–6) KinoStreak pyramid seeded from bloom bright-pass (mipDown[0]).
            // BUG FIX: a separate hard-threshold prefilter on raw HDR caused
            // (a) thrusters to bloom (soft-knee) but not streak, and
            // (b) single specular fireflies to become full-width tinted lines that
            //     flicker with camera motion. mipDown[0] is already soft-knee +
            //     Karis + sky-rejected — that IS Kino's "prefiltered" buffer.
            ImageView streakResultView;
            Image streakResultImage;
            int streakResultW;
            float anamorphic = Math.Max(AnamorphicIntensity, 0f);

            if (_streakLevels <= 0 || anamorphic <= 1e-4f || _streakDown[fIdx, 0].Handle == 0)
            {
                // No streak contribution this frame.
                anamorphic = 0f;
                streakResultView = _mipDownView[fIdx, 0];
                streakResultImage = _mipDown[fIdx, 0];
                streakResultW = _levelW[0];
            }
            else
            {
                // First Kino down: bloom mip0 (prefiltered) → streakDown[0] at half width
                {
                    var st0 = stackalloc ImageMemoryBarrier[2];
                    st0[0] = Barrier(_mipDown[fIdx, 0], AccessFlags.ShaderWriteBit | AccessFlags.ShaderReadBit, AccessFlags.ShaderReadBit);
                    st0[1] = Barrier(_streakDown[fIdx, 0], AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit, AccessFlags.ShaderWriteBit);
                    VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 2, st0);

                    UpdateSamplerStorage(rt, _streakDownSets[fIdx, 0], _mipDownView[fIdx, 0], _streakDownView[fIdx, 0]);
                    rt.Context.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _streakDownPipeline);
                    var stDsSet0 = _streakDownSets[fIdx, 0];
                    rt.Context.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _streakDownLayout, 0, 1, &stDsSet0, 0, null);
                    var stDsPush0 = new StreakDownsamplePush
                    {
                        DstW = _streakW[0],
                        DstH = _streakH,
                        SrcTexelX = 1f / _levelW[0] // source = bloom mip0 width
                    };
                    rt.Context.Vk.CmdPushConstants(cmd, _streakDownLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(StreakDownsamplePush), &stDsPush0);
                    rt.Context.Vk.CmdDispatch(cmd, (uint)(_streakW[0] + 7) / 8, (uint)(_streakH + 7) / 8, 1);
                }

                // Further width-halving downs (Kino while width > 16)
                for (int i = 0; i < _streakLevels - 1; i++)
                {
                    dsBar[0] = Barrier(_streakDown[fIdx, i], AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit);
                    dsBar[1] = Barrier(_streakDown[fIdx, i + 1], AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit, AccessFlags.ShaderWriteBit);
                    VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 2, dsBar);

                    UpdateSamplerStorage(rt, _streakDownSets[fIdx, i + 1], _streakDownView[fIdx, i], _streakDownView[fIdx, i + 1]);
                    rt.Context.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _streakDownPipeline);
                    var stDsSet = _streakDownSets[fIdx, i + 1];
                    rt.Context.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _streakDownLayout, 0, 1, &stDsSet, 0, null);
                    var stDsPush = new StreakDownsamplePush
                    {
                        DstW = _streakW[i + 1],
                        DstH = _streakH,
                        SrcTexelX = 1f / _streakW[i]
                    };
                    rt.Context.Vk.CmdPushConstants(cmd, _streakDownLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(StreakDownsamplePush), &stDsPush);
                    rt.Context.Vk.CmdDispatch(cmd, (uint)(_streakW[i + 1] + 7) / 8, (uint)(_streakH + 7) / 8, 1);
                }

                // Kino upsample: pop coarsest, combine back to first-down size (streakW[0]).
                // Do NOT upsample to bloom-mip0 size — Kino composites from W/2 of prefiltered.
                if (_streakLevels == 1)
                {
                    streakResultView = _streakDownView[fIdx, 0];
                    streakResultImage = _streakDown[fIdx, 0];
                    streakResultW = _streakW[0];
                    var onlyBar = Barrier(_streakDown[fIdx, 0], AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit);
                    VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 1, &onlyBar);
                }
                else
                {
                    int coarsest = _streakLevels - 1;
                    ImageView lowView = _streakDownView[fIdx, coarsest];
                    int lowW = _streakW[coarsest];

                    for (int level = coarsest - 1; level >= 0; level--)
                    {
                        ImageView highView = _streakDownView[fIdx, level];
                        ImageView upDstView = _streakUpView[fIdx, level];
                        Image lowImage = level == coarsest - 1 ? _streakDown[fIdx, coarsest] : _streakUp[fIdx, level + 1];

                        upBar[0] = Barrier(lowImage, AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit);
                        upBar[1] = Barrier(_streakDown[fIdx, level], AccessFlags.ShaderWriteBit | AccessFlags.ShaderReadBit, AccessFlags.ShaderReadBit);
                        upBar[2] = Barrier(_streakUp[fIdx, level], AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit, AccessFlags.ShaderWriteBit);
                        VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 3, upBar);

                        UpdateStreakUpsampleDescriptors(rt, _streakUpSets[fIdx, level], lowView, highView, upDstView);
                        rt.Context.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _streakUpPipeline);
                        var stUpSet = _streakUpSets[fIdx, level];
                        rt.Context.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _streakUpLayout, 0, 1, &stUpSet, 0, null);
                        var stUpPush = new StreakUpsamplePush
                        {
                            DstW = _streakW[level],
                            DstH = _streakH,
                            LowTexelX = 1f / lowW,
                            Stretch = Math.Clamp(AnamorphicStretch, 0f, 1f)
                        };
                        rt.Context.Vk.CmdPushConstants(cmd, _streakUpLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(StreakUpsamplePush), &stUpPush);
                        rt.Context.Vk.CmdDispatch(cmd, (uint)(_streakW[level] + 7) / 8, (uint)(_streakH + 7) / 8, 1);

                        lowView = upDstView;
                        lowW = _streakW[level];
                    }
                    streakResultView = _streakUpView[fIdx, 0];
                    streakResultImage = _streakUp[fIdx, 0];
                    streakResultW = _streakW[0];
                }
            }

            // 7) Composite scene + bloom + streaks → dst
            var compBar = stackalloc ImageMemoryBarrier[4];
            compBar[0] = Barrier(sourceImage, AccessFlags.ShaderReadBit, AccessFlags.ShaderReadBit);
            compBar[1] = Barrier(_mipUp[fIdx, 0], AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit);
            compBar[2] = Barrier(streakResultImage, AccessFlags.ShaderWriteBit | AccessFlags.ShaderReadBit, AccessFlags.ShaderReadBit);
            compBar[3] = Barrier(dstImage, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit, AccessFlags.ShaderWriteBit);
            VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 4, compBar);

            UpdateCompositeDescriptors(rt, fIdx, sourceView, _mipUpView[fIdx, 0], streakResultView, dstView);
            rt.Context.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _compositePipeline);
            var cSet = _compositeSets[fIdx];
            rt.Context.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _compositeLayout, 0, 1, &cSet, 0, null);
            var tint = Tint;
            var stTint = AnamorphicTint;
            var cPush = new CompositePush
            {
                Width = width,
                Height = height,
                Intensity = Intensity,
                ClampMax = ClampMax,
                TintR = tint.X,
                TintG = tint.Y,
                TintB = tint.Z,
                Anamorphic = anamorphic,
                StreakTintR = stTint.X,
                StreakTintG = stTint.Y,
                StreakTintB = stTint.Z,
                StreakTexelX = 1f / Math.Max(streakResultW, 1)
            };
            rt.Context.Vk.CmdPushConstants(cmd, _compositeLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(CompositePush), &cPush);
            rt.Context.Vk.CmdDispatch(cmd, (uint)(width + 7) / 8, (uint)(height + 7) / 8, 1);
        }

        /// <summary>
        /// Kino down-mip sizes starting AFTER the prefiltered buffer.
        /// preW/preH = bloom mip0 (soft-knee bright-pass). Each level halves width only.
        /// </summary>
        private static void ComputeStreakLevels(int preW, int preH, int[] streakW, out int streakH, out int streakLevels)
        {
            streakH = Math.Max(1, preH);
            streakLevels = 0;
            int sw = Math.Max(1, preW);
            while (streakLevels < STREAK_MAX && sw > 16)
            {
                sw = Math.Max(1, sw / 2);
                streakW[streakLevels] = sw;
                streakLevels++;
            }
        }

        private unsafe void EnsureMipImages(VulkanRTManager rt, CommandBuffer cmd, int fullW, int fullH, int fIdx, int otherIdx)
        {
            int w0 = Math.Max(1, fullW / 2);
            int h0 = Math.Max(1, fullH / 2);
            // Streak pyramid is seeded from bloom mip0 (soft-knee bright-pass), not raw HDR.
            var pendingStreakW = new int[STREAK_MAX];
            ComputeStreakLevels(w0, h0, pendingStreakW, out int streakH, out int streakLevels);
            bool streakSizesChanged = _streakH != streakH || _streakLevels != streakLevels;
            if (!streakSizesChanged)
            {
                for (int i = 0; i < streakLevels; i++)
                {
                    if (_streakW[i] != pendingStreakW[i]) { streakSizesChanged = true; break; }
                }
            }
            bool sizesChanged = _fullW != fullW || _fullH != fullH || _levelW[0] != w0 || _levelH[0] != h0 || streakSizesChanged;
            bool missing = _mipDown[0, 0].Handle == 0 || _mipDown[1, 0].Handle == 0
                || _mipUp[0, 0].Handle == 0 || _mipUp[1, 0].Handle == 0;
            if (streakLevels > 0)
                missing = missing || _streakDown[0, 0].Handle == 0 || _streakDown[1, 0].Handle == 0;
            if (!sizesChanged && !missing) return;

            try { rt.WaitForPostProcessGpuComplete(otherIdx); } catch { }

            DestroyMipImages(rt);
            _fullW = fullW;
            _fullH = fullH;
            _streakH = streakH;
            _streakLevels = streakLevels;
            Array.Clear(_streakW);
            for (int i = 0; i < streakLevels; i++)
                _streakW[i] = pendingStreakW[i];

            int cw = w0, ch = h0;
            for (int i = 0; i < LEVELS; i++)
            {
                _levelW[i] = Math.Max(1, cw);
                _levelH[i] = Math.Max(1, ch);
                cw = Math.Max(1, cw / 2);
                ch = Math.Max(1, ch / 2);
            }

            var usage = ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit;
            var fmt = Format.R16G16B16A16Sfloat;
            var clearBlack = new ClearColorValue(0f, 0f, 0f, 0f);
            var clearRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
            for (int f = 0; f < 2; f++)
            {
                for (int i = 0; i < LEVELS; i++)
                {
                    uint lw = (uint)_levelW[i];
                    uint lh = (uint)_levelH[i];

                    (_mipDown[f, i], _mipDownMem[f, i], _) = rt.CreatePublicInternalImage(lw, lh, fmt, usage);
                    _mipDownView[f, i] = rt.CreatePublicView(_mipDown[f, i], fmt);
                    rt.TransitionPublicImageLayout(cmd, _mipDown[f, i], fmt, ImageLayout.Undefined, ImageLayout.General);
                    rt.Context.Vk.CmdClearColorImage(cmd, _mipDown[f, i], ImageLayout.General, &clearBlack, 1, &clearRange);

                    (_mipUp[f, i], _mipUpMem[f, i], _) = rt.CreatePublicInternalImage(lw, lh, fmt, usage);
                    _mipUpView[f, i] = rt.CreatePublicView(_mipUp[f, i], fmt);
                    rt.TransitionPublicImageLayout(cmd, _mipUp[f, i], fmt, ImageLayout.Undefined, ImageLayout.General);
                    rt.Context.Vk.CmdClearColorImage(cmd, _mipUp[f, i], ImageLayout.General, &clearBlack, 1, &clearRange);
                }

                for (int i = 0; i < _streakLevels; i++)
                {
                    uint sw = (uint)_streakW[i];
                    uint sh = (uint)_streakH;

                    (_streakDown[f, i], _streakDownMem[f, i], _) = rt.CreatePublicInternalImage(sw, sh, fmt, usage);
                    _streakDownView[f, i] = rt.CreatePublicView(_streakDown[f, i], fmt);
                    rt.TransitionPublicImageLayout(cmd, _streakDown[f, i], fmt, ImageLayout.Undefined, ImageLayout.General);
                    rt.Context.Vk.CmdClearColorImage(cmd, _streakDown[f, i], ImageLayout.General, &clearBlack, 1, &clearRange);

                    (_streakUp[f, i], _streakUpMem[f, i], _) = rt.CreatePublicInternalImage(sw, sh, fmt, usage);
                    _streakUpView[f, i] = rt.CreatePublicView(_streakUp[f, i], fmt);
                    rt.TransitionPublicImageLayout(cmd, _streakUp[f, i], fmt, ImageLayout.Undefined, ImageLayout.General);
                    rt.Context.Vk.CmdClearColorImage(cmd, _streakUp[f, i], ImageLayout.General, &clearBlack, 1, &clearRange);
                }
            }
        }

        private void DestroyMipImages(VulkanRTManager rt)
        {
            for (int f = 0; f < 2; f++)
            {
                for (int i = 0; i < LEVELS; i++)
                {
                    if (_mipDown[f, i].Handle != 0)
                    {
                        rt.DestroyPublicImage(_mipDown[f, i], _mipDownMem[f, i], _mipDownView[f, i]);
                        _mipDown[f, i] = default; _mipDownMem[f, i] = default; _mipDownView[f, i] = default;
                    }
                    if (_mipUp[f, i].Handle != 0)
                    {
                        rt.DestroyPublicImage(_mipUp[f, i], _mipUpMem[f, i], _mipUpView[f, i]);
                        _mipUp[f, i] = default; _mipUpMem[f, i] = default; _mipUpView[f, i] = default;
                    }
                }
                for (int i = 0; i < STREAK_MAX; i++)
                {
                    if (_streakDown[f, i].Handle != 0)
                    {
                        rt.DestroyPublicImage(_streakDown[f, i], _streakDownMem[f, i], _streakDownView[f, i]);
                        _streakDown[f, i] = default; _streakDownMem[f, i] = default; _streakDownView[f, i] = default;
                    }
                    if (_streakUp[f, i].Handle != 0)
                    {
                        rt.DestroyPublicImage(_streakUp[f, i], _streakUpMem[f, i], _streakUpView[f, i]);
                        _streakUp[f, i] = default; _streakUpMem[f, i] = default; _streakUpView[f, i] = default;
                    }
                }
            }
            _fullW = _fullH = 0;
            _streakH = 0;
            _streakLevels = 0;
            Array.Clear(_levelW);
            Array.Clear(_levelH);
            Array.Clear(_streakW);
        }

        private static ImageMemoryBarrier Barrier(Image image, AccessFlags src, AccessFlags dst) =>
            new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.General,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Image = image,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                SrcAccessMask = src,
                DstAccessMask = dst,
            };

        private static unsafe void CopyThrough(VulkanRTManager rt, CommandBuffer cmd, Image sourceImage, Image dstImage, int width, int height)
        {
            if (sourceImage.Handle == 0 || dstImage.Handle == 0 || width <= 0 || height <= 0)
                return;
            if (sourceImage.Handle == dstImage.Handle)
                return;

            var barriers = stackalloc ImageMemoryBarrier[2];
            barriers[0] = Barrier(sourceImage, AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentWriteBit, AccessFlags.TransferReadBit);
            barriers[1] = Barrier(dstImage, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit, AccessFlags.TransferWriteBit);
            VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 2, barriers);

            var subresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1);
            var region = new ImageCopy
            {
                SrcSubresource = subresource,
                DstSubresource = subresource,
                Extent = new Extent3D((uint)width, (uint)height, 1)
            };
            rt.Context.Vk.CmdCopyImage(cmd, sourceImage, ImageLayout.General, dstImage, ImageLayout.General, 1, &region);

            var restore = Barrier(dstImage, AccessFlags.TransferWriteBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
            VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 1, &restore);
        }

        private unsafe bool EnsureVulkanPipelines(VulkanRTManager rt, int otherFrameIdx)
        {
            try
            {
                CompileIfNeeded("pp_bloom_prefilter.comp");
                CompileIfNeeded("pp_bloom_downsample.comp");
                CompileIfNeeded("pp_bloom_upsample.comp");
                CompileIfNeeded("pp_streak_prefilter.comp");
                CompileIfNeeded("pp_streak_down.comp");
                CompileIfNeeded("pp_streak_up.comp");
                CompileIfNeeded("pp_bloom_composite.comp");
            }
            catch { /* keep existing */ }

            long pfTicks = SpvTicks("pp_bloom_prefilter.comp.spv");
            long dsTicks = SpvTicks("pp_bloom_downsample.comp.spv");
            long upTicks = SpvTicks("pp_bloom_upsample.comp.spv");
            long stPfTicks = SpvTicks("pp_streak_prefilter.comp.spv");
            long stDsTicks = SpvTicks("pp_streak_down.comp.spv");
            long stUpTicks = SpvTicks("pp_streak_up.comp.spv");
            long coTicks = SpvTicks("pp_bloom_composite.comp.spv");

            bool needInit = _prefilterPipeline.Handle == 0 || _downsamplePipeline.Handle == 0
                || _upsamplePipeline.Handle == 0 || _streakPrefilterPipeline.Handle == 0
                || _streakDownPipeline.Handle == 0 || _streakUpPipeline.Handle == 0 || _compositePipeline.Handle == 0
                || pfTicks != _loadedPrefilterTicks || dsTicks != _loadedDownsampleTicks
                || upTicks != _loadedUpsampleTicks || stPfTicks != _loadedStreakPrefilterTicks
                || stDsTicks != _loadedStreakDownTicks || stUpTicks != _loadedStreakUpTicks
                || coTicks != _loadedCompositeTicks;

            if (!needInit)
                return _prefilterPipeline.Handle != 0;

            bool had = _prefilterPipeline.Handle != 0;
            if (had)
            {
                try { rt.WaitForPostProcessGpuComplete(otherFrameIdx); } catch { }
            }

            DestroyVulkanPipelines(rt);
            try
            {
                InitVulkanPipelines(rt);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[BloomPostProcess] VK pipeline init failed: {ex.Message}");
                DestroyVulkanPipelines(rt);
                return false;
            }

            _loadedPrefilterTicks = pfTicks;
            _loadedDownsampleTicks = dsTicks;
            _loadedUpsampleTicks = upTicks;
            _loadedStreakPrefilterTicks = stPfTicks;
            _loadedStreakDownTicks = stDsTicks;
            _loadedStreakUpTicks = stUpTicks;
            _loadedCompositeTicks = coTicks;
            return _prefilterPipeline.Handle != 0;
        }

        private static void CompileIfNeeded(string compName)
        {
            string src = Path.Combine(VulkanShaderCompiler.SHADER_DIR, compName);
            string spv = src + ".spv";
            if (File.Exists(src) && (!File.Exists(spv) || File.GetLastWriteTimeUtc(src) > File.GetLastWriteTimeUtc(spv)))
                VulkanShaderCompiler.CompileShader(src, spv, out _);
        }

        private static long SpvTicks(string fileName)
        {
            try
            {
                string? path = FindSpvPath(fileName);
                if (path != null && File.Exists(path))
                    return File.GetLastWriteTimeUtc(path).Ticks;
            }
            catch { }
            return 0;
        }

        private static string? FindSpvPath(string fileName)
        {
            try
            {
                string dev = Path.Combine(VulkanShaderCompiler.SHADER_DIR, fileName);
                if (File.Exists(dev)) return dev;
                string local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ShadersVK", fileName);
                if (File.Exists(local)) return local;
            }
            catch { }
            return null;
        }

        private unsafe void InitVulkanPipelines(VulkanRTManager rt)
        {
            var samplerInfo = new SamplerCreateInfo
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = Filter.Linear,
                MinFilter = Filter.Linear,
                AddressModeU = SamplerAddressMode.ClampToEdge,
                AddressModeV = SamplerAddressMode.ClampToEdge,
                AddressModeW = SamplerAddressMode.ClampToEdge,
                MipmapMode = SamplerMipmapMode.Linear,
                MaxLod = 0f
            };
            rt.Context.Vk.CreateSampler(rt.Context.Device, &samplerInfo, null, out _sampler);

            // Bloom / streak prefilter: color + linear-depth + storage (sky rejection)
            CreateThreeBindingPipeline(rt,
                "pp_bloom_prefilter.comp.spv", (uint)sizeof(PrefilterPush),
                out _prefilterDsLayout, out _prefilterLayout, out _prefilterPipeline, _prefilterSets);
            CreateThreeBindingPipeline(rt,
                "pp_streak_prefilter.comp.spv", (uint)sizeof(StreakPrefilterPush),
                out _streakPrefilterDsLayout, out _streakPrefilterLayout, out _streakPrefilterPipeline, _streakPrefilterSets);

            // Bloom downsample: unique set per mip step × frame
            {
                CreateTwoBindingPipelineLayoutOnly(rt, (uint)sizeof(DownsamplePush),
                    out _downsampleDsLayout, out _downsampleLayout);
                CreateComputePipeline(rt, "pp_bloom_downsample.comp.spv", _downsampleLayout, out _downsamplePipeline);
                for (int f = 0; f < 2; f++)
                    for (int i = 0; i < LEVELS - 1; i++)
                        _downsampleSets[f, i] = rt.AllocatePublicSet(_downsampleDsLayout);
            }

            // Streak downsample: unique set per width step × frame
            // (index 0 = bloom mip0 → streakDown[0]; 1.. = further width halves)
            {
                CreateTwoBindingPipelineLayoutOnly(rt, (uint)sizeof(StreakDownsamplePush),
                    out _streakDownDsLayout, out _streakDownLayout);
                CreateComputePipeline(rt, "pp_streak_down.comp.spv", _streakDownLayout, out _streakDownPipeline);
                for (int f = 0; f < 2; f++)
                    for (int i = 0; i < STREAK_MAX; i++)
                        _streakDownSets[f, i] = rt.AllocatePublicSet(_streakDownDsLayout);
            }

            // Bloom upsample: unique set per level × frame
            {
                CreateThreeBindingPipelineLayoutOnly(rt, (uint)sizeof(UpsamplePush),
                    out _upsampleDsLayout, out _upsampleLayout);
                CreateComputePipeline(rt, "pp_bloom_upsample.comp.spv", _upsampleLayout, out _upsamplePipeline);
                for (int f = 0; f < 2; f++)
                    for (int i = 0; i < LEVELS - 1; i++)
                        _upsampleSets[f, i] = rt.AllocatePublicSet(_upsampleDsLayout);
            }

            // Streak upsample: unique set per level × frame
            {
                CreateThreeBindingPipelineLayoutOnly(rt, (uint)sizeof(StreakUpsamplePush),
                    out _streakUpDsLayout, out _streakUpLayout);
                CreateComputePipeline(rt, "pp_streak_up.comp.spv", _streakUpLayout, out _streakUpPipeline);
                for (int f = 0; f < 2; f++)
                    for (int i = 0; i < STREAK_MAX - 1; i++)
                        _streakUpSets[f, i] = rt.AllocatePublicSet(_streakUpDsLayout);
            }

            // Composite: scene + bloom + streaks + storage
            {
                var bindings = stackalloc DescriptorSetLayoutBinding[4];
                bindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
                bindings[1] = new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
                bindings[2] = new DescriptorSetLayoutBinding { Binding = 2, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
                bindings[3] = new DescriptorSetLayoutBinding { Binding = 3, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
                var layoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 4, PBindings = bindings };
                rt.Context.Vk.CreateDescriptorSetLayout(rt.Context.Device, &layoutInfo, null, out _compositeDsLayout);
                var push = new PushConstantRange { StageFlags = ShaderStageFlags.ComputeBit, Offset = 0, Size = (uint)sizeof(CompositePush) };
                var ds = _compositeDsLayout;
                var pipeLayoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &ds, PushConstantRangeCount = 1, PPushConstantRanges = &push };
                rt.Context.Vk.CreatePipelineLayout(rt.Context.Device, &pipeLayoutInfo, null, out _compositeLayout);
                CreateComputePipeline(rt, "pp_bloom_composite.comp.spv", _compositeLayout, out _compositePipeline);
                _compositeSets[0] = rt.AllocatePublicSet(_compositeDsLayout);
                _compositeSets[1] = rt.AllocatePublicSet(_compositeDsLayout);
            }
        }

        private unsafe void CreateTwoBindingPipelineLayoutOnly(VulkanRTManager rt, uint pushSize,
            out DescriptorSetLayout dsLayout, out PipelineLayout pipeLayout)
        {
            var bindings = stackalloc DescriptorSetLayoutBinding[2];
            bindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[1] = new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            var layoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 2, PBindings = bindings };
            rt.Context.Vk.CreateDescriptorSetLayout(rt.Context.Device, &layoutInfo, null, out dsLayout);
            var push = new PushConstantRange { StageFlags = ShaderStageFlags.ComputeBit, Offset = 0, Size = pushSize };
            var ds = dsLayout;
            var pipeLayoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &ds, PushConstantRangeCount = 1, PPushConstantRanges = &push };
            rt.Context.Vk.CreatePipelineLayout(rt.Context.Device, &pipeLayoutInfo, null, out pipeLayout);
        }

        private unsafe void CreateThreeBindingPipelineLayoutOnly(VulkanRTManager rt, uint pushSize,
            out DescriptorSetLayout dsLayout, out PipelineLayout pipeLayout)
        {
            var bindings = stackalloc DescriptorSetLayoutBinding[3];
            bindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[1] = new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[2] = new DescriptorSetLayoutBinding { Binding = 2, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            var layoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 3, PBindings = bindings };
            rt.Context.Vk.CreateDescriptorSetLayout(rt.Context.Device, &layoutInfo, null, out dsLayout);
            var push = new PushConstantRange { StageFlags = ShaderStageFlags.ComputeBit, Offset = 0, Size = pushSize };
            var ds = dsLayout;
            var pipeLayoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &ds, PushConstantRangeCount = 1, PPushConstantRanges = &push };
            rt.Context.Vk.CreatePipelineLayout(rt.Context.Device, &pipeLayoutInfo, null, out pipeLayout);
        }

        private unsafe void CreateThreeBindingPipeline(VulkanRTManager rt, string spvName, uint pushSize,
            out DescriptorSetLayout dsLayout, out PipelineLayout pipeLayout, out Pipeline pipeline, DescriptorSet[] sets)
        {
            CreateThreeBindingPipelineLayoutOnly(rt, pushSize, out dsLayout, out pipeLayout);
            CreateComputePipeline(rt, spvName, pipeLayout, out pipeline);
            sets[0] = rt.AllocatePublicSet(dsLayout);
            sets[1] = rt.AllocatePublicSet(dsLayout);
        }

        private unsafe void CreateTwoBindingPipeline(VulkanRTManager rt, string spvName, uint pushSize,
            out DescriptorSetLayout dsLayout, out PipelineLayout pipeLayout, out Pipeline pipeline, DescriptorSet[] sets)
        {
            CreateTwoBindingPipelineLayoutOnly(rt, pushSize, out dsLayout, out pipeLayout);
            CreateComputePipeline(rt, spvName, pipeLayout, out pipeline);
            sets[0] = rt.AllocatePublicSet(dsLayout);
            sets[1] = rt.AllocatePublicSet(dsLayout);
        }

        private static unsafe void CreateComputePipeline(VulkanRTManager rt, string spvName, PipelineLayout layout, out Pipeline pipeline)
        {
            var code = VulkanShaderCompiler.LoadShaderBytes(spvName);
            var module = rt.CreatePublicShaderModule(code);
            var namePtr = (byte*)Silk.NET.Core.Native.SilkMarshal.StringToPtr("main");
            var stage = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.ComputeBit,
                Module = module,
                PName = namePtr
            };
            var info = new ComputePipelineCreateInfo
            {
                SType = StructureType.ComputePipelineCreateInfo,
                Stage = stage,
                Layout = layout
            };
            rt.Context.Vk.CreateComputePipelines(rt.Context.Device, default, 1, &info, null, out pipeline);
            rt.Context.Vk.DestroyShaderModule(rt.Context.Device, module, null);
            Silk.NET.Core.Native.SilkMarshal.Free((IntPtr)namePtr);
        }

        private unsafe void UpdateSamplerStorage(VulkanRTManager rt, DescriptorSet set, ImageView srcView, ImageView dstView)
        {
            var srcInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = srcView, ImageLayout = ImageLayout.General };
            var dstInfo = new DescriptorImageInfo { ImageView = dstView, ImageLayout = ImageLayout.General };
            var writes = stackalloc WriteDescriptorSet[2];
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &srcInfo };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &dstInfo };
            rt.Context.Vk.UpdateDescriptorSets(rt.Context.Device, 2, writes, 0, null);
        }

        private unsafe void UpdateColorDepthStorage(VulkanRTManager rt, DescriptorSet set, ImageView colorView, ImageView depthView, ImageView dstView)
        {
            var colorInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = colorView, ImageLayout = ImageLayout.General };
            var depthInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = depthView, ImageLayout = ImageLayout.General };
            var dstInfo = new DescriptorImageInfo { ImageView = dstView, ImageLayout = ImageLayout.General };
            var writes = stackalloc WriteDescriptorSet[3];
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &colorInfo };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &depthInfo };
            writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &dstInfo };
            rt.Context.Vk.UpdateDescriptorSets(rt.Context.Device, 3, writes, 0, null);
        }

        private unsafe void UpdateUpsampleDescriptors(VulkanRTManager rt, DescriptorSet set, ImageView lowView, ImageView highView, ImageView dstView)
        {
            var lowInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = lowView, ImageLayout = ImageLayout.General };
            var highInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = highView, ImageLayout = ImageLayout.General };
            var dstInfo = new DescriptorImageInfo { ImageView = dstView, ImageLayout = ImageLayout.General };
            var writes = stackalloc WriteDescriptorSet[3];
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &lowInfo };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &highInfo };
            writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &dstInfo };
            rt.Context.Vk.UpdateDescriptorSets(rt.Context.Device, 3, writes, 0, null);
        }

        private unsafe void UpdateStreakUpsampleDescriptors(VulkanRTManager rt, DescriptorSet set, ImageView lowView, ImageView highView, ImageView dstView)
        {
            var lowInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = lowView, ImageLayout = ImageLayout.General };
            var highInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = highView, ImageLayout = ImageLayout.General };
            var dstInfo = new DescriptorImageInfo { ImageView = dstView, ImageLayout = ImageLayout.General };
            var writes = stackalloc WriteDescriptorSet[3];
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &lowInfo };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &highInfo };
            writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &dstInfo };
            rt.Context.Vk.UpdateDescriptorSets(rt.Context.Device, 3, writes, 0, null);
        }

        private unsafe void UpdateCompositeDescriptors(VulkanRTManager rt, int fIdx, ImageView sceneView, ImageView bloomView, ImageView streakView, ImageView dstView)
        {
            var sceneInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = sceneView, ImageLayout = ImageLayout.General };
            var bloomInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = bloomView, ImageLayout = ImageLayout.General };
            var streakInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = streakView, ImageLayout = ImageLayout.General };
            var dstInfo = new DescriptorImageInfo { ImageView = dstView, ImageLayout = ImageLayout.General };
            var writes = stackalloc WriteDescriptorSet[4];
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _compositeSets[fIdx], DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &sceneInfo };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _compositeSets[fIdx], DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &bloomInfo };
            writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _compositeSets[fIdx], DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &streakInfo };
            writes[3] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _compositeSets[fIdx], DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &dstInfo };
            rt.Context.Vk.UpdateDescriptorSets(rt.Context.Device, 4, writes, 0, null);
        }

        private unsafe void DestroyVulkanPipelines(VulkanRTManager rt)
        {
            var vk = rt.Context.Vk;
            var device = rt.Context.Device;
            if (_prefilterPipeline.Handle != 0) { vk.DestroyPipeline(device, _prefilterPipeline, null); _prefilterPipeline = default; }
            if (_downsamplePipeline.Handle != 0) { vk.DestroyPipeline(device, _downsamplePipeline, null); _downsamplePipeline = default; }
            if (_upsamplePipeline.Handle != 0) { vk.DestroyPipeline(device, _upsamplePipeline, null); _upsamplePipeline = default; }
            if (_streakPrefilterPipeline.Handle != 0) { vk.DestroyPipeline(device, _streakPrefilterPipeline, null); _streakPrefilterPipeline = default; }
            if (_streakDownPipeline.Handle != 0) { vk.DestroyPipeline(device, _streakDownPipeline, null); _streakDownPipeline = default; }
            if (_streakUpPipeline.Handle != 0) { vk.DestroyPipeline(device, _streakUpPipeline, null); _streakUpPipeline = default; }
            if (_compositePipeline.Handle != 0) { vk.DestroyPipeline(device, _compositePipeline, null); _compositePipeline = default; }
            if (_prefilterLayout.Handle != 0) { vk.DestroyPipelineLayout(device, _prefilterLayout, null); _prefilterLayout = default; }
            if (_downsampleLayout.Handle != 0) { vk.DestroyPipelineLayout(device, _downsampleLayout, null); _downsampleLayout = default; }
            if (_upsampleLayout.Handle != 0) { vk.DestroyPipelineLayout(device, _upsampleLayout, null); _upsampleLayout = default; }
            if (_streakPrefilterLayout.Handle != 0) { vk.DestroyPipelineLayout(device, _streakPrefilterLayout, null); _streakPrefilterLayout = default; }
            if (_streakDownLayout.Handle != 0) { vk.DestroyPipelineLayout(device, _streakDownLayout, null); _streakDownLayout = default; }
            if (_streakUpLayout.Handle != 0) { vk.DestroyPipelineLayout(device, _streakUpLayout, null); _streakUpLayout = default; }
            if (_compositeLayout.Handle != 0) { vk.DestroyPipelineLayout(device, _compositeLayout, null); _compositeLayout = default; }
            if (_prefilterDsLayout.Handle != 0) { vk.DestroyDescriptorSetLayout(device, _prefilterDsLayout, null); _prefilterDsLayout = default; }
            if (_downsampleDsLayout.Handle != 0) { vk.DestroyDescriptorSetLayout(device, _downsampleDsLayout, null); _downsampleDsLayout = default; }
            if (_upsampleDsLayout.Handle != 0) { vk.DestroyDescriptorSetLayout(device, _upsampleDsLayout, null); _upsampleDsLayout = default; }
            if (_streakPrefilterDsLayout.Handle != 0) { vk.DestroyDescriptorSetLayout(device, _streakPrefilterDsLayout, null); _streakPrefilterDsLayout = default; }
            if (_streakDownDsLayout.Handle != 0) { vk.DestroyDescriptorSetLayout(device, _streakDownDsLayout, null); _streakDownDsLayout = default; }
            if (_streakUpDsLayout.Handle != 0) { vk.DestroyDescriptorSetLayout(device, _streakUpDsLayout, null); _streakUpDsLayout = default; }
            if (_compositeDsLayout.Handle != 0) { vk.DestroyDescriptorSetLayout(device, _compositeDsLayout, null); _compositeDsLayout = default; }
            if (_sampler.Handle != 0) { vk.DestroySampler(device, _sampler, null); _sampler = default; }
            _prefilterSets[0] = _prefilterSets[1] = default;
            _streakPrefilterSets[0] = _streakPrefilterSets[1] = default;
            _compositeSets[0] = _compositeSets[1] = default;
            for (int f = 0; f < 2; f++)
            {
                for (int i = 0; i < LEVELS; i++)
                {
                    _downsampleSets[f, i] = default;
                    _upsampleSets[f, i] = default;
                }
                for (int i = 0; i < STREAK_MAX; i++)
                {
                    _streakDownSets[f, i] = default;
                    _streakUpSets[f, i] = default;
                }
            }
        }

        public override unsafe void Dispose()
        {
            base.Dispose();
            _thresholdShader?.Dispose();
            _kawaseDownShader?.Dispose();
            _kawaseUpShader?.Dispose();
            _compositeShader?.Dispose();

            if (_pyramidDown != null) foreach (var rt in _pyramidDown) rt?.Dispose();
            if (_pyramidUp != null) foreach (var rt in _pyramidUp) rt?.Dispose();

            if (VulkanRTManager.Current != null)
            {
                DestroyMipImages(VulkanRTManager.Current);
                DestroyVulkanPipelines(VulkanRTManager.Current);
            }
        }
    }
}
