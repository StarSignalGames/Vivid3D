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
using NAudio.Wave;
using Font = Virtual3D.Draw.Font;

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
        public float TrackHeight { get; set; } = 40.0f;
        public float HorizontalPadding { get; set; } = 6.0f; // Gap from the splitter
        
        public Action<CineTrackBase, float>? OnRecordRequest { get; set; }
        public Action<CineTrackBase, float>? OnAnimRecordRequest { get; set; }
        public Action<CineScriptTrack, float>? OnScriptRecordRequest { get; set; }
        public Action<float, float>? OnSetDurationRequest { get; set; }
        public Action<float>? OnSeek { get; set; }
        public Action<object>? OnKeyframeSelected { get; set; }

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
        private const float KeyframeEdgeHitPx = 8f;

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
            renderer.DrawRect(Vector2.Zero, size, new Vector4(0.12f, 0.12f, 0.16f, 1.0f), null);
            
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

                    // 4. Draw Tracks
                    float currentY = TimeGuideHeight;
                    foreach (var track in Cinematic.Tracks)
                    {
                        // Optimization: skip rendering tracks that are off-screen
                        if (currentY + TrackHeight < stickyY) { currentY += TrackHeight; continue; }
                        if (currentY > stickyY + (OwnerUI?.Size.Y ?? 1000)) break; // Approximate clipping

                        // Draw subtle track gradient
                        Vector4 trackTop = new Vector4(0.18f, 0.18f, 0.22f, 1.0f);
                        Vector4 trackBottom = new Vector4(0.14f, 0.14f, 0.18f, 1.0f);
                        renderer.DrawRectVerticalGradient(new Vector2(0, currentY), new Vector2(size.X, TrackHeight), trackTop, trackBottom, null);
                        
                        // Draw separator
                        renderer.DrawRect(new Vector2(0, currentY + TrackHeight - 1), new Vector2(size.X, 1), new Vector4(1f, 1f, 1f, 0.1f), null);
                        
                        DrawTrackKeyframes(renderer, font, track, new Vector2(0, currentY));
                        currentY += TrackHeight;
                    }

                    // 5. Draw Playhead
                    float playheadX = HorizontalPadding + (Cinematic.CurrentTime - TimeOffset) * ZoomScale;
                    if (playheadX >= HorizontalPadding && playheadX <= size.X)
                    {
                        renderer.DrawRect(new Vector2(playheadX - 1, stickyY), new Vector2(2, size.Y - stickyY), new Vector4(1f, 0.3f, 0.3f, 1.0f), null);
                        Vector2 handlePos = new Vector2(playheadX, stickyY + 4);
                        renderer.DrawRectRotated(handlePos, new Vector2(12, 12), new Vector4(1f, 0.3f, 0.3f, 1.0f), MathHelper.DegreesToRadians(45), new Vector2(0.5f, 0.5f), null);
                    }
                }

                // 7. Draw Selection Rect
                if (_isSelectingRect && _selectionRectStart.HasValue)
                {
                    // Selection Rect is now drawn in local space
                    Vector2 min = new Vector2(Math.Min(_selectionRectStart.Value.X, _selectionRectEnd.X), Math.Min(_selectionRectStart.Value.Y, _selectionRectEnd.Y));
                    Vector2 max = new Vector2(Math.Max(_selectionRectStart.Value.X, _selectionRectEnd.X), Math.Max(_selectionRectStart.Value.Y, _selectionRectEnd.Y));
                    
                    renderer.DrawRect(min, max - min, new Vector4(1f, 1f, 1f, 0.1f), null);
                }

                // 8. Draw Time Guide Overlay (Sticky)
                renderer.DrawRect(new Vector2(0, stickyY), new Vector2(size.X, TimeGuideHeight), new Vector4(0.12f, 0.12f, 0.16f, 1.0f), null); 
                renderer.DrawRect(new Vector2(0, stickyY + TimeGuideHeight - 1), new Vector2(size.X, 1), new Vector4(1f, 1f, 1f, 0.2f), null);
                DrawTimeGuide(renderer, font, new Vector2(0, stickyY));
            }
            catch (Exception ex)
            {
                var errorFont = font ?? GameUI.CurrentFont;
                if (errorFont != null)
                    errorFont.DrawString(renderer, $"ERR: {ex.Message}", new Vector2(20, 80), 0.7f, new Vector4(1, 0, 0, 1));
            }

        }

        private void DrawTimeGuide(Draw2D renderer, Font? font, Vector2 rowStart)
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
                renderer.DrawRect(new Vector2(x - 1, rowStart.Y + TimeGuideHeight * 0.4f), new Vector2(2, TimeGuideHeight * 0.6f), TickColor, null);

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
                    
                    drawFont.DrawString(renderer, label, new Vector2(x + 4, rowStart.Y + 14), 0.75f, LabelColor);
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
                    renderer.DrawRect(new Vector2(sx, rowStart.Y + TimeGuideHeight * 0.5f), new Vector2(1, TimeGuideHeight * 0.5f), TickColor * 0.7f, null);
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
                foreach (var kf in audioTrack.TriggerTrack.Keyframes)
                {
                    if (kf.Value != "Play") continue;

                    float t = kf.Time;
                    float x = rowStart.X + HorizontalPadding + (t - TimeOffset) * ZoomScale;
                    float dur = audioTrack.AudioDuration;
                    float endX = x + dur * ZoomScale;

                    float startDraw = Math.Max(rowStart.X + HorizontalPadding, x);
                    float endDraw = Math.Min(rowStart.X + Size.X, endX);

                    if (endDraw > startDraw)
                    {
                        bool isSelected = _selectedKeyframes.Exists(sk => sk.Keyframe == kf);
                        Vector4 bgColor = isSelected ? new Vector4(0.4f, 0.4f, 0.8f, 0.9f) : new Vector4(0.2f, 0.2f, 0.5f, 0.8f);
                        
                        renderer.DrawRect(new Vector2(startDraw, rowStart.Y + 4), new Vector2(endDraw - startDraw, TrackHeight - 8), bgColor, null);
                        renderer.DrawRectOutline(new Vector2(startDraw, rowStart.Y + 4), new Vector2(endDraw - startDraw, TrackHeight - 8), isSelected ? Vector4.One : new Vector4(0.3f, 0.3f, 0.7f, 1.0f), 1f);

                        if (font != null && (endDraw - startDraw) > 40)
                        {
                            string fileName = System.IO.Path.GetFileName(audioTrack.AudioPath);
                            font.DrawString(renderer, fileName, new Vector2(startDraw + 4, rowStart.Y + TrackHeight * 0.5f - 6), 0.65f, Vector4.One);
                        }
                    }
                }
            }

            if (track is CineNarrationTrack narrationTrack)
            {
                foreach (var kf in narrationTrack.Keyframes)
                {
                    if (string.IsNullOrEmpty(kf.Value)) continue;

                    float t = kf.Time;
                    float x = rowStart.X + HorizontalPadding + (t - TimeOffset) * ZoomScale;
                    float totalDur = narrationTrack.GetConversationDuration(kf.Value);
                    float endX = x + totalDur * ZoomScale;

                    float startDraw = Math.Max(rowStart.X + HorizontalPadding, x);
                    float endDraw = Math.Min(rowStart.X + Size.X, endX);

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
                                if (nx > startDraw && nx < endDraw)
                                {
                                    renderer.DrawRect(new Vector2(nx, rowStart.Y + 4), new Vector2(1, TrackHeight - 8), new Vector4(1, 1, 1, 0.3f), null);
                                }

                                if (font != null && nx + 5 < endDraw)
                                {
                                    float nextX = x + (accum + node.Duration) * ZoomScale;
                                    float labelWidth = Math.Min(nextX, endDraw) - Math.Max(nx, startDraw);
                                    if (labelWidth > 30)
                                    {
                                        font.DrawString(renderer, node.ShortText, new Vector2(Math.Max(nx, startDraw) + 4, rowStart.Y + TrackHeight * 0.5f - 6), 0.65f, Vector4.One);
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

            // Draw diamonds for all keyframes
            VisitKeyframes(track, (parentTrack, kf, t) => {
                // Deduplicate Play triggers and Narration segments
                if (parentTrack is CineAudioTrack)
                {
                    var valProp = kf.GetType().GetProperty("Value");
                    if (valProp != null && "Play".Equals(valProp.GetValue(kf))) return;
                }
                if (parentTrack is CineNarrationTrack) return;
                if (parentTrack is CineTimeTrack) return;
                if (parentTrack is CineSkeletalAnimTrack) return;

                float x = rowStart.X + HorizontalPadding + (t - TimeOffset) * ZoomScale;
                if (x >= rowStart.X + HorizontalPadding && x <= rowStart.X + Size.X)
                {
                    Vector2 center = new Vector2(x, rowStart.Y + TrackHeight * 0.5f);
                    bool isSelected = _selectedKeyframes.Exists(sk => sk.Keyframe == kf);
                    
                    Vector4 color = isSelected ? new Vector4(1, 1, 1, 1) : KeyframeColor;
                    renderer.DrawRectRotated(center, new Vector2(10, 10), color, MathHelper.DegreesToRadians(45), new Vector2(0.5f, 0.5f), null);
                    if (isSelected)
                    {
                        renderer.DrawRectOutlineRotated(center, new Vector2(12, 12), new Vector4(1, 1, 1, 1), MathHelper.DegreesToRadians(45), new Vector2(0.5f, 0.5f), 1f);
                    }
                }
            });
        }

        private SelectedKeyframe? HitTestKeyframe(Vector2 localMousePos)
        {
            if (Cinematic == null) return null;
            // Vector2 absPos = GetAbsolutePosition(); // Transitioned to local coordinates
            float currentY = TimeGuideHeight;

            foreach (var track in Cinematic.Tracks)
            {
                if (localMousePos.Y >= currentY && localMousePos.Y <= currentY + TrackHeight)
                {
                    SelectedKeyframe? bestHit = null;

                    track.VisitKeyframes((parentTrack, kf, t) => {
                        float x = HorizontalPadding + (t - TimeOffset) * ZoomScale;
                        
                        // Audio block hit test
                        if (track is CineAudioTrack audioTrack)
                        {
                            var valProp = kf.GetType().GetProperty("Value");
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
                            var valProp = kf.GetType().GetProperty("Value");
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

                        // Diamond hit test
                        if (Math.Abs(localMousePos.X - x) < 12) // Slightly larger tolerance
                        {
                            bestHit = new SelectedKeyframe { Track = parentTrack ?? track, Keyframe = kf };
                        }
                    });

                    if (bestHit != null) return bestHit;
                }
                currentY += TrackHeight;
            }
            return null;
        }

        private void UpdateRectSelection()
        {
            if (Cinematic == null || !_selectionRectStart.HasValue) return;
            
            Vector2 min = new Vector2(Math.Min(_selectionRectStart.Value.X, _selectionRectEnd.X), Math.Min(_selectionRectStart.Value.Y, _selectionRectEnd.Y));
            Vector2 max = new Vector2(Math.Max(_selectionRectStart.Value.X, _selectionRectEnd.X), Math.Max(_selectionRectStart.Value.Y, _selectionRectEnd.Y));
            
            if (!Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftControl) && 
                !Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightControl))
            {
                _selectedKeyframes.Clear();
            }

            float currentY = TimeGuideHeight;
            foreach (var track in Cinematic.Tracks)
            {
                if (currentY + TrackHeight < min.Y || currentY > max.Y) 
                {
                    currentY += TrackHeight;
                    continue;
                }

                VisitKeyframes(track, (parentTrack, kf, t) => {
                    float x = HorizontalPadding + (t - TimeOffset) * ZoomScale;
                    bool hit = (x >= min.X && x <= max.X);
                    
                    if (!hit && parentTrack is CineAudioTrack audioTrack)
                    {
                        var valProp = kf.GetType().GetProperty("Value");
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

                    if (hit)
                    {
                        if (!_selectedKeyframes.Exists(sk => sk.Keyframe == kf))
                        {
                            _selectedKeyframes.Add(new SelectedKeyframe { Track = parentTrack, Keyframe = kf });
                        }
                    }
                });
                currentY += TrackHeight;
            }
        }


        public override void OnMouseDown(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton button)
        {
            Vector2 localMousePos = LocalMouseHit;
            
            if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left)
            {
                float stickyY = Math.Max(0, -Position.Y);
                if (localMousePos.Y >= stickyY && localMousePos.Y <= stickyY + TimeGuideHeight)
                {
                    _isSeeking = true;
                    SeekAtMouse(localMousePos.X);
                }
                else
                {
                    // Hit test keyframes
                    var hit = HitTestKeyframe(localMousePos);
                    if (hit != null)
                    {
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
                            var prop = sk.Keyframe.GetType().GetProperty("Time");
                            if (prop != null) sk.InitialTime = (float)prop.GetValue(sk.Keyframe);
                        }
                    }
                    else
                    {
                        // Start selection rectangle
                        if (!Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftControl) && 
                            !Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightControl))
                        {
                            _selectedKeyframes.Clear();
                        }
                        _selectionRectStart = localMousePos;
                        _selectionRectEnd = localMousePos;
                        _isSelectingRect = true;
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
        }

        private void ShowContextMenu(Vector2 localMousePos)
        {
            if (Cinematic == null) return;
            // Vector2 absPos = GetAbsolutePosition();
            
            float localY = localMousePos.Y - TimeGuideHeight;
            int trackIndex = (int)Math.Floor(localY / TrackHeight);
            float timeAtMouse = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;

            if (trackIndex >= 0 && trackIndex < Cinematic.Tracks.Count)
            {
                var track = Cinematic.Tracks[trackIndex];
                
                if (_contextMenu == null) _contextMenu = new IVerticalMenu();
                _contextMenu.ClearChildren();

                // 1. Identify if we are clicking ON a keyframe (even in sub-tracks)
                var hit = HitTestKeyframe(localMousePos);
                if (hit != null)
                {
                    bool isSelected = _selectedKeyframes.Exists(sk => sk.Keyframe == hit.Keyframe);
                    string menuText = isSelected && _selectedKeyframes.Count > 1 ? "Delete Keyframes" : "Delete Keyframe";

                    _contextMenu.AddItem(new IMenuItem(menuText, () => {
                        var list = new List<Virtual3D.Core.DeleteKeyframesCommand.KeyframeData>();
                        
                        if (isSelected)
                        {
                            foreach (var sk in _selectedKeyframes)
                            {
                                list.Add(new Virtual3D.Core.DeleteKeyframesCommand.KeyframeData(sk.Track, sk.Keyframe));
                            }
                        }
                        else
                        {
                            list.Add(new Virtual3D.Core.DeleteKeyframesCommand.KeyframeData(hit.Track, hit.Keyframe));
                        }
                        
                        Virtual3D.Core.HistoryManager.Push(new Virtual3D.Core.DeleteKeyframesCommand(list));
                        GameUI.ActiveContextMenu = null;
                        
                        if (isSelected) _selectedKeyframes.Clear();
                    }));
                }

                _contextMenu.AddItem(new IMenuItem("Create KeyFrame", () => {
                    OnRecordRequest?.Invoke(track, timeAtMouse);
                    GameUI.ActiveContextMenu = null;
                }));

                if (track is CineParticleTrack particleTrack)
                {
                    _contextMenu.AddItem(new IMenuItem("Begin FX", () => {
                        particleTrack.AddBeginTrigger(Math.Max(0f, timeAtMouse));
                        RequestRebuild();
                        GameUI.ActiveContextMenu = null;
                    }));
                    _contextMenu.AddItem(new IMenuItem("Stop FX", () => {
                        particleTrack.AddStopTrigger(Math.Max(0f, timeAtMouse));
                        RequestRebuild();
                        GameUI.ActiveContextMenu = null;
                    }));
                    _contextMenu.AddItem(new IMenuItem("Record Param Pose", () => {
                        particleTrack.RecordParamKeyframes(Math.Max(0f, timeAtMouse), 3.0f / ZoomScale);
                        RequestRebuild();
                        GameUI.ActiveContextMenu = null;
                    }));
                }

                if (track is CineSpriteTrack)
                {
                    _contextMenu.AddItem(new IMenuItem("Create Anim Keyframe", () => {
                        OnAnimRecordRequest?.Invoke(track, timeAtMouse);
                        GameUI.ActiveContextMenu = null;
                    }));
                }
                
                if (track is CineScriptTrack scriptTrack)
                {
                    _contextMenu.AddItem(new IMenuItem("Create Method Call", () => {
                        OnScriptRecordRequest?.Invoke(scriptTrack, timeAtMouse);
                        GameUI.ActiveContextMenu = null;
                    }));
                }

                if (OwnerUI != null && !OwnerUI.Roots.Contains(_contextMenu)) OwnerUI.AddControl(_contextMenu);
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
                    _isSeeking = false;
                }
                else
                {
                    SeekAtMouse(localMousePos.X);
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
                }
                else
                {
                    float deltaSeconds = (localMousePos.X - _dragMouseStart.X) / ZoomScale;
                    foreach (var sk in _selectedKeyframes)
                    {
                        float newTime = Math.Max(0, sk.InitialTime + deltaSeconds);
                        
                        // We set the time directly on the keyframe object.
                        // Since we are moving ALL selected sub-keyframes, their relative 
                        // alignment is maintained without redundant "move-all" logic.
                        var prop = sk.Keyframe.GetType().GetProperty("Time");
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
                    // Final final sort
                    HashSet<CineTrackBase> rootTracks = new HashSet<CineTrackBase>();
                    foreach (var sk in _selectedKeyframes)
                    {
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
                        // Also add the track itself if it's not a child
                        rootTracks.Add(sk.Track);
                    }
                    foreach (var track in rootTracks)
                    {
                        track.SortKeyframes();
                    }
                }
                _isSeeking = false;
                _isDraggingKeyframes = false;
                _isResizingKeyframe = false;
                _resizeKeyframe = null;
                _isSelectingRect = false;
                _selectionRectStart = null;
            }
            if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Middle) _isPanning = false;
            base.OnMouseUp(button);
        }

        private void FinishTimeResize()
        {
            if (_resizeKeyframe != null && Cinematic != null)
            {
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
                    var valProp = hit.Keyframe.GetType().GetProperty("Value");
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
            float localY = localMousePos.Y - TimeGuideHeight;
            int trackIndex = (int)Math.Floor(localY / TrackHeight);
            
            if (trackIndex >= 0 && trackIndex < Cinematic.Tracks.Count)
            {
                var track = Cinematic.Tracks[trackIndex];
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
            }
            base.OnDoubleClick(button);
        }

        public override void OnDrop(object data)
        {
            if (Cinematic == null) return;
            Vector2 localMousePos = LocalMouseHit;
            
            float localY = localMousePos.Y - TimeGuideHeight;
            int trackIndex = (int)Math.Floor(localY / TrackHeight);
            
            if (trackIndex >= 0 && trackIndex < Cinematic.Tracks.Count)
            {
                var track = Cinematic.Tracks[trackIndex];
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
                        var track = new CineScriptTrack();
                        track.ScriptClassName = System.IO.Path.GetFileNameWithoutExtension(content.FilePath);
                        track.Name = "C# Script: " + track.ScriptClassName;
                        Cinematic?.AddTrack(track);
                        RequestRebuild();
                    }
                    else if (ext == ".conv")
                    {
                        var track = new CineNarrationTrack();
                        float time = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;
                        track.AddKeyframe(Math.Max(0, time), content.FilePath);
                        Cinematic?.AddTrack(track);
                        RequestRebuild();
                    }
                    else if (ext == ".event")
                    {
                        string path = ResourceManager.NormalizePath(content.FilePath);
                        var track = new CineGameEventTrack
                        {
                            Name = CineGameEventTrack.DisplayNameForPath(path)
                        };
                        float time = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;
                        track.AddKeyframe(Math.Max(0, time), path);
                        Cinematic?.AddTrack(track);
                        RequestRebuild();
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
                
                // Calculate time under mouse before zoom
                float timeUnderMouse = (localMousePos.X - HorizontalPadding) / ZoomScale + TimeOffset;

                // Explicitly consume the wheel at the UI system level
                UIControl.MouseWheelConsumed = true;

                // Zoom logic: Up > smaller visible time (Zoom IN), Down > larger visible time (Zoom OUT)
                float zoomFactor = 1.15f;
                if (scroll.Y > 0) ZoomScale *= zoomFactor;
                else if (scroll.Y < 0) ZoomScale /= zoomFactor;
                
                // Limit scale
                ZoomScale = Math.Clamp(ZoomScale, 10.0f, 3000.0f);

                // Re-calculate TimeOffset so the same time stays under the mouse
                TimeOffset = timeUnderMouse - (localMousePos.X - HorizontalPadding) / ZoomScale;
                if (TimeOffset < 0) TimeOffset = 0;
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

            if (Virtual3D.UI.GameUI.FocusedControl == this)
            {
                if (Virtual3D.Input.GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Delete) ||
                    Virtual3D.Input.GameInput.IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Backspace))
                {
                    if (_selectedKeyframes.Count > 0)
                    {
                        var list = new List<Virtual3D.Core.DeleteKeyframesCommand.KeyframeData>();
                        foreach (var sk in _selectedKeyframes)
                        {
                            list.Add(new Virtual3D.Core.DeleteKeyframesCommand.KeyframeData(sk.Track, sk.Keyframe));
                        }

                        Virtual3D.Core.HistoryManager.Push(new Virtual3D.Core.DeleteKeyframesCommand(list));
                        _selectedKeyframes.Clear();
                    }
                }
            }
        }

        private void SeekAtMouse(float localMouseX)
        {
            if (Cinematic == null) return;
            // Vector2 absPos = GetAbsolutePosition(); 
            float localX = localMouseX - HorizontalPadding;
            float targetTime = TimeOffset + localX / ZoomScale;
            if (OnSeek != null) OnSeek.Invoke(targetTime);
            else Cinematic.Seek(targetTime);
        }
    }
}
