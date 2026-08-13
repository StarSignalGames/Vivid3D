using Virtual3D.Draw;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    public interface IUpscaler
    {
        string Name { get; }
        void Initialize(int width, int height);
        bool Upscale(RenderTarget2D input, RenderTarget2D velocity, RenderTarget2D depth, RenderTarget2D output, Vector2 jitter);
        void Resize(int width, int height, int renderW = 0, int renderH = 0);
        void WaitForGpuComplete(int frameIdx);
        void Dispose();
    }
}
