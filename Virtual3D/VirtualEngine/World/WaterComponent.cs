using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.World;
using OpenTK.Mathematics;
using System;
using System.ComponentModel;
using Virtual3D.UI;

namespace Virtual3D.World
{
    public class WaterComponent : NodeComponent
    {
        private Mesh? _mesh;
        private MaterialWater? _material;
        private float _time = 0.0f;

        [ShowInEditor]
        [Category("Water")]
        public float Width { get; set; } = 20.0f;

        [ShowInEditor]
        [Category("Water")]
        public float Depth { get; set; } = 20.0f;

        [ShowInEditor]
        [Category("Water")]
        public int Subdivisions { get; set; } = 50;

        [Browsable(false)]
        public MaterialWater? Material => _material;

        public WaterComponent()
        {
            Name = "Water System";
            Queue = RenderQueue.Transparent;
            Subdivisions = 150; 
            Width = 100.0f;
            Depth = 100.0f;
        }

        public override void OnAttach()
        {
            base.OnAttach();
            _material = new MaterialWater();
            RegenerateMesh();
        }

        public void RegenerateMesh()
        {
            _mesh?.Dispose();

            int xVertices = Subdivisions + 1;
            int zVertices = Subdivisions + 1;
            Vertex[] vertices = new Vertex[xVertices * zVertices];
            uint[] indices = new uint[Subdivisions * Subdivisions * 6];

            float xStep = Width / Subdivisions;
            float zStep = Depth / Subdivisions;

            for (int z = 0; z <= Subdivisions; z++)
            {
                for (int x = 0; x <= Subdivisions; x++)
                {
                    int i = z * xVertices + x;
                    float xPos = x * xStep - Width / 2;
                    float zPos = z * zStep - Depth / 2;

                    Vector2 uv = new Vector2((float)x / Subdivisions, (float)z / Subdivisions);

                    vertices[i] = new Vertex(
                        new Vector3(xPos, 0, zPos),
                        Vector3.UnitY,
                        uv,
                        Vector3.UnitX,
                        Vector4.One
                    );
                }
            }

            int index = 0;
            for (int z = 0; z < Subdivisions; z++)
            {
                for (int x = 0; x < Subdivisions; x++)
                {
                    int root = z * xVertices + x;
                    indices[index++] = (uint)root;
                    indices[index++] = (uint)(root + xVertices);
                    indices[index++] = (uint)(root + 1);

                    indices[index++] = (uint)(root + 1);
                    indices[index++] = (uint)(root + xVertices);
                    indices[index++] = (uint)(root + xVertices + 1);
                }
            }

            _mesh = new Mesh(vertices, indices);
        }

        public override void OnUpdate(float dt)
        {
            base.OnUpdate(dt);
            _time += dt;
            if (_material != null)
            {
                _material.Time = _time;
            }
        }

        public override void OnRender()
        {
            if (Renderer.IsShadowPass) return;
            if (_mesh == null || _material == null || Owner == null || !IsVisible) return;

            Matrix4 model = Owner.WorldMatrix;
            Matrix4 view = Renderer.ViewMatrix;
            Matrix4 projection = Renderer.ProjectionMatrix;

            _material.Apply(model, view, projection, Owner.PrevWorldMatrix);
            _mesh.Draw();
        }

        public override void OnDestroy()
        {
            _mesh?.Dispose();
            base.OnDestroy();
        }
    }
}
