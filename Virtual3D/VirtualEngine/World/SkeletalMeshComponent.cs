using Virtual3D.Draw;
using OpenTK.Mathematics;
using System;
using System.Collections.Generic;
using Virtual3D.Core;
using System.ComponentModel;
using Virtual3D.UI;

namespace Virtual3D.World
{
    public class SkeletalMeshComponent : NodeComponent
    {
        [Browsable(false)]
        public Mesh? Mesh { get; set; }

        [ShowInEditor]
        [Category("Materials")]
        [DisplayName("Custom Rasterizer")]
        [Description("Optional .cs material override for deferred / raster rendering.")]
        public Material? Material
        {
            get => _material;
            set
            {
                _material = value;
                // Script .cs materials always count as custom. Do not clear HasCustomMaterial
                // for inline PBR edits — MaterialEditNotify / scene load own that flag.
                if (value == null)
                    HasCustomMaterial = false;
                else if (ProceduralMaterialPersistence.IsScriptMaterial(value))
                    HasCustomMaterial = true;
                ProceduralMaterialPersistence.SyncNodePath(Owner, value);
            }
        }

        private Material? _material;

        [Browsable(false)]
        public bool HasCustomMaterial { get; set; }
        
        [ShowInEditor]
        [Category("Mesh Reference")]
        public string? ModelPath { get; set; }

        [Browsable(false)]
        [Category("Mesh Reference")]
        public int MeshIndex { get; set; }

        [ShowInEditor]
        [Category("Materials")]
        [DisplayName("Custom Raytraced Material")]
        [Description("Optional .cs material override for ray-traced rendering (chit shader).")]
        public Material? RaytracedMaterial { get; set; }

        [Browsable(false)]
        public Skeleton? Skeleton { get; set; }

        [Browsable(false)]
        public GraphNode? ModelRoot { get; set; }

        [Browsable(false)]
        public int BoneOffset { get; set; } = 0;
        
        [Browsable(false)]
        public Dictionary<int, GraphNode> BoneNodes { get; set; } = new Dictionary<int, GraphNode>();
        
        [Browsable(false)]
        public Matrix4[] BoneMatrices { get; set; }

        /// <summary>
        /// <see cref="Renderer.FrameCount"/> when <see cref="BlendSpacePlayer"/> (or similar)
        /// filled <see cref="BoneMatrices"/> via direct FK — skip GraphNode-based rebuild.
        /// </summary>
        [Browsable(false)]
        public long DirectSkinPoseFrame { get; set; } = -1;

        /// <summary>World-space joint positions for cull AABB (same frame as DirectSkinPoseFrame).</summary>
        [Browsable(false)]
        public Vector3[]? JointWorldPositions { get; private set; }

        [Browsable(false)]
        public long JointWorldPositionsFrame { get; set; } = -1;

        private long _lastUpdateFrame = -1;

        public SkeletalMeshComponent()
        {
            BoneMatrices = new Matrix4[100];
            for (int i = 0; i < 100; i++) BoneMatrices[i] = Matrix4.Identity;
        }

        public Vector3[] EnsureJointWorldPositions(int count)
        {
            if (JointWorldPositions == null || JointWorldPositions.Length < count)
                JointWorldPositions = new Vector3[count];
            return JointWorldPositions;
        }

        public override void OnRender()
        {
            if (Mesh == null || Material == null || Owner == null || Skeleton == null) return;
            if (!IsVisible && !Renderer.IsShadowPass && !Renderer.IsReflectionPass) return;

            // Bone matrices are now updated by GameGraph in a parallel pass before rendering.
            // This ensures maximum performance by utilizing multiple CPU cores.
            
            // 2. Setup material and render
            if (Material is MaterialPBR pbr)
            {
                pbr.IsSkeletal = true;
                pbr.BoneMatrices = BoneMatrices;
            }

            GraphNode root = ModelRoot ?? Owner;
            Matrix4 view = Renderer.ViewMatrix;
            Matrix4 projection = Renderer.ProjectionMatrix;
            Matrix4 model = root.WorldMatrix; // Use ModelRoot matrix for rendering skinned mesh

            Material.Apply(model, view, projection, root.PrevWorldMatrix);
            Mesh.Draw();
            
            // Clean up if the material is shared
            if (Material is MaterialPBR pbrClean)
            {
                pbrClean.IsSkeletal = false;
                pbrClean.BoneMatrices = null;
            }
        }

        public void UpdateBoneMatrices()
        {
            if (Skeleton == null || Owner == null) return;

            // BlendSpace (and other direct FK writers) already filled BoneMatrices this frame.
            if (DirectSkinPoseFrame == Renderer.FrameCount)
                return;

            long t0 = Virtual3D.Core.SkeletalSkinningProfiler.Begin();
            GraphNode root = ModelRoot ?? Owner;
            Matrix4 rootWorld = root.WorldMatrix;
            // Zero / near-zero node scale (e.g. typing "0.2" in properties) makes the
            // root matrix singular; Inverted() yields NaNs and poisons GPU bone buffers.
            if (!TryInvertAffine(rootWorld, out Matrix4 invRoot))
                invRoot = Matrix4.Identity;

            for (int i = 0; i < Skeleton.Bones.Count; i++)
            {
                if (i >= 100) break;

                var bone = Skeleton.Bones[i];
                if (BoneNodes.TryGetValue(bone.Id, out var node))
                {
                    BoneMatrices[i] = bone.InverseBindMatrix * node.WorldMatrix * invRoot;
                }
                else
                {
                    BoneMatrices[i] = Matrix4.Identity;
                }
            }
            Virtual3D.Core.SkeletalSkinningProfiler.End(
                Virtual3D.Core.SkeletalSkinningProfiler.Bucket.CompUpdateBoneMatrices, t0);
        }

        private static bool TryInvertAffine(Matrix4 m, out Matrix4 inverse)
        {
            float det = m.Determinant;
            if (float.IsNaN(det) || float.IsInfinity(det) || Math.Abs(det) < 1e-12f)
            {
                inverse = Matrix4.Identity;
                return false;
            }

            inverse = m.Inverted();
            if (float.IsNaN(inverse.M11) || float.IsInfinity(inverse.M11))
            {
                inverse = Matrix4.Identity;
                return false;
            }

            return true;
        }
    }
}
