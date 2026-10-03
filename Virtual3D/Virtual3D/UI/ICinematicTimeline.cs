using Virtual3D.Draw;
using Virtual3D.World;
using Virtual3D.UI;
using Virtual3D.Core;
using Virtual3D.Input;
using OpenTK.Mathematics;
using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Reflection;
using NAudio.Wave;
using Font = Virtual3D.Draw.Font;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    public class ICinematicTimeline : UIControl
    {
        public void RequestRebuild() => OnRebuildRequested?.Invoke();

        public Action? OnRebuildRequested { get; set; }

        public GameCine? Cinematic { get; set; }
        public float ZoomScale { get; set; } = 100.0f; // Pixels per second
        public float TimeOffset { get; set; } = 0.0f; // In seconds
        public float TimeGuideHeight { get; set; } = 30.0f;
        public float TrackHeight { get; set; } = GameCine.EditorTrackRowHeight;
        public float FolderHeaderHeight { get; set; } = GameCine.EditorFolderHeaderHeight;
        public float HorizontalPadding { get; set; } = 6.0f; // Gap from the splitter
        /// <summary>Snap keyframe drags to markers / other keys (Shift temporarily disables).</summary>
        public bool SnapEnabled { get; set; } = true;
        public float SnapPixelThreshold { get; set; } = 8f;
        
        public Action<CineTrackBase, float>? OnRecordRequest { get; set; }
        public Action<CineTrackBase, float>? OnAnimRecordRequest { get; set; }
        public Action<CineScriptTrack, float>? OnScriptRecordRequest { get; set; }
        public Action<float, float>? OnSetDurationRequest { get; set; }
        public Action<float>? OnSeek { get; set; }
        /// <summary>
        /// Fired every frame while the playhead is being dragged. Used for cheap particle
        /// one-shot scrub so FX stay live even when <see cref="OnSeek"/> is rate-limited.
        /// </summary>
        public Action<float>? OnScrubFrame { get; set; }
        public Action? OnAudioScrubBegin { get; set; }
        public Action<float>? OnAudioScrub { get; set; }
        public Action? OnAudioScrubEnd { get; set; }
        public Action<object>? OnKeyframeSelected { get; set; }

        private static readonly Dictionary<Type, PropertyInfo?> s_valuePropCache = new();
        private static readonly Dictionary<Type, PropertyInfo?> s_timePropCache = new();

        private static PropertyInfo? GetKeyframeValueProperty(object kf)
        {
            var type = kf.GetType();
            if (!s_valuePropCache.TryGetValue(type, out var pi))
            {
                pi = type.GetProperty("Value");
                s_valuePropCache[type] = pi;
            }
            return pi;
        }

        private static PropertyInfo? GetKeyframeTimeProperty(object kf)
        {
            var type = kf.GetType();
            if (!s_timePropCache.TryGetValue(type, out var pi))
            {
                pi = type.GetProperty("Time");
                s_timePropCache[type] = pi;
            }
            return pi;
        }

        /// <summary>True while the user is dragging the playhead (LMB scrub).</summary>
        public bool IsSeeking => _isSeeking;

        public Vector4 GuideColor { get; set; } = new Vector4(0.25f, 0.25f, 0.3f, 1.0f); // Lighter for contrast
        public Vector4 TickColor { get; set; } = new Vector4(1.0f, 1.0f, 1.0f, 1.0f); // Pure white
        public Vector4 LabelColor { get; set; } = new Vector4(1.0f, 1.0f, 1.0f, 1.0f);
        public Vector4 KeyframeColor { get; set; } = new Vector4(1.0f, 0.85f, 0.3f, 1.0f);
        public Vector4 WorkspaceColor { get; set; } = new Vector4(1.0f, 1.0f, 1.2f, 0.12f); // Visible highlight
        public Vector4 EndLineColor { get; set; } = new Vector4(1.0f, 1.0f, 1.0f, 0.6f);

        private bool _isSeeking = false;
        private bool _isPanning = false;
        private Vector2 _lastMousePos;
        private IVerticalMenu? _contextMenu;
        private CineMarker? _selectedMarker;

        private class SelectedKeyframe
        {
            public CineTrackBase Track;
            public object Keyframe; // The actual CineKeyframe<T> instance
            public float InitialTime;
        }

        private List<SelectedKeyframe> _selectedKeyframes = new List<SelectedKeyframe>();
        private bool _isDraggingKeyframes = false;
        private bool _isResizingKeyframe = false;
        private bool _resizeFromLeft = false;
        private object? _resizeKeyframe; // CineTimeKeyframe or CineSkeletalAnimKeyframe
        private CineTrackBase? _resizeTrack;
        private float _resizeInitialTime;
        private float _resizeInitialDuration;
        private float _resizeInitialEnd;
        private Vector2 _dragMouseStart;
        private Vector2? _selectionRectStart;
        private Vector2 _selectionRectEnd;
        private bool _isSelectingRect = false;
        private readonly List<SelectedKeyframe> _marqueeBaseSelection = new List<SelectedKeyframe>();
        private const float KeyframeEdgeHitPx = 8f;
        private bool _isDraggingPlayRangeIn;
        private bool _isDraggingPlayRangeOut;
        private float _lastAudioScrubTime = -1f;
        private float _lastSeekPlayhead = float.NaN;
        private long _lastSeekWallTimestamp;

        public ICinematicTimeline()
        {
            // Set to transparent so base.OnRender doesn't overdraw our custom content
            BackgroundColor = Vector4.Zero;
            CanFocus = true;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            base.OnRender(renderer, font);

            // Vector2 absPos = GetAbsolutePosition(); // Transitioned to local coordinates
            Vector2 size = Size;
            float stickyY = Math.Max(0, -Position.Y);
            
            // Background - Use local origin
            var theme = GameUI.CurrentTheme;
            renderer.DrawRect(Vector2.Zero, size, theme.TimelineBgColor, null);
            
            try 
            {
                // 3. Draw Workspace Range (0 to Duration)
                if (Cinematic != null)
                {
                    float duration = Cinematic.GetEffectiveDuration();
                    float durationW = duration * ZoomScale; 
                    float startX = HorizontalPadding - TimeOffset * ZoomScale; 
                    
                    float visibleStartX = Math.Max(HorizontalPadding, startX);
                    float visibleEndX = Math.Min(size.X, startX + durationW);
                    
                    if (visibleEndX > visibleStartX)
                    {
                        renderer.DrawRect(new Vector2(visibleStartX, TimeGuideHeight), 
                                         new Vector2(visibleEndX - visibleStartX, size.Y - TimeGuideHeight), 
                                         WorkspaceColor, null);
                    }

                    float endX = startX + duration * ZoomScale;
                    if (endX >= HorizontalPadding && endX <= size.X)
                    {
                        renderer.DrawRect(new Vector2(endX - 1, TimeGuideHeight), new Vector2(2, size.Y - TimeGuideHeight), EndLineColor, null);
                    }

                    // 4. Draw Tracks (same lane order/heights as the left track list)
                    float currentY = TimeGuideHeight;
                    var themeFolder = theme.TimelineTrackSeparatorColor;
                    foreach (var lane in Cinematic.BuildEditorLanes())
                    {
                        if (currentY + lane.Height < stickyY) { currentY += lane.Height; continue; }
                        if (currentY > stickyY + (OwnerUI?.Size.Y ?? 1000)) break;

                        if (lane.IsFolderHeader)
                        {
                            Vector4 folderTop = theme.TimelineTrackTopColor * new Vector4(0.85f, 0.85f, 0.9f, 1f);
                            Vector4 folderBottom = theme.TimelineTrackBottomColor * new Vector4(0.85f, 0.85f, 0.9f, 1f);
                            renderer.DrawRectVerticalGradient(new Vector2(0, currentY), new Vector2(size.X, lane.Height), folderTop, folderBottom, null);
                            renderer.DrawRect(new Vector2(0, currentY + lane.Height - 1), new Vector2(size.X, 1), themeFolder, null);
                            currentY += lane.Height;
                            continue;
                        }

                        var track = lane.Track!;
                        Vector4 accent = track.TrackColor;
                        // Tint the timeline row with the track color (keep theme readable).
                        Vector4 trackTop = Vector4.Lerp(theme.TimelineTrackTopColor, accent, 0.22f);
                        Vector4 trackBottom = Vector4.Lerp(theme.TimelineTrackBottomColor, accent, 0.16f);
                        trackTop.W = theme.TimelineTrackTopColor.W;
                        trackBottom.W = theme.TimelineTrackBottomColor.W;
                        if (track.IsMuted)
                        {
                            trackTop *= new Vector4(0.55f, 0.55f, 0.55f, 1f);
                            trackBottom *= new Vector4(0.55f, 0.55f, 0.55f, 1f);
                            accent *= new Vector4(0.5f, 0.5f, 0.5f, 1f);
                        }
                        if (track.IsSoloed)
                            accent = Vector4.Lerp(accent, new Vector4(1f, 0.85f, 0.2f, 1f), 0.45f);

                        renderer.DrawRectVerticalGradient(new Vector2(0, currentY), new Vector2(size.X, lane.Height), trackTop, trackBottom, null);
                        // Color stripe matching the left track head accent.
                        renderer.DrawRect(new Vector2(0, currentY), new Vector2(3f, lane.Height), accent, null);
                        renderer.DrawRect(new Vector2(0, currentY + lane.Height - 1), new Vector2(size.X, 1), theme.TimelineTrackSeparatorColor, null);
                        DrawTrackKeyframes(renderer, font, track, new Vector2(0, currentY));
                        currentY += lane.Height;
                    }

                    DrawMarkerLines(renderer, font, stickyY, size, theme);
                    DrawPlayRangeOverlay(renderer, stickyY, size);
                }

                // 7. Draw Selection Rect
                if (_isSelectingRect && _selectionRectStart.HasValue)
                {
                    // Selection Rect is now drawn in local space
                    Vector2 min = new Vector2(Math.Min(_selectionRectStart.Value.X, _selectionRectEnd.X), Math.Min(_selectionRectStart.Value.Y, _selectionRectEnd.Y));
                    Vector2 max = new Vector2(Math.Max(_selectionRectStart.Value.X, _selectionRectEnd.X), Math.Max(_selectionRectStart.Value.Y, _selectionRectEnd.Y));
                    Vector2 rectSize = max - min;
                    if (rectSize.X > 0.5f && rectSize.Y > 0.5f)
                    {
                        renderer.DrawRect(min, rectSize, theme.TimelineMarqueeFillColor, null);
                        renderer.DrawRectOutline(min, rectSize, theme.TimelineMarqueeBorderColor, 1.5f);
                    }
                }

                // 8. Draw Time Guide Overlay (Sticky)
                renderer.DrawRect(new Vector2(0, stickyY), new Vector2(size.X, TimeGuideHeight), theme.TimelineBgColor, null); 
                renderer.DrawRect(new Vector2(0, stickyY + TimeGuideHeight - 1), new Vector2(size.X, 1), theme.TimelineTrackSeparatorColor, null);
                DrawTimeGuide(renderer, font, new Vector2(0, stickyY), theme);

                // 9. Play-range In/Out mini-playheads on the ruler (above ticks, under main playhead)
                DrawPlayRangeHandles(renderer, theme, stickyY, size);

                // 10. Playhead on top of ruler + tracks (skip when far off-screen so stem cannot bleed left)
                if (Cinematic != null)
                {
                    float playheadX = HorizontalPadding + (Cinematic.CurrentTime - TimeOffset) * ZoomScale;
                    if (playheadX >= -24f && playheadX <= size.X + 24f)
                        DrawPlayhead(renderer, theme, playheadX, stickyY, size.Y);
                }
            }
            catch (Exception ex)
            {
                var errorFont = font ?? GameUI.CurrentFont;
                if (errorFont != null)
                    errorFont.DrawString(renderer, $"ERR: {ex.Message}", new Vector2(20, 80), 0.7f, new Vector4(1, 0, 0, 1));
            }

        }

        private float StickyRulerY => Math.Max(0f, -Position.Y);

        private bool IsPointerOnTimeRuler(Vector2 localMouse) =>
            localMouse.Y >= StickyRulerY && localMouse.Y < StickyRulerY + TimeGuideHeight;

        private void DrawPlayhead(Draw2D renderer, UITheme theme, float playheadX, float stickyY, float bottomY)
        {
            const float headW = 16f;
            const float headH = 13f;
            const float stemW = 3f;
            const float stemOutline = 5f;
            float headX = playheadX - headW * 0.5f;
            float headY = stickyY + 1f;
            float stemTop = headY + headH - 1f;
            float stemH = Math.Max(0f, bottomY - stemTop);

            Vector4 accent = theme.TimelinePlayheadColor;
            Vector4 headTop = Vector4.Lerp(accent, Vector4.One, 0.38f);
            Vector4 headBottom = Vector4.Lerp(accent, accent * new Vector4(0.55f, 0.55f, 0.55f, 1f), 0.55f);
            Vector4 darkOutline = theme.TimelinePlayheadOutlineColor;
            Vector4 grip = Vector4.Lerp(accent, Vector4.One, 0.65f);

            // Stem: dark outline then fill
            renderer.DrawRect(new Vector2(playheadX - stemOutline * 0.5f, stemTop), new Vector2(stemOutline, stemH), darkOutline, null);
            renderer.DrawRect(new Vector2(playheadX - stemW * 0.5f, stemTop), new Vector2(stemW, stemH), accent, null);

            // Head: dark under-capsule + fill + dark outline (even on all sides)
            renderer.DrawRoundedRect(new Vector2(headX - 1f, headY - 1f), new Vector2(headW + 2f, headH + 2f), darkOutline, 6f);
            renderer.DrawRoundedRectGradientVertical(new Vector2(headX, headY), new Vector2(headW, headH), headTop, headBottom, 5f);
            renderer.DrawRoundedRectOutline(new Vector2(headX, headY), new Vector2(headW, headH), darkOutline, 5f, 1.5f);

            // Center grip dot
            renderer.DrawRoundedRect(new Vector2(playheadX - 2.5f, headY + headH * 0.5f - 2.5f), new Vector2(5f, 5f), darkOutline, 2.5f);
            renderer.DrawRoundedRect(new Vector2(playheadX - 2f, headY + headH * 0.5f - 2f), new Vector2(4f, 4f), grip, 2f);
        }

        private void DrawMarkerLines(Draw2D renderer, Font? font, float stickyY, Vector2 size, UITheme theme)
        {
            if (Cinematic?.Markers == null || Cinematic.Markers.Count == 0)
                return;

            Font? drawFont = font ?? GameUI.CurrentFont;
            foreach (var marker in Cinematic.Markers)
            {
                float x = HorizontalPadding + (marker.Time - TimeOffset) * ZoomScale;
                if (x < HorizontalPadding - 2 || x > size.X + 2) continue;

                bool selected = _selectedMarker == marker;
                Vector4 color = selected
                    ? new Vector4(1f, 0.85f, 0.25f, 1f)
                    : new Vector4(0.95f, 0.55f, 0.2f, 0.9f);

                renderer.DrawRect(new Vector2(x - 1f, TimeGuideHeight), new Vector2(2f, size.Y - TimeGuideHeight), color * new Vector4(1, 1, 1, 0.55f), null);
                renderer.DrawRect(new Vector2(x - 1f, stickyY), new Vector2(2f, TimeGuideHeight), color, null);

                if (drawFont != null)
                {
                    string label = marker.DisplayLabel;
                    drawFont.DrawString(renderer, label, new Vector2(x + 3f, stickyY + 4f), 0.6f, color);
                }
            }
        }

        private void DrawPlayRangeOverlay(Draw2D renderer, float stickyY, Vector2 size)
        {
            if (Cinematic == null || !Cinematic.UsePlayRange)
                return;

            float inn = Cinematic.GetResolvedPlayRangeIn();
            float outt = Cinematic.GetResolvedPlayRangeOut();
            float inX = HorizontalPadding + (inn - TimeOffset) * ZoomScale;
            float outX = HorizontalPadding + (outt - TimeOffset) * ZoomScale;

            // Dim regions outside the play range (track area in content space)
            float left = HorizontalPadding;
            float right = size.X;
            float trackTop = TimeGuideHeight;
            float trackH = Math.Max(0f, size.Y - trackTop);
            if (inX > left)
            {
                float w = Math.Min(right, inX) - left;
                if (w > 0)
                    renderer.DrawRect(new Vector2(left, trackTop), new Vector2(w, trackH),
                        new Vector4(0f, 0f, 0f, 0.35f), null);
            }
            if (outX < right)
            {
                float x0 = Math.Max(left, outX);
                float w = right - x0;
                if (w > 0)
                    renderer.DrawRect(new Vector2(x0, trackTop), new Vector2(w, trackH),
                        new Vector4(0f, 0f, 0f, 0.35f), null);
            }
        }

        private void DrawPlayRangeHandles(Draw2D renderer, UITheme theme, float stickyY, Vector2 size)
        {
            if (Cinematic == null || !Cinematic.UsePlayRange)
                return;

            float inn = Cinematic.GetResolvedPlayRangeIn();
            float outt = Cinematic.GetResolvedPlayRangeOut();
            float inX = HorizontalPadding + (inn - TimeOffset) * ZoomScale;
            float outX = HorizontalPadding + (outt - TimeOffset) * ZoomScale;

            // Range highlight strip along the bottom of the sticky ruler
            float barX = Math.Max(0f, inX);
            float barW = Math.Max(0f, Math.Min(size.X, outX) - barX);
            if (barW > 0.5f)
            {
                renderer.DrawRect(
                    new Vector2(barX, stickyY + TimeGuideHeight - 3f),
                    new Vector2(barW, 3f),
                    new Vector4(0.3f, 0.9f, 0.55f, 0.55f),
                    null);
            }

            Vector4 inAccent = new Vector4(0.25f, 0.92f, 0.55f, 1f);
            Vector4 outAccent = new Vector4(0.95f, 0.45f, 0.35f, 1f);
            if (_isDraggingPlayRangeIn)
                inAccent = Vector4.Lerp(inAccent, Vector4.One, 0.35f);
            if (_isDraggingPlayRangeOut)
                outAccent = Vector4.Lerp(outAccent, Vector4.One, 0.35f);
            if (inX >= -20f && inX <= size.X + 20f)
                DrawRangeMiniPlayhead(renderer, theme, inX, stickyY, inAccent, isIn: true);
            if (outX >= -20f && outX <= size.X + 20f)
                DrawRangeMiniPlayhead(renderer, theme, outX, stickyY, outAccent, isIn: false);
        }

        /// <summary>
        /// Compact ruler handle for play-range In/Out — smaller than the main playhead,
        /// with a bracket tip so In vs Out stay distinguishable while dragging.
        /// </summary>
        private void DrawRangeMiniPlayhead(Draw2D renderer, UITheme theme, float x, float stickyY, Vector4 accent, bool isIn)
        {
            const float headW = 12f;
            const float headH = 11f;
            const float stemW = 2f;
            float headY = stickyY + 2f;
            float headX = isIn ? x - 2f : x - headW + 2f;
            Vector4 darkOutline = theme.TimelinePlayheadOutlineColor;
            Vector4 headTop = Vector4.Lerp(accent, Vector4.One, 0.35f);
            Vector4 headBottom = Vector4.Lerp(accent, accent * new Vector4(0.5f, 0.5f, 0.5f, 1f), 0.5f);

            // Short stem through the ruler into the first track row
            float stemTop = headY + headH - 1f;
            float stemH = TimeGuideHeight - (stemTop - stickyY) + 10f;
            renderer.DrawRect(new Vector2(x - 1.5f, stemTop), new Vector2(3f, stemH), darkOutline, null);
            renderer.DrawRect(new Vector2(x - stemW * 0.5f, stemTop), new Vector2(stemW, stemH), accent, null);

            // Head capsule on the ruler
            renderer.DrawRoundedRect(new Vector2(headX - 1f, headY - 1f), new Vector2(headW + 2f, headH + 2f), darkOutline, 4f);
            renderer.DrawRoundedRectGradientVertical(new Vector2(headX, headY), new Vector2(headW, headH), headTop, headBottom, 3.5f);
            renderer.DrawRoundedRectOutline(new Vector2(headX, headY), new Vector2(headW, headH), darkOutline, 3.5f, 1.25f);

            // Bracket notch: In opens right, Out opens left
            float notchY = headY + 2.5f;
            float notchH = headH - 5f;
            if (isIn)
            {
                renderer.DrawRect(new Vector2(headX + 2f, notchY), new Vector2(2f, notchH), darkOutline, null);
                renderer.DrawRect(new Vector2(headX + 2f, notchY), new Vector2(5f, 2f), darkOutline, null);
                renderer.DrawRect(new Vector2(headX + 2f, notchY + notchH - 2f), new Vector2(5f, 2f), darkOutline, null);
            }
            else
            {
                renderer.DrawRect(new Vector2(headX + headW - 4f, notchY), new Vector2(2f, notchH), darkOutline, null);
                renderer.DrawRect(new Vector2(headX + headW - 7f, notchY), new Vector2(5f, 2f), darkOutline, null);
                renderer.DrawRect(new Vector2(headX + headW - 7f, notchY + notchH - 2f), new Vector2(5f, 2f), darkOutline, null);
            }
        }

        private const float PlayRangeHandleHitPx = 10f;

        private bool HitPlayRangeGrip(Vector2 localMouse, out bool hitIn)
        {
            hitIn = false;
            if (Cinematic == null || !Cinematic.UsePlayRange || !IsPointerOnTimeRuler(localMouse))
                return false;

            float inX = HorizontalPadding + (Cinematic.GetResolvedPlayRangeIn() - TimeOffset) * ZoomScale;
            float outX = HorizontalPadding + (Cinematic.GetResolvedPlayRangeOut() - TimeOffset) * ZoomScale;
            float dIn = Math.Abs(localMouse.X - inX);
            float dOut = Math.Abs(localMouse.X - outX);

            bool inHit = dIn <= PlayRangeHandleHitPx;
            bool outHit = dOut <= PlayRangeHandleHitPx;
            if (!inHit && !outHit)
                return false;

            // Prefer the closer handle when In/Out are near each other.
            if (inHit && outHit)
                hitIn = dIn <= dOut;
            else
                hitIn = inHit;
            return true;
        }

        /// <summary>
        /// Draws a waveform mapped to the full clip pixel range [clipStartX, clipEndX],
        /// only painting bars that intersect [visibleStart, visibleEnd]. Mapping to the
        /// full clip (not the clipped width) keeps the envelope stable while panning.
        /// </summary>
        private void DrawWaveform(
            Draw2D renderer,
            string? audioPath,
            float clipStartX,
            float clipEndX,
            float visibleStart,
            float visibleEnd,
            float rowY,
            Vector4 color)
        {
            float fullWidth = clipEndX - clipStartX;
            if (fullWidth < 8f) return;

            float visStart = Math.Max(clipStartX, visibleStart);
            float visEnd = Math.Min(clipEndX, visibleEnd);
            if (visEnd - visStart < 1f) return;

            int peakColumns = Math.Clamp((int)Math.Ceiling(fullWidth), 8, 2048);
            var peaks = AudioWaveformCache.GetPeaks(audioPath, peakColumns);
            if (peaks == null || peaks.Length == 0) return;

            float midY = rowY + TrackHeight * 0.5f;
            float amp = (TrackHeight - 14f) * 0.5f;
            int n = peaks.Length;

            int i0 = Math.Max(0, (int)Math.Floor((visStart - clipStartX) / fullWidth * n) - 1);
            int i1 = Math.Min(n, (int)Math.Ceiling((visEnd - clipStartX) / fullWidth * n) + 1);
            for (int i = i0; i < i1; i++)
            {
                float x0 = clipStartX + (i / (float)n) * fullWidth;
                float x1 = clipStartX + ((i + 1) / (float)n) * fullWidth;
                float draw0 = Math.Max(x0, visStart);
                float draw1 = Math.Min(x1, visEnd);
                if (draw1 <= draw0) continue;
                float h = Math.Max(1f, peaks[i] * amp);
                renderer.DrawRect(new Vector2(draw0, midY - h), new Vector2(draw1 - draw0, h * 2f), color, null);
            }
        }

        private void DrawTimeGuide(Draw2D renderer, Font? font, Vector2 rowStart, UITheme theme)
        {
            // Calculate an adaptive step to keep labels apart
            float minPixelsPerLabel = 50.0f;
            float step = 1.0f;
            
            // Progression: 1s, 2s, 5s, 10s, 30s, 60s, 120s (2m), 300s (5m), 600s (10m)
            float[] steps = { 0.5f, 1.0f, 2.0f, 5.0f, 10.0f, 30.0f, 60.0f, 120.0f, 300.0f, 600.0f };
            foreach (var s in steps)
            {
                step = s;
                if (step * ZoomScale >= minPixelsPerLabel) break;
            }

            float visibleStartTime = TimeOffset;
            float visibleEndTime = TimeOffset + (Size.X - HorizontalPadding) / ZoomScale;
            Font? drawFont = font ?? GameUI.CurrentFont;

            // Alignment: start at the first multiple of step before visibleStartTime
            float tStart = (float)Math.Floor(visibleStartTime / step) * step;

            for (float t = tStart; t <= visibleEndTime; t += step)
            {
                if (t < -0.001f) continue;

                float x = HorizontalPadding + (t - visibleStartTime) * ZoomScale;
                if (x < HorizontalPadding - 1) continue;
                if (x > Size.X + 1) continue;

                // Major Tick (2px wide)
                renderer.DrawRect(new Vector2(x - 1, rowStart.Y + TimeGuideHeight * 0.4f), new Vector2(2, TimeGuideHeight * 0.6f), theme.TimelineRulerTextColor, null);

                // Second Label
                if (drawFont != null)
                {
                    // Use G format or similar to avoid rounding 0.5 to 1
                    string label;
                    if (t >= 60)
                    {
                        int minutes = (int)t / 60;
                        float seconds = t % 60;
                        label = seconds == 0 ? $"{minutes}m" : $"{minutes}m{seconds:0.#}s";
                    }
                    else
                    {
                        label = $"{t:0.#}s";
                    }
                    
                    drawFont.DrawString(renderer, label, new Vector2(x + 4, rowStart.Y + 14), 0.75f, theme.TimelineRulerTextColor);
                }

                // Sub-ticks
                float subStep = step switch
                {
                    >= 60 => 10.0f,
                    >= 10 => 1.0f,
                    >= 5  => 1.0f,
                    >= 2  => 1.0f,
                    _     => step / 5.0f // e.g. if step is 1.0, subStep is 0.2
                };

                // For very small steps, just do a midpoint
                if (step <= 1.0f) subStep = step / 2.0f;

                for (float st = t + subStep; st < t + step - 0.001f; st += subStep)
                {
                    float sx = HorizontalPadding + (st - visibleStartTime) * ZoomScale;
                    if (sx < HorizontalPadding || sx > Size.X) continue;

                    // Draw sub-tick (slightly shorter/fainter)
                    renderer.DrawRect(new Vector2(sx, rowStart.Y + TimeGuideHeight * 0.5f), new Vector2(1, TimeGuideHeight * 0.5f), theme.TimelineRulerTextColor * 0.7f, null);
                }
            }
        }

        private void VisitKeyframes(CineTrackBase track, Action<CineTrackBase, object, float> visitor)
        {
            track.VisitKeyframes(visitor);
        }

        private void DrawTrackKeyframes(Draw2D renderer, Font? font, CineTrackBase track, Vector2 rowStart)
        {
            if (track is CineAudioTrack audioTrack)
            {
                float viewLeft = rowStart.X + HorizontalPadding;
                float viewRight = rowStart.X + Size.X;
                foreach (var kf in audioTrack.TriggerTrack.Keyframes)
                {
                    if (kf.Value != "Play") continue;

                    float t = kf.Time;
                    float x = rowStart.X + HorizontalPadding + (t - TimeOffset) * ZoomScale;
                    float dur = Math.Max(0.01f, audioTrack.AudioDuration);
                    float endX = x + dur * ZoomScale;

                    float startDraw = Math.Max(viewLeft, x);
                    float endDraw = Math.Min(viewRight, endX);

                    if (endDraw > startDraw)
                    {
                        bool isSelected = _selectedKeyframes.Exists(sk => sk.Keyframe == kf);
                        Vector4 bgColor = isSelected ? new Vector4(0.4f, 0.4f, 0.8f, 0.9f) : new Vector4(0.2f, 0.2f, 0.5f, 0.8f);
                        
                        renderer.DrawRect(new Vector2(startDraw, rowStart.Y + 4), new Vector2(endDraw - startDraw, TrackHeight - 8), bgColor, null);
                        DrawWaveform(renderer, audioTrack.AudioPath, x, endX, viewLeft, viewRight, rowStart.Y,
                            new Vector4(0.75f, 0.8f, 1f, isSelected ? 0.7f : 0.45f));
                        renderer.DrawRectOutline(new Vector2(startDraw, rowStart.Y + 4), new Vector2(endDraw - startDraw, TrackHeight - 8), isSelected ? Vector4.One : new Vector4(0.3f, 0.3f, 0.7f, 1.0f), 1f);

                        // Label follows the real clip start so it pans off-screen with the block.
                        if (font != null && x + 40f > viewLeft && x < viewRight)
                        {
                            string fileName = System.IO.Path.GetFileName(audioTrack.AudioPath);
                            float labelX = Math.Max(x + 4f, viewLeft + 4f);
                            if (endDraw - labelX > 40f)
                            {
                                Vector4 labelColor = GameUI.CurrentTheme.TimelineRulerTextColor;
                                font.DrawString(renderer, fileName, new Vector2(labelX, rowStart.Y + 12), 0.6f, labelColor);
                            }
                        }
                    }
                }
            }

            if (track is CineNarrationTrack narrationTrack)
            {
                float viewLeft = rowStart.X + HorizontalPadding;
                float viewRight = rowStart.X + Size.X;
                foreach (var kf in narrationTrack.Keyframes)
                {
                    if (string.IsNullOrEmpty(kf.Value)) continue;

                    float t = kf.Time;
                    float x = rowStart.X + HorizontalPadding + (t - TimeOffset) * ZoomScale;
                    float totalDur = Math.Max(0.01f, narrationTrack.GetConversationDuration(kf.Value));
                    float endX = x + totalDur * ZoomScale;

                    float startDraw = Math.Max(viewLeft, x);
                    float endDraw = Math.Min(viewRight, endX);

                    if (endDraw > startDraw)
                    {
                        bool isSelected = _selectedKeyframes.Exists(sk => sk.Keyframe == kf);
                        Vector4 bgColor = isSelected ? new Vector4(0.8f, 0.7f, 0.2f, 0.9f) : new Vector4(0.6f, 0.5f, 0.1f, 0.8f);
                        
                        renderer.DrawRect(new Vector2(startDraw, rowStart.Y + 4), new Vector2(endDraw - startDraw, TrackHeight - 8), bgColor, null);
                        renderer.DrawRectOutline(new Vector2(startDraw, rowStart.Y + 4), new Vector2(endDraw - startDraw, TrackHeight - 8), isSelected ? Vector4.One : new Vector4(0.9f, 0.8f, 0.2f, 1.0f), 1f);

                        // Draw sub-nodes
                        var conv = narrationTrack.GetOrLoadConversation(kf.Value);
                        if (conv != null)
                        {
                            float accum = 0;
                            var node = conv.RootNode;
                            while (node != null)
                            {
                                float nx = x + accum * ZoomScale;
                                float nextX = x + (accum + node.Duration) * ZoomScale;
                                float segStart = Math.Max(nx, startDraw);
                                float segEnd = Math.Min(nextX, endDraw);
                                if (segEnd > segStart && !string.IsNullOrEmpty(node.AudioPath))
                                {
                                    DrawWaveform(renderer, node.AudioPath, nx, nextX, viewLeft, viewRight, rowStart.Y,
                                        new Vector4(1f, 0.95f, 0.55f, isSelected ? 0.65f : 0.4f));
                                }

                                if (nx > startDraw && nx < endDraw)
                                {
                                    renderer.DrawRect(new Vector2(nx, rowStart.Y + 4), new Vector2(1, TrackHeight - 8), new Vector4(1, 1, 1, 0.3f), null);
                                }

                                if (font != null && nx + 5 < endDraw && nx < viewRight && nextX > viewLeft)
                                {
                                    float labelX = Math.Max(nx, startDraw) + 4;
                                    float labelWidth = Math.Min(nextX, endDraw) - labelX;
                                    if (labelWidth > 30)
                                    {
                                        Vector4 labelColor = GameUI.CurrentTheme.TimelineRulerTextColor;
                                        font.DrawString(renderer, node.ShortText, new Vector2(labelX, rowStart.Y + 12), 0.6f, labelColor);
                                    }
                                }

                                accum += node.Duration;
                                if (node.Choices != null && node.Choices.Count > 0) node = node.Choices[0];
                                else break;
                            }
                        }
                    }
                }
            }

            if (track is CineTimeTrack timeTrack)
            {
                foreach (var kf in timeTrack.Keyframes)
                {
                    if (kf is not CineTimeKeyframe tk) continue;

                    float t = tk.Time;
                    float x = rowStart.X + HorizontalPadding + (t - TimeOffset) * ZoomScale;
                    float endX = x + tk.Duration * ZoomScale;

                    float startDraw = Math.Max(rowStart.X + HorizontalPadding, x);
                    float endDraw = Math.Min(rowStart.X + Size.X, endX);

                    if (endDraw > startDraw)
                    {
                        bool isSelected = _selectedKeyframes.Exists(sk => sk.Keyframe == tk);
                        Vector4 bgColor = isSelected
                            ? new Vector4(0.45f, 0.8f, 1.0f, 0.9f)
                            : new Vector4(0.2f, 0.45f, 0.65f, 0.85f);

                        renderer.DrawRect(new Vector2(startDraw, rowStart.Y + 4), new Vector2(endDraw - startDraw, TrackHeight - 8), bgColor, null);
                        renderer.DrawRectOutline(
                            new Vector2(startDraw, rowStart.Y + 4),
                            new Vector2(endDraw - startDraw, TrackHeight - 8),
                            isSelected ? Vector4.One : new Vector4(0.5f, 0.85f, 1.0f, 1.0f),
                            1f);

                        // Edge grips
                        float gripW = Math.Min(4f, (endDraw - startDraw) * 0.25f);
                        if (gripW > 1f)
                        {
                            Vector4 grip = isSelected ? new Vector4(1, 1, 1, 0.85f) : new Vector4(0.7f, 0.9f, 1f, 0.7f);
                            renderer.DrawRect(new Vector2(startDraw, rowStart.Y + 4), new Vector2(gripW, TrackHeight - 8), grip, null);
                            renderer.DrawRect(new Vector2(endDraw - gripW, rowStart.Y + 4), new Vector2(gripW, TrackHeight - 8), grip, null);
                        }

                        if (font != null && (endDraw - startDraw) > 36)
                        {
                            string label = $"×{tk.TimeFactor:0.##}";
                            font.DrawString(renderer, label,
                                new Vector2(startDraw + 6, rowStart.Y + TrackHeight * 0.5f - 6),
                                0.65f, Vector4.One);
                        }
                    }
                }
            }

            if (track is CineSkeletalAnimTrack skeletalTrack)
            {
                foreach (var kf in skeletalTrack.Keyframes)
                {
                    if (kf == null) continue;

                    float t = kf.Time;
                    float x = rowStart.X + HorizontalPadding + (t - TimeOffset) * ZoomScale;
                    float endX = x + kf.Duration * ZoomScale;

                    float startDraw = Math.Max(rowStart.X + HorizontalPadding, x);
                    float endDraw = Math.Min(rowStart.X + Size.X, endX);

                    if (endDraw > startDraw)
                    {
                        bool isSelected = _selectedKeyframes.Exists(sk => sk.Keyframe == kf);
                        Vector4 bgColor = isSelected
                            ? new Vector4(0.35f, 0.9f, 0.6f, 0.9f)
                            : new Vector4(0.15f, 0.5f, 0.35f, 0.85f);

                        renderer.DrawRect(new Vector2(startDraw, rowStart.Y + 4), new Vector2(endDraw - startDraw, TrackHeight - 8), bgColor, null);
                        renderer.DrawRectOutline(
                            new Vector2(startDraw, rowStart.Y + 4),
                            new Vector2(endDraw - startDraw, TrackHeight - 8),
                            isSelected ? Vector4.One : new Vector4(0.4f, 0.95f, 0.65f, 1.0f),
                            1f);

                        if (font != null && (endDraw - startDraw) > 40)
                        {
                            string mode = kf.PlaybackMode == AnimationPlaybackMode.Loop ? "Loop" : "Once";
                            string clip = string.IsNullOrWhiteSpace(kf.AnimationName)
                                ? System.IO.Path.GetFileNameWithoutExtension(kf.AnimationPath)
                                : kf.AnimationName;
                            if (string.IsNullOrWhiteSpace(clip)) clip = "Anim";
                            string label = $"{clip} [{mode}]";
                            font.DrawString(renderer, label,
                                new Vector2(startDraw + 4, rowStart.Y + TrackHeight * 0.5f - 6),
                                0.65f, Vector4.One);
                        }
                    }
                }
            }

            if (track is CineVideoTrack videoTrack)
            {
                float viewLeft = rowStart.X + HorizontalPadding;
                float viewRight = rowStart.X + Size.X;
                float blockTop = rowStart.Y + 4;
                float blockH = TrackHeight - 8;

                foreach (var kf in videoTrack.Keyframes)
                {
                    if (kf == null || string.IsNullOrWhiteSpace(kf.VideoPath)) continue;

                    float t = kf.Time;
                    float x = rowStart.X + HorizontalPadding + (t - TimeOffset) * ZoomScale;
                    float dur = Math.Max(0.01f, kf.Duration);
                    float endX = x + dur * ZoomScale;

                    float startDraw = Math.Max(viewLeft, x);
                    float endDraw = Math.Min(viewRight, endX);
                    if (endDraw <= startDraw) continue;

                    bool isSelected = _selectedKeyframes.Exists(sk => sk.Keyframe == kf);
                    Vector4 bgColor = isSelected
                        ? new Vector4(0.25f, 0.65f, 0.95f, 0.92f)
                        : new Vector4(0.1f, 0.35f, 0.55f, 0.88f);

                    renderer.DrawRect(new Vector2(startDraw, blockTop), new Vector2(endDraw - startDraw, blockH), bgColor, null);

                    // 1-second filmstrip: frame N at N seconds. Cells clip to the clip bounds
                    // and use UV subrects so partial cells never stretch.
                    int frameCount = Math.Max(1, (int)Math.Ceiling(dur - 1e-4f));
                    float secPx = ZoomScale;
                    for (int s = 0; s < frameCount; s++)
                    {
                        float cellX0 = x + s * secPx;
                        float cellX1 = x + (s + 1) * secPx;
                        // Never draw past the clip end (avoids a hard cut through a stretched cell).
                        float clippedX1 = Math.Min(cellX1, endX);
                        if (clippedX1 <= cellX0) continue;

                        float draw0 = Math.Max(viewLeft, cellX0);
                        float draw1 = Math.Min(viewRight, clippedX1);
                        if (draw1 <= draw0) continue;

                        // UV follows the visible fraction of the full 1s cell (not the clipped width alone).
                        float u0 = Math.Clamp((draw0 - cellX0) / secPx, 0f, 1f);
                        float u1 = Math.Clamp((draw1 - cellX0) / secPx, 0f, 1f);
                        if (u1 <= u0) continue;

                        var thumb = Virtual3D.Video.VideoFilmstripCache.GetFrame(kf.VideoPath, s);
                        if (thumb != null)
                        {
                            renderer.DrawRect(
                                new Vector2(draw0, blockTop),
                                new Vector2(draw1 - draw0, blockH),
                                Vector4.One,
                                thumb,
                                new Vector2(u0, 0f),
                                new Vector2(u1, 1f));
                        }
                        else
                        {
                            float shade = 0.15f + (s % 2) * 0.08f;
                            renderer.DrawRect(
                                new Vector2(draw0, blockTop),
                                new Vector2(draw1 - draw0, blockH),
                                new Vector4(shade, shade + 0.05f, shade + 0.12f, 0.9f),
                                null);
                        }

                        // Second separators (skip the clip start; never past clip end).
                        if (s > 0 && cellX0 > startDraw && cellX0 < endDraw)
                            renderer.DrawRect(new Vector2(cellX0, blockTop), new Vector2(1f, blockH),
                                new Vector4(0f, 0f, 0f, 0.35f), null);
                    }

                    // Top/bottom rails only — no vertical end caps (those looked like a hard "edge").
                    Vector4 rail = isSelected ? Vector4.One : new Vector4(0.4f, 0.8f, 1f, 0.85f);
                    float railW = endDraw - startDraw;
                    renderer.DrawRect(new Vector2(startDraw, blockTop), new Vector2(railW, 1f), rail, null);
                    renderer.DrawRect(new Vector2(startDraw, blockTop + blockH - 1f), new Vector2(railW, 1f), rail, null);

                    if (font != null && x + 40f > viewLeft && x < viewRight)
                    {
                        string fileName = System.IO.Path.GetFileName(kf.VideoPath);
                        float labelX = Math.Max(x + 4f, viewLeft + 4f);
                        if (endDraw - labelX > 40f)
                        {
                            font.DrawString(renderer, fileName,
                                new Vector2(labelX, rowStart.Y + 12), 0.6f,
                                new Vector4(1f, 1f, 1f, 0.95f));
                        }
                    }
                }
            }

            if (track is CineTextTrack textTrack)
            {
                float viewLeft = rowStart.X + HorizontalPadding;
                float viewRight = rowStart.X + Size.X;
                float blockTop = rowStart.Y + 4;
                float blockH = TrackHeight - 8;

                foreach (var kf in textTrack.Keyframes)
                {
                    if (kf == null) continue;

                    float t = kf.Time;
                    float x = rowStart.X + HorizontalPadding + (t - TimeOffset) * ZoomScale;
                    float dur = Math.Max(0.01f, kf.Duration);
                    float endX = x + dur * ZoomScale;

                    float startDraw = Math.Max(viewLeft, x);
                    float endDraw = Math.Min(viewRight, endX);
                    if (endDraw <= startDraw) continue;

                    bool isSelected = _selectedKeyframes.Exists(sk => sk.Keyframe == kf);
                    Vector4 bgColor = isSelected
                        ? new Vector4(0.95f, 0.85f, 0.35f, 0.95f)
                        : new Vector4(0.55f, 0.45f, 0.12f, 0.9f);

                    renderer.DrawRect(new Vector2(startDraw, blockTop), new Vector2(endDraw - startDraw, blockH), bgColor, null);

                    // Equal thirds: fade-in | stable | fade-out
                    float thirdPx = (endX - x) / 3f;
                    for (int i = 1; i <= 2; i++)
                    {
                        float mx = x + thirdPx * i;
                        if (mx > startDraw && mx < endDraw)
                            renderer.DrawRect(new Vector2(mx, blockTop), new Vector2(1f, blockH),
                                new Vector4(0f, 0f, 0f, 0.28f), null);
                    }

                    Vector4 rail = isSelected ? Vector4.One : new Vector4(1f, 0.92f, 0.55f, 0.9f);
                    float railW = endDraw - startDraw;
                    renderer.DrawRect(new Vector2(startDraw, blockTop), new Vector2(railW, 1f), rail, null);
                    renderer.DrawRect(new Vector2(startDraw, blockTop + blockH - 1f), new Vector2(railW, 1f), rail, null);

                    if (font != null && endDraw - startDraw > 28f)
                    {
                        string label = string.IsNullOrWhiteSpace(kf.Text) ? "Text" : kf.Text.Replace('\r', ' ').Replace('\n', ' ').Trim();
                        float labelX = Math.Max(x + 4f, viewLeft + 4f);
                        if (endDraw - labelX > 24f)
                        {
                            font.DrawString(renderer, label,
                                new Vector2(labelX, rowStart.Y + 12), 0.6f,
                                new Vector4(1f, 1f, 1f, 0.95f));
                        }
                    }
                }
            }

            if (track is CineCinematicTrack cinematicTrack)
            {
                float viewLeft = rowStart.X + HorizontalPadding;
                float viewRight = rowStart.X + Size.X;
                float blockTop = rowStart.Y + 4;
                float blockH = TrackHeight - 8;

                foreach (var kf in cinematicTrack.Keyframes)
                {
                    if (kf == null) continue;

                    float t = kf.Time;
                    float x = rowStart.X + HorizontalPadding + (t - TimeOffset) * ZoomScale;
                    float dur = Math.Max(0.01f, kf.Duration);
                    float endX = x + dur * ZoomScale;

                    float startDraw = Math.Max(viewLeft, x);
                    float endDraw = Math.Min(viewRight, endX);
                    if (endDraw <= startDraw) continue;

                    bool isSelected = _selectedKeyframes.Exists(sk => sk.Keyframe == kf);
                    Vector4 bgColor = isSelected
                        ? new Vector4(1.0f, 0.78f, 0.35f, 0.95f)
                        : new Vector4(0.65f, 0.4f, 0.12f, 0.9f);

                    renderer.DrawRect(new Vector2(startDraw, blockTop), new Vector2(endDraw - startDraw, blockH), bgColor, null);

                    Vector4 rail = isSelected ? Vector4.One : new Vector4(1f, 0.85f, 0.4f, 0.9f);
                    float railW = endDraw - startDraw;
                    renderer.DrawRect(new Vector2(startDraw, blockTop), new Vector2(railW, 1f), rail, null);
                    renderer.DrawRect(new Vector2(startDraw, blockTop + blockH - 1f), new Vector2(railW, 1f), rail, null);

                    if (font != null && endDraw - startDraw > 28f)
                    {
                        string label = string.IsNullOrWhiteSpace(kf.CinematicPath)
                            ? "Cinematic"
                            : Path.GetFileNameWithoutExtension(kf.CinematicPath);
                        float labelX = Math.Max(x + 4f, viewLeft + 4f);
                        if (endDraw - labelX > 24f)
                        {
                            font.DrawString(renderer, label,
                                new Vector2(labelX, rowStart.Y + 12), 0.6f,
                                new Vector4(1f, 1f, 1f, 0.95f));
                        }
                    }
                }
            }

            // Draw diamonds for all keyframes
            VisitKeyframes(track, (parentTrack, kf, t) => {
                // Deduplicate Play triggers and Narration segments
                if (parentTrack is CineAudioTrack)
                {
                    var valProp = GetKeyframeValueProperty(kf);
                    if (valProp != null && "Play".Equals(valProp.GetValue(kf))) return;
                }
                if (parentTrack is CineNarrationTrack) return;
                if (parentTrack is CineTimeTrack) return;
                if (parentTrack is CineSkeletalAnimTrack) return;
                if (parentTrack is CineVideoTrack) return;
                if (parentTrack is CineTextTrack) return;
                if (parentTrack is CineCinematicTrack) return;

                float x = rowStart.X + HorizontalPadding + (t - TimeOffset) * ZoomScale;
                if (x >= rowStart.X + HorizontalPadding && x <= rowStart.X + Size.X)
                {
                    Vector2 center = new Vector2(x, rowStart.Y + TrackHeight * 0.5f);
                    bool isSelected = _selectedKeyframes.Exists(sk => sk.Keyframe == kf);
                    float rot = MathHelper.DegreesToRadians(45);
                    Vector2 origin = new Vector2(0.5f, 0.5f);
                    var theme = GameUI.CurrentTheme;

                    Vector4 fill = isSelected ? Vector4.One : theme.TimelineKeyframeFillColor;
                    Vector4 outline = theme.TimelineKeyframeOutlineColor;
                    Vector2 diamond = new Vector2(10f, 10f);

                    // Fill first, then a stroked outline on the same diamond so all four
                    // edges get equal thickness (underlay diamonds looked top-heavy).
                    renderer.DrawRectRotated(center, diamond, fill, rot, origin, null);
                    renderer.DrawRectOutlineRotated(center, diamond, outline, rot, origin, 1.75f);
                    if (isSelected)
                        renderer.DrawRectOutlineRotated(center, new Vector2(12f, 12f), outline, rot, origin, 1.25f);
                }
            });
        }

        private bool IsTrackLocked(CineTrackBase? track)
        {
            if (track == null) return false;
            if (track.IsLocked) return true;
            if (Cinematic == null) return false;

            // Child / composite sub-tracks inherit the parent row lock.
            foreach (var root in Cinematic.Tracks)
            {
                if (root.IsLocked && IsTrackOrChild(root, track))
                    return true;
            }
            return false;
        }

        private float SnapTime(float time, HashSet<object> movingKeyframes)
        {
            if (Cinematic == null) return Math.Max(0f, time);
            bool shift =
                Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftShift) ||
                Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightShift);
            if (!SnapEnabled || shift)
                return Math.Max(0f, time);

            float threshold = SnapPixelThreshold / Math.Max(1f, ZoomScale);
            float best = time;
            float bestDist = threshold;

            void Consider(float candidate)
            {
                float d = Math.Abs(candidate - time);
                if (d <= bestDist)
                {
                    bestDist = d;
                    best = candidate;
                }
            }

            Consider(0f);
            if (Cinematic.Markers != null)
            {
                foreach (var m in Cinematic.Markers)
                    Consider(m.Time);
            }

            foreach (var track in Cinematic.Tracks)
            {
                track.VisitKeyframes((_, kf, t) =>
                {
                    if (movingKeyframes.Contains(kf)) return;
                    Consider(t);
                });
            }

            return Math.Max(0f, best);
        }

        private CineMarker? HitTestMarker(Vector2 localMousePos)
        {
            if (Cinematic?.Markers == null || !IsPointerOnTimeRuler(localMousePos))
                return null;

            float bestDist = 10f;
            CineMarker? best = null;
            foreach (var marker in Cinematic.Markers)
            {
                float x = HorizontalPadding + (marker.Time - TimeOffset) * ZoomScale;
                float d = Math.Abs(localMousePos.X - x);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = marker;
                }
            }
            return best;
        }

        private void SelectMarker(CineMarker? marker)
        {
            _selectedMarker = marker;
            if (marker == null) return;
            EditorGlobals.SelectedNode = null;
            EditorGlobals.SelectedObject = null;
            EditorGlobals.PropertyTarget = marker;
            EditorGlobals.PropertyTargetPinned = true;
        }

        private void AddMarkerAt(float time)
        {
            if (Cinematic == null) return;
            time = Math.Max(0f, time);
            int n = Cinematic.Markers.Count + 1;
            var marker = new CineMarker
            {
                Time = time,
                Name = Loc.Tf("Marker {0}", n)
            };
            Cinematic.Markers.Add(marker);
            SelectMarker(marker);
        }

        private void CopySelectedKeyframes()
        {
            if (_selectedKeyframes.Count == 0) return;
            var items = new List<(CineTrackBase, object)>();
            foreach (var sk in _selectedKeyframes)
            {
                if (IsTrackLocked(sk.Track)) continue;
                items.Add((sk.Track, sk.Keyframe));
            }
            CineKeyframeClipboard.Set(items);
        }

        private void PasteKeyframesAtPlayhead()
        {
            if (Cinematic == null || !CineKeyframeClipboard.HasEntries) return;

            float pasteTime = Cinematic.CurrentTime;
            var toAdd = new List<AddKeyframesCommand.KeyframeData>();
            var newSelection = new List<SelectedKeyframe>();

            foreach (var entry in CineKeyframeClipboard.Entries)
            {
                var track = ResolvePasteTrack(entry);
                if (track == null || IsTrackLocked(track)) continue;

                var clone = CineKeyframeClipboard.CloneKeyframe(entry.ClonedKeyframe);
                if (clone == null) continue;
                CineKeyframeClipboard.SetTime(clone, pasteTime + entry.RelativeTime);
                toAdd.Add(new AddKeyframesCommand.KeyframeData(track, clone));
                newSelection.Add(new SelectedKeyframe { Track = track, Keyframe = clone, InitialTime = pasteTime + entry.RelativeTime });
            }

            if (toAdd.Count == 0) return;
            HistoryManager.Push(new AddKeyframesCommand(toAdd));
            _selectedKeyframes.Clear();
            _selectedKeyframes.AddRange(newSelection);
            RequestRebuild();
        }

        private void DuplicateSelectedKeyframes()
        {
            if (Cinematic == null || _selectedKeyframes.Count == 0) return;

            float offset = Math.Max(0.05f, 8f / ZoomScale);
            var toAdd = new List<AddKeyframesCommand.KeyframeData>();
            var newSelection = new List<SelectedKeyframe>();

            foreach (var sk in _selectedKeyframes)
            {
                if (IsTrackLocked(sk.Track)) continue;
                var clone = CineKeyframeClipboard.CloneKeyframe(sk.Keyframe);
                if (clone == null) continue;
                float t = CineKeyframeClipboard.GetTime(sk.Keyframe) + offset;
                CineKeyframeClipboard.SetTime(clone, t);
                toAdd.Add(new AddKeyframesCommand.KeyframeData(sk.Track, clone));
                newSelection.Add(new SelectedKeyframe { Track = sk.Track, Keyframe = clone, InitialTime = t });
            }

            if (toAdd.Count == 0) return;
            HistoryManager.Push(new AddKeyframesCommand(toAdd));
            _selectedKeyframes.Clear();
            _selectedKeyframes.AddRange(newSelection);
            RequestRebuild();
        }

        private CineTrackBase? ResolvePasteTrack(CineKeyframeClipboard.Entry entry)
        {
            if (Cinematic == null) return null;
            if (Cinematic.Tracks.Contains(entry.SourceTrack))
                return entry.SourceTrack;

            foreach (var track in Cinematic.Tracks)
            {
                if (track.GetType() == entry.SourceTrackType && track.Name == entry.SourceTrackName)
                    return track;
            }

            foreach (var track in Cinematic.Tracks)
            {
                if (track.GetType() == entry.SourceTrackType)
                    return track;
            }

            return null;
        }

        private SelectedKeyframe? HitTestKeyframe(Vector2 localMousePos)
        {
            if (Cinematic == null) return null;
            float currentY = TimeGuideHeight;

            foreach (var lane in Cinematic.BuildEditorLanes())
            {
                if (lane.IsFolderHeader || lane.Track == null)
                {
                    currentY += lane.Height;
                    continue;
                }

                var track = lane.Track;
                if (localMousePos.Y >= currentY && localMousePos.Y <= currentY + lane.Height)
                {
                    SelectedKeyframe? bestHit = null;

                    track.VisitKeyframes((parentTrack, kf, t) => {
                        float x = HorizontalPadding + (t - TimeOffset) * ZoomScale;
                        
                        // Audio block hit test
                        if (track is CineAudioTrack audioTrack)
                        {
                            var valProp = GetKeyframeValueProperty(kf);
                            if (valProp != null && "Play".Equals(valProp.GetValue(kf))) 
                            {
                                float dur = audioTrack.AudioDuration;
                                float endX = x + dur * ZoomScale;
                                 if (localMousePos.X >= x && localMousePos.X <= endX)
                                {
                                    bestHit = new SelectedKeyframe { Track = track, Keyframe = kf };
                                }
                            }
                        }

                        // Narration block hit test
                        if (track is CineNarrationTrack nt)
                        {
                            var valProp = GetKeyframeValueProperty(kf);
                            if (valProp != null)
                            {
                                string val = valProp.GetValue(kf) as string ?? "";
                                float dur = nt.GetConversationDuration(val);
                                float endX = x + dur * ZoomScale;
                                if (localMousePos.X >= x && localMousePos.X <= endX)
                                {
                                    bestHit = new SelectedKeyframe { Track = track, Keyframe = kf };
                                }
                            }
                        }

                        // Time-scale duration block hit test
                        if (track is CineTimeTrack && kf is CineTimeKeyframe timeKf)
                        {
                            float endX = x + timeKf.Duration * ZoomScale;
                            if (localMousePos.X >= x && localMousePos.X <= endX)
                            {
                                bestHit = new SelectedKeyframe { Track = track, Keyframe = timeKf };
                            }
                        }

                        // Skeletal anim duration block hit test
                        if (track is CineSkeletalAnimTrack && kf is CineSkeletalAnimKeyframe skelKf)
                        {
                            float endX = x + skelKf.Duration * ZoomScale;
                            if (localMousePos.X >= x && localMousePos.X <= endX)
                            {
                                bestHit = new SelectedKeyframe { Track = track, Keyframe = skelKf };
                            }
                        }

                        // Video clip block hit test
                        if (track is CineVideoTrack && kf is CineVideoKeyframe videoKf)
                        {
                            float endX = x + videoKf.Duration * ZoomScale;
                            if (localMousePos.X >= x && localMousePos.X <= endX)
                            {
                                bestHit = new SelectedKeyframe { Track = track, Keyframe = videoKf };
                            }
                        }

                        // Text credits block hit test
                        if (track is CineTextTrack && kf is CineTextKeyframe textKf)
                        {
                            float endX = x + textKf.Duration * ZoomScale;
                            if (localMousePos.X >= x && localMousePos.X <= endX)
                            {
                                bestHit = new SelectedKeyframe { Track = track, Keyframe = textKf };
                            }
                        }

                        if (track is CineCinematicTrack && kf is CineCinematicKeyframe cineKf)
                        {
                            float endX = x + cineKf.Duration * ZoomScale;
                            if (localMousePos.X >= x && localMousePos.X <= endX)
                            {
                                bestHit = new SelectedKeyframe { Track = track, Keyframe = cineKf };
                            }
                        }

                        // Diamond hit test
                        if (Math.Abs(localMousePos.X - x) < 12) // Slightly larger tolerance
                        {
                            bestHit = new SelectedKeyframe { Track = parentTrack ?? track, Keyframe = kf };
                        }
                    });

                    if (bestHit != null) return bestHit;
                }
                currentY += lane.Height;
            }
            return null;
        }

        /// <summary>Resolves which track row (not folder header) contains <paramref name="localY"/>.</summary>
        private CineTrackBase? TrackAtLocalY(float localY)
        {
            if (Cinematic == null) return null;
            float currentY = TimeGuideHeight;
            foreach (var lane in Cinematic.BuildEditorLanes())
            {
                if (localY >= currentY && localY < currentY + lane.Height)
                    return lane.IsFolderHeader ? null : lane.Track;
                currentY += lane.Height;
            }
            return null;
        }

        private void UpdateRectSelection()
        {
            if (Cinematic == null || !_selectionRectStart.HasValue) return;
            
            Vector2 min = new Vector2(Math.Min(_selectionRectStart.Value.X, _selectionRectEnd.X), Math.Min(_selectionRectStart.Value.Y, _selectionRectEnd.Y));
            Vector2 max = new Vector2(Math.Max(_selectionRectStart.Value.X, _selectionRectEnd.X), Math.Max(_selectionRectStart.Value.Y, _selectionRectEnd.Y));

            // Rebuild each frame: base selection (at marquee start) ∪ current rect hits.
            // Shrinking the rect must drop keyframes that leave the marquee.
            var rectHits = new List<SelectedKeyframe>();

            float currentY = TimeGuideHeight;
            foreach (var lane in Cinematic.BuildEditorLanes())
            {
                if (lane.IsFolderHeader || lane.Track == null)
                {
                    currentY += lane.Height;
                    continue;
                }

                var track = lane.Track;
                if (currentY + lane.Height < min.Y || currentY > max.Y) 
                {
                    currentY += lane.Height;
                    continue;
                }

                VisitKeyframes(track, (parentTrack, kf, t) => {
                    float x = HorizontalPadding + (t - TimeOffset) * ZoomScale;
                    bool hit = (x >= min.X && x <= max.X);
                    
                    if (!hit && parentTrack is CineAudioTrack audioTrack)
                    {
                        var valProp = GetKeyframeValueProperty(kf);
                        if (valProp != null && (string)valProp.GetValue(kf) == "Play")
                        {
                            float dur = audioTrack.AudioDuration;
                            float endX = x + dur * ZoomScale;
                            if (!(x > max.X || endX < min.X)) hit = true;
                        }
                    }

                    if (!hit && kf is CineTimeKeyframe timeKf)
                    {
                        float endX = x + timeKf.Duration * ZoomScale;
                        if (!(x > max.X || endX < min.X)) hit = true;
                    }

                    if (!hit && kf is CineSkeletalAnimKeyframe skelKf)
                    {
                        float endX = x + skelKf.Duration * ZoomScale;
                        if (!(x > max.X || endX < min.X)) hit = true;
                    }

                    if (!hit && kf is CineVideoKeyframe videoKf)
                    {
                        float endX = x + videoKf.Duration * ZoomScale;
                        if (!(x > max.X || endX < min.X)) hit = true;
                    }

                    if (!hit && kf is CineTextKeyframe textKf)
                    {
                        float endX = x + textKf.Duration * ZoomScale;
                        if (!(x > max.X || endX < min.X)) hit = true;
                    }

                    if (!hit && kf is CineCinematicKeyframe cineKf)
                    {
                        float endX = x + cineKf.Duration * ZoomScale;
                        if (!(x > max.X || endX < min.X)) hit = true;
                    }

                    if (hit)
                        rectHits.Add(new SelectedKeyframe { Track = parentTrack, Keyframe = kf });
                });
                currentY += lane.Height;
            }

            _selectedKeyframes.Clear();
            foreach (var sk in _marqueeBaseSelection)
            {
                if (!_selectedKeyframes.Exists(x => x.Keyframe == sk.Keyframe))
                    _selectedKeyframes.Add(sk);
            }
            foreach (var sk in rectHits)
            {
                if (!_selectedKeyframes.Exists(x => x.Keyframe == sk.Keyframe))
                    _selectedKeyframes.Add(sk);
            }
        }


        public override void OnMouseDown(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton button)
        {
            Vector2 localMousePos = LocalMouseHit;
            
            if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left)
            {
                if (IsPointerOnTimeRuler(localMousePos))
                {
                    if (HitPlayRangeGrip(localMousePos, out bool hitIn))
                    {
                        _isDraggingPlayRangeIn = hitIn;
                        _isDraggingPlayRangeOut = !hitIn;
                        Focus();
                        GameUI.MouseLockedControl = this;
                        return;
                    }

                    var markerHit = HitTestMarker(localMousePos);
                    if (markerHit != null)
                    {
                        SelectMarker(markerHit);
                        BeginSeekAt(localMousePos);
                        return;
                    }
                    _selectedMarker = null;
                    BeginSeekAt(localMousePos);
                    return;
                }

                // Hit test keyframes
                var hit = HitTestKeyframe(localMousePos);
                if (hit != null)
                {
                    if (IsTrackLocked(hit.Track))
                    {
                        // Allow select + inspect, but not drag/resize on locked tracks.
                        _selectedKeyframes.Clear();
                        _selectedKeyframes.Add(hit);
                        if (hit.Keyframe is GameObject lockedKf)
                        {
                            EditorGlobals.SelectedNode = null;
                            EditorGlobals.SelectedObject = lockedKf;
                            EditorGlobals.PropertyTarget = lockedKf;
                            EditorGlobals.PropertyTargetPinned = true;
                        }
                        return;
                    }

                    // Time-event / skeletal edge resize (left/right grips) before body drag.
                    if (hit.Keyframe is CineTimeKeyframe timeKf && TryBeginDurationResize(localMousePos, hit.Track, timeKf.Time, timeKf.Duration, timeKf))
                    {
                        _selectedKeyframes.Clear();
                        _selectedKeyframes.Add(hit);
                        EditorGlobals.SelectedNode = null;
                        EditorGlobals.SelectedObject = timeKf;
                        EditorGlobals.PropertyTarget = timeKf;
                        EditorGlobals.PropertyTargetPinned = true;
                        OnKeyframeSelected?.Invoke(timeKf);
                        return;
                    }
                    if (hit.Keyframe is CineSkeletalAnimKeyframe skelKf && TryBeginDurationResize(localMousePos, hit.Track, skelKf.Time, skelKf.Duration, skelKf))
                    {
                        _selectedKeyframes.Clear();
                        _selectedKeyframes.Add(hit);
                        EditorGlobals.SelectedNode = null;
                        EditorGlobals.SelectedObject = skelKf;
                        EditorGlobals.PropertyTarget = skelKf;
                        EditorGlobals.PropertyTargetPinned = true;
                        OnKeyframeSelected?.Invoke(skelKf);
                        return;
                    }
                    if (hit.Keyframe is CineTextKeyframe textKf && TryBeginDurationResize(localMousePos, hit.Track, textKf.Time, textKf.Duration, textKf))
                    {
                        _selectedKeyframes.Clear();
                        _selectedKeyframes.Add(hit);
                        EditorGlobals.SelectedNode = null;
                        EditorGlobals.SelectedObject = textKf;
                        EditorGlobals.PropertyTarget = textKf;
                        EditorGlobals.PropertyTargetPinned = true;
                        OnKeyframeSelected?.Invoke(textKf);
                        return;
                    }

                    // Record drag start for all selected ones
                    _isDraggingKeyframes = true;
                    _dragMouseStart = localMousePos;

                    bool isAlreadySelected = _selectedKeyframes.Exists(sk => sk.Keyframe == hit.Keyframe);
                    if (!isAlreadySelected)
                    {
                        if (!Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftControl) &&
                            !Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightControl))
                        {
                            _selectedKeyframes.Clear();
                        }
                        _selectedKeyframes.Add(hit);
                    }

                    // Audio Play blocks select the trigger keyframe (Volume + Stop At End Of Cine).
                    if (hit.Track is CineAudioTrack audioTrack && hit.Keyframe is GameObject audioKf)
                    {
                        if (audioKf is CineAudioTriggerKeyframe triggerKf)
                            triggerKf.OwnerTrack = audioTrack;

                        EditorGlobals.SelectedNode = null;
                        EditorGlobals.SelectedObject = audioKf;
                        EditorGlobals.PropertyTarget = audioKf;
                        EditorGlobals.PropertyTargetPinned = true;
                        OnKeyframeSelected?.Invoke(audioKf);
                    }
                    else if (hit.Keyframe is GameObject kfGo)
                    {
                        EditorGlobals.SelectedNode = null;
                        EditorGlobals.SelectedObject = kfGo;
                        EditorGlobals.PropertyTarget = kfGo;
                        EditorGlobals.PropertyTargetPinned = true;
                        OnKeyframeSelected?.Invoke(hit.Keyframe);
                    }
                    else
                    {
                        OnKeyframeSelected?.Invoke(hit.Keyframe);
                    }

                    // Store initial times for dragging
                    foreach (var sk in _selectedKeyframes)
                    {
                        // Use reflection to get initial time since we don't have a shared non-generic interface for time
                        var prop = GetKeyframeTimeProperty(sk.Keyframe);
                        if (prop != null) sk.InitialTime = (float)prop.GetValue(sk.Keyframe);
                    }
                }
                else
                {
                    // Empty track / timeline space: seek playhead (same as ruler).
                    // Ctrl+drag still opens a marquee selection for multi-pick.
                    bool ctrlHeld =
                        Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftControl) ||
                        Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightControl);

                    if (ctrlHeld)
                    {
                        // Snapshot current selection so shrinking the marquee can drop
                        // rect-only hits while keeping prior Ctrl-additive picks.
                        _marqueeBaseSelection.Clear();
                        foreach (var sk in _selectedKeyframes)
                            _marqueeBaseSelection.Add(sk);
                        _selectionRectStart = localMousePos;
                        _selectionRectEnd = localMousePos;
                        _isSelectingRect = true;
                    }
                    else
                    {
                        _selectedKeyframes.Clear();
                        BeginSeekAt(localMousePos);
                        return;
                    }
                }
            }
            else if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Middle)
            {
                _isPanning = true;
                _lastMousePos = localMousePos;
                base.OnMouseDown(button);
            }
            else if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Right)
            {
                ShowContextMenu(localMousePos);
                base.OnMouseDown(button);
            }
            // base.OnMouseDown(button); // We skip the base call for Left/Middle if we want to avoid UI Drag conflict!
            // Wait, we only skip for Left if we hit a keyframe.
            // Actually, for safety, let's only call base if we haven't started a custom drag.
            if (!_isDraggingKeyframes && !_isResizingKeyframe && !_isSelectingRect && !_isSeeking)
            {
                base.OnMouseDown(button);
            }
        }

        private bool TryBeginDurationResize(Vector2 localMousePos, CineTrackBase track, float time, float duration, object keyframe)
        {
            float x = HorizontalPadding + (time - TimeOffset) * ZoomScale;
            float endX = x + duration * ZoomScale;
            float edge = KeyframeEdgeHitPx;

            if (localMousePos.X >= x && localMousePos.X <= x + edge)
            {
                _isResizingKeyframe = true;
                _resizeFromLeft = true;
                _resizeKeyframe = keyframe;
                _resizeTrack = track;
                _resizeInitialTime = time;
                _resizeInitialDuration = duration;
                _resizeInitialEnd = time + duration;
                _dragMouseStart = localMousePos;
                return true;
            }

            if (localMousePos.X >= endX - edge && localMousePos.X <= endX)
            {
                _isResizingKeyframe = true;
                _resizeFromLeft = false;
                _resizeKeyframe = keyframe;
                _resizeTrack = track;
                _resizeInitialTime = time;
                _resizeInitialDuration = duration;
                _resizeInitialEnd = time + duration;
                _dragMouseStart = localMousePos;
                return true;
            }

            return false;
        }

        private void ApplyResizeToKeyframe(float newTime, float newDuration)
        {
            if (_resizeKeyframe is CineTimeKeyframe timeKf)
            {
                timeKf.Time = newTime;
                timeKf.Duration = newDuration;
            }
            else if (_resizeKeyframe is CineSkeletalAnimKeyframe skelKf)
            {
                skelKf.Time = newTime;
                skelKf.Duration = newDuration;
            }
            else if (_resizeKeyframe is CineTextKeyframe textKf)
            {
                if (_resizeTrack is CineTextTrack textTrack)
                    textTrack.ClampResize(textKf, ref newTime, ref newDuration, _resizeFromLeft, _resizeInitialTime, _resizeInitialEnd);
                textKf.Time = newTime;
                textKf.Duration = newDuration;
            }
        }

        private void ShowContextMenu(Vector2 localMousePos)
        {
            if (Cinematic == null) return;

            if (_contextMenu == null) _contextMenu = new IVerticalMenu();
            _contextMenu.ClearChildren();

            float timeAtMouse = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;

            if (IsPointerOnTimeRuler(localMousePos))
            {
                var markerHit = HitTestMarker(localMousePos);
                if (markerHit != null)
                {
                    SelectMarker(markerHit);
                    _contextMenu.AddItem(new IMenuItem(Loc.T("Delete Marker"), () =>
                    {
                        Cinematic.Markers.Remove(markerHit);
                        if (_selectedMarker == markerHit) _selectedMarker = null;
                        GameUI.ActiveContextMenu = null;
                    }));
                }
                else
                {
                    _contextMenu.AddItem(new IMenuItem(Loc.T("Add Marker"), () =>
                    {
                        AddMarkerAt(timeAtMouse);
                        GameUI.ActiveContextMenu = null;
                    }));
                }

                _contextMenu.AddItem(new IMenuItem(Loc.T("Set In Here"), () =>
                {
                    Cinematic.PlayRangeIn = Math.Max(0f, timeAtMouse);
                    if (Cinematic.PlayRangeOut <= Cinematic.PlayRangeIn)
                        Cinematic.PlayRangeOut = Cinematic.PlayRangeIn + 1f;
                    Cinematic.UsePlayRange = true;
                    Cinematic.EnsurePlayheadInPlayRange();
                    GameUI.ActiveContextMenu = null;
                }));
                _contextMenu.AddItem(new IMenuItem(Loc.T("Set Out Here"), () =>
                {
                    Cinematic.PlayRangeOut = Math.Max(0.05f, timeAtMouse);
                    if (Cinematic.PlayRangeOut <= Cinematic.PlayRangeIn)
                        Cinematic.PlayRangeIn = Math.Max(0f, Cinematic.PlayRangeOut - 1f);
                    Cinematic.UsePlayRange = true;
                    Cinematic.EnsurePlayheadInPlayRange();
                    GameUI.ActiveContextMenu = null;
                }));
                _contextMenu.AddItem(new IMenuItem(
                    Cinematic.UsePlayRange ? Loc.T("Clear Play Range") : Loc.T("Enable Play Range"),
                    () =>
                    {
                        Cinematic.UsePlayRange = !Cinematic.UsePlayRange;
                        if (Cinematic.UsePlayRange && Cinematic.PlayRangeOut <= Cinematic.PlayRangeIn)
                        {
                            Cinematic.PlayRangeIn = 0f;
                            Cinematic.PlayRangeOut = Cinematic.GetEffectiveDuration();
                        }
                        Cinematic.EnsurePlayheadInPlayRange();
                        GameUI.ActiveContextMenu = null;
                    }));
                _contextMenu.AddItem(new IMenuItem(
                    Cinematic.LoopPlayRange ? Loc.T("Loop Range: On") : Loc.T("Loop Range: Off"),
                    () =>
                    {
                        Cinematic.LoopPlayRange = !Cinematic.LoopPlayRange;
                        GameUI.ActiveContextMenu = null;
                    }));

                if (OwnerUI != null)
                {
                    if (!OwnerUI.Overlays.Contains(_contextMenu) && !OwnerUI.Roots.Contains(_contextMenu))
                        OwnerUI.AddOverlay(_contextMenu);
                }
                _contextMenu.Open(localMousePos + GetAbsolutePosition());
                _contextMenu.Focus();
                return;
            }
            
            float localY = localMousePos.Y;
            var track = TrackAtLocalY(localY);

            if (track != null)
            {
                bool locked = IsTrackLocked(track);

                // 1. Identify if we are clicking ON a keyframe (even in sub-tracks)
                var hit = HitTestKeyframe(localMousePos);
                if (hit != null)
                {
                    bool isSelected = _selectedKeyframes.Exists(sk => sk.Keyframe == hit.Keyframe);
                    if (!locked)
                    {
                        string menuText = isSelected && _selectedKeyframes.Count > 1
                            ? Loc.T("Delete Keyframes")
                            : Loc.T("Delete Keyframe");

                        _contextMenu.AddItem(new IMenuItem(menuText, () => {
                            var list = new List<DeleteKeyframesCommand.KeyframeData>();
                            
                            if (isSelected)
                            {
                                foreach (var sk in _selectedKeyframes)
                                {
                                    if (IsTrackLocked(sk.Track)) continue;
                                    list.Add(new DeleteKeyframesCommand.KeyframeData(sk.Track, sk.Keyframe));
                                }
                            }
                            else
                            {
                                list.Add(new DeleteKeyframesCommand.KeyframeData(hit.Track, hit.Keyframe));
                            }

                            if (list.Count > 0)
                                HistoryManager.Push(new DeleteKeyframesCommand(list));
                            GameUI.ActiveContextMenu = null;
                            
                            if (isSelected) _selectedKeyframes.Clear();
                        }));

                        _contextMenu.AddItem(new IMenuItem(Loc.T("Copy Keyframes"), () =>
                        {
                            if (!isSelected)
                            {
                                _selectedKeyframes.Clear();
                                _selectedKeyframes.Add(hit);
                            }
                            CopySelectedKeyframes();
                            GameUI.ActiveContextMenu = null;
                        }));

                        _contextMenu.AddItem(new IMenuItem(Loc.T("Duplicate Keyframes"), () =>
                        {
                            if (!isSelected)
                            {
                                _selectedKeyframes.Clear();
                                _selectedKeyframes.Add(hit);
                            }
                            DuplicateSelectedKeyframes();
                            GameUI.ActiveContextMenu = null;
                        }));
                    }
                }

                if (CineKeyframeClipboard.HasEntries && !locked)
                {
                    _contextMenu.AddItem(new IMenuItem(Loc.T("Paste Keyframes"), () =>
                    {
                        PasteKeyframesAtPlayhead();
                        GameUI.ActiveContextMenu = null;
                    }));
                }

                if (!locked)
                {
                    _contextMenu.AddItem(new IMenuItem(Loc.T("Create KeyFrame"), () => {
                        OnRecordRequest?.Invoke(track, timeAtMouse);
                        GameUI.ActiveContextMenu = null;
                    }));
                }

                if (!locked && track is CineParticleTrack particleTrack)
                {
                    _contextMenu.AddItem(new IMenuItem(Loc.T("Begin FX"), () => {
                        particleTrack.AddBeginTrigger(Math.Max(0f, timeAtMouse));
                        RequestRebuild();
                        GameUI.ActiveContextMenu = null;
                    }));
                    _contextMenu.AddItem(new IMenuItem(Loc.T("Stop FX"), () => {
                        particleTrack.AddStopTrigger(Math.Max(0f, timeAtMouse));
                        RequestRebuild();
                        GameUI.ActiveContextMenu = null;
                    }));
                    _contextMenu.AddItem(new IMenuItem(Loc.T("Record Param Pose"), () => {
                        particleTrack.RecordParamKeyframes(Math.Max(0f, timeAtMouse), 3.0f / ZoomScale);
                        RequestRebuild();
                        GameUI.ActiveContextMenu = null;
                    }));
                }

                if (!locked && track is CineSpriteTrack)
                {
                    _contextMenu.AddItem(new IMenuItem(Loc.T("Create Anim Keyframe"), () => {
                        OnAnimRecordRequest?.Invoke(track, timeAtMouse);
                        GameUI.ActiveContextMenu = null;
                    }));
                }
                
                if (!locked && track is CineScriptTrack scriptTrack)
                {
                    _contextMenu.AddItem(new IMenuItem(Loc.T("Create Method Call"), () => {
                        OnScriptRecordRequest?.Invoke(scriptTrack, timeAtMouse);
                        GameUI.ActiveContextMenu = null;
                    }));
                }

                if (OwnerUI != null)
                {
                    if (!OwnerUI.Overlays.Contains(_contextMenu) && !OwnerUI.Roots.Contains(_contextMenu))
                        OwnerUI.AddOverlay(_contextMenu);
                }
                _contextMenu.Open(localMousePos + GetAbsolutePosition()); // Context menu still opens in screen space
                _contextMenu.Focus();
            }
        }

        public override void OnMouseMove(Vector2 _)
        {
            Vector2 localMousePos = LocalMouseHit;
            
            if (_isSeeking)
            {
                if (!Virtual3D.Input.GameInput.IsButtonDown((int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left))
                {
                    EndSeek();
                }
                else
                {
                    SeekAtMouse(localMousePos.X);
                }
            }
            else if (_isDraggingPlayRangeIn || _isDraggingPlayRangeOut)
            {
                if (!Virtual3D.Input.GameInput.IsButtonDown((int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left))
                {
                    _isDraggingPlayRangeIn = false;
                    _isDraggingPlayRangeOut = false;
                    if (GameUI.MouseLockedControl == this)
                        GameUI.MouseLockedControl = null;
                }
                else if (Cinematic != null)
                {
                    float t = Math.Max(0f, TimeOffset + (localMousePos.X - HorizontalPadding) / ZoomScale);
                    t = SnapTime(t, new HashSet<object>());
                    if (_isDraggingPlayRangeIn)
                    {
                        Cinematic.PlayRangeIn = Math.Min(t, Cinematic.GetResolvedPlayRangeOut() - 0.05f);
                        Cinematic.UsePlayRange = true;
                    }
                    else
                    {
                        Cinematic.PlayRangeOut = Math.Max(t, Cinematic.GetResolvedPlayRangeIn() + 0.05f);
                        Cinematic.UsePlayRange = true;
                    }
                    // Keep the main playhead inside the edited window (don't end playback / jump to 0).
                    Cinematic.EnsurePlayheadInPlayRange();
                }
            }
            else if (_isPanning)
            {
                if (!Virtual3D.Input.GameInput.IsButtonDown((int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Middle))
                {
                    _isPanning = false;
                }
                else
                {
                    float deltaX = localMousePos.X - _lastMousePos.X;
                    TimeOffset -= deltaX / ZoomScale;
                    if (TimeOffset < 0) TimeOffset = 0;
                    _lastMousePos = localMousePos;
                }
            }
            else if (_isResizingKeyframe)
            {
                if (!Virtual3D.Input.GameInput.IsButtonDown((int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left))
                {
                    FinishTimeResize();
                }
                else if (_resizeKeyframe != null)
                {
                    float deltaSeconds = (localMousePos.X - _dragMouseStart.X) / ZoomScale;
                    if (_resizeFromLeft)
                    {
                        float newTime = Math.Max(0f, _resizeInitialTime + deltaSeconds);
                        float newDuration = _resizeInitialEnd - newTime;
                        if (newDuration < 0.01f)
                        {
                            newDuration = 0.01f;
                            newTime = _resizeInitialEnd - newDuration;
                            if (newTime < 0f)
                            {
                                newTime = 0f;
                                newDuration = Math.Max(0.01f, _resizeInitialEnd);
                            }
                        }
                        ApplyResizeToKeyframe(newTime, newDuration);
                    }
                    else
                    {
                        ApplyResizeToKeyframe(_resizeInitialTime, Math.Max(0.01f, _resizeInitialDuration + deltaSeconds));
                    }
                }
            }
            else if (_isDraggingKeyframes)
            {
                if (!Virtual3D.Input.GameInput.IsButtonDown((int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left))
                {
                    _isDraggingKeyframes = false;
                    FinishKeyframeDrag();
                }
                else
                {
                    float deltaSeconds = (localMousePos.X - _dragMouseStart.X) / ZoomScale;
                    var moving = new HashSet<object>();
                    foreach (var sk in _selectedKeyframes)
                        moving.Add(sk.Keyframe);

                    float proposedPrimary = _selectedKeyframes.Count > 0
                        ? _selectedKeyframes[0].InitialTime + deltaSeconds
                        : deltaSeconds;
                    float snappedPrimary = SnapTime(proposedPrimary, moving);
                    float snappedDelta = snappedPrimary - (_selectedKeyframes.Count > 0 ? _selectedKeyframes[0].InitialTime : 0f);

                    foreach (var sk in _selectedKeyframes)
                    {
                        if (IsTrackLocked(sk.Track)) continue;
                        float newTime = Math.Max(0, sk.InitialTime + snappedDelta);
                        if (sk.Keyframe is CineVideoKeyframe videoKf && sk.Track is CineVideoTrack videoTrack)
                            newTime = videoTrack.ClampKeyframeTime(videoKf, newTime, sk.InitialTime);
                        if (sk.Keyframe is CineTextKeyframe textKf && sk.Track is CineTextTrack textTrack)
                            newTime = textTrack.ClampKeyframeTime(textKf, newTime, sk.InitialTime);
                        if (sk.Keyframe is CineCinematicKeyframe cineKf && sk.Track is CineCinematicTrack cinematicTrack)
                            newTime = cinematicTrack.ClampKeyframeTime(cineKf, newTime, sk.InitialTime);
                        var prop = GetKeyframeTimeProperty(sk.Keyframe);
                        if (prop != null) prop.SetValue(sk.Keyframe, newTime);
                    }
                }
            }
            else if (_isSelectingRect)
            {
                if (!Virtual3D.Input.GameInput.IsButtonDown((int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left))
                {
                    _isSelectingRect = false;
                }
                else
                {
                    _selectionRectEnd = localMousePos;
                    UpdateRectSelection();
                }
            }
            base.OnMouseMove(localMousePos);
        }

        private bool IsTrackOrChild(CineTrackBase root, CineTrackBase target)
        {
            if (root == target) return true;
            if (root is CineAudioTrack audioTrack)
            {
                if (audioTrack.VolumeTrack == target || audioTrack.TriggerTrack == target) return true;
            }
            if (root is CineParticleTrack particleTrack && particleTrack.IsChildTrack(target))
                return true;
            return false;
        }

        public override void OnMouseUp(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton button)
        {
            if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left)
            {
                if (_isResizingKeyframe)
                {
                    FinishTimeResize();
                }
                if (_isDraggingKeyframes)
                {
                    FinishKeyframeDrag();
                }
                EndSeek();
                _isDraggingKeyframes = false;
                _isResizingKeyframe = false;
                _resizeKeyframe = null;
                _isSelectingRect = false;
                _selectionRectStart = null;
            }
            if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Middle) _isPanning = false;
            base.OnMouseUp(button);
        }

        private void FinishKeyframeDrag()
        {
            if (!_isDraggingKeyframes) return;
            _isDraggingKeyframes = false;

            var moveEntries = new List<MoveKeyframesCommand.Entry>();
            HashSet<CineTrackBase> rootTracks = new HashSet<CineTrackBase>();
            foreach (var sk in _selectedKeyframes)
            {
                float newTime = CineKeyframeClipboard.GetTime(sk.Keyframe);
                if (Math.Abs(newTime - sk.InitialTime) > 1e-4f)
                {
                    moveEntries.Add(new MoveKeyframesCommand.Entry
                    {
                        Track = sk.Track,
                        Keyframe = sk.Keyframe,
                        OldTime = sk.InitialTime,
                        NewTime = newTime
                    });
                }

                if (Cinematic != null)
                {
                    foreach (var rt in Cinematic.Tracks)
                    {
                        if (IsTrackOrChild(rt, sk.Track))
                        {
                            rootTracks.Add(rt);
                            break;
                        }
                    }
                }
                rootTracks.Add(sk.Track);
            }
            foreach (var track in rootTracks)
                track.SortKeyframes();

            if (moveEntries.Count > 0)
                HistoryManager.PushExecuted(new MoveKeyframesCommand(moveEntries));
        }

        private void FinishTimeResize()
        {
            if (_resizeKeyframe != null && Cinematic != null)
            {
                float newTime = CineKeyframeClipboard.GetTime(_resizeKeyframe);
                float newDur = _resizeKeyframe switch
                {
                    CineTimeKeyframe tk => tk.Duration,
                    CineSkeletalAnimKeyframe sk => sk.Duration,
                    CineTextKeyframe tx => tx.Duration,
                    _ => _resizeInitialDuration
                };

                if (Math.Abs(newTime - _resizeInitialTime) > 1e-4f
                    || Math.Abs(newDur - _resizeInitialDuration) > 1e-4f)
                {
                    var track = _resizeTrack ?? Cinematic.Tracks.FirstOrDefault(t => IsTrackOrChild(t, t));
                    if (_resizeTrack != null)
                    {
                        HistoryManager.PushExecuted(new ResizeKeyframeCommand(
                            _resizeTrack,
                            _resizeKeyframe,
                            _resizeInitialTime,
                            _resizeInitialDuration,
                            newTime,
                            newDur));
                    }
                }

                if (_resizeKeyframe is CineTimeKeyframe timeKf)
                {
                    foreach (var rt in Cinematic.Tracks)
                    {
                        if (rt is CineTimeTrack tt && tt.Keyframes.Contains(timeKf))
                        {
                            tt.SortKeyframes();
                            break;
                        }
                    }
                }
                else if (_resizeKeyframe is CineSkeletalAnimKeyframe skelKf)
                {
                    foreach (var rt in Cinematic.Tracks)
                    {
                        if (rt is CineSkeletalAnimTrack st && st.Keyframes.Contains(skelKf))
                        {
                            st.SortKeyframes();
                            break;
                        }
                    }
                }
                else if (_resizeTrack != null)
                {
                    _resizeTrack.SortKeyframes();
                }
            }
            _isResizingKeyframe = false;
            _resizeKeyframe = null;
            _resizeTrack = null;
        }

        public override void OnDoubleClick(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton button)
        {
            if (Cinematic == null || button != OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left) return;
            Vector2 localMousePos = LocalMouseHit;
            
            // 1. First, check if we hit an existing keyframe
            var hit = HitTestKeyframe(localMousePos);
            if (hit != null)
            {
                if (hit.Track is CineNarrationTrack)
                {
                    var valProp = GetKeyframeValueProperty(hit.Keyframe);
                    if (valProp != null)
                    {
                        string path = valProp.GetValue(hit.Keyframe) as string ?? "";
                        if (!string.IsNullOrEmpty(path))
                        {
                            var editor = OwnerUI?.Roots.OfType<IConversationEditor>().FirstOrDefault();
                            if (editor == null)
                            {
                                editor = new IConversationEditor();
                                OwnerUI?.AddControl(editor);
                            }
                            
                            editor.LoadFile(path);
                            editor.Position = localMousePos + GetAbsolutePosition();
                            return; // Stop here, we handled the keyframe
                        }
                    }
                }
                // Other specialized keyframe double-clicks can go here
                return;
            }

            // 2. If no keyframe hit, check track-level double-click (creation/selection)
            var track = TrackAtLocalY(localMousePos.Y);
            
            if (track != null)
            {
                if (track is CineAudioTrack audioTrack)
                {
                    if (OwnerUI == null) return;

                    string audioDir = System.IO.Path.Combine(Virtual3D.Core.ProjectInfo.CurrentProjectPath, "Assets/Audio");

                    FileBrowser.Show(OwnerUI, new FileBrowserOptions
                    {
                        MemoryKey = "ICinematicTimeline.SelectAudio",
                        Title = "Select Audio File",
                        Mode = FileBrowserMode.Open,
                        InitialDirectory = System.IO.Directory.Exists(audioDir) ? audioDir : null,
                        Filter = "*.wav;*.mp3;*.ogg",
                        FilterDisplayName = "Audio Files",
                        SelectButtonText = "Open"
                    }, path =>
                    {
                        if (string.IsNullOrWhiteSpace(path)) return;

                        audioTrack.AudioPath = path;
                        try
                        {
                            using (var reader = new AudioFileReader(path))
                            {
                                audioTrack.AudioDuration = (float)reader.TotalTime.TotalSeconds;
                            }
                        }
                        catch { audioTrack.AudioDuration = 5.0f; }

                        float time = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;
                        audioTrack.AddPlayTrigger(Math.Max(0, time));
                    });
                }
                else if (track is CineParticleTrack particleTrack)
                {
                    float time = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;
                    particleTrack.AddBeginTrigger(Math.Max(0, time));
                    RequestRebuild();
                }
                else if (track is CineScriptTrack scriptTrack)
                {
                    float time = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;
                    OnScriptRecordRequest?.Invoke(scriptTrack, MathHelper.Max(0, time));
                }
                else if (track is CineNarrationTrack narrationTrack)
                {
                    if (OwnerUI == null) return;

                    string currentProject = Virtual3D.Core.ProjectInfo.CurrentProjectPath;
                    string convDir = System.IO.Path.GetFullPath(System.IO.Path.Combine(currentProject, "Assets/Convs")).Replace('/', '\\');
                    if (!System.IO.Directory.Exists(convDir)) System.IO.Directory.CreateDirectory(convDir);

                    FileBrowser.Show(OwnerUI, new FileBrowserOptions
                    {
                        MemoryKey = "ICinematicTimeline.LoadNarration",
                        Title = "Load Narration Conversation",
                        Mode = FileBrowserMode.Open,
                        InitialDirectory = convDir,
                        Filter = "*.conv",
                        FilterDisplayName = "Conversation Files",
                        SelectButtonText = "Open"
                    }, path =>
                    {
                        if (string.IsNullOrWhiteSpace(path)) return;

                        float time = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;
                        narrationTrack.AddKeyframe(Math.Max(0, time), path);
                        RequestRebuild();
                    });
                }
                else if (track is CineGameEventTrack gameEventTrack)
                {
                    if (OwnerUI == null) return;

                    string currentProject = Virtual3D.Core.ProjectInfo.CurrentProjectPath;
                    string eventDir = System.IO.Path.GetFullPath(System.IO.Path.Combine(currentProject, "Assets/Events")).Replace('/', '\\');
                    if (!System.IO.Directory.Exists(eventDir))
                    {
                        // Fall back to project root if Events folder doesn't exist yet.
                        eventDir = currentProject;
                    }

                    FileBrowser.Show(OwnerUI, new FileBrowserOptions
                    {
                        MemoryKey = "ICinematicTimeline.LoadGameEvent",
                        Title = "Select Game Event",
                        Mode = FileBrowserMode.Open,
                        InitialDirectory = System.IO.Directory.Exists(eventDir) ? eventDir : null,
                        Filter = "*.event",
                        FilterDisplayName = "Event Files",
                        SelectButtonText = "Open"
                    }, path =>
                    {
                        if (string.IsNullOrWhiteSpace(path)) return;

                        float time = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;
                        string normalized = ResourceManager.NormalizePath(path);
                        gameEventTrack.AddKeyframe(Math.Max(0, time), normalized);
                        if (string.IsNullOrWhiteSpace(gameEventTrack.Name) || gameEventTrack.Name == "Game Event" || gameEventTrack.Name == "New Game Event Track")
                            gameEventTrack.Name = CineGameEventTrack.DisplayNameForPath(normalized);
                        RequestRebuild();
                    });
                }
                else if (track is CineTimeTrack timeTrack)
                {
                    float time = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;
                    var kf = timeTrack.AddTimeEvent(Math.Max(0, time), timeFactor: 1f, duration: 1f);
                    EditorGlobals.SelectedNode = null;
                    EditorGlobals.SelectedObject = kf;
                    EditorGlobals.PropertyTarget = kf;
                    EditorGlobals.PropertyTargetPinned = true;
                    OnKeyframeSelected?.Invoke(kf);
                    RequestRebuild();
                }
                else if (track is CineTextTrack textTrack)
                {
                    float time = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;
                    var kf = textTrack.AddClip(Math.Max(0, time));
                    EditorGlobals.SelectedNode = null;
                    EditorGlobals.SelectedObject = kf;
                    EditorGlobals.PropertyTarget = kf;
                    EditorGlobals.PropertyTargetPinned = true;
                    OnKeyframeSelected?.Invoke(kf);
                    RequestRebuild();
                }
                else if (track is CineScreenColorTrack screenColorTrack)
                {
                    float time = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;
                    var kf = screenColorTrack.AddColorKey(Math.Max(0, time), new Vector4(0f, 0f, 0f, 1f));
                    EditorGlobals.SelectedNode = null;
                    EditorGlobals.SelectedObject = kf;
                    EditorGlobals.PropertyTarget = kf;
                    EditorGlobals.PropertyTargetPinned = true;
                    OnKeyframeSelected?.Invoke(kf);
                    RequestRebuild();
                }
            }
            base.OnDoubleClick(button);
        }

        public override void OnDrop(object data)
        {
            if (Cinematic == null) return;
            Vector2 localMousePos = LocalMouseHit;
            
            var track = TrackAtLocalY(localMousePos.Y);
            
            if (track != null)
            {
                if (track is CineAudioTrack audioTrack)
                {
                    if (data is DragContent content && !content.IsFolder)
                    {
                        string ext = content.Extension.ToLower();
                        if (ext == ".wav" || ext == ".mp3" || ext == ".ogg")
                        {
                            float time = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;
                            
                            audioTrack.AudioPath = content.FilePath;
                            try
                            {
                                using (var reader = new AudioFileReader(content.FilePath))
                                {
                                    audioTrack.AudioDuration = (float)reader.TotalTime.TotalSeconds;
                                }
                            }
                            catch { audioTrack.AudioDuration = 5.0f; }

                            audioTrack.AddPlayTrigger(Math.Max(0, time));
                        }
                    }
                }
                else if (track is CineNarrationTrack narrationTrack)
                {
                    if (data is DragContent content && !content.IsFolder)
                    {
                        string ext = content.Extension.ToLower();
                        if (ext == ".conv")
                        {
                            float time = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;
                            narrationTrack.AddKeyframe(Math.Max(0, time), content.FilePath);
                            RequestRebuild();
                        }
                    }
                }
                else if (track is CineGameEventTrack gameEventTrack)
                {
                    if (data is DragContent content && !content.IsFolder)
                    {
                        string ext = content.Extension.ToLower();
                        if (ext == ".event")
                        {
                            float time = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;
                            string path = ResourceManager.NormalizePath(content.FilePath);
                            gameEventTrack.AddKeyframe(Math.Max(0, time), path);
                            if (string.IsNullOrWhiteSpace(gameEventTrack.Name) || gameEventTrack.Name == "Game Event" || gameEventTrack.Name == "New Game Event Track")
                                gameEventTrack.Name = CineGameEventTrack.DisplayNameForPath(path);
                            RequestRebuild();
                        }
                    }
                }
                else if (track is CineSkeletalAnimTrack skeletalTrack)
                {
                    if (data is DragContent content && !content.IsFolder)
                    {
                        string ext = content.Extension.ToLower();
                        if (ext == ".fbx")
                        {
                            float time = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;
                            string path = ResourceManager.NormalizePath(content.FilePath);
                            skeletalTrack.AddClipKeyframe(Math.Max(0, time), path, AnimationPlaybackMode.Once);
                            RequestRebuild();
                        }
                    }
                    else if (data is GraphNode graphNode && CineSkeletalAnimTrack.TryCreateForGraphNode(graphNode) is CineSkeletalAnimTrack bound)
                    {
                        skeletalTrack.NodeStableId = bound.NodeStableId;
                        skeletalTrack.NodeName = bound.NodeName;
                        if (string.IsNullOrWhiteSpace(skeletalTrack.Name) || skeletalTrack.Name == "Skeletal Anim Track")
                            skeletalTrack.Name = bound.Name;
                        RequestRebuild();
                    }
                }
                else if (track is CineVideoTrack videoTrack)
                {
                    if (data is DragContent content && !content.IsFolder
                        && CineVideoTrack.IsVideoExtension(content.Extension))
                    {
                        float time = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;
                        string path = ResourceManager.NormalizePath(content.FilePath);
                        videoTrack.AddClip(Math.Max(0, time), path);
                        RequestRebuild();
                    }
                }
                else if (track is CineCinematicTrack cinematicTrack)
                {
                    if (data is DragContent content && !content.IsFolder
                        && CineCinematicTrack.IsCineExtension(content.Extension))
                    {
                        float time = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;
                        string path = ResourceManager.NormalizePath(content.FilePath);
                        cinematicTrack.TryAddClip(Math.Max(0, time), path);
                        RequestRebuild();
                    }
                }
                else if (track is CineParticleOneShotTrack oneShotTrack)
                {
                    if (data is GraphNode graphNode
                        && CineParticleOneShotTrack.IsParticleCinematicTarget(graphNode))
                    {
                        float time = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;
                        if (oneShotTrack.TryAddOneShot(Math.Max(0, time), graphNode) != null)
                            RequestRebuild();
                    }
                }
                else if (track is CineParticleTrack particleTrack)
                {
                    // Drop FX onto an existing param track: bind if unbound, then add a Begin one-shot key.
                    if (data is GraphNode graphNode
                        && CineParticleTrack.TryCreateForGraphNode(graphNode) is CineParticleTrack bound)
                    {
                        float time = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;
                        bool unbound = string.IsNullOrWhiteSpace(particleTrack.HostStableId)
                            && string.IsNullOrWhiteSpace(particleTrack.NodeStableId)
                            && string.IsNullOrWhiteSpace(particleTrack.NodeName);
                        if (unbound)
                        {
                            particleTrack.HostStableId = bound.HostStableId;
                            particleTrack.LayerIndex = bound.LayerIndex;
                            particleTrack.NodeStableId = bound.NodeStableId;
                            particleTrack.NodeName = bound.NodeName;
                            if (string.IsNullOrWhiteSpace(particleTrack.Name)
                                || particleTrack.Name == "Particle FX Track")
                                particleTrack.Name = bound.Name;
                        }
                        particleTrack.AddBeginTrigger(Math.Max(0, time));
                        RequestRebuild();
                    }
                }
            }
            else
            {
                // Dropped on empty space
                if (data is GraphNode graphNode)
                {
                    var soundTrack = Cine3DSoundTrack.TryCreateForGraphNode(graphNode);
                    if (soundTrack != null)
                    {
                        float time = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;
                        soundTrack.RecordKeyframe(Math.Max(0, time), (SoundNode)graphNode, 0f);
                        Cinematic?.AddTrack(soundTrack);
                        RequestRebuild();
                    }
                    else if (CineParticleTrack.TryCreateForGraphNode(graphNode) is CineParticleTrack particleTrack)
                    {
                        float time = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;
                        particleTrack.AddBeginTrigger(Math.Max(0, time));
                        Cinematic?.AddTrack(particleTrack);
                        RequestRebuild();
                    }
                    else if (CineSkeletalAnimTrack.TryCreateForGraphNode(graphNode) is CineSkeletalAnimTrack skelTrack)
                    {
                        var transformTarget = CineSkeletalAnimTrack.ResolveTransformTarget(graphNode);
                        Cinematic?.AddTrack(Cine3DNodeTrack.CreateForNode(transformTarget));
                        Cinematic?.AddTrack(skelTrack);
                        RequestRebuild();
                    }
                }
                else if (data is DragContent content && !content.IsFolder)
                {
                    string ext = content.Extension.ToLower();
                    if (ext == ".cs")
                    {
                        var scriptTrack = new CineScriptTrack();
                        scriptTrack.ScriptClassName = System.IO.Path.GetFileNameWithoutExtension(content.FilePath);
                        scriptTrack.Name = "C# Script: " + scriptTrack.ScriptClassName;
                        Cinematic?.AddTrack(scriptTrack);
                        RequestRebuild();
                    }
                    else if (ext == ".conv")
                    {
                        var narrationTrack = new CineNarrationTrack();
                        float time = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;
                        narrationTrack.AddKeyframe(Math.Max(0, time), content.FilePath);
                        Cinematic?.AddTrack(narrationTrack);
                        RequestRebuild();
                    }
                    else if (ext == ".event")
                    {
                        string path = ResourceManager.NormalizePath(content.FilePath);
                        var eventTrack = new CineGameEventTrack
                        {
                            Name = CineGameEventTrack.DisplayNameForPath(path)
                        };
                        float time = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;
                        eventTrack.AddKeyframe(Math.Max(0, time), path);
                        Cinematic?.AddTrack(eventTrack);
                        RequestRebuild();
                    }
                    else if (CineVideoTrack.IsVideoExtension(ext))
                    {
                        var videoTrack = new CineVideoTrack();
                        float time = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;
                        string path = ResourceManager.NormalizePath(content.FilePath);
                        videoTrack.AddClip(Math.Max(0, time), path);
                        Cinematic?.AddTrack(videoTrack);
                        RequestRebuild();
                    }
                    else if (CineCinematicTrack.IsCineExtension(ext))
                    {
                        var cinematicTrack = new CineCinematicTrack();
                        float time = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;
                        string path = ResourceManager.NormalizePath(content.FilePath);
                        if (cinematicTrack.TryAddClip(Math.Max(0, time), path) != null)
                        {
                            Cinematic?.AddTrack(cinematicTrack);
                            RequestRebuild();
                        }
                    }
                }
            }
            base.OnDrop(data);
        }

        public override bool OnMouseWheel(Vector2 scroll)
        {
            if (Cinematic == null) return false;

            bool isShift = Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftShift) ||
                           Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightShift);

            if (isShift)
            {
                Vector2 localMousePos = LocalMouseHit;
                float oldZoom = ZoomScale;
                float anchorTime = Cinematic.CurrentTime;
                // Screen X of the playhead before zoom — keep CurrentTime under this pixel after scale.
                float playheadX = HorizontalPadding + (anchorTime - TimeOffset) * oldZoom;

                UIControl.MouseWheelConsumed = true;

                float zoomFactor = 1.15f;
                if (scroll.Y > 0) ZoomScale *= zoomFactor;
                else if (scroll.Y < 0) ZoomScale /= zoomFactor;
                ZoomScale = Math.Clamp(ZoomScale, 10.0f, 3000.0f);

                if (Math.Abs(ZoomScale - oldZoom) < 0.0001f)
                    return true;

                float targetX = playheadX;
                // If the playhead was already off-screen, fall back to the cursor (or a stable in-view X).
                if (targetX < HorizontalPadding - 4f || targetX > Size.X + 4f)
                {
                    if (localMousePos.X >= 0f && localMousePos.X <= Size.X)
                        targetX = Math.Max(HorizontalPadding, localMousePos.X);
                    else
                        targetX = HorizontalPadding + Math.Max(0f, Size.X - HorizontalPadding) * 0.25f;
                }

                TimeOffset = anchorTime - (targetX - HorizontalPadding) / ZoomScale;
                if (TimeOffset < 0f)
                    TimeOffset = 0f;
                return true;
            }
            else
            {
                // Let it bubble up to the scroll container for vertical scrolling
                UIControl.MouseWheelConsumed = false;
            }

            return base.OnMouseWheel(scroll);
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);

            // If the user releases LMB outside this control, we may not get a
            // mouse-up event delivered here immediately. Ensure we end seek
            // (and therefore stop audio scrub preview) as soon as the button
            // is up, without requiring another mouse move.
            if (_isSeeking
                && !Virtual3D.Input.GameInput.IsButtonDown((int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left))
            {
                EndSeek();
            }

            // Particle one-shot scrub must track CurrentTime every frame. SeekAtMouse rate-limits
            // OnSeek (skeletal/text/etc.); without this, FX only appear when the mouse slows.
            if (_isSeeking && Cinematic != null)
                OnScrubFrame?.Invoke(Cinematic.CurrentTime);

            if (Virtual3D.UI.GameUI.FocusedControl == this)
            {
                bool ctrl =
                    Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftControl) ||
                    Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightControl);

                if (ctrl && Virtual3D.Input.GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.C))
                    CopySelectedKeyframes();
                if (ctrl && Virtual3D.Input.GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.V))
                    PasteKeyframesAtPlayhead();
                if (ctrl && Virtual3D.Input.GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.D))
                    DuplicateSelectedKeyframes();

                if (Virtual3D.Input.GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Delete) ||
                    Virtual3D.Input.GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Backspace))
                {
                    if (_selectedMarker != null && Cinematic != null)
                    {
                        Cinematic.Markers.Remove(_selectedMarker);
                        _selectedMarker = null;
                    }
                    else if (_selectedKeyframes.Count > 0)
                    {
                        var list = new List<DeleteKeyframesCommand.KeyframeData>();
                        foreach (var sk in _selectedKeyframes)
                        {
                            if (IsTrackLocked(sk.Track)) continue;
                            list.Add(new DeleteKeyframesCommand.KeyframeData(sk.Track, sk.Keyframe));
                        }

                        if (list.Count > 0)
                            HistoryManager.Push(new DeleteKeyframesCommand(list));
                        _selectedKeyframes.Clear();
                    }
                }
            }
        }

        private void BeginSeekAt(Vector2 localMousePos)
        {
            Focus();
            GameUI.MouseLockedControl = this;
            _isSeeking = true;
            // Arm scrub-audio for the whole LMB drag — cleared only in EndSeek.
            OnAudioScrubBegin?.Invoke();
            SeekAtMouse(localMousePos.X);
        }

        private void SeekAtMouse(float localMouseX)
        {
            if (Cinematic == null) return;
            float localX = localMouseX - HorizontalPadding;
            float targetTime = TimeOffset + localX / ZoomScale;
            if (Cinematic.UsePlayRange)
                targetTime = Math.Clamp(targetTime, Cinematic.GetResolvedPlayRangeIn(), Cinematic.GetResolvedPlayRangeOut());
            else
                targetTime = Math.Clamp(targetTime, 0f, Math.Max(0f, Cinematic.GetEffectiveDuration()));

            // Cap heavy seek/overlay work to ~45 Hz. Unthrottled mouse moves were invoking
            // ApplyOverlay (and particle Stop/Retire) hundreds of times per second → ~6 FPS.
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            double elapsedSec = _lastSeekWallTimestamp == 0
                ? 1.0
                : (now - _lastSeekWallTimestamp) / (double)System.Diagnostics.Stopwatch.Frequency;
            bool playheadMoved = float.IsNaN(_lastSeekPlayhead)
                || Math.Abs(targetTime - _lastSeekPlayhead) >= 1e-4f;
            if (!playheadMoved)
                return;
            if (elapsedSec < 1.0 / 45.0)
            {
                // Keep the playhead visually current without re-applying tracks.
                Cinematic.Seek(targetTime, applyTracks: false);
                return;
            }

            _lastSeekWallTimestamp = now;
            _lastSeekPlayhead = targetTime;

            if (OnSeek != null) OnSeek.Invoke(targetTime);
            else Cinematic.Seek(targetTime);

            // Only re-scrub when the playhead time actually moves. Re-seeking the same
            // time on a timer forces a micro-loop while the mouse is held still.
            if (_lastAudioScrubTime < 0f || Math.Abs(targetTime - _lastAudioScrubTime) >= 0.05f)
            {
                _lastAudioScrubTime = targetTime;
                OnAudioScrub?.Invoke(targetTime);
            }
        }

        private void EndSeek()
        {
            if (!_isSeeking)
                return;

            _isSeeking = false;
            _lastAudioScrubTime = -1f;
            _lastSeekPlayhead = float.NaN;
            _lastSeekWallTimestamp = 0;
            if (GameUI.MouseLockedControl == this)
                GameUI.MouseLockedControl = null;
            OnAudioScrubEnd?.Invoke();
        }
    }
}
