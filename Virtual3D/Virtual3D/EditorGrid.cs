using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Draw;

namespace VirtualEditor
{
    public class EditorGrid
    {
        private Mesh? _mesh;

        public Mesh? GetMesh()
        {
            if (_mesh == null)
            {
                Initialize();
            }
            return _mesh;
        }

        public void Initialize()
        {
            if (_mesh != null) return;

            var vertices = new List<Vertex>();
            var indices = new List<uint>();

            float thickness = 0.015f;
            float halfThickness = thickness * 0.5f;

            // Sleek grid colors for light and dark lines
            Vector4 lightColor = new Vector4(0.35f, 0.35f, 0.35f, 1.0f);
            Vector4 darkColor = new Vector4(0.15f, 0.15f, 0.15f, 1.0f);

            // Lines along Z (constant X)
            for (int x = -25; x <= 25; x++)
            {
                Vector4 color = (x % 2 == 0) ? lightColor : darkColor;
                Vector3 min = new Vector3(x - halfThickness, -0.005f, -25.0f);
                Vector3 max = new Vector3(x + halfThickness, 0.005f, 25.0f);
                AddBox(vertices, indices, min, max, color);
            }

            // Lines along X (constant Z)
            for (int z = -25; z <= 25; z++)
            {
                Vector4 color = (z % 2 == 0) ? lightColor : darkColor;
                Vector3 min = new Vector3(-25.0f, -0.005f, z - halfThickness);
                Vector3 max = new Vector3(25.0f, 0.005f, z + halfThickness);
                AddBox(vertices, indices, min, max, color);
            }

            _mesh = new Mesh(vertices.ToArray(), indices.ToArray());
            _mesh.ExcludeFromShadows = true;
        }

        private void AddBox(List<Vertex> vertices, List<uint> indices, Vector3 min, Vector3 max, Vector4 color)
        {
            uint baseIndex = (uint)vertices.Count;

            // 8 corners
            vertices.Add(new Vertex(new Vector3(min.X, min.Y, max.Z), Vector3.UnitY, Vector2.Zero, Vector3.UnitX, color));
            vertices.Add(new Vertex(new Vector3(max.X, min.Y, max.Z), Vector3.UnitY, Vector2.Zero, Vector3.UnitX, color));
            vertices.Add(new Vertex(new Vector3(max.X, max.Y, max.Z), Vector3.UnitY, Vector2.Zero, Vector3.UnitX, color));
            vertices.Add(new Vertex(new Vector3(min.X, max.Y, max.Z), Vector3.UnitY, Vector2.Zero, Vector3.UnitX, color));
            vertices.Add(new Vertex(new Vector3(min.X, min.Y, min.Z), Vector3.UnitY, Vector2.Zero, Vector3.UnitX, color));
            vertices.Add(new Vertex(new Vector3(min.X, max.Y, min.Z), Vector3.UnitY, Vector2.Zero, Vector3.UnitX, color));
            vertices.Add(new Vertex(new Vector3(max.X, max.Y, min.Z), Vector3.UnitY, Vector2.Zero, Vector3.UnitX, color));
            vertices.Add(new Vertex(new Vector3(max.X, min.Y, min.Z), Vector3.UnitY, Vector2.Zero, Vector3.UnitX, color));

            uint[] boxIndices = new uint[]
            {
                0, 1, 2, 2, 3, 0, // Front
                4, 5, 6, 6, 7, 4, // Back
                3, 2, 6, 6, 5, 3, // Top
                0, 4, 7, 7, 1, 0, // Bottom
                1, 7, 6, 6, 2, 1, // Right
                4, 0, 3, 3, 5, 4  // Left
            };

            foreach (var idx in boxIndices)
            {
                indices.Add(baseIndex + idx);
            }
        }
    }
}
