using Virtual3D.Draw;
using Virtual3D.World;
using Virtual3D.UI;
using OpenTK.Mathematics;
using System;
using Font = Virtual3D.Draw.Font;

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
        private IButton? _recordBtn;
        private IButton? _animBtn;

        public ICineTrackNode(CineTrackBase track)
        {
            Track = track;
            Size = new Vector2(200, 40); // Standard track height

            if (Track is CineSpriteTrack || Track is CineCameraTrack || Track is CinePostProcessTrack || Track is Cine3DNodeTrack || Track is CineParticleTrack || Track is Cine3DSoundTrack)
            {
                _recordBtn = new IButton 
                { 
                    Text = "R", 
                    Size = new Vector2(24, 24), 
                    Color = new Vector4(0.15f, 0.15f, 0.15f, 0.8f),
                    HoverColor = new Vector4(0.3f, 0.1f, 0.1f, 1.0f),
                    Tooltip = Track switch
                    {
                        CineParticleTrack => "Record FX param pose (afterburner Length/Nozzle/Opacity/etc, or SpawnRate/Size/Lifetime) at current time",
                        Cine3DSoundTrack => "Record 3D sound pose (position, volume, pitch, looping, max distance) from Properties at current time",
                        _ => "Record Keyframe at current time"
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
                    Tooltip = "Record Animation Keyframe"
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
                    Tooltip = "Call a method from the script at current time"
                };
                _animBtn.OnClick = () => OnScriptRecord?.Invoke();
                AddChild(_animBtn);
            }
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            
            // Position Buttons (Handle layout here, not in OnRender)
            if (_recordBtn != null)
            {
                _recordBtn.Position = new Vector2(Size.X - _recordBtn.Size.X - 8, (Size.Y - _recordBtn.Size.Y) * 0.5f);
                
                if (_animBtn != null)
                {
                    _animBtn.Position = new Vector2(_recordBtn.Position.X - _animBtn.Size.X - 4, _recordBtn.Position.Y);
                }
            }
            else if (_animBtn != null)
            {
                _animBtn.Position = new Vector2(Size.X - _animBtn.Size.X - 8, (Size.Y - _animBtn.Size.Y) * 0.5f);
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            // 1. Draw Background Gradient (Using Vector2.Zero as transform is pushed)
            Vector4 top = GradientTop;
            Vector4 bottom = GradientBottom;
            
            if (IsSelected)
            {
                top += new Vector4(0.05f, 0.1f, 0.2f, 0f);
                bottom += new Vector4(0.05f, 0.1f, 0.2f, 0f);
            }
            else if (_isHovered)
            {
                top += new Vector4(0.03f, 0.03f, 0.04f, 0f);
                bottom += new Vector4(0.03f, 0.03f, 0.04f, 0f);
            }

            renderer.DrawRectVerticalGradient(Vector2.Zero, Size, top, bottom, null);

            // 2. Draw Selection Overlay
            if (IsSelected)
            {
                renderer.DrawRect(Vector2.Zero, Size, SelectedColor, null);
            }

            // 3. Draw Track Color Accent (Left edge)
            renderer.DrawRect(Vector2.Zero, new Vector2(4, Size.Y), Track.TrackColor, null);

            // 4. Draw Text and Icon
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
                else if (Track is Cine3DSoundTrack)
                    renderer.DrawCircle(iconPos, 6, new Vector4(0.55f, 0.35f, 0.9f, 1.0f));
                else if (Track is CineSkeletalAnimTrack)
                    renderer.DrawRect(iconPos - new Vector2(5, 5), new Vector2(10, 10), new Vector4(0.3f, 0.85f, 0.55f, 1.0f), null);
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

                // Name
                font.DrawString(renderer, Track.Name, new Vector2(30, textY), 0.85f, Vector4.One);
            }

            // 4.5. Record Button Indicator (Red dot inside the button area)
            if (_recordBtn != null)
            {
                // Draw small red dot in the middle of record button area 
                renderer.DrawCircle(_recordBtn.Position + _recordBtn.Size * 0.5f, 4, new Vector4(1, 0.2f, 0.2f, 1));
            }

            // 5. Draw Borders
            renderer.DrawRect(new Vector2(0, Size.Y - 1), new Vector2(Size.X, 1), new Vector4(0f, 0f, 0f, 0.3f), null);
            renderer.DrawRect(Vector2.Zero, new Vector2(Size.X, 1), new Vector4(1f, 1f, 1f, 0.05f), null);

            base.OnRender(renderer, font);
        }

        public override void OnMouseDown(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton button)
        {
            if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left)
            {
                IsSelected = true;
                OnSelected?.Invoke();
            }
            base.OnMouseDown(button);
        }
    }
}
