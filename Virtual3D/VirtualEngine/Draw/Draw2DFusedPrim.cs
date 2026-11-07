using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    /// <summary>
    /// One rectangle or quad recorded into a fused command (see Draw2DCommands.DrawFused). The fields hold the
    /// arguments of the state routine that executes it, already resolved by Draw2D (texture id, thin-stroke
    /// compensation), so running the fused command gives the same vertices as the separate calls would.
    /// </summary>
    public struct Draw2DFusedPrim
    {
        public const int KindRectGradient = 0;
        public const int KindRectRotated = 1;
        public const int KindQuad = 2;
        /// <summary>Chamfer box drawn as one shape quad: fill C0, edge C1, cut E, edge thickness F.</summary>
        public const int KindChamfer = 3;

        public int Kind;
        public int Blend;
        public ulong Tex;
        /// <summary>Rect: position x, y, size x, y. Quad: points p1..p4 as (A,B),(C,D),(E,F),(G,H).</summary>
        public float A, B, C, D, E, F, G, H;
        /// <summary>Rotated rect: rotation (E), origin (F, G).</summary>
        public Vector4 C0, C1;
        public float U0, V0, U1, V1;
    }
}
