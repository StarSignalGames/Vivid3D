using System;
using System.Runtime.CompilerServices;
using OpenTK.Mathematics;

namespace Virtual3D.Graphics
{
    /// <summary>
    /// API-agnostic 2D immediate-mode renderer.
    /// Depends only on <see cref="GraphicsAPI"/> and resource abstractions —
    /// never on Silk.NET.Vulkan or Direct3D12 types.
    /// </summary>
    public unsafe sealed class Draw2D : IDisposable
    {
        public const int MaxQuads = 32768;
        public const int MaxVertices = MaxQuads * 6;

        private readonly GraphicsAPI _api;
        private readonly CommandBuffer[] _commandBuffers;
        private readonly GPUBuffer[] _vbos;
        private readonly Texture _whiteTexture;
        private readonly PipelineState _pipelineDefault;
        private readonly PipelineState? _pipelineBlur;
        private readonly PipelineState? _pipelineRounded;
        private readonly PipelineState? _pipelineGlitch;

        private CommandBuffer? _externalCommandBuffer;
        private ColorTargetInfo _colorTargetOverride;
        private bool _hasColorTargetOverride;
        private PipelineState _currentPipeline;
        private Texture? _currentTexture;

        private int _screenWidth;
        private int _screenHeight;
        private int _vertexCount;
        private bool _recording;
        private bool _insideColorPass;
        private bool _disposed;
        private bool _ownsSubmit;

        // Redundant-state elimination (zero alloc).
        private Viewport _lastViewport;
        private ScissorRect _lastScissor;
        private nint _lastPipelineHandle;
        private nint _lastTextureHandle;
        private bool _stateDirty = true;

        private Matrix4 _projection;

        public static Draw2D? Current { get; private set; }

        public GraphicsAPI API => _api;
        public Texture WhiteTexture => _whiteTexture;
        public Matrix4 Projection => _projection;
        public int ScreenWidth => _screenWidth;
        public int ScreenHeight => _screenHeight;
        public int VertexCount => _vertexCount;

        public CommandBuffer ActiveCommandBuffer
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                if (_externalCommandBuffer != null)
                    return _externalCommandBuffer;
                return _commandBuffers[_api.CurrentFrameIndex % (uint)_commandBuffers.Length];
            }
        }

        private GPUBuffer CurrentVbo => _vbos[_api.CurrentFrameIndex % (uint)_vbos.Length];

        public Draw2D(GraphicsAPI api, int width, int height)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            _screenWidth = Math.Max(1, width);
            _screenHeight = Math.Max(1, height);

            uint frames = Math.Max(1u, api.MaxFramesInFlight);
            _commandBuffers = new CommandBuffer[frames];
            for (int i = 0; i < _commandBuffers.Length; i++)
                _commandBuffers[i] = api.CreateCommandBuffer();

            ulong vboBytes = (ulong)(MaxVertices * Vertex2D.Stride);
            _vbos = new GPUBuffer[frames];
            for (int i = 0; i < _vbos.Length; i++)
            {
                _vbos[i] = api.CreateBuffer(vboBytes, GPUBufferUsage.Vertex, GPUMemoryUsage.HostVisible);
                if (_vbos[i].MappedData == null)
                    throw new InvalidOperationException("Draw2D requires a host-visible vertex buffer mapping.");
            }

            _whiteTexture = api.CreateTexture2D(1, 1);
            Span<byte> white = stackalloc byte[4] { 255, 255, 255, 255 };
            _whiteTexture.UploadRGBA8(white);

            _pipelineDefault = api.Create2DPipeline(PipelineKind2D.Default);
            try
            {
                _pipelineBlur = api.Create2DPipeline(PipelineKind2D.Blur);
                _pipelineRounded = api.Create2DPipeline(PipelineKind2D.RoundedRect);
                _pipelineGlitch = api.Create2DPipeline(PipelineKind2D.Glitch);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Draw2D] Optional pipelines unavailable: {ex.Message}");
            }

            _currentPipeline = _pipelineDefault;
            _currentTexture = _whiteTexture;
            RebuildProjection();
        }

        /// <summary>
        /// Convenience ctor using the global <see cref="Graphics.API"/> singleton.
        /// </summary>
        public Draw2D(int width, int height)
            : this(Graphics.API, width, height)
        {
        }

        public void Resize(int width, int height)
        {
            ThrowIfDisposed();
            _screenWidth = Math.Max(1, width);
            _screenHeight = Math.Max(1, height);
            RebuildProjection();
            _stateDirty = true;
        }

        /// <summary>
        /// Begin a frame using an externally recorded command buffer and explicit color target.
        /// Caller owns submit; Draw2D will not call <see cref="GraphicsAPI.Submit"/>.
        /// </summary>
        public void Begin(CommandBuffer cmd, in ColorTargetInfo colorTarget, BlendMode2D mode = BlendMode2D.Alpha)
        {
            _externalCommandBuffer = cmd;
            _colorTargetOverride = colorTarget;
            _hasColorTargetOverride = true;
            _ownsSubmit = false;
            BeginCore(mode);
        }

        /// <summary>
        /// Begin a frame using an externally recorded command buffer.
        /// Uses <see cref="GraphicsAPI.CurrentColorTarget"/> (requires an active BeginFrame).
        /// </summary>
        public void Begin(CommandBuffer cmd, BlendMode2D mode = BlendMode2D.Alpha)
        {
            _externalCommandBuffer = cmd;
            _hasColorTargetOverride = false;
            _ownsSubmit = false;
            BeginCore(mode);
        }

        /// <summary>
        /// Begin a frame on an owned command buffer targeting an already-acquired swapchain image
        /// (LightWindow owns acquire/present; Draw2D still submits its own command buffer).
        /// </summary>
        public void Begin(in ColorTargetInfo colorTarget, BlendMode2D mode = BlendMode2D.Alpha)
        {
            _externalCommandBuffer = null;
            _colorTargetOverride = colorTarget;
            _hasColorTargetOverride = true;
            _ownsSubmit = true;
            BeginCore(mode);
        }

        public void Begin(BlendMode2D mode = BlendMode2D.Alpha)
        {
            _externalCommandBuffer = null;
            _hasColorTargetOverride = false;
            _ownsSubmit = true;
            BeginCore(mode);
        }

        private void BeginCore(BlendMode2D mode)
        {
            ThrowIfDisposed();
            Current = this;
            _ = mode;

            _vertexCount = 0;
            _currentPipeline = _pipelineDefault;
            _currentTexture = _whiteTexture;
            _stateDirty = true;
            _insideColorPass = false;
            _recording = true;

            if (_externalCommandBuffer == null)
                ActiveCommandBuffer.Begin();
        }

        public void End()
        {
            ThrowIfDisposed();
            if (!_recording)
                return;

            Flush();

            CommandBuffer cmd = ActiveCommandBuffer;
            if (_insideColorPass)
            {
                cmd.EndColorPass();
                _insideColorPass = false;
            }

            if (_ownsSubmit)
            {
                cmd.End();
                _api.Submit(cmd);
            }

            _externalCommandBuffer = null;
            _hasColorTargetOverride = false;
            _ownsSubmit = false;
            _recording = false;
            if (ReferenceEquals(Current, this))
                Current = null;
        }

        /// <summary>
        /// Upload pending quads and issue draw calls on the active command buffer.
        /// Allocation-free: vertices were written directly into the mapped VBO.
        /// </summary>
        public void Flush()
        {
            ThrowIfDisposed();
            if (!_recording || _vertexCount == 0)
                return;

            // D3D12 scissor is always on; empty clip would only warn and write nothing.
            if (_lastScissor.Width <= 0 || _lastScissor.Height <= 0)
            {
                _vertexCount = 0;
                return;
            }

            CommandBuffer cmd = ActiveCommandBuffer;
            EnsureInsideColorPass(cmd);
            BindDrawState(cmd);

            CurrentVbo.FlushMappedRange(0, (ulong)_vertexCount * (ulong)Vertex2D.Stride);
            cmd.BindVertexBuffer(CurrentVbo, 0);
            cmd.Draw((uint)_vertexCount);

            _vertexCount = 0;
        }

        public void SetPipeline(PipelineKind2D kind)
        {
            ThrowIfDisposed();
            PipelineState next = kind switch
            {
                PipelineKind2D.Blur when _pipelineBlur != null => _pipelineBlur,
                PipelineKind2D.RoundedRect when _pipelineRounded != null => _pipelineRounded,
                PipelineKind2D.Glitch when _pipelineGlitch != null => _pipelineGlitch,
                _ => _pipelineDefault
            };

            if (!ReferenceEquals(_currentPipeline, next))
            {
                Flush();
                _currentPipeline = next;
                _stateDirty = true;
            }
        }

        public void SetTexture(Texture? texture)
        {
            ThrowIfDisposed();
            Texture tex = texture ?? _whiteTexture;
            if (!ReferenceEquals(_currentTexture, tex))
            {
                Flush();
                _currentTexture = tex;
                _stateDirty = true;
            }
        }

        public void PushScissor(int x, int y, int width, int height)
        {
            ThrowIfDisposed();
            Flush();
            if (width <= 0 || height <= 0)
            {
                // Keep last valid scissor; callers that draw into an empty clip should no-op at draw time.
                _lastScissor = new ScissorRect { X = x, Y = y, Width = 0, Height = 0 };
                return;
            }
            EnsureInsideColorPass(ActiveCommandBuffer);
            CommandBuffer cmd = ActiveCommandBuffer;
            var scissor = new ScissorRect { X = x, Y = y, Width = width, Height = height };
            cmd.SetScissor(in scissor);
            _lastScissor = scissor;
        }

        public void PopScissor()
        {
            ThrowIfDisposed();
            Flush();
            EnsureInsideColorPass(ActiveCommandBuffer);
            ApplyViewportScissor(ActiveCommandBuffer, force: true);
        }

        /// <summary>
        /// Draw a screen-aligned colored quad (optionally textured).
        /// Writes 6 vertices (two triangles) into the mapped VBO.
        /// </summary>
        public void DrawRect(float x, float y, float w, float h, float r, float g, float b, float a, Texture? texture = null)
        {
            DrawRect(x, y, w, h, r, g, b, a, 0f, 0f, 1f, 1f, texture);
        }

        public void DrawRect(
            float x, float y, float w, float h,
            float r, float g, float b, float a,
            float u0, float v0, float u1, float v1,
            Texture? texture = null)
        {
            ThrowIfDisposed();
            if (!_recording)
                throw new InvalidOperationException("Draw2D.Begin must be called before DrawRect.");

            SetTexture(texture);

            if (_vertexCount + 6 > MaxVertices)
                Flush();

            Vertex2D* verts = (Vertex2D*)CurrentVbo.MappedData + _vertexCount;
            float x1 = x + w;
            float y1 = y + h;

            // Triangle 0: TL, TR, BR
            verts[0] = Vertex2D.Create(x, y, u0, v0, r, g, b, a);
            verts[1] = Vertex2D.Create(x1, y, u1, v0, r, g, b, a);
            verts[2] = Vertex2D.Create(x1, y1, u1, v1, r, g, b, a);
            // Triangle 1: TL, BR, BL
            verts[3] = verts[0];
            verts[4] = verts[2];
            verts[5] = Vertex2D.Create(x, y1, u0, v1, r, g, b, a);

            _vertexCount += 6;
        }

        /// <summary>
        /// Draw a full-screen (or region) textured quad — typical UI blit / present helper.
        /// </summary>
        public void DrawScreenQuad(Texture texture, float x, float y, float w, float h)
        {
            DrawRect(x, y, w, h, 1f, 1f, 1f, 1f, 0f, 0f, 1f, 1f, texture);
        }

        /// <summary>
        /// Draw a filled rounded rectangle using the optional rounded-rect pipeline.
        /// Falls back to a regular rect when that pipeline is unavailable.
        /// </summary>
        public void DrawRoundedRect(
            float x, float y, float w, float h,
            float r, float g, float b, float a,
            float radius)
        {
            ThrowIfDisposed();
            if (!_recording)
                throw new InvalidOperationException("Draw2D.Begin must be called before DrawRoundedRect.");

            if (_pipelineRounded == null || radius < 0.5f)
            {
                DrawRect(x, y, w, h, r, g, b, a);
                return;
            }

            PipelineState previous = _currentPipeline;
            SetPipeline(PipelineKind2D.RoundedRect);
            SetTexture(_whiteTexture);

            if (_vertexCount + 6 > MaxVertices)
                Flush();

            // Ensure pass + pipeline bound, then push fragment constants at offset 64.
            CommandBuffer cmd = ActiveCommandBuffer;
            EnsureInsideColorPass(cmd);
            BindDrawState(cmd);

            var push = new RoundedRectPushConstants
            {
                SizeX = w,
                SizeY = h,
                Radius = radius,
                Thickness = 0f,
                BorderR = r,
                BorderG = g,
                BorderB = b,
                BorderA = a,
                BlurRadius = 0f,
                GlassBrightness = 1f
            };
            cmd.PushConstants(64, (uint)sizeof(RoundedRectPushConstants), &push);

            // Vertices for this quad (BindDrawState already ran; append without re-binding).
            Vertex2D* verts = (Vertex2D*)CurrentVbo.MappedData + _vertexCount;
            float x1 = x + w;
            float y1 = y + h;
            verts[0] = Vertex2D.Create(x, y, 0f, 0f, r, g, b, a);
            verts[1] = Vertex2D.Create(x1, y, 1f, 0f, r, g, b, a);
            verts[2] = Vertex2D.Create(x1, y1, 1f, 1f, r, g, b, a);
            verts[3] = verts[0];
            verts[4] = verts[2];
            verts[5] = Vertex2D.Create(x, y1, 0f, 1f, r, g, b, a);
            _vertexCount += 6;

            Flush();
            _currentPipeline = previous;
            _stateDirty = true;
        }

        /// <summary>
        /// Draw a captured region through the digital-glitch fragment shader.
        /// Falls back to a plain blit when that pipeline is unavailable.
        /// </summary>
        public void DrawGlitched(
            float x, float y, float w, float h, Texture texture,
            float intensity, float time,
            float rgbSplit = 8f, float bandCount = 48f, float blockPx = 28f,
            float decode = 1f)
        {
            ThrowIfDisposed();
            if (!_recording)
                throw new InvalidOperationException("Draw2D.Begin must be called before DrawGlitched.");

            bool needsShader = intensity >= 0.001f || decode < 0.999f;
            if (_pipelineGlitch == null || !needsShader)
            {
                DrawRect(x, y, w, h, 1f, 1f, 1f, 1f, texture);
                return;
            }

            PipelineState previous = _currentPipeline;
            SetPipeline(PipelineKind2D.Glitch);
            SetTexture(texture);

            if (_vertexCount + 6 > MaxVertices)
                Flush();

            CommandBuffer cmd = ActiveCommandBuffer;
            EnsureInsideColorPass(cmd);
            BindDrawState(cmd);

            var push = new GlitchPushConstants
            {
                ResolutionX = texture.Width,
                ResolutionY = texture.Height,
                Intensity = intensity,
                Time = time,
                RgbSplit = rgbSplit,
                BandCount = bandCount,
                BlockPx = blockPx,
                Decode = decode
            };
            cmd.PushConstants(64, (uint)sizeof(GlitchPushConstants), &push);

            Vertex2D* verts = (Vertex2D*)CurrentVbo.MappedData + _vertexCount;
            float x1 = x + w;
            float y1 = y + h;
            verts[0] = Vertex2D.Create(x, y, 0f, 0f, 1f, 1f, 1f, 1f);
            verts[1] = Vertex2D.Create(x1, y, 1f, 0f, 1f, 1f, 1f, 1f);
            verts[2] = Vertex2D.Create(x1, y1, 1f, 1f, 1f, 1f, 1f, 1f);
            verts[3] = verts[0];
            verts[4] = verts[2];
            verts[5] = Vertex2D.Create(x, y1, 0f, 1f, 1f, 1f, 1f, 1f);
            _vertexCount += 6;

            Flush();
            _currentPipeline = previous;
            _stateDirty = true;
        }

        /// <summary>
        /// Push the orthographic projection (64 bytes) as vertex-stage constants.
        /// OpenTK stores matrices row-major; GLSL expects column-major — transpose on upload.
        /// </summary>
        public void PushProjection(CommandBuffer? cmd = null)
        {
            ThrowIfDisposed();
            cmd ??= ActiveCommandBuffer;

            Matrix4 gpu = Matrix4.Transpose(_projection);
            cmd.PushConstants(0, 64, &gpu);
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            if (_recording)
                End();

            _pipelineRounded?.Dispose();
            _pipelineBlur?.Dispose();
            _pipelineGlitch?.Dispose();
            _pipelineDefault.Dispose();
            _whiteTexture.Dispose();
            foreach (var vbo in _vbos)
                vbo.Dispose();

            for (int i = 0; i < _commandBuffers.Length; i++)
                _commandBuffers[i].Dispose();

            if (ReferenceEquals(Current, this))
                Current = null;

            _disposed = true;
            GC.SuppressFinalize(this);
        }

        private void EnsureInsideColorPass(CommandBuffer cmd)
        {
            if (_insideColorPass)
                return;

            ColorTargetInfo target = _hasColorTargetOverride
                ? _colorTargetOverride
                : _api.CurrentColorTarget;

            // Prefer Draw2D screen size when smaller than the swapchain extent (letterboxing-safe).
            if (target.Width == 0 || target.Height == 0)
            {
                target.Width = (uint)_screenWidth;
                target.Height = (uint)_screenHeight;
            }

            cmd.BeginColorPass(in target, clear: false, 0f, 0f, 0f, 0f);
            _insideColorPass = true;
            _stateDirty = true;
            ApplyViewportScissor(cmd, force: true);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void BindDrawState(CommandBuffer cmd)
        {
            if (_stateDirty || _lastPipelineHandle != _currentPipeline.NativeHandle)
            {
                cmd.BindPipeline(_currentPipeline);
                _lastPipelineHandle = _currentPipeline.NativeHandle;
                PushProjection(cmd);
            }

            Texture tex = _currentTexture ?? _whiteTexture;
            if (_stateDirty || _lastTextureHandle != tex.NativeHandle)
            {
                cmd.BindTexture(tex, 0);
                _lastTextureHandle = tex.NativeHandle;
            }

            _stateDirty = false;
        }

        private void ApplyViewportScissor(CommandBuffer cmd, bool force = false)
        {
            var vp = Viewport.FromSize(_screenWidth, _screenHeight);
            var sc = ScissorRect.FromSize(_screenWidth, _screenHeight);

            if (force ||
                vp.Width != _lastViewport.Width || vp.Height != _lastViewport.Height ||
                vp.X != _lastViewport.X || vp.Y != _lastViewport.Y)
            {
                cmd.SetViewport(in vp);
                _lastViewport = vp;
            }

            if (force ||
                sc.Width != _lastScissor.Width || sc.Height != _lastScissor.Height ||
                sc.X != _lastScissor.X || sc.Y != _lastScissor.Y)
            {
                cmd.SetScissor(in sc);
                _lastScissor = sc;
            }
        }

        private void RebuildProjection()
        {
            // Top-left origin (y+ down), matching engine UI space.
            Matrix4 ortho = Matrix4.CreateOrthographicOffCenter(0f, _screenWidth, _screenHeight, 0f, -1000f, 1000f);
            // Vulkan clip Z is [0,1]; OpenTK ortho produces OpenGL-style [-1,1].
            Matrix4 zRemap = new Matrix4(
                1f, 0f, 0f, 0f,
                0f, 1f, 0f, 0f,
                0f, 0f, 0.5f, 0f,
                0f, 0f, 0.5f, 1f);
            _projection = ortho * zRemap;
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(Draw2D));
        }
    }

    /// <summary>
    /// Blend mode request for Begin(). Concrete blend state lives in <see cref="PipelineState"/>.
    /// Mirrors <c>Virtual3D.Draw.BlendMode</c> without coupling to the legacy renderer.
    /// </summary>
    public enum BlendMode2D : byte
    {
        Solid = 0,
        Alpha = 1,
        Additive = 2,
        Max = 3,
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    internal struct GlitchPushConstants
    {
        public float ResolutionX;
        public float ResolutionY;
        public float Intensity;
        public float Time;
        public float RgbSplit;
        public float BandCount;
        public float BlockPx;
        public float Decode;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    internal struct RoundedRectPushConstants
    {
        public float SizeX;
        public float SizeY;
        public float Radius;
        public float Thickness;
        public float BorderR;
        public float BorderG;
        public float BorderB;
        public float BorderA;
        public float BlurRadius;
        public float GlassBrightness;
    }
}
