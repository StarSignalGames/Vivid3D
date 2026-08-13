using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Rebuilds smooth normals and MikkTSpace-style tangents from indexed triangle geometry.
    /// Matches what Assimp's CalculateTangentSpace produces for FBX imports.
    /// </summary>
    public static class MeshTangentSpace
    {
        public static void Recalculate(Vertex[] vertices, uint[] indices, bool rebuildNormals = true)
        {
            if (vertices == null || vertices.Length == 0 || indices == null || indices.Length < 3)
                return;

            int vertCount = vertices.Length;
            var normalAccum = new Vector3[vertCount];
            var tangentAccum = new Vector3[vertCount];
            var tangentWeight = new float[vertCount];
            var normals = new Vector3[vertCount];

            if (rebuildNormals)
            {
                for (int i = 0; i + 2 < indices.Length; i += 3)
                {
                    int i0 = (int)indices[i];
                    int i1 = (int)indices[i + 1];
                    int i2 = (int)indices[i + 2];
                    if ((uint)i0 >= vertCount || (uint)i1 >= vertCount || (uint)i2 >= vertCount)
                        continue;

                    Vector3 p0 = vertices[i0].Position;
                    Vector3 p1 = vertices[i1].Position;
                    Vector3 p2 = vertices[i2].Position;

                    Vector3 e1 = p1 - p0;
                    Vector3 e2 = p2 - p0;
                    Vector3 faceNormal = Vector3.Cross(e1, e2);
                    float faceArea = faceNormal.Length;
                    if (faceArea < 1e-12f)
                        continue;

                    faceNormal /= faceArea;
                    normalAccum[i0] += faceNormal * faceArea;
                    normalAccum[i1] += faceNormal * faceArea;
                    normalAccum[i2] += faceNormal * faceArea;
                }

                for (int v = 0; v < vertCount; v++)
                {
                    if (normalAccum[v].LengthSquared > 1e-12f)
                        normals[v] = normalAccum[v].Normalized();
                    else
                        normals[v] = Vector3.UnitY;
                }
            }
            else
            {
                for (int v = 0; v < vertCount; v++)
                    normals[v] = UnpackNormal(vertices[v].PackedNormal);
            }

            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                int i0 = (int)indices[i];
                int i1 = (int)indices[i + 1];
                int i2 = (int)indices[i + 2];
                if ((uint)i0 >= vertCount || (uint)i1 >= vertCount || (uint)i2 >= vertCount)
                    continue;

                Vector3 p0 = vertices[i0].Position;
                Vector3 p1 = vertices[i1].Position;
                Vector3 p2 = vertices[i2].Position;

                Vector2 uv0 = vertices[i0].UV;
                Vector2 uv1 = vertices[i1].UV;
                Vector2 uv2 = vertices[i2].UV;

                Vector3 e1 = p1 - p0;
                Vector3 e2 = p2 - p0;
                Vector2 deltaUV1 = uv1 - uv0;
                Vector2 deltaUV2 = uv2 - uv0;

                float denom = deltaUV1.X * deltaUV2.Y - deltaUV2.X * deltaUV1.Y;
                Vector3 tangent;
                if (MathF.Abs(denom) > 1e-8f)
                {
                    float inv = 1.0f / denom;
                    tangent = new Vector3(
                        inv * (deltaUV2.Y * e1.X - deltaUV1.Y * e2.X),
                        inv * (deltaUV2.Y * e1.Y - deltaUV1.Y * e2.Y),
                        inv * (deltaUV2.Y * e1.Z - deltaUV1.Y * e2.Z));
                }
                else
                {
                    tangent = OrthogonalTangent(normals[i0]);
                }

                Vector3 e1x2 = Vector3.Cross(e1, e2);
                float weight = e1x2.Length;
                if (weight < 1e-12f)
                    continue;

                AccumulateTangent(i0, tangent, normals[i0], weight, tangentAccum, tangentWeight);
                AccumulateTangent(i1, tangent, normals[i1], weight, tangentAccum, tangentWeight);
                AccumulateTangent(i2, tangent, normals[i2], weight, tangentAccum, tangentWeight);
            }

            for (int v = 0; v < vertCount; v++)
            {
                Vector3 n = normals[v];
                Vector3 t;
                if (tangentWeight[v] > 1e-8f)
                    t = tangentAccum[v] / tangentWeight[v];
                else
                    t = OrthogonalTangent(n);

                t = Orthogonalize(t, n);
                if (t.LengthSquared < 1e-12f)
                    t = OrthogonalTangent(n);

                vertices[v] = new Vertex(vertices[v].Position, n, vertices[v].UV, t, Vector4.One);
            }
        }

        private static Vector3 UnpackNormal(uint packed)
        {
            float x = ((packed & 1023u) / 1023.0f) * 2.0f - 1.0f;
            float y = (((packed >> 10) & 1023u) / 1023.0f) * 2.0f - 1.0f;
            float z = (((packed >> 20) & 1023u) / 1023.0f) * 2.0f - 1.0f;
            var n = new Vector3(x, y, z);
            return n.LengthSquared > 1e-12f ? n.Normalized() : Vector3.UnitY;
        }

        private static void AccumulateTangent(
            int index,
            Vector3 tangent,
            Vector3 normal,
            float weight,
            Vector3[] tangentAccum,
            float[] tangentWeight)
        {
            Vector3 ortho = Orthogonalize(tangent, normal);
            if (ortho.LengthSquared < 1e-12f)
                return;

            tangentAccum[index] += ortho * weight;
            tangentWeight[index] += weight;
        }

        private static Vector3 Orthogonalize(Vector3 tangent, Vector3 normal)
        {
            Vector3 n = normal.Normalized();
            return tangent - n * Vector3.Dot(n, tangent);
        }

        private static Vector3 OrthogonalTangent(Vector3 normal)
        {
            Vector3 n = normal.Normalized();
            Vector3 t = Vector3.Cross(n, Vector3.UnitY);
            if (t.LengthSquared < 1e-8f)
                t = Vector3.Cross(n, Vector3.UnitX);
            return t.Normalized();
        }
    }
}
