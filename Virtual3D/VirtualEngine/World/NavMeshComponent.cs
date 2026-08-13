using OpenTK.Mathematics;
using OpenTK.Graphics.OpenGL4;
using Virtual3D.Draw;

namespace Virtual3D.World
{
    public class NavMeshComponent : NodeComponent
    {
        public Mesh? Mesh { get; set; }
        public Mesh? BoundaryMesh { get; set; }
        public MaterialSimple? Material { get; set; }

        public NavMeshComponent()
        {
            Queue = RenderQueue.Transparent;
        }

        public override void OnRender()
        {
            if (Mesh == null || Material == null || Owner == null) return;

            // 1. Solid Faces Pass
            GL.Enable(EnableCap.PolygonOffsetFill);
            GL.PolygonOffset(-1.0f, -1.0f);
            
            Material.Apply(Owner.WorldMatrix, Renderer.ViewMatrix, Renderer.ProjectionMatrix, Matrix4.Identity);
            Mesh.Draw();
            GL.Disable(EnableCap.PolygonOffsetFill);

            // 2. Darker Boundary Outline Pass
            if (BoundaryMesh != null)
            {
                GL.LineWidth(6.0f);
                GL.Enable(EnableCap.LineSmooth);
                GL.Hint(HintTarget.LineSmoothHint, HintMode.Nicest);
                
                Vector4 originalColor = Material.Color;
                Material.Color = new Vector4(originalColor.Xyz * 0.4f, 1.0f);
                
                Material.Apply(Owner.WorldMatrix, Renderer.ViewMatrix, Renderer.ProjectionMatrix, Matrix4.Identity);
                BoundaryMesh.Draw();
                
                Material.Color = originalColor;
                GL.Disable(EnableCap.LineSmooth);
            }
        }
    }
}
