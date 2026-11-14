using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;

namespace Vivid3D.Draw
{
    public static class Draw2DCommands
    {
        public const int Stride = 192;
        public const int MaxCommands = 65536;

        /// <summary>Byte offset of the element tag in each command slot (no command uses the last 8 bytes).</summary>
        public const int TagOffset = 184;

        /// <summary>Tag written into commands recorded now (0 = none). Diagnostics only.</summary>
        public static int RecordingTag;

        static readonly List<string> TagNames = new() { "(none)" };
        static readonly Dictionary<string, int> TagIds = new(StringComparer.Ordinal);

        /// <summary>Stable tag id for a HUD element name.</summary>
        public static int TagFor(string name)
        {
            if (!TagIds.TryGetValue(name, out int id))
            {
                id = TagNames.Count;
                TagNames.Add(name);
                TagIds[name] = id;
            }
            return id;
        }

        public static string TagName(int id) => id > 0 && id < TagNames.Count ? TagNames[id] : "(none)";

        public const uint SetPipeline = 1;
        public const uint PushTransform = 2;
        public const uint PopTransform = 3;
        public const uint PushScissor = 4;
        public const uint PopScissor = 5;
        public const uint PushAlpha = 6;
        public const uint PopAlpha = 7;
        public const uint DrawRectGradient = 10;
        public const uint DrawRectGradientV = 11;
        public const uint DrawQuad = 12;
        public const uint DrawLine = 13;
        public const uint DrawCircle = 14;
        public const uint DrawRoundedRect = 15;
        public const uint DrawRoundedRectGradV = 16;
        public const uint DrawRoundedRectOutline = 17;
        public const uint DrawBlurredRect = 18;
        public const uint DrawRectRotated = 19;
        public const uint DrawStreak = 20;
        public const uint DrawRectOutline = 21;
        public const uint DrawCircleOutline = 22;
        public const uint DrawGlyphs = 23;
        public const uint DrawFullscreenQuad = 24;
        public const uint DrawGlitchedRect = 25;
        /// <summary>Many lines → one vertex batch (scratch offset + count). Resume index at +28.</summary>
        public const uint DrawLines = 26;
        /// <summary>Rounded fill (no blur/border) drawn in the default batch: gradient colours, texture, radius.</summary>
        public const uint DrawRoundedFill = 27;
        /// <summary>Rounded outline (border ring) drawn in the default batch.</summary>
        public const uint DrawRoundedOutline = 28;
        /// <summary>Several rectangles and quads recorded as one command (scratch offset + count). Resume index at +28.</summary>
        public const uint DrawFused = 29;
        /// <summary>Fast-section mode toggle (Draw2D.BeginFastSection): Solid blends are folded into Alpha so batches do not split.</summary>
        public const uint SetFastMode = 30;
    }

    public unsafe struct Draw2DCommandWriter
    {
        private readonly byte* _buffer;
        private readonly int* _count;
        private static byte* _overflowScratch;
        private static bool _overflowLogged;

        public Draw2DCommandWriter(IntPtr buffer, IntPtr countPtr)
        {
            _buffer = (byte*)buffer;
            _count = (int*)countPtr;
        }

        /// <summary>Call from BeginFrame / ResetCommands so a full frame can warn again later.</summary>
        public static void ResetOverflowState()
        {
            _overflowLogged = false;
        }

        private byte* NextSlot()
        {
            int index = *_count;
            if (index >= Draw2DCommands.MaxCommands)
            {
                // Never throw — editor undock / debug-draw backlog must not kill the session.
                if (!_overflowLogged)
                {
                    _overflowLogged = true;
                    Console.WriteLine(
                        $"[Draw2D] Command buffer full ({Draw2DCommands.MaxCommands}); further draws this frame skipped.");
                }
                if (_overflowScratch == null)
                    _overflowScratch = (byte*)NativeMemory.Alloc((nuint)Draw2DCommands.Stride);
                NativeMemory.Clear(_overflowScratch, (UIntPtr)Draw2DCommands.Stride);
                return _overflowScratch;
            }

            *_count = index + 1;
            byte* slot = _buffer + index * Draw2DCommands.Stride;
            // Slots are reused each frame without zeroing the whole buffer; clear so stale
            // fields (e.g. glyph resume index at offset 28) cannot leak from prior frames.
            NativeMemory.Clear(slot, (UIntPtr)Draw2DCommands.Stride);
            *(int*)(slot + Draw2DCommands.TagOffset) = Draw2DCommands.RecordingTag;
            return slot;
        }

        private static void WriteU32(byte* slot, int offset, uint value) =>
            *(uint*)(slot + offset) = value;

        private static void WriteI32(byte* slot, int offset, int value) =>
            *(int*)(slot + offset) = value;

        private static void WriteF32(byte* slot, int offset, float value) =>
            *(float*)(slot + offset) = value;

        private static void WriteU64(byte* slot, int offset, ulong value) =>
            *(ulong*)(slot + offset) = value;

        private static void WriteColor(byte* slot, int offset, Vector4 color)
        {
            WriteF32(slot, offset, color.X);
            WriteF32(slot, offset + 4, color.Y);
            WriteF32(slot, offset + 8, color.Z);
            WriteF32(slot, offset + 12, color.W);
        }

        public void SetPipeline(int pipelineId)
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.SetPipeline);
            WriteI32(slot, 8, pipelineId);
        }

        public void PushTransform(Matrix4 matrix)
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.PushTransform);
            WriteF32(slot, 8, matrix.M11);
            WriteF32(slot, 12, matrix.M12);
            WriteF32(slot, 16, matrix.M13);
            WriteF32(slot, 20, matrix.M14);
            WriteF32(slot, 24, matrix.M21);
            WriteF32(slot, 28, matrix.M22);
            WriteF32(slot, 32, matrix.M23);
            WriteF32(slot, 36, matrix.M24);
            WriteF32(slot, 40, matrix.M31);
            WriteF32(slot, 44, matrix.M32);
            WriteF32(slot, 48, matrix.M33);
            WriteF32(slot, 52, matrix.M34);
            WriteF32(slot, 56, matrix.M41);
            WriteF32(slot, 60, matrix.M42);
            WriteF32(slot, 64, matrix.M43);
            WriteF32(slot, 68, matrix.M44);
        }

        public void PopTransform()
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.PopTransform);
        }

        public void PushScissor(float x, float y, float w, float h)
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.PushScissor);
            WriteF32(slot, 8, x);
            WriteF32(slot, 12, y);
            WriteF32(slot, 16, w);
            WriteF32(slot, 20, h);
        }

        public void PopScissor()
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.PopScissor);
        }

        public void SetFastMode(bool on)
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.SetFastMode);
            WriteI32(slot, 8, on ? 1 : 0);
        }

        public void PushAlpha(float alpha)
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.PushAlpha);
            WriteF32(slot, 8, alpha);
        }

        public void PopAlpha()
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.PopAlpha);
        }

        public void DrawRectGradient(
            float px, float py, float sx, float sy,
            Vector4 colorLeft, Vector4 colorRight,
            ulong textureId, Vector2 uvMin, Vector2 uvMax, int blendMode)
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.DrawRectGradient);
            WriteI32(slot, 8, blendMode);
            WriteF32(slot, 12, px);
            WriteF32(slot, 16, py);
            WriteF32(slot, 20, sx);
            WriteF32(slot, 24, sy);
            WriteColor(slot, 28, colorLeft);
            WriteColor(slot, 44, colorRight);
            WriteU64(slot, 60, textureId);
            WriteF32(slot, 68, uvMin.X);
            WriteF32(slot, 72, uvMin.Y);
            WriteF32(slot, 76, uvMax.X);
            WriteF32(slot, 80, uvMax.Y);
        }

        public void DrawRectGradientVertical(
            float px, float py, float sx, float sy,
            Vector4 colorTop, Vector4 colorBottom,
            ulong textureId, Vector2 uvMin, Vector2 uvMax, int blendMode)
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.DrawRectGradientV);
            WriteI32(slot, 8, blendMode);
            WriteF32(slot, 12, px);
            WriteF32(slot, 16, py);
            WriteF32(slot, 20, sx);
            WriteF32(slot, 24, sy);
            WriteColor(slot, 28, colorTop);
            WriteColor(slot, 44, colorBottom);
            WriteU64(slot, 60, textureId);
            WriteF32(slot, 68, uvMin.X);
            WriteF32(slot, 72, uvMin.Y);
            WriteF32(slot, 76, uvMax.X);
            WriteF32(slot, 80, uvMax.Y);
        }

        public void DrawQuad(
            Vector2 p1, Vector2 p2, Vector2 p3, Vector2 p4,
            Vector4 color, ulong textureId, Vector2 uvMin, Vector2 uvMax, int blendMode)
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.DrawQuad);
            WriteI32(slot, 8, blendMode);
            WriteF32(slot, 12, p1.X);
            WriteF32(slot, 16, p1.Y);
            WriteF32(slot, 20, p2.X);
            WriteF32(slot, 24, p2.Y);
            WriteF32(slot, 28, p3.X);
            WriteF32(slot, 32, p3.Y);
            WriteF32(slot, 36, p4.X);
            WriteF32(slot, 40, p4.Y);
            WriteColor(slot, 44, color);
            WriteU64(slot, 60, textureId);
            WriteF32(slot, 68, uvMin.X);
            WriteF32(slot, 72, uvMin.Y);
            WriteF32(slot, 76, uvMax.X);
            WriteF32(slot, 80, uvMax.Y);
        }

        public void DrawLine(Vector2 start, Vector2 end, Vector4 color, float thickness)
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.DrawLine);
            WriteF32(slot, 12, start.X);
            WriteF32(slot, 16, start.Y);
            WriteF32(slot, 20, end.X);
            WriteF32(slot, 24, end.Y);
            WriteColor(slot, 28, color);
            WriteF32(slot, 44, thickness);
        }

        /// <summary>
        /// Batch of screen-space lines from <see cref="Draw2DState"/> line scratch.
        /// Layout: color@12, thickness@28, offset@32, count@36, resume@40.
        /// </summary>
        public void DrawFused(int primOffset, int primCount)
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.DrawFused);
            WriteI32(slot, 8, primOffset);
            WriteI32(slot, 12, primCount);
            WriteI32(slot, 28, 0);
        }

        public void DrawLines(Vector4 color, float thickness, int lineOffset, int lineCount)
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.DrawLines);
            WriteColor(slot, 12, color);
            WriteF32(slot, 28, thickness);
            WriteI32(slot, 32, lineOffset);
            WriteI32(slot, 36, lineCount);
            WriteI32(slot, 40, 0); // resume index
        }

        public void DrawCircle(Vector2 center, float radius, Vector4 color, int segments)
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.DrawCircle);
            WriteF32(slot, 12, center.X);
            WriteF32(slot, 16, center.Y);
            WriteF32(slot, 20, radius);
            WriteColor(slot, 24, color);
            WriteI32(slot, 40, segments);
        }

        public void DrawRoundedRect(
            float px, float py, float sx, float sy, Vector4 color,
            ulong textureId, Vector2 uvMin, Vector2 uvMax,
            float radius, float blurRadius, float glassBrightness, int blendMode)
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.DrawRoundedRect);
            WriteI32(slot, 8, blendMode);
            WriteF32(slot, 12, px);
            WriteF32(slot, 16, py);
            WriteF32(slot, 20, sx);
            WriteF32(slot, 24, sy);
            WriteColor(slot, 28, color);
            WriteU64(slot, 44, textureId);
            WriteF32(slot, 52, uvMin.X);
            WriteF32(slot, 56, uvMin.Y);
            WriteF32(slot, 60, uvMax.X);
            WriteF32(slot, 64, uvMax.Y);
            WriteF32(slot, 68, radius);
            WriteF32(slot, 72, blurRadius);
            WriteF32(slot, 76, glassBrightness);
        }

        public void DrawRoundedRectGradientVertical(
            float px, float py, float sx, float sy,
            Vector4 colorTop, Vector4 colorBottom, float radius, int blendMode)
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.DrawRoundedRectGradV);
            WriteI32(slot, 8, blendMode);
            WriteF32(slot, 12, px);
            WriteF32(slot, 16, py);
            WriteF32(slot, 20, sx);
            WriteF32(slot, 24, sy);
            WriteColor(slot, 28, colorTop);
            WriteColor(slot, 44, colorBottom);
            WriteF32(slot, 60, radius);
        }

        public void DrawRoundedRectOutline(
            float px, float py, float sx, float sy, Vector4 color,
            float radius, float thickness, int blendMode)
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.DrawRoundedRectOutline);
            WriteI32(slot, 8, blendMode);
            WriteF32(slot, 12, px);
            WriteF32(slot, 16, py);
            WriteF32(slot, 20, sx);
            WriteF32(slot, 24, sy);
            WriteColor(slot, 28, color);
            WriteF32(slot, 44, radius);
            WriteF32(slot, 48, thickness);
        }

        public void DrawBlurredRect(
            float px, float py, float sx, float sy, Vector4 color,
            ulong textureId, float texWidth, float texHeight,
            float radius, float chromaticAmount, int blendMode,
            float quadWidth = 0f, float quadHeight = 0f, float cornerRadius = 0f,
            float uvMinX = 0f, float uvMinY = 0f, float uvMaxX = 1f, float uvMaxY = 1f)
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.DrawBlurredRect);
            WriteI32(slot, 8, blendMode);
            WriteF32(slot, 12, px);
            WriteF32(slot, 16, py);
            WriteF32(slot, 20, sx);
            WriteF32(slot, 24, sy);
            WriteColor(slot, 28, color);
            WriteU64(slot, 44, textureId);
            WriteF32(slot, 52, texWidth);
            WriteF32(slot, 56, texHeight);
            WriteF32(slot, 60, radius);
            WriteF32(slot, 64, chromaticAmount);
            WriteF32(slot, 68, quadWidth);
            WriteF32(slot, 72, quadHeight);
            WriteF32(slot, 76, cornerRadius);
            WriteF32(slot, 80, uvMinX);
            WriteF32(slot, 84, uvMinY);
            WriteF32(slot, 88, uvMaxX);
            WriteF32(slot, 92, uvMaxY);
        }

        public void DrawRectRotated(
            float px, float py, float sx, float sy, Vector4 color,
            ulong textureId, float rotation, Vector2 origin, int blendMode,
            float u0, float v0, float u1, float v1)
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.DrawRectRotated);
            WriteF32(slot, 80, u0);
            WriteF32(slot, 84, v0);
            WriteF32(slot, 88, u1);
            WriteF32(slot, 92, v1);
            WriteI32(slot, 8, blendMode);
            WriteF32(slot, 12, px);
            WriteF32(slot, 16, py);
            WriteF32(slot, 20, sx);
            WriteF32(slot, 24, sy);
            WriteColor(slot, 28, color);
            WriteU64(slot, 44, textureId);
            WriteF32(slot, 68, rotation);
            WriteF32(slot, 72, origin.X);
            WriteF32(slot, 76, origin.Y);
        }

        public void DrawRoundedOutline(
            float px, float py, float sx, float sy, Vector4 borderColor, float radius, float thickness, int blendMode)
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.DrawRoundedOutline);
            WriteI32(slot, 8, blendMode);
            WriteF32(slot, 12, px);
            WriteF32(slot, 16, py);
            WriteF32(slot, 20, sx);
            WriteF32(slot, 24, sy);
            WriteColor(slot, 28, borderColor);
            WriteF32(slot, 44, radius);
            WriteF32(slot, 48, thickness);
        }

        public void DrawRoundedFill(
            float px, float py, float sx, float sy, Vector4 colorA, Vector4 colorB,
            ulong textureId, Vector2 uvMin, Vector2 uvMax, float radius, int blendMode, bool vertical)
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.DrawRoundedFill);
            WriteI32(slot, 8, blendMode);
            WriteF32(slot, 12, px);
            WriteF32(slot, 16, py);
            WriteF32(slot, 20, sx);
            WriteF32(slot, 24, sy);
            WriteColor(slot, 28, colorA);
            WriteColor(slot, 44, colorB);
            WriteU64(slot, 60, textureId);
            WriteF32(slot, 68, uvMin.X);
            WriteF32(slot, 72, uvMin.Y);
            WriteF32(slot, 76, uvMax.X);
            WriteF32(slot, 80, uvMax.Y);
            WriteF32(slot, 84, radius);
            WriteI32(slot, 88, vertical ? 1 : 0);
        }

        public void DrawStreak(
            Vector2 start, Vector2 end, float startWidth, float endWidth,
            Vector4 color, ulong textureId, int blendMode)
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.DrawStreak);
            WriteI32(slot, 8, blendMode);
            WriteF32(slot, 12, start.X);
            WriteF32(slot, 16, start.Y);
            WriteF32(slot, 20, end.X);
            WriteF32(slot, 24, end.Y);
            WriteF32(slot, 28, startWidth);
            WriteF32(slot, 32, endWidth);
            WriteColor(slot, 36, color);
            WriteU64(slot, 52, textureId);
        }

        public void DrawRectOutline(float px, float py, float sx, float sy, Vector4 color, float thickness)
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.DrawRectOutline);
            WriteF32(slot, 12, px);
            WriteF32(slot, 16, py);
            WriteF32(slot, 20, sx);
            WriteF32(slot, 24, sy);
            WriteColor(slot, 28, color);
            WriteF32(slot, 44, thickness);
        }

        public void DrawCircleOutline(Vector2 center, float radius, Vector4 color, float thickness, int segments)
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.DrawCircleOutline);
            WriteF32(slot, 12, center.X);
            WriteF32(slot, 16, center.Y);
            WriteF32(slot, 20, radius);
            WriteColor(slot, 24, color);
            WriteF32(slot, 40, thickness);
            WriteI32(slot, 44, segments);
        }

        public void DrawGlyphs(ulong textureId, int glyphOffset, int glyphCount, int blendMode)
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.DrawGlyphs);
            WriteU64(slot, 8, textureId);
            WriteI32(slot, 16, blendMode);
            WriteI32(slot, 20, glyphOffset);
            WriteI32(slot, 24, glyphCount);
            WriteI32(slot, 28, 0);
        }

        public void DrawFullscreenQuad()
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.DrawFullscreenQuad);
        }

        public void DrawGlitchedRect(
            float px, float py, float sx, float sy, Vector4 color,
            ulong textureId, float texWidth, float texHeight,
            float intensity, float time, float rgbSplit, float bandCount, float blockPx, int blendMode,
            float decode = 1f)
        {
            byte* slot = NextSlot();
            WriteU32(slot, 0, Draw2DCommands.DrawGlitchedRect);
            WriteI32(slot, 8, blendMode);
            WriteF32(slot, 12, px);
            WriteF32(slot, 16, py);
            WriteF32(slot, 20, sx);
            WriteF32(slot, 24, sy);
            WriteColor(slot, 28, color);
            WriteU64(slot, 44, textureId);
            WriteF32(slot, 52, texWidth);
            WriteF32(slot, 56, texHeight);
            WriteF32(slot, 60, intensity);
            WriteF32(slot, 64, time);
            WriteF32(slot, 68, rgbSplit);
            WriteF32(slot, 72, bandCount);
            WriteF32(slot, 76, blockPx);
            WriteF32(slot, 80, decode);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct Draw2DFlushParams
    {
        public ulong CmdBuffer;
        public ulong Pipeline;
        public ulong PipelineLayout;
        public ulong DescriptorSet;
        public ulong Vbo;
        public ulong VboOffset;
        public uint VertexCount;
        public uint RenderWidth;
        public uint RenderHeight;
        public uint HasScissor;
        public Draw2DVkRect2D Scissor;
        public int PipelineId;
        public uint StateReset;
        public ulong LastPipeline;
        public ulong LastDescriptorSet;
        public ulong LastLayout;
        public float LastViewportWidth;
        public float LastViewportHeight;
        public Draw2DVkRect2D LastScissor;
        public fixed float Projection[16];
        public fixed float LastProjection[16];
        public fixed float BlurPush[4];
        public fixed float RoundedPush[10];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Draw2DFlushStateOut
    {
        public ulong LastPipeline;
        public ulong LastDescriptorSet;
        public ulong LastLayout;
        public float LastViewportWidth;
        public float LastViewportHeight;
        public Draw2DVkRect2D LastScissor;
        public Matrix4 LastProjection;
        public uint StateReset;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Draw2DVkRect2D
    {
        public int OffsetX;
        public int OffsetY;
        public uint Width;
        public uint Height;
    }
}
