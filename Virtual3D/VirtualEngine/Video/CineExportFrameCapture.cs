using System;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.UI;
using Virtual3D.World;

namespace Virtual3D.Video
{
    /// <summary>
    /// Composites the 3D SDR frame plus cinematic overlays (video, text, narration)
    /// into a CPU BGRA buffer for MP4 encoding.
    /// </summary>
    public static class CineExportFrameCapture
    {
        public static bool TryCaptureComposite(
            Tex2D sdrTexture,
            int width,
            int height,
            out byte[] bgra,
            out int outW,
            out int outH)
        {
            var size = new Vector2(width, height);
            return DocsUiCapture.TryCapture(
                draw => DrawOverlays(draw, size, sdrTexture),
                size,
                out bgra,
                out outW,
                out outH,
                clearColor: new Vector4(0f, 0f, 0f, 1f));
        }

        /// <summary>Text / video / narration only — black background, no 3D scene pass.</summary>
        public static bool TryCaptureOverlaysOnly(
            int width,
            int height,
            out byte[] bgra,
            out int outW,
            out int outH)
        {
            var size = new Vector2(width, height);
            return DocsUiCapture.TryCapture(
                draw => DrawOverlays(draw, size, sdrTexture: null),
                size,
                out bgra,
                out outW,
                out outH,
                clearColor: new Vector4(0f, 0f, 0f, 1f));
        }

        private static void DrawOverlays(Draw2D draw, Vector2 size, Tex2D? sdrTexture)
        {
            if (sdrTexture != null)
                draw.DrawRect(Vector2.Zero, size, Vector4.One, sdrTexture);

            if (CineVideoTrack.HasActiveOverlay)
                CineVideoTrack.RenderActiveOverlay(draw, Vector2.Zero, size);

            if (CineScreenColorTrack.HasActiveOverlay)
                CineScreenColorTrack.RenderActiveOverlay(draw, size);

            if (CineTextTrack.HasActiveOverlay)
                CineTextTrack.RenderActiveOverlay(draw, size);

            if (!string.IsNullOrEmpty(GameManager.ActiveNarrationText))
                GameMap.RenderNarration(draw, size);
        }
    }
}
