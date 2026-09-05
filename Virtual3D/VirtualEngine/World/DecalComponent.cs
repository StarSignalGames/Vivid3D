using System;
using System.Collections.Generic;
using System.ComponentModel;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>
    /// Mesh-projected decal: albedo (+ optional normal) stamped onto a surface-conforming mesh.
    /// Mesh vertex data is stored on this component and rebuilt into a <see cref="StaticMeshComponent"/> on load.
    /// </summary>
    public class DecalComponent : NodeComponent
    {
        public const float DefaultSize = 1f;
        public const float NormalBias = 0.004f;

        private string _albedoPath = "";
        private string _normalPath = "";
        private float _size = DefaultSize;

        [ShowInEditor]
        [Category("Decal")]
        [DisplayName("Albedo Path")]
        public string AlbedoPath
        {
            get => _albedoPath;
            set
            {
                _albedoPath = value ?? "";
                ApplyMaterial();
            }
        }

        [ShowInEditor]
        [Category("Decal")]
        [DisplayName("Normal Path")]
        public string NormalPath
        {
            get => _normalPath;
            set
            {
                _normalPath = value ?? "";
                ApplyMaterial();
            }
        }

        [ShowInEditor]
        [Category("Decal")]
        [DisplayName("Size")]
        public float Size
        {
            get => _size;
            set => _size = MathF.Max(0.01f, value);
        }

        [Browsable(false)]
        public Vector3 Center { get; set; }

        [Browsable(false)]
        public Vector3 ProjectionNormal { get; set; } = Vector3.UnitY;

        [Browsable(false)]
        public Vector3 ProjectionTangent { get; set; } = Vector3.UnitX;

        /// <summary>Interleaved xyz positions in local decal space.</summary>
        [Browsable(false)]
        public float[]? MeshPositions { get; set; }

        [Browsable(false)]
        public float[]? MeshNormals { get; set; }

        [Browsable(false)]
        public float[]? MeshUVs { get; set; }

        [Browsable(false)]
        public float[]? MeshTangents { get; set; }

        [Browsable(false)]
        public int[]? MeshIndices { get; set; }

        public DecalComponent()
        {
            Name = "Decal";
            Category = "Rendering";
        }

        public override void OnAttach()
        {
            base.OnAttach();
            RebuildVisual();
        }

        /// <summary>
        /// Creates a painted decal by OBB-clipping nearby mesh triangles into a conforming stamp
        /// so the decal wraps hard edges without screen-space smear.
        /// </summary>
        public static GraphNode? CreatePaintedDecal(
            GameGraph graph,
            CameraComponent camera,
            Vector2 viewportSize,
            Vector2 centerScreen,
            string albedoPath,
            string? normalPath,
            float size,
            IEnumerable<GraphNode>? ignoreNodes)
        {
            if (graph == null || camera == null || string.IsNullOrWhiteSpace(albedoPath))
                return null;

            if (!DecalMeshProjector.TryProjectFromScreen(
                    graph, camera, viewportSize, centerScreen, size, NormalBias, ignoreNodes,
                    out Vertex[] verts, out uint[] inds,
                    out Vector3 center, out Vector3 normal, out Vector3 tangent, out Vector3 bitangent))
                return null;

            var node = new GraphNode { Name = "Decal" };
            node.LocalPosition = center;
            node.LocalRotation = DecalMeshProjector.BuildBasisMatrix(tangent, normal, bitangent);
            node.LocalScale = Vector3.One;

            var decal = new DecalComponent
            {
                Center = center,
                ProjectionNormal = normal,
                ProjectionTangent = tangent,
                Size = size,
                AlbedoPath = albedoPath ?? "",
                NormalPath = normalPath ?? ""
            };
            decal.StoreMesh(verts, inds);
            node.AddComponent(decal);
            return node;
        }

        public void StoreMesh(Vertex[] verts, uint[] inds)
        {
            int n = verts.Length;
            MeshPositions = new float[n * 3];
            MeshNormals = new float[n * 3];
            MeshUVs = new float[n * 2];
            MeshTangents = new float[n * 3];
            for (int i = 0; i < n; i++)
            {
                MeshPositions[i * 3] = verts[i].Position.X;
                MeshPositions[i * 3 + 1] = verts[i].Position.Y;
                MeshPositions[i * 3 + 2] = verts[i].Position.Z;
                UnpackNormal(verts[i].PackedNormal, out Vector3 nn);
                MeshNormals[i * 3] = nn.X;
                MeshNormals[i * 3 + 1] = nn.Y;
                MeshNormals[i * 3 + 2] = nn.Z;
                MeshUVs[i * 2] = verts[i].UV.X;
                MeshUVs[i * 2 + 1] = verts[i].UV.Y;
                UnpackNormal(verts[i].PackedTangent, out Vector3 tt);
                MeshTangents[i * 3] = tt.X;
                MeshTangents[i * 3 + 1] = tt.Y;
                MeshTangents[i * 3 + 2] = tt.Z;
            }

            MeshIndices = new int[inds.Length];
            for (int i = 0; i < inds.Length; i++)
                MeshIndices[i] = (int)inds[i];
        }

        public void RebuildVisual()
        {
            if (Owner == null)
                return;

            var meshComp = Owner.GetComponent<StaticMeshComponent>();
            if (meshComp == null)
            {
                meshComp = new StaticMeshComponent();
                Owner.AddComponent(meshComp);
            }

            meshComp.CastShadows = false;
            meshComp.ModelPath = null;
            meshComp.HasCustomMaterial = true;

            if (TryBuildMesh(out Mesh? mesh) && mesh != null)
            {
                // Do NOT set ExcludeFromShadows — that flag also skips main-pass mesh
                // registration in VulkanRasterManager.GetOrRegisterMeshGlobal.
                meshComp.Mesh = mesh;
            }

            ApplyMaterial(meshComp);
        }

        public void ApplyMaterial(StaticMeshComponent? meshComp = null)
        {
            if (Owner == null)
                return;
            meshComp ??= Owner.GetComponent<StaticMeshComponent>();
            if (meshComp == null)
                return;

            var mat = meshComp.Material as MaterialPBR ?? new MaterialPBR();
            mat.AlbedoColor = Vector4.One;
            mat.Metallic = 0f;
            mat.Roughness = 1f;
            mat.DisableCulling = true;

            if (!string.IsNullOrWhiteSpace(_albedoPath))
            {
                string path = ResourceManager.NormalizePath(_albedoPath);
                mat.AlbedoMap = ResourceManager.LoadTexture(path);
                _albedoPath = path;
                // Particle/FX PNGs sometimes store opacity only in RGB (alpha = 0).
                // Force opaque albedo factor so cutout doesn't discard the whole mesh.
                if (mat.AlbedoMap != null)
                    mat.AlbedoColor = new Vector4(1f, 1f, 1f, 1f);
            }
            else
            {
                mat.AlbedoMap = null;
            }

            if (!string.IsNullOrWhiteSpace(_normalPath))
            {
                string path = ResourceManager.NormalizePath(_normalPath);
                mat.NormalMap = ResourceManager.LoadTexture(path);
                _normalPath = path;
            }
            else
            {
                mat.NormalMap = GameManager.BlankNormal;
            }

            meshComp.Material = mat;
            meshComp.HasCustomMaterial = true;
        }

        private bool TryBuildMesh(out Mesh? mesh)
        {
            mesh = null;
            if (MeshPositions == null || MeshIndices == null || MeshPositions.Length < 9 || MeshIndices.Length < 3)
                return false;

            int vertCount = MeshPositions.Length / 3;
            var verts = new Vertex[vertCount];
            for (int i = 0; i < vertCount; i++)
            {
                Vector3 pos = new(
                    MeshPositions[i * 3],
                    MeshPositions[i * 3 + 1],
                    MeshPositions[i * 3 + 2]);
                Vector3 nrm = Vector3.UnitY;
                if (MeshNormals != null && MeshNormals.Length >= (i + 1) * 3)
                {
                    nrm = new Vector3(MeshNormals[i * 3], MeshNormals[i * 3 + 1], MeshNormals[i * 3 + 2]);
                    if (nrm.LengthSquared < 1e-10f) nrm = Vector3.UnitY;
                    else nrm.Normalize();
                }
                Vector2 uv = Vector2.Zero;
                if (MeshUVs != null && MeshUVs.Length >= (i + 1) * 2)
                    uv = new Vector2(MeshUVs[i * 2], MeshUVs[i * 2 + 1]);
                Vector3 tan = Vector3.UnitX;
                if (MeshTangents != null && MeshTangents.Length >= (i + 1) * 3)
                {
                    tan = new Vector3(MeshTangents[i * 3], MeshTangents[i * 3 + 1], MeshTangents[i * 3 + 2]);
                    if (tan.LengthSquared < 1e-10f) tan = Vector3.UnitX;
                    else tan.Normalize();
                }
                verts[i] = new Vertex(pos, nrm, uv, tan, Vector4.One);
            }

            var inds = new uint[MeshIndices.Length];
            for (int i = 0; i < MeshIndices.Length; i++)
                inds[i] = (uint)MeshIndices[i];

            mesh = new Mesh(verts, inds);
            return true;
        }

        private static void UnpackNormal(uint packed, out Vector3 n)
        {
            float x = ((packed & 1023u) / 1023f) * 2f - 1f;
            float y = (((packed >> 10) & 1023u) / 1023f) * 2f - 1f;
            float z = (((packed >> 20) & 1023u) / 1023f) * 2f - 1f;
            n = new Vector3(x, y, z);
            if (n.LengthSquared > 1e-10f)
                n.Normalize();
            else
                n = Vector3.UnitY;
        }
    }
}
