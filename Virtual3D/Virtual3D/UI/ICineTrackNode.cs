using Virtual3D.Draw;
using Virtual3D.World;
using Virtual3D.UI;
using Virtual3D.Core;
using OpenTK.Mathematics;
using System;
using System.Reflection;
using Font = Virtual3D.Draw.Font;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    /// <summary>
    /// A UI node representing a track in the left pane of the Cinematic Editor.
    /// Features a cool vertical gradient and status indicators.
    /// </summary>
    public class ICineTrackNode : UIControl
    {
        public CineTrackBase Track { get; }
        public bool IsSelected { get; set; } = false;

        public Vector4 SelectedColor { get; set; } = new Vector4(0.3f, 0.45f, 0.7f, 0.4f);
        public Vector4 HoverColor { get; set; } = new Vector4(0.25f, 0.25f, 0.28f, 1.0f);
        
        // Gradient colors
        public Vector4 GradientTop { get; set; } = new Vector4(0.2f, 0.2f, 0.23f, 1.0f);
        public Vector4 GradientBottom { get; set; } = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
        
        public Action? OnRecord;
        public Action? OnAnimRecord;
        public Action? OnScriptRecord;
        public Action? OnSelected;
        public Action? OnFlagsChanged;
        private IButton? _recordBtn;
        private IButton? _animBtn;
        private IButton? _muteBtn;
        private IButton? _soloBtn;
        private IButton? _lockBtn;

        public ICineTrackNode(CineTrackBase track)
        {
            Track = track;
            Size = new Vector2(200, 40); // Standard track height

            _muteBtn = CreateFlagButton("M", Loc.T("Mute track"), () =>
            {
                ToggleBool(nameof(CineTrackBase.IsMuted), !Track.IsMuted, Loc.T("Mute track"));
            });
            _soloBtn = CreateFlagButton("S", Loc.T("Solo track"), () =>
            {
                ToggleBool(nameof(CineTrackBase.IsSoloed), !Track.IsSoloed, Loc.T("Solo track"));
            });
            _lockBtn = CreateFlagButton("L", Loc.T("Lock track"), () =>
            {
                ToggleBool(nameof(CineTrackBase.IsLocked), !Track.IsLocked, Loc.T("Lock track"));
            });
            AddChild(_muteBtn);
            AddChild(_soloBtn);
            AddChild(_lockBtn);

            if (Track is CineSpriteTrack || Track is CineCameraTrack || Track is CinePostProcessTrack || Track is Cine3DNodeTrack || Track is CineParticleTrack || Track is Cine3DSoundTrack || Track is CineCameraShotTrack)
            {
                _recordBtn = new IButton 
                { 
                    Text = "R", 
                    Size = new Vector2(24, 24), 
                    Color = new Vector4(0.15f, 0.15f, 0.15f, 0.8f),
                    HoverColor = new Vector4(0.3f, 0.1f, 0.1f, 1.0f),
                    Tooltip = Track switch
                    {
                        CineParticleTrack => Loc.T("Record FX param pose at playhead"),
                        Cine3DSoundTrack => Loc.T("Record 3D sound pose at playhead"),
                        Cine3DNodeTrack => Loc.T("Record viewport / node pose at playhead (K)"),
                        CineCameraTrack => Loc.T("Record camera pose at playhead (K)"),
                        CineCameraShotTrack => Loc.T("Record camera cut at playhead (K)"),
                        _ => Loc.T("Record keyframe at playhead (K)")
                    }
                };
                _recordBtn.OnClick = () => OnRecord?.Invoke();
                AddChild(_recordBtn);
            }

            if (Track is CineSpriteTrack)
            {
                _animBtn = new IButton
                {
                    Text = "Anim",
                    Size = new Vector2(40, 24),
                    Color = new Vector4(0.15f, 0.15f, 0.2f, 0.8f),
                    HoverColor = new Vector4(0.1f, 0.2f, 0.4f, 1.0f),
                    Tooltip = Loc.T("Record Animation Keyframe")
                };
                _animBtn.OnClick = () => OnAnimRecord?.Invoke();
                AddChild(_animBtn);
            }

            if (Track is CineScriptTrack)
            {
                _animBtn = new IButton // Recycle standard variable for layout pos
                {
                    Text = "Call",
                    Size = new Vector2(40, 24),
                    Color = new Vector4(0.1f, 0.3f, 0.15f, 0.8f),
                    HoverColor = new Vector4(0.2f, 0.5f, 0.3f, 1.0f),
                    Tooltip = Loc.T("Call a method from the script at current time")
                };
                _animBtn.OnClick = () => OnScriptRecord?.Invoke();
                AddChild(_animBtn);
            }
        }

        private static IButton CreateFlagButton(string text, string tooltip, Action onClick)
        {
            var btn = new IButton
            {
                Text = text,
                Size = new Vector2(20, 20),
                Color = new Vector4(0.18f, 0.18f, 0.2f, 0.9f),
                HoverColor = new Vector4(0.32f, 0.32f, 0.36f, 1f),
                Tooltip = tooltip
            };
            btn.OnClick = onClick;
            return btn;
        }

        private void ToggleBool(string propName, bool newValue, string description)
        {
            var prop = typeof(CineTrackBase).GetProperty(propName, BindingFlags.Public | BindingFlags.Instance);
            if (prop == null) return;
            object? oldValue = prop.GetValue(Track);
            HistoryManager.Push(new PropertyChangeCommand(Track, prop, oldValue, newValue, description));
            OnFlagsChanged?.Invoke();
        }

        private void SyncFlagButton(IButton? btn, bool active, Vector4 activeColor)
        {
            if (btn == null) return;
            btn.IsSelected = active;
            btn.SelectionColor = activeColor;
            btn.Color = active ? activeColor * new Vector4(1, 1, 1, 0.85f) : new Vector4(0.18f, 0.18f, 0.2f, 0.9f);
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);

            SyncFlagButton(_muteBtn, Track.IsMuted, new Vector4(0.75f, 0.35f, 0.2f, 1f));
            SyncFlagButton(_soloBtn, Track.IsSoloed, new Vector4(0.85f, 0.7f, 0.2f, 1f));
            SyncFlagButton(_lockBtn, Track.IsLocked, new Vector4(0.45f, 0.55f, 0.85f, 1f));
            
            // Position Buttons (Handle layout here, not in OnRender)
            float right = Size.X - 8;
            if (_recordBtn != null)
            {
                _recordBtn.Position = new Vector2(right - _recordBtn.Size.X, (Size.Y - _recordBtn.Size.Y) * 0.5f);
                right = _recordBtn.Position.X - 4;
                
                if (_animBtn != null)
                {
                    _animBtn.Position = new Vector2(right - _animBtn.Size.X, _recordBtn.Position.Y);
                    right = _animBtn.Position.X - 4;
                }
            }
            else if (_animBtn != null)
            {
                _animBtn.Position = new Vector2(right - _animBtn.Size.X, (Size.Y - _animBtn.Size.Y) * 0.5f);
                right = _animBtn.Position.X - 4;
            }

            float flagY = (Size.Y - 20) * 0.5f;
            if (_lockBtn != null)
            {
                _lockBtn.Position = new Vector2(right - 20, flagY);
                right = _lockBtn.Position.X - 2;
            }
            if (_soloBtn != null)
            {
                _soloBtn.Position = new Vector2(right - 20, flagY);
                right = _soloBtn.Position.X - 2;
            }
            if (_muteBtn != null)
            {
                _muteBtn.Position = new Vector2(right - 20, flagY);
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            Vector4 top = theme.TimelineSidebarRowTopColor;
            Vector4 bottom = theme.TimelineSidebarRowBottomColor;

            if (IsSelected)
            {
                top = Vector4.Lerp(top, theme.TimelineSidebarRowHoverTopColor, 0.55f);
                bottom = Vector4.Lerp(bottom, theme.TimelineSidebarRowHoverBottomColor, 0.55f);
            }
            else if (_isHovered)
            {
                top = theme.TimelineSidebarRowHoverTopColor;
                bottom = theme.TimelineSidebarRowHoverBottomColor;
            }

            if (Track.IsMuted)
            {
                top *= new Vector4(0.55f, 0.55f, 0.55f, 1f);
                bottom *= new Vector4(0.55f, 0.55f, 0.55f, 1f);
            }

            renderer.DrawRectVerticalGradient(Vector2.Zero, Size, top, bottom, null);

            if (IsSelected)
                renderer.DrawRect(Vector2.Zero, Size, theme.TimelineSidebarRowSelectedOverlay, null);

            // Track Color Accent (Left edge)
            Vector4 accent = Track.TrackColor;
            if (Track.IsMuted) accent *= new Vector4(0.5f, 0.5f, 0.5f, 1f);
            if (Track.IsSoloed) accent = Vector4.Lerp(accent, new Vector4(1f, 0.85f, 0.2f, 1f), 0.45f);
            renderer.DrawRect(Vector2.Zero, new Vector2(4, Size.Y), accent, null);

            if (font != null)
            {
                float textY = (Size.Y - font.Height * 0.85f) * 0.5f + font.Ascent * 0.85f;
                
                // Icon (Simple placeholder circle/square for now based on type)
                Vector2 iconPos = new Vector2(12, Size.Y * 0.5f);
                if (Track is CineSpriteTrack)
                    renderer.DrawRect(iconPos - new Vector2(5, 5), new Vector2(10, 10), new Vector4(0.2f, 0.8f, 0.4f, 1.0f), null);
                else if (Track is CineAudioTrack)
                    renderer.DrawCircle(iconPos, 6, new Vector4(0.8f, 0.4f, 0.8f, 1.0f));
                else if (Track is CineCameraTrack)
                    renderer.DrawCircle(iconPos, 6, new Vector4(0.8f, 0.3f, 0.3f, 1.0f));
                else if (Track is Cine3DNodeTrack)
                    renderer.DrawRect(iconPos - new Vector2(5, 5), new Vector2(10, 10), new Vector4(0.95f, 0.55f, 0.2f, 1.0f), null);
                else if (Track is CineParticleTrack)
                    renderer.DrawCircle(iconPos, 6, new Vector4(1.0f, 0.55f, 0.15f, 1.0f));
                else if (Track is CineParticleOneShotTrack)
                    renderer.DrawCircle(iconPos, 6, new Vector4(1.0f, 0.72f, 0.28f, 1.0f));
                else if (Track is Cine3DSoundTrack)
                    renderer.DrawCircle(iconPos, 6, new Vector4(0.55f, 0.35f, 0.9f, 1.0f));
                else if (Track is CineSkeletalAnimTrack)
                    renderer.DrawRect(iconPos - new Vector2(5, 5), new Vector2(10, 10), new Vector4(0.3f, 0.85f, 0.55f, 1.0f), null);
                else if (Track is CineVideoTrack)
                    renderer.DrawRect(iconPos - new Vector2(5, 5), new Vector2(10, 10), new Vector4(0.15f, 0.55f, 0.85f, 1.0f), null);
                else if (Track is CineCinematicTrack)
                    renderer.DrawRect(iconPos - new Vector2(5, 5), new Vector2(10, 10), new Vector4(1.0f, 0.7f, 0.2f, 1.0f), null);
                else if (Track is CineTextTrack)
                    renderer.DrawRect(iconPos - new Vector2(5, 5), new Vector2(10, 10), new Vector4(0.95f, 0.85f, 0.35f, 1.0f), null);
                else if (Track is CineScreenColorTrack)
                    renderer.DrawRect(iconPos - new Vector2(5, 5), new Vector2(10, 10), new Vector4(0.75f, 0.78f, 0.85f, 1.0f), null);
                else if (Track is CinePostProcessTrack)
                {
                    renderer.DrawCircle(iconPos, 6, new Vector4(0.6f, 0.4f, 0.9f, 1.0f));
                    renderer.DrawRectRotated(iconPos, new Vector2(10, 2), new Vector4(1, 1, 1, 0.5f), 0, new Vector2(0.5f, 0.5f), null);
                    renderer.DrawRectRotated(iconPos, new Vector2(10, 2), new Vector4(1, 1, 1, 0.5f), MathHelper.PiOver2, new Vector2(0.5f, 0.5f), null);
                }
                else if (Track is CineScriptTrack)
                {
                    renderer.DrawRectRotated(iconPos, new Vector2(8, 8), new Vector4(0.2f, 0.8f, 0.5f, 1.0f), MathHelper.DegreesToRadians(45), new Vector2(0.5f, 0.5f), null);
                }
                else if (Track is CineGameEventTrack)
                {
                    renderer.DrawRect(iconPos - new Vector2(5, 5), new Vector2(10, 10), new Vector4(0.2f, 0.8f, 0.8f, 1.0f), null);
                }
                else if (Track is CineTimeTrack)
                {
                    renderer.DrawCircle(iconPos, 6, new Vector4(0.35f, 0.75f, 0.95f, 1.0f));
                }
                else
                    renderer.DrawRect(iconPos - new Vector2(5, 5), new Vector2(10, 10), new Vector4(0.6f, 0.6f, 0.6f, 1.0f), null);

                Vector4 textColor = theme.TimelineSidebarTextColor;
                if (Track.IsMuted) textColor *= new Vector4(0.65f, 0.65f, 0.65f, 1f);
                font.DrawString(renderer, Track.Name, new Vector2(30, textY), 0.85f, textColor);
            }

            if (_recordBtn != null)
                renderer.DrawCircle(_recordBtn.Position + _recordBtn.Size * 0.5f, 4, new Vector4(1, 0.2f, 0.2f, 1));

            if (Track.IsLocked)
                renderer.DrawRect(new Vector2(Size.X - 3, 0), new Vector2(3, Size.Y), new Vector4(0.45f, 0.55f, 0.85f, 0.7f), null);

            renderer.DrawRect(new Vector2(0, Size.Y - 1), new Vector2(Size.X, 1), theme.TimelineSidebarSeparatorColor, null);
            renderer.DrawRect(Vector2.Zero, new Vector2(Size.X, 1), theme.TimelineSidebarHighlightColor, null);

            base.OnRender(renderer, font);
        }

        public override void OnMouseDown(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton button)
        {
            if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left)
                OnSelected?.Invoke();
            base.OnMouseDown(button);
        }
    }
}
