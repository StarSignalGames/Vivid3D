using OpenTK.Mathematics;

namespace Virtual3D.World
{
    public class GameCamera
    {
        public Vector2 Position { get; set; }
        public float Rotation { get; set; }
        public float Scale { get; set; }

        public GameCamera()
        {
            Position = Vector2.Zero;
            Rotation = 0.0f;
            Scale = 1.0f;
        }
    }
}
