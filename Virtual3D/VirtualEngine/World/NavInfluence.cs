using OpenTK.Mathematics;

namespace Virtual3D.World
{
    public class NavInfluence
    {
        public Vector3 Position { get; set; }
        public float Radius { get; set; } = 5.0f;
        public float Strength { get; set; } = 1.0f; // Positive attracts, Negative repels

        public NavInfluence() { }
        public NavInfluence(Vector3 pos, float radius, float strength)
        {
            Position = pos;
            Radius = radius;
            Strength = strength;
        }

        public float GetInfluenceAt(Vector3 point)
        {
            float dist = (point - Position).Length;
            if (dist >= Radius) return 0;

            // Simple linear falloff
            float factor = 1.0f - (dist / Radius);
            return Strength * factor;
        }
    }
}
