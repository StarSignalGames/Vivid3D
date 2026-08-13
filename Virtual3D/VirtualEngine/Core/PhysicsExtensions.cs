using OpenTK.Mathematics;
using nkast.Aether.Physics2D.Common;
using System.Collections.Generic;
namespace Virtual3D.Core
{
    public enum PhysicsKind
    {
        Rect,
        Triangulated,
        Sphere
    }

    public enum GameSpace
    {
        World,
        Local
    }

    public enum LookType
    {
        Direct,
        Physics
    }

    public static class PhysicsExtensions
    {
        public static nkast.Aether.Physics2D.Common.Vector2 ToAether(this OpenTK.Mathematics.Vector2 v)
        {
            return new nkast.Aether.Physics2D.Common.Vector2(v.X, v.Y);
        }

        public static OpenTK.Mathematics.Vector2 ToOpenTK(this nkast.Aether.Physics2D.Common.Vector2 v)
        {
            return new OpenTK.Mathematics.Vector2(v.X, v.Y);
        }

        public static Vertices ToAetherVertices(this IEnumerable<OpenTK.Mathematics.Vector2> vertices)
        {
            var result = new Vertices();
            foreach (var v in vertices)
            {
                result.Add(v.ToAether());
            }
            return result;
        }
    }
}
