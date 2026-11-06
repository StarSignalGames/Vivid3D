using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.World;
using OpenTK.Mathematics;
using System;

namespace Virtual3D.UI
{
    public class I3DView : UIControl
    {
        public GameGraph Graph { get; }
        protected RenderTarget2D? _rt;
        public float FOV { get; set; } = 45.0f;
        public float Near { get; set; } = 0.1f;
        public float Far { get; set; } = 100.0f;
        public Vector3 CameraPosition { get; set; } = new Vector3(0, 2, 5);
        public Vector3 CameraTarget { get; set; } = Vector3.Zero;

        public I3DView()
        {
            Graph = new GameGraph();
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            base.OnRender(renderer, font);

            if (Size.X <= 0 || Size.Y <= 0) return;

            // 1. Flush any existing 2D/UI batch before switching to 3D
            renderer.Flush();
            
            if (EngineDiagnostics.EnableConsoleProfiling && Renderer.FrameCount % 60 == 0)
            {
                Console.WriteLine($"[I3DView] OnRender: Size={Size} | GraphRoots={Graph.Roots.Count}");
            }

            // 2. Manage RenderTarget
            if (_rt == null || _rt.Width != (int)Size.X || _rt.Height != (int)Size.Y)
            {
                _rt?.Dispose();
                _rt = new RenderTarget2D((int)Size.X, (int)Size.Y);
            }

            // 3. Backup and Setup 3D State
            Matrix4 savedView = Renderer.ViewMatrix;
            Matrix4 savedProj = Renderer.ProjectionMatrix;
            Vector3 savedCamPos = Renderer.CameraPosition;

            float aspect = Size.X / Size.Y;
            
            Renderer.ViewMatrix = Matrix4.LookAt(CameraPosition, CameraTarget, Vector3.UnitY);
            Renderer.ProjectionMatrix = Matrix4.CreatePerspectiveFieldOfView(MathHelper.DegreesToRadians(FOV), aspect, Near, Far);
            Renderer.CameraPosition = CameraPosition;

            // 4. Render Scene
            Renderer.RenderScene(Graph, _rt);

            // 5. Restore State (Optional but safer as other UI elements might rely on global state?)
            // Actually, most UI elements don't care about Renderer.ViewMatrix, but other 3D views might.
            Renderer.ViewMatrix = savedView;
            Renderer.ProjectionMatrix = savedProj;
            Renderer.CameraPosition = savedCamPos;

            // 6. Draw resulting FBO to screen
            renderer.DrawFBOToScreen(_rt, Vector2.Zero, Size);
        }

        public override void Dispose()
        {
            base.Dispose();
            _rt?.Dispose();
            Graph.Clear();
        }
    }
}
