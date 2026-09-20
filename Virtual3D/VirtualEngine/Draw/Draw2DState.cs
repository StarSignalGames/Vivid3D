using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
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
        private readonly List<float[]> _transformStack = new();
        private readonly List<(int Width, int Height)> _renderTargetStack = new();
        private List<float[]> _scissorStack = new();
        private readonly List<List<float[]>> _scissorBaseStack = new();
        private readonly List<int> _stencilBaseStack = new();
        private int _stencilLevel;
        private int _vertexCount;
        private ulong _vboOffset;
        private ulong _currentTextureId;
        private int _currentBlendMode = 1;
        private int _currentPipelineId = PipelineDefault;
        private int _batchPipelineId = PipelineDefault;
        private PushConstantsBlur _blurPush;
        private PushConstantsRoundedRect _roundedPush;
        private PushConstantsGlitch _glitchPush = new() { Decode = 1f };
        private Draw2DVertex* _mappedVertices;
        private ulong _vboCapacityBytes;
        private int _maxVertices = MaxVertices;
        private ulong _whiteTextureId;
        private bool _transformIdentity = true;
        private readonly List<float> _alphaStack = new();
        private float _alphaMul = 1f;

        private byte* _commandData;
        private int _commandCount;
        private int _executeIndex;
        private readonly List<GlyphQuad> _glyphScratch = new();
        private bool _disposed;

        public int VertexCount => _vertexCount;
        public ulong VboOffset => _vboOffset;
        public bool HasScissor => _scissorStack.Count > 0;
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
            _currentPipelineId = PipelineDefault;
            _batchPipelineId = PipelineDefault;
            _stencilLevel = 0;
            CopyMatrix(_identity, _currentTransform);
            _transformIdentity = true;
            _transformStack.Clear();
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
            if (_scissorStack.Count > 0)
            {
                float[] top = _scissorStack[_scissorStack.Count - 1];
                scissor4[0] = top[0];
                scissor4[1] = top[1];
                scissor4[2] = top[2];
                scissor4[3] = top[3];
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
            _transformStack.Add((float[])_currentTransform.Clone());
            CopyMatrix(_identity, _currentTransform);
            _transformIdentity = true;
            _renderTargetStack.Add((width, height));
            _stencilBaseStack.Add(_stencilLevel);
            _stencilLevel = 0;
            _scissorBaseStack.Add(_scissorStack);
            _scissorStack = new List<float[]>();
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

            _scissorStack = _scissorBaseStack.Count > 0
                ? _scissorBaseStack[_scissorBaseStack.Count - 1]
                : new List<float[]>();
            if (_scissorBaseStack.Count > 0)
                _scissorBaseStack.RemoveAt(_scissorBaseStack.Count - 1);

            if (_transformStack.Count > 0)
            {
                CopyMatrix(_transformStack[_transformStack.Count - 1], _currentTransform);
                _transformStack.RemoveAt(_transformStack.Count - 1);
            }
            else
            {
                CopyMatrix(_identity, _currentTransform);
            }
            _transformIdentity = MatricesEqual(_currentTransform, _identity);
            UpdateProjection();
        }

        public void ResetCommands()
        {
            _commandCount = 0;
            _executeIndex = 0;
            _glyphScratch.Clear();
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

        public int AppendGlyphScratch(GlyphQuad* glyphs, int count)
        {
            if (glyphs == null || count <= 0)
                return _glyphScratch.Count;

            int offset = _glyphScratch.Count;
            for (int i = 0; i < count; i++)
                _glyphScratch.Add(glyphs[i]);
            return offset;
        }

        public int ExecuteCommands()
        {
            SyncCommandCountFromPin();
            while (_executeIndex < _commandCount)
            {
                int index = _executeIndex;
                byte* slot = _commandData + index * Draw2DCommands.Stride;
                uint opcode = ReadU32(slot, 0);
                int result = ExecuteCommand(opcode, slot);
                if (result == 1)
                    return 1;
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
                    float[] matrix = new float[16];
                    for (int i = 0; i < 16; i++)
                        matrix[i] = ReadF32(slot, 8 + i * 4);
                    PushTransform(matrix);
                    return 0;
                }
                case Draw2DCommands.PopTransform:
                    PopTransform();
                    return 0;
                case Draw2DCommands.PushScissor:
                    if (_vertexCount > 0)
                        return 1;
                    PushScissor(ReadF32(slot, 8), ReadF32(slot, 12), ReadF32(slot, 16), ReadF32(slot, 20));
                    return 0;
                case Draw2DCommands.PopScissor:
                    if (_vertexCount > 0)
                        return 1;
                    PopScissor();
                    return 0;
                case Draw2DCommands.PushAlpha:
                    if (_vertexCount > 0)
                        return 1;
                    PushAlpha(ReadF32(slot, 8));
                    return 0;
                case Draw2DCommands.PopAlpha:
                    if (_vertexCount > 0)
                        return 1;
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
                        ReadF32(slot, 68), ReadF32(slot, 72), ReadF32(slot, 76));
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
                        0, 0, 1, 1,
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

        private void PushTransform(float[] matrix)
        {
            _transformStack.Add((float[])_currentTransform.Clone());
            float[] result = MulMatrix(matrix, _currentTransform);
            CopyMatrix(result, _currentTransform);
            _transformIdentity = false;
        }

        private void PopTransform()
        {
            if (_transformStack.Count > 0)
            {
                CopyMatrix(_transformStack[_transformStack.Count - 1], _currentTransform);
                _transformStack.RemoveAt(_transformStack.Count - 1);
            }
            else
            {
                CopyMatrix(_identity, _currentTransform);
            }
            _transformIdentity = MatricesEqual(_currentTransform, _identity);
        }

        private void PushScissor(float x, float y, float w, float h)
        {
            float[] screen = TransformScissor(x, y, w, h);
            if (_scissorStack.Count > 0)
                screen = IntersectScissor(screen, _scissorStack[_scissorStack.Count - 1]);
            _scissorStack.Add(screen);
        }

        private void PopScissor()
        {
            if (_scissorStack.Count > 0)
                _scissorStack.RemoveAt(_scissorStack.Count - 1);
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

            float[] proj = OrthographicOffCenter(0, _currentWidth, 0, _currentHeight, -1000, 1000);
            float[] zRemap =
            {
                1, 0, 0, 0,
                0, 1, 0, 0,
                0, 0, 0.5f, 0,
                0, 0, 0.5f, 1
            };
            CopyMatrix(MulMatrix(proj, zRemap), _projection);
        }

        private float[] TransformScissor(float x, float y, float w, float h)
        {
            // GPU scissors are axis-aligned. Bound all four local corners so 3D-rotated
            // (perspective) controls are not clipped to the TL–BR diagonal.
            Span<(float lx, float ly)> corners =
            [
                (x, y),
                (x + w, y),
                (x, y + h),
                (x + w, y + h)
            ];

            float sx = float.PositiveInfinity;
            float sy = float.PositiveInfinity;
            float ex = float.NegativeInfinity;
            float ey = float.NegativeInfinity;
            int valid = 0;
            for (int i = 0; i < corners.Length; i++)
            {
                float[] v = TransformPoint(_currentTransform, corners[i].lx, corners[i].ly, 0, 1);
                if (MathF.Abs(v[3]) < 1e-5f)
                    continue;
                float px = v[0] / v[3];
                float py = v[1] / v[3];
                if (!float.IsFinite(px) || !float.IsFinite(py))
                    continue;
                sx = MathF.Min(sx, px);
                sy = MathF.Min(sy, py);
                ex = MathF.Max(ex, px);
                ey = MathF.Max(ey, py);
                valid++;
            }

            if (valid == 0)
            {
                return [0, 0, _currentWidth, _currentHeight];
            }

            sx = MathF.Floor(sx);
            sy = MathF.Floor(sy);
            ex = MathF.Ceiling(ex);
            ey = MathF.Ceiling(ey);
            float clampedSx = Math.Clamp(sx, 0, _currentWidth);
            float clampedSy = Math.Clamp(sy, 0, _currentHeight);
            float clampedEx = Math.Clamp(ex, 0, _currentWidth);
            float clampedEy = Math.Clamp(ey, 0, _currentHeight);
            return
            [
                clampedSx,
                clampedSy,
                MathF.Max(0, clampedEx - clampedSx),
                MathF.Max(0, clampedEy - clampedSy)
            ];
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
            return _currentTextureId != textureId
                || _currentBlendMode != blendMode
                || _batchPipelineId != _currentPipelineId;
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
            _currentBlendMode = blendMode;
            _batchPipelineId = _currentPipelineId;
        }

        private int EnsureBatch(ulong textureId, int blendMode, int needed)
        {
            if (BeginBatchIfEmpty(textureId, blendMode, needed))
                return 1;
            PrepareBatch(textureId, blendMode);
            return 0;
        }

        private static bool _loggedVboExhaustion;

        private void AddVertex(float x, float y, float z, float u, float v, Vector4 color)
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
            else
            {
                float[] p = TransformPoint(_currentTransform, x, y, z, 1);
                vtx->Position = new Vector4(p[0], p[1], p[2], p[3]);
            }
            vtx->TexCoord = new Vector2(u, v);
            vtx->Color = ApplyAlpha(color);
            _vertexCount++;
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

        private void AddRectGradientVerts(
            float px, float py, float sx, float sy,
            Vector4 colorLeft, Vector4 colorRight,
            float uvMinX, float uvMinY, float uvMaxX, float uvMaxY)
        {
            float left = px, right = px + sx, top = py, bottom = py + sy;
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
            if (BeginBatchIfEmpty(textureId, blendMode, 6))
                return 1;
            PrepareBatch(textureId, blendMode);
            float left = px, right = px + sx, top = py, bottom = py + sy;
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
            if (BeginBatchIfEmpty(whiteTextureId, 0, 6))
                return 1;
            PrepareBatch(whiteTextureId, 0);
            AddLineVerts(startX, startY, endX, endY, color, thickness);
            return 0;
        }

        private int DrawCircle(float cx, float cy, float radius, Vector4 color, int segments, ulong whiteTextureId)
        {
            segments = Math.Max(3, segments);
            int needed = segments * 3;
            if (BeginBatchIfEmpty(whiteTextureId, 0, needed))
                return 1;
            PrepareBatch(whiteTextureId, 0);
            const float twoPi = MathF.Tau;
            for (int i = 0; i < segments; i++)
            {
                float angle1 = i / (float)segments * twoPi;
                float angle2 = (i + 1) / (float)segments * twoPi;
                float x1 = cx + MathF.Cos(angle1) * radius;
                float y1 = cy + MathF.Sin(angle1) * radius;
                float x2 = cx + MathF.Cos(angle2) * radius;
                float y2 = cy + MathF.Sin(angle2) * radius;
                AddVertex(cx, cy, 0, 0.5f, 0.5f, color);
                AddVertex(x1, y1, 0, 0.5f, 0.5f, color);
                AddVertex(x2, y2, 0, 0.5f, 0.5f, color);
            }
            return 0;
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
            float quadWidth, float quadHeight, float cornerRadius)
        {
            _blurPush.Resolution = new Vector2(texWidth, texHeight);
            _blurPush.Radius = radius;
            _blurPush.Amount = chromaticAmount;
            _blurPush.QuadSize = new Vector2(quadWidth > 0.5f ? quadWidth : sx, quadHeight > 0.5f ? quadHeight : sy);
            _blurPush.CornerRadius = cornerRadius;
            return DrawRectGradient(px, py, sx, sy, color, color, textureId, 0, 0, 1, 1, blendMode);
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
            const float twoPi = MathF.Tau;
            for (int i = 0; i < segments; i++)
            {
                float angle1 = i / (float)segments * twoPi;
                float angle2 = (i + 1) / (float)segments * twoPi;
                float x1 = cx + MathF.Cos(angle1) * radius;
                float y1 = cy + MathF.Sin(angle1) * radius;
                float x2 = cx + MathF.Cos(angle2) * radius;
                float y2 = cy + MathF.Sin(angle2) * radius;
                AddLineVerts(x1, y1, x2, y2, color, thickness);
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

        private static float[] MulMatrix(float[] a, float[] b)
        {
            float[] output = new float[16];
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
            return output;
        }

        private static float[] TransformPoint(float[] m, float x, float y, float z, float w) =>
        [
            x * m[0] + y * m[4] + z * m[8] + w * m[12],
            x * m[1] + y * m[5] + z * m[9] + w * m[13],
            x * m[2] + y * m[6] + z * m[10] + w * m[14],
            x * m[3] + y * m[7] + z * m[11] + w * m[15]
        ];

        private static float[] OrthographicOffCenter(float left, float right, float bottom, float top, float near, float far)
        {
            float rl = right - left;
            float tb = top - bottom;
            float fn = far - near;
            return
            [
                2f / rl, 0, 0, 0,
                0, 2f / tb, 0, 0,
                0, 0, -1f / fn, 0,
                -(right + left) / rl, -(top + bottom) / tb, -near / fn, 1
            ];
        }

        private static float[] IntersectScissor(float[] a, float[] b)
        {
            float x1 = MathF.Max(a[0], b[0]);
            float y1 = MathF.Max(a[1], b[1]);
            float x2 = MathF.Min(a[0] + a[2], b[0] + b[2]);
            float y2 = MathF.Min(a[1] + a[3], b[1] + b[3]);
            return [x1, y1, MathF.Max(0, x2 - x1), MathF.Max(0, y2 - y1)];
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
