using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;

namespace Vivid3D.Draw
{
    /// <summary>
    /// Managed CPU-side Draw2D state (command buffer, vertex packing, transforms).
    /// GPU recording remains on the VK/DX12 HAL in <see cref="Draw2D"/>.
    /// </summary>
    public unsafe sealed class Draw2DState : IDisposable
    {
        // Editor property panels for multi-layer FX (explosions, etc.) easily exceed 8k quads.
        // This is the total per Begin/End frame — silent VBO exhaustion blanks later UI draws.
        public const int MaxQuads = 32768;
        public const int MaxVertices = MaxQuads * 6;
        public const int PipelineDefault = 0;
        public const int PipelineBlur = 1;
        public const int PipelineRounded = 2;
        public const int PipelineGlitch = 3;

        private int _screenWidth;
        private int _screenHeight;
        private int _currentWidth;
        private int _currentHeight;
        private readonly float[] _projection = new float[16];
        private readonly float[] _currentTransform = new float[16];
        private readonly float[] _identity = CreateIdentity();
        private readonly float[] _mulScratch = new float[16];
        private readonly float[] _orthoScratch = new float[16];
        private readonly float[] _incomingTransform = new float[16];
        private float[] _transformStack = new float[64 * 16];
        private int _transformDepth;
        private bool _transformTranslate;
        private float _translateX;
        private float _translateY;
        private readonly List<(int Width, int Height)> _renderTargetStack = new();
        private Scissor4[] _scissors = new Scissor4[32];
        private int _scissorCount;
        private readonly List<int> _scissorArchiveMarks = new();
        private Scissor4[] _scissorArchive = new Scissor4[32];
        private int _scissorArchiveCount;
        // Screen-space convex clip (up to 8 verts) parallel to _scissors.
        // Count 0 = axis-aligned scissor only (windows). Count >= 3 = tilted/perspective shape.
        private const int MaxClipVerts = 8;
        private int[] _polyCount = new int[32];
        private float[] _polyX = new float[32 * MaxClipVerts];
        private float[] _polyY = new float[32 * MaxClipVerts];
        private readonly List<int> _polyArchiveMarks = new();
        private readonly List<int> _polyCountArchive = new();
        private readonly List<float> _polyXArchive = new();
        private readonly List<float> _polyYArchive = new();
        private int _builtPolyCount;
        private readonly float[] _builtPolyX = new float[4];
        private readonly float[] _builtPolyY = new float[4];
        private int _triPend;
        private float _tpX0, _tpY0, _tpZ0, _tpW0, _tpU0, _tpV0;
        private float _tpX1, _tpY1, _tpZ1, _tpW1, _tpU1, _tpV1;
        private float _tpX2, _tpY2, _tpZ2, _tpW2, _tpU2, _tpV2;
        private Vector4 _tpC0, _tpC1, _tpC2;
        private readonly List<int> _stencilBaseStack = new();
        private int _stencilLevel;
        private int _vertexCount;
        private ulong _vboOffset;
        private ulong _currentTextureId;
        private int _currentBlendMode = 1;
        /// <summary>Fast-section mode: Solid (0) blends batch as Alpha (1). See Draw2D.BeginFastSection.</summary>
        private bool _fastMode;
        private int _currentPipelineId = PipelineDefault;
        private int _batchPipelineId = PipelineDefault;
        private PushConstantsBlur _blurPush = new() { UvMin = Vector2.Zero, UvMax = Vector2.One };
        private PushConstantsRoundedRect _roundedPush;
        private PushConstantsGlitch _glitchPush = new() { Decode = 1f };
        private Draw2DVertex* _mappedVertices;
        private ulong _vboCapacityBytes;
        private int _maxVertices = MaxVertices;
        private ulong _whiteTextureId;

        /// <summary>Maps a batch texture id to its bindless slot (set by Draw2D; null = slot 0).</summary>
        public Func<ulong, uint>? SlotForTexture;
        /// <summary>When true (bindless Vulkan), default-pipeline batches span textures instead of splitting on them.</summary>
        public bool CrossTextureBatching;
        private uint _batchSlot;
        private ulong _batchSlotKey;
        private bool _batchSlotValid;
        // Shape stamped on emitted vertices: negative radius = plain quad.
        private Vector2 _shapeSize;
        private float _shapeRadius = -1f;
        private Vector4 _borderColor;
        private float _borderWidth;
        private bool _transformIdentity = true;
        private readonly List<float> _alphaStack = new();
        private float _alphaMul = 1f;

        private byte* _commandData;
        private int _commandCount;
        private int _executeIndex;


        private readonly List<GlyphQuad> _glyphScratch = new();
        private readonly List<Draw2DLineSeg> _lineScratch = new();
        private bool _disposed;

        public int VertexCount => _vertexCount;
        public ulong VboOffset => _vboOffset;
        public bool HasScissor => _scissorCount > 0;
        public int PipelineId => _batchPipelineId;
        public ulong CurrentTextureId => _currentTextureId;

        public Draw2DState(int width, int height)
        {
            _screenWidth = Math.Max(1, width);
            _screenHeight = Math.Max(1, height);
            CopyMatrix(_identity, _currentTransform);
            _commandData = (byte*)NativeMemory.Alloc((nuint)(Draw2DCommands.MaxCommands * Draw2DCommands.Stride));
            UpdateProjection();
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            if (_commandData != null)
            {
                NativeMemory.Free(_commandData);
                _commandData = null;
            }
            if (_commandCountPin != IntPtr.Zero)
            {
                NativeMemory.Free((void*)_commandCountPin);
                _commandCountPin = IntPtr.Zero;
            }
        }

        public void Resize(int width, int height)
        {
            _screenWidth = Math.Max(1, width);
            _screenHeight = Math.Max(1, height);
            UpdateProjection();
        }

        public void Begin(int blendMode, Draw2DVertex* mappedVertices, int maxVertices, ulong vboCapacityBytes, ulong whiteTextureId)
        {
            _vertexCount = 0;
            _vboOffset = 0;
            _mappedVertices = mappedVertices;
            _vboCapacityBytes = vboCapacityBytes;
            _maxVertices = maxVertices;
            _whiteTextureId = whiteTextureId;
            _loggedVboExhaustion = false;
            _currentTextureId = 0;
            _currentBlendMode = blendMode;
            _fastMode = false;
            _currentPipelineId = PipelineDefault;
            _batchPipelineId = PipelineDefault;
            _stencilLevel = 0;
            CopyMatrix(_identity, _currentTransform);
            _transformIdentity = true;
            _transformTranslate = false;
            _translateX = 0f;
            _translateY = 0f;
            _transformDepth = 0;
            _scissorCount = 0;
            _triPend = 0;
            _alphaStack.Clear();
            _alphaMul = 1f;
            ResetCommands();
        }

        public void ResetVbo(Draw2DVertex* mappedVertices)
        {
            _vboOffset = 0;
            _mappedVertices = mappedVertices;
        }

        public void AfterFlush(ulong bytesWritten)
        {
            _vboOffset += bytesWritten;
            _vertexCount = 0;
            if (_mappedVertices != null && bytesWritten > 0)
                _mappedVertices = (Draw2DVertex*)((byte*)_mappedVertices + (nint)bytesWritten);
        }

        public void GetProjection(Span<float> projection16)
        {
            for (int i = 0; i < 16; i++)
                projection16[i] = _projection[i];
        }

        public void GetBlurPushConstants(Span<float> values)
        {
            values[0] = _blurPush.Resolution.X;
            values[1] = _blurPush.Resolution.Y;
            values[2] = _blurPush.Radius;
            values[3] = _blurPush.Amount;
            if (values.Length >= 8)
            {
                values[4] = _blurPush.QuadSize.X;
                values[5] = _blurPush.QuadSize.Y;
                values[6] = _blurPush.CornerRadius;
                values[7] = 0f;
            }
            if (values.Length >= 12)
            {
                values[8] = _blurPush.UvMin.X;
                values[9] = _blurPush.UvMin.Y;
                values[10] = _blurPush.UvMax.X;
                values[11] = _blurPush.UvMax.Y;
            }
        }

        public void GetGlitchPushConstants(Span<float> values)
        {
            values[0] = _glitchPush.Resolution.X;
            values[1] = _glitchPush.Resolution.Y;
            values[2] = _glitchPush.Intensity;
            values[3] = _glitchPush.Time;
            if (values.Length >= 8)
            {
                values[4] = _glitchPush.RgbSplit;
                values[5] = _glitchPush.BandCount;
                values[6] = _glitchPush.BlockPx;
                values[7] = _glitchPush.Decode;
            }
        }

        public void GetRoundedPushConstants(Span<float> values10)
        {
            values10[0] = _roundedPush.Size.X;
            values10[1] = _roundedPush.Size.Y;
            values10[2] = _roundedPush.Radius;
            values10[3] = _roundedPush.Thickness;
            values10[4] = _roundedPush.BorderColor.X;
            values10[5] = _roundedPush.BorderColor.Y;
            values10[6] = _roundedPush.BorderColor.Z;
            values10[7] = _roundedPush.BorderColor.W * _alphaMul;
            values10[8] = _roundedPush.BlurRadius;
            values10[9] = _roundedPush.GlassBrightness;
        }

        public void GetScissor(Span<float> scissor4)
        {
            if (_scissorCount > 0)
            {
                Scissor4 top = _scissors[_scissorCount - 1];
                scissor4[0] = top.X;
                scissor4[1] = top.Y;
                scissor4[2] = top.W;
                scissor4[3] = top.H;
            }
            else
            {
                scissor4[0] = 0;
                scissor4[1] = 0;
                scissor4[2] = _currentWidth;
                scissor4[3] = _currentHeight;
            }
        }

        public void GetRenderSize(out int width, out int height)
        {
            width = _currentWidth;
            height = _currentHeight;
        }

        public void PushRenderTarget(int width, int height)
        {
            PushTransformDepth();
            CopyMatrix(_identity, _currentTransform);
            RefreshTransformMode();
            _renderTargetStack.Add((width, height));
            _stencilBaseStack.Add(_stencilLevel);
            _stencilLevel = 0;
            ArchiveScissors();
            _scissorCount = 0;
            UpdateProjection();
        }

        public void PopRenderTarget()
        {
            if (_renderTargetStack.Count == 0)
                return;

            _renderTargetStack.RemoveAt(_renderTargetStack.Count - 1);
            _stencilLevel = _stencilBaseStack.Count > 0
                ? _stencilBaseStack[_stencilBaseStack.Count - 1]
                : 0;
            if (_stencilBaseStack.Count > 0)
                _stencilBaseStack.RemoveAt(_stencilBaseStack.Count - 1);

            RestoreScissors();

            PopTransformDepth();
            UpdateProjection();
        }

        public void ResetCommands()
        {
            _commandCount = 0;
            _executeIndex = 0;
            _glyphScratch.Clear();
            _lineScratch.Clear();
            _fusedScratch.Clear();
            Draw2DCommandWriter.ResetOverflowState();
            if (_commandCountPin != IntPtr.Zero)
                *(int*)_commandCountPin = 0;
        }

        public void GetCommandBuffer(out IntPtr buffer, out IntPtr countPtr)
        {
            if (_commandCountPin == IntPtr.Zero)
                _commandCountPin = (IntPtr)NativeMemory.Alloc(sizeof(int));
            *(int*)_commandCountPin = _commandCount;
            buffer = (IntPtr)_commandData;
            countPtr = _commandCountPin;
        }

        private IntPtr _commandCountPin;

        private readonly List<Draw2DFusedPrim> _fusedScratch = new();

        /// <summary>
        /// Appends primitives recorded by <see cref="Draw2D"/> as one fused command. Returns the first index.
        /// </summary>
        public int AppendFusedScratch(ReadOnlySpan<Draw2DFusedPrim> prims)
        {
            int offset = _fusedScratch.Count;
            for (int i = 0; i < prims.Length; i++)
                _fusedScratch.Add(prims[i]);
            return offset;
        }

        /// <summary>Runs fused primitives from <paramref name="start"/>. Returns 1 when a batch flush is needed first (resume at start).</summary>
        private int ExecuteFused(int offset, int count, ref int start)
        {
            for (int i = start; i < count; i++)
            {
                Draw2DFusedPrim p = _fusedScratch[offset + i];
                int r;
                switch (p.Kind)
                {
                    case Draw2DFusedPrim.KindRectGradient:
                        r = DrawRectGradient(p.A, p.B, p.C, p.D, p.C0, p.C1, p.Tex, p.U0, p.V0, p.U1, p.V1, p.Blend);
                        break;
                    case Draw2DFusedPrim.KindRectRotated:
                        r = DrawRectRotated(p.A, p.B, p.C, p.D, p.C0, p.Tex, p.U0, p.V0, p.U1, p.V1, p.E, p.F, p.G, p.Blend);
                        break;
                    case Draw2DFusedPrim.KindChamfer:
                        r = DrawChamferQuad(p.A, p.B, p.C, p.D, p.C0, p.C1, p.E, p.F, p.Blend);
                        break;
                    default:
                        r = DrawQuad(p.A, p.B, p.C, p.D, p.E, p.F, p.G, p.H, p.C0, p.Tex, p.U0, p.V0, p.U1, p.V1, p.Blend);
                        break;
                }
                if (r != 0)
                {
                    start = i;
                    return 1;
                }
            }
            start = count;
            return 0;
        }

        public int AppendGlyphScratch(GlyphQuad* glyphs, int count)
        {
            if (glyphs == null || count <= 0)
                return _glyphScratch.Count;

            int offset = _glyphScratch.Count;
            for (int i = 0; i < count; i++)
                _glyphScratch.Add(glyphs[i]);
            return offset;
        }

        public int AppendLineScratch(Draw2DLineSeg* lines, int count)
        {
            if (lines == null || count <= 0)
                return _lineScratch.Count;

            int offset = _lineScratch.Count;
            for (int i = 0; i < count; i++)
                _lineScratch.Add(lines[i]);
            return offset;
        }

        /// <summary>
        /// Immediately expand screen-space lines into the current vertex batch (no command opcode).
        /// Returns how many segments were emitted; 0 means caller must GPU-flush and retry.
        /// </summary>
        public int EmitLinesImmediate(
            ReadOnlySpan<Draw2DLineSeg> lines,
            int startIndex,
            Vector4 color,
            float thickness,
            ulong whiteTextureId,
            int blendMode)
        {
            if (startIndex < 0 || startIndex >= lines.Length)
                return 0;

            int space = (_maxVertices - _vertexCount) / 6;
            if (space <= 0)
                return 0;

            // Match single DrawLine batching (white + requested blend).
            if (EnsureBatch(whiteTextureId, blendMode, 6) != 0)
                return 0;

            space = (_maxVertices - _vertexCount) / 6;
            if (space <= 0)
                return 0;

            int chunk = Math.Min(space, lines.Length - startIndex);
            if (chunk > 1 && EnsureBatch(whiteTextureId, blendMode, chunk * 6) != 0)
                chunk = 1;

            for (int i = 0; i < chunk; i++)
            {
                Draw2DLineSeg seg = lines[startIndex + i];
                AddLineVerts(seg.AX, seg.AY, seg.BX, seg.BY, color, thickness);
            }
            return chunk;
        }

        public int ExecuteCommands()
        {
            SyncCommandCountFromPin();
            while (_executeIndex < _commandCount)
            {
                int index = _executeIndex;
                byte* slot = _commandData + index * Draw2DCommands.Stride;
                uint opcode = ReadU32(slot, 0);
                // Attribute flushes to the element that recorded this command (diagnostics).
                CurrentElement = Draw2DCommands.TagName(ReadI32(slot, Draw2DCommands.TagOffset));
                int result = ExecuteCommand(opcode, slot);
                if (result == 1)
                {
                    // Command-driven flush (the batch is submitted before this command runs).
                    if (opcode == Draw2DCommands.PushScissor || opcode == Draw2DCommands.PopScissor)
                        FlushByScissor++;
                    else
                        FlushByCommand[opcode < FlushByCommand.Length ? opcode : 0]++;
                    NoteElementFlush();
                    return 1;
                }
                _executeIndex++;
            }
            return 0;
        }

        private void SyncCommandCountFromPin()
        {
            if (_commandCountPin != IntPtr.Zero)
                _commandCount = *(int*)_commandCountPin;
        }

        private int ExecuteCommand(uint opcode, byte* slot)
        {
            switch (opcode)
            {
                case Draw2DCommands.SetPipeline:
                    return SetPipeline(ReadI32(slot, 8));
                case Draw2DCommands.PushTransform:
                {
                    for (int i = 0; i < 16; i++)
                        _incomingTransform[i] = ReadF32(slot, 8 + i * 4);
                    PushTransform(_incomingTransform);
                    return 0;
                }
                case Draw2DCommands.PopTransform:
                    PopTransform();
                    return 0;
                case Draw2DCommands.PushScissor:
                {
                    Scissor4 next = ComputeScissor(ReadF32(slot, 8), ReadF32(slot, 12), ReadF32(slot, 16), ReadF32(slot, 20));
                    if (_scissorCount > 0)
                        next = IntersectScissor(next, _scissors[_scissorCount - 1]);
                    if (ScissorEquals(next, CurrentScissor()))
                    {
                        Vivid3D.Core.GuiFrameProfiler.AddCount("clip:push-noop");
                        PushScissorValue(next);
                        return 0;
                    }
                    if (_vertexCount > 0 && ScissorChangeNeedsFlush())
                    {
                        // Counted once per real change: the retry after this flush takes the zero-vertex path.
                        Vivid3D.Core.GuiFrameProfiler.AddCount("clip:push-change-flush");
                        return 1;
                    }
                    Vivid3D.Core.GuiFrameProfiler.AddCount("clip:push-change");
                    PushScissorValue(next);
                    return 0;
                }
                case Draw2DCommands.PopScissor:
                {
                    if (_scissorCount >= 2 && ScissorEquals(_scissors[_scissorCount - 1], _scissors[_scissorCount - 2]))
                    {
                        Vivid3D.Core.GuiFrameProfiler.AddCount("clip:pop-noop");
                        PopOneScissor();
                        return 0;
                    }
                    if (_vertexCount > 0 && ScissorChangeNeedsFlush())
                    {
                        Vivid3D.Core.GuiFrameProfiler.AddCount("clip:pop-change-flush");
                        return 1;
                    }
                    Vivid3D.Core.GuiFrameProfiler.AddCount("clip:pop-change");
                    PopOneScissor();
                    return 0;
                }
                case Draw2DCommands.SetFastMode:
                    _fastMode = ReadI32(slot, 8) != 0;
                    return 0;
                case Draw2DCommands.PushAlpha:
                    PushAlpha(ReadF32(slot, 8));
                    return 0;
                case Draw2DCommands.PopAlpha:
                    PopAlpha();
                    return 0;
                case Draw2DCommands.DrawRectGradient:
                    return DrawRectGradient(
                        ReadF32(slot, 12), ReadF32(slot, 16), ReadF32(slot, 20), ReadF32(slot, 24),
                        ReadF32x4(slot, 28), ReadF32x4(slot, 44),
                        ReadU64(slot, 60),
                        ReadF32(slot, 68), ReadF32(slot, 72), ReadF32(slot, 76), ReadF32(slot, 80),
                        ReadI32(slot, 8));
                case Draw2DCommands.DrawRectGradientV:
                    return DrawRectGradientVertical(
                        ReadF32(slot, 12), ReadF32(slot, 16), ReadF32(slot, 20), ReadF32(slot, 24),
                        ReadF32x4(slot, 28), ReadF32x4(slot, 44),
                        ReadU64(slot, 60),
                        ReadF32(slot, 68), ReadF32(slot, 72), ReadF32(slot, 76), ReadF32(slot, 80),
                        ReadI32(slot, 8));
                case Draw2DCommands.DrawQuad:
                    return DrawQuad(
                        ReadF32(slot, 12), ReadF32(slot, 16), ReadF32(slot, 20), ReadF32(slot, 24),
                        ReadF32(slot, 28), ReadF32(slot, 32), ReadF32(slot, 36), ReadF32(slot, 40),
                        ReadF32x4(slot, 44), ReadU64(slot, 60),
                        ReadF32(slot, 68), ReadF32(slot, 72), ReadF32(slot, 76), ReadF32(slot, 80),
                        ReadI32(slot, 8));
                case Draw2DCommands.DrawLine:
                    return DrawLine(
                        ReadF32(slot, 12), ReadF32(slot, 16), ReadF32(slot, 20), ReadF32(slot, 24),
                        ReadF32x4(slot, 28), ReadF32(slot, 44), _whiteTextureId);
                case Draw2DCommands.DrawCircle:
                    return DrawCircle(
                        ReadF32(slot, 12), ReadF32(slot, 16), ReadF32(slot, 20),
                        ReadF32x4(slot, 24), ReadI32(slot, 40), _whiteTextureId);
                case Draw2DCommands.DrawRoundedRect:
                    return DrawRoundedRect(
                        ReadF32(slot, 12), ReadF32(slot, 16), ReadF32(slot, 20), ReadF32(slot, 24),
                        ReadF32x4(slot, 28), ReadU64(slot, 44),
                        ReadF32(slot, 52), ReadF32(slot, 56), ReadF32(slot, 60), ReadF32(slot, 64),
                        ReadF32(slot, 68), ReadF32(slot, 72), ReadF32(slot, 76),
                        ReadI32(slot, 8));
                case Draw2DCommands.DrawRoundedOutline:
                    return DrawRoundedOutlineFill(
                        ReadF32(slot, 12), ReadF32(slot, 16), ReadF32(slot, 20), ReadF32(slot, 24),
                        ReadF32x4(slot, 28), ReadF32(slot, 44), ReadF32(slot, 48), ReadI32(slot, 8));
                case Draw2DCommands.DrawRoundedFill:
                    return DrawRoundedFill(
                        ReadF32(slot, 12), ReadF32(slot, 16), ReadF32(slot, 20), ReadF32(slot, 24),
                        ReadF32x4(slot, 28), ReadF32x4(slot, 44), ReadU64(slot, 60),
                        ReadF32(slot, 68), ReadF32(slot, 72), ReadF32(slot, 76), ReadF32(slot, 80),
                        ReadF32(slot, 84), ReadI32(slot, 8), ReadI32(slot, 88) != 0);
                case Draw2DCommands.DrawRoundedRectGradV:
                    return DrawRoundedRectGradientVertical(
                        ReadF32(slot, 12), ReadF32(slot, 16), ReadF32(slot, 20), ReadF32(slot, 24),
                        ReadF32x4(slot, 28), ReadF32x4(slot, 44), ReadF32(slot, 60), ReadI32(slot, 8));
                case Draw2DCommands.DrawRoundedRectOutline:
                    return DrawRoundedRectOutline(
                        ReadF32(slot, 12), ReadF32(slot, 16), ReadF32(slot, 20), ReadF32(slot, 24),
                        ReadF32x4(slot, 28), ReadF32(slot, 44), ReadF32(slot, 48), ReadI32(slot, 8));
                case Draw2DCommands.DrawBlurredRect:
                    return DrawBlurredRect(
                        ReadF32(slot, 12), ReadF32(slot, 16), ReadF32(slot, 20), ReadF32(slot, 24),
                        ReadF32x4(slot, 28), ReadU64(slot, 44),
                        ReadF32(slot, 52), ReadF32(slot, 56), ReadF32(slot, 60), ReadF32(slot, 64),
                        ReadI32(slot, 8),
                        ReadF32(slot, 68), ReadF32(slot, 72), ReadF32(slot, 76),
                        ReadF32(slot, 80), ReadF32(slot, 84), ReadF32(slot, 88), ReadF32(slot, 92));
                case Draw2DCommands.DrawGlitchedRect:
                    return DrawGlitchedRect(
                        ReadF32(slot, 12), ReadF32(slot, 16), ReadF32(slot, 20), ReadF32(slot, 24),
                        ReadF32x4(slot, 28), ReadU64(slot, 44),
                        ReadF32(slot, 52), ReadF32(slot, 56),
                        ReadF32(slot, 60), ReadF32(slot, 64), ReadF32(slot, 68),
                        ReadF32(slot, 72), ReadF32(slot, 76),
                        ReadI32(slot, 8),
                        ReadF32(slot, 80));
                case Draw2DCommands.DrawRectRotated:
                    return DrawRectRotated(
                        ReadF32(slot, 12), ReadF32(slot, 16), ReadF32(slot, 20), ReadF32(slot, 24),
                        ReadF32x4(slot, 28), ReadU64(slot, 44),
                        ReadF32(slot, 80), ReadF32(slot, 84), ReadF32(slot, 88), ReadF32(slot, 92),
                        ReadF32(slot, 68), ReadF32(slot, 72), ReadF32(slot, 76),
                        ReadI32(slot, 8));
                case Draw2DCommands.DrawStreak:
                    return DrawStreak(
                        ReadF32(slot, 12), ReadF32(slot, 16), ReadF32(slot, 20), ReadF32(slot, 24),
                        ReadF32(slot, 28), ReadF32(slot, 32), ReadF32x4(slot, 36), ReadU64(slot, 52),
                        0, 0, 1, 1, ReadI32(slot, 8));
                case Draw2DCommands.DrawRectOutline:
                    return DrawRectOutline(
                        ReadF32(slot, 12), ReadF32(slot, 16), ReadF32(slot, 20), ReadF32(slot, 24),
                        ReadF32x4(slot, 28), ReadF32(slot, 44), _whiteTextureId);
                case Draw2DCommands.DrawCircleOutline:
                    return DrawCircleOutline(
                        ReadF32(slot, 12), ReadF32(slot, 16), ReadF32(slot, 20),
                        ReadF32x4(slot, 24), ReadF32(slot, 40), ReadI32(slot, 44), _whiteTextureId);
                case Draw2DCommands.DrawGlyphs:
                {
                    ulong textureId = ReadU64(slot, 8);
                    int blendMode = ReadI32(slot, 16);
                    int offset = ReadI32(slot, 20);
                    int count = ReadI32(slot, 24);
                    int start = ReadI32(slot, 28);
                    int result = DrawGlyphQuads(textureId, blendMode, offset, count, ref start);
                    *(int*)(slot + 28) = start;
                    return result;
                }
                case Draw2DCommands.DrawFused:
                {
                    int offset = ReadI32(slot, 8);
                    int count = ReadI32(slot, 12);
                    int start = ReadI32(slot, 28);
                    int result = ExecuteFused(offset, count, ref start);
                    *(int*)(slot + 28) = start;
                    return result;
                }
                case Draw2DCommands.DrawLines:
                {
                    Vector4 color = ReadF32x4(slot, 12);
                    float thickness = ReadF32(slot, 28);
                    int offset = ReadI32(slot, 32);
                    int count = ReadI32(slot, 36);
                    int start = ReadI32(slot, 40);
                    int result = DrawLineBatch(color, thickness, offset, count, ref start);
                    *(int*)(slot + 40) = start;
                    return result;
                }
                case Draw2DCommands.DrawFullscreenQuad:
                    return DrawRectGradient(
                        0, 0, _currentWidth, _currentHeight,
                        new Vector4(1, 1, 1, 1), new Vector4(1, 1, 1, 1),
                        _whiteTextureId, 0, 0, 1, 1, 1);
                default:
                    return 0;
            }
        }

        private int SetPipeline(int pipelineId)
        {
            if (_vertexCount > 0 && _batchPipelineId != pipelineId)
                return 1;
            _currentPipelineId = pipelineId;
            if (_vertexCount == 0)
                _batchPipelineId = pipelineId;
            return 0;
        }

        /// <summary>True when the matrix is exactly a translation (identity linear part, zero perspective row).</summary>
        private static bool IsExactTranslation(float[] m) =>
            m[0] == 1f && m[1] == 0f && m[2] == 0f && m[3] == 0f
            && m[4] == 0f && m[5] == 1f && m[6] == 0f && m[7] == 0f
            && m[8] == 0f && m[9] == 0f && m[10] == 1f && m[11] == 0f
            && m[15] == 1f;

        private void PushTransform(float[] matrix)
        {
            PushTransformDepth();
            // Two exact translations compose to their offsets added together. That is the same value the full
            // matrix product gives (each term multiplies by an exact 0 or 1), so this skips the 4x4 multiply.
            if (IsExactTranslation(matrix) && IsExactTranslation(_currentTransform))
            {
                _currentTransform[12] = matrix[12] + _currentTransform[12];
                _currentTransform[13] = matrix[13] + _currentTransform[13];
                RefreshTransformMode();
                return;
            }
            MulMatrix(matrix, _currentTransform, _mulScratch);
            CopyMatrix(_mulScratch, _currentTransform);
            RefreshTransformMode();
        }

        private void PopTransform()
        {
            PopTransformDepth();
        }

        private void PushTransformDepth()
        {
            int needed = (_transformDepth + 1) * 16;
            if (needed > _transformStack.Length)
                Array.Resize(ref _transformStack, Math.Max(needed, _transformStack.Length * 2));
            int dst = _transformDepth * 16;
            for (int i = 0; i < 16; i++)
                _transformStack[dst + i] = _currentTransform[i];
            _transformDepth++;
        }

        private void PopTransformDepth()
        {
            if (_transformDepth > 0)
            {
                _transformDepth--;
                int src = _transformDepth * 16;
                for (int i = 0; i < 16; i++)
                    _currentTransform[i] = _transformStack[src + i];
            }
            else
            {
                CopyMatrix(_identity, _currentTransform);
            }
            RefreshTransformMode();
        }

        private void RefreshTransformMode()
        {
            _transformIdentity = MatricesEqual(_currentTransform, _identity);
            _transformTranslate = !_transformIdentity && IsTranslation(_currentTransform);
            if (_transformIdentity || !_transformTranslate)
            {
                _translateX = 0f;
                _translateY = 0f;
            }
            else
            {
                _translateX = _currentTransform[12];
                _translateY = _currentTransform[13];
            }
        }

        private Scissor4 CurrentScissor()
        {
            if (_scissorCount <= 0)
                return new Scissor4(0, 0, _currentWidth, _currentHeight);
            return _scissors[_scissorCount - 1];
        }

        /// <summary>
        /// Scissor changes need a flush only for pending blur/glitch batches: those draw with the hardware
        /// scissor. Every other batch is clipped on the CPU against its scissor polygon, so it does not care
        /// which scissor is active when it is submitted.
        /// </summary>
        private bool ScissorChangeNeedsFlush() =>
            _batchPipelineId == PipelineBlur || _batchPipelineId == PipelineGlitch;

        private void PushScissorValue(Scissor4 screen)
        {
            EnsurePolySlots(_scissorCount + 1);
            BuildSlotPoly(_scissorCount, screen);
            if (_scissorCount >= _scissors.Length)
                Array.Resize(ref _scissors, _scissors.Length * 2);
            _scissors[_scissorCount++] = screen;
        }

        private void PopOneScissor()
        {
            _triPend = 0;
            if (_scissorCount > 0)
                _scissorCount--;
        }

        private void EnsurePolySlots(int slots)
        {
            if (_polyCount.Length >= slots)
                return;
            int n = Math.Max(slots, _polyCount.Length * 2);
            Array.Resize(ref _polyCount, n);
            Array.Resize(ref _polyX, n * MaxClipVerts);
            Array.Resize(ref _polyY, n * MaxClipVerts);
        }

        private void BuildSlotPoly(int slot, Scissor4 screen)
        {
            Span<float> xs = stackalloc float[16];
            Span<float> ys = stackalloc float[16];
            int n = 0;
            if (_builtPolyCount == 4)
            {
                for (int i = 0; i < 4; i++)
                {
                    xs[i] = _builtPolyX[i];
                    ys[i] = _builtPolyY[i];
                }
                n = ClipPolyToRect(xs, ys, 4, screen.X, screen.Y, screen.X + screen.W, screen.Y + screen.H);
                if (slot > 0 && _polyCount[slot - 1] >= 3)
                    n = ClipAgainstStoredPoly(xs, ys, n, slot - 1);
            }
            else if (slot > 0 && _polyCount[slot - 1] >= 3)
            {
                int pc = _polyCount[slot - 1];
                int src = (slot - 1) * MaxClipVerts;
                for (int i = 0; i < pc; i++)
                {
                    xs[i] = _polyX[src + i];
                    ys[i] = _polyY[src + i];
                }
                n = ClipPolyToRect(xs, ys, pc, screen.X, screen.Y, screen.X + screen.W, screen.Y + screen.H);
            }
            else
            {
                // Axis-aligned scissor with no transform and no parent clip: the rectangle itself is the polygon.
                xs[0] = screen.X; ys[0] = screen.Y;
                xs[1] = screen.X + screen.W; ys[1] = screen.Y;
                xs[2] = screen.X + screen.W; ys[2] = screen.Y + screen.H;
                xs[3] = screen.X; ys[3] = screen.Y + screen.H;
                n = 4;
            }

            // The hardware scissor this replaces is an integer rectangle (truncated like the GPU does), so the
            // polygon is clipped to that rectangle too. Pixel centres then fall on the same side of every edge.
            // A rectangle that is already whole pixels (ComputeScissor snaps to whole pixels) is its own integer
            // rectangle, so the clip above already produced the result and this pass would change nothing.
            bool wholePixels = screen.X == MathF.Floor(screen.X) && screen.Y == MathF.Floor(screen.Y)
                            && screen.W == MathF.Floor(screen.W) && screen.H == MathF.Floor(screen.H);
            if (n >= 3 && !wholePixels)
            {
                int ix = (int)screen.X, iy = (int)screen.Y;
                int iw = (int)Math.Max(0, screen.W), ih = (int)Math.Max(0, screen.H);
                n = ClipPolyToRect(xs, ys, n, ix, iy, ix + iw, iy + ih);
            }

            if (n > MaxClipVerts)
                n = MaxClipVerts;
            if (n < 3)
                n = 0;
            else if (PolygonArea(xs, ys, n) < 0f)
            {
                for (int i = 1, j = n - 1; i < j; i++, j--)
                {
                    (xs[i], xs[j]) = (xs[j], xs[i]);
                    (ys[i], ys[j]) = (ys[j], ys[i]);
                }
            }
            _polyCount[slot] = n;
            int dst = slot * MaxClipVerts;
            for (int i = 0; i < n; i++)
            {
                _polyX[dst + i] = xs[i];
                _polyY[dst + i] = ys[i];
            }
        }

        private void ArchiveScissors()
        {
            int mark = _scissorArchiveCount;
            int needed = mark + _scissorCount;
            if (needed > _scissorArchive.Length)
                Array.Resize(ref _scissorArchive, Math.Max(needed, _scissorArchive.Length * 2));
            for (int i = 0; i < _scissorCount; i++)
                _scissorArchive[mark + i] = _scissors[i];
            _scissorArchiveCount = needed;
            _scissorArchiveMarks.Add(mark);
            _scissorArchiveMarks.Add(_scissorCount);

            _polyArchiveMarks.Add(_polyCountArchive.Count);
            for (int i = 0; i < _scissorCount; i++)
            {
                int c = i < _polyCount.Length ? _polyCount[i] : 0;
                _polyCountArchive.Add(c);
                int src = i * MaxClipVerts;
                for (int v = 0; v < MaxClipVerts; v++)
                {
                    _polyXArchive.Add(src + v < _polyX.Length ? _polyX[src + v] : 0f);
                    _polyYArchive.Add(src + v < _polyY.Length ? _polyY[src + v] : 0f);
                }
            }
        }

        private void RestoreScissors()
        {
            if (_scissorArchiveMarks.Count < 2)
            {
                _scissorCount = 0;
                return;
            }
            int savedCount = _scissorArchiveMarks[^1];
            int mark = _scissorArchiveMarks[^2];
            _scissorArchiveMarks.RemoveAt(_scissorArchiveMarks.Count - 1);
            _scissorArchiveMarks.RemoveAt(_scissorArchiveMarks.Count - 1);
            if (savedCount > _scissors.Length)
                Array.Resize(ref _scissors, savedCount);
            for (int i = 0; i < savedCount; i++)
                _scissors[i] = _scissorArchive[mark + i];
            _scissorCount = savedCount;
            _scissorArchiveCount = mark;

            if (_polyArchiveMarks.Count == 0)
                return;
            int polyMark = _polyArchiveMarks[^1];
            _polyArchiveMarks.RemoveAt(_polyArchiveMarks.Count - 1);
            EnsurePolySlots(savedCount);
            for (int i = 0; i < savedCount; i++)
            {
                int rec = polyMark + i;
                int c = rec < _polyCountArchive.Count ? _polyCountArchive[rec] : 0;
                _polyCount[i] = c;
                int dst = i * MaxClipVerts;
                int xy = rec * MaxClipVerts;
                for (int v = 0; v < MaxClipVerts; v++)
                {
                    _polyX[dst + v] = xy + v < _polyXArchive.Count ? _polyXArchive[xy + v] : 0f;
                    _polyY[dst + v] = xy + v < _polyYArchive.Count ? _polyYArchive[xy + v] : 0f;
                }
            }
            if (_polyCountArchive.Count > polyMark)
            {
                _polyCountArchive.RemoveRange(polyMark, _polyCountArchive.Count - polyMark);
                int xyMark = polyMark * MaxClipVerts;
                if (_polyXArchive.Count > xyMark)
                    _polyXArchive.RemoveRange(xyMark, _polyXArchive.Count - xyMark);
                if (_polyYArchive.Count > xyMark)
                    _polyYArchive.RemoveRange(xyMark, _polyYArchive.Count - xyMark);
            }
        }

        private static bool ScissorEquals(Scissor4 a, Scissor4 b)
        {
            return MathF.Abs(a.X - b.X) <= 0.5f
                && MathF.Abs(a.Y - b.Y) <= 0.5f
                && MathF.Abs(a.W - b.W) <= 0.5f
                && MathF.Abs(a.H - b.H) <= 0.5f;
        }

        private void UpdateProjection()
        {
            _currentWidth = _screenWidth;
            _currentHeight = _screenHeight;
            if (_renderTargetStack.Count > 0)
            {
                var target = _renderTargetStack[_renderTargetStack.Count - 1];
                _currentWidth = target.Width;
                _currentHeight = target.Height;
            }

            OrthographicOffCenter(0, _currentWidth, 0, _currentHeight, -1000, 1000, _orthoScratch);
            float[] zRemap =
            [
                1, 0, 0, 0,
                0, 1, 0, 0,
                0, 0, 0.5f, 0,
                0, 0, 0.5f, 1
            ];
            MulMatrix(_orthoScratch, zRemap, _projection);
        }

        private Scissor4 ComputeScissor(float x, float y, float w, float h)
        {
            // GPU scissors are axis-aligned. Bound all four local corners so 3D-rotated
            // (perspective) controls are not clipped to the TL–BR diagonal.
            // Cyclic TL → TR → BR → BL is also stored as a convex clip when the transform
            // is not a pure translation, so children are cut to the tilted quad (not its AABB).
            _builtPolyCount = 0;
            Span<(float lx, float ly)> corners =
            [
                (x, y),
                (x + w, y),
                (x + w, y + h),
                (x, y + h)
            ];

            float sx = float.PositiveInfinity;
            float sy = float.PositiveInfinity;
            float ex = float.NegativeInfinity;
            float ey = float.NegativeInfinity;
            int valid = 0;
            bool allCorners = true;
            for (int i = 0; i < corners.Length; i++)
            {
                TransformPoint(_currentTransform, corners[i].lx, corners[i].ly, 0, 1, out float vx, out float vy, out _, out float vw);
                if (MathF.Abs(vw) < 1e-5f)
                {
                    allCorners = false;
                    continue;
                }
                float px = vx / vw;
                float py = vy / vw;
                if (!float.IsFinite(px) || !float.IsFinite(py))
                {
                    allCorners = false;
                    continue;
                }
                if (valid < 4)
                {
                    _builtPolyX[valid] = px;
                    _builtPolyY[valid] = py;
                }
                sx = MathF.Min(sx, px);
                sy = MathF.Min(sy, py);
                ex = MathF.Max(ex, px);
                ey = MathF.Max(ey, py);
                valid++;
            }

            if (allCorners && valid == 4 && !_transformIdentity && !_transformTranslate)
                _builtPolyCount = 4;
            else
                _builtPolyCount = 0;

            if (valid == 0)
                return new Scissor4(0, 0, _currentWidth, _currentHeight);

            // Epsilon keeps float noise from flipping Floor/Ceiling each frame under TDRotation.
            const float snapEps = 1e-3f;
            sx = MathF.Floor(sx + snapEps);
            sy = MathF.Floor(sy + snapEps);
            ex = MathF.Ceiling(ex - snapEps);
            ey = MathF.Ceiling(ey - snapEps);
            if (ex < sx) ex = sx;
            if (ey < sy) ey = sy;
            float clampedSx = Math.Clamp(sx, 0, _currentWidth);
            float clampedSy = Math.Clamp(sy, 0, _currentHeight);
            float clampedEx = Math.Clamp(ex, 0, _currentWidth);
            float clampedEy = Math.Clamp(ey, 0, _currentHeight);
            return new Scissor4(
                clampedSx,
                clampedSy,
                MathF.Max(0, clampedEx - clampedSx),
                MathF.Max(0, clampedEy - clampedSy));
        }

        private bool NeedsFlushBeforeBatch(ulong textureId, int blendMode, int needed)
        {
            if (_vertexCount == 0)
                return false;
            if (_vertexCount + needed > _maxVertices)
                return true;
            if (_vboCapacityBytes > 0)
            {
                ulong vertexBytes = (ulong)sizeof(Draw2DVertex);
                ulong pendingBytes = (ulong)_vertexCount * vertexBytes;
                ulong neededBytes = (ulong)needed * vertexBytes;
                if (_vboOffset + pendingBytes + neededBytes > _vboCapacityBytes)
                    return true;
            }
            if (_currentTextureId != textureId && !(CrossTextureBatching && _batchPipelineId == PipelineDefault))
            {
                FlushByTexture++;
                NoteElementFlush();
                NoteTexturePair(_currentTextureId, textureId);
                return true;
            }
            if (_currentBlendMode != ((_fastMode && blendMode == 0) ? 1 : blendMode))
            {
                FlushByBlend++;
                NoteElementFlush();
                return true;
            }
            if (_batchPipelineId != _currentPipelineId)
            {
                FlushByPipeline++;
                NoteElementFlush();
                return true;
            }
            return false;
        }

        /// <summary>Batch splits by cause since the last <see cref="ResetFlushCounters"/> (GUI profiler).</summary>
        public static int FlushByTexture;
        public static int FlushByBlend;
        public static int FlushByPipeline;
        public static int FlushByScissor;
        public static readonly int[] FlushByCommand = new int[64];

        /// <summary>HUD element currently drawing (set by the RL UI control around its render). Diagnostics only.</summary>
        public static string? CurrentElement;

        /// <summary>Flushes credited to the element that was drawing when they happened (GUI profiler).</summary>
        public static readonly Dictionary<string, int> FlushByElement = new();

        internal static void NoteElementFlush()
        {
            var name = CurrentElement ?? "(none)";
            FlushByElement.TryGetValue(name, out int n);
            FlushByElement[name] = n + 1;
        }

        /// <summary>Texture splits by element and texture pair, e.g. "QuickSlots: white>tex#1A2B" (GUI profiler).</summary>
        public static readonly Dictionary<string, int> FlushByTexturePair = new();

        private void NoteTexturePair(ulong from, ulong to)
        {
            string Label(ulong id) => id == _whiteTextureId ? "white" : $"tex#{(id & 0xFFFF):X4}";
            var key = $"{CurrentElement ?? "(none)"}: {Label(from)}>{Label(to)}";
            FlushByTexturePair.TryGetValue(key, out int n);
            FlushByTexturePair[key] = n + 1;
        }

        public static void ResetFlushCounters()
        {
            FlushByTexture = 0;
            FlushByBlend = 0;
            FlushByPipeline = 0;
            FlushByScissor = 0;
            Array.Clear(FlushByCommand);
            FlushByElement.Clear();
            FlushByTexturePair.Clear();
        }

        private bool BeginBatchIfEmpty(ulong textureId, int blendMode, int needed)
        {
            if (!NeedsFlushBeforeBatch(textureId, blendMode, needed))
                return false;
            if (_vertexCount > 0)
                return true;
            PrepareBatch(textureId, blendMode);
            return false;
        }

        private void PrepareBatch(ulong textureId, int blendMode)
        {
            _currentTextureId = textureId;
            _currentBlendMode = (_fastMode && blendMode == 0) ? 1 : blendMode;
            _batchPipelineId = _currentPipelineId;
            if (SlotForTexture != null && (!_batchSlotValid || _batchSlotKey != textureId))
            {
                _batchSlot = SlotForTexture(textureId);
                _batchSlotKey = textureId;
                _batchSlotValid = true;
            }
        }

        private int EnsureBatch(ulong textureId, int blendMode, int needed)
        {
            if (BeginBatchIfEmpty(textureId, blendMode, needed))
                return 1;
            PrepareBatch(textureId, blendMode);
            return 0;
        }

        private bool RectOutsideScissor(float px, float py, float sx, float sy)
        {
            if (_scissorCount <= 0)
                return false;
            Scissor4 s = _scissors[_scissorCount - 1];
            if (s.W <= 0.5f || s.H <= 0.5f)
                return true;

            float minX, minY, maxX, maxY;
            if (_transformIdentity)
            {
                minX = px;
                minY = py;
                maxX = px + sx;
                maxY = py + sy;
            }
            else if (_transformTranslate)
            {
                minX = px + _translateX;
                minY = py + _translateY;
                maxX = minX + sx;
                maxY = minY + sy;
            }
            else
            {
                minX = float.PositiveInfinity;
                minY = float.PositiveInfinity;
                maxX = float.NegativeInfinity;
                maxY = float.NegativeInfinity;
                Span<(float x, float y)> corners = [(px, py), (px + sx, py), (px, py + sy), (px + sx, py + sy)];
                for (int i = 0; i < corners.Length; i++)
                {
                    TransformPoint(_currentTransform, corners[i].x, corners[i].y, 0, 1, out float vx, out float vy, out _, out float vw);
                    if (MathF.Abs(vw) < 1e-5f)
                        continue;
                    float x = vx / vw;
                    float y = vy / vw;
                    minX = MathF.Min(minX, x);
                    minY = MathF.Min(minY, y);
                    maxX = MathF.Max(maxX, x);
                    maxY = MathF.Max(maxY, y);
                }
            }

            if (maxX < minX)
            {
                (minX, maxX) = (maxX, minX);
                (minY, maxY) = (maxY, minY);
            }
            return maxX < s.X || maxY < s.Y || minX > s.X + s.W || minY > s.Y + s.H;
        }

        private static bool _loggedVboExhaustion;

        private void AddVertex(float x, float y, float z, float u, float v, Vector4 color)
        {
            Vector4 tinted = ApplyAlpha(color);
            if (!HasShapeClip())
            {
                EmitTransformed(x, y, z, u, v, tinted);
                return;
            }

            TransformPoint(_currentTransform, x, y, z, 1, out float hx, out float hy, out float hz, out float hw);
            if (_triPend == 0)
            {
                _tpX0 = hx; _tpY0 = hy; _tpZ0 = hz; _tpW0 = hw; _tpU0 = u; _tpV0 = v; _tpC0 = tinted;
            }
            else if (_triPend == 1)
            {
                _tpX1 = hx; _tpY1 = hy; _tpZ1 = hz; _tpW1 = hw; _tpU1 = u; _tpV1 = v; _tpC1 = tinted;
            }
            else
            {
                _tpX2 = hx; _tpY2 = hy; _tpZ2 = hz; _tpW2 = hw; _tpU2 = u; _tpV2 = v; _tpC2 = tinted;
            }
            _triPend++;
            if (_triPend < 3)
                return;
            _triPend = 0;
            ClipAndEmitTriangle();
        }

        private bool HasShapeClip() => _scissorCount > 0;

        private void EmitTransformed(float x, float y, float z, float u, float v, Vector4 color)
        {
            if (_mappedVertices == null || _vertexCount >= _maxVertices)
            {
                LogVboExhaustionOnce();
                return;
            }
            if (_vboCapacityBytes > 0)
            {
                ulong vertexBytes = (ulong)sizeof(Draw2DVertex);
                ulong writeEnd = _vboOffset + ((ulong)_vertexCount + 1) * vertexBytes;
                if (writeEnd > _vboCapacityBytes)
                {
                    LogVboExhaustionOnce();
                    return;
                }
            }

            Draw2DVertex* vtx = _mappedVertices + _vertexCount;
            if (_transformIdentity)
                vtx->Position = new Vector4(x, y, z, 1);
            else if (_transformTranslate)
                vtx->Position = new Vector4(x + _translateX, y + _translateY, z, 1);
            else
            {
                TransformPoint(_currentTransform, x, y, z, 1, out float px, out float py, out float pz, out float pw);
                vtx->Position = new Vector4(px, py, pz, pw);
            }
            vtx->TexCoord = new Vector2(u, v);
            vtx->Color = color;
            vtx->TexIndex = _batchSlot;
            vtx->ShapeSize = _shapeSize;
            vtx->ShapeRadius = _shapeRadius;
            vtx->BorderColor = _borderColor;
            vtx->BorderWidth = _borderWidth;
            _vertexCount++;
        }

        private void EmitScreen(float x, float y, float u, float v, Vector4 color)
        {
            if (_mappedVertices == null || _vertexCount >= _maxVertices)
            {
                LogVboExhaustionOnce();
                return;
            }
            if (_vboCapacityBytes > 0)
            {
                ulong vertexBytes = (ulong)sizeof(Draw2DVertex);
                ulong writeEnd = _vboOffset + ((ulong)_vertexCount + 1) * vertexBytes;
                if (writeEnd > _vboCapacityBytes)
                {
                    LogVboExhaustionOnce();
                    return;
                }
            }

            Draw2DVertex* vtx = _mappedVertices + _vertexCount;
            vtx->Position = new Vector4(x, y, 0f, 1f);
            vtx->TexCoord = new Vector2(u, v);
            vtx->Color = color;
            vtx->TexIndex = _batchSlot;
            vtx->ShapeSize = _shapeSize;
            vtx->ShapeRadius = _shapeRadius;
            vtx->BorderColor = _borderColor;
            vtx->BorderWidth = _borderWidth;
            _vertexCount++;
        }

        private void EmitHomogeneous(float x, float y, float z, float w, float u, float v, Vector4 color)
        {
            if (_mappedVertices == null || _vertexCount >= _maxVertices)
            {
                LogVboExhaustionOnce();
                return;
            }
            if (_vboCapacityBytes > 0)
            {
                ulong vertexBytes = (ulong)sizeof(Draw2DVertex);
                ulong writeEnd = _vboOffset + ((ulong)_vertexCount + 1) * vertexBytes;
                if (writeEnd > _vboCapacityBytes)
                {
                    LogVboExhaustionOnce();
                    return;
                }
            }

            Draw2DVertex* vtx = _mappedVertices + _vertexCount;
            vtx->Position = new Vector4(x, y, z, w);
            vtx->TexCoord = new Vector2(u, v);
            vtx->Color = color;
            vtx->TexIndex = _batchSlot;
            vtx->ShapeSize = _shapeSize;
            vtx->ShapeRadius = _shapeRadius;
            vtx->BorderColor = _borderColor;
            vtx->BorderWidth = _borderWidth;
            _vertexCount++;
        }

        private struct ClipVert
        {
            public float X, Y, U, V;
            public Vector4 C;
        }

        private void ClipAndEmitTriangle()
        {
            // An empty scissor polygon means nothing is visible.
            if (_polyCount[_scissorCount - 1] < 3)
                return;
            if (TriangleInsideAxisRect(_scissorCount - 1))
            {
                EmitHomogeneous(_tpX0, _tpY0, _tpZ0, _tpW0, _tpU0, _tpV0, _tpC0);
                EmitHomogeneous(_tpX1, _tpY1, _tpZ1, _tpW1, _tpU1, _tpV1, _tpC1);
                EmitHomogeneous(_tpX2, _tpY2, _tpZ2, _tpW2, _tpU2, _tpV2, _tpC2);
                return;
            }
            if (MathF.Abs(_tpW0) < 1e-5f || MathF.Abs(_tpW1) < 1e-5f || MathF.Abs(_tpW2) < 1e-5f)
            {
                EmitHomogeneous(_tpX0, _tpY0, _tpZ0, _tpW0, _tpU0, _tpV0, _tpC0);
                EmitHomogeneous(_tpX1, _tpY1, _tpZ1, _tpW1, _tpU1, _tpV1, _tpC1);
                EmitHomogeneous(_tpX2, _tpY2, _tpZ2, _tpW2, _tpU2, _tpV2, _tpC2);
                return;
            }

            Span<ClipVert> poly = stackalloc ClipVert[16];
            poly[0] = new ClipVert { X = _tpX0 / _tpW0, Y = _tpY0 / _tpW0, U = _tpU0, V = _tpV0, C = _tpC0 };
            poly[1] = new ClipVert { X = _tpX1 / _tpW1, Y = _tpY1 / _tpW1, U = _tpU1, V = _tpV1, C = _tpC1 };
            poly[2] = new ClipVert { X = _tpX2 / _tpW2, Y = _tpY2 / _tpW2, U = _tpU2, V = _tpV2, C = _tpC2 };
            int n = 3;

            int slot = _scissorCount - 1;
            int pc = _polyCount[slot];
            int basei = slot * MaxClipVerts;
            if (TriangleInsidePoly(poly, pc, basei))
            {
                EmitHomogeneous(_tpX0, _tpY0, _tpZ0, _tpW0, _tpU0, _tpV0, _tpC0);
                EmitHomogeneous(_tpX1, _tpY1, _tpZ1, _tpW1, _tpU1, _tpV1, _tpC1);
                EmitHomogeneous(_tpX2, _tpY2, _tpZ2, _tpW2, _tpU2, _tpV2, _tpC2);
                return;
            }

            Span<ClipVert> tmp = stackalloc ClipVert[16];
            for (int e = 0; e < pc; e++)
            {
                float ax = _polyX[basei + e];
                float ay = _polyY[basei + e];
                float bx = _polyX[basei + ((e + 1) % pc)];
                float by = _polyY[basei + ((e + 1) % pc)];
                n = ClipVertsToEdge(poly, n, ax, ay, bx, by, tmp);
                for (int i = 0; i < n; i++)
                    poly[i] = tmp[i];
                if (n < 3)
                    return;
            }

            for (int i = 1; i < n - 1; i++)
            {
                EmitScreen(poly[0].X, poly[0].Y, poly[0].U, poly[0].V, poly[0].C);
                EmitScreen(poly[i].X, poly[i].Y, poly[i].U, poly[i].V, poly[i].C);
                EmitScreen(poly[i + 1].X, poly[i + 1].Y, poly[i + 1].U, poly[i + 1].V, poly[i + 1].C);
            }
        }

        /// <summary>
        /// Fast accept for the common case: the slot's clip polygon is an axis-aligned rectangle and the
        /// triangle lies strictly inside it. Only then is the triangle emitted unchanged, so the output matches
        /// the full clip (which would keep the same triangle). Anything near an edge takes the full clip.
        /// </summary>
        private bool TriangleInsideAxisRect(int slot)
        {
            int pc = _polyCount[slot];
            if (pc != 4)
                return false;
            int b = slot * MaxClipVerts;
            float minX = float.PositiveInfinity, minY = float.PositiveInfinity;
            float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
            for (int i = 0; i < 4; i++)
            {
                float x = _polyX[b + i], y = _polyY[b + i];
                minX = MathF.Min(minX, x); maxX = MathF.Max(maxX, x);
                minY = MathF.Min(minY, y); maxY = MathF.Max(maxY, y);
            }
            // Every vertex must sit on a corner of its bounding box, otherwise the polygon is not a rectangle.
            for (int i = 0; i < 4; i++)
            {
                float x = _polyX[b + i], y = _polyY[b + i];
                bool onX = x == minX || x == maxX;
                bool onY = y == minY || y == maxY;
                if (!onX || !onY)
                    return false;
            }

            if (MathF.Abs(_tpW0) < 1e-5f || MathF.Abs(_tpW1) < 1e-5f || MathF.Abs(_tpW2) < 1e-5f)
                return false;
            float x0 = _tpX0 / _tpW0, y0 = _tpY0 / _tpW0;
            float x1 = _tpX1 / _tpW1, y1 = _tpY1 / _tpW1;
            float x2 = _tpX2 / _tpW2, y2 = _tpY2 / _tpW2;
            return MathF.Min(x0, MathF.Min(x1, x2)) > minX && MathF.Max(x0, MathF.Max(x1, x2)) < maxX
                && MathF.Min(y0, MathF.Min(y1, y2)) > minY && MathF.Max(y0, MathF.Max(y1, y2)) < maxY;
        }

        private bool TriangleInsidePoly(Span<ClipVert> tri, int pc, int basei)
        {
            const float eps = 0.35f;
            for (int p = 0; p < 3; p++)
            {
                for (int e = 0; e < pc; e++)
                {
                    float ax = _polyX[basei + e];
                    float ay = _polyY[basei + e];
                    float bx = _polyX[basei + ((e + 1) % pc)];
                    float by = _polyY[basei + ((e + 1) % pc)];
                    if (EdgeCross(ax, ay, bx, by, tri[p].X, tri[p].Y) < -eps)
                        return false;
                }
            }
            return true;
        }

        private static int ClipVertsToEdge(Span<ClipVert> src, int n, float ax, float ay, float bx, float by, Span<ClipVert> dst)
        {
            if (n < 3)
                return 0;
            int m = 0;
            ClipVert prev = src[n - 1];
            bool prevIn = EdgeCross(ax, ay, bx, by, prev.X, prev.Y) >= -0.05f;
            for (int i = 0; i < n && m < dst.Length; i++)
            {
                ClipVert cur = src[i];
                bool curIn = EdgeCross(ax, ay, bx, by, cur.X, cur.Y) >= -0.05f;
                if (curIn)
                {
                    if (!prevIn && m < dst.Length)
                        dst[m++] = IntersectVert(prev, cur, ax, ay, bx, by);
                    if (m < dst.Length)
                        dst[m++] = cur;
                }
                else if (prevIn && m < dst.Length)
                {
                    dst[m++] = IntersectVert(prev, cur, ax, ay, bx, by);
                }
                prev = cur;
                prevIn = curIn;
            }
            return m;
        }

        private static ClipVert IntersectVert(ClipVert a, ClipVert b, float ax, float ay, float bx, float by)
        {
            float dx = b.X - a.X;
            float dy = b.Y - a.Y;
            float ex = bx - ax;
            float ey = by - ay;
            float den = dx * ey - dy * ex;
            float t = 0f;
            if (MathF.Abs(den) > 1e-8f)
                t = Math.Clamp(((ax - a.X) * ey - (ay - a.Y) * ex) / den, 0f, 1f);
            return new ClipVert
            {
                X = a.X + dx * t,
                Y = a.Y + dy * t,
                U = a.U + (b.U - a.U) * t,
                V = a.V + (b.V - a.V) * t,
                C = a.C + (b.C - a.C) * t
            };
        }

        private static float PolygonArea(Span<float> xs, Span<float> ys, int n)
        {
            float area = 0f;
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                area += xs[i] * ys[j] - xs[j] * ys[i];
            }
            return area;
        }

        private static float EdgeCross(float ax, float ay, float bx, float by, float px, float py) =>
            (bx - ax) * (py - ay) - (by - ay) * (px - ax);

        private static int ClipPolyToRect(Span<float> xs, Span<float> ys, int n, float minX, float minY, float maxX, float maxY)
        {
            Span<float> ox = stackalloc float[16];
            Span<float> oy = stackalloc float[16];
            n = ClipPolyEdge(xs, ys, n, minX, minY, maxX, minY, ox, oy);
            CopyPoly(ox, oy, n, xs, ys);
            n = ClipPolyEdge(xs, ys, n, maxX, minY, maxX, maxY, ox, oy);
            CopyPoly(ox, oy, n, xs, ys);
            n = ClipPolyEdge(xs, ys, n, maxX, maxY, minX, maxY, ox, oy);
            CopyPoly(ox, oy, n, xs, ys);
            n = ClipPolyEdge(xs, ys, n, minX, maxY, minX, minY, ox, oy);
            CopyPoly(ox, oy, n, xs, ys);
            return n;
        }

        private int ClipAgainstStoredPoly(Span<float> xs, Span<float> ys, int n, int slot)
        {
            int pc = _polyCount[slot];
            int basei = slot * MaxClipVerts;
            Span<float> ox = stackalloc float[16];
            Span<float> oy = stackalloc float[16];
            for (int e = 0; e < pc && n >= 3; e++)
            {
                float ax = _polyX[basei + e];
                float ay = _polyY[basei + e];
                int nxt = (e + 1) % pc;
                float bx = _polyX[basei + nxt];
                float by = _polyY[basei + nxt];
                n = ClipPolyEdge(xs, ys, n, ax, ay, bx, by, ox, oy);
                CopyPoly(ox, oy, n, xs, ys);
            }
            return n;
        }

        private static int ClipPolyEdge(Span<float> xs, Span<float> ys, int n, float ax, float ay, float bx, float by, Span<float> ox, Span<float> oy)
        {
            if (n < 3)
                return 0;
            int m = 0;
            float prevX = xs[n - 1];
            float prevY = ys[n - 1];
            bool prevIn = EdgeCross(ax, ay, bx, by, prevX, prevY) >= -0.05f;
            for (int i = 0; i < n && m < ox.Length; i++)
            {
                float cx = xs[i];
                float cy = ys[i];
                bool curIn = EdgeCross(ax, ay, bx, by, cx, cy) >= -0.05f;
                if (curIn)
                {
                    if (!prevIn)
                    {
                        IntersectPoint(prevX, prevY, cx, cy, ax, ay, bx, by, out float ix, out float iy);
                        ox[m] = ix;
                        oy[m] = iy;
                        m++;
                    }
                    if (m < ox.Length)
                    {
                        ox[m] = cx;
                        oy[m] = cy;
                        m++;
                    }
                }
                else if (prevIn && m < ox.Length)
                {
                    IntersectPoint(prevX, prevY, cx, cy, ax, ay, bx, by, out float ix, out float iy);
                    ox[m] = ix;
                    oy[m] = iy;
                    m++;
                }
                prevX = cx;
                prevY = cy;
                prevIn = curIn;
            }
            return m;
        }

        private static void IntersectPoint(float x0, float y0, float x1, float y1, float ax, float ay, float bx, float by, out float ix, out float iy)
        {
            float dx = x1 - x0;
            float dy = y1 - y0;
            float ex = bx - ax;
            float ey = by - ay;
            float den = dx * ey - dy * ex;
            float t = 0f;
            if (MathF.Abs(den) > 1e-8f)
                t = Math.Clamp(((ax - x0) * ey - (ay - y0) * ex) / den, 0f, 1f);
            ix = x0 + dx * t;
            iy = y0 + dy * t;
        }

        private static void CopyPoly(Span<float> ox, Span<float> oy, int n, Span<float> xs, Span<float> ys)
        {
            for (int i = 0; i < n; i++)
            {
                xs[i] = ox[i];
                ys[i] = oy[i];
            }
        }

        private Vector4 ApplyAlpha(Vector4 color)
        {
            if (_alphaMul >= 0.9999f)
                return color;
            color.W *= _alphaMul;
            return color;
        }

        private void PushAlpha(float alpha)
        {
            _alphaStack.Add(_alphaMul);
            _alphaMul *= Math.Clamp(alpha, 0f, 1f);
        }

        private void PopAlpha()
        {
            if (_alphaStack.Count > 0)
            {
                _alphaMul = _alphaStack[_alphaStack.Count - 1];
                _alphaStack.RemoveAt(_alphaStack.Count - 1);
            }
            else
                _alphaMul = 1f;
        }

        private static void LogVboExhaustionOnce()
        {
            if (_loggedVboExhaustion)
                return;
            _loggedVboExhaustion = true;
            Console.WriteLine(
                $"[Draw2D] UI vertex budget exhausted (MaxQuads={MaxQuads}). Later draws this frame were dropped — collapse property categories or raise MaxQuads.");
        }

        /// <summary>
        /// True when vertices can be written straight into the buffer: no transform, no scissor clip and full
        /// alpha, so <see cref="AddVertex"/> would only copy the position and colour. Checked once per call instead
        /// of once per vertex. The vertex values written are the same as the general path produces.
        /// </summary>
        private bool CanWriteFast(int n) =>
            _transformIdentity && _scissorCount == 0 && _alphaMul >= 0.9999f && _mappedVertices != null
            && _vertexCount + n <= _maxVertices
            && (_vboCapacityBytes == 0 || _vboOffset + (ulong)(_vertexCount + n) * (ulong)sizeof(Draw2DVertex) <= _vboCapacityBytes);

        /// <summary>
        /// Like <see cref="CanWriteFast"/>, but also accepts a rectangle inside the active scissor when that scissor is an
        /// axis-aligned rectangle. The clip path emits a triangle unchanged when it lies inside or on the boundary of the
        /// clip (TriangleInsidePoly, with tolerance), so writing these triangles directly gives identical vertices.
        /// </summary>
        private bool CanWriteRectFast(float left, float top, float right, float bottom)
        {
            if (!(_transformIdentity && _alphaMul >= 0.9999f && _mappedVertices != null && _vertexCount + 6 <= _maxVertices
                && (_vboCapacityBytes == 0 || _vboOffset + (ulong)(_vertexCount + 6) * (ulong)sizeof(Draw2DVertex) <= _vboCapacityBytes)))
                return false;
            if (_scissorCount == 0)
                return true;
            int slot = _scissorCount - 1;
            int pc = _polyCount[slot];
            if (pc != 4)
                return false;
            int b = slot * MaxClipVerts;
            float minX = float.PositiveInfinity, minY = float.PositiveInfinity;
            float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
            for (int i = 0; i < 4; i++)
            {
                float x = _polyX[b + i], y = _polyY[b + i];
                minX = MathF.Min(minX, x); maxX = MathF.Max(maxX, x);
                minY = MathF.Min(minY, y); maxY = MathF.Max(maxY, y);
            }
            for (int i = 0; i < 4; i++)
            {
                float x = _polyX[b + i], y = _polyY[b + i];
                if ((x != minX && x != maxX) || (y != minY && y != maxY))
                    return false;
            }
            return left >= minX && right <= maxX && top >= minY && bottom <= maxY;
        }

        private void PutVertex(Draw2DVertex* vtx, float x, float y, float u, float v, Vector4 color)
        {
            vtx->Position = new Vector4(x, y, 0f, 1f);
            vtx->TexCoord = new Vector2(u, v);
            vtx->Color = color;
            vtx->TexIndex = _batchSlot;
            vtx->ShapeSize = _shapeSize;
            vtx->ShapeRadius = _shapeRadius;
            vtx->BorderColor = _borderColor;
            vtx->BorderWidth = _borderWidth;
        }

        private void AddRectGradientVerts(
            float px, float py, float sx, float sy,
            Vector4 colorLeft, Vector4 colorRight,
            float uvMinX, float uvMinY, float uvMaxX, float uvMaxY)
        {
            float left = px, right = px + sx, top = py, bottom = py + sy;
            if (CanWriteRectFast(left, top, right, bottom))
            {
                Draw2DVertex* v = _mappedVertices + _vertexCount;
                PutVertex(v + 0, left, top, uvMinX, uvMinY, colorLeft);
                PutVertex(v + 1, left, bottom, uvMinX, uvMaxY, colorLeft);
                PutVertex(v + 2, right, bottom, uvMaxX, uvMaxY, colorRight);
                PutVertex(v + 3, left, top, uvMinX, uvMinY, colorLeft);
                PutVertex(v + 4, right, bottom, uvMaxX, uvMaxY, colorRight);
                PutVertex(v + 5, right, top, uvMaxX, uvMinY, colorRight);
                _vertexCount += 6;
                return;
            }
            AddVertex(left, top, 0, uvMinX, uvMinY, colorLeft);
            AddVertex(left, bottom, 0, uvMinX, uvMaxY, colorLeft);
            AddVertex(right, bottom, 0, uvMaxX, uvMaxY, colorRight);
            AddVertex(left, top, 0, uvMinX, uvMinY, colorLeft);
            AddVertex(right, bottom, 0, uvMaxX, uvMaxY, colorRight);
            AddVertex(right, top, 0, uvMaxX, uvMinY, colorRight);
        }

        private void AddLineVerts(float startX, float startY, float endX, float endY, Vector4 color, float thickness)
        {
            float dx = endX - startX;
            float dy = endY - startY;
            float length = MathF.Sqrt(dx * dx + dy * dy);
            if (length < 1e-6f)
                return;
            float dirX = dx / length;
            float dirY = dy / length;
            float normalX = -dirY * (thickness * 0.5f);
            float normalY = dirX * (thickness * 0.5f);
            float p1x = startX + normalX, p1y = startY + normalY;
            float p2x = startX - normalX, p2y = startY - normalY;
            float p3x = endX - normalX, p3y = endY - normalY;
            float p4x = endX + normalX, p4y = endY + normalY;
            if (CanWriteFast(6))
            {
                Draw2DVertex* v = _mappedVertices + _vertexCount;
                PutVertex(v + 0, p1x, p1y, 0, 0, color);
                PutVertex(v + 1, p2x, p2y, 0, 1, color);
                PutVertex(v + 2, p3x, p3y, 1, 1, color);
                PutVertex(v + 3, p1x, p1y, 0, 0, color);
                PutVertex(v + 4, p3x, p3y, 1, 1, color);
                PutVertex(v + 5, p4x, p4y, 1, 0, color);
                _vertexCount += 6;
                return;
            }
            AddVertex(p1x, p1y, 0, 0, 0, color);
            AddVertex(p2x, p2y, 0, 0, 1, color);
            AddVertex(p3x, p3y, 0, 1, 1, color);
            AddVertex(p1x, p1y, 0, 0, 0, color);
            AddVertex(p3x, p3y, 0, 1, 1, color);
            AddVertex(p4x, p4y, 0, 1, 0, color);
        }

        private int DrawRectGradient(
            float px, float py, float sx, float sy,
            Vector4 colorLeft, Vector4 colorRight,
            ulong textureId, float uvMinX, float uvMinY, float uvMaxX, float uvMaxY, int blendMode)
        {
            if (sx == 0f || sy == 0f || RectOutsideScissor(px, py, sx, sy))
                return 0;
            if (BeginBatchIfEmpty(textureId, blendMode, 6))
                return 1;
            PrepareBatch(textureId, blendMode);
            AddRectGradientVerts(px, py, sx, sy, colorLeft, colorRight, uvMinX, uvMinY, uvMaxX, uvMaxY);
            return 0;
        }

        private int DrawRectGradientVertical(
            float px, float py, float sx, float sy,
            Vector4 colorTop, Vector4 colorBottom,
            ulong textureId, float uvMinX, float uvMinY, float uvMaxX, float uvMaxY, int blendMode)
        {
            if (sx == 0f || sy == 0f || RectOutsideScissor(px, py, sx, sy))
                return 0;
            if (BeginBatchIfEmpty(textureId, blendMode, 6))
                return 1;
            PrepareBatch(textureId, blendMode);
            float left = px, right = px + sx, top = py, bottom = py + sy;
            if (CanWriteRectFast(left, top, right, bottom))
            {
                Draw2DVertex* v = _mappedVertices + _vertexCount;
                PutVertex(v + 0, left, top, uvMinX, uvMinY, colorTop);
                PutVertex(v + 1, left, bottom, uvMinX, uvMaxY, colorBottom);
                PutVertex(v + 2, right, bottom, uvMaxX, uvMaxY, colorBottom);
                PutVertex(v + 3, left, top, uvMinX, uvMinY, colorTop);
                PutVertex(v + 4, right, bottom, uvMaxX, uvMaxY, colorBottom);
                PutVertex(v + 5, right, top, uvMaxX, uvMinY, colorTop);
                _vertexCount += 6;
                return 0;
            }
            AddVertex(left, top, 0, uvMinX, uvMinY, colorTop);
            AddVertex(left, bottom, 0, uvMinX, uvMaxY, colorBottom);
            AddVertex(right, bottom, 0, uvMaxX, uvMaxY, colorBottom);
            AddVertex(left, top, 0, uvMinX, uvMinY, colorTop);
            AddVertex(right, bottom, 0, uvMaxX, uvMaxY, colorBottom);
            AddVertex(right, top, 0, uvMaxX, uvMinY, colorTop);
            return 0;
        }

        private int DrawQuad(
            float p1x, float p1y, float p2x, float p2y, float p3x, float p3y, float p4x, float p4y,
            Vector4 color, ulong textureId,
            float uvMinX, float uvMinY, float uvMaxX, float uvMaxY, int blendMode)
        {
            if (BeginBatchIfEmpty(textureId, blendMode, 6))
                return 1;
            PrepareBatch(textureId, blendMode);
            if (CanWriteFast(6))
            {
                Draw2DVertex* v = _mappedVertices + _vertexCount;
                PutVertex(v + 0, p1x, p1y, uvMinX, uvMinY, color);
                PutVertex(v + 1, p2x, p2y, uvMinX, uvMaxY, color);
                PutVertex(v + 2, p3x, p3y, uvMaxX, uvMaxY, color);
                PutVertex(v + 3, p1x, p1y, uvMinX, uvMinY, color);
                PutVertex(v + 4, p3x, p3y, uvMaxX, uvMaxY, color);
                PutVertex(v + 5, p4x, p4y, uvMaxX, uvMinY, color);
                _vertexCount += 6;
                return 0;
            }
            AddVertex(p1x, p1y, 0, uvMinX, uvMinY, color);
            AddVertex(p2x, p2y, 0, uvMinX, uvMaxY, color);
            AddVertex(p3x, p3y, 0, uvMaxX, uvMaxY, color);
            AddVertex(p1x, p1y, 0, uvMinX, uvMinY, color);
            AddVertex(p3x, p3y, 0, uvMaxX, uvMaxY, color);
            AddVertex(p4x, p4y, 0, uvMaxX, uvMinY, color);
            return 0;
        }

        private int DrawLine(float startX, float startY, float endX, float endY, Vector4 color, float thickness, ulong whiteTextureId)
        {
            float dx = endX - startX;
            float dy = endY - startY;
            float length = MathF.Sqrt(dx * dx + dy * dy);
            if (length < 1e-6f)
                return 0;
            if (BeginBatchIfEmpty(whiteTextureId, _currentBlendMode, 6))
                return 1;
            PrepareBatch(whiteTextureId, _currentBlendMode);
            AddLineVerts(startX, startY, endX, endY, color, thickness);
            return 0;
        }

        // Unit-circle table for one segment count. The values come from the same expressions the circle
        // loops used before, so the emitted vertices are bit-identical; only the repeated trig calls are gone.
        private int _unitSegments = -1;
        private float[] _unitCos = Array.Empty<float>();
        private float[] _unitSin = Array.Empty<float>();

        private void EnsureUnitCircle(int segments)
        {
            if (segments == _unitSegments)
                return;
            const float twoPi = MathF.Tau;
            var cos = new float[segments + 1];
            var sin = new float[segments + 1];
            for (int i = 0; i <= segments; i++)
            {
                float angle = i / (float)segments * twoPi;
                cos[i] = MathF.Cos(angle);
                sin[i] = MathF.Sin(angle);
            }
            _unitCos = cos;
            _unitSin = sin;
            _unitSegments = segments;
        }

        private int DrawCircle(float cx, float cy, float radius, Vector4 color, int segments, ulong whiteTextureId)
        {
            segments = Math.Max(3, segments);
            int needed = segments * 3;
            if (BeginBatchIfEmpty(whiteTextureId, _currentBlendMode, needed))
                return 1;
            PrepareBatch(whiteTextureId, _currentBlendMode);
            EnsureUnitCircle(segments);
            var cos = _unitCos;
            var sin = _unitSin;
            float x1 = cx + cos[0] * radius;
            float y1 = cy + sin[0] * radius;
            if (CanWriteFast(segments * 3))
            {
                Draw2DVertex* v = _mappedVertices + _vertexCount;
                for (int i = 0; i < segments; i++)
                {
                    float x2 = cx + cos[i + 1] * radius;
                    float y2 = cy + sin[i + 1] * radius;
                    PutVertex(v + 0, cx, cy, 0.5f, 0.5f, color);
                    PutVertex(v + 1, x1, y1, 0.5f, 0.5f, color);
                    PutVertex(v + 2, x2, y2, 0.5f, 0.5f, color);
                    v += 3;
                    x1 = x2;
                    y1 = y2;
                }
                _vertexCount += segments * 3;
                return 0;
            }
            for (int i = 0; i < segments; i++)
            {
                float x2 = cx + cos[i + 1] * radius;
                float y2 = cy + sin[i + 1] * radius;
                AddVertex(cx, cy, 0, 0.5f, 0.5f, color);
                AddVertex(x1, y1, 0, 0.5f, 0.5f, color);
                AddVertex(x2, y2, 0, 0.5f, 0.5f, color);
                x1 = x2;
                y1 = y2;
            }
            return 0;
        }

        private int DrawRoundedOutlineFill(
            float px, float py, float sx, float sy, Vector4 borderColor, float radius, float thickness, int blendMode)
        {
            _shapeSize = new Vector2(sx, sy);
            _shapeRadius = radius;
            _borderColor = borderColor;
            _borderWidth = thickness;
            var fill = borderColor;
            fill.W = 0;
            int result = DrawRectGradient(px, py, sx, sy, fill, fill, _whiteTextureId, 0, 0, 1, 1, blendMode);
            _shapeRadius = -1f;
            _shapeSize = Vector2.Zero;
            _borderColor = Vector4.Zero;
            _borderWidth = 0f;
            return result;
        }

        private int DrawRoundedFill(
            float px, float py, float sx, float sy, Vector4 colorA, Vector4 colorB, ulong textureId,
            float uvMinX, float uvMinY, float uvMaxX, float uvMaxY, float radius, int blendMode, bool vertical)
        {
            _shapeSize = new Vector2(sx, sy);
            _shapeRadius = radius;
            int result = vertical
                ? DrawRectGradientVertical(px, py, sx, sy, colorA, colorB, textureId, uvMinX, uvMinY, uvMaxX, uvMaxY, blendMode)
                : DrawRectGradient(px, py, sx, sy, colorA, colorB, textureId, uvMinX, uvMinY, uvMaxX, uvMaxY, blendMode);
            _shapeRadius = -1f;
            _shapeSize = Vector2.Zero;
            return result;
        }

        private int DrawRoundedRect(
            float px, float py, float sx, float sy, Vector4 color, ulong textureId,
            float uvMinX, float uvMinY, float uvMaxX, float uvMaxY,
            float radius, float blurRadius, float glassBrightness, int blendMode)
        {
            _roundedPush.Size = new Vector2(sx, sy);
            _roundedPush.Radius = radius;
            _roundedPush.Thickness = 0;
            _roundedPush.BorderColor = Vector4.Zero;
            _roundedPush.BlurRadius = blurRadius;
            _roundedPush.GlassBrightness = glassBrightness;
            return DrawRectGradient(px, py, sx, sy, color, color, textureId, uvMinX, uvMinY, uvMaxX, uvMaxY, blendMode);
        }

        private int DrawRoundedRectGradientVertical(
            float px, float py, float sx, float sy,
            Vector4 colorTop, Vector4 colorBottom, float radius, int blendMode)
        {
            _roundedPush.Size = new Vector2(sx, sy);
            _roundedPush.Radius = radius;
            _roundedPush.Thickness = 0;
            _roundedPush.BorderColor = Vector4.Zero;
            _roundedPush.BlurRadius = 0;
            _roundedPush.GlassBrightness = 1;
            return DrawRectGradientVertical(px, py, sx, sy, colorTop, colorBottom, _whiteTextureId, 0, 0, 1, 1, blendMode);
        }

        private int DrawRoundedRectOutline(
            float px, float py, float sx, float sy, Vector4 borderColor, float radius, float thickness, int blendMode)
        {
            _roundedPush.Size = new Vector2(sx, sy);
            _roundedPush.Radius = radius;
            _roundedPush.Thickness = thickness;
            _roundedPush.BorderColor = borderColor;
            _roundedPush.BlurRadius = 0;
            _roundedPush.GlassBrightness = 1;
            var fill = borderColor;
            fill.W = 0;
            return DrawRectGradient(px, py, sx, sy, fill, fill, _whiteTextureId, 0, 0, 1, 1, blendMode);
        }

        private int DrawBlurredRect(
            float px, float py, float sx, float sy, Vector4 color, ulong textureId,
            float texWidth, float texHeight, float radius, float chromaticAmount, int blendMode,
            float quadWidth, float quadHeight, float cornerRadius,
            float uvMinX = 0f, float uvMinY = 0f, float uvMaxX = 1f, float uvMaxY = 1f)
        {
            _blurPush.Resolution = new Vector2(texWidth, texHeight);
            _blurPush.Radius = radius;
            _blurPush.Amount = chromaticAmount;
            _blurPush.QuadSize = new Vector2(quadWidth > 0.5f ? quadWidth : sx, quadHeight > 0.5f ? quadHeight : sy);
            _blurPush.CornerRadius = cornerRadius;
            _blurPush.UvMin = new Vector2(uvMinX, uvMinY);
            _blurPush.UvMax = new Vector2(uvMaxX, uvMaxY);
            return DrawRectGradient(px, py, sx, sy, color, color, textureId, uvMinX, uvMinY, uvMaxX, uvMaxY, blendMode);
        }

        private int DrawGlitchedRect(
            float px, float py, float sx, float sy, Vector4 color, ulong textureId,
            float texWidth, float texHeight,
            float intensity, float time, float rgbSplit, float bandCount, float blockPx, int blendMode,
            float decode)
        {
            _glitchPush.Resolution = new Vector2(texWidth, texHeight);
            _glitchPush.Intensity = intensity;
            _glitchPush.Time = time;
            _glitchPush.RgbSplit = rgbSplit;
            _glitchPush.BandCount = bandCount;
            _glitchPush.BlockPx = blockPx;
            _glitchPush.Decode = decode;
            return DrawRectGradient(px, py, sx, sy, color, color, textureId, 0, 0, 1, 1, blendMode);
        }

        /// <summary>
        /// A chamfer box as one quad in the default batch. The fragment shader cuts the bottom-right corner and draws the
        /// edge ring, from the per-vertex shape data (ShapeRadius = -2 - cut marks a chamfer).
        /// </summary>
        private int DrawChamferQuad(float px, float py, float sx, float sy, Vector4 fill, Vector4 edge, float cut, float thickness, int blendMode)
        {
            _shapeSize = new Vector2(sx, sy);
            _shapeRadius = -2f - cut;
            _borderColor = edge;
            _borderWidth = thickness;
            int result = DrawRectGradient(px, py, sx, sy, fill, fill, _whiteTextureId, 0, 0, 1, 1, blendMode);
            _shapeRadius = -1f;
            _shapeSize = Vector2.Zero;
            _borderColor = Vector4.Zero;
            _borderWidth = 0f;
            return result;
        }

        private int DrawRectRotated(
            float positionX, float positionY, float sizeX, float sizeY, Vector4 color, ulong textureId,
            float uvMinX, float uvMinY, float uvMaxX, float uvMaxY,
            float rotation, float originX, float originY, int blendMode)
        {
            float cos = MathF.Cos(rotation);
            float sin = MathF.Sin(rotation);
            float dxX = cos * sizeX, dxY = sin * sizeX;
            float dyX = -sin * sizeY, dyY = cos * sizeY;
            float offsetX = dxX * originX + dyX * originY;
            float offsetY = dxY * originX + dyY * originY;
            float p1x = positionX - offsetX, p1y = positionY - offsetY;
            float p2x = p1x + dyX, p2y = p1y + dyY;
            float p3x = p1x + dxX + dyX, p3y = p1y + dxY + dyY;
            float p4x = p1x + dxX, p4y = p1y + dxY;
            return DrawQuad(p1x, p1y, p2x, p2y, p3x, p3y, p4x, p4y, color, textureId, uvMinX, uvMinY, uvMaxX, uvMaxY, blendMode);
        }

        private int DrawStreak(
            float startX, float startY, float endX, float endY,
            float startWidth, float endWidth, Vector4 color, ulong textureId,
            float uvMinX, float uvMinY, float uvMaxX, float uvMaxY, int blendMode)
        {
            float dx = endX - startX;
            float dy = endY - startY;
            float length = MathF.Sqrt(dx * dx + dy * dy);
            if (length < 0.1f)
                return 0;
            float dirX = dx / length, dirY = dy / length;
            float normalX = -dirY, normalY = dirX;
            float p1x = startX - normalX * (startWidth * 0.5f);
            float p1y = startY - normalY * (startWidth * 0.5f);
            float p2x = startX + normalX * (startWidth * 0.5f);
            float p2y = startY + normalY * (startWidth * 0.5f);
            float p3x = endX + normalX * (endWidth * 0.5f);
            float p3y = endY + normalY * (endWidth * 0.5f);
            float p4x = endX - normalX * (endWidth * 0.5f);
            float p4y = endY - normalY * (endWidth * 0.5f);
            return DrawQuad(p1x, p1y, p2x, p2y, p3x, p3y, p4x, p4y, color, textureId, uvMinX, uvMinY, uvMaxX, uvMaxY, blendMode);
        }

        private int DrawRectOutline(float px, float py, float sx, float sy, Vector4 color, float thickness, ulong whiteTextureId)
        {
            if (EnsureBatch(whiteTextureId, 0, 24) != 0)
                return 1;
            AddRectGradientVerts(px, py, sx, thickness, color, color, 0, 0, 1, 1);
            AddRectGradientVerts(px, py + sy - thickness, sx, thickness, color, color, 0, 0, 1, 1);
            AddRectGradientVerts(px, py, thickness, sy, color, color, 0, 0, 1, 1);
            AddRectGradientVerts(px + sx - thickness, py, thickness, sy, color, color, 0, 0, 1, 1);
            return 0;
        }

        private int DrawCircleOutline(float cx, float cy, float radius, Vector4 color, float thickness, int segments, ulong whiteTextureId)
        {
            segments = Math.Max(3, segments);
            int needed = segments * 6;
            if (EnsureBatch(whiteTextureId, 0, needed) != 0)
                return 1;
            EnsureUnitCircle(segments);
            var cos = _unitCos;
            var sin = _unitSin;
            float x1 = cx + cos[0] * radius;
            float y1 = cy + sin[0] * radius;
            for (int i = 0; i < segments; i++)
            {
                float x2 = cx + cos[i + 1] * radius;
                float y2 = cy + sin[i + 1] * radius;
                AddLineVerts(x1, y1, x2, y2, color, thickness);
                x1 = x2;
                y1 = y2;
            }
            return 0;
        }

        private int DrawGlyphQuads(ulong textureId, int blendMode, int offset, int count, ref int startIndex)
        {
            if (count <= 0 || offset < 0 || offset >= _glyphScratch.Count)
            {
                startIndex = count;
                return 0;
            }

            int index = startIndex;
            while (index < count)
            {
                int remaining = count - index;
                int spaceQuads = (_maxVertices - _vertexCount) / 6;
                if (spaceQuads <= 0)
                {
                    startIndex = index;
                    return 1;
                }
                int chunk = Math.Min(remaining, spaceQuads);
                int needed = chunk * 6;
                if (EnsureBatch(textureId, blendMode, needed) != 0)
                {
                    startIndex = index;
                    return 1;
                }

                for (int i = 0; i < chunk; i++)
                {
                    GlyphQuad quad = _glyphScratch[offset + index + i];
                    AddRectGradientVerts(quad.X, quad.Y, quad.W, quad.H, quad.Color, quad.Color, quad.U0, quad.V0, quad.U1, quad.V1);
                }
                index += chunk;
            }

            startIndex = count;
            return 0;
        }

        /// <summary>
        /// Expand scratch line segments into the current white-texture triangle batch.
        /// Returns 1 when the VBO needs a GPU flush before the rest can fit (resume via startIndex).
        /// Uses Alpha blend so lines composite over radar chrome like other HUD strokes.
        /// </summary>
        private int DrawLineBatch(Vector4 color, float thickness, int offset, int count, ref int startIndex)
        {
            if (count <= 0 || offset < 0 || offset >= _lineScratch.Count)
            {
                startIndex = count;
                return 0;
            }

            const int blendAlpha = 1; // BlendMode.Alpha — matches HUD chrome
            int index = startIndex;
            while (index < count)
            {
                int remaining = count - index;
                int spaceLines = (_maxVertices - _vertexCount) / 6;
                if (spaceLines <= 0)
                {
                    startIndex = index;
                    return 1;
                }
                int chunk = Math.Min(remaining, spaceLines);
                int needed = chunk * 6;
                if (EnsureBatch(_whiteTextureId, blendAlpha, needed) != 0)
                {
                    startIndex = index;
                    return 1;
                }

                for (int i = 0; i < chunk; i++)
                {
                    Draw2DLineSeg seg = _lineScratch[offset + index + i];
                    AddLineVerts(seg.AX, seg.AY, seg.BX, seg.BY, color, thickness);
                }
                index += chunk;
            }

            startIndex = count;
            return 0;
        }

        private static uint ReadU32(byte* slot, int offset) => *(uint*)(slot + offset);
        private static int ReadI32(byte* slot, int offset) => *(int*)(slot + offset);
        private static float ReadF32(byte* slot, int offset) => *(float*)(slot + offset);
        private static ulong ReadU64(byte* slot, int offset) => *(ulong*)(slot + offset);
        private static Vector4 ReadF32x4(byte* slot, int offset) =>
            new(ReadF32(slot, offset), ReadF32(slot, offset + 4), ReadF32(slot, offset + 8), ReadF32(slot, offset + 12));

        private static float[] CreateIdentity() =>
        [
            1, 0, 0, 0,
            0, 1, 0, 0,
            0, 0, 1, 0,
            0, 0, 0, 1
        ];

        private static void CopyMatrix(float[] src, float[] dst)
        {
            for (int i = 0; i < 16; i++)
                dst[i] = src[i];
        }

        private static void MulMatrix(float[] a, float[] b, float[] output)
        {
            for (int row = 0; row < 4; row++)
            {
                for (int col = 0; col < 4; col++)
                {
                    output[row * 4 + col] =
                        a[row * 4 + 0] * b[0 * 4 + col] +
                        a[row * 4 + 1] * b[1 * 4 + col] +
                        a[row * 4 + 2] * b[2 * 4 + col] +
                        a[row * 4 + 3] * b[3 * 4 + col];
                }
            }
        }

        private static void TransformPoint(float[] m, float x, float y, float z, float w, out float ox, out float oy, out float oz, out float ow)
        {
            ox = x * m[0] + y * m[4] + z * m[8] + w * m[12];
            oy = x * m[1] + y * m[5] + z * m[9] + w * m[13];
            oz = x * m[2] + y * m[6] + z * m[10] + w * m[14];
            ow = x * m[3] + y * m[7] + z * m[11] + w * m[15];
        }

        private static void OrthographicOffCenter(float left, float right, float bottom, float top, float near, float far, float[] output)
        {
            float rl = right - left;
            float tb = top - bottom;
            float fn = far - near;
            output[0] = 2f / rl; output[1] = 0; output[2] = 0; output[3] = 0;
            output[4] = 0; output[5] = 2f / tb; output[6] = 0; output[7] = 0;
            output[8] = 0; output[9] = 0; output[10] = -1f / fn; output[11] = 0;
            output[12] = -(right + left) / rl; output[13] = -(top + bottom) / tb; output[14] = -near / fn; output[15] = 1;
        }

        private static Scissor4 IntersectScissor(Scissor4 a, Scissor4 b)
        {
            float x1 = MathF.Max(a.X, b.X);
            float y1 = MathF.Max(a.Y, b.Y);
            float x2 = MathF.Min(a.X + a.W, b.X + b.W);
            float y2 = MathF.Min(a.Y + a.H, b.Y + b.H);
            return new Scissor4(x1, y1, MathF.Max(0, x2 - x1), MathF.Max(0, y2 - y1));
        }

        private static bool IsTranslation(float[] m)
        {
            const float e = 1e-5f;
            return MathF.Abs(m[0] - 1f) < e && MathF.Abs(m[5] - 1f) < e
                && MathF.Abs(m[10] - 1f) < e && MathF.Abs(m[15] - 1f) < e
                && MathF.Abs(m[1]) < e && MathF.Abs(m[2]) < e && MathF.Abs(m[3]) < e
                && MathF.Abs(m[4]) < e && MathF.Abs(m[6]) < e && MathF.Abs(m[7]) < e
                && MathF.Abs(m[8]) < e && MathF.Abs(m[9]) < e && MathF.Abs(m[11]) < e
                && MathF.Abs(m[14]) < e;
        }

        private readonly struct Scissor4
        {
            public readonly float X;
            public readonly float Y;
            public readonly float W;
            public readonly float H;
            public Scissor4(float x, float y, float w, float h)
            {
                X = x;
                Y = y;
                W = w;
                H = h;
            }
        }

        private static bool MatricesEqual(float[] a, float[] b)
        {
            for (int i = 0; i < 16; i++)
            {
                if (MathF.Abs(a[i] - b[i]) >= 1e-6f)
                    return false;
            }
            return true;
        }
    }
}
