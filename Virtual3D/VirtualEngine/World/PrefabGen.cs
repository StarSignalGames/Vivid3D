using OpenTK.Mathematics;
using System;
using System.Collections.Generic;
using Virtual3D.Draw;

namespace Virtual3D.World
{
    public static class PrefabGen
    {
        public static GraphNode? CreateFromType(ProceduralPrimitiveType type) => type switch
        {
            ProceduralPrimitiveType.Cube => CreateCube(),
            ProceduralPrimitiveType.Sphere => CreateSphere(),
            ProceduralPrimitiveType.Plane => CreatePlane(),
            ProceduralPrimitiveType.Torus => CreateTorus(),
            ProceduralPrimitiveType.Capsule => CreateCapsule(),
            ProceduralPrimitiveType.Pyramid => CreatePyramid(),
            _ => null
        };

        /// <summary>
        /// Rebuilds the procedural mesh on an existing node after scene load.
        /// Preserves custom materials when already assigned on the StaticMeshComponent.
        /// </summary>
        public static void RestoreProceduralMesh(GraphNode node)
        {
            if (node.ProceduralPrimitive == ProceduralPrimitiveType.None)
                return;

            var template = CreateFromType(node.ProceduralPrimitive);
            if (template == null)
                return;

            var templateSmc = template.GetComponent<StaticMeshComponent>();
            if (templateSmc?.Mesh == null)
                return;

            var smc = node.GetComponent<StaticMeshComponent>();
            if (smc == null)
            {
                smc = node.AddComponent<StaticMeshComponent>();
                smc.Material = new MaterialPBR();
            }

            smc.Mesh = templateSmc.Mesh;

            if (!string.IsNullOrEmpty(node.ProceduralRasterizerMaterialPath))
            {
                ProceduralMaterialPersistence.ApplySavedMaterial(node, smc);
                return;
            }

            if (!smc.HasCustomMaterial)
                smc.Material = templateSmc.Material ?? new MaterialPBR();
            else if (smc.Material == null)
                Console.WriteLine($"[PrefabGen] '{node.Name}' expects a custom material but none was restored.");
        }

        public static GraphNode CreateCube(float size = 1.0f)
        {
            float h = size * 0.5f;
            Vertex[] vertices = new Vertex[]
            {
                // Front
                new Vertex(new Vector3(-h, -h,  h), new Vector3( 0,  0,  1), new Vector2(0, 0), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( h, -h,  h), new Vector3( 0,  0,  1), new Vector2(1, 0), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( h,  h,  h), new Vector3( 0,  0,  1), new Vector2(1, 1), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3(-h,  h,  h), new Vector3( 0,  0,  1), new Vector2(0, 1), Vector3.UnitX, Vector4.One),
                // Back
                new Vertex(new Vector3( h, -h, -h), new Vector3( 0,  0, -1), new Vector2(0, 0), -Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3(-h, -h, -h), new Vector3( 0,  0, -1), new Vector2(1, 0), -Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3(-h,  h, -h), new Vector3( 0,  0, -1), new Vector2(1, 1), -Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( h,  h, -h), new Vector3( 0,  0, -1), new Vector2(0, 1), -Vector3.UnitX, Vector4.One),
                // Left
                new Vertex(new Vector3(-h, -h, -h), new Vector3(-1,  0,  0), new Vector2(0, 0), Vector3.UnitZ, Vector4.One),
                new Vertex(new Vector3(-h, -h,  h), new Vector3(-1,  0,  0), new Vector2(1, 0), Vector3.UnitZ, Vector4.One),
                new Vertex(new Vector3(-h,  h,  h), new Vector3(-1,  0,  0), new Vector2(1, 1), Vector3.UnitZ, Vector4.One),
                new Vertex(new Vector3(-h,  h, -h), new Vector3(-1,  0,  0), new Vector2(0, 1), Vector3.UnitZ, Vector4.One),
                // Right
                new Vertex(new Vector3( h, -h,  h), new Vector3( 1,  0,  0), new Vector2(0, 0), -Vector3.UnitZ, Vector4.One),
                new Vertex(new Vector3( h, -h, -h), new Vector3( 1,  0,  0), new Vector2(1, 0), -Vector3.UnitZ, Vector4.One),
                new Vertex(new Vector3( h,  h, -h), new Vector3( 1,  0,  0), new Vector2(1, 1), -Vector3.UnitZ, Vector4.One),
                new Vertex(new Vector3( h,  h,  h), new Vector3( 1,  0,  0), new Vector2(0, 1), -Vector3.UnitZ, Vector4.One),
                // Top
                new Vertex(new Vector3(-h,  h,  h), new Vector3( 0,  1,  0), new Vector2(0, 0), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( h,  h,  h), new Vector3( 0,  1,  0), new Vector2(1, 0), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( h,  h, -h), new Vector3( 0,  1,  0), new Vector2(1, 1), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3(-h,  h, -h), new Vector3( 0,  1,  0), new Vector2(0, 1), Vector3.UnitX, Vector4.One),
                // Bottom
                new Vertex(new Vector3(-h, -h, -h), new Vector3( 0, -1,  0), new Vector2(0, 0), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( h, -h, -h), new Vector3( 0, -1,  0), new Vector2(1, 0), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( h, -h,  h), new Vector3( 0, -1,  0), new Vector2(1, 1), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3(-h, -h,  h), new Vector3( 0, -1,  0), new Vector2(0, 1), Vector3.UnitX, Vector4.One)
            };

            uint[] indices = new uint[]
            {
                0, 1, 2,  0, 2, 3,
                4, 5, 6,  4, 6, 7,
                8, 9, 10, 8, 10, 11,
                12, 13, 14, 12, 14, 15,
                16, 17, 18, 16, 18, 19,
                20, 21, 22, 20, 22, 23
            };

            var node = new GraphNode();
            node.Name = "Cube";
            node.ProceduralPrimitive = ProceduralPrimitiveType.Cube;
            var meshComp = new StaticMeshComponent();
            meshComp.Mesh = new Mesh(vertices, indices);
            meshComp.Material = new MaterialPBR();
            node.AddComponent(meshComp);
            return node;
        }

        public static GraphNode CreateSphere(float radius = 0.5f, int segments = 32, int rings = 16)
        {
            List<Vertex> vertices = new List<Vertex>();
            List<uint> indices = new List<uint>();

            for (int r = 0; r <= rings; r++)
            {
                float phi = (float)Math.PI * r / rings;
                float sinPhi = (float)Math.Sin(phi);
                float cosPhi = (float)Math.Cos(phi);

                for (int s = 0; s <= segments; s++)
                {
                    float theta = (float)(2.0 * Math.PI * s / segments);
                    float sinTheta = (float)Math.Sin(theta);
                    float cosTheta = (float)Math.Cos(theta);

                    Vector3 normal = new Vector3(sinPhi * cosTheta, cosPhi, sinPhi * sinTheta);
                    Vector3 position = normal * radius;
                    Vector2 uv = new Vector2((float)s / segments, (float)r / rings);
                    Vector3 tangent = new Vector3(-sinTheta, 0, cosTheta);
                    tangent -= normal * Vector3.Dot(normal, tangent);
                    float tanLenSq = tangent.LengthSquared;
                    if (tanLenSq > 1e-10f)
                        tangent /= MathF.Sqrt(tanLenSq);
                    else
                        tangent = MathF.Abs(normal.Y) < 0.999f
                            ? Vector3.Normalize(Vector3.Cross(Vector3.UnitY, normal))
                            : Vector3.UnitX;

                    vertices.Add(new Vertex(position, normal, uv, tangent, Vector4.One));
                }
            }

            for (int r = 0; r < rings; r++)
            {
                for (int s = 0; s < segments; s++)
                {
                    uint i0 = (uint)(r * (segments + 1) + s);
                    uint i1 = i0 + 1;
                    uint i2 = (uint)((r + 1) * (segments + 1) + s);
                    uint i3 = i2 + 1;

                    indices.Add(i0); indices.Add(i1); indices.Add(i2);
                    indices.Add(i1); indices.Add(i3); indices.Add(i2);
                }
            }

            var node = new GraphNode();
            node.Name = "Sphere";
            node.ProceduralPrimitive = ProceduralPrimitiveType.Sphere;
            var meshComp = new StaticMeshComponent();
            meshComp.Mesh = new Mesh(vertices.ToArray(), indices.ToArray());
            meshComp.Material = new MaterialPBR();
            node.AddComponent(meshComp);
            return node;
        }
        public static GraphNode CreatePlane(float size = 1.0f)
        {
            float h = size * 0.5f;
            Vertex[] vertices = new Vertex[]
            {
                new Vertex(new Vector3(-h, 0, -h), new Vector3(0, 1, 0), new Vector2(0, 0), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( h, 0, -h), new Vector3(0, 1, 0), new Vector2(1, 0), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( h, 0,  h), new Vector3(0, 1, 0), new Vector2(1, 1), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3(-h, 0,  h), new Vector3(0, 1, 0), new Vector2(0, 1), Vector3.UnitX, Vector4.One)
            };
            // CCW when viewed from +Y so front faces match outward normals (Vulkan FrontFace=CCW).
            uint[] indices = new uint[] { 0, 2, 1,  0, 3, 2 };

            var node = new GraphNode { Name = "Plane", ProceduralPrimitive = ProceduralPrimitiveType.Plane };
            var meshComp = new StaticMeshComponent();
            meshComp.Mesh = new Mesh(vertices, indices);
            meshComp.Material = new MaterialPBR();
            node.AddComponent(meshComp);
            return node;
        }

        public static GraphNode CreateTorus(float rMajor = 0.8f, float rMinor = 0.2f, int radialSegments = 32, int tubularSegments = 16)
        {
            var vertices = new List<Vertex>();
            var indices = new List<uint>();

            for (int j = 0; j <= radialSegments; j++)
            {
                float u = (float)j / radialSegments * 2f * (float)Math.PI;
                float cosU = (float)Math.Cos(u);
                float sinU = (float)Math.Sin(u);

                for (int i = 0; i <= tubularSegments; i++)
                {
                    float v = (float)i / tubularSegments * 2f * (float)Math.PI;
                    float cosV = (float)Math.Cos(v);
                    float sinV = (float)Math.Sin(v);

                    Vector3 center = new Vector3(cosU * rMajor, 0, sinU * rMajor);
                    Vector3 position = new Vector3(
                        (rMajor + rMinor * cosV) * cosU,
                        rMinor * sinV,
                        (rMajor + rMinor * cosV) * sinU
                    );

                    Vector3 normal = Vector3.Normalize(position - center);
                    Vector3 tangent = new Vector3(-sinU, 0, cosU);
                    Vector2 uv = new Vector2((float)j / radialSegments, (float)i / tubularSegments);

                    vertices.Add(new Vertex(position, normal, uv, tangent, Vector4.One));
                }
            }

            for (int j = 0; j < radialSegments; j++)
            {
                for (int i = 0; i < tubularSegments; i++)
                {
                    uint a = (uint)(j * (tubularSegments + 1) + i);
                    uint b = (uint)((j + 1) * (tubularSegments + 1) + i);
                    uint c = b + 1;
                    uint d = a + 1;

                    // Match sphere winding: current → +tube → +ring (CCW from outside).
                    indices.Add(a); indices.Add(d); indices.Add(b);
                    indices.Add(d); indices.Add(c); indices.Add(b);
                }
            }

            var node = new GraphNode { Name = "Torus", ProceduralPrimitive = ProceduralPrimitiveType.Torus };
            var meshComp = new StaticMeshComponent();
            meshComp.Mesh = new Mesh(vertices.ToArray(), indices.ToArray());
            meshComp.Material = new MaterialPBR();
            node.AddComponent(meshComp);
            return node;
        }

        public static GraphNode CreateCapsule(float radius = 0.3f, float height = 1.0f, int segments = 32, int rings = 16)
        {
            List<Vertex> vertices = new List<Vertex>();
            List<uint> indices = new List<uint>();
            float halfHeight = height * 0.5f;

            for (int r = 0; r <= rings; r++)
            {
                float phi = (float)Math.PI * r / rings;
                float sinPhi = (float)Math.Sin(phi);
                float cosPhi = (float)Math.Cos(phi);

                for (int s = 0; s <= segments; s++)
                {
                    float theta = (float)(2.0 * Math.PI * s / segments);
                    float sinTheta = (float)Math.Sin(theta);
                    float cosTheta = (float)Math.Cos(theta);

                    Vector3 normal = new Vector3(sinPhi * cosTheta, cosPhi, sinPhi * sinTheta);
                    Vector3 position = normal * radius;
                    
                    if (position.Y > 0) position.Y += halfHeight;
                    else if (position.Y < 0) position.Y -= halfHeight;

                    Vector2 uv = new Vector2((float)s / segments, (float)r / rings);
                    Vector3 tangent = new Vector3(-sinTheta, 0, cosTheta);

                    vertices.Add(new Vertex(position, normal, uv, tangent, Vector4.One));
                }
            }

            for (int r = 0; r < rings; r++)
            {
                for (int s = 0; s < segments; s++)
                {
                    uint i0 = (uint)(r * (segments + 1) + s);
                    uint i1 = i0 + 1;
                    uint i2 = (uint)((r + 1) * (segments + 1) + s);
                    uint i3 = i2 + 1;

                    indices.Add(i0); indices.Add(i1); indices.Add(i2);
                    indices.Add(i1); indices.Add(i3); indices.Add(i2);
                }
            }

            var node = new GraphNode { Name = "Capsule", ProceduralPrimitive = ProceduralPrimitiveType.Capsule };
            var meshComp = new StaticMeshComponent();
            meshComp.Mesh = new Mesh(vertices.ToArray(), indices.ToArray());
            meshComp.Material = new MaterialPBR();
            node.AddComponent(meshComp);
            return node;
        }

        public static GraphNode CreatePyramid(float width = 1.0f, float height = 1.0f)
        {
            float w = width * 0.5f;
            float h = height * 0.5f;

            var vertices = new List<Vertex>();
            var indices = new List<uint>();

            void AddTriangle(Vector3 p0, Vector3 p1, Vector3 p2, Vector2 uv0, Vector2 uv1, Vector2 uv2)
            {
                Vector3 normal = Vector3.Normalize(Vector3.Cross(p1 - p0, p2 - p0));
                Vector3 tangent = Vector3.Normalize(p1 - p0);
                uint startIdx = (uint)vertices.Count;
                vertices.Add(new Vertex(p0, normal, uv0, tangent, Vector4.One));
                vertices.Add(new Vertex(p1, normal, uv1, tangent, Vector4.One));
                vertices.Add(new Vertex(p2, normal, uv2, tangent, Vector4.One));
                indices.Add(startIdx);
                indices.Add(startIdx + 1);
                indices.Add(startIdx + 2);
            }

            Vector3 apex = new Vector3(0, h, 0);
            Vector3 b00 = new Vector3(-w, -h,  w);
            Vector3 b10 = new Vector3( w, -h,  w);
            Vector3 b11 = new Vector3( w, -h, -w);
            Vector3 b01 = new Vector3(-w, -h, -w);

            AddTriangle(b00, b10, apex, new Vector2(0, 0), new Vector2(1, 0), new Vector2(0.5f, 1));
            AddTriangle(b10, b11, apex, new Vector2(0, 0), new Vector2(1, 0), new Vector2(0.5f, 1));
            AddTriangle(b11, b01, apex, new Vector2(0, 0), new Vector2(1, 0), new Vector2(0.5f, 1));
            AddTriangle(b01, b00, apex, new Vector2(0, 0), new Vector2(1, 0), new Vector2(0.5f, 1));

            AddTriangle(b01, b11, b10, new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1));
            AddTriangle(b01, b10, b00, new Vector2(0, 0), new Vector2(1, 1), new Vector2(0, 1));

            var node = new GraphNode { Name = "Pyramid", ProceduralPrimitive = ProceduralPrimitiveType.Pyramid };
            var meshComp = new StaticMeshComponent();
            meshComp.Mesh = new Mesh(vertices.ToArray(), indices.ToArray());
            meshComp.Material = new MaterialPBR();
            node.AddComponent(meshComp);
            return node;
        }

        /// <summary>
        /// First-person controller: physics capsule, head-height camera, WASD + mouse look in play mode.
        /// </summary>
        public static FPSController CreateFPSController(
            float radius = FPSController.DefaultRadius,
            float cylinderHeight = FPSController.DefaultCylinderHeight)
        {
            var controller = new FPSController
            {
                CapsuleRadius = radius,
                CapsuleCylinderHeight = cylinderHeight
            };
            controller.EnsureSetup();
            return controller;
        }

        public static CollisionBoxNode CreateCollisionBox(float size = 1.0f)
        {
            float half = MathF.Max(0.05f, size * 0.5f);
            return new CollisionBoxNode
            {
                HalfExtents = new Vector3(half)
            };
        }

        /// <summary>
        /// Infinite water surface (<see cref="WaterComponent"/>) that follows the camera in XZ.
        /// </summary>
        public static GraphNode CreateWaterPlane()
        {
            var node = new GraphNode { Name = "Water Plane" };
            var water = node.AddComponent<WaterComponent>();
            water.Infinite = true;
            water.Width = 2000f;
            water.Depth = 2000f;
            water.Subdivisions = 128;
            water.RegenerateMesh();
            return node;
        }
    }
}
