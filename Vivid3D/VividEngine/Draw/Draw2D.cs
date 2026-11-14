using Silk.NET.Vulkan;
using OpenTK.Mathematics;
using System;
using System.Collections.Generic;
using System.IO;
using Vivid3D.Vulkan;
using System.Runtime.InteropServices;
using Vivid3D.Graphics.Vulkan;
using GraphicsHal = Vivid3D.Graphics.Graphics;

namespace Vivid3D.Draw
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Draw2DVertex
    {
        public Vector4 Position;
        public Vector2 TexCoord;
        public Vector4 Color;
        /// <summary>Slot in the shared bindless texture array (Vulkan 2D).</summary>
        public uint TexIndex;
        /// <summary>Size of the rounded quad this vertex belongs to (used when ShapeRadius &gt;= 0).</summary>
        public Vector2 ShapeSize;
        /// <summary>Corner radius of a rounded fill; negative = plain quad (no corner cut).</summary>
        public float ShapeRadius;
        /// <summary>Border colour of a rounded outline (used when BorderWidth &gt; 0).</summary>
        public Vector4 BorderColor;
        /// <summary>Border width of a rounded outline; 0 = fill only.</summary>
        public float BorderWidth;
    }

    /// <summary>Pre-bindless 40-byte 2D vertex (GameVideo keeps its own fixed-stride buffer).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Draw2DVertexLegacy
    {
        public Vector4 Position;
        public Vector2 TexCoord;
        public Vector4 Color;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct GlyphQuad
    {
        public float X;
        public float Y;
        public float W;
        public float H;
        public float U0;
        public float V0;
        public float U1;
        public float V1;
        public Vector4 Color;
    }

    /// <summary>One screen-space line for <see cref="Draw2D.DrawLinesBatched"/> (single GPU batch).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Draw2DLineSeg
    {
        public float AX;
        public float AY;
        public float BX;
        public float BY;

        public Draw2DLineSeg(Vector2 a, Vector2 b)
        {
            AX = a.X; AY = a.Y; BX = b.X; BY = b.Y;
        }

        public Draw2DLineSeg(float ax, float ay, float bx, float by)
        {
            AX = ax; AY = ay; BX = bx; BY = by;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PushConstantsBlur
    {
        public Vector2 Resolution;
        public float Radius;
        public float Amount;
        public Vector2 QuadSize;
        public float CornerRadius;
        public float Pad;
        public Vector2 UvMin;
        public Vector2 UvMax;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PushConstantsGlitch
    {
        public Vector2 Resolution;
        public float Intensity;
        public float Time;
        public float RgbSplit;
        public float BandCount;
        public float BlockPx;
        public float Decode;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PushConstantsRoundedRect
    {
        public Vector2 Size;
        public float Radius;
        public float Thickness;
        public Vector4 BorderColor;
        public float BlurRadius;
        public float GlassBrightness;
    }

    public unsafe class Draw2D : IDisposable
    {
        private readonly Vivid3D.Graphics.GraphicsAPI _api;
        private readonly Vivid3D.Graphics.CommandBuffer[] _halCmdBuffers;
        /// <summary>Per-slot CPU fences so Begin never resets a still-pending OneTimeSubmit CB.</summary>
        private readonly Vivid3D.Graphics.Fence[] _slotFences;
        private int _activeSlot = -1;
        private const ulong SlotFenceTimeoutNs = 2_000_000_000UL;
        /// <summary>
        /// One host-visible VBO per in-flight frame. A single shared upload buffer races with
        /// buffered frames on DX12 (GPU still reading late draws while the next frame overwrites
        /// from offset 0), which shows up as flicker on controls recorded after a heavy batch.
        /// </summary>
        private readonly Vivid3D.Graphics.GPUBuffer[] _halVbos;
        private readonly Vivid3D.Graphics.Texture _halWhite;
        private Vivid3D.Graphics.PipelineState _halPipelineDefault;
        private Vivid3D.Graphics.PipelineState? _halPipelineBlur;
        private Vivid3D.Graphics.PipelineState? _halPipelineRounded;
        private Vivid3D.Graphics.PipelineState? _halPipelineGlitch;
        private Vivid3D.Graphics.PipelineState? _halPipelineDefaultMsaa;
        private Vivid3D.Graphics.PipelineState? _halPipelineBlurMsaa;
        private Vivid3D.Graphics.PipelineState? _halPipelineRoundedMsaa;
        private Vivid3D.Graphics.PipelineState? _halPipelineGlitchMsaa;
        private Vivid3D.Graphics.PipelineState? _halPipelinePremul;
        private Vivid3D.Graphics.PipelineState? _halPipelineOpaque;
        private Vivid3D.Graphics.PipelineState? _halPipelineOpaqueMsaa;
        private int _opaqueMsaaPipelineSamples;
        private int _guiMsaaSamples = 1;
        private int _guiMsaaPipelineSamples;
        private bool _guiMsaaActive;
        private ImageView? _guiMsaaSavedOffscreenView;
        private Extent2D _guiMsaaSavedOffscreenExtent;
        private Vivid3D.Graphics.ColorTargetInfo? _guiMsaaSavedHalTarget;
        private bool _guiMsaaSubTargetActive;
        private ImageView? _guiMsaaSubSavedView;
        private Extent2D _guiMsaaSubSavedExtent;
        private int _guiMsaaSubSavedSamples;
        private bool? _guiMsaaNextClearOverride;
        private Matrix4 _projection;

        private readonly Draw2DState _state;
        private Draw2DCommandWriter _cmdWriter;
        private readonly Dictionary<ulong, Vivid3D.Graphics.Texture> _textureCache = new();
        private Matrix4 _queryTransform = Matrix4.Identity;
        private readonly Stack<Matrix4> _queryTransformStack = new();
        private const int MaxQuads = Draw2DState.MaxQuads;
        private const int MaxVertices = Draw2DState.MaxVertices;
        private const int PipelineDefault = 0;
        private const int PipelineBlur = 1;
        private const int PipelineRounded = 2;
        private const int PipelineGlitch = 3;
        private const int PipelinePremul = 4;
        private bool _isRecording = false;

        private Vivid3D.Graphics.PipelineState? _currentPipeline;
        private Vivid3D.Graphics.Texture? _currentTexture = null;
        private bool _isInsideRenderPass = false;
        private VulkanCommandBuffer? _externalCommandBuffer = null;
        private Vivid3D.Graphics.CommandBuffer? _externalHalCommandBuffer;
        private readonly VulkanSwapchain? _swapchain;
        private ImageView? _offscreenColorView;
        private Extent2D _offscreenExtent;
        private Vivid3D.Graphics.ColorTargetInfo? _offscreenHalTarget;
        private int CurrentSlotIndex => (int)(_api.CurrentFrameIndex % (uint)_halCmdBuffers.Length);

        private Vivid3D.Graphics.CommandBuffer CurrentHalCommandBuffer =>
            _externalHalCommandBuffer ?? _halCmdBuffers[CurrentSlotIndex];
        private Vivid3D.Graphics.GPUBuffer CurrentHalVbo =>
            _halVbos[(int)(_api.CurrentFrameIndex % (uint)_halVbos.Length)];
        private VulkanCommandBuffer CurrentCommandBuffer =>
            ((CommandBufferVK)CurrentHalCommandBuffer).Inner;

        public static Draw2D? Current { get; private set; }

        private static readonly List<Draw2D> _liveInstances = new();

        /// <summary>
        /// Wait until every live Draw2D slot fence is signaled so it is safe to DestroyImageView
        /// resources that may still be referenced by UI descriptor sets (e.g. SceneView UiStable).
        /// </summary>
        public static void WaitAllSlotsIdle()
        {
            Draw2D[] snapshot;
            lock (_liveInstances)
                snapshot = _liveInstances.ToArray();

            for (int i = 0; i < snapshot.Length; i++)
            {
                try { snapshot[i].WaitSlotsIdle(); }
                catch { /* disposed mid-wait */ }
            }
        }

        private void WaitSlotsIdle()
        {
            for (int i = 0; i < _slotFences.Length; i++)
            {
                // Active recording slot has a reset fence that only signals on End/Submit â€”
                // waiting it here would deadlock the ContinueWith that rebuilds UiStable.
                if (_isRecording && i == _activeSlot)
                    continue;
                _api.WaitFence(_slotFences[i], SlotFenceTimeoutNs);
            }
        }

        /// <summary>
        /// When set (standalone Game present path), <see cref="End"/> uses this as the submit
        /// signal if the caller did not pass one â€” so Present can wait on menu/logo/video UI.
        /// </summary>
        private static Silk.NET.Vulkan.Semaphore _defaultEndSignal;
        private static bool _defaultEndSignalUsed;

        public static void SetDefaultEndSignal(Silk.NET.Vulkan.Semaphore signal)
        {
            _defaultEndSignal = signal;
            _defaultEndSignalUsed = false;
        }

        public static bool TakeDefaultEndSignalUsed()
        {
            bool used = _defaultEndSignalUsed;
            _defaultEndSignalUsed = false;
            return used;
        }
        public VulkanCommandBuffer ActiveCommandBuffer => ((CommandBufferVK)CurrentHalCommandBuffer).Inner;
        public Matrix4 Projection => _projection;
        /// <summary>Active UI transform stack (screen-space). Immediate; matches Flush after pending PushTransform cmds run.</summary>
        public Matrix4 CurrentTransform => _queryTransform;

        /// <summary>Current scissor in screen pixels after pending PushScissor commands have been flushed.</summary>
        public void GetCurrentScissor(out int x, out int y, out int width, out int height)
        {
            if (_state.HasScissor)
            {
                Span<float> s = stackalloc float[4];
                _state.GetScissor(s);
                x = (int)s[0];
                y = (int)s[1];
                width = (int)Math.Max(0, s[2]);
                height = (int)Math.Max(0, s[3]);
            }
            else
            {
                x = 0;
                y = 0;
                width = ScreenWidth;
                height = ScreenHeight;
            }
        }
        public VulkanTexture WhiteTexture =>
            _halWhite is TextureVK tvk
                ? tvk.Inner
                : throw new NotSupportedException("WhiteTexture Vulkan interop requires the Vulkan backend.");
        public Vivid3D.Graphics.Texture HalWhiteTexture => _halWhite;

        /// <summary>Stable white-texture id for Draw2D batches (Vulkan image handle or DX12 resource pointer).</summary>
        private ulong WhiteTextureId =>
            _api.Backend == Vivid3D.Graphics.GraphicsBackend.DX12
                ? (ulong)_halWhite.NativeHandle
                : TextureHandleId(WhiteTexture);

        public void ForceStateReset()
        {
            _stateReset = true;
            if (_isRecording)
                CurrentHalCommandBuffer.InvalidateGraphicsBindings();
        }

        /// <summary>Increments on every <see cref="Begin"/>; used to dedupe once-per-frame overlays.</summary>
        public int BeginSerial { get; private set; }

        // State Tracking for Redundant Command Elimination
        private Vivid3D.Graphics.Viewport _lastViewport;
        private Vivid3D.Graphics.ScissorRect _lastScissor;
        private ulong _lastPipeline;
        private ulong _lastLayout;
        private ulong _lastDescriptorSet;
        private Matrix4 _lastProjection;
        private bool _stateReset = true;
        private float _lastContentHdr = -1f;
        private float _lastHdrPaperWhite = -1f;
        private float _lastHdrUiBrightness = -1f;
        private int _lastHdrOutputMode = -1;

        private float _perspectiveDepth = 1000.0f;
        public float PerspectiveDepth
        {
            get => _perspectiveDepth;
            set => _perspectiveDepth = value > 0 ? value : 1000.0f;
        }

        private int _screenWidth;
        private int _screenHeight;
        private int _currentWidth;
        private int _currentHeight;

        public int ScreenWidth => _screenWidth;
        public int ScreenHeight => _screenHeight;
        public int CurrentWidth => _currentWidth;
        public int CurrentHeight => _currentHeight;
        public bool IsRecording => _isRecording;
        public bool GuiMsaaActive => _guiMsaaActive;
        /// <summary>Active GUI MSAA sample count (1 when not in a GUI MSAA scope).</summary>
        public int GuiMsaaSampleCount => Math.Max(1, _guiMsaaSamples);
        public Vivid3D.Graphics.CommandBuffer ActiveHalCommandBuffer => CurrentHalCommandBuffer;

        /// <summary>Swapchain / current UI color format (used when allocating GUI MSAA targets).</summary>
        public Format CurrentColorFormat
        {
            get
            {
                if (_swapchain != null)
                    return _swapchain.ImageFormat;
                if (_api.Backend == Vivid3D.Graphics.GraphicsBackend.Vulkan
                    && VulkanEngine.Swapchain != null)
                    return VulkanEngine.Swapchain.ImageFormat;
                return Format.B8G8R8A8Unorm;
            }
        }

        public Draw2D(int width, int height) : this(width, height, null)
        {
        }

        public Draw2D(int width, int height, VulkanSwapchain? swapchain)
        {
            if (!GraphicsHal.IsInitialized)
                throw new InvalidOperationException("Vivid3D.Graphics.Graphics must be initialized before creating Draw2D.");

            _api = GraphicsHal.API;
            if (_api.Backend == Vivid3D.Graphics.GraphicsBackend.Vulkan)
                _swapchain = swapchain ?? VulkanEngine.Swapchain;
            else
                _swapchain = swapchain;

            uint frames = Math.Max(1u, _api.MaxFramesInFlight);
            _halCmdBuffers = new Vivid3D.Graphics.CommandBuffer[frames];
            _slotFences = new Vivid3D.Graphics.Fence[frames];
            _halVbos = new Vivid3D.Graphics.GPUBuffer[frames];
            for (int i = 0; i < _halCmdBuffers.Length; i++)
            {
                _halCmdBuffers[i] = _api.CreateCommandBuffer();
                _slotFences[i] = _api.CreateFence(new Vivid3D.Graphics.FenceDesc { Signaled = true });
            }

            ulong vboBytes = (ulong)(MaxVertices * sizeof(Draw2DVertex));
            for (int i = 0; i < _halVbos.Length; i++)
            {
                _halVbos[i] = _api.CreateBuffer(vboBytes,
                    Vivid3D.Graphics.GPUBufferUsage.Vertex, Vivid3D.Graphics.GPUMemoryUsage.HostVisible);
                if (_halVbos[i].MappedData == null)
                    throw new InvalidOperationException("Draw2D requires a host-visible vertex buffer mapping.");
            }

            _halWhite = _api.CreateTexture2D(1, 1);
            // Register white first so it owns bindless slot 0 (the fallback for every unresolved texture).
            if (_api is Vivid3D.Graphics.Vulkan.GraphicsAPIVK whiteApi && _halWhite is Vivid3D.Graphics.Vulkan.TextureVK whiteVk && whiteVk.VkTexture != null)
                whiteApi.Bindless.GetOrAddSlot(whiteVk.VkTexture);
            _halWhite.UploadRGBA8(new byte[] { 255, 255, 255, 255 });
            _halPipelineDefault = _api.Create2DPipeline(Vivid3D.Graphics.PipelineKind2D.Default);
            try
            {
                _halPipelineBlur = _api.Create2DPipeline(Vivid3D.Graphics.PipelineKind2D.Blur);
                _halPipelineRounded = _api.Create2DPipeline(Vivid3D.Graphics.PipelineKind2D.RoundedRect);
                _halPipelineGlitch = _api.Create2DPipeline(Vivid3D.Graphics.PipelineKind2D.Glitch);
            }
            catch (Exception ex) { Console.WriteLine($"Warning: Could not load shaders: {ex.Message}"); }

            _state = new Draw2DState(width, height);
            _state.SlotForTexture = ResolveBindlessSlot;
            _state.CrossTextureBatching = _api is Vivid3D.Graphics.Vulkan.GraphicsAPIVK;
            RustDebug.StartSession("Draw2D ctor");
            RustDebug.LogDraw2D(
                $"Create ok (managed) size={width}x{height} vboBytes={CurrentHalVbo.SizeBytes} frames={_halVbos.Length} mapped=0x{(IntPtr)CurrentHalVbo.MappedData:X} backend={_api.Backend}");

            Resize(width, height);
            lock (_liveInstances)
                _liveInstances.Add(this);
        }

        private static bool IsHdrPresentTexture(Vivid3D.Graphics.Texture texture)
        {
            var fmt = texture.Format;
            return fmt is Vivid3D.Graphics.GPUFormat.R16G16B16A16Sfloat
                or Vivid3D.Graphics.GPUFormat.A2B10G10R10UnormPack32;
        }

        private static void CopyMatrix(Matrix4 m, Span<float> dst)
        {
            dst[0] = m.M11; dst[1] = m.M12; dst[2] = m.M13; dst[3] = m.M14;
            dst[4] = m.M21; dst[5] = m.M22; dst[6] = m.M23; dst[7] = m.M24;
            dst[8] = m.M31; dst[9] = m.M32; dst[10] = m.M33; dst[11] = m.M34;
            dst[12] = m.M41; dst[13] = m.M42; dst[14] = m.M43; dst[15] = m.M44;
        }   

        private static Matrix4 MatrixFromSpan(ReadOnlySpan<float> src)
        {
            return new Matrix4(
                src[0], src[1], src[2], src[3],
                src[4], src[5], src[6], src[7],
                src[8], src[9], src[10], src[11],
                src[12], src[13], src[14], src[15]);
        }

        private void SyncProjectionFromState()
        {
            Span<float> projection = stackalloc float[16];
            _state.GetProjection(projection);
            _projection = MatrixFromSpan(projection);
            if (_api.Backend == Vivid3D.Graphics.GraphicsBackend.DX12)
            {
                // Ortho maps UI Y+ down into Vulkan NDC (Y+ down). D3D12 NDC is Y+ up.
                _projection = _projection * Matrix4.CreateScale(1f, -1f, 1f);
            }
        }

        private void SyncRenderStateFromCpu()
        {
            _state.GetRenderSize(out _currentWidth, out _currentHeight);
            SyncProjectionFromState();
        }

        private int _flushCount;
#if RUST_DEBUG
        private int _debugFlushCount;
        private int _debugFrameVertexFlushed;
#endif
        /// <summary>Draw batches flushed in the most recently ended frame.</summary>
        public static int LastFrameFlushCount { get; private set; }
        /// <summary>Distinct textures bound in the most recently ended frame.</summary>
        public static int LastFrameUniqueTextures { get; private set; }

        private int PipelineToId(Vivid3D.Graphics.PipelineState pipeline)
        {
            if (pipeline == _halPipelineBlur || pipeline == _halPipelineBlurMsaa)
                return PipelineBlur;
            if (pipeline == _halPipelineRounded || pipeline == _halPipelineRoundedMsaa)
                return PipelineRounded;
            if (pipeline == _halPipelineGlitch || pipeline == _halPipelineGlitchMsaa)
                return PipelineGlitch;
            if (pipeline == _halPipelinePremul)
                return PipelinePremul;
            return PipelineDefault;
        }

        private static ulong TextureHandleId(VulkanTexture texture) => (ulong)texture.Handle.Handle;

        private void TrackTexture(ulong textureId, Vivid3D.Graphics.Texture texture)
        {
            _textureCache[textureId] = texture;
        }

        private Vivid3D.Graphics.PipelineState PipelineFromId(int pipelineId)
        {
            if (pipelineId == PipelinePremul && _halPipelinePremul != null)
                return _halPipelinePremul;

            if (_guiMsaaSamples > 1)
            {
                if (pipelineId == PipelineBlur && _halPipelineBlurMsaa != null)
                    return _halPipelineBlurMsaa;
                if (pipelineId == PipelineRounded && _halPipelineRoundedMsaa != null)
                    return _halPipelineRoundedMsaa;
                if (pipelineId == PipelineGlitch && _halPipelineGlitchMsaa != null)
                    return _halPipelineGlitchMsaa;
                return _halPipelineDefaultMsaa ?? _halPipelineDefault;
            }

            if (pipelineId == PipelineBlur && _halPipelineBlur != null)
                return _halPipelineBlur;
            if (pipelineId == PipelineRounded && _halPipelineRounded != null)
                return _halPipelineRounded;
            if (pipelineId == PipelineGlitch && _halPipelineGlitch != null)
                return _halPipelineGlitch;
            return _halPipelineDefault;
        }

        private Vivid3D.Graphics.PipelineState PipelineFromLegacy(VulkanPipeline pipeline)
        {
            if (_halPipelineBlur is PipelineStateVK blur && ReferenceEquals(pipeline, blur.Inner))
                return blur;
            if (_halPipelineRounded is PipelineStateVK rounded && ReferenceEquals(pipeline, rounded.Inner))
                return rounded;
            if (_halPipelineGlitch is PipelineStateVK glitch && ReferenceEquals(pipeline, glitch.Inner))
                return glitch;
            if (_halPipelineBlurMsaa is PipelineStateVK blurM && ReferenceEquals(pipeline, blurM.Inner))
                return blurM;
            if (_halPipelineRoundedMsaa is PipelineStateVK roundedM && ReferenceEquals(pipeline, roundedM.Inner))
                return roundedM;
            if (_halPipelineGlitchMsaa is PipelineStateVK glitchM && ReferenceEquals(pipeline, glitchM.Inner))
                return glitchM;
            if (_halPipelineDefaultMsaa is PipelineStateVK defM && ReferenceEquals(pipeline, defM.Inner))
                return defM;
            return _halPipelineDefault;
        }

        private void EnsureGuiMsaaPipelines(int samples)
        {
            if (samples <= 1)
                return;
            if (_guiMsaaPipelineSamples == samples && _halPipelineDefaultMsaa != null)
                return;

            DisposeGuiMsaaPipelines();
            _halPipelineDefaultMsaa = _api.Create2DPipeline(Vivid3D.Graphics.PipelineKind2D.Default, samples);
            try
            {
                _halPipelineBlurMsaa = _api.Create2DPipeline(Vivid3D.Graphics.PipelineKind2D.Blur, samples);
                _halPipelineRoundedMsaa = _api.Create2DPipeline(Vivid3D.Graphics.PipelineKind2D.RoundedRect, samples);
                _halPipelineGlitchMsaa = _api.Create2DPipeline(Vivid3D.Graphics.PipelineKind2D.Glitch, samples);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Draw2D] GUI MSAA optional pipelines unavailable: {ex.Message}");
            }
            _guiMsaaPipelineSamples = samples;
        }

        private void DisposeGuiMsaaPipelines()
        {
            try { _halPipelineDefaultMsaa?.Dispose(); } catch { }
            try { _halPipelineBlurMsaa?.Dispose(); } catch { }
            try { _halPipelineRoundedMsaa?.Dispose(); } catch { }
            try { _halPipelineGlitchMsaa?.Dispose(); } catch { }
            _halPipelineDefaultMsaa = null;
            _halPipelineBlurMsaa = null;
            _halPipelineRoundedMsaa = null;
            _halPipelineGlitchMsaa = null;
            _guiMsaaPipelineSamples = 0;
        }

        /// <summary>
        /// Redirect subsequent Draw2D batches to an MSAA color view (same logical size / projection).
        /// Vulkan GUI MSAA only â€” caller owns resolve + composite.
        /// </summary>
        public bool BeginGuiMsaaTarget(ImageView msaaView, uint width, uint height, int samples)
        {
            if (!_isRecording || samples <= 1 || msaaView.Handle == 0)
                return false;
            if (_api.Backend != Vivid3D.Graphics.GraphicsBackend.Vulkan)
                return false;
            if (_guiMsaaActive)
                return true;

            Flush();
            EnsureOutsideRenderPass();
            EnsureGuiMsaaPipelines(samples);

            _guiMsaaSavedOffscreenView = _offscreenColorView;
            _guiMsaaSavedOffscreenExtent = _offscreenExtent;
            _guiMsaaSavedHalTarget = _offscreenHalTarget;

            _offscreenColorView = msaaView;
            _offscreenExtent = new Extent2D(width, height);
            _offscreenHalTarget = null;
            _guiMsaaSamples = samples;
            _guiMsaaActive = true;
            _currentPipeline = _halPipelineDefaultMsaa ?? _halPipelineDefault;
            RecordSetPipeline(_currentPipeline);
            _stateReset = true;
            return true;
        }

        /// <summary>Restore the pre-MSAA Draw2D color target and 1Ã— pipelines.</summary>
        public void EndGuiMsaaTarget()
        {
            if (!_guiMsaaActive)
                return;

            Flush();
            EnsureOutsideRenderPass();
            if (_guiMsaaSubTargetActive)
                EndGuiMsaaSubTarget();

            _offscreenColorView = _guiMsaaSavedOffscreenView;
            _offscreenExtent = _guiMsaaSavedOffscreenExtent;
            _offscreenHalTarget = _guiMsaaSavedHalTarget;
            _guiMsaaSavedOffscreenView = null;
            _guiMsaaSavedHalTarget = null;
            _guiMsaaSamples = 1;
            _guiMsaaActive = false;
            _guiMsaaNextClearOverride = null;
            _currentPipeline = _halPipelineDefault;
            RecordSetPipeline(_halPipelineDefault);
            _stateReset = true;
        }

        /// <summary>
        /// Temporarily retarget the active GUI MSAA scope to another view (e.g. 1Ã— resolve for GameVideo).
        /// </summary>
        public void BeginGuiMsaaSubTarget(ImageView view, uint width, uint height, int sampleCount)
        {
            if (!_guiMsaaActive || view.Handle == 0)
                return;
            Flush();
            EnsureOutsideRenderPass();
            _guiMsaaSubSavedView = _offscreenColorView;
            _guiMsaaSubSavedExtent = _offscreenExtent;
            _guiMsaaSubSavedSamples = _guiMsaaSamples;
            _offscreenColorView = view;
            _offscreenExtent = new Extent2D(width, height);
            _guiMsaaSamples = Math.Max(1, sampleCount);
            _guiMsaaSubTargetActive = true;
            _stateReset = true;
        }

        public void EndGuiMsaaSubTarget()
        {
            if (!_guiMsaaSubTargetActive)
                return;
            Flush();
            EnsureOutsideRenderPass();
            _offscreenColorView = _guiMsaaSubSavedView;
            _offscreenExtent = _guiMsaaSubSavedExtent;
            _guiMsaaSamples = _guiMsaaSubSavedSamples;
            _guiMsaaSubSavedView = null;
            _guiMsaaSubTargetActive = false;
            if (_guiMsaaSamples > 1)
            {
                EnsureGuiMsaaPipelines(_guiMsaaSamples);
                _currentPipeline = _halPipelineDefaultMsaa ?? _halPipelineDefault;
                RecordSetPipeline(_currentPipeline);
            }
            _stateReset = true;
        }

        /// <summary>Override clear-on-enter for the next <see cref="EnsureInsideRenderPass"/>.</summary>
        public void EnsureInsideRenderPass(bool clear)
        {
            _guiMsaaNextClearOverride = clear;
            EnsureInsideRenderPass();
        }

        /// <summary>
        /// Blit a resolved GUI target that was already alpha-blended offscreen
        /// (One / OneMinusSrcAlpha â€” avoids double-multiplying alpha).
        /// </summary>
        public void DrawPremultipliedRect(Vector2 position, Vector2 size, Tex2D texture)
        {
            if (texture == null)
                return;
            EnsurePremulPipeline();
            if (_halPipelinePremul == null)
            {
                DrawRect(position, size, Vector4.One, texture, BlendMode.Alpha);
                return;
            }
            RecordDrawWithPipeline(
                () => DrawRect(position, size, Vector4.One, texture, BlendMode.Alpha),
                _halPipelinePremul);
        }

        /// <summary>
        /// Replace destination RGB with <paramref name="texture"/> (One/Zero). Used to seed GUI MSAA
        /// from a swapchain copy whose alpha may be 0 â€” <see cref="BlendMode.Solid"/> still SrcAlpha-blends.
        /// </summary>
        public void DrawOpaqueReplaceRect(Vector2 position, Vector2 size, Tex2D texture)
        {
            if (texture == null)
                return;
            var pipe = EnsureOpaqueReplacePipeline(_guiMsaaActive ? _guiMsaaSamples : 1);
            if (pipe == null)
            {
                DrawRect(position, size, Vector4.One, texture, BlendMode.Solid);
                return;
            }
            RecordDrawWithPipeline(
                () => DrawRect(position, size, Vector4.One, texture, BlendMode.Solid),
                pipe);
        }

        private void EnsurePremulPipeline()
        {
            if (_halPipelinePremul != null || _api.Backend != Vivid3D.Graphics.GraphicsBackend.Vulkan)
                return;
            try
            {
                _halPipelinePremul = _api.Create2DPipeline(
                    Vivid3D.Graphics.PipelineKind2D.Default, sampleCount: 1, premultipliedAlpha: true);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Draw2D] Premultiplied GUI composite pipeline unavailable: {ex.Message}");
            }
        }

        private Vivid3D.Graphics.PipelineState? EnsureOpaqueReplacePipeline(int sampleCount)
        {
            if (_api.Backend != Vivid3D.Graphics.GraphicsBackend.Vulkan)
                return null;
            int samples = Math.Max(1, sampleCount);
            try
            {
                if (samples <= 1)
                {
                    _halPipelineOpaque ??= _api.Create2DPipeline(
                        Vivid3D.Graphics.PipelineKind2D.Default, 1, premultipliedAlpha: false, opaqueReplace: true);
                    return _halPipelineOpaque;
                }

                if (_halPipelineOpaqueMsaa == null || _opaqueMsaaPipelineSamples != samples)
                {
                    try { _halPipelineOpaqueMsaa?.Dispose(); } catch { /* ignore */ }
                    _halPipelineOpaqueMsaa = _api.Create2DPipeline(
                        Vivid3D.Graphics.PipelineKind2D.Default, samples, premultipliedAlpha: false, opaqueReplace: true);
                    _opaqueMsaaPipelineSamples = samples;
                }
                return _halPipelineOpaqueMsaa;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Draw2D] Opaque replace pipeline unavailable: {ex.Message}");
                return null;
            }
        }

        private void SyncFlushBindingsFromState()
        {
            ulong textureId = _state.CurrentTextureId;
            if (!_textureCache.TryGetValue(textureId, out var texture))
            {
                if (textureId == WhiteTextureId)
                    texture = _halWhite;
                else if (textureId != 0)
                {
                    Console.WriteLine($"[Draw2D] Texture handle 0x{textureId:X} not tracked this frame â€” using white fallback.");
                    texture = _halWhite;
                }
            }

            if (texture != null)
                _currentTexture = texture;

            _currentPipeline = PipelineFromId(_state.PipelineId);
        }

        private void ExecutePendingCommands()
        {
            while (_state.ExecuteCommands() != 0)
            {
                SyncFlushBindingsFromState();
                GpuFlushOnly();
            }
            SyncFlushBindingsFromState();
        }

        private void RecordSetPipeline(Vivid3D.Graphics.PipelineState pipeline)
        {
            _cmdWriter.SetPipeline(PipelineToId(pipeline));
            _currentPipeline = pipeline;
            _stateReset = true;
        }

        private void RecordDrawWithPipeline(Action recordDraw, Vivid3D.Graphics.PipelineState pipeline)
        {
            var previous = _currentPipeline ?? _halPipelineDefault;
            RecordSetPipeline(pipeline);
            recordDraw();
            RecordSetPipeline(previous);
        }

        /// <summary>Bindless slot for a texture drawn by Draw2DState. Slot 0 is the white texture (fallback).</summary>
        private uint ResolveBindlessSlot(ulong textureId)
        {
            if (_api is not Vivid3D.Graphics.Vulkan.GraphicsAPIVK vkApi)
                return 0;
            if (textureId == 0)
                textureId = WhiteTextureId;
            _textureCache.TryGetValue(textureId, out var cached);
            if ((cached ?? _halWhite) is not Vivid3D.Graphics.Vulkan.TextureVK vk || vk.VkTexture == null)
                return 0;
            return vkApi.Bindless.GetOrAddSlot(vk.VkTexture);
        }

        private ulong ResolveTextureId(Tex2D? tex, out VulkanTexture? vulkanTex)
        {
            if (_api.Backend == Vivid3D.Graphics.GraphicsBackend.DX12)
            {
                vulkanTex = null;
                tex?.PrepareHalTexture(_api);
                var halTex = tex?.HalTexture ?? _halWhite;
                ulong textureId = (ulong)halTex.NativeHandle;
                if (!_textureCache.ContainsKey(textureId))
                    TrackTexture(textureId, halTex);
                return textureId;
            }

            tex?.PrepareVulkanTexture();
            vulkanTex = tex?.VulkanTexture ?? WhiteTexture;
            ulong vkId = TextureHandleId(vulkanTex);
            if (!_textureCache.ContainsKey(vkId))
            {
                var vkApi = GraphicsAPIVK.TryGet(_api)
                    ?? throw new NotSupportedException("Legacy Draw2D texture interop currently requires the Vulkan HAL.");
                TrackTexture(vkId, tex?.VulkanTexture != null
                    ? TextureVK.WrapExisting(vkApi, vulkanTex)
                    : _halWhite);
            }
            return vkId;
        }

        public void Resize(int width, int height)
        {
            _screenWidth = width;
            _screenHeight = height;
            _state.Resize(width, height);
            SyncRenderStateFromCpu();
            _stateReset = true;
        }

        public void PushRenderTarget(RenderTarget2D target)
        {
            Flush();
            EnsureOutsideRenderPass();
            _state.PushRenderTarget(target.Width, target.Height);
            SyncRenderStateFromCpu();
            _stateReset = true;
        }

        public void PopRenderTarget()
        {
            Flush();
            EnsureOutsideRenderPass();
            _state.PopRenderTarget();
            SyncRenderStateFromCpu();
            _stateReset = true;
        }

        private readonly Stack<Vivid3D.Graphics.ColorTargetInfo?> _uiColorTargetStack = new();
        private Tex2D? _activeUiColorTex;
        private Vivid3D.Graphics.ResourceState _activeUiColorState;

        /// <summary>
        /// Redirect subsequent Draw2D draws into <paramref name="tex"/> (must be a color-target via
        /// <see cref="Tex2D.EnsureGpuColorTarget"/>). Pair with <see cref="PopUiColorTarget"/>.
        /// </summary>
        public bool TryPushUiColorTarget(Tex2D tex)
        {
            if (tex == null) return false;
            if (_api.Backend != Vivid3D.Graphics.GraphicsBackend.Vulkan)
                return false;
            if (tex.VulkanTexture == null || tex.VulkanTexture.ImageView.Handle == 0)
                return false;

            Flush();
            EnsureOutsideRenderPass();

            var vk = tex.VulkanTexture;
            var before = _activeUiColorTex == tex
                ? _activeUiColorState
                : Vivid3D.Graphics.ResourceState.Undefined;
            CurrentHalCommandBuffer.TransitionImage(
                (nint)(long)vk.Handle.Handle,
                before,
                Vivid3D.Graphics.ResourceState.ColorAttachment);
            vk.CachedLayout = Silk.NET.Vulkan.ImageLayout.ColorAttachmentOptimal;

            _uiColorTargetStack.Push(_offscreenHalTarget);
            _offscreenHalTarget = new Vivid3D.Graphics.ColorTargetInfo
            {
                ViewHandle = (nint)(long)vk.ImageView.Handle,
                Width = (uint)Math.Max(1, tex.Width),
                Height = (uint)Math.Max(1, tex.Height)
            };
            _state.PushRenderTarget(tex.Width, tex.Height);
            SyncRenderStateFromCpu();
            _stateReset = true;
            _activeUiColorTex = tex;
            _activeUiColorState = Vivid3D.Graphics.ResourceState.ColorAttachment;
            return true;
        }

        /// <summary>End a <see cref="TryPushUiColorTarget"/> pass and leave the texture in shader-read layout.</summary>
        public void PopUiColorTarget()
        {
            Flush();
            EnsureOutsideRenderPass();

            if (_activeUiColorTex?.VulkanTexture != null)
            {
                var vk = _activeUiColorTex.VulkanTexture;
                CurrentHalCommandBuffer.TransitionImage(
                    (nint)(long)vk.Handle.Handle,
                    Vivid3D.Graphics.ResourceState.ColorAttachment,
                    Vivid3D.Graphics.ResourceState.ShaderRead);
                vk.CachedLayout = Silk.NET.Vulkan.ImageLayout.ShaderReadOnlyOptimal;
                vk.PreferredLayout = Silk.NET.Vulkan.ImageLayout.ShaderReadOnlyOptimal;
            }

            _offscreenHalTarget = _uiColorTargetStack.Count > 0 ? _uiColorTargetStack.Pop() : null;
            _state.PopRenderTarget();
            SyncRenderStateFromCpu();
            _stateReset = true;
            _activeUiColorTex = null;
            _activeUiColorState = Vivid3D.Graphics.ResourceState.Undefined;
        }

        /// <summary>
        /// Blit <paramref name="src"/> into <paramref name="dst"/> at <paramref name="width"/>Ã—<paramref name="height"/>
        /// (bilinear when downsampling). Ignores the current UI transform so it works mid-hierarchy.
        /// </summary>
        public bool TryDownsampleUiTexture(Tex2D src, Tex2D dst, int width, int height)
            => TryDownsampleUiTexture(src, dst, width, height, Vector2.Zero, Vector2.One);

        public bool TryDownsampleUiTexture(Tex2D src, Tex2D dst, int width, int height, Vector2 uvMin, Vector2 uvMax)
        {
            if (src?.VulkanTexture == null || dst == null || width < 1 || height < 1)
                return false;

            Format rtFormat = _swapchain != null ? _swapchain.ImageFormat : Format.B8G8R8A8Unorm;
            dst.EnsureGpuColorTarget((uint)width, (uint)height, rtFormat);
            if (dst.VulkanTexture == null)
                return false;

            Matrix4 inv = Matrix4.Identity;
            if (_queryTransform != Matrix4.Identity)
            {
                try { inv = Matrix4.Invert(_queryTransform); }
                catch { inv = Matrix4.Identity; }
            }

            PushTransform(inv);
            try
            {
                if (!TryPushUiColorTarget(dst))
                    return false;
                try
                {
                    // Parent UI scissors are in screen space â€” override for the RT pass.
                    PushScissor(Vector2.Zero, new Vector2(width, height));
                    try
                    {
                        DrawRect(Vector2.Zero, new Vector2(width, height), Vector4.One, src, uvMin, uvMax, BlendMode.Solid);
                    }
                    finally
                    {
                        PopScissor();
                    }
                }
                finally
                {
                    PopUiColorTarget();
                }
                return true;
            }
            finally
            {
                PopTransform();
            }
        }

        /// <summary>
        /// Half-resolution blit. PushRenderTarget already resets the UI transform to identity,
        /// so this must not push the inverse â€” that matrix was landing the quad off the target
        /// and the blur composite came back empty.
        /// </summary>
        public bool TryPyramidDownsample(Tex2D src, Tex2D dst, int width, int height)
        {
            if (src?.VulkanTexture == null || dst == null || width < 1 || height < 1)
                return false;

            Format rtFormat = _swapchain != null ? _swapchain.ImageFormat : Format.B8G8R8A8Unorm;
            dst.EnsureGpuColorTarget((uint)width, (uint)height, rtFormat);
            if (dst.VulkanTexture == null)
                return false;

            SetPipeline(null);
            if (!TryPushUiColorTarget(dst))
                return false;
            try
            {
                // 3Ã—3 tent in source texels. Taps overlap, so this cannot ghost into copies.
                ReadOnlySpan<int> ox = [-1, 0, 1, -1, 0, 1, -1, 0, 1];
                ReadOnlySpan<int> oy = [-1, -1, -1, 0, 0, 0, 1, 1, 1];
                ReadOnlySpan<float> wt = [1f, 2f, 1f, 2f, 4f, 2f, 1f, 2f, 1f];
                float tw = Math.Max(1f, src.Width);
                float th = Math.Max(1f, src.Height);
                var dstSize = new Vector2(width, height);
                float sum = 0f;
                for (int i = 0; i < 9; i++)
                {
                    sum += wt[i];
                    var shift = new Vector2(ox[i] / tw, oy[i] / th);
                    DrawRect(
                        Vector2.Zero, dstSize,
                        new Vector4(1f, 1f, 1f, wt[i] / sum),
                        src, shift, Vector2.One + shift, BlendMode.Alpha);
                }
                return true;
            }
            finally
            {
                PopUiColorTarget();
            }
        }

        /// <summary>
        /// One Kawase blur iteration (5-tap diagonal) of <paramref name="src"/> into <paramref name="dst"/>.
        /// <paramref name="offsetPx"/> is the sample distance in source pixels and scales continuously.
        /// </summary>
        public bool TryKawasePass(Tex2D src, Tex2D dst, int width, int height, float offsetPx)
        {
            if (src?.VulkanTexture == null || dst == null || width < 1 || height < 1)
                return false;

            Format rtFormat = _swapchain != null ? _swapchain.ImageFormat : Format.B8G8R8A8Unorm;
            dst.EnsureGpuColorTarget((uint)width, (uint)height, rtFormat);
            if (dst.VulkanTexture == null)
                return false;

            Matrix4 inv = Matrix4.Identity;
            if (_queryTransform != Matrix4.Identity)
            {
                try { inv = Matrix4.Invert(_queryTransform); }
                catch { inv = Matrix4.Identity; }
            }

            PushTransform(inv);
            try
            {
                if (!TryPushUiColorTarget(dst))
                    return false;
                try
                {
                    PushScissor(Vector2.Zero, new Vector2(width, height));
                    try
                    {
                        // amount -2 selects the Kawase iteration in blur_chromatic.
                        DrawBlurred(
                            Vector2.Zero, new Vector2(width, height), Vector4.One, src,
                            offsetPx, chromaticAmount: -2f, BlendMode.Solid, cornerRadius: 0f);
                    }
                    finally
                    {
                        PopScissor();
                    }
                }
                finally
                {
                    PopUiColorTarget();
                }
                return true;
            }
            finally
            {
                PopTransform();
            }
        }

        // ------------------------------------------------------------------------------------------------
        // Fast section ("slipstream"): axis-aligned, translate-only 2D GUI with ONE CPU clip.
        // Inside a section: no rotation/scale transforms (UIControl only pushes x,y), nested ClipsContent scissors
        // are dropped (UIControl.FastClipRedundant), controls entirely outside the section clip are not recorded,
        // and Solid blends fold into Alpha so text, fills and rounded rects share one batch.
        // Everything records into the normal command list, so a section can later be redirected to a texture
        // (call BeginFastSection after TryPushUiColorTarget) without changing any caller.
        // ------------------------------------------------------------------------------------------------

        /// <summary>True between <see cref="BeginFastSection"/> and <see cref="EndFastSection"/>.</summary>
        public bool InFastSection { get; private set; }
        /// <summary>Section clip in section-local space (x, y, w, h).</summary>
        public Vector4 FastClip { get; private set; }
        /// <summary>Accumulated x,y offset of the control being drawn, in section-local space. Maintained by UIControl.</summary>
        public Vector2 FastOrigin;
        /// <summary>False once a rotated/scaled control is entered; culling by FastOrigin is then unsafe.</summary>
        public bool FastCullValid;
        /// <summary>Controls skipped by section culling during the last section (diagnostics).</summary>
        public int FastCulledCount;
        /// <summary>Diagnostics (off by default): controls that still pushed their own scissor inside a fast section, by type.</summary>
        public static Dictionary<string, int>? FastNestedClipStats;

        /// <summary>
        /// Starts a fast section. <paramref name="pos"/>/<paramref name="size"/> is the single clip rectangle, in the
        /// current local space. Not re-entrant: a nested call is ignored (its End is ignored too).
        /// </summary>
        public bool BeginFastSection(Vector2 pos, Vector2 size)
        {
            if (InFastSection)
                return false;
            _cmdWriter.SetFastMode(true);
            PushScissor(pos, size);
            FastClip = new Vector4(pos.X, pos.Y, size.X, size.Y);
            FastOrigin = Vector2.Zero;
            FastCullValid = true;
            FastCulledCount = 0;
            InFastSection = true;
            return true;
        }

        /// <summary>Ends the section started by a <see cref="BeginFastSection"/> call that returned true.</summary>
        public void EndFastSection()
        {
            if (!InFastSection)
                return;
            PopScissor();
            _cmdWriter.SetFastMode(false);
            InFastSection = false;
        }

        /// <summary>Translate-only transform push (cheap: no 4x4 multiply while the current transform is a translation).</summary>
        public void PushTranslate(float x, float y)
        {
            _queryTransformStack.Push(_queryTransform);
            var q = _queryTransform;
            if (q.M11 == 1f && q.M22 == 1f && q.M33 == 1f && q.M44 == 1f
                && q.M12 == 0f && q.M13 == 0f && q.M14 == 0f && q.M21 == 0f && q.M23 == 0f && q.M24 == 0f
                && q.M31 == 0f && q.M32 == 0f && q.M34 == 0f)
            {
                q.M41 += x;
                q.M42 += y;
            }
            else
            {
                q = Matrix4.CreateTranslation(x, y, 0f) * q;
            }
            _queryTransform = q;
            _cmdWriter.PushTransform(Matrix4.CreateTranslation(x, y, 0f));
        }

        public void PushTransform(Matrix4 transform)
        {
            _queryTransformStack.Push(_queryTransform);
            _queryTransform = transform * _queryTransform;
            _cmdWriter.PushTransform(transform);
        }

        /// <summary>
        /// Push the inverse of the current UI transform so subsequent draws use screen pixels
        /// (matches <see cref="ProjectToScreen"/>). Pair with <see cref="PopTransform"/>.
        /// Used by IBlurBG / DigitalGlitchFilter so TDRotation parents do not warp AABB captures.
        /// </summary>
        public void PushScreenSpace()
        {
            Matrix4 inv = Matrix4.Identity;
            if (_queryTransform != Matrix4.Identity)
            {
                try { inv = Matrix4.Invert(_queryTransform); }
                catch { inv = Matrix4.Identity; }
            }
            PushTransform(inv);
        }

        public void PushScissor(Vector4 scissor)
        {
            _cmdWriter.PushScissor(scissor.X, scissor.Y, scissor.Z, scissor.W);
            _stateReset = true;
        }

        public void PushScissor(Vector2 position, Vector2 size)
        {
            PushScissor(new Vector4(position.X, position.Y, size.X, size.Y));
        }

        public void PopScissor()
        {
            _cmdWriter.PopScissor();
            _stateReset = true;
        }

        /// <summary>
        /// Multiplies subsequent vertex alpha by <paramref name="alpha"/> (0 = invisible, 1 = unchanged).
        /// Nested with <see cref="PopAlpha"/>.
        /// </summary>
        public void PushAlpha(float alpha)
        {
            _cmdWriter.PushAlpha(alpha);
        }

        public void PopAlpha()
        {
            _cmdWriter.PopAlpha();
        }

        public void PopTransform()
        {
            _cmdWriter.PopTransform();
            _queryTransform = _queryTransformStack.Count > 0 ? _queryTransformStack.Pop() : Matrix4.Identity;
        }

        public void Clear(Vector4 color)
        {
            // Dynamic rendering handles clearing
        }

        public void Begin(VulkanCommandBuffer cmd, BlendMode mode = BlendMode.Alpha)
        {
            _externalCommandBuffer = cmd;
            _externalHalCommandBuffer = (GraphicsAPIVK.TryGet(_api)
                ?? throw new NotSupportedException("Legacy Draw2D external command buffers require the Vulkan HAL."))
                .WrapExistingCommandBuffer(cmd);
            Begin(mode);
        }

        /// <summary>
        /// Renders to a shared offscreen target on the main Vulkan device (no swapchain acquire).
        /// Used for drag-preview capture so we do not create a second OS swapchain.
        /// </summary>
        public void BeginOffscreen(ImageView colorView, uint width, uint height, BlendMode mode = BlendMode.Alpha)
        {
            _offscreenColorView = colorView;
            _offscreenExtent = new Extent2D(width, height);
            Resize((int)width, (int)height);
            if (_externalCommandBuffer == null)
                Begin(mode);
        }

        public void EndOffscreen(Silk.NET.Vulkan.Semaphore waitSemaphore = default, ulong waitTimelineValue = 0, Silk.NET.Vulkan.Semaphore signalSemaphore = default, Fence fence = default)
        {
            End(waitSemaphore, waitTimelineValue, signalSemaphore, fence);
            _offscreenColorView = null;
        }

        public void Begin(BlendMode mode = BlendMode.Alpha)
        {
            Current = this;
            BeginSerial++;
            _currentTexture = null;
            _currentPipeline = _halPipelineDefault;
            _isInsideRenderPass = false;
            _stateReset = true;
            _activeSlot = -1;

            if (_externalCommandBuffer == null && !_isRecording)
            {
                int slot = CurrentSlotIndex;
                var slotFence = _slotFences[slot];
                _api.WaitFence(slotFence, SlotFenceTimeoutNs);
                if (!_api.IsFenceSignaled(slotFence))
                {
                    // Queue wedged (e.g. TraceRays hang) â€” do not ResetCommandBuffer a pending CB.
                    Console.WriteLine($"[Draw2D] Begin skipped â€” slot {slot} fence still live.");
                    _isRecording = false;
                }
                else
                {
                    _api.ResetFence(slotFence);
                    CurrentHalCommandBuffer.Begin();
                    _isRecording = true;
                    _activeSlot = slot;
                }
            }
            else if (_externalCommandBuffer != null)
            {
                _isRecording = true;
            }

            _state.Begin((int)mode, (Draw2DVertex*)CurrentHalVbo.MappedData, MaxVertices, CurrentHalVbo.SizeBytes, WhiteTextureId);
            SyncRenderStateFromCpu();
            _state.ResetCommands();
            _state.GetCommandBuffer(out IntPtr commandBuffer, out IntPtr commandCountPtr);
            _cmdWriter = new Draw2DCommandWriter(commandBuffer, commandCountPtr);
            _textureCache.Clear();
            _queryTransform = Matrix4.Identity;
            _queryTransformStack.Clear();
            TrackTexture(WhiteTextureId, _halWhite);
            RecordSetPipeline(_halPipelineDefault);
            _flushCount = 0;
#if RUST_DEBUG
            _debugFlushCount = 0;
            _debugFrameVertexFlushed = 0;
            RustDebug.LogDraw2D(
                $"Begin mode={mode} recording={_isRecording} externalCmd={_externalCommandBuffer != null} render={_currentWidth}x{_currentHeight} mapped=0x{(IntPtr)CurrentHalVbo.MappedData:X}");
#endif
        }

        public void SetPipeline(VulkanPipeline? pipeline)
        {
            var newPipeline = pipeline == null ? _halPipelineDefault : PipelineFromLegacy(pipeline);
            if (newPipeline == _currentPipeline)
                return;

            RecordSetPipeline(newPipeline);
        }

        public void SetShader(Shader shader) { } // dummy
        public Shader DefaultShader { get; set; } // dummy
        public Shader ActiveShader { get; set; } // dummy

        public VulkanPipeline DefaultPipeline =>
            _halPipelineDefault is PipelineStateVK psvk
                ? psvk.Inner
                : throw new NotSupportedException("DefaultPipeline Vulkan interop requires the Vulkan backend.");
        public VulkanPipeline ActivePipeline =>
            (_currentPipeline ?? _halPipelineDefault) is PipelineStateVK active
                ? active.Inner
                : throw new NotSupportedException("ActivePipeline Vulkan interop requires the Vulkan backend.");
        public Vivid3D.Graphics.PipelineState HalDefaultPipeline => _halPipelineDefault;
        public Vivid3D.Graphics.PipelineState HalActivePipeline => _currentPipeline ?? _halPipelineDefault;

        public void End(Silk.NET.Vulkan.Semaphore waitSemaphore = default, ulong waitTimelineValue = 0, Silk.NET.Vulkan.Semaphore signalSemaphore = default, Fence fence = default)
        {
            Flush();
            EnsureOutsideRenderPass();
            LastFrameFlushCount = _flushCount;
            LastFrameUniqueTextures = Math.Max(0, _textureCache.Count);

#if RUST_DEBUG
            RustDebug.LogDraw2D(
                $"End flushes={_debugFlushCount} pendingVerts={_state.VertexCount} vertsFlushed={_debugFrameVertexFlushed} vboOff={_state.VboOffset}");
#endif

            // Standalone game present waits on UiDrawFinishedSemaphore. Logo/menu/video states
            // call End() with no signal â€” inject the default so Present does not race ahead of UI.
            if (signalSemaphore.Handle == 0 && _defaultEndSignal.Handle != 0 && _offscreenHalTarget == null)
            {
                signalSemaphore = _defaultEndSignal;
                _defaultEndSignalUsed = true;
            }

            if (_isRecording && _externalCommandBuffer == null)
            {
                var halCmd = CurrentHalCommandBuffer;
                halCmd.End();
                _isRecording = false;

                var vkApi = GraphicsAPIVK.TryGet(_api);
                Vivid3D.Graphics.Fence? slotFence =
                    _activeSlot >= 0 && _activeSlot < _slotFences.Length ? _slotFences[_activeSlot] : null;

                // Always signal the slot fence on Vulkan so the next Begin can wait before reset.
                if (_api.Backend == Vivid3D.Graphics.GraphicsBackend.Vulkan && vkApi != null
                    && (waitSemaphore.Handle != 0 || signalSemaphore.Handle != 0 || fence.Handle != 0 || slotFence != null))
                {
                    Vivid3D.Graphics.SubmitWait[]? waits = null;
                    Vivid3D.Graphics.SubmitSignal[]? signals = null;
                    Vivid3D.Graphics.Fence? cpuFence = null;
                    Vivid3D.Graphics.TimelineSemaphore? waitTimeline = null;
                    Vivid3D.Graphics.TimelineSemaphore? signalTimeline = null;

                    if (waitSemaphore.Handle != 0)
                    {
                        waitTimeline = vkApi.WrapSemaphore(waitSemaphore);
                        waits = new[]
                        {
                            new Vivid3D.Graphics.SubmitWait
                            {
                                Timeline = waitTimeline,
                                Value = waitTimelineValue,
                                WaitStages = Vivid3D.Graphics.PipelineStageMask.ColorAttachmentOutput
                            }
                        };
                    }

                    if (signalSemaphore.Handle != 0)
                    {
                        signalTimeline = vkApi.WrapSemaphore(signalSemaphore);
                        signals = new[]
                        {
                            new Vivid3D.Graphics.SubmitSignal
                            {
                                Timeline = signalTimeline,
                                Value = 0
                            }
                        };
                    }

                    // Slot fence owns CB lifetime. Caller fences (rare) are not substituted â€”
                    // resetting a slot fence without signaling it wedges the next Begin.
                    if (slotFence != null)
                        cpuFence = slotFence;
                    else if (fence.Handle != 0)
                        cpuFence = vkApi.WrapFence(fence);

                    _api.Submit(new Vivid3D.Graphics.SubmitInfo
                    {
                        CommandBuffer = halCmd,
                        Queue = Vivid3D.Graphics.QueueKind.Graphics,
                        CpuFence = cpuFence,
                        Waits = waits,
                        Signals = signals
                    });

                    waitTimeline?.Dispose();
                    signalTimeline?.Dispose();
                    if (slotFence == null && fence.Handle != 0)
                        cpuFence?.Dispose();
                }
                else
                {
                    _api.Submit(halCmd);
                }

                _activeSlot = -1;
            }
            else
            {
                _isRecording = false;
                _activeSlot = -1;
            }

            // Preview hosts nest into an already-open Draw2D by testing Current != renderer.
            // Clear here so the next standalone frame owns Begin/End again (GamePlayer menus).
            if (ReferenceEquals(Current, this))
                Current = null;

            _externalCommandBuffer = null;
            _externalHalCommandBuffer?.Dispose();
            _externalHalCommandBuffer = null;
        }

        public Vector2 ProjectToScreen(float x, float y)
        {
            var pos = new Vector4(x, y, 0, 1) * _queryTransform;
            var clip = new Vector4(pos.X, pos.Y, pos.Z, pos.W) * _projection;
            if (Math.Abs(clip.W) < 1e-6f)
                return Vector2.Zero;

            float ndcX = clip.X / clip.W;
            float ndcY = clip.Y / clip.W;
            // UI and Vulkan framebuffer: Y+ down, origin top-left.
            // Vulkan NDC is also Y+ down. DX12 flips Y in SyncProjectionFromState, so it
            // needs the classic (1-ndcY) mapping to land in the same pixel space.
            float sx = (ndcX + 1.0f) * 0.5f * _currentWidth;
            float sy = _api.Backend == Vivid3D.Graphics.GraphicsBackend.DX12
                ? (1.0f - ndcY) * 0.5f * _currentHeight
                : (ndcY + 1.0f) * 0.5f * _currentHeight;
            return new Vector2(sx, sy);
        }

        /// <summary>
        /// Axis-aligned pixel rect (UI/Vulkan Y+ down) for a local quad under the current transform.
        /// Use for swapchain capture and <see cref="PushScreenSpace"/> blits.
        /// </summary>
        public void GetScreenPixelAabb(Vector2 localPos, Vector2 localSize, out Vector2 screenPos, out Vector2 screenSize)
        {
            Vector2 p0 = ProjectToScreen(localPos.X, localPos.Y);
            Vector2 p1 = ProjectToScreen(localPos.X + localSize.X, localPos.Y);
            Vector2 p2 = ProjectToScreen(localPos.X, localPos.Y + localSize.Y);
            Vector2 p3 = ProjectToScreen(localPos.X + localSize.X, localPos.Y + localSize.Y);

            float minX = MathF.Min(MathF.Min(p0.X, p1.X), MathF.Min(p2.X, p3.X));
            float minY = MathF.Min(MathF.Min(p0.Y, p1.Y), MathF.Min(p2.Y, p3.Y));
            float maxX = MathF.Max(MathF.Max(p0.X, p1.X), MathF.Max(p2.X, p3.X));
            float maxY = MathF.Max(MathF.Max(p0.Y, p1.Y), MathF.Max(p2.Y, p3.Y));

            screenPos = new Vector2(minX, minY);
            screenSize = new Vector2(Math.Max(1f, maxX - minX), Math.Max(1f, maxY - minY));
        }

        public void EnsureInsideRenderPass()
        {
            if (_isInsideRenderPass)
                return;

            bool offscreen = _offscreenColorView != null || _offscreenHalTarget.HasValue;
            uint renderWidth = offscreen
                ? (_offscreenHalTarget?.Width ?? _offscreenExtent.Width)
                : (uint)_currentWidth;
            uint renderHeight = offscreen
                ? (_offscreenHalTarget?.Height ?? _offscreenExtent.Height)
                : (uint)_currentHeight;

            Vivid3D.Graphics.ColorTargetInfo target;
            if (_offscreenHalTarget.HasValue)
            {
                target = _offscreenHalTarget.Value;
            }
            else if (_offscreenColorView != null)
            {
                target = new Vivid3D.Graphics.ColorTargetInfo
                {
                    ViewHandle = (nint)(long)_offscreenColorView.Value.Handle,
                    Width = renderWidth,
                    Height = renderHeight
                };
            }
            else if (_swapchain != null)
            {
                renderWidth = Math.Min(renderWidth, _swapchain.Extent.Width);
                renderHeight = Math.Min(renderHeight, _swapchain.Extent.Height);
                target = new Vivid3D.Graphics.ColorTargetInfo
                {
                    ViewHandle = (nint)(long)_swapchain.ImageViews[_swapchain.CurrentImageIndex].Handle,
                    Width = renderWidth,
                    Height = renderHeight
                };
            }
            else
            {
                target = _api.CurrentColorTarget;
                renderWidth = Math.Min(renderWidth, target.Width);
                renderHeight = Math.Min(renderHeight, target.Height);
                target.Width = renderWidth;
                target.Height = renderHeight;
            }

            bool clear = offscreen;
            float clearR = 0f, clearG = 0f, clearB = 0f, clearA = 0f;
            if (_guiMsaaNextClearOverride.HasValue)
            {
                clear = _guiMsaaNextClearOverride.Value;
                _guiMsaaNextClearOverride = null;
            }
            if (!offscreen && _api is Vivid3D.Graphics.DX12.GraphicsAPIDX12 dxApi && dxApi.ConsumeBackBufferClear())
            {
                // Match Vulkan swapchain clear (see LightWindow TransitionSwapchainImage).
                clear = true;
                clearR = clearG = clearB = 0.04f;
                clearA = 1f;
            }

            CurrentHalCommandBuffer.BeginColorPass(in target, clear, clearR, clearG, clearB, clearA);
            _isInsideRenderPass = true;
            if (_guiMsaaActive && clear && !_guiMsaaSubTargetActive)
                GuiMsaaPass.MarkMsaaCleared();
            // BeginColorPass clears the command buffer's bound pipeline. The next flush must
            // bind it again or BindTexture throws. Backdrop capture ends the pass mid-frame.
            _stateReset = true;
        }

        public void EnsureOutsideRenderPass()
        {
            if (!_isInsideRenderPass)
                return;

            CurrentHalCommandBuffer.EndColorPass();
            _isInsideRenderPass = false;
        }

        public bool CanCaptureSwapchainBackdrop =>
            _swapchain != null
            && ReferenceEquals(_swapchain, VulkanEngine.Swapchain)
            && VulkanEngine.Swapchain.SupportsTransferSrc;

        public unsafe bool TryCaptureSwapchainRegion(int x, int y, int w, int h, Tex2D destination)
            => TryCaptureSwapchainRegion(x, y, w, h, destination, allowBucket: true);

        /// <param name="allowBucket">
        /// False for DigitalGlitchFilter so the capture texture matches the region (UV 0â€“1).
        /// True for IBlurBG (reuse larger targets; caller maps content UVs).
        /// </param>
        public unsafe bool TryCaptureSwapchainRegion(int x, int y, int w, int h, Tex2D destination, bool allowBucket)
        {
            if (!CanCaptureSwapchainBackdrop || !_isRecording || destination == null)
                return false;

            var vkApi = GraphicsAPIVK.TryGet(_api);
            if (vkApi == null)
                return false;

            x = Math.Max(0, x);
            y = Math.Max(0, y);
            w = Math.Min(w, (int)_swapchain.Extent.Width - x);
            h = Math.Min(h, (int)_swapchain.Extent.Height - y);
            if (w <= 0 || h <= 0)
                return false;

            destination.EnsureGpuCopyTarget((uint)w, (uint)h, _swapchain.ImageFormat, allowBucket);
            if (destination.VulkanTexture == null
                || destination.VulkanTexture.Width < (uint)w
                || destination.VulkanTexture.Height < (uint)h)
                return false;

            Flush();
            EnsureOutsideRenderPass();

            using var src = vkApi.WrapSwapchainTexture((uint)_swapchain.CurrentImageIndex, Vivid3D.Graphics.ResourceState.ColorAttachment);
            using var dst = TextureVK.WrapExisting(vkApi, destination.VulkanTexture);
            var dstBefore = destination.VulkanTexture.CachedLayout == ImageLayout.Undefined
                ? Vivid3D.Graphics.ResourceState.Undefined
                : Vivid3D.Graphics.ResourceState.ShaderRead;

            var cmd = CurrentHalCommandBuffer;
            cmd.TransitionTexture(src, Vivid3D.Graphics.ResourceState.ColorAttachment, Vivid3D.Graphics.ResourceState.TransferSrc);
            cmd.TransitionTexture(dst, dstBefore, Vivid3D.Graphics.ResourceState.TransferDst);
            cmd.CopyTextureRegion(
                src, Vivid3D.Graphics.ResourceState.TransferSrc,
                dst, Vivid3D.Graphics.ResourceState.TransferDst,
                x, y, 0, 0, (uint)w, (uint)h);
            cmd.TransitionTexture(src, Vivid3D.Graphics.ResourceState.TransferSrc, Vivid3D.Graphics.ResourceState.ColorAttachment);
            cmd.TransitionTexture(dst, Vivid3D.Graphics.ResourceState.TransferDst, Vivid3D.Graphics.ResourceState.ShaderRead);

            destination.VulkanTexture.CachedLayout = ImageLayout.ShaderReadOnlyOptimal;
            return true;
        }

        public void Flush()
        {
            if (!_isRecording)
                return;

            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            ExecutePendingCommands();
            GpuFlushOnly();
            Vivid3D.Core.GuiFrameProfiler.AddTimer("draw2d-flush", System.Diagnostics.Stopwatch.GetTimestamp() - t0);
        }

        private void GpuFlushOnly()
        {
            if (!_isRecording)
                return;

            int vertexCount = _state.VertexCount;
            if (vertexCount <= 0 || vertexCount > MaxVertices)
                return;

            SyncFlushBindingsFromState();
            _flushCount++;

#if RUST_DEBUG
            _debugFlushCount++;
            _debugFrameVertexFlushed += vertexCount;
#endif

            var activePipeline = _currentPipeline ?? _halPipelineDefault;
            uint vertexSize = (uint)sizeof(Draw2DVertex);
            ulong dataSize = (ulong)vertexCount * vertexSize;
            ulong vboOffset = _state.VboOffset;

            // Vertices were written at vboOffset â€” reject corrupt/out-of-range batches instead of
            // resetting the ring before the draw (which caused random native crashes).
            if (dataSize == 0 || vboOffset + dataSize > CurrentHalVbo.SizeBytes)
            {
                _state.AfterFlush(0);
                return;
            }

            var tex = _currentTexture ?? _halWhite;

            EnsureInsideRenderPass();

            uint renderWidth = (uint)_currentWidth;
            uint renderHeight = (uint)_currentHeight;
            if (_offscreenHalTarget.HasValue)
            {
                renderWidth = _offscreenHalTarget.Value.Width;
                renderHeight = _offscreenHalTarget.Value.Height;
            }
            else if (_swapchain != null)
            {
                renderWidth = Math.Min(renderWidth, _swapchain.Extent.Width);
                renderHeight = Math.Min(renderHeight, _swapchain.Extent.Height);
            }

            Vivid3D.Graphics.ScissorRect scissor;
            // Batches of ordinary geometry are already clipped on the CPU to the active scissor, so they use the
            // full canvas. Blur and glitch draws are not clipped on the CPU and still use the hardware scissor.
            bool cpuClipped = activePipeline != _halPipelineBlur && activePipeline != _halPipelineGlitch
                           && activePipeline != _halPipelineBlurMsaa && activePipeline != _halPipelineGlitchMsaa;
            bool hasScissor = _state.HasScissor && !cpuClipped;
            if (hasScissor)
            {
                Span<float> s = stackalloc float[4];
                _state.GetScissor(s);
                scissor = new Vivid3D.Graphics.ScissorRect
                {
                    X = (int)s[0],
                    Y = (int)s[1],
                    Width = (int)Math.Max(0, s[2]),
                    Height = (int)Math.Max(0, s[3])
                };
            }
            else
            {
                scissor = new Vivid3D.Graphics.ScissorRect
                {
                    X = 0,
                    Y = 0,
                    Width = (int)renderWidth,
                    Height = (int)renderHeight
                };
            }

            // D3D12 always enables scissor; empty rect + non-empty viewport only spam the debug
            // layer and writes nothing â€” skip the draw.
            if (scissor.Width <= 0 || scissor.Height <= 0)
            {
                _state.AfterFlush(dataSize);
                return;
            }

            RecordFlushHal(activePipeline, tex, vertexCount, vboOffset, dataSize, renderWidth, renderHeight, scissor, hasScissor);
            _state.AfterFlush(dataSize);

            if (_state.VboOffset >= CurrentHalVbo.SizeBytes)
                TryWrapVboRingBuffer();

#if RUST_DEBUG
            if (_debugFlushCount <= 8 || _debugFlushCount % 50 == 0)
            {
                RustDebug.LogDraw2D(
                    $"Flush #{_debugFlushCount} verts={vertexCount} vboOff={vboOffset} dataSize={dataSize} tex=0x{tex.NativeHandle:X} pipeline=0x{activePipeline.NativeHandle:X} render={renderWidth}x{renderHeight}");
            }
#endif
        }

        /// <summary>
        /// When the host-visible UI VBO fills up mid-frame, submit the current command buffer and
        /// reset the ring so subsequent batches write from offset 0 again.
        /// </summary>
        private void TryWrapVboRingBuffer()
        {
            _state.ResetVbo((Draw2DVertex*)CurrentHalVbo.MappedData);
            _stateReset = true;

            if (_externalCommandBuffer != null)
                return;

            EnsureOutsideRenderPass();
            var cmdBuf = CurrentHalCommandBuffer;
            cmdBuf.End();
            _api.Submit(cmdBuf);
            cmdBuf.Begin();
            _isInsideRenderPass = false;
        }

        private unsafe void RecordFlushHal(
            Vivid3D.Graphics.PipelineState activePipeline,
            Vivid3D.Graphics.Texture texture,
            int vertexCount,
            ulong vboOffset,
            ulong dataSize,
            uint renderWidth,
            uint renderHeight,
            Vivid3D.Graphics.ScissorRect scissor,
            bool hasScissor)
        {
            Span<float> projectionValues = stackalloc float[16];
            CopyMatrix(_projection, projectionValues);
            var cmd = CurrentHalCommandBuffer;
            bool pipelineOrLayoutChanged = _stateReset ||
                _lastPipeline != (ulong)activePipeline.NativeHandle ||
                _lastLayout != (ulong)activePipeline.NativeLayoutHandle;
            bool pipelineChanged = pipelineOrLayoutChanged || _lastProjection != _projection;
            bool isDefaultPipe = activePipeline == _halPipelineDefault
                || activePipeline == _halPipelineDefaultMsaa
                || activePipeline == _halPipelinePremul
                || activePipeline == _halPipelineOpaque
                || activePipeline == _halPipelineOpaqueMsaa;
            float contentHdr = IsHdrPresentTexture(texture) ? 1f : 0f;
            bool needHdrPush = isDefaultPipe && (pipelineChanged || _lastContentHdr != contentHdr
                || Math.Abs(_lastHdrPaperWhite - HdrDisplay.PaperWhiteNits) > 0.01f
                || Math.Abs(_lastHdrUiBrightness - HdrDisplay.UiBrightness) > 0.01f
                || _lastHdrOutputMode != HdrDisplay.TonemapOutputMode);

            if (pipelineChanged || needHdrPush)
            {
                if (pipelineChanged)
                    cmd.BindPipeline(activePipeline);
                if (isDefaultPipe)
                {
                    Span<float> push = stackalloc float[20];
                    CopyMatrix(_projection, push);
                    push[16] = HdrDisplay.TonemapOutputMode;
                    push[17] = HdrDisplay.PaperWhiteNits;
                    push[18] = HdrDisplay.UiBrightness;
                    push[19] = contentHdr;
                    fixed (float* p = push)
                        cmd.PushConstants(0, 80, p);
                    _lastContentHdr = contentHdr;
                    _lastHdrPaperWhite = HdrDisplay.PaperWhiteNits;
                    _lastHdrUiBrightness = HdrDisplay.UiBrightness;
                    _lastHdrOutputMode = HdrDisplay.TonemapOutputMode;
                }
                else if (pipelineChanged)
                {
                    fixed (float* projection = projectionValues)
                        cmd.PushConstants(0, 64, projection);
                }
            }

            if (activePipeline == _halPipelineBlur || activePipeline == _halPipelineBlurMsaa)
            {
                Span<float> blur = stackalloc float[12];
                _state.GetBlurPushConstants(blur);
                fixed (float* pBlur = blur)
                    cmd.PushConstants(64, 48, pBlur);
            }
            else if (activePipeline == _halPipelineGlitch || activePipeline == _halPipelineGlitchMsaa)
            {
                Span<float> glitch = stackalloc float[8];
                _state.GetGlitchPushConstants(glitch);
                fixed (float* pGlitch = glitch)
                    cmd.PushConstants(64, 32, pGlitch);
            }
            else if (activePipeline == _halPipelineRounded || activePipeline == _halPipelineRoundedMsaa)
            {
                Span<float> rounded = stackalloc float[10];
                _state.GetRoundedPushConstants(rounded);
                fixed (float* pRounded = rounded)
                    cmd.PushConstants(64, 40, pRounded);
            }

            var viewport = new Vivid3D.Graphics.Viewport
            {
                X = 0, Y = 0, Width = renderWidth, Height = renderHeight, MinDepth = 0, MaxDepth = 1
            };
            if (_stateReset || _lastViewport.Width != renderWidth || _lastViewport.Height != renderHeight)
                cmd.SetViewport(in viewport);
            if (_stateReset || _lastScissor.X != scissor.X || _lastScissor.Y != scissor.Y ||
                _lastScissor.Width != scissor.Width || _lastScissor.Height != scissor.Height)
                cmd.SetScissor(in scissor);
            // Descriptor sets are layout-specific: rebinding the pipeline (e.g. default -> rounded)
            // requires BindTexture even when the texture handle is unchanged.
            if (_stateReset || pipelineOrLayoutChanged || _lastDescriptorSet != (ulong)texture.NativeHandle)
                cmd.BindTexture(texture);
            CurrentHalVbo.FlushMappedRange(vboOffset, dataSize);
            cmd.BindVertexBuffer(CurrentHalVbo, vboOffset);
            cmd.Draw((uint)vertexCount);

            _lastPipeline = (ulong)activePipeline.NativeHandle;
            _lastDescriptorSet = (ulong)texture.NativeHandle;
            _lastLayout = (ulong)activePipeline.NativeLayoutHandle;
            _lastProjection = _projection;
            _lastViewport = viewport;
            _lastScissor = scissor;
            _stateReset = false;
            _ = hasScissor;
            _ = dataSize;
        }

        public unsafe void DrawGlyphQuads(Tex2D fontTexture, ReadOnlySpan<GlyphQuad> quads, BlendMode mode = BlendMode.Alpha)
        {
            if (quads.Length == 0)
                return;

            ulong textureId = ResolveTextureId(fontTexture, out _);
            int glyphOffset;
            fixed (GlyphQuad* quadPtr = quads)
            {
                glyphOffset = _state.AppendGlyphScratch(quadPtr, quads.Length);
            }

            _cmdWriter.DrawGlyphs(textureId, glyphOffset, quads.Length, (int)mode);
        }

        public void DrawBlurred(Vector2 position, Vector2 size, Vector4 color, Tex2D? tex, float radius, float chromaticAmount = 0.0f, BlendMode mode = BlendMode.Alpha, float cornerRadius = 0f)
            => DrawBlurred(position, size, color, tex, radius, chromaticAmount, mode, cornerRadius, Vector2.Zero, Vector2.One);

        public void DrawBlurred(
            Vector2 position, Vector2 size, Vector4 color, Tex2D? tex, float radius, float chromaticAmount,
            BlendMode mode, float cornerRadius, Vector2 uvMin, Vector2 uvMax)
        {
            bool kawase = chromaticAmount < -1.5f;
            bool negligible = !kawase && radius < 1.0f && chromaticAmount < 0.01f && chromaticAmount > -0.01f;
            if (_halPipelineBlur == null || tex == null || negligible)
            {
                if (cornerRadius > 0.5f)
                    DrawRoundedRect(position, size, color, tex, cornerRadius, 0f, 1f, mode);
                else
                    DrawRect(position, size, color, tex, uvMin, uvMax, mode);
                return;
            }

            ulong textureId = ResolveTextureId(tex, out _);
            RecordDrawWithPipeline(() => _cmdWriter.DrawBlurredRect(
                position.X, position.Y, size.X, size.Y, color,
                textureId, tex.Width, tex.Height, radius, chromaticAmount, (int)mode,
                size.X, size.Y, cornerRadius,
                uvMin.X, uvMin.Y, uvMax.X, uvMax.Y),
                _halPipelineBlur);
        }

        public void DrawGlitched(
            Vector2 position, Vector2 size, Tex2D tex,
            float intensity, float time,
            float rgbSplit = 8f, float bandCount = 48f, float blockPx = 28f,
            BlendMode mode = BlendMode.Solid,
            float decode = 1f)
        {
            if (tex == null)
                return;
            bool needsShader = intensity >= 0.001f || decode < 0.999f;
            if (_halPipelineGlitch == null || !needsShader)
            {
                DrawRect(position, size, Vector4.One, tex, mode);
                return;
            }

            ulong textureId = ResolveTextureId(tex, out _);
            RecordDrawWithPipeline(() => _cmdWriter.DrawGlitchedRect(
                position.X, position.Y, size.X, size.Y, Vector4.One,
                textureId, tex.Width, tex.Height,
                intensity, time, rgbSplit, bandCount, blockPx, (int)mode, decode),
                _halPipelineGlitch);
        }

        public void DrawRect(Vector2 position, Vector2 size, Vector4 color, Tex2D? tex, BlendMode mode = BlendMode.Alpha)
        {
            DrawRect(position, size, color, tex, Vector2.Zero, Vector2.One, mode);
        }

        public void DrawRect(Vector2 position, Vector2 size, Vector4 color, Tex2D? tex, Vector2 uvMin, Vector2 uvMax, BlendMode mode = BlendMode.Alpha)
        {
            DrawRectGradient(position, size, color, color, tex, uvMin, uvMax, mode);
        }

        public void DrawRectGradient(Vector2 position, Vector2 size, Vector4 colorLeft, Vector4 colorRight, Tex2D? tex, BlendMode mode = BlendMode.Alpha)
        {
            DrawRectGradient(position, size, colorLeft, colorRight, tex, Vector2.Zero, Vector2.One, mode);
        }

        // UI font whose atlas holds the opaque white block. Solid rectangles sample it, so they share
        // a texture with that font's text and do not split batches on every text string.
        private Tex2D? _uiAtlasTex;
        private Vector2 _uiWhiteMin;
        private Vector2 _uiWhiteMax;

        /// <summary>Set the UI font whose atlas supplies solid-rectangle fills (null = plain white texture).</summary>
        public void SetUiAtlas(Font? font)
        {
            if (font == null || font.AtlasTexture == null)
            {
                _uiAtlasTex = null;
                return;
            }
            _uiAtlasTex = font.AtlasTexture;
            _uiWhiteMin = new Vector2(font.WhiteUMin, font.WhiteVMin);
            _uiWhiteMax = new Vector2(font.WhiteUMax, font.WhiteVMax);
        }

        private void ResolveSolidFill(ref Tex2D? tex, ref Vector2 uvMin, ref Vector2 uvMax)
        {
            if (tex != null || _uiAtlasTex == null)
                return;
            if (uvMin != Vector2.Zero || uvMax != Vector2.One)
                return;
            tex = _uiAtlasTex;
            uvMin = _uiWhiteMin;
            uvMax = _uiWhiteMax;
        }

        public void DrawRectGradient(Vector2 position, Vector2 size, Vector4 colorLeft, Vector4 colorRight, Tex2D? tex, Vector2 uvMin, Vector2 uvMax, BlendMode mode = BlendMode.Alpha)
        {
            // Opaque solid fills give the same pixels under Alpha as under Solid (src*1 + dst*0 = src),
            // so they join the Alpha batches with the text instead of breaking them.
            if (mode == BlendMode.Solid && tex == null && colorLeft.W >= 1f && colorRight.W >= 1f)
                mode = BlendMode.Alpha;
            ResolveSolidFill(ref tex, ref uvMin, ref uvMax);
            ulong textureId = ResolveTextureId(tex, out _);
            _cmdWriter.DrawRectGradient(
                position.X, position.Y, size.X, size.Y,
                colorLeft, colorRight, textureId, uvMin, uvMax, (int)mode);
        }

        public void DrawRectGradientVertical(Vector2 position, Vector2 size, Vector4 colorTop, Vector4 colorBottom, Tex2D? tex, BlendMode mode = BlendMode.Alpha)
        {
            DrawRectGradientVertical(position, size, colorTop, colorBottom, tex, Vector2.Zero, Vector2.One, mode);
        }

        public void DrawRectGradientVertical(Vector2 position, Vector2 size, Vector4 colorTop, Vector4 colorBottom, Tex2D? tex, Vector2 uvMin, Vector2 uvMax, BlendMode mode = BlendMode.Alpha)
        {
            ResolveSolidFill(ref tex, ref uvMin, ref uvMax);
            ulong textureId = ResolveTextureId(tex, out _);
            _cmdWriter.DrawRectGradientVertical(
                position.X, position.Y, size.X, size.Y,
                colorTop, colorBottom, textureId, uvMin, uvMax, (int)mode);
        }

        /// <summary>
        /// Smooth vertical fill with a mid color stop (two abutting vertex gradients).
        /// <paramref name="midT"/> is the fraction of height where <paramref name="colorMid"/> sits (0â€“1).
        /// </summary>
        public void DrawRectGradientVertical3(
            Vector2 position,
            Vector2 size,
            Vector4 colorTop,
            Vector4 colorMid,
            Vector4 colorBottom,
            float midT = 0.45f,
            Tex2D? tex = null,
            BlendMode mode = BlendMode.Alpha)
        {
            midT = Math.Clamp(midT, 0.05f, 0.95f);
            float h0 = size.Y * midT;
            float h1 = size.Y - h0;
            // Slight overlap so the join never shows a 1px hairline seam
            const float overlap = 0.75f;
            DrawRectGradientVertical(position, new Vector2(size.X, h0 + overlap), colorTop, colorMid, tex, mode);
            DrawRectGradientVertical(
                new Vector2(position.X, position.Y + h0),
                new Vector2(size.X, h1 + overlap),
                colorMid, colorBottom, tex, mode);
        }

        /// <summary>
        /// Thin-stroke compensation for a rotated rectangle (PlayerMenu chamfer edges, etc.): boosts the thin side
        /// under tilt or sub-pixel angles and scales the origin with it. Shared by DrawRectRotated and fused chamfers.
        /// </summary>
        private void CompensateRotatedRect(ref Vector2 size, ref Vector2 origin, ref Vector4 color, float rotation)
        {
            float thin = Math.Min(size.X, size.Y);
            if (thin > 0.01f && thin < 3.25f)
            {
                bool strong = ShouldBoostThinStroke(localRotationRadians: rotation);
                float oldThin = thin;
                CompensateThinUiStroke(ref thin, ref color, strong);
                if (size.Y <= size.X)
                {
                    size.Y = thin;
                    if (oldThin > 0.01f)
                        origin.Y *= thin / oldThin;
                }
                else
                {
                    size.X = thin;
                    if (oldThin > 0.01f)
                        origin.X *= thin / oldThin;
                }
            }
        }

        public void DrawRectRotated(Vector2 position, Vector2 size, Vector4 color, float rotation, Vector2 origin, Tex2D? tex = null, BlendMode mode = BlendMode.Alpha)
        {
            CompensateRotatedRect(ref size, ref origin, ref color, rotation);

            // Solid rotated rectangles use the UI atlas white pixel, as rectangles and quads do.
            Vector2 uvMin = Vector2.Zero, uvMax = Vector2.One;
            ResolveSolidFill(ref tex, ref uvMin, ref uvMax);
            ulong textureId = ResolveTextureId(tex, out _);
            _cmdWriter.DrawRectRotated(
                position.X, position.Y, size.X, size.Y, color,
                textureId, rotation, origin, (int)mode, uvMin.X, uvMin.Y, uvMax.X, uvMax.Y);
        }

        /// <summary>
        /// Thin UI strokes fade when screens use <c>TDRotation</c> / non-axis-aligned transforms
        /// (sub-pixel coverage) â€” and MSAA resolve makes that worse. Global Draw2D compensation.
        /// </summary>
        public static void CompensateThinUiStroke(ref float thickness, ref Vector4 color, bool strong = true)
        {
            if (thickness <= 0.01f)
                return;
            // Keep authored width; only a tiny nudge so sub-pixel tilt does not erase hairlines.
            // (Heavy thicken was stacking on PlayerMenu edges and looked chunky.)
            if (strong)
            {
                if (thickness < 1.35f)
                    thickness = Math.Min(thickness + 0.2f, 1.45f);
                if (color.W > 0.05f && color.W < 0.95f)
                    color.W = Math.Min(1f, color.W * 1.06f + 0.03f);
            }
            else if (thickness < 1.1f)
            {
                thickness = Math.Min(thickness + 0.1f, 1.2f);
            }
        }

        /// <summary>Legacy name â€” same as <see cref="CompensateThinUiStroke"/>.</summary>
        public static void CompensateGuiMsaaThinStroke(ref float thickness, ref Vector4 color)
            => CompensateThinUiStroke(ref thickness, ref color, strong: true);

        /// <summary>
        /// True when the active UI transform or local stroke angle will make thin lines sub-pixel
        /// (PlayerMenu tilt, chamfer diagonals, GUI MSAA coverage resolve).
        /// </summary>
        private bool ShouldBoostThinStroke(float localRotationRadians = 0f)
        {
            if (_guiMsaaActive)
                return true;
            if (TransformHasRotationOrPerspective(_queryTransform))
                return true;
            // Local edge angle not axis-aligned (chamfer corners, diagonal strokes).
            float a = MathF.Abs(localRotationRadians) % MathF.PI;
            float toAxis = MathF.Min(a, MathF.Abs(a - MathF.PI * 0.5f));
            toAxis = MathF.Min(toAxis, MathF.Abs(a - MathF.PI));
            return toAxis > 0.08f; // ~4.5Â°
        }

        private static bool TransformHasRotationOrPerspective(Matrix4 m)
        {
            const float eps = 1.5e-3f;
            // Pure translation / axis-aligned scale: off-axis 2D terms ~0.
            return MathF.Abs(m.M12) > eps || MathF.Abs(m.M21) > eps
                || MathF.Abs(m.M13) > eps || MathF.Abs(m.M31) > eps
                || MathF.Abs(m.M23) > eps || MathF.Abs(m.M32) > eps
                || MathF.Abs(m.M33 - 1f) > eps;
        }

        private void ApplyThinStrokeCompensation(ref float thickness, ref Vector4 color)
        {
            if (thickness <= 0.01f || thickness >= 3.25f)
                return;
            bool strong = ShouldBoostThinStroke();
            CompensateThinUiStroke(ref thickness, ref color, strong);
        }

        public void DrawRectOutlineRotated(Vector2 position, Vector2 size, Vector4 color, float rotation, Vector2 origin, float thickness = 1.0f)
        {
            float cos = (float)Math.Cos(rotation);
            float sin = (float)Math.Sin(rotation);

            Vector2 dx = new Vector2(cos, sin) * size.X;
            Vector2 dy = new Vector2(-sin, cos) * size.Y;

            Vector2 offset = new Vector2(dx.X * origin.X + dy.X * origin.Y, dx.Y * origin.X + dy.Y * origin.Y);
            Vector2 p1 = position - offset;
            Vector2 p2 = p1 + dy;
            Vector2 p3 = p1 + dx + dy;
            Vector2 p4 = p1 + dx;

            DrawQuadOutline(p1, p2, p3, p4, color, thickness);
        }

        public void DrawRectVerticalGradient(Vector2 position, Vector2 size, Vector4 colorTop, Vector4 colorBottom, Tex2D? tex, BlendMode mode = BlendMode.Alpha)
        {
            DrawRectGradientVertical(position, size, colorTop, colorBottom, tex, Vector2.Zero, Vector2.One, mode);
        }

        public void DrawQuad()
        {
            _cmdWriter.DrawFullscreenQuad();
        }

        /// <summary>
        /// HUD helper: box with the bottom-right corner chamfered, filled plus a thin outline.
        /// One call replaces ~11 script-side draw calls (host-call overhead dominated HUD cost).
        /// </summary>
        public void DrawChamferBox(float x, float y, float w, float h, float cut, Vector4 fill, Vector4 edge)
        {
            float c = cut;
            float cap = MathF.Min(w, h) * 0.45f;
            if (c > cap) c = cap;

            if (SdfChamfers)
            {
                // One shape quad instead of eight primitives. Edge thickness gets the same thin-stroke nudge the
                // strokes get; the diagonal cut counts as a non-axis edge, so the boosted case applies.
                float edgeT = Math.Clamp(MathF.Min(w, h) * 0.04f, 1.2f, 2.2f) * SdfChamferThicknessScale;
                Vector4 edgeC = edge;
                CompensateThinUiStroke(ref edgeT, ref edgeC, strong: true);
                Span<Draw2DFusedPrim> one = stackalloc Draw2DFusedPrim[1];
                one[0] = new Draw2DFusedPrim
                {
                    Kind = Draw2DFusedPrim.KindChamfer, Blend = (int)BlendMode.Alpha,
                    A = x, B = y, C = w, D = h, E = c, F = edgeT, C0 = fill, C1 = edgeC
                };
                _cmdWriter.DrawFused(_state.AppendFusedScratch(one), 1);
                return;
            }

            // The eight primitives are recorded in the same order, with the same arguments, as the separate calls
            // used to make, and go to the renderer as one fused command.
            Span<Draw2DFusedPrim> prims = stackalloc Draw2DFusedPrim[8];
            int n = 0;
            prims[n++] = SolidRectPrim(new Vector2(x, y), new Vector2(w - c, h), fill);
            prims[n++] = SolidRectPrim(new Vector2(x + w - c, y), new Vector2(c, h - c), fill);
            prims[n++] = SolidQuadPrim(new Vector2(x + w - c, y + h - c), new Vector2(x + w, y + h - c),
                new Vector2(x + w - c, y + h), new Vector2(x + w - c, y + h), fill);

            float t = MathF.Min(w, h) * 0.04f;
            if (t < 1.2f) t = 1.2f;
            if (t > 2.2f) t = 2.2f;

            n = AddStrokePrim(prims, n, new Vector2(x, y), new Vector2(x + w, y), edge, t);
            n = AddStrokePrim(prims, n, new Vector2(x + w, y), new Vector2(x + w, y + h - c), edge, t);
            n = AddStrokePrim(prims, n, new Vector2(x + w, y + h - c), new Vector2(x + w - c, y + h), edge, t);
            n = AddStrokePrim(prims, n, new Vector2(x + w - c, y + h), new Vector2(x, y + h), edge, t);
            n = AddStrokePrim(prims, n, new Vector2(x, y + h), new Vector2(x, y), edge, t);

            if (n > 0)
                _cmdWriter.DrawFused(_state.AppendFusedScratch(prims.Slice(0, n)), n);
        }

        /// <summary>
        /// When true, <see cref="DrawChamferBox"/> draws the box as one shape quad (edge ring and corner cut computed in
        /// the fragment shader) instead of eight primitives. Fewer vertices and no per-stroke trig; edge pixels differ
        /// slightly from the stroke version. Off by default until the visual difference is approved.
        /// </summary>
        public static bool SdfChamfers { get; set; } = true;

        /// <summary>
        /// Edge thickness multiplier for SDF chamfers. 1.0: the SDF ring is centred on the outline. The stroke version
        /// is about one pixel too high at the top edge (its origin is given in pixels where a fraction is expected),
        /// which accounts for its extra brightness outside the box; scaling thickness would only hide that.
        /// </summary>
        public static float SdfChamferThicknessScale { get; set; } = 1f;

        /// <summary>A solid rectangle as DrawRect(pos, size, color, null, Alpha) would resolve it.</summary>
        private Draw2DFusedPrim SolidRectPrim(Vector2 position, Vector2 size, Vector4 color)
        {
            Tex2D? tex = null;
            Vector2 uvMin = Vector2.Zero, uvMax = Vector2.One;
            ResolveSolidFill(ref tex, ref uvMin, ref uvMax);
            ulong textureId = ResolveTextureId(tex, out _);
            return new Draw2DFusedPrim
            {
                Kind = Draw2DFusedPrim.KindRectGradient, Blend = (int)BlendMode.Alpha, Tex = textureId,
                A = position.X, B = position.Y, C = size.X, D = size.Y,
                C0 = color, C1 = color, U0 = uvMin.X, V0 = uvMin.Y, U1 = uvMax.X, V1 = uvMax.Y
            };
        }

        /// <summary>A solid quad as DrawQuad(p1..p4, color, null) would resolve it.</summary>
        private Draw2DFusedPrim SolidQuadPrim(Vector2 p1, Vector2 p2, Vector2 p3, Vector2 p4, Vector4 color)
        {
            Tex2D? tex = null;
            Vector2 uvMin = Vector2.Zero, uvMax = Vector2.One;
            ResolveSolidFill(ref tex, ref uvMin, ref uvMax);
            ulong textureId = ResolveTextureId(tex, out _);
            return new Draw2DFusedPrim
            {
                Kind = Draw2DFusedPrim.KindQuad, Blend = (int)BlendMode.Alpha, Tex = textureId,
                A = p1.X, B = p1.Y, C = p2.X, D = p2.Y, E = p3.X, F = p3.Y, G = p4.X, H = p4.Y,
                C0 = color, U0 = uvMin.X, V0 = uvMin.Y, U1 = uvMax.X, V1 = uvMax.Y
            };
        }

        /// <summary>
        /// A thin stroke as Stroke(a, b, color, thickness) would draw it: a rotated rectangle with the same thin-stroke
        /// compensation as DrawRectRotated. Degenerate strokes are skipped, as Stroke skips them.
        /// </summary>
        private int AddStrokePrim(Span<Draw2DFusedPrim> prims, int n, Vector2 a, Vector2 b, Vector4 color, float thickness)
        {
            float dx = b.X - a.X, dy = b.Y - a.Y;
            float len = MathF.Sqrt(dx * dx + dy * dy);
            if (len < 0.01f)
                return n;
            float rotation = MathF.Atan2(dy, dx);
            Vector2 size = new Vector2(len, thickness);
            Vector2 origin = new Vector2(0f, thickness * 0.5f);
            Vector4 col = color;
            CompensateRotatedRect(ref size, ref origin, ref col, rotation);

            Tex2D? tex = null;
            Vector2 uvMin = Vector2.Zero, uvMax = Vector2.One;
            ResolveSolidFill(ref tex, ref uvMin, ref uvMax);
            ulong textureId = ResolveTextureId(tex, out _);
            prims[n] = new Draw2DFusedPrim
            {
                Kind = Draw2DFusedPrim.KindRectRotated, Blend = (int)BlendMode.Alpha, Tex = textureId,
                A = a.X, B = a.Y, C = size.X, D = size.Y, E = rotation, F = origin.X, G = origin.Y,
                C0 = col, U0 = uvMin.X, V0 = uvMin.Y, U1 = uvMax.X, V1 = uvMax.Y
            };
            return n + 1;
        }

        /// <summary>HUD helper: compass octagon background, outline and edge vignettes (one host call).</summary>
        public void DrawCompassChrome(float w, float h)
        {
            float cutX = Math.Clamp(h * 0.35f, 4f, 10f);
            float cutY = cutX * 0.55f;
            var top = new Vector4(0.04f, 0.09f, 0.14f, 0.72f);
            var bot = new Vector4(0.02f, 0.05f, 0.09f, 0.78f);
            var mid = (top + bot) * 0.5f;
            float span = MathF.Max(1f, w - cutX * 2f);
            DrawRectGradientVertical(new Vector2(cutX, 0f), new Vector2(span, h), top, bot, null, BlendMode.Alpha);
            float sideH = MathF.Max(1f, h - cutY * 2f);
            DrawRect(new Vector2(0f, cutY), new Vector2(cutX, sideH), mid, null, BlendMode.Alpha);
            DrawRect(new Vector2(w - cutX, cutY), new Vector2(cutX, sideH), mid, null, BlendMode.Alpha);
            DrawQuad(new Vector2(cutX, 0f), new Vector2(cutX, cutY), new Vector2(0f, cutY), new Vector2(0f, cutY), top, null);
            DrawQuad(new Vector2(w - cutX, 0f), new Vector2(w, cutY), new Vector2(w - cutX, cutY), new Vector2(w - cutX, cutY), top, null);
            DrawQuad(new Vector2(0f, h - cutY), new Vector2(cutX, h - cutY), new Vector2(cutX, h), new Vector2(cutX, h), bot, null);
            DrawQuad(new Vector2(w - cutX, h - cutY), new Vector2(w, h - cutY), new Vector2(w - cutX, h), new Vector2(w - cutX, h), bot, null);

            float t = Math.Clamp(h * 0.06f, 1.15f, 1.75f);
            float inset = t * 0.5f;
            float iw = MathF.Max(8f, w - inset * 2f);
            float ih = MathF.Max(8f, h - inset * 2f);
            float icx = MathF.Max(0f, cutX - inset);
            float icy = MathF.Max(0f, cutY - inset);
            var col = new Vector4(0.30f, 0.85f, 1.0f, 0.78f);
            float ix = inset, iy = inset;
            Stroke(new Vector2(ix + icx, iy), new Vector2(ix + iw - icx, iy), col, t);
            Stroke(new Vector2(ix + iw - icx, iy), new Vector2(ix + iw, iy + icy), col, t);
            Stroke(new Vector2(ix + iw, iy + icy), new Vector2(ix + iw, iy + ih - icy), col, t);
            Stroke(new Vector2(ix + iw, iy + ih - icy), new Vector2(ix + iw - icx, iy + ih), col, t);
            Stroke(new Vector2(ix + iw - icx, iy + ih), new Vector2(ix + icx, iy + ih), col, t);
            Stroke(new Vector2(ix + icx, iy + ih), new Vector2(ix, iy + ih - icy), col, t);
            Stroke(new Vector2(ix, iy + ih - icy), new Vector2(ix, iy + icy), col, t);
            Stroke(new Vector2(ix, iy + icy), new Vector2(ix + icx, iy), col, t);

            float vigW = MathF.Max(18f, w * 0.12f);
            float vigY = cutY + 1f;
            float vigH = MathF.Max(1f, h - cutY * 2f - 2f);
            float leftW = MathF.Min(cutX + vigW * 0.35f, vigW);
            var v0 = new Vector4(0.01f, 0.03f, 0.06f, 0.55f);
            var v1 = new Vector4(0.01f, 0.03f, 0.06f, 0f);
            DrawRectGradient(new Vector2(0f, vigY), new Vector2(leftW, vigH), v0, v1, null, BlendMode.Alpha);
            DrawRectGradient(new Vector2(w - leftW, vigY), new Vector2(leftW, vigH), v1, v0, null, BlendMode.Alpha);
        }

        static float CompassWrap(float d)
        {
            d %= 360f;
            if (d > 180f) d -= 360f;
            if (d < -180f) d += 360f;
            return d;
        }

        static float CompassEdgeFade(float x, float cx)
        {
            float halfW = MathF.Max(1f, cx);
            float t = MathF.Abs(x - cx) / halfW;
            float u = Math.Clamp((t - 0.52f) / 0.46f, 0f, 1f);
            return 1f - u * u * (3f - 2f * u);
        }

        /// <summary>HUD helper: compass tick marks for a heading in degrees (one host call).</summary>
        public void DrawCompassTicks(float w, float h, float heading)
        {
            float cx = w * 0.5f;
            float pxPerDeg = w / 118f;
            float half = 59f;
            int first = (int)MathF.Floor((heading - half - 15f) / 15f);
            int last = (int)MathF.Ceiling((heading + half + 15f) / 15f);
            for (int i = first; i <= last; i++)
            {
                float delta = CompassWrap(i * 15f - heading);
                if (MathF.Abs(delta) > half + 2f) continue;
                float x = cx + delta * pxPerDeg;
                float fade = CompassEdgeFade(x, cx);
                if (fade < 0.04f) continue;
                bool major = i % 6 == 0, midTick = i % 2 == 0;
                float tickH = h * 0.18f, thick = 1.05f, amp = 0.45f;
                if (major) { tickH = h * 0.42f; thick = 1.35f; amp = 1f; }
                else if (midTick) { tickH = h * 0.28f; amp = 0.75f; }
                var col = new Vector4(0.28f, 0.72f, 0.92f, 0.55f * fade * amp);
                DrawRect(new Vector2(x - thick * 0.5f, h * 0.52f), new Vector2(thick, tickH), col, null, BlendMode.Alpha);
            }
        }

        /// <summary>HUD helper: compass centre pip (one host call).</summary>
        public void DrawCompassPip(float w, float h)
        {
            float cx = w * 0.5f;
            float tipY = h * 0.38f;
            float half = Math.Clamp(h * 0.12f, 3.5f, 6f);
            var pip = new Vector4(0.55f, 0.95f, 1.0f, 1f);
            DrawQuad(new Vector2(cx - half, 2f), new Vector2(cx + half, 2f), new Vector2(cx, tipY), new Vector2(cx, tipY), pip, null);
            DrawRect(new Vector2(cx - 0.575f, tipY + 1f), new Vector2(1.15f, h - tipY - 4f),
                new Vector4(pip.X, pip.Y, pip.Z, 0.65f), null, BlendMode.Alpha);
        }

        void Stroke(Vector2 a, Vector2 b, Vector4 color, float thickness)
        {
            float dx = b.X - a.X, dy = b.Y - a.Y;
            float len = MathF.Sqrt(dx * dx + dy * dy);
            if (len < 0.01f) return;
            DrawRectRotated(a, new Vector2(len, thickness), color, MathF.Atan2(dy, dx),
                new Vector2(0f, thickness * 0.5f), null, BlendMode.Alpha);
        }

        public void DrawQuad(Vector2 p1, Vector2 p2, Vector2 p3, Vector2 p4, Vector4 color, Tex2D? tex = null)
        {
            DrawQuad(p1, p2, p3, p4, color, tex, Vector2.Zero, Vector2.One);
        }

        public void DrawQuad(Vector2 p1, Vector2 p2, Vector2 p3, Vector2 p4, Vector4 color, Tex2D? tex, Vector2 uvMin, Vector2 uvMax, BlendMode mode = BlendMode.Alpha)
        {
            // Solid quads use the UI atlas's white pixel (same as rectangles), so they batch with text instead of
            // alternating texture every time a glyph and a fill are drawn.
            ResolveSolidFill(ref tex, ref uvMin, ref uvMax);
            ulong textureId = ResolveTextureId(tex, out _);
            _cmdWriter.DrawQuad(p1, p2, p3, p4, color, textureId, uvMin, uvMax, (int)mode);
        }

        public void DrawRectOutline(Vector2 position, Vector2 size, Vector4 color, float thickness = 1.0f)
        {
            ApplyThinStrokeCompensation(ref thickness, ref color);
            if (SdfRectOutlines && _state.CrossTextureBatching)
            {
                // Shape quad one pixel larger on each side: after the shader's inset its edge is the rectangle's edge,
                // and the ring of width 'thickness' sits inside, as the four edge quads do.
                _cmdWriter.DrawRoundedOutline(position.X - 1f, position.Y - 1f, size.X + 2f, size.Y + 2f,
                    color, 0f, thickness, (int)BlendMode.Alpha);
                return;
            }
            _cmdWriter.DrawRectOutline(position.X, position.Y, size.X, size.Y, color, thickness);
        }

        public void DrawRoundedRect(Vector2 position, Vector2 size, Vector4 color, Tex2D? tex, float radius, float blurRadius = 0.0f, float glassBrightness = 1.0f, BlendMode mode = BlendMode.Alpha)
        {
            DrawRoundedRect(position, size, color, tex, Vector2.Zero, Vector2.One, radius, blurRadius, glassBrightness, mode);
        }

        public void DrawRoundedRect(Vector2 position, Vector2 size, Vector4 color, Tex2D? tex, Vector2 uvMin, Vector2 uvMax, float radius, float blurRadius = 0.0f, float glassBrightness = 1.0f, BlendMode mode = BlendMode.Alpha)
        {
            // Fill-only rounded rects stay in the default batch (no pipeline switch, no flush).
            if (_state.CrossTextureBatching && _halPipelineRounded != null && radius >= 0.5f && blurRadius <= 0.01f)
            {
                ulong fillTex = ResolveTextureId(tex, out _);
                _cmdWriter.DrawRoundedFill(position.X, position.Y, size.X, size.Y, color, color,
                    fillTex, uvMin, uvMax, radius, (int)mode, vertical: false);
                return;
            }
            if (_halPipelineRounded == null || radius < 0.5f)
            {
                DrawRect(position, size, color, tex, uvMin, uvMax, mode);
                return;
            }

            ulong textureId = ResolveTextureId(tex, out _);
            RecordDrawWithPipeline(() => _cmdWriter.DrawRoundedRect(
                position.X, position.Y, size.X, size.Y, color,
                textureId, uvMin, uvMax, radius, blurRadius, glassBrightness, (int)mode),
                _halPipelineRounded);
        }

        public void DrawRoundedRect(Vector2 position, Vector2 size, Vector4 color, float radius, BlendMode mode = BlendMode.Alpha)
        {
            DrawRoundedRect(position, size, color, null, radius, 0.0f, 1.0f, mode);
        }

        public void DrawRoundedRectGradientVertical(Vector2 position, Vector2 size, Vector4 colorTop, Vector4 colorBottom, float radius, BlendMode mode = BlendMode.Alpha)
        {
            if (_state.CrossTextureBatching && _halPipelineRounded != null && radius >= 0.5f)
            {
                ulong fillTex = ResolveTextureId(null, out _);
                _cmdWriter.DrawRoundedFill(position.X, position.Y, size.X, size.Y, colorTop, colorBottom,
                    fillTex, Vector2.Zero, Vector2.One, radius, (int)mode, vertical: true);
                return;
            }
            if (_halPipelineRounded == null || radius < 0.5f)
            {
                DrawRectGradientVertical(position, size, colorTop, colorBottom, null, mode);
                return;
            }

            RecordDrawWithPipeline(() => _cmdWriter.DrawRoundedRectGradientVertical(
                position.X, position.Y, size.X, size.Y,
                colorTop, colorBottom, radius, (int)mode),
                _halPipelineRounded);
        }

        public void DrawRoundedRectOutline(Vector2 position, Vector2 size, Vector4 color, float radius, float thickness = 1.0f, BlendMode mode = BlendMode.Alpha)
        {
            ApplyThinStrokeCompensation(ref thickness, ref color);
            if (_state.CrossTextureBatching && _halPipelineRounded != null && radius >= 0.5f)
            {
                _cmdWriter.DrawRoundedOutline(position.X, position.Y, size.X, size.Y, color, radius, thickness, (int)mode);
                return;
            }
            if (_halPipelineRounded == null || radius < 0.5f)
            {
                // Already compensated â€” call writer directly (DrawRectOutline would boost again).
                _cmdWriter.DrawRectOutline(position.X, position.Y, size.X, size.Y, color, thickness);
                return;
            }

            RecordDrawWithPipeline(() => _cmdWriter.DrawRoundedRectOutline(
                position.X, position.Y, size.X, size.Y, color, radius, thickness, (int)mode),
                _halPipelineRounded);
        }

        public void DrawQuadOutline(Vector2 p1, Vector2 p2, Vector2 p3, Vector2 p4, Vector4 color, float thickness = 1.0f)
        {
            DrawLine(p1, p2, color, thickness);
            DrawLine(p2, p3, color, thickness);
            DrawLine(p3, p4, color, thickness);
            DrawLine(p4, p1, color, thickness);
        }

        public void DrawLine(Vector2 start, Vector2 end, Vector4 color, float thickness = 1.0f)
        {
            if (thickness > 0.01f && thickness < 3.25f)
            {
                float ang = MathF.Atan2(end.Y - start.Y, end.X - start.X);
                bool strong = ShouldBoostThinStroke(localRotationRadians: ang);
                CompensateThinUiStroke(ref thickness, ref color, strong);
            }
            _cmdWriter.DrawLine(start, end, color, thickness);
        }

        /// <summary>Queue a line with no thin-stroke atan2 (mini-map / debug batches).</summary>
        public void DrawLineRaw(Vector2 start, Vector2 end, Vector4 color, float thickness = 1.5f)
        {
            _cmdWriter.DrawLine(start, end, color, thickness);
        }

        /// <summary>
        /// Pile many screen-space line segments into one Draw2D command (glyph-scratch style).
        /// Expands to one GPU triangle batch on flush â€” not N <see cref="DrawLine"/> slots.
        /// Skips per-line thin-stroke atan2 â€” use thickness â‰¥ ~1.5 for mini-maps.
        /// </summary>
        public unsafe void DrawLinesBatched(ReadOnlySpan<Draw2DLineSeg> lines, Vector4 color, float thickness = 1.5f)
        {
            if (lines.Length == 0)
                return;

            int offset;
            fixed (Draw2DLineSeg* ptr = lines)
            {
                offset = _state.AppendLineScratch(ptr, lines.Length);
            }
            _cmdWriter.DrawLines(color, thickness, offset, lines.Length);
        }

        public void DrawStreak(Vector2 start, Vector2 end, float width, Vector4 color, Tex2D? tex = null, BlendMode mode = BlendMode.Alpha)
        {
            DrawStreak(start, end, width, width, color, tex, mode);
        }

        public void DrawStreak(Vector2 start, Vector2 end, float startWidth, float endWidth, Vector4 color, Tex2D? tex = null, BlendMode mode = BlendMode.Alpha)
        {
            ulong textureId = ResolveTextureId(tex, out _);
            _cmdWriter.DrawStreak(start, end, startWidth, endWidth, color, textureId, (int)mode);
        }

        /// <summary>
        /// When true, <see cref="DrawCircle"/> draws a filled circle as one shape quad (signed-distance edge in the
        /// bindless shader) instead of a fan of <c>segments</c> triangles. Edge pixels differ slightly from the fan.
        /// </summary>
        public static bool SdfCircleFills { get; set; } = true;

        /// <summary>
        /// When true, <see cref="DrawRectOutline"/> draws the ring as one shape quad (inside the rectangle, like the four
        /// edge quads) instead of four quads. Edge pixels differ slightly.
        /// </summary>
        public static bool SdfRectOutlines { get; set; } = true;

        public void DrawCircle(Vector2 center, float radius, Vector4 color, int segments = 32)
        {
            if (SdfCircleFills && _state.CrossTextureBatching && radius > 0f)
            {
                // The shader insets its shape by one pixel, so the quad is two pixels larger than the circle and the
                // corner radius equals the half-size of the inset shape: a circle of exactly 'radius'.
                float outer = radius + 1f;
                Tex2D? tex = null;
                Vector2 uvMin = Vector2.Zero, uvMax = Vector2.One;
                ResolveSolidFill(ref tex, ref uvMin, ref uvMax);
                ulong textureId = ResolveTextureId(tex, out _);
                _cmdWriter.DrawRoundedFill(center.X - outer, center.Y - outer, outer * 2f, outer * 2f,
                    color, color, textureId, uvMin, uvMax, radius, (int)BlendMode.Alpha, false);
                return;
            }
            _cmdWriter.DrawCircle(center, radius, color, segments);
        }

        /// <summary>
        /// When true, <see cref="DrawCircleOutline"/> draws the ring as one rounded-outline quad (signed-distance
        /// shader) instead of <c>segments</c> line quads. Much cheaper to record, but edge pixels are anti-aliased
        /// differently, so output changes slightly. Off by default: existing output stays identical.
        /// </summary>
        public static bool SdfCircleOutlines { get; set; } = true;

        /// <summary>
        /// Thickness multiplier applied to SDF rings. Tuned by sweep (DrawIntegrityTests): 1.1 matches the segment
        /// ring's brightness at radius 20 and 1.2 at radius 8, so 1.15 is the compromise. Brightness only; the
        /// edge pixels still differ (about 9%) because the shader anti-aliases differently.
        /// </summary>
        public static float SdfThicknessScale { get; set; } = 1.15f;

        public void DrawCircleOutline(Vector2 center, float radius, Vector4 color, float thickness = 1.0f, int segments = 32)
        {
            if (SdfCircleOutlines && _halPipelineRounded != null && radius > 0f && thickness > 0f)
            {
                // The ring's outer edge is radius + t/2; a rounded square of that half-size with border t has its
                // inner edge at radius - t/2, which is the same ring.
                float t = thickness * SdfThicknessScale;
                float outer = radius + t * 0.5f;
                DrawRoundedRectOutline(center - new Vector2(outer, outer), new Vector2(outer * 2f, outer * 2f), color, outer, t);
                return;
            }

            // Circles always have curved/diagonal coverage â€” use strong boost when thin.
            if (thickness > 0.01f && thickness < 3.25f)
                CompensateThinUiStroke(ref thickness, ref color, strong: true);
            _cmdWriter.DrawCircleOutline(center, radius, color, thickness, segments);
        }

        public void DrawFBOToFBO(RenderTarget2D src, RenderTarget2D? dst, Shader? shader = null, BlendMode mode = BlendMode.Solid)
        {
        }

        public void DrawFBOToScreenToCurrentFBO()
        {
        }

        public void DrawFBOToScreen(RenderTarget2D fbo, BlendMode mode = BlendMode.Solid)
        {
        }

        public void DrawFBOToScreen(RenderTarget2D fbo, Vector2 position, Vector2 size, BlendMode mode = BlendMode.Solid)
        {
        }

        /// <summary>
        /// Rebuild 2D pipelines after the swapchain color format changes (SDR â†” HDR).
        /// </summary>
        public void RecreateSwapchainPipelines()
        {
            try { _halPipelineDefault?.Dispose(); } catch { }
            try { _halPipelineBlur?.Dispose(); } catch { }
            try { _halPipelineRounded?.Dispose(); } catch { }
            try { _halPipelineGlitch?.Dispose(); } catch { }
            DisposeGuiMsaaPipelines();
            try { _halPipelinePremul?.Dispose(); } catch { }
            try { _halPipelineOpaque?.Dispose(); } catch { }
            try { _halPipelineOpaqueMsaa?.Dispose(); } catch { }
            _halPipelinePremul = null;
            _halPipelineOpaque = null;
            _halPipelineOpaqueMsaa = null;
            _opaqueMsaaPipelineSamples = 0;
            _halPipelineDefault = _api.Create2DPipeline(Vivid3D.Graphics.PipelineKind2D.Default);
            try
            {
                _halPipelineBlur = _api.Create2DPipeline(Vivid3D.Graphics.PipelineKind2D.Blur);
                _halPipelineRounded = _api.Create2DPipeline(Vivid3D.Graphics.PipelineKind2D.RoundedRect);
                _halPipelineGlitch = _api.Create2DPipeline(Vivid3D.Graphics.PipelineKind2D.Glitch);
            }
            catch (Exception ex) { Console.WriteLine($"Warning: Could not reload optional 2D shaders: {ex.Message}"); }
            _currentPipeline = _halPipelineDefault;
        }

        public void Dispose()
        {
            _state.Dispose();
            _halPipelineDefault.Dispose();
            _halPipelineBlur?.Dispose();
            _halPipelineRounded?.Dispose();
            _halPipelineGlitch?.Dispose();
            DisposeGuiMsaaPipelines();
            try { _halPipelinePremul?.Dispose(); } catch { }
            try { _halPipelineOpaque?.Dispose(); } catch { }
            try { _halPipelineOpaqueMsaa?.Dispose(); } catch { }
            _halPipelinePremul = null;
            _halPipelineOpaque = null;
            _halPipelineOpaqueMsaa = null;
            foreach (var vbo in _halVbos)
                vbo.Dispose();
            foreach (var cmd in _halCmdBuffers)
                cmd.Dispose();
            foreach (var fence in _slotFences)
                fence.Dispose();
            _halWhite.Dispose();
            lock (_liveInstances)
                _liveInstances.Remove(this);
        }
    }
}
