using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Vivid3D.Draw;
using Vivid3D.World;
using Vivid3D.Core;

namespace Vivid3D.ECS
{
    public struct ETransform
    {
        public Matrix4 WorldMatrix;
        public Matrix4 PrevMatrix;
        public bool Active;
        public bool IsDirty;
    }

    public struct ERenderable
    {
        public Mesh? Mesh;
        public Material? Material;
        public Material? RaytracedMaterial;
        public BoundingBox WorldAABB;
        public bool IsVisible;
        public bool CastShadows;
        /// <summary>GraphNode.RenderInBloom is off: this renderable's emissive is left out of the bloom prefilter. (Inverted so a default renderable still blooms.)</summary>
        public bool ExcludeFromBloom;
        public RenderKind RenderKind;
        public bool UseODO;
        public bool EnvironmentMapping;
        public bool IsSkeletal;
        /// <summary>True when the owning node's world pose moved this frame (rain height skips these).</summary>
        public bool IsMoving;
        /// <summary>GraphNode.IsStatic — lightmap path only when static + has LM; else deferred realtime.</summary>
        public bool IsStatic;
        /// <summary>GraphNode.MovementType — only classifier for static vs dynamic point shadow cubes.</summary>
        public MovementType MovementType;
        public int BoneOffset;
        public SkeletalMeshComponent? SkeletalComp;
        /// <summary>&gt;1 expands into a GPU instance grid at draw/shadow time (see <see cref="GpuInstanceGrid"/>).</summary>
        public int GpuInstanceGridCount;
        public float GpuInstanceSpacing;
    }

    public struct ELight
    {
        public Vector3 Position;
        public Vector3 Color;
        public float Intensity;
        public float Range;
        public float SourceRadius;
        public float ShadowBias;
        public Light3DType Type;
        public bool CastShadows;
        public int ShadowMapIdx;
        public RenderTargetCube? ShadowMap;
        public bool EnableVolumetric;
        public bool HasSpecular;
        public Vector3 Direction;
        public float InnerAngle;
        public float OuterAngle;
        public int ShadowResolution;
        /// <summary>
        /// Per-frame VRAM-governed face size written by <c>VulkanShadowBudget</c>. 0 = use
        /// <see cref="ShadowResolution"/> as requested. Rebuilt from the scene each frame.
        /// </summary>
        public int EffectiveShadowResolution;
        public bool SoftShadows;
        public SoftShadowsQuality SoftShadowsQuality;
        public LightMobility Mobility;
        public Matrix4 ShadowView;
        public Matrix4 ShadowProj;
    }

    public class ECSRegistry
    {
        public const int MaxEntities = 65536; // was 10000; large scenes (50k+ instances) need the headroom
        
        // Parallel arrays for high performance cache locality
        public ETransform[] Transforms = new ETransform[MaxEntities];
        public ERenderable[] Renderables = new ERenderable[MaxEntities];
        public ELight[] Lights = new ELight[MaxEntities];

        /// <summary>Scene ambient from the scene's directional light (<see cref="GameLight3D.AmbientEnabled"/>); set by GameGraph's light sync.</summary>
        public bool AmbientEnabled = true;
        /// <summary>Flat ambient term in 0..255 units (<see cref="GameLight3D.AmbientColor"/>); zero when there is no directional light.</summary>
        public Vector3 AmbientColor255 = Vector3.Zero;
        
        // Bitmask or simple active flags
        public bool[] EntityActive = new bool[MaxEntities];
        public byte[] ComponentMask = new byte[MaxEntities]; // 1: Transform, 2: Renderable, 4: Light

        public const byte MaskTransform = 1;
        public const byte MaskRenderable = 2;
        public const byte MaskLight = 4;

        private int _entityCount = 0;
        public int EntityCount => _entityCount;

        // Where the free-slot search starts. EntityActive is also written directly by callers, so the hint is only a
        // starting point: the search wraps around, so it always finds a free slot if one exists.
        private int _freeHint = 0;

        public int CreateEntity()
        {
            for (int i = _freeHint; i < MaxEntities; i++)
            {
                if (!EntityActive[i])
                    return Claim(i);
            }
            for (int i = 0; i < _freeHint && i < MaxEntities; i++)
            {
                if (!EntityActive[i])
                    return Claim(i);
            }
            return -1;
        }

        private int Claim(int i)
        {
            EntityActive[i] = true;
            ComponentMask[i] = 0;
            _entityCount = Math.Max(_entityCount, i + 1);
            _freeHint = i + 1 < MaxEntities ? i + 1 : 0;
            return i;
        }

        public void AddTransform(int entity, Matrix4 initialMatrix)
        {
            Transforms[entity].WorldMatrix = initialMatrix;
            Transforms[entity].PrevMatrix = initialMatrix;
            Transforms[entity].Active = true;
            ComponentMask[entity] |= MaskTransform;
        }

        public void AddRenderable(int entity, Mesh mesh, Material mat)
        {
            Renderables[entity].Mesh = mesh;
            Renderables[entity].Material = mat;
            Renderables[entity].CastShadows = true;
            ComponentMask[entity] |= MaskRenderable;
        }

        public void AddLight(int entity, Vector3 color, float intensity, float range)
        {
            Lights[entity].Color = color;
            Lights[entity].Intensity = intensity;
            Lights[entity].Range = range;
            Lights[entity].Type = Light3DType.Point;
            Lights[entity].EnableVolumetric = true;
            Lights[entity].HasSpecular = true;
            Lights[entity].InnerAngle = 30.0f;
            Lights[entity].OuterAngle = 45.0f;
            Lights[entity].ShadowResolution = LightShadowQualityUtil.MidPixels;
            Lights[entity].SoftShadows = true;
            Lights[entity].SoftShadowsQuality = SoftShadowsQuality.High;
            Lights[entity].ShadowBias = 0.005f;
            Lights[entity].CastShadows = true;
            Lights[entity].ShadowView = Matrix4.Identity;
            Lights[entity].ShadowProj = Matrix4.Identity;
            Lights[entity].ShadowMapIdx = -1;
            ComponentMask[entity] |= MaskLight;
        }

        /// <summary>Stops an entity from contributing to lighting/shadows without destroying it.</summary>
        public void RemoveLight(int entity)
        {
            if (entity < 0 || entity >= MaxEntities) return;
            ComponentMask[entity] = (byte)(ComponentMask[entity] & ~MaskLight);
            Lights[entity].Intensity = 0f;
            Lights[entity].CastShadows = false;
            Lights[entity].ShadowMapIdx = -1;
        }

        public void Clear()
        {
            for (int i = 0; i < MaxEntities; i++)
            {
                EntityActive[i] = false;
                ComponentMask[i] = 0;
            }
            _entityCount = 0;
            _freeHint = 0;
        }
        public bool IsEntityActive(int i) => EntityActive[i];
        public byte GetComponentMask(int i) => ComponentMask[i];

        public ECSRegistry Clone()
        {
            var clone = new ECSRegistry();
            clone.CopyFrom(this);
            return clone;
        }

        public void CopyFrom(ECSRegistry source)
        {
            this._entityCount = source._entityCount;
            this._freeHint = source._freeHint;
            Array.Copy(source.Transforms, this.Transforms, source._entityCount);
            Array.Copy(source.Renderables, this.Renderables, source._entityCount);
            Array.Copy(source.Lights, this.Lights, source._entityCount);
            Array.Copy(source.EntityActive, this.EntityActive, source._entityCount);
            Array.Copy(source.ComponentMask, this.ComponentMask, source._entityCount);
        }

        /// <summary>Copies per-frame dynamic state when entity layout and renderables are unchanged.</summary>
        public void CopyDynamicFrom(ECSRegistry source)
        {
            this._entityCount = source._entityCount;
            this._freeHint = source._freeHint;
            Array.Copy(source.Transforms, this.Transforms, source._entityCount);
            Array.Copy(source.Renderables, this.Renderables, source._entityCount);
            Array.Copy(source.Lights, this.Lights, source._entityCount);
        }

        public bool StructureMatches(ECSRegistry other)
        {
            if (other == null) return false;
            if (_entityCount != other._entityCount) return false;

            for (int i = 0; i < _entityCount; i++)
            {
                if (EntityActive[i] != other.EntityActive[i]) return false;
                if (ComponentMask[i] != other.ComponentMask[i]) return false;
                if (!EntityActive[i]) continue;

                if ((ComponentMask[i] & MaskRenderable) != 0)
                {
                    ref var renderable = ref Renderables[i];
                    ref var otherRenderable = ref other.Renderables[i];
                    if (renderable.Mesh != otherRenderable.Mesh
                        || renderable.Material != otherRenderable.Material
                        || renderable.RaytracedMaterial != otherRenderable.RaytracedMaterial
                        || renderable.RenderKind != otherRenderable.RenderKind
                        || renderable.IsSkeletal != otherRenderable.IsSkeletal
                        || renderable.BoneOffset != otherRenderable.BoneOffset
                        || renderable.SkeletalComp != otherRenderable.SkeletalComp)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        public bool Matches(ECSRegistry other)
        {
            if (other == null) return false;
            if (this._entityCount != other._entityCount) return false;

            for (int i = 0; i < this._entityCount; i++)
            {
                if (this.EntityActive[i] != other.EntityActive[i]) return false;
                if (this.ComponentMask[i] != other.ComponentMask[i]) return false;

                if (this.EntityActive[i])
                {
                    // Check Transform
                    if ((this.ComponentMask[i] & MaskTransform) != 0)
                    {
                        if (this.Transforms[i].WorldMatrix != other.Transforms[i].WorldMatrix ||
                            this.Transforms[i].Active != other.Transforms[i].Active)
                        {
                            return false;
                        }
                    }

                    if ((this.ComponentMask[i] & MaskRenderable) != 0 && this.Renderables[i].IsSkeletal)
                    {
                        var sk = this.Renderables[i].SkeletalComp;
                        var otherSk = other.Renderables[i].SkeletalComp;
                        if (sk == null || otherSk == null || sk.BoneMatrices == null || otherSk.BoneMatrices == null)
                            return false;
                        if (sk.BoneMatrices.Length != otherSk.BoneMatrices.Length)
                            return false;
                        for (int b = 0; b < sk.BoneMatrices.Length; b++)
                        {
                            if (sk.BoneMatrices[b] != otherSk.BoneMatrices[b])
                                return false;
                        }
                    }

                    // Check Renderable
                    if ((this.ComponentMask[i] & MaskRenderable) != 0)
                    {
                        if (this.Renderables[i].Mesh != other.Renderables[i].Mesh ||
                            this.Renderables[i].Material != other.Renderables[i].Material ||
                            this.Renderables[i].RaytracedMaterial != other.Renderables[i].RaytracedMaterial ||
                            this.Renderables[i].RenderKind != other.Renderables[i].RenderKind ||
                            this.Renderables[i].IsSkeletal != other.Renderables[i].IsSkeletal ||
                            this.Renderables[i].BoneOffset != other.Renderables[i].BoneOffset ||
                            this.Renderables[i].SkeletalComp != other.Renderables[i].SkeletalComp)
                        {
                            return false;
                        }
                    }

                    // Check Light
                    if ((this.ComponentMask[i] & MaskLight) != 0)
                    {
                        if (this.Lights[i].Position != other.Lights[i].Position ||
                            this.Lights[i].Color != other.Lights[i].Color ||
                            this.Lights[i].Intensity != other.Lights[i].Intensity ||
                            this.Lights[i].Range != other.Lights[i].Range ||
                            this.Lights[i].Type != other.Lights[i].Type ||
                            this.Lights[i].CastShadows != other.Lights[i].CastShadows ||
                            this.Lights[i].EnableVolumetric != other.Lights[i].EnableVolumetric ||
                            this.Lights[i].HasSpecular != other.Lights[i].HasSpecular ||
                            this.Lights[i].Direction != other.Lights[i].Direction)
                        {
                            return false;
                        }
                    }
                }
            }

            return true;
        }
    }
}
