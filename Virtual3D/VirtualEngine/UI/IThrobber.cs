using OpenTK.Mathematics;
using Virtual3D.Draw;
using System;
using System.ComponentModel;

namespace Virtual3D.UI
{
    public class IThrobber : UIControl
    {
        [ShowInEditor]
        [Category("Appearance")]
        public float SpinSpeed { get; set; } = 350.0f;

        [ShowInEditor]
        [Category("Appearance")]
        [Range(0.5f, 16f)]
        public float Thickness { get; set; } = 3.0f;

        [ShowInEditor]
        [Category("Appearance")]
        public int Segments { get; set; } = 32;

        [ShowInEditor]
        [Category("Appearance")]
        [Range(0f, 180f)]
        public float GapAngle { get; set; } = 60.0f;
        
        private float _rotation = 0f;

        public override Vector2 DefaultSize => new Vector2(32, 32);

        public IThrobber()
        {
            Size = DefaultSize;
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            _rotation += SpinSpeed * (float)args.Time;
            if (_rotation > 360f) _rotation -= 360f;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            base.OnRender(renderer, font);
            
            // local center (relative to Vector2.Zero)
            Vector2 center = Size * 0.5f;
            float radius = Math.Min(Size.X, Size.Y) * 0.5f - Thickness;

            // Draw spinning arc
            int drawSegments = Segments - (int)(Segments * (GapAngle / 360f));
            float step = (360f - GapAngle) / (float)drawSegments;
            
            for (int i = 0; i < drawSegments; i++)
            {
                float a1 = MathHelper.DegreesToRadians(_rotation + i * step);
                float a2 = MathHelper.DegreesToRadians(_rotation + (i + 1) * step);

                Vector2 p1 = center + new Vector2((float)Math.Cos(a1), (float)Math.Sin(a1)) * radius;
                Vector2 p2 = center + new Vector2((float)Math.Cos(a2), (float)Math.Sin(a2)) * radius;

                renderer.DrawLine(p1, p2, TextColor, Thickness);
            }
        }
    }
}
