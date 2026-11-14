using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenTK.Mathematics;

namespace Vivid3D.Draw.Particles
{
    public enum ParticleTemplateVisualType
    {
        Quad,
        Ribbon,
        Lightning,
        ForceField,
        Afterburner,
        /// <summary>Root-only: multi-emitter FX defined via <see cref="ParticleTemplate.Layers"/>.</summary>
        Composite
    }

    public sealed class ParticleTemplate
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Category { get; set; } = "Misc";
        public ParticleTemplateVisualType VisualType { get; set; }

        /// <summary>
        /// When true, the template is kept in the library for data/reuse but hidden from the editor browser.
        /// Used to retire weak catalog entries without deleting them.
        /// </summary>
        public bool IsHiddenFromBrowser { get; set; }

        /// <summary>
        /// Optional multi-emitter composition. When non-empty, <see cref="InstantiateEffect"/>
        /// builds one emitter per layer (each layer is a full ParticleTemplate description of one visual).
        /// Single-emitter templates leave this empty and use the fields below instead.
        /// </summary>
        public List<ParticleTemplate> Layers { get; set; } = new();

        /// <summary>True when this template owns more than one emitter layer.</summary>
        [JsonIgnore]
        public bool IsComposite =>
            VisualType == ParticleTemplateVisualType.Composite
            || (Layers != null && Layers.Count > 0);

        // Shared
        public ParticleSpawnMode3D SpawnMode { get; set; } = ParticleSpawnMode3D.Constant;
        public float SpawnDurationSeconds { get; set; } = 0f; // Timed
        public uint BurstSpawnCount { get; set; } = 0;        // Burst pattern
        public float SpawnRate { get; set; } = 32f;
        public float Lifetime { get; set; } = 2f;
        public float Size { get; set; } = 0.2f;
        public int MaxParticles { get; set; } = 4096;

        /// <summary>Particle sprite path (quad/ribbon). Defaults to engine particle.png.</summary>
        public string TexturePath { get; set; } = ParticleTextureGpu.DefaultPath;

        // Quad
        public Vector4 StartColor { get; set; } = new(1, 1, 1, 0.9f);
        public Vector4 EndColor { get; set; } = new(1, 1, 1, 0);
        /// <summary>Billboard twinkle strength 0..1 (0 = off). See <see cref="GpuParticleEmitter"/> quad twinkle.</summary>
        public float TwinkleAmount { get; set; } = 0f;
        /// <summary>Billboard twinkle pulse rate 0..1.</summary>
        public float TwinkleSpeed { get; set; } = 0.5f;
        /// <summary>Legacy / ribbon center velocity. Quads prefer <see cref="InitialVelocityMin"/> / <see cref="InitialVelocityMax"/>.</summary>
        public Vector3 InitialVelocity { get; set; } = new(0, 1.25f, 0);
        /// <summary>Legacy isotropic half-range (ribbons; also migrates old quad assets).</summary>
        public float VelocityVariance { get; set; } = 0.5f;
        /// <summary>Quad per-axis minimum spawn velocity. Null = derive from <see cref="InitialVelocity"/> ± <see cref="VelocityVariance"/>.</summary>
        public Vector3? InitialVelocityMin { get; set; }
        /// <summary>Quad per-axis maximum spawn velocity. Null = derive from <see cref="InitialVelocity"/> ± <see cref="VelocityVariance"/>.</summary>
        public Vector3? InitialVelocityMax { get; set; }

        /// <summary>
        /// Random spawn volume radius (meters). 0 = spawn at emitter origin; &gt;0 = sphere volume.
        /// </summary>
        public float SpawnRadius { get; set; } = 0f;

        /// <summary>
        /// Multiplier on global gravity (1 = normal, 0 = unaffected). Default 1.
        /// Ignored when <see cref="GravityEnabled"/> is false on quads.
        /// </summary>
        public float GravityScale { get; set; } = 1f;

        /// <summary>When false, billboard quads ignore world gravity.</summary>
        public bool GravityEnabled { get; set; } = true;

        /// <summary>Billboard orientation mode (quads only).</summary>
        public ParticleBillboardOrientation OrientationMode { get; set; } = ParticleBillboardOrientation.FaceCamera;

        /// <summary>Pitch/Yaw/Roll degrees when OrientationMode is Static.</summary>
        public Vector3 StaticEulerDegrees { get; set; } = Vector3.Zero;

        /// <summary>Billboard size at death (over-life lerp from Size). 0 = keep initial size.</summary>
        public float EndSize { get; set; } = 0f;

        /// <summary>Size-over-life curve power (1 = linear).</summary>
        public float SizeInertia { get; set; } = 1f;

        /// <summary>Multiplies spawn velocity.</summary>
        public float SpeedMultiplier { get; set; } = 1f;

        /// <summary>Billboards collide against scene mesh triangles when true.</summary>
        public bool CollideWithScene { get; set; }

        public ParticleCollisionResponse CollisionResponse { get; set; } = ParticleCollisionResponse.StickSlide;
        public float CollisionFriction { get; set; } = 0.35f;
        public float CollisionRestitution { get; set; } = 0.3f;
        public float CollisionRadius { get; set; } = 0.05f;

        // Ribbon
        public float RibbonWidth { get; set; } = 0.12f;
        public float NodeSpacing { get; set; } = 0.08f;
        public float Stiffness { get; set; } = 0.85f;
        public float TrailDrag { get; set; } = 2.5f;
        /// <summary>
        /// Max path length in meters for tip-driven trails. Low throttle uses about a third
        /// of this; full throttle uses the full value. 0 = use NodeSpacing × 24.
        /// </summary>
        public float MaxTrailLength { get; set; } = 0.7f;
        /// <summary>When true, ribbon head snaps to emitter position each frame (wing-tip trails).</summary>
        public bool TipDriven { get; set; }

        // Lightning
        public int BranchCount { get; set; } = 3;
        public float BranchGrowDuration { get; set; } = 0.06f;
        public float HoldDuration { get; set; } = 0.35f;
        public float FadeOutDuration { get; set; } = 0.5f;
        public float DisplacementScale { get; set; } = 0.35f;
        public float Chaos { get; set; } = 4.5f;
        public float SegmentLength { get; set; } = 0.25f;
        public Vector3 TargetOffset { get; set; } = new(0, 4, 0);
        public Vector4 CoreColor { get; set; } = new(0.7f, 0.9f, 1f, 1f);
        public Vector4 GlowColor { get; set; } = new(0.2f, 0.5f, 1f, 0.35f);
        /// <summary>0 = every bolt uses TargetOffset exactly. &gt;0 = each bolt gets its own
        /// random direction (same reach) within this cone half-angle around TargetOffset.</summary>
        public float DirectionSpreadDegrees { get; set; } = 0f;
        /// <summary>See <see cref="LightningParticleEmitter.FollowShieldRippleFront"/>.</summary>
        public bool FollowShieldRippleFront { get; set; } = false;
        /// <summary>See <see cref="LightningParticleEmitter.RippleFollowReach"/>.</summary>
        public float RippleFollowReach { get; set; } = 1f;

        // Force field (Halo hex shield) — Size is treated as sphere radius for this type.
        /// <summary>Angular size of one hex (center→vertex). Larger = bigger hexes.</summary>
        public float HexSize { get; set; } = 0.35f;
        public float LineWidth { get; set; } = 0.12f;
        public float RippleSpeed { get; set; } = 2.5f;
        public float RippleWidth { get; set; } = 0.18f;
        public float ImpactIntensity { get; set; } = 1.0f;
        public bool IdleShell { get; set; } = false;
        public Vector4 ShellColor { get; set; } = new(0.25f, 0.75f, 1f, 0.22f);
        public Vector4 RippleColor { get; set; } = new(0.55f, 0.95f, 1f, 1f);
        /// <summary>0 = hex interiors stay dark as before; 1 = fully filled with InternalHexColor.</summary>
        public float InternalHexStrength { get; set; } = 0f;
        public Vector3 InternalHexColor { get; set; } = new(0.25f, 0.78f, 1.0f);
        /// <summary>Optional FBX path for ForceField; empty uses the procedural sphere.</summary>
        public string MeshPath { get; set; } = "";

        // Afterburner (solid dual-shell exhaust) — Size unused; use StartRadius/EndRadius/Length.
        // StartRadius / NozzleSize = nozzle (wide), EndRadius = tip (narrow).
        public float StartRadius { get; set; } = 0.32f;
        /// <summary>Alias of StartRadius for craft sizing (serialized as StartRadius).</summary>
        public float NozzleSize
        {
            get => StartRadius;
            set => StartRadius = value;
        }
        public float EndRadius { get; set; } = 0.08f;
        public float Length { get; set; } = 1.8f;
        public float DiamondCount { get; set; } = 7f;
        public float DiamondSpacing { get; set; } = 0.08f;
        public float DiamondBrightness { get; set; } = 1.55f;
        public float FlickerSpeed { get; set; } = 12f;
        public float Opacity { get; set; } = 1f;
        public float EmissiveStrength { get; set; } = 1.35f;
        public float SoftDepthFade { get; set; } = 0.35f;
        public ParticleBlendMode BlendMode { get; set; } = ParticleBlendMode.Additive;

        // Tip ribbon (Afterburner) — reuses RibbonWidth above; NodeSpacing stays for streak ribbons.
        public bool EnableRibbon { get; set; } = true;
        public float RibbonNodeSpacing { get; set; } = 0.035f;
        public float RibbonLifetime { get; set; } = 0.55f;
        /// <summary>Max path length in meters for the afterburner tip ribbon.</summary>
        public float RibbonMaxTrailLength { get; set; } = 0.7f;
        public Vector4 RibbonStartColor { get; set; } = new Vector4(1f, 0.55f, 0.2f, 0.75f);
        public Vector4 RibbonEndColor { get; set; } = new Vector4(1f, 0.25f, 0.05f, 0f);

        /// <summary>Local offset applied when this template is used as a composite layer.</summary>
        public Vector3 LocalOffset { get; set; } = Vector3.Zero;

        /// <summary>
        /// >0: when used as a composite layer alongside a ForceField layer, this
        /// layer's reach/size fields (and LocalOffset) were authored against a shield
        /// of this radius — they'll automatically rescale to track the sibling
        /// ForceField's *live* Radius (see <see cref="GpuParticleEmitter.RadiusScaleReference"/>).
        /// </summary>
        public float RadiusScaleReference { get; set; } = 0f;

        /// <summary>Preferred API: instantiate a full FX (1+ emitters).</summary>
        public ParticleEffectInstance InstantiateEffect(Vector3 worldPos)
        {
            var emitters = new List<GpuParticleEmitter>();
            if (IsComposite)
            {
                if (Layers != null)
                {
                    foreach (var layer in Layers)
                    {
                        if (layer == null) continue;
                        // Nested composites are flattened one level for simplicity.
                        if (layer.IsComposite)
                        {
                            if (layer.Layers == null) continue;
                            foreach (var nested in layer.Layers)
                            {
                                if (nested == null) continue;
                                var e = nested.InstantiateEmitter(worldPos);
                                e.LocalSpawnOffset = nested.LocalOffset + layer.LocalOffset;
                                e.RadiusScaleReference = nested.RadiusScaleReference > 1e-5f
                                    ? nested.RadiusScaleReference
                                    : layer.RadiusScaleReference;
                                if (string.IsNullOrWhiteSpace(e.DisplayName))
                                    e.DisplayName = string.IsNullOrWhiteSpace(nested.Name) ? nested.Id : nested.Name;
                                emitters.Add(e);
                            }
                        }
                        else
                        {
                            var e = layer.InstantiateEmitter(worldPos);
                            e.LocalSpawnOffset = layer.LocalOffset;
                            e.RadiusScaleReference = layer.RadiusScaleReference;
                            if (string.IsNullOrWhiteSpace(e.DisplayName))
                                e.DisplayName = string.IsNullOrWhiteSpace(layer.Name) ? layer.Id : layer.Name;
                            emitters.Add(e);
                        }
                    }
                }
            }
            else
            {
                var e = InstantiateEmitter(worldPos);
                e.LocalSpawnOffset = LocalOffset;
                e.RadiusScaleReference = RadiusScaleReference;
                if (string.IsNullOrWhiteSpace(e.DisplayName))
                    e.DisplayName = string.IsNullOrWhiteSpace(Name) ? Id : Name;
                emitters.Add(e);
            }

            return new ParticleEffectInstance(Id, Name, worldPos, emitters);
        }

        /// <summary>Legacy single-emitter instantiate (backward compatible).</summary>
        public GpuParticleEmitter Instantiate(Vector3 worldPos) => InstantiateEmitter(worldPos);

        public GpuParticleEmitter InstantiateEmitter(Vector3 worldPos)
        {
            switch (VisualType)
            {
                case ParticleTemplateVisualType.Quad:
                    {
                        ResolveQuadVelocityRange(out Vector3 velMin, out Vector3 velMax);
                        var e = new QuadParticleEmitter
                        {
                            Position = worldPos,
                            SpawnMode = SpawnMode,
                            SpawnDurationSeconds = SpawnDurationSeconds,
                            BurstSpawnCount = BurstSpawnCount,
                            SpawnRate = SpawnRate,
                            Lifetime = Lifetime,
                            Size = Size,
                            MaxParticles = (uint)Math.Max(1, MaxParticles),
                            StartColor = StartColor,
                            EndColor = EndColor,
                            InitialVelocityMin = velMin,
                            InitialVelocityMax = velMax,
                            SpawnRadius = SpawnRadius,
                            GravityScale = GravityScale,
                            GravityEnabled = GravityEnabled,
                            OrientationMode = OrientationMode,
                            StaticEulerDegrees = StaticEulerDegrees,
                            EndSize = Math.Max(0f, EndSize),
                            SizeInertia = Math.Max(0.01f, SizeInertia),
                            SpeedMultiplier = Math.Max(0f, SpeedMultiplier),
                            CollideWithScene = CollideWithScene,
                            CollisionResponse = CollisionResponse,
                            CollisionFriction = CollisionFriction,
                            CollisionRestitution = CollisionRestitution,
                            CollisionRadius = CollisionRadius,
                            TwinkleAmount = TwinkleAmount,
                            TwinkleSpeed = TwinkleSpeed,
                        };
                        e.SetParticleImage(string.IsNullOrWhiteSpace(TexturePath)
                            ? ParticleTextureGpu.DefaultPath
                            : TexturePath);
                        e.ResetSpawnState();
                        return e;
                    }
                case ParticleTemplateVisualType.Ribbon:
                    {
                        var e = new StreakParticleEmitter
                        {
                            Position = worldPos,
                            SpawnMode = SpawnMode,
                            SpawnDurationSeconds = SpawnDurationSeconds,
                            BurstSpawnCount = BurstSpawnCount,
                            SpawnRate = SpawnRate,
                            Lifetime = Lifetime,
                            Size = Size,
                            MaxParticles = TipDriven ? 1u : (uint)Math.Max(1, MaxParticles),
                            RibbonWidth = RibbonWidth,
                            NodeSpacing = NodeSpacing,
                            Stiffness = Stiffness,
                            TrailDrag = TrailDrag,
                            MaxTrailLength = MaxTrailLength,
                            TipDriven = TipDriven,
                            StartColor = StartColor,
                            EndColor = EndColor,
                            InitialVelocity = InitialVelocity.LengthSquared > 1e-6f
                                ? InitialVelocity
                                : new Vector3(0f, 1.5f, 0f),
                            VelocityVariance = VelocityVariance,
                            SpawnRadius = SpawnRadius,
                            GravityScale = GravityScale,
                        };
                        e.SetParticleImage(string.IsNullOrWhiteSpace(TexturePath)
                            ? ParticleTextureGpu.DefaultPath
                            : TexturePath);
                        e.ResetSpawnState();
                        return e;
                    }
                case ParticleTemplateVisualType.Lightning:
                    {
                        var e = new LightningParticleEmitter
                        {
                            Position = worldPos,
                            SpawnMode = SpawnMode,
                            SpawnDurationSeconds = SpawnDurationSeconds,
                            BurstSpawnCount = BurstSpawnCount,
                            SpawnRate = SpawnRate,
                            Lifetime = Lifetime,
                            Size = Size,
                            MaxParticles = (uint)Math.Max(1, MaxParticles),
                            BranchCount = (uint)Math.Max(1, BranchCount),
                            BranchGrowDuration = BranchGrowDuration,
                            HoldDuration = HoldDuration,
                            FadeOutDuration = FadeOutDuration,
                            DisplacementScale = DisplacementScale,
                            Chaos = Chaos,
                            SegmentLength = SegmentLength,
                            TargetOffset = TargetOffset,
                            CoreColor = CoreColor,
                            GlowColor = GlowColor,
                            DirectionSpreadDegrees = DirectionSpreadDegrees,
                            FollowShieldRippleFront = FollowShieldRippleFront,
                            RippleFollowReach = RippleFollowReach,
                        };
                        e.ResetSpawnState();
                        return e;
                    }
                case ParticleTemplateVisualType.ForceField:
                    {
                        var e = new ForceFieldParticleEmitter
                        {
                            Position = worldPos,
                            SpawnMode = SpawnMode,
                            SpawnDurationSeconds = SpawnDurationSeconds,
                            BurstSpawnCount = BurstSpawnCount,
                            SpawnRate = SpawnRate,
                            Lifetime = Lifetime,
                            Size = Math.Max(0.05f, Size),
                            MaxParticles = (uint)Math.Max(1, MaxParticles),
                            Radius = Math.Max(0.05f, Size),
                            HexSize = HexSize,
                            LineWidth = LineWidth,
                            RippleSpeed = RippleSpeed,
                            RippleWidth = RippleWidth,
                            ImpactIntensity = ImpactIntensity,
                            IdleShell = IdleShell,
                            ShellColor = ShellColor,
                            RippleColor = RippleColor,
                            InternalHexStrength = InternalHexStrength,
                            InternalHexColor = InternalHexColor,
                        };
                        if (!string.IsNullOrWhiteSpace(MeshPath))
                            e.SetShieldMesh(MeshPath);
                        e.ResetSpawnState();
                        return e;
                    }
                case ParticleTemplateVisualType.Afterburner:
                    {
                        var e = new AfterburnerParticleEmitter
                        {
                            Position = worldPos,
                            SpawnMode = SpawnMode,
                            SpawnDurationSeconds = SpawnDurationSeconds,
                            BurstSpawnCount = BurstSpawnCount,
                            SpawnRate = SpawnRate,
                            Lifetime = Lifetime,
                            MaxParticles = 1,
                            StartRadius = Math.Max(0.01f, StartRadius > 0f ? StartRadius : Size),
                            EndRadius = Math.Max(0.01f, EndRadius),
                            Length = Math.Max(0f, Length),
                            CoreColor = CoreColor,
                            GlowColor = GlowColor,
                            DiamondCount = DiamondCount,
                            DiamondSpacing = DiamondSpacing,
                            DiamondBrightness = DiamondBrightness,
                            FlickerSpeed = FlickerSpeed,
                            Opacity = Opacity,
                            EmissiveStrength = EmissiveStrength,
                            SoftDepthFade = SoftDepthFade,
                            BlendMode = BlendMode,
                            EnableRibbon = EnableRibbon,
                            RibbonWidth = Math.Max(0.002f, RibbonWidth),
                            RibbonNodeSpacing = Math.Max(0.01f, RibbonNodeSpacing),
                            RibbonLifetime = Math.Max(0.08f, RibbonLifetime),
                            RibbonMaxTrailLength = Math.Max(0.05f, RibbonMaxTrailLength),
                            RibbonStartColor = RibbonStartColor,
                            RibbonEndColor = RibbonEndColor,
                        };
                        e.ResetSpawnState();
                        return e;
                    }
                case ParticleTemplateVisualType.Composite:
                    throw new InvalidOperationException(
                        $"Template '{Id}' is Composite — use {nameof(InstantiateEffect)} (or populate Layers).");
                default:
                    throw new ArgumentOutOfRangeException();
            }
        }

        /// <summary>
        /// Resolves authored quad velocity range. Prefer explicit min/max; otherwise expand
        /// legacy <see cref="InitialVelocity"/> ± <see cref="VelocityVariance"/> per axis
        /// with anisotropic bias (more horizontal spread, less reverse-vertical).
        /// </summary>
        public void ResolveQuadVelocityRange(out Vector3 min, out Vector3 max)
        {
            if (InitialVelocityMin.HasValue || InitialVelocityMax.HasValue)
            {
                min = InitialVelocityMin ?? InitialVelocityMax ?? InitialVelocity;
                max = InitialVelocityMax ?? InitialVelocityMin ?? InitialVelocity;
            }
            else
            {
                DeriveAnisotropicQuadVelocity(InitialVelocity, VelocityVariance, out min, out max);
            }

            Vector3 lo = Vector3.ComponentMin(min, max);
            Vector3 hi = Vector3.ComponentMax(min, max);
            min = lo;
            max = hi;
        }

        /// <summary>
        /// Converts a legacy center + isotropic variance into a per-axis min/max box.
        /// Rising plumes keep little downward speed; falling sheets keep little upward;
        /// high-variance bursts stay near-omnidirectional.
        /// </summary>
        public static void DeriveAnisotropicQuadVelocity(Vector3 center, float variance, out Vector3 min, out Vector3 max)
        {
            float v = Math.Max(0f, variance);
            float yMin;
            float yMax;
            if (center.Y >= 0f)
            {
                bool omni = v >= MathF.Max(0.01f, center.Y) * 0.75f;
                yMin = omni ? center.Y - v : MathF.Max(0f, center.Y - v * 0.35f);
                yMax = center.Y + v;
            }
            else
            {
                yMin = center.Y - v;
                yMax = MathF.Min(0f, center.Y + v * 0.35f);
            }

            min = new Vector3(center.X - v, yMin, center.Z - v);
            max = new Vector3(center.X + v, yMax, center.Z + v);
        }

        /// <summary>Stamp explicit per-axis velocity range onto a billboard template.</summary>
        public static void ApplyQuadVelocityRange(ParticleTemplate t, Vector3 min, Vector3 max)
        {
            Vector3 lo = Vector3.ComponentMin(min, max);
            Vector3 hi = Vector3.ComponentMax(min, max);
            t.InitialVelocityMin = lo;
            t.InitialVelocityMax = hi;
            t.InitialVelocity = (lo + hi) * 0.5f;
            t.VelocityVariance = 0f;
        }

        /// <summary>
        /// Editor "Create" starters — blank but visibly authored defaults for each visual type
        /// so artists can sculpt unique FX without picking a catalog preset.
        /// </summary>
        public static ParticleTemplate CreateBlank(ParticleTemplateVisualType type) => type switch
        {
            ParticleTemplateVisualType.Quad => CreateBlankQuad(),
            ParticleTemplateVisualType.Ribbon => CreateBlankRibbon(tipDriven: false),
            ParticleTemplateVisualType.Lightning => CreateBlankLightning(),
            ParticleTemplateVisualType.ForceField => CreateBlankForceField(),
            ParticleTemplateVisualType.Afterburner => CreateBlankAfterburner(),
            ParticleTemplateVisualType.Composite => CreateBlankComposite(),
            _ => CreateBlankQuad()
        };

        /// <summary>Tip-driven attach trail (wing tips / fins) — separate Create menu entry.</summary>
        public static ParticleTemplate CreateBlankTipTrail() => CreateBlankRibbon(tipDriven: true);

        private static ParticleTemplate CreateBlankQuad() => new()
        {
            Id = "blank.quad",
            Name = "New Billboard",
            Category = "Blank",
            VisualType = ParticleTemplateVisualType.Quad,
            SpawnMode = ParticleSpawnMode3D.Constant,
            SpawnRate = 48f,
            Lifetime = 1.4f,
            Size = 0.18f,
            EndSize = 0.05f,
            SizeInertia = 1.2f,
            SpeedMultiplier = 1f,
            MaxParticles = 2048,
            SpawnRadius = 0.05f,
            GravityEnabled = true,
            GravityScale = 1f,
            OrientationMode = ParticleBillboardOrientation.FaceCamera,
            InitialVelocity = new Vector3(0f, 2.2f, 0f),
            VelocityVariance = 0f,
            InitialVelocityMin = new Vector3(-0.55f, 1.4f, -0.55f),
            InitialVelocityMax = new Vector3(0.55f, 3.0f, 0.55f),
            StartColor = new Vector4(1f, 0.85f, 0.35f, 0.95f),
            EndColor = new Vector4(1f, 0.25f, 0.05f, 0f),
            TexturePath = ParticleTextureGpu.DefaultPath
        };

        private static ParticleTemplate CreateBlankRibbon(bool tipDriven) => new()
        {
            Id = tipDriven ? "blank.trail" : "blank.ribbon",
            Name = tipDriven ? "New Tip Trail" : "New Ribbon",
            Category = "Blank",
            VisualType = ParticleTemplateVisualType.Ribbon,
            TipDriven = tipDriven,
            SpawnMode = tipDriven ? ParticleSpawnMode3D.Constant : ParticleSpawnMode3D.Constant,
            SpawnRate = tipDriven ? 1f : 70f,
            Lifetime = tipDriven ? 0.55f : 1.1f,
            Size = tipDriven ? 0.03f : 0.1f,
            RibbonWidth = tipDriven ? 0.03f : 0.1f,
            NodeSpacing = tipDriven ? 0.03f : 0.06f,
            Stiffness = 0.9f,
            TrailDrag = tipDriven ? 0f : 2.5f,
            MaxParticles = tipDriven ? 1 : 4096,
            GravityScale = tipDriven ? 0f : 0.35f,
            InitialVelocity = tipDriven ? Vector3.Zero : new Vector3(0f, 1.8f, 0f),
            VelocityVariance = tipDriven ? 0f : 0.4f,
            StartColor = tipDriven
                ? new Vector4(0.55f, 0.9f, 1f, 0.85f)
                : new Vector4(0.75f, 0.95f, 1f, 0.9f),
            EndColor = tipDriven
                ? new Vector4(0.15f, 0.35f, 1f, 0f)
                : new Vector4(0.2f, 0.4f, 1f, 0f),
            TexturePath = ParticleTextureGpu.DefaultPath
        };

        private static ParticleTemplate CreateBlankLightning() => new()
        {
            Id = "blank.lightning",
            Name = "New Lightning",
            Category = "Blank",
            VisualType = ParticleTemplateVisualType.Lightning,
            SpawnMode = ParticleSpawnMode3D.Burst,
            BurstSpawnCount = 3,
            Lifetime = 0.9f,
            Size = 0.08f,
            MaxParticles = 32,
            BranchCount = 3,
            BranchGrowDuration = 0.06f,
            HoldDuration = 0.35f,
            FadeOutDuration = 0.45f,
            DisplacementScale = 0.28f,
            Chaos = 4.0f,
            SegmentLength = 0.22f,
            TargetOffset = new Vector3(0f, 3.5f, 0f),
            CoreColor = new Vector4(0.85f, 0.95f, 1f, 1f),
            GlowColor = new Vector4(0.25f, 0.55f, 1f, 0.4f),
            DirectionSpreadDegrees = 25f
        };

        private static ParticleTemplate CreateBlankForceField() => new()
        {
            Id = "blank.forcefield",
            Name = "New Force Field",
            Category = "Blank",
            VisualType = ParticleTemplateVisualType.ForceField,
            SpawnMode = ParticleSpawnMode3D.Constant,
            Lifetime = 999f,
            Size = 2.5f,
            MaxParticles = 1,
            HexSize = 0.35f,
            LineWidth = 0.12f,
            RippleSpeed = 2.2f,
            RippleWidth = 0.18f,
            ImpactIntensity = 1f,
            IdleShell = true,
            ShellColor = new Vector4(0.25f, 0.78f, 1f, 0.28f),
            RippleColor = new Vector4(0.55f, 0.95f, 1f, 1f),
            InternalHexStrength = 0.15f,
            InternalHexColor = new Vector3(0.2f, 0.7f, 1f)
        };

        private static ParticleTemplate CreateBlankAfterburner() => new()
        {
            Id = "blank.afterburner",
            Name = "New Afterburner",
            Category = "Blank",
            VisualType = ParticleTemplateVisualType.Afterburner,
            SpawnMode = ParticleSpawnMode3D.Constant,
            Lifetime = 999f,
            MaxParticles = 1,
            StartRadius = 0.28f,
            EndRadius = 0.07f,
            Length = 1.6f,
            DiamondCount = 6f,
            DiamondSpacing = 0.1f,
            DiamondBrightness = 1.4f,
            FlickerSpeed = 12f,
            Opacity = 1f,
            EmissiveStrength = 1.4f,
            SoftDepthFade = 0.35f,
            CoreColor = new Vector4(1f, 0.95f, 0.75f, 1f),
            GlowColor = new Vector4(1f, 0.45f, 0.12f, 0.85f),
            EnableRibbon = true,
            RibbonWidth = 0.04f,
            RibbonNodeSpacing = 0.035f,
            RibbonLifetime = 0.5f,
            RibbonStartColor = new Vector4(1f, 0.55f, 0.2f, 0.75f),
            RibbonEndColor = new Vector4(1f, 0.2f, 0.05f, 0f)
        };

        private static ParticleTemplate CreateBlankComposite() => new()
        {
            Id = "blank.composite",
            Name = "New Composite FX",
            Category = "Blank",
            VisualType = ParticleTemplateVisualType.Composite,
            Layers =
            {
                new ParticleTemplate
                {
                    Id = "blank.composite.burst",
                    Name = "Burst",
                    VisualType = ParticleTemplateVisualType.Quad,
                    SpawnMode = ParticleSpawnMode3D.Burst,
                    BurstSpawnCount = 40,
                    Lifetime = 1.0f,
                    Size = 0.22f,
                    EndSize = 0.04f,
                    SizeInertia = 1.1f,
                    SpawnRadius = 0.15f,
                    GravityScale = 0.6f,
                    // Omnidirectional punch with upward bias (no reverse spray into the floor).
                    InitialVelocity = new Vector3(0f, 2.8f, 0f),
                    VelocityVariance = 0f,
                    InitialVelocityMin = new Vector3(-2.2f, 0.4f, -2.2f),
                    InitialVelocityMax = new Vector3(2.2f, 5.2f, 2.2f),
                    StartColor = new Vector4(1f, 0.9f, 0.4f, 1f),
                    EndColor = new Vector4(1f, 0.2f, 0.05f, 0f),
                    LocalOffset = Vector3.Zero
                },
                new ParticleTemplate
                {
                    Id = "blank.composite.sparks",
                    Name = "Sparks",
                    VisualType = ParticleTemplateVisualType.Ribbon,
                    SpawnMode = ParticleSpawnMode3D.Burst,
                    BurstSpawnCount = 12,
                    Lifetime = 0.7f,
                    RibbonWidth = 0.04f,
                    NodeSpacing = 0.05f,
                    Stiffness = 0.85f,
                    TrailDrag = 2.0f,
                    InitialVelocity = new Vector3(0f, 4f, 0f),
                    VelocityVariance = 2.5f,
                    StartColor = new Vector4(1f, 0.95f, 0.6f, 0.9f),
                    EndColor = new Vector4(1f, 0.35f, 0.05f, 0f),
                    LocalOffset = Vector3.Zero
                }
            }
        };
    }

    public sealed class ParticleTemplateLibrary
    {
        public int Version { get; set; } = 1;
        public List<ParticleTemplate> Templates { get; set; } = new();

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            Converters =
            {
                new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)
            }
        };

        public static string ResolveLibraryPath()
        {
            // Prefer output folder (so editor + runtime share the same file).
            // This mirrors other systems that look for a "game" folder near the executable.
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string cur = baseDir;
            for (int i = 0; i < 6; i++)
            {
                string candidateGame = Path.Combine(cur, "game");
                if (Directory.Exists(candidateGame))
                    return Path.Combine(candidateGame, "particles", "templates_3d.json");

                string? parent = Path.GetDirectoryName(cur);
                if (string.IsNullOrEmpty(parent))
                    break;
                cur = parent;
            }

            return Path.Combine(baseDir, "game", "particles", "templates_3d.json");
        }

        public static ParticleTemplateLibrary LoadOrCreateDefault(bool saveIfMissing = true)
        {
            string path = ResolveLibraryPath();
            try
            {
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path);
                    var lib = JsonSerializer.Deserialize<ParticleTemplateLibrary>(json, JsonOptions);
                    if (lib != null && lib.Templates.Count > 0)
                    {
                        // Migration / normalization for older on-disk libraries.
                        bool changed = false;
                        var shipped = CreateDefaultLibrary();
                        changed |= lib.NormalizeLightningDefaults();
                        changed |= lib.NormalizeNamedSpawnModes();
                        changed |= lib.SyncForceFieldDefaults(shipped);
                        // A shipped template that was promoted to a multi-layer Composite
                        // (e.g. hex_hit gaining a companion spark-burst layer) replaces any
                        // matching on-disk entry still saved in the old single-emitter shape.
                        changed |= lib.UpgradeToCompositeDefaults(shipped);
                        changed |= lib.UpgradeCompositeLayers(shipped);
                        // Append any newly shipped default IDs that the on-disk file is missing.
                        changed |= lib.MergeMissingDefaults(shipped);
                        changed |= lib.SyncAfterburnerTaperFromDefaults(shipped);
                        // Keep weak catalog entries on disk but hidden in the editor browser.
                        changed |= lib.SyncHiddenFromDefaults(shipped);
                        if (changed && saveIfMissing)
                        {
                            try { lib.Save(path); } catch { /* ignore */ }
                        }
                        return lib;
                    }
                }
            }
            catch
            {
                // Fall through to defaults; we’ll overwrite on save.
            }

            var defaults = CreateDefaultLibrary();
            if (saveIfMissing)
            {
                try { defaults.Save(path); } catch { /* ignore */ }
            }
            return defaults;
        }

        /// <summary>
        /// Adds templates from <paramref name="defaults"/> whose Ids are not already present.
        /// Never overwrites user-tweaked existing entries.
        /// </summary>
        private bool MergeMissingDefaults(ParticleTemplateLibrary defaults)
        {
            if (defaults?.Templates == null || defaults.Templates.Count == 0)
                return false;

            var have = new HashSet<string>(
                Templates.Where(t => t != null && !string.IsNullOrEmpty(t.Id))
                         .Select(t => t.Id),
                StringComparer.OrdinalIgnoreCase);

            bool changed = false;
            foreach (var t in defaults.Templates)
            {
                if (t == null || string.IsNullOrEmpty(t.Id))
                    continue;
                if (have.Contains(t.Id))
                    continue;
                Templates.Add(t);
                have.Add(t.Id);
                changed = true;
            }
            return changed;
        }

        /// <summary>
        /// Refresh afterburner presets: fix inverted taper, and remap old diamond
        /// “spacing” values that were ring separation into relative disk width.
        /// </summary>
        private bool SyncAfterburnerTaperFromDefaults(ParticleTemplateLibrary defaults)
        {
            if (defaults?.Templates == null || Templates == null)
                return false;

            var byId = defaults.Templates
                .Where(t => t != null
                    && !string.IsNullOrEmpty(t.Id)
                    && t.VisualType == ParticleTemplateVisualType.Afterburner)
                .ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);

            bool changed = false;
            foreach (var t in Templates)
            {
                if (t == null || string.IsNullOrEmpty(t.Id))
                    continue;
                if (t.VisualType != ParticleTemplateVisualType.Afterburner)
                    continue;
                if (!byId.TryGetValue(t.Id, out var shipped))
                    continue;

                // Only rewrite when the stored taper is still inverted (start smaller than tip).
                if (t.StartRadius + 1e-4f < t.EndRadius)
                {
                    t.StartRadius = shipped.StartRadius;
                    t.EndRadius = shipped.EndRadius;
                    changed = true;
                }

                // Pre-volumetric presets used DiamondSpacing as ring *separation* (~0.3–0.5).
                // Current shaders treat it as relative disk *width* (~0.05–0.12).
                if (t.DiamondSpacing > 0.22f)
                {
                    t.DiamondCount = shipped.DiamondCount;
                    t.DiamondSpacing = shipped.DiamondSpacing;
                    t.DiamondBrightness = Math.Max(t.DiamondBrightness, shipped.DiamondBrightness);
                    changed = true;
                }
            }
            return changed;
        }

        /// <summary>
        /// Copies <see cref="ParticleTemplate.IsHiddenFromBrowser"/> from shipped defaults onto
        /// matching on-disk templates (by Id). Does not un-hide templates the defaults keep visible.
        /// </summary>
        private bool SyncHiddenFromDefaults(ParticleTemplateLibrary defaults)
        {
            if (defaults?.Templates == null || defaults.Templates.Count == 0)
                return false;

            var hide = new HashSet<string>(
                defaults.Templates
                    .Where(t => t != null && !string.IsNullOrEmpty(t.Id) && t.IsHiddenFromBrowser)
                    .Select(t => t.Id),
                StringComparer.OrdinalIgnoreCase);

            if (hide.Count == 0)
                return false;

            bool changed = false;
            foreach (var t in Templates)
            {
                if (t == null || string.IsNullOrEmpty(t.Id))
                    continue;
                if (!hide.Contains(t.Id))
                    continue;
                if (t.IsHiddenFromBrowser)
                    continue;
                t.IsHiddenFromBrowser = true;
                changed = true;
            }
            return changed;
        }

        /// <summary>
        /// If a shipped default was promoted from a single-emitter template to a
        /// multi-layer Composite (e.g. hex_hit adding a companion spark burst),
        /// replace any matching on-disk entry that's still the old single-emitter
        /// shape with the new composite version. Per-field tweaks on that old entry
        /// are lost, but these are catalog/debug templates, not user save data.
        /// </summary>
        private bool UpgradeToCompositeDefaults(ParticleTemplateLibrary defaults)
        {
            bool changed = false;
            foreach (var shipped in defaults.Templates)
            {
                if (shipped == null || !shipped.IsComposite || string.IsNullOrEmpty(shipped.Id))
                    continue;
                int idx = Templates.FindIndex(t => t != null && string.Equals(t.Id, shipped.Id, StringComparison.OrdinalIgnoreCase));
                if (idx < 0)
                    continue;
                if (Templates[idx].IsComposite)
                    continue; // already migrated, or a user-authored composite reusing the id
                Templates[idx] = shipped;
                changed = true;
            }
            return changed;
        }

        /// <summary>
        /// Merges newly shipped composite sub-layers (e.g. hex_hit electric static) into
        /// on-disk composites that were saved after the parent was promoted to Composite
        /// but before companion layers were added. Also pulls forward ripple-follow spawn
        /// settings on matching layer ids.
        /// </summary>
        private bool UpgradeCompositeLayers(ParticleTemplateLibrary defaults)
        {
            bool changed = false;
            foreach (var shipped in defaults.Templates)
            {
                if (shipped?.IsComposite != true || shipped.Layers == null)
                    continue;

                var existing = FindById(shipped.Id);
                if (existing?.IsComposite != true)
                    continue;

                existing.Layers ??= new List<ParticleTemplate>();

                foreach (var shippedLayer in shipped.Layers)
                {
                    if (shippedLayer == null || string.IsNullOrEmpty(shippedLayer.Id))
                        continue;

                    int idx = existing.Layers.FindIndex(l =>
                        l != null && string.Equals(l.Id, shippedLayer.Id, StringComparison.OrdinalIgnoreCase));

                    if (idx < 0)
                    {
                        existing.Layers.Add(shippedLayer);
                        changed = true;
                        continue;
                    }

                    var layer = existing.Layers[idx];

                    if (shippedLayer.FollowShieldRippleFront && !layer.FollowShieldRippleFront)
                    {
                        layer.FollowShieldRippleFront = true;
                        changed = true;
                    }

                    if (shippedLayer.SpawnMode == ParticleSpawnMode3D.Timed &&
                        layer.SpawnMode != ParticleSpawnMode3D.Timed)
                    {
                        layer.SpawnMode = ParticleSpawnMode3D.Timed;
                        layer.SpawnDurationSeconds = shippedLayer.SpawnDurationSeconds;
                        layer.SpawnRate = shippedLayer.SpawnRate;
                        layer.BurstSpawnCount = 0;
                        changed = true;
                    }
                    else if (layer.SpawnMode == ParticleSpawnMode3D.Timed)
                    {
                        if (layer.SpawnDurationSeconds < shippedLayer.SpawnDurationSeconds * 0.9f)
                        {
                            layer.SpawnDurationSeconds = shippedLayer.SpawnDurationSeconds;
                            changed = true;
                        }
                        if (layer.SpawnRate < shippedLayer.SpawnRate * 0.85f)
                        {
                            layer.SpawnRate = shippedLayer.SpawnRate;
                            changed = true;
                        }
                    }

                    if (shippedLayer.RippleFollowReach > 0.5f && layer.RippleFollowReach < 0.5f)
                    {
                        layer.RippleFollowReach = shippedLayer.RippleFollowReach;
                        changed = true;
                    }

                    if (layer.Lifetime > shippedLayer.Lifetime * 1.4f && shippedLayer.Lifetime > 0.05f)
                    {
                        layer.Lifetime = shippedLayer.Lifetime;
                        changed = true;
                    }

                    // Pull shorter bolt flash timings forward (hex_hit electric static, etc.).
                    if (shippedLayer.HoldDuration > 0f && layer.HoldDuration > shippedLayer.HoldDuration * 1.05f)
                    {
                        layer.HoldDuration = shippedLayer.HoldDuration;
                        changed = true;
                    }
                    if (shippedLayer.FadeOutDuration > 0f && layer.FadeOutDuration > shippedLayer.FadeOutDuration * 1.05f)
                    {
                        layer.FadeOutDuration = shippedLayer.FadeOutDuration;
                        changed = true;
                    }
                    if (shippedLayer.BranchGrowDuration > 0f && layer.BranchGrowDuration > shippedLayer.BranchGrowDuration * 1.05f)
                    {
                        layer.BranchGrowDuration = shippedLayer.BranchGrowDuration;
                        changed = true;
                    }

                    if (layer.Size < shippedLayer.Size * 0.85f)
                    {
                        layer.Size = shippedLayer.Size;
                        changed = true;
                    }

                    if (shippedLayer.BranchCount == 1 && layer.BranchCount > 1)
                    {
                        layer.BranchCount = 1;
                        changed = true;
                    }

                    if (shippedLayer.FollowShieldRippleFront && shippedLayer.SpawnDurationSeconds > 0.01f
                        && layer.SpawnDurationSeconds > shippedLayer.SpawnDurationSeconds * 1.05f)
                    {
                        layer.SpawnDurationSeconds = shippedLayer.SpawnDurationSeconds;
                        changed = true;
                    }

                    if (layer.DirectionSpreadDegrees > shippedLayer.DirectionSpreadDegrees * 1.35f)
                    {
                        layer.DirectionSpreadDegrees = shippedLayer.DirectionSpreadDegrees;
                        changed = true;
                    }
                }
            }

            return changed;
        }

        private bool SyncForceFieldDefaults(ParticleTemplateLibrary defaults)
        {
            bool changed = false;
            foreach (var shipped in defaults.Templates)
            {
                if (shipped == null || shipped.VisualType != ParticleTemplateVisualType.ForceField)
                    continue;
                var t = FindById(shipped.Id);
                if (t == null)
                    continue;

                // Pull readability defaults forward for older on-disk forcefield templates
                // (was too faint / short, and HexDensity→HexSize rename may leave 0).
                if (t.HexSize < 0.05f || t.HexSize > 2f)
                {
                    t.HexSize = shipped.HexSize;
                    changed = true;
                }
                if (t.Lifetime < shipped.Lifetime * 0.85f)
                {
                    t.Lifetime = shipped.Lifetime;
                    changed = true;
                }
                if (t.ShellColor.W < shipped.ShellColor.W * 0.85f)
                {
                    t.ShellColor = shipped.ShellColor;
                    changed = true;
                }
                if (t.LineWidth < 0.05f)
                {
                    t.LineWidth = shipped.LineWidth;
                    changed = true;
                }
            }
            return changed;
        }

        private bool NormalizeLightningDefaults()
        {
            bool changed = false;
            foreach (var t in Templates)
            {
                if (t == null || t.VisualType != ParticleTemplateVisualType.Lightning)
                    continue;

                // If a lightning template didn't explicitly opt into Timed/Burst, treat it as Burst(1).
                // This matches typical "lightning flash" behavior and fixes templates like
                // "Arc (Purple Magic)" endlessly looping.
                if (t.SpawnMode == ParticleSpawnMode3D.Constant && t.SpawnDurationSeconds <= 0f && t.BurstSpawnCount == 0)
                {
                    t.SpawnMode = ParticleSpawnMode3D.Burst;
                    t.BurstSpawnCount = 1;
                    changed = true;
                }
            }
            return changed;
        }

        /// <summary>
        /// Force well-known built-in template IDs onto the spawn mode their name implies.
        /// Older saves often have these as Constant by omission.
        /// </summary>
        private bool NormalizeNamedSpawnModes()
        {
            bool changed = false;

            void SetBurst(ParticleTemplate t, uint count)
            {
                if (t.SpawnMode == ParticleSpawnMode3D.Burst && t.BurstSpawnCount == count)
                    return;
                t.SpawnMode = ParticleSpawnMode3D.Burst;
                t.BurstSpawnCount = count;
                changed = true;
            }

            void SetTimed(ParticleTemplate t, float seconds)
            {
                if (t.SpawnMode == ParticleSpawnMode3D.Timed && Math.Abs(t.SpawnDurationSeconds - seconds) < 0.001f)
                    return;
                t.SpawnMode = ParticleSpawnMode3D.Timed;
                t.SpawnDurationSeconds = seconds;
                changed = true;
            }

            foreach (var t in Templates)
            {
                if (t == null || string.IsNullOrEmpty(t.Id))
                    continue;

                switch (t.Id.ToLowerInvariant())
                {
                    case "quad.sparks":
                        SetBurst(t, 80);
                        break;
                    case "quad.splash_drops":
                        SetBurst(t, 90);
                        break;
                    case "quad.dust_puff":
                        SetBurst(t, Math.Max(1u, t.BurstSpawnCount == 0 ? 120u : t.BurstSpawnCount));
                        break;
                    case "quad.heal_glow":
                        SetBurst(t, 90);
                        break;

                    case "quad.smoke_soft":
                        SetTimed(t, 3.0f);
                        if (Math.Abs(t.GravityScale - 1f) < 0.0001f && t.SpawnRadius <= 0f)
                        {
                            // Upgrade older Soft presets that never had gravity/radius authored.
                            t.GravityScale = 0f;
                            t.SpawnRadius = 0.15f;
                            changed = true;
                        }
                        break;
                    case "quad.smoke_small":
                    case "quad.smoke_medium":
                    case "quad.smoke_large":
                        if (t.SpawnMode != ParticleSpawnMode3D.Constant)
                        {
                            t.SpawnMode = ParticleSpawnMode3D.Constant;
                            changed = true;
                        }
                        if (Math.Abs(t.GravityScale) > 0.0001f)
                        {
                            t.GravityScale = 0f;
                            changed = true;
                        }
                        break;
                    case "quad.embers":
                        SetTimed(t, 4.0f);
                        break;
                    case "quad.poison_mist":
                        SetTimed(t, 4.0f);
                        break;
                    case "quad.fire_bonfire":
                        SetTimed(t, t.SpawnDurationSeconds > 0f ? t.SpawnDurationSeconds : 6.0f);
                        break;

                    case "ribbon.sword_trail":
                        SetTimed(t, 0.6f);
                        break;
                    case "ribbon.energy_beam":
                        SetTimed(t, 1.2f);
                        break;
                    case "ribbon.fire_whip":
                        SetTimed(t, 0.7f);
                        break;
                    case "ribbon.ice_trail":
                        SetTimed(t, 0.8f);
                        break;
                    case "ribbon.poison_stream":
                        SetTimed(t, 2.0f);
                        break;

                    // Ambient / continuous — leave Constant:
                    // fire_small, magic_motes, snow_flurry, bubbles, water_stream
                }
            }

            return changed;
        }

        public void Save(string? path = null)
        {
            path ??= ResolveLibraryPath();
            string dir = Path.GetDirectoryName(path) ?? "";
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            string json = JsonSerializer.Serialize(this, JsonOptions);
            File.WriteAllText(path, json);
        }

        public ParticleTemplate? FindById(string id) =>
            Templates.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));

        private static ParticleTemplateLibrary CreateDefaultLibrary()
        {
            var lib = new ParticleTemplateLibrary();

            // ── Debug (listed first in browser: Category "Debug") ───────────────
            // Omnidirectional arcs that rise then fall under gravity — for validating
            // path-history ribbon trails through turns / direction changes.
            lib.Templates.Add(new ParticleTemplate
            {
                Id = "ribbon.debug_gravity_arcs",
                Name = "Debug Ribbon (Omni Gravity Arcs)",
                Category = "Debug",
                VisualType = ParticleTemplateVisualType.Ribbon,
                SpawnMode = ParticleSpawnMode3D.Constant,
                SpawnRate = 48f,
                Lifetime = 2.8f,
                Size = 0.14f,
                RibbonWidth = 0.14f,
                NodeSpacing = 0.045f,
                Stiffness = 0.95f,
                TrailDrag = 0.35f,
                InitialVelocity = new Vector3(0f, 7.5f, 0f),
                VelocityVariance = 6.5f,
                StartColor = new Vector4(1.0f, 0.85f, 0.15f, 1.0f),
                EndColor = new Vector4(1.0f, 0.15f, 0.05f, 0.0f),
                MaxParticles = 4096
            });

            // Halo hex shield: rotate FX gizmo so local +Z aims the impact pole.
            // Composite: the sphere/hex shield itself plus a quick companion spark
            // burst fired straight out through the same impact point (local +Z, so
            // it stays aimed with the shield when the gizmo is re-rotated) — pairs
            // the slow-building hex reveal with an immediate, punchy hit reaction.
            const float hexHitRadius = 2.75f;
            const float hexHitLifetime = 3.8f;
            const float hexHitRippleSpeed = 1.35f;
            lib.Templates.Add(new ParticleTemplate
            {
                Id = "forcefield.hex_hit",
                Name = "Force Field (Hex Hit)",
                Category = "Debug",
                VisualType = ParticleTemplateVisualType.Composite,
                Layers =
                {
                    new ParticleTemplate
                    {
                        Id = "forcefield.hex_hit.shield",
                        Name = "Shield",
                        VisualType = ParticleTemplateVisualType.ForceField,
                        SpawnMode = ParticleSpawnMode3D.Burst,
                        BurstSpawnCount = 1,
                        Lifetime = hexHitLifetime,
                        Size = hexHitRadius,
                        HexSize = 0.42f,
                        LineWidth = 0.16f,
                        RippleSpeed = hexHitRippleSpeed,
                        RippleWidth = 0.22f,
                        ImpactIntensity = 1.15f,
                        IdleShell = false,
                        ShellColor = new Vector4(0.25f, 0.78f, 1.0f, 0.55f),
                        RippleColor = new Vector4(0.75f, 0.98f, 1.0f, 1.0f),
                        MaxParticles = 32
                    },
                    new ParticleTemplate
                    {
                        Id = "forcefield.hex_hit.sparks",
                        Name = "Impact Sparks",
                        VisualType = ParticleTemplateVisualType.Quad,
                        SpawnMode = ParticleSpawnMode3D.Burst,
                        BurstSpawnCount = 55,
                        SpawnRate = 140f,
                        Lifetime = 0.45f,
                        Size = 0.09f,
                        StartColor = new Vector4(0.85f, 0.98f, 1.0f, 1.0f),
                        EndColor = new Vector4(0.25f, 0.78f, 1.0f, 0.0f),
                        // Forward cone along local +Z (impact aim) with lateral fan — little reverse.
                        InitialVelocity = new Vector3(0f, 0f, 3.2f),
                        VelocityVariance = 0f,
                        InitialVelocityMin = new Vector3(-1.8f, -1.2f, 1.2f),
                        InitialVelocityMax = new Vector3(1.8f, 1.2f, 5.5f),
                        MaxParticles = 128,
                        // Anchor the burst's origin to the sphere's impact pole (local
                        // +Z * shield radius) instead of the FX's center — this is the
                        // exact point the hex ripple radiates from. LocalSpawnOffset
                        // keeps tracking this correctly (rotated + scaled with the FX)
                        // if the gizmo is later re-aimed or the effect is rescaled.
                        LocalOffset = new Vector3(0f, 0f, hexHitRadius),
                        // Reach/size were authored for a hexHitRadius-sized shield —
                        // rescale live if the sibling Shield layer's Radius is edited.
                        RadiusScaleReference = hexHitRadius
                    },
                    new ParticleTemplate
                    {
                        Id = "forcefield.hex_hit.ribbon_sparks",
                        Name = "Ember Trails",
                        VisualType = ParticleTemplateVisualType.Ribbon,
                        SpawnMode = ParticleSpawnMode3D.Burst,
                        BurstSpawnCount = 40,
                        SpawnRate = 120f,
                        // Long enough + tight NodeSpacing to fill most of the 24-node
                        // ribbon history buffer for a proper trailing streak.
                        Lifetime = 0.7f,
                        Size = 0.028f,
                        RibbonWidth = 0.028f,
                        NodeSpacing = 0.028f,
                        Stiffness = 0.82f,
                        TrailDrag = 3.6f,
                        // Same impact aim as the quad sparks; variance fans them out.
                        InitialVelocity = new Vector3(0f, 0f, 4.2f),
                        VelocityVariance = 3.2f,
                        StartColor = new Vector4(1.0f, 0.78f, 0.28f, 0.95f),
                        EndColor = new Vector4(1.0f, 0.22f, 0.04f, 0.0f),
                        MaxParticles = 128,
                        LocalOffset = new Vector3(0f, 0f, hexHitRadius),
                        RadiusScaleReference = hexHitRadius
                    },
                    new ParticleTemplate
                    {
                        Id = "forcefield.hex_hit.static",
                        Name = "Electric Static",
                        VisualType = ParticleTemplateVisualType.Lightning,
                        // Timed only while the hex ripple is sweeping (not the full shield
                        // Lifetime — the grid finishes earlier when RippleSpeed > 1).
                        SpawnMode = ParticleSpawnMode3D.Timed,
                        SpawnDurationSeconds = hexHitLifetime / hexHitRippleSpeed,
                        // Higher rate + short Lifetime below keeps several bolts alive
                        // at once (a modest "sphere of bolts" scattered around the
                        // current ring) without ever feeling crowded.
                        SpawnRate = 5f,
                        Size = 0.17f,
                        BranchCount = 1,
                        BranchGrowDuration = 0.03f,
                        // Short flash: long hold/fade was lingering after the hex ripple.
                        HoldDuration = 0.12f,
                        FadeOutDuration = 0.18f,
                        DisplacementScale = 0.22f,
                        Chaos = 4.0f,
                        SegmentLength = 0.26f,
                        TargetOffset = new Vector3(0f, 0f, 2.0f),
                        RippleFollowReach = 0.95f,
                        DirectionSpreadDegrees = 8f,
                        FollowShieldRippleFront = true,
                        CoreColor = new Vector4(0.85f, 0.95f, 1.0f, 1.0f),
                        GlowColor = new Vector4(0.45f, 0.75f, 1.0f, 0.40f),
                        MaxParticles = 256,
                        // Fallback anchor (impact pole) before the first sync runs / if
                        // no ForceField sibling is found; overridden every frame once
                        // FollowShieldRippleFront is active.
                        LocalOffset = new Vector3(0f, 0f, hexHitRadius),
                        // Reach/size were authored for a hexHitRadius-sized shield —
                        // rescale live if the sibling Shield layer's Radius is edited.
                        RadiusScaleReference = hexHitRadius
                    }
                }
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "forcefield.idle_shell",
                Name = "Force Field (Idle Shell)",
                Category = "Debug",
                VisualType = ParticleTemplateVisualType.ForceField,
                SpawnMode = ParticleSpawnMode3D.Burst,
                BurstSpawnCount = 1,
                Lifetime = 10.0f,
                Size = 2.5f,
                HexSize = 0.36f,
                LineWidth = 0.14f,
                RippleSpeed = 0.45f,
                RippleWidth = 0.25f,
                ImpactIntensity = 0.55f,
                IdleShell = true,
                ShellColor = new Vector4(0.22f, 0.65f, 1.0f, 0.42f),
                RippleColor = new Vector4(0.50f, 0.90f, 1.0f, 1.0f),
                MaxParticles = 16
            });

            // ── Afterburner ───────────────────────────────────────────────────
            lib.Templates.Add(new ParticleTemplate
            {
                Id = "afterburner.lavender_jet",
                Name = "Afterburner (Lavender Jet)",
                Category = "Afterburner",
                VisualType = ParticleTemplateVisualType.Afterburner,
                SpawnMode = ParticleSpawnMode3D.Constant,
                SpawnRate = 1f,
                Lifetime = 3600f,
                MaxParticles = 1,
                StartRadius = 0.32f,
                EndRadius = 0.08f,
                Length = 2.2f,
                CoreColor = new Vector4(0.95f, 0.92f, 1.0f, 1.0f),
                GlowColor = new Vector4(0.50f, 0.40f, 0.95f, 0.85f),
                DiamondCount = 7f,
                DiamondSpacing = 0.08f,
                DiamondBrightness = 1.85f,
                FlickerSpeed = 14f,
                Opacity = 1f,
                EmissiveStrength = 1.85f,
                SoftDepthFade = 0.1f,
                BlendMode = ParticleBlendMode.Additive,
                EnableRibbon = true,
                RibbonWidth = 0.06f,
                RibbonNodeSpacing = 0.04f,
                RibbonLifetime = 0.6f,
                RibbonStartColor = new Vector4(0.75f, 0.65f, 1f, 0.7f),
                RibbonEndColor = new Vector4(0.35f, 0.25f, 0.7f, 0f),
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "afterburner.hot_orange",
                Name = "Afterburner (Hot Orange)",
                Category = "Afterburner",
                VisualType = ParticleTemplateVisualType.Afterburner,
                SpawnMode = ParticleSpawnMode3D.Constant,
                SpawnRate = 1f,
                Lifetime = 3600f,
                MaxParticles = 1,
                StartRadius = 0.40f,
                EndRadius = 0.10f,
                Length = 2.0f,
                CoreColor = new Vector4(1.0f, 0.95f, 0.55f, 1.0f),
                GlowColor = new Vector4(1.0f, 0.40f, 0.08f, 0.9f),
                DiamondCount = 6f,
                DiamondSpacing = 0.08f,
                DiamondBrightness = 2.0f,
                FlickerSpeed = 18f,
                Opacity = 1f,
                EmissiveStrength = 2.0f,
                SoftDepthFade = 0.08f,
                BlendMode = ParticleBlendMode.Additive,
                EnableRibbon = true,
                RibbonWidth = 0.07f,
                RibbonNodeSpacing = 0.035f,
                RibbonLifetime = 0.55f,
                RibbonStartColor = new Vector4(1f, 0.55f, 0.15f, 0.8f),
                RibbonEndColor = new Vector4(1f, 0.2f, 0.05f, 0f),
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "afterburner.blue_scifi",
                Name = "Afterburner (Blue Sci-Fi)",
                Category = "Afterburner",
                VisualType = ParticleTemplateVisualType.Afterburner,
                SpawnMode = ParticleSpawnMode3D.Constant,
                SpawnRate = 1f,
                Lifetime = 3600f,
                MaxParticles = 1,
                StartRadius = 0.28f,
                EndRadius = 0.06f,
                Length = 2.6f,
                CoreColor = new Vector4(0.80f, 0.95f, 1.0f, 1.0f),
                GlowColor = new Vector4(0.20f, 0.50f, 1.0f, 0.88f),
                DiamondCount = 8f,
                DiamondSpacing = 0.07f,
                DiamondBrightness = 1.9f,
                FlickerSpeed = 10f,
                Opacity = 1f,
                EmissiveStrength = 1.8f,
                SoftDepthFade = 0.1f,
                BlendMode = ParticleBlendMode.Additive,
                EnableRibbon = true,
                RibbonWidth = 0.05f,
                RibbonNodeSpacing = 0.04f,
                RibbonLifetime = 0.65f,
                RibbonStartColor = new Vector4(0.45f, 0.75f, 1f, 0.75f),
                RibbonEndColor = new Vector4(0.1f, 0.3f, 0.8f, 0f),
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "afterburner.idle_low_thrust",
                Name = "Afterburner (Idle Low-Thrust)",
                Category = "Afterburner",
                VisualType = ParticleTemplateVisualType.Afterburner,
                SpawnMode = ParticleSpawnMode3D.Constant,
                SpawnRate = 1f,
                Lifetime = 3600f,
                MaxParticles = 1,
                StartRadius = 0.16f,
                EndRadius = 0.04f,
                Length = 0.85f,
                CoreColor = new Vector4(0.70f, 0.78f, 0.90f, 0.7f),
                GlowColor = new Vector4(0.35f, 0.40f, 0.55f, 0.25f),
                DiamondCount = 3f,
                DiamondSpacing = 0.09f,
                DiamondBrightness = 0.7f,
                FlickerSpeed = 6f,
                Opacity = 0.65f,
                EmissiveStrength = 0.7f,
                SoftDepthFade = 0.08f,
                BlendMode = ParticleBlendMode.Alpha,
                EnableRibbon = true,
                RibbonWidth = 0.03f,
                RibbonNodeSpacing = 0.03f,
                RibbonLifetime = 0.4f,
                RibbonStartColor = new Vector4(0.5f, 0.55f, 0.7f, 0.4f),
                RibbonEndColor = new Vector4(0.25f, 0.3f, 0.4f, 0f),
            });

            // ── Quads ─────────────────────────────────────────────────────────
            lib.Templates.Add(new ParticleTemplate
            {
                Id = "quad.fire_small",
                Name = "Fire (Small)",
                Category = "Fire",
                VisualType = ParticleTemplateVisualType.Quad,
                SpawnRate = 55f,
                Lifetime = 1.25f,
                Size = 0.16f,
                StartColor = new Vector4(1.0f, 0.75f, 0.30f, 0.85f),
                EndColor = new Vector4(0.9f, 0.15f, 0.05f, 0.0f),
                InitialVelocity = new Vector3(0f, 1.6f, 0f),
                VelocityVariance = 0f,
                InitialVelocityMin = new Vector3(-0.45f, 1.1f, -0.45f),
                InitialVelocityMax = new Vector3(0.45f, 2.4f, 0.45f),
                MaxParticles = 4096
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "quad.smoke_soft",
                Name = "Smoke (Soft)",
                Category = "Smoke",
                VisualType = ParticleTemplateVisualType.Quad,
                SpawnMode = ParticleSpawnMode3D.Timed,
                SpawnDurationSeconds = 3.0f,
                SpawnRate = 28f,
                Lifetime = 3.8f,
                Size = 0.28f,
                StartColor = new Vector4(0.45f, 0.45f, 0.48f, 0.25f),
                EndColor = new Vector4(0.25f, 0.25f, 0.28f, 0.0f),
                InitialVelocity = new Vector3(0f, 0.55f, 0f),
                VelocityVariance = 0f,
                InitialVelocityMin = new Vector3(-0.35f, 0.35f, -0.35f),
                InitialVelocityMax = new Vector3(0.35f, 0.85f, 0.35f),
                GravityScale = 0f,
                SpawnRadius = 0.15f,
                CollideWithScene = true,
                CollisionResponse = ParticleCollisionResponse.StickSlide,
                CollisionFriction = 0.4f,
                MaxParticles = 4096
            });

            // Continuous chimney-style smoke — no gravity, constant emit, sized by spawn radius.
            lib.Templates.Add(new ParticleTemplate
            {
                Id = "quad.smoke_small",
                Name = "Smoke (Small)",
                Category = "Smoke",
                VisualType = ParticleTemplateVisualType.Quad,
                SpawnMode = ParticleSpawnMode3D.Constant,
                SpawnRate = 18f,
                Lifetime = 3.2f,
                Size = 0.18f,
                StartColor = new Vector4(0.50f, 0.50f, 0.52f, 0.28f),
                EndColor = new Vector4(0.30f, 0.30f, 0.32f, 0.0f),
                InitialVelocity = new Vector3(0f, 0.45f, 0f),
                VelocityVariance = 0f,
                InitialVelocityMin = new Vector3(-0.12f, 0.35f, -0.12f),
                InitialVelocityMax = new Vector3(0.12f, 0.6f, 0.12f),
                GravityScale = 0f,
                SpawnRadius = 0f, // point spawn at origin
                CollideWithScene = true,
                CollisionResponse = ParticleCollisionResponse.StickSlide,
                CollisionFriction = 0.45f,
                CollisionRadius = 0.04f,
                MaxParticles = 2048
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "quad.smoke_medium",
                Name = "Smoke (Medium)",
                Category = "Smoke",
                VisualType = ParticleTemplateVisualType.Quad,
                SpawnMode = ParticleSpawnMode3D.Constant,
                SpawnRate = 32f,
                Lifetime = 4.0f,
                Size = 0.32f,
                StartColor = new Vector4(0.42f, 0.42f, 0.45f, 0.30f),
                EndColor = new Vector4(0.22f, 0.22f, 0.25f, 0.0f),
                InitialVelocity = new Vector3(0f, 0.55f, 0f),
                VelocityVariance = 0f,
                InitialVelocityMin = new Vector3(-0.22f, 0.4f, -0.22f),
                InitialVelocityMax = new Vector3(0.22f, 0.75f, 0.22f),
                GravityScale = 0f,
                SpawnRadius = 0.35f,
                CollideWithScene = true,
                CollisionResponse = ParticleCollisionResponse.StickSlide,
                CollisionFriction = 0.4f,
                CollisionRadius = 0.06f,
                MaxParticles = 4096
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "quad.smoke_large",
                Name = "Smoke (Large)",
                Category = "Smoke",
                VisualType = ParticleTemplateVisualType.Quad,
                SpawnMode = ParticleSpawnMode3D.Constant,
                SpawnRate = 48f,
                Lifetime = 5.2f,
                Size = 0.55f,
                StartColor = new Vector4(0.38f, 0.38f, 0.40f, 0.32f),
                EndColor = new Vector4(0.18f, 0.18f, 0.20f, 0.0f),
                InitialVelocity = new Vector3(0f, 0.65f, 0f),
                VelocityVariance = 0f,
                InitialVelocityMin = new Vector3(-0.35f, 0.45f, -0.35f),
                InitialVelocityMax = new Vector3(0.35f, 0.95f, 0.35f),
                GravityScale = 0f,
                SpawnRadius = 0.85f,
                CollideWithScene = true,
                CollisionResponse = ParticleCollisionResponse.StickSlide,
                CollisionFriction = 0.35f,
                CollisionRadius = 0.08f,
                MaxParticles = 8192
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "quad.sparks",
                Name = "Sparks",
                Category = "Fire",
                VisualType = ParticleTemplateVisualType.Quad,
                SpawnMode = ParticleSpawnMode3D.Burst,
                BurstSpawnCount = 80,
                SpawnRate = 120f,
                Lifetime = 0.65f,
                Size = 0.08f,
                StartColor = new Vector4(1.0f, 0.95f, 0.65f, 1.0f),
                EndColor = new Vector4(1.0f, 0.35f, 0.10f, 0.0f),
                InitialVelocity = new Vector3(0f, 2.2f, 0f),
                VelocityVariance = 0f,
                InitialVelocityMin = new Vector3(-1.8f, 0.5f, -1.8f),
                InitialVelocityMax = new Vector3(1.8f, 4.0f, 1.8f),
                MaxParticles = 4096
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "quad.magic_motes",
                Name = "Magic Motes",
                Category = "Magic",
                VisualType = ParticleTemplateVisualType.Quad,
                SpawnRate = 40f,
                Lifetime = 3.0f,
                Size = 0.10f,
                StartColor = new Vector4(0.55f, 0.85f, 1.0f, 0.65f),
                EndColor = new Vector4(0.10f, 0.30f, 1.0f, 0.0f),
                InitialVelocity = new Vector3(0f, 0.65f, 0f),
                VelocityVariance = 0f,
                InitialVelocityMin = new Vector3(-0.55f, 0.25f, -0.55f),
                InitialVelocityMax = new Vector3(0.55f, 1.15f, 0.55f),
                MaxParticles = 4096
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "quad.splash_drops",
                Name = "Splash (Drops)",
                Category = "Water",
                VisualType = ParticleTemplateVisualType.Quad,
                SpawnMode = ParticleSpawnMode3D.Burst,
                BurstSpawnCount = 90,
                SpawnRate = 90f,
                Lifetime = 0.95f,
                Size = 0.10f,
                StartColor = new Vector4(0.35f, 0.75f, 1.0f, 0.70f),
                EndColor = new Vector4(0.15f, 0.45f, 1.0f, 0.0f),
                InitialVelocity = new Vector3(0f, 2.0f, 0f),
                VelocityVariance = 0f,
                InitialVelocityMin = new Vector3(-1.4f, 0.6f, -1.4f),
                InitialVelocityMax = new Vector3(1.4f, 3.4f, 1.4f),
                MaxParticles = 4096
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "quad.fire_bonfire",
                Name = "Fire (Bonfire)",
                Category = "Fire",
                VisualType = ParticleTemplateVisualType.Quad,
                SpawnMode = ParticleSpawnMode3D.Timed,
                SpawnDurationSeconds = 6.0f,
                SpawnRate = 140f,
                Lifetime = 1.6f,
                Size = 0.22f,
                StartColor = new Vector4(1.0f, 0.70f, 0.25f, 0.85f),
                EndColor = new Vector4(0.85f, 0.12f, 0.05f, 0.0f),
                InitialVelocity = new Vector3(0f, 1.9f, 0f),
                VelocityVariance = 0f,
                InitialVelocityMin = new Vector3(-0.7f, 1.2f, -0.7f),
                InitialVelocityMax = new Vector3(0.7f, 3.1f, 0.7f),
                MaxParticles = 8192
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "quad.embers",
                Name = "Embers",
                Category = "Fire",
                VisualType = ParticleTemplateVisualType.Quad,
                SpawnMode = ParticleSpawnMode3D.Timed,
                SpawnDurationSeconds = 4.0f,
                SpawnRate = 70f,
                Lifetime = 2.6f,
                Size = 0.10f,
                StartColor = new Vector4(1.0f, 0.55f, 0.18f, 0.65f),
                EndColor = new Vector4(0.9f, 0.12f, 0.05f, 0.0f),
                InitialVelocity = new Vector3(0f, 0.85f, 0f),
                VelocityVariance = 0f,
                InitialVelocityMin = new Vector3(-0.9f, 0.35f, -0.9f),
                InitialVelocityMax = new Vector3(0.9f, 1.7f, 0.9f),
                MaxParticles = 4096
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "quad.dust_puff",
                Name = "Dust Puff",
                Category = "Dust",
                VisualType = ParticleTemplateVisualType.Quad,
                SpawnMode = ParticleSpawnMode3D.Burst,
                BurstSpawnCount = 120,
                SpawnRate = 45f,
                Lifetime = 1.35f,
                Size = 0.26f,
                StartColor = new Vector4(0.55f, 0.50f, 0.42f, 0.35f),
                EndColor = new Vector4(0.35f, 0.32f, 0.28f, 0.0f),
                // Radial floor wash — mostly XZ, almost no vertical (thruster-style).
                InitialVelocity = new Vector3(0f, 0.15f, 0f),
                VelocityVariance = 0f,
                InitialVelocityMin = new Vector3(-1.0f, 0.0f, -1.0f),
                InitialVelocityMax = new Vector3(1.0f, 0.45f, 1.0f),
                MaxParticles = 4096
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "quad.snow_flurry",
                Name = "Snow Flurry",
                Category = "Weather",
                VisualType = ParticleTemplateVisualType.Quad,
                SpawnRate = 90f,
                Lifetime = 4.5f,
                Size = 0.08f,
                StartColor = new Vector4(0.95f, 0.98f, 1.0f, 0.45f),
                EndColor = new Vector4(0.95f, 0.98f, 1.0f, 0.0f),
                InitialVelocity = new Vector3(0f, -0.1f, 0f),
                VelocityVariance = 0f,
                InitialVelocityMin = new Vector3(-0.4f, -0.35f, -0.4f),
                InitialVelocityMax = new Vector3(0.4f, 0.15f, 0.4f),
                MaxParticles = 8192
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "quad.heal_glow",
                Name = "Heal Glow",
                Category = "Magic",
                VisualType = ParticleTemplateVisualType.Quad,
                SpawnMode = ParticleSpawnMode3D.Burst,
                BurstSpawnCount = 90,
                SpawnRate = 55f,
                Lifetime = 2.2f,
                Size = 0.14f,
                StartColor = new Vector4(0.55f, 1.0f, 0.75f, 0.55f),
                EndColor = new Vector4(0.10f, 0.75f, 0.35f, 0.0f),
                InitialVelocity = new Vector3(0f, 0.6f, 0f),
                VelocityVariance = 0f,
                InitialVelocityMin = new Vector3(-0.2f, 0.4f, -0.2f),
                InitialVelocityMax = new Vector3(0.2f, 0.9f, 0.2f),
                MaxParticles = 4096
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "quad.poison_mist",
                Name = "Poison Mist",
                Category = "Magic",
                VisualType = ParticleTemplateVisualType.Quad,
                SpawnMode = ParticleSpawnMode3D.Timed,
                SpawnDurationSeconds = 4.0f,
                SpawnRate = 40f,
                Lifetime = 3.5f,
                Size = 0.26f,
                StartColor = new Vector4(0.45f, 1.0f, 0.25f, 0.22f),
                EndColor = new Vector4(0.10f, 0.35f, 0.10f, 0.0f),
                InitialVelocity = new Vector3(0f, 0.35f, 0f),
                VelocityVariance = 0f,
                InitialVelocityMin = new Vector3(-0.3f, 0.15f, -0.3f),
                InitialVelocityMax = new Vector3(0.3f, 0.55f, 0.3f),
                MaxParticles = 4096
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "quad.bubbles",
                Name = "Bubbles",
                Category = "Water",
                VisualType = ParticleTemplateVisualType.Quad,
                SpawnRate = 35f,
                Lifetime = 3.4f,
                Size = 0.12f,
                StartColor = new Vector4(0.65f, 0.9f, 1.0f, 0.30f),
                EndColor = new Vector4(0.65f, 0.9f, 1.0f, 0.0f),
                InitialVelocity = new Vector3(0f, 0.55f, 0f),
                VelocityVariance = 0f,
                InitialVelocityMin = new Vector3(-0.22f, 0.35f, -0.22f),
                InitialVelocityMax = new Vector3(0.22f, 0.85f, 0.22f),
                MaxParticles = 4096
            });

            // ── Trails (tip-driven wing-tip / attach ribbons + ballistic sword trail) ──
            lib.Templates.Add(new ParticleTemplate
            {
                Id = "trail.wingtip_skinny",
                Name = "Trail (Wingtip Skinny)",
                Category = "Trails",
                VisualType = ParticleTemplateVisualType.Ribbon,
                TipDriven = true,
                SpawnMode = ParticleSpawnMode3D.Constant,
                Lifetime = 0.5f,
                Size = 0.014f,
                RibbonWidth = 0.014f,
                NodeSpacing = 0.028f,
                Stiffness = 0.92f,
                TrailDrag = 0f,
                StartColor = new Vector4(0.55f, 0.85f, 1.0f, 0.85f),
                EndColor = new Vector4(0.15f, 0.35f, 1.0f, 0.0f),
                MaxParticles = 1
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "trail.wingtip_thin",
                Name = "Trail (Wingtip Thin)",
                Category = "Trails",
                VisualType = ParticleTemplateVisualType.Ribbon,
                TipDriven = true,
                SpawnMode = ParticleSpawnMode3D.Constant,
                Lifetime = 0.65f,
                Size = 0.028f,
                RibbonWidth = 0.028f,
                NodeSpacing = 0.032f,
                Stiffness = 0.9f,
                TrailDrag = 0f,
                StartColor = new Vector4(0.75f, 0.95f, 1.0f, 0.8f),
                EndColor = new Vector4(0.2f, 0.45f, 1.0f, 0.0f),
                MaxParticles = 1
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "trail.contrail",
                Name = "Trail (Contrail)",
                Category = "Trails",
                VisualType = ParticleTemplateVisualType.Ribbon,
                TipDriven = true,
                SpawnMode = ParticleSpawnMode3D.Constant,
                Lifetime = 1.2f,
                Size = 0.045f,
                RibbonWidth = 0.045f,
                NodeSpacing = 0.04f,
                Stiffness = 0.82f,
                TrailDrag = 0f,
                StartColor = new Vector4(0.95f, 0.97f, 1.0f, 0.55f),
                EndColor = new Vector4(0.75f, 0.82f, 0.95f, 0.0f),
                MaxParticles = 1
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "trail.plasma",
                Name = "Trail (Plasma)",
                Category = "Trails",
                VisualType = ParticleTemplateVisualType.Ribbon,
                TipDriven = true,
                SpawnMode = ParticleSpawnMode3D.Constant,
                Lifetime = 0.55f,
                Size = 0.035f,
                RibbonWidth = 0.035f,
                NodeSpacing = 0.03f,
                Stiffness = 0.94f,
                TrailDrag = 0f,
                StartColor = new Vector4(0.45f, 1.0f, 0.95f, 0.9f),
                EndColor = new Vector4(0.55f, 0.2f, 1.0f, 0.0f),
                MaxParticles = 1
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "trail.ember",
                Name = "Trail (Ember)",
                Category = "Trails",
                VisualType = ParticleTemplateVisualType.Ribbon,
                TipDriven = true,
                SpawnMode = ParticleSpawnMode3D.Constant,
                Lifetime = 0.7f,
                Size = 0.04f,
                RibbonWidth = 0.04f,
                NodeSpacing = 0.035f,
                Stiffness = 0.88f,
                TrailDrag = 0f,
                StartColor = new Vector4(1.0f, 0.55f, 0.15f, 0.85f),
                EndColor = new Vector4(1.0f, 0.12f, 0.02f, 0.0f),
                MaxParticles = 1
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "trail.flare_match",
                Name = "Trail (Flare Match)",
                Category = "Trails",
                VisualType = ParticleTemplateVisualType.Ribbon,
                TipDriven = true,
                SpawnMode = ParticleSpawnMode3D.Constant,
                Lifetime = 0.5f,
                Size = 0.014f,
                RibbonWidth = 0.014f,
                NodeSpacing = 0.025f,
                Stiffness = 0.92f,
                TrailDrag = 0f,
                StartColor = new Vector4(0.55f, 0.82f, 1.0f, 0.75f),
                EndColor = new Vector4(0.2f, 0.35f, 1.0f, 0.0f),
                MaxParticles = 1
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "ribbon.sword_trail",
                Name = "Ribbon (Sword Trail)",
                Category = "Trails",
                VisualType = ParticleTemplateVisualType.Ribbon,
                TipDriven = false,
                SpawnMode = ParticleSpawnMode3D.Timed,
                SpawnDurationSeconds = 0.6f,
                SpawnRate = 60f,
                Lifetime = 1.0f,
                Size = 0.10f,
                RibbonWidth = 0.10f,
                NodeSpacing = 0.06f,
                Stiffness = 0.90f,
                TrailDrag = 2.8f,
                InitialVelocity = new Vector3(2.2f, 0.4f, 0.0f),
                VelocityVariance = 0.45f,
                StartColor = new Vector4(0.75f, 0.95f, 1.0f, 0.85f),
                EndColor = new Vector4(0.15f, 0.35f, 1.0f, 0.0f),
                MaxParticles = 4096
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "ribbon.water_stream",
                Name = "Ribbon (Water Stream)",
                Category = "Water",
                VisualType = ParticleTemplateVisualType.Ribbon,
                SpawnRate = 75f,
                Lifetime = 1.3f,
                Size = 0.12f,
                RibbonWidth = 0.14f,
                NodeSpacing = 0.05f,
                Stiffness = 0.75f,
                TrailDrag = 3.5f,
                InitialVelocity = new Vector3(0.0f, -2.2f, 0.0f),
                VelocityVariance = 0.35f,
                StartColor = new Vector4(0.25f, 0.65f, 1.0f, 0.70f),
                EndColor = new Vector4(0.10f, 0.35f, 1.0f, 0.0f),
                MaxParticles = 4096
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "ribbon.energy_beam",
                Name = "Ribbon (Energy Beam)",
                Category = "Energy",
                VisualType = ParticleTemplateVisualType.Ribbon,
                SpawnMode = ParticleSpawnMode3D.Timed,
                SpawnDurationSeconds = 1.2f,
                SpawnRate = 45f,
                Lifetime = 1.6f,
                Size = 0.12f,
                RibbonWidth = 0.18f,
                NodeSpacing = 0.07f,
                Stiffness = 0.92f,
                TrailDrag = 1.9f,
                InitialVelocity = new Vector3(0.0f, 3.2f, 0.0f),
                VelocityVariance = 0.2f,
                StartColor = new Vector4(1.0f, 0.35f, 0.95f, 0.70f),
                EndColor = new Vector4(0.35f, 0.05f, 1.0f, 0.0f),
                MaxParticles = 4096
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "ribbon.fire_whip",
                Name = "Ribbon (Fire Whip)",
                Category = "Fire",
                VisualType = ParticleTemplateVisualType.Ribbon,
                SpawnMode = ParticleSpawnMode3D.Timed,
                SpawnDurationSeconds = 0.7f,
                SpawnRate = 70f,
                Lifetime = 0.9f,
                Size = 0.12f,
                RibbonWidth = 0.16f,
                NodeSpacing = 0.05f,
                Stiffness = 0.88f,
                TrailDrag = 3.2f,
                InitialVelocity = new Vector3(1.6f, 2.0f, 0.6f),
                VelocityVariance = 0.55f,
                StartColor = new Vector4(1.0f, 0.62f, 0.22f, 0.75f),
                EndColor = new Vector4(1.0f, 0.15f, 0.08f, 0.0f),
                MaxParticles = 4096
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "ribbon.ice_trail",
                Name = "Ribbon (Ice Trail)",
                Category = "Ice",
                VisualType = ParticleTemplateVisualType.Ribbon,
                SpawnMode = ParticleSpawnMode3D.Timed,
                SpawnDurationSeconds = 0.8f,
                SpawnRate = 55f,
                Lifetime = 1.4f,
                Size = 0.10f,
                RibbonWidth = 0.14f,
                NodeSpacing = 0.06f,
                Stiffness = 0.92f,
                TrailDrag = 2.4f,
                InitialVelocity = new Vector3(-1.4f, 0.8f, 1.1f),
                VelocityVariance = 0.3f,
                StartColor = new Vector4(0.65f, 0.90f, 1.0f, 0.65f),
                EndColor = new Vector4(0.15f, 0.40f, 1.0f, 0.0f),
                MaxParticles = 4096
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "ribbon.poison_stream",
                Name = "Ribbon (Poison Stream)",
                Category = "Magic",
                VisualType = ParticleTemplateVisualType.Ribbon,
                SpawnMode = ParticleSpawnMode3D.Timed,
                SpawnDurationSeconds = 2.0f,
                SpawnRate = 60f,
                Lifetime = 1.8f,
                Size = 0.12f,
                RibbonWidth = 0.16f,
                NodeSpacing = 0.07f,
                Stiffness = 0.78f,
                TrailDrag = 3.8f,
                InitialVelocity = new Vector3(0.4f, 1.1f, 0.3f),
                VelocityVariance = 0.4f,
                StartColor = new Vector4(0.55f, 1.0f, 0.25f, 0.50f),
                EndColor = new Vector4(0.10f, 0.35f, 0.10f, 0.0f),
                MaxParticles = 4096
            });

            // ── Lightning ────────────────────────────────────────────────────
            lib.Templates.Add(new ParticleTemplate
            {
                Id = "lightning.arc_short",
                Name = "Lightning (Short Arc)",
                Category = "Electric",
                VisualType = ParticleTemplateVisualType.Lightning,
                SpawnMode = ParticleSpawnMode3D.Burst,
                BurstSpawnCount = 1,
                SpawnRate = 12f,
                Lifetime = 0.35f,
                Size = 0.15f,
                BranchCount = 2,
                DisplacementScale = 0.28f,
                Chaos = 5.5f,
                SegmentLength = 0.22f,
                TargetOffset = new Vector3(0, 2.5f, 0),
                CoreColor = new Vector4(0.80f, 0.95f, 1.0f, 1.0f),
                GlowColor = new Vector4(0.25f, 0.55f, 1.0f, 0.45f),
                MaxParticles = 2048
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "lightning.arc_long",
                Name = "Lightning (Long Arc)",
                Category = "Electric",
                VisualType = ParticleTemplateVisualType.Lightning,
                SpawnMode = ParticleSpawnMode3D.Burst,
                BurstSpawnCount = 1,
                SpawnRate = 7f,
                Lifetime = 0.55f,
                Size = 0.18f,
                BranchCount = 3,
                DisplacementScale = 0.42f,
                Chaos = 7.0f,
                SegmentLength = 0.28f,
                TargetOffset = new Vector3(0, 4.5f, 0),
                CoreColor = new Vector4(0.75f, 0.90f, 1.0f, 1.0f),
                GlowColor = new Vector4(0.20f, 0.50f, 1.0f, 0.40f),
                MaxParticles = 2048
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "lightning.chain",
                Name = "Lightning (Chain)",
                Category = "Electric",
                VisualType = ParticleTemplateVisualType.Lightning,
                SpawnMode = ParticleSpawnMode3D.Burst,
                BurstSpawnCount = 1,
                SpawnRate = 10f,
                Lifetime = 0.45f,
                Size = 0.16f,
                BranchCount = 4,
                DisplacementScale = 0.30f,
                Chaos = 8.0f,
                SegmentLength = 0.20f,
                TargetOffset = new Vector3(0, 3.3f, 0),
                CoreColor = new Vector4(0.90f, 0.98f, 1.0f, 1.0f),
                GlowColor = new Vector4(0.45f, 0.70f, 1.0f, 0.30f),
                MaxParticles = 2048
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "lightning.impact",
                Name = "Lightning (Impact)",
                Category = "Electric",
                VisualType = ParticleTemplateVisualType.Lightning,
                SpawnMode = ParticleSpawnMode3D.Burst,
                BurstSpawnCount = 48,
                SpawnRate = 18f,
                Lifetime = 0.28f,
                Size = 0.16f,
                BranchCount = 5,
                DisplacementScale = 0.22f,
                Chaos = 9.0f,
                SegmentLength = 0.16f,
                TargetOffset = new Vector3(0, 2.0f, 0),
                CoreColor = new Vector4(0.95f, 0.99f, 1.0f, 1.0f),
                GlowColor = new Vector4(0.55f, 0.80f, 1.0f, 0.30f),
                MaxParticles = 2048
            });

            lib.Templates.Add(new ParticleTemplate
            {
                Id = "lightning.magic_purple",
                Name = "Arc (Purple Magic)",
                Category = "Magic",
                VisualType = ParticleTemplateVisualType.Lightning,
                SpawnMode = ParticleSpawnMode3D.Burst,
                BurstSpawnCount = 1,
                SpawnRate = 9f,
                Lifetime = 0.50f,
                Size = 0.18f,
                BranchCount = 3,
                DisplacementScale = 0.38f,
                Chaos = 6.5f,
                SegmentLength = 0.24f,
                TargetOffset = new Vector3(0, 3.8f, 0),
                CoreColor = new Vector4(1.0f, 0.65f, 1.0f, 1.0f),
                GlowColor = new Vector4(0.55f, 0.12f, 1.0f, 0.35f),
                MaxParticles = 2048
            });

            // ── Explosions (visible composites: flash + fire + sparks + smoke) ──
            AddExplosionTemplates(lib);

            // ── Bulk catalog expansion (Explosions, Debris, Shockwaves, Sparks, Steam,
            // Fog, Rain, Leaves, Sand, Ash, Portal, Shield, Teleport, Hit Impacts, …)
            // Kept on disk for reuse as composite layers, but hidden from the editor browser. ──
            AddExpandedCatalog(lib);

            // ── Composite FX tests (multi-emitter) ──
            AddCompositeTestTemplates(lib);

            // Make ids unique and stable.
            lib.Templates = lib.Templates
                .GroupBy(t => t.Id, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();

            return lib;
        }

        /// <summary>
        /// Polished multi-layer explosions for the editor browser (Category "Explosions").
        /// Scale from tiny pops to massive blasts using flash + fireball + sparks + smoke
        /// (+ optional shock ribbons / debris).
        /// </summary>
        private static void AddExplosionTemplates(ParticleTemplateLibrary lib)
        {
            // Shared soft sprite — expands nicely for fire/smoke billboards.
            const string softSprite = ParticleTextureGpu.DefaultPath;

            ParticleTemplate Flash(string id, string name, uint count, float size, float life,
                Vector4 start, Vector4 end, float speed, float spawnR = 0f) => new()
            {
                Id = id,
                Name = name,
                VisualType = ParticleTemplateVisualType.Quad,
                TexturePath = softSprite,
                SpawnMode = ParticleSpawnMode3D.Burst,
                BurstSpawnCount = count,
                SpawnRate = Math.Max(60f, count * 2f),
                Lifetime = life,
                Size = size,
                EndSize = size * 2.4f,
                SizeInertia = 0.55f,
                StartColor = start,
                EndColor = end,
                GravityEnabled = false,
                GravityScale = 0f,
                SpawnRadius = spawnR,
                InitialVelocity = Vector3.Zero,
                VelocityVariance = 0f,
                InitialVelocityMin = new Vector3(-speed * 0.15f, -speed * 0.05f, -speed * 0.15f),
                InitialVelocityMax = new Vector3(speed * 0.15f, speed * 0.2f, speed * 0.15f),
                MaxParticles = 4096,
            };

            ParticleTemplate Fireball(string id, string name, uint count, float size, float life,
                Vector4 start, Vector4 end, float outward, float upBias, float spawnR = 0.05f) => new()
            {
                Id = id,
                Name = name,
                VisualType = ParticleTemplateVisualType.Quad,
                TexturePath = softSprite,
                SpawnMode = ParticleSpawnMode3D.Burst,
                BurstSpawnCount = count,
                SpawnRate = Math.Max(80f, count * 1.5f),
                Lifetime = life,
                Size = size,
                EndSize = size * 1.85f,
                SizeInertia = 0.7f,
                StartColor = start,
                EndColor = end,
                GravityEnabled = false,
                GravityScale = 0f,
                SpawnRadius = spawnR,
                InitialVelocity = new Vector3(0f, upBias, 0f),
                VelocityVariance = 0f,
                InitialVelocityMin = new Vector3(-outward, -outward * 0.15f, -outward),
                InitialVelocityMax = new Vector3(outward, outward * 0.85f + upBias, outward),
                SpeedMultiplier = 1f,
                MaxParticles = 8192,
            };

            ParticleTemplate Sparks(string id, string name, uint count, float size, float life,
                Vector4 start, Vector4 end, float outward, float upMax, bool gravity = true) => new()
            {
                Id = id,
                Name = name,
                VisualType = ParticleTemplateVisualType.Quad,
                TexturePath = softSprite,
                SpawnMode = ParticleSpawnMode3D.Burst,
                BurstSpawnCount = count,
                SpawnRate = Math.Max(100f, count * 2f),
                Lifetime = life,
                Size = size,
                EndSize = size * 0.35f,
                SizeInertia = 1.2f,
                StartColor = start,
                EndColor = end,
                GravityEnabled = gravity,
                GravityScale = gravity ? 1.35f : 0f,
                SpawnRadius = 0.02f,
                InitialVelocity = new Vector3(0f, upMax * 0.45f, 0f),
                VelocityVariance = 0f,
                InitialVelocityMin = new Vector3(-outward, upMax * 0.1f, -outward),
                InitialVelocityMax = new Vector3(outward, upMax, outward),
                MaxParticles = 8192,
            };

            ParticleTemplate Smoke(string id, string name, uint count, float size, float life,
                Vector4 start, Vector4 end, float outward, float up, float spawnR,
                bool collide = false) => new()
            {
                Id = id,
                Name = name,
                VisualType = ParticleTemplateVisualType.Quad,
                TexturePath = softSprite,
                SpawnMode = ParticleSpawnMode3D.Burst,
                BurstSpawnCount = count,
                SpawnRate = Math.Max(40f, count),
                Lifetime = life,
                Size = size,
                EndSize = size * 2.8f,
                SizeInertia = 0.45f,
                StartColor = start,
                EndColor = end,
                GravityEnabled = false,
                GravityScale = 0f,
                SpawnRadius = spawnR,
                InitialVelocity = new Vector3(0f, up, 0f),
                VelocityVariance = 0f,
                InitialVelocityMin = new Vector3(-outward, up * 0.35f, -outward),
                InitialVelocityMax = new Vector3(outward, up * 1.35f, outward),
                CollideWithScene = collide,
                CollisionResponse = ParticleCollisionResponse.StickSlide,
                CollisionFriction = 0.4f,
                CollisionRadius = Math.Max(0.04f, size * 0.2f),
                MaxParticles = 8192,
            };

            ParticleTemplate ShockRibbon(string id, string name, uint count, float width, float life,
                Vector4 start, Vector4 end, float speed) => new()
            {
                Id = id,
                Name = name,
                VisualType = ParticleTemplateVisualType.Ribbon,
                TexturePath = softSprite,
                SpawnMode = ParticleSpawnMode3D.Burst,
                BurstSpawnCount = count,
                SpawnRate = 48f,
                Lifetime = life,
                Size = width,
                RibbonWidth = width,
                NodeSpacing = Math.Max(0.04f, width * 0.4f),
                Stiffness = 0.96f,
                TrailDrag = 1.2f,
                StartColor = start,
                EndColor = end,
                InitialVelocity = new Vector3(0f, 0.15f, speed),
                VelocityVariance = speed * 0.45f,
                GravityScale = 0f,
                MaxParticles = 2048,
            };

            ParticleTemplate Debris(string id, string name, uint count, float size, float life,
                Vector4 start, Vector4 end, float outward, float upMax) => new()
            {
                Id = id,
                Name = name,
                VisualType = ParticleTemplateVisualType.Quad,
                TexturePath = softSprite,
                SpawnMode = ParticleSpawnMode3D.Burst,
                BurstSpawnCount = count,
                SpawnRate = Math.Max(80f, count * 1.5f),
                Lifetime = life,
                Size = size,
                EndSize = size * 0.6f,
                StartColor = start,
                EndColor = end,
                GravityEnabled = true,
                GravityScale = 1.6f,
                SpawnRadius = 0.08f,
                InitialVelocity = new Vector3(0f, upMax * 0.5f, 0f),
                VelocityVariance = 0f,
                InitialVelocityMin = new Vector3(-outward, upMax * 0.15f, -outward),
                InitialVelocityMax = new Vector3(outward, upMax, outward),
                CollideWithScene = true,
                CollisionResponse = ParticleCollisionResponse.Bounce,
                CollisionRestitution = 0.25f,
                CollisionFriction = 0.5f,
                CollisionRadius = 0.05f,
                MaxParticles = 4096,
            };

            // ── Tiny pop ───────────────────────────────────────────────────────
            lib.Templates.Add(new ParticleTemplate
            {
                Id = "fx.explosion_pop",
                Name = "Pop (Tiny)",
                Category = "Explosions",
                VisualType = ParticleTemplateVisualType.Composite,
                Layers =
                {
                    Flash("fx.explosion_pop.flash", "Flash", 18, 0.14f, 0.18f,
                        new Vector4(1f, 0.95f, 0.75f, 0.95f), new Vector4(1f, 0.45f, 0.1f, 0f), 0.4f),
                    Sparks("fx.explosion_pop.sparks", "Sparks", 28, 0.04f, 0.35f,
                        new Vector4(1f, 0.9f, 0.45f, 1f), new Vector4(1f, 0.25f, 0.05f, 0f), 1.6f, 2.2f),
                }
            });

            // ── Small ──────────────────────────────────────────────────────────
            lib.Templates.Add(new ParticleTemplate
            {
                Id = "fx.explosion_small",
                Name = "Explosion (Small)",
                Category = "Explosions",
                VisualType = ParticleTemplateVisualType.Composite,
                Layers =
                {
                    Flash("fx.explosion_small.flash", "Flash", 28, 0.22f, 0.22f,
                        new Vector4(1f, 0.95f, 0.7f, 1f), new Vector4(1f, 0.4f, 0.08f, 0f), 0.6f, 0.04f),
                    Fireball("fx.explosion_small.fire", "Fireball", 70, 0.2f, 0.7f,
                        new Vector4(1f, 0.7f, 0.25f, 0.9f), new Vector4(0.4f, 0.05f, 0.02f, 0f), 1.8f, 1.2f, 0.06f),
                    Sparks("fx.explosion_small.sparks", "Sparks", 55, 0.055f, 0.55f,
                        new Vector4(1f, 0.92f, 0.5f, 1f), new Vector4(1f, 0.28f, 0.05f, 0f), 2.4f, 3.4f),
                    Smoke("fx.explosion_small.smoke", "Smoke", 36, 0.22f, 1.6f,
                        new Vector4(0.4f, 0.4f, 0.42f, 0.4f), new Vector4(0.2f, 0.2f, 0.22f, 0f), 0.7f, 0.7f, 0.12f),
                }
            });

            // ── Medium ─────────────────────────────────────────────────────────
            lib.Templates.Add(new ParticleTemplate
            {
                Id = "fx.explosion_medium",
                Name = "Explosion (Medium)",
                Category = "Explosions",
                VisualType = ParticleTemplateVisualType.Composite,
                Layers =
                {
                    Flash("fx.explosion_medium.flash", "Flash", 40, 0.34f, 0.25f,
                        new Vector4(1f, 0.98f, 0.8f, 1f), new Vector4(1f, 0.35f, 0.05f, 0f), 0.8f, 0.06f),
                    Fireball("fx.explosion_medium.fire", "Fireball", 130, 0.3f, 0.95f,
                        new Vector4(1f, 0.65f, 0.2f, 0.92f), new Vector4(0.3f, 0.04f, 0.01f, 0f), 2.6f, 1.6f, 0.1f),
                    Sparks("fx.explosion_medium.sparks", "Sparks", 95, 0.065f, 0.7f,
                        new Vector4(1f, 0.95f, 0.55f, 1f), new Vector4(1f, 0.3f, 0.05f, 0f), 3.2f, 5.0f),
                    Smoke("fx.explosion_medium.smoke", "Smoke", 70, 0.34f, 2.4f,
                        new Vector4(0.38f, 0.38f, 0.4f, 0.42f), new Vector4(0.18f, 0.18f, 0.2f, 0f), 1.1f, 0.95f, 0.25f, collide: true),
                    ShockRibbon("fx.explosion_medium.shock", "Shock Ribbon", 10, 0.16f, 0.4f,
                        new Vector4(1f, 0.85f, 0.45f, 0.7f), new Vector4(1f, 0.3f, 0.05f, 0f), 3.4f),
                }
            });

            // ── Large ──────────────────────────────────────────────────────────
            lib.Templates.Add(new ParticleTemplate
            {
                Id = "fx.explosion_large",
                Name = "Explosion (Large)",
                Category = "Explosions",
                VisualType = ParticleTemplateVisualType.Composite,
                Layers =
                {
                    Flash("fx.explosion_large.flash", "Flash", 55, 0.5f, 0.28f,
                        new Vector4(1f, 1f, 0.9f, 1f), new Vector4(1f, 0.4f, 0.1f, 0f), 1.0f, 0.1f),
                    Fireball("fx.explosion_large.core", "Core Fire", 110, 0.28f, 0.85f,
                        new Vector4(1f, 0.9f, 0.45f, 0.95f), new Vector4(0.85f, 0.2f, 0.05f, 0f), 2.0f, 1.4f, 0.08f),
                    Fireball("fx.explosion_large.fire", "Fireball", 180, 0.42f, 1.2f,
                        new Vector4(1f, 0.55f, 0.15f, 0.88f), new Vector4(0.22f, 0.03f, 0.01f, 0f), 3.6f, 2.0f, 0.18f),
                    Sparks("fx.explosion_large.sparks", "Sparks", 140, 0.075f, 0.85f,
                        new Vector4(1f, 0.95f, 0.6f, 1f), new Vector4(1f, 0.25f, 0.04f, 0f), 4.4f, 6.5f),
                    Smoke("fx.explosion_large.smoke", "Smoke", 110, 0.48f, 3.2f,
                        new Vector4(0.35f, 0.35f, 0.37f, 0.45f), new Vector4(0.15f, 0.15f, 0.16f, 0f), 1.6f, 1.2f, 0.4f, collide: true),
                    Debris("fx.explosion_large.debris", "Debris", 45, 0.1f, 1.5f,
                        new Vector4(0.55f, 0.35f, 0.2f, 0.9f), new Vector4(0.15f, 0.1f, 0.08f, 0f), 3.0f, 4.5f),
                    ShockRibbon("fx.explosion_large.shock", "Shock Ribbon", 14, 0.22f, 0.5f,
                        new Vector4(1f, 0.9f, 0.55f, 0.75f), new Vector4(1f, 0.35f, 0.05f, 0f), 4.5f),
                }
            });

            // ── Massive ────────────────────────────────────────────────────────
            lib.Templates.Add(new ParticleTemplate
            {
                Id = "fx.explosion_massive",
                Name = "Explosion (Massive)",
                Category = "Explosions",
                VisualType = ParticleTemplateVisualType.Composite,
                Layers =
                {
                    Flash("fx.explosion_massive.flash", "Flash", 70, 0.75f, 0.32f,
                        new Vector4(1f, 1f, 0.95f, 1f), new Vector4(1f, 0.45f, 0.12f, 0f), 1.3f, 0.15f),
                    Fireball("fx.explosion_massive.core", "White Core", 140, 0.36f, 0.7f,
                        new Vector4(1f, 0.98f, 0.85f, 1f), new Vector4(1f, 0.55f, 0.15f, 0f), 2.4f, 1.6f, 0.1f),
                    Fireball("fx.explosion_massive.fire", "Fireball", 240, 0.58f, 1.45f,
                        new Vector4(1f, 0.5f, 0.12f, 0.9f), new Vector4(0.18f, 0.03f, 0.01f, 0f), 5.0f, 2.6f, 0.28f),
                    Sparks("fx.explosion_massive.sparks", "Sparks", 200, 0.09f, 1.05f,
                        new Vector4(1f, 0.95f, 0.55f, 1f), new Vector4(1f, 0.22f, 0.04f, 0f), 6.0f, 8.5f),
                    Smoke("fx.explosion_massive.smoke_inner", "Smoke Core", 90, 0.45f, 2.8f,
                        new Vector4(0.25f, 0.22f, 0.2f, 0.5f), new Vector4(0.1f, 0.09f, 0.08f, 0f), 1.4f, 1.5f, 0.35f),
                    Smoke("fx.explosion_massive.smoke", "Smoke Pillar", 150, 0.7f, 4.5f,
                        new Vector4(0.32f, 0.32f, 0.34f, 0.48f), new Vector4(0.12f, 0.12f, 0.13f, 0f), 2.2f, 1.8f, 0.65f, collide: true),
                    Debris("fx.explosion_massive.debris", "Debris", 80, 0.14f, 2.0f,
                        new Vector4(0.5f, 0.32f, 0.18f, 0.95f), new Vector4(0.12f, 0.08f, 0.05f, 0f), 4.5f, 6.5f),
                    ShockRibbon("fx.explosion_massive.shock_a", "Shock A", 16, 0.28f, 0.55f,
                        new Vector4(1f, 0.9f, 0.5f, 0.8f), new Vector4(1f, 0.3f, 0.05f, 0f), 6.0f),
                    ShockRibbon("fx.explosion_massive.shock_b", "Shock B", 12, 0.2f, 0.45f,
                        new Vector4(1f, 0.75f, 0.35f, 0.65f), new Vector4(0.8f, 0.2f, 0.05f, 0f), 5.0f),
                }
            });

            // ── Grenade (tight, sharp) ─────────────────────────────────────────
            lib.Templates.Add(new ParticleTemplate
            {
                Id = "fx.explosion_grenade",
                Name = "Grenade Blast",
                Category = "Explosions",
                VisualType = ParticleTemplateVisualType.Composite,
                Layers =
                {
                    Flash("fx.explosion_grenade.flash", "Flash", 32, 0.2f, 0.16f,
                        new Vector4(1f, 1f, 0.85f, 1f), new Vector4(1f, 0.55f, 0.15f, 0f), 0.7f),
                    Fireball("fx.explosion_grenade.fire", "Fire", 85, 0.16f, 0.55f,
                        new Vector4(1f, 0.8f, 0.3f, 0.95f), new Vector4(0.55f, 0.1f, 0.03f, 0f), 2.8f, 1.0f, 0.04f),
                    Sparks("fx.explosion_grenade.sparks", "Sparks", 110, 0.05f, 0.5f,
                        new Vector4(1f, 0.95f, 0.55f, 1f), new Vector4(1f, 0.35f, 0.08f, 0f), 3.8f, 4.2f),
                    Smoke("fx.explosion_grenade.smoke", "Smoke", 40, 0.2f, 1.4f,
                        new Vector4(0.42f, 0.42f, 0.4f, 0.35f), new Vector4(0.2f, 0.2f, 0.18f, 0f), 0.9f, 0.55f, 0.1f),
                    Debris("fx.explosion_grenade.debris", "Shrapnel", 35, 0.06f, 0.9f,
                        new Vector4(0.7f, 0.7f, 0.65f, 1f), new Vector4(0.25f, 0.25f, 0.22f, 0f), 3.5f, 3.8f),
                }
            });

            // ── Airburst (spherical, less upward bias) ─────────────────────────
            lib.Templates.Add(new ParticleTemplate
            {
                Id = "fx.explosion_airburst",
                Name = "Airburst",
                Category = "Explosions",
                VisualType = ParticleTemplateVisualType.Composite,
                Layers =
                {
                    Flash("fx.explosion_airburst.flash", "Flash", 45, 0.4f, 0.24f,
                        new Vector4(1f, 0.95f, 0.8f, 1f), new Vector4(1f, 0.5f, 0.15f, 0f), 0.9f, 0.08f),
                    Fireball("fx.explosion_airburst.fire", "Fireball", 150, 0.28f, 0.9f,
                        new Vector4(1f, 0.6f, 0.2f, 0.9f), new Vector4(0.35f, 0.05f, 0.02f, 0f), 3.4f, 0.35f, 0.12f),
                    Sparks("fx.explosion_airburst.sparks", "Sparks", 120, 0.06f, 0.65f,
                        new Vector4(1f, 0.9f, 0.5f, 1f), new Vector4(1f, 0.3f, 0.05f, 0f), 4.0f, 2.5f, gravity: false),
                    Smoke("fx.explosion_airburst.smoke", "Smoke", 80, 0.36f, 2.2f,
                        new Vector4(0.4f, 0.4f, 0.42f, 0.38f), new Vector4(0.18f, 0.18f, 0.2f, 0f), 1.5f, 0.4f, 0.3f),
                    ShockRibbon("fx.explosion_airburst.shock", "Shock Ribbon", 12, 0.18f, 0.42f,
                        new Vector4(1f, 0.85f, 0.5f, 0.7f), new Vector4(1f, 0.35f, 0.08f, 0f), 4.2f),
                }
            });

            // ── Ground impact (dust ring + fire) ───────────────────────────────
            lib.Templates.Add(new ParticleTemplate
            {
                Id = "fx.explosion_ground",
                Name = "Ground Impact",
                Category = "Explosions",
                VisualType = ParticleTemplateVisualType.Composite,
                Layers =
                {
                    Flash("fx.explosion_ground.flash", "Flash", 30, 0.28f, 0.2f,
                        new Vector4(1f, 0.9f, 0.65f, 0.95f), new Vector4(0.9f, 0.4f, 0.1f, 0f), 0.5f, 0.05f),
                    Fireball("fx.explosion_ground.fire", "Fire", 90, 0.24f, 0.75f,
                        new Vector4(1f, 0.55f, 0.18f, 0.88f), new Vector4(0.3f, 0.05f, 0.02f, 0f), 2.2f, 1.8f, 0.08f),
                    Sparks("fx.explosion_ground.sparks", "Sparks", 80, 0.06f, 0.6f,
                        new Vector4(1f, 0.9f, 0.45f, 1f), new Vector4(1f, 0.3f, 0.05f, 0f), 2.8f, 4.5f),
                    // Lateral dust wash along the floor.
                    new ParticleTemplate
                    {
                        Id = "fx.explosion_ground.dust",
                        Name = "Dust Ring",
                        VisualType = ParticleTemplateVisualType.Quad,
                        TexturePath = softSprite,
                        SpawnMode = ParticleSpawnMode3D.Burst,
                        BurstSpawnCount = 100,
                        SpawnRate = 160f,
                        Lifetime = 1.8f,
                        Size = 0.28f,
                        EndSize = 0.7f,
                        SizeInertia = 0.4f,
                        StartColor = new Vector4(0.55f, 0.48f, 0.38f, 0.5f),
                        EndColor = new Vector4(0.3f, 0.25f, 0.2f, 0f),
                        GravityEnabled = false,
                        GravityScale = 0f,
                        SpawnRadius = 0.15f,
                        LocalOffset = new Vector3(0f, 0.05f, 0f),
                        InitialVelocity = Vector3.Zero,
                        VelocityVariance = 0f,
                        InitialVelocityMin = new Vector3(-2.4f, 0.05f, -2.4f),
                        InitialVelocityMax = new Vector3(2.4f, 0.55f, 2.4f),
                        CollideWithScene = true,
                        CollisionResponse = ParticleCollisionResponse.StickSlide,
                        CollisionFriction = 0.55f,
                        CollisionRadius = 0.06f,
                        MaxParticles = 8192,
                    },
                    Smoke("fx.explosion_ground.smoke", "Smoke", 55, 0.32f, 2.5f,
                        new Vector4(0.4f, 0.38f, 0.35f, 0.4f), new Vector4(0.18f, 0.16f, 0.14f, 0f), 0.9f, 1.1f, 0.2f, collide: true),
                }
            });

            // ── Magic nova ─────────────────────────────────────────────────────
            lib.Templates.Add(new ParticleTemplate
            {
                Id = "fx.explosion_magic",
                Name = "Magic Nova",
                Category = "Explosions",
                VisualType = ParticleTemplateVisualType.Composite,
                Layers =
                {
                    Flash("fx.explosion_magic.flash", "Flash", 40, 0.36f, 0.28f,
                        new Vector4(0.85f, 0.7f, 1f, 1f), new Vector4(0.35f, 0.15f, 0.8f, 0f), 0.7f, 0.08f),
                    Fireball("fx.explosion_magic.energy", "Energy", 120, 0.26f, 1.0f,
                        new Vector4(0.7f, 0.45f, 1f, 0.9f), new Vector4(0.15f, 0.05f, 0.45f, 0f), 2.8f, 1.2f, 0.12f),
                    Sparks("fx.explosion_magic.sparks", "Motes", 100, 0.07f, 0.9f,
                        new Vector4(0.85f, 0.75f, 1f, 1f), new Vector4(0.3f, 0.2f, 1f, 0f), 3.0f, 3.5f, gravity: false),
                    Smoke("fx.explosion_magic.smoke", "Violet Mist", 60, 0.32f, 2.0f,
                        new Vector4(0.35f, 0.25f, 0.5f, 0.35f), new Vector4(0.12f, 0.08f, 0.25f, 0f), 1.0f, 0.7f, 0.22f),
                    ShockRibbon("fx.explosion_magic.arc", "Arc", 10, 0.14f, 0.5f,
                        new Vector4(0.75f, 0.6f, 1f, 0.75f), new Vector4(0.3f, 0.15f, 0.8f, 0f), 3.6f),
                    new ParticleTemplate
                    {
                        Id = "fx.explosion_magic.bolt",
                        Name = "Bolt",
                        VisualType = ParticleTemplateVisualType.Lightning,
                        SpawnMode = ParticleSpawnMode3D.Burst,
                        BurstSpawnCount = 3,
                        SpawnRate = 12f,
                        Lifetime = 0.35f,
                        Size = 0.1f,
                        BranchCount = 2,
                        DisplacementScale = 0.22f,
                        Chaos = 7f,
                        SegmentLength = 0.16f,
                        TargetOffset = new Vector3(0f, 2.2f, 0f),
                        CoreColor = new Vector4(0.95f, 0.9f, 1f, 1f),
                        GlowColor = new Vector4(0.55f, 0.35f, 1f, 0.4f),
                        MaxParticles = 2048,
                    },
                }
            });

            // ── Ice shatter ────────────────────────────────────────────────────
            lib.Templates.Add(new ParticleTemplate
            {
                Id = "fx.explosion_ice",
                Name = "Ice Shatter",
                Category = "Explosions",
                VisualType = ParticleTemplateVisualType.Composite,
                Layers =
                {
                    Flash("fx.explosion_ice.flash", "Flash", 35, 0.3f, 0.22f,
                        new Vector4(0.85f, 0.98f, 1f, 1f), new Vector4(0.35f, 0.65f, 1f, 0f), 0.6f, 0.06f),
                    Fireball("fx.explosion_ice.mist", "Frost Mist", 90, 0.24f, 0.85f,
                        new Vector4(0.75f, 0.92f, 1f, 0.75f), new Vector4(0.25f, 0.5f, 0.95f, 0f), 2.2f, 0.8f, 0.1f),
                    Sparks("fx.explosion_ice.shards", "Shards", 110, 0.06f, 0.75f,
                        new Vector4(0.9f, 0.98f, 1f, 1f), new Vector4(0.3f, 0.55f, 1f, 0f), 3.2f, 3.8f),
                    Debris("fx.explosion_ice.chunks", "Chunks", 40, 0.09f, 1.2f,
                        new Vector4(0.7f, 0.88f, 1f, 0.95f), new Vector4(0.25f, 0.45f, 0.85f, 0f), 2.6f, 3.2f),
                    Smoke("fx.explosion_ice.vapor", "Vapor", 50, 0.28f, 1.8f,
                        new Vector4(0.55f, 0.7f, 0.85f, 0.35f), new Vector4(0.25f, 0.4f, 0.6f, 0f), 0.9f, 0.5f, 0.18f),
                }
            });
        }

        private static void AddCompositeTestTemplates(ParticleTemplateLibrary lib)
        {
            // Explosion: fireball burst + spark debris + brief energy ribbon.
            lib.Templates.Add(new ParticleTemplate
            {
                Id = "fx.explosion_test",
                Name = "Explosion (Composite Test)",
                Category = "Composites",
                VisualType = ParticleTemplateVisualType.Composite,
                Layers =
                {
                    new ParticleTemplate
                    {
                        Id = "fx.explosion_test.fireball",
                        Name = "Fireball",
                        VisualType = ParticleTemplateVisualType.Quad,
                        SpawnMode = ParticleSpawnMode3D.Burst,
                        BurstSpawnCount = 160,
                        SpawnRate = 180f,
                        Lifetime = 1.05f,
                        Size = 0.36f,
                        StartColor = new Vector4(1f, 0.7f, 0.25f, 0.92f),
                        EndColor = new Vector4(0.35f, 0.05f, 0.02f, 0f),
                        InitialVelocity = new Vector3(0f, 2.6f, 0f),
                        VelocityVariance = 0f,
                        InitialVelocityMin = new Vector3(-2.6f, -0.4f, -2.6f),
                        InitialVelocityMax = new Vector3(2.6f, 5.2f, 2.6f),
                        MaxParticles = 8192,
                    },
                    new ParticleTemplate
                    {
                        Id = "fx.explosion_test.sparks",
                        Name = "Sparks",
                        VisualType = ParticleTemplateVisualType.Quad,
                        SpawnMode = ParticleSpawnMode3D.Burst,
                        BurstSpawnCount = 90,
                        SpawnRate = 140f,
                        Lifetime = 0.7f,
                        Size = 0.07f,
                        StartColor = new Vector4(1f, 0.95f, 0.55f, 1f),
                        EndColor = new Vector4(1f, 0.3f, 0.05f, 0f),
                        InitialVelocity = new Vector3(0f, 3.2f, 0f),
                        VelocityVariance = 0f,
                        InitialVelocityMin = new Vector3(-3.0f, 0.4f, -3.0f),
                        InitialVelocityMax = new Vector3(3.0f, 6.0f, 3.0f),
                        MaxParticles = 4096,
                    },
                    new ParticleTemplate
                    {
                        Id = "fx.explosion_test.shock",
                        Name = "Shock Ribbon",
                        VisualType = ParticleTemplateVisualType.Ribbon,
                        SpawnMode = ParticleSpawnMode3D.Burst,
                        BurstSpawnCount = 8,
                        SpawnRate = 40f,
                        Lifetime = 0.45f,
                        Size = 0.18f,
                        RibbonWidth = 0.18f,
                        NodeSpacing = 0.07f,
                        Stiffness = 0.95f,
                        TrailDrag = 1.6f,
                        StartColor = new Vector4(1f, 0.9f, 0.6f, 0.75f),
                        EndColor = new Vector4(1f, 0.35f, 0.05f, 0f),
                        InitialVelocity = new Vector3(0f, 0.2f, 3.2f),
                        VelocityVariance = 0.35f,
                        MaxParticles = 2048,
                    },
                }
            });

            // Lightning strike: bolt + electric sparks + ash puff at impact.
            lib.Templates.Add(new ParticleTemplate
            {
                Id = "fx.lightning_strike_test",
                Name = "Lightning Strike (Composite Test)",
                Category = "Composites",
                VisualType = ParticleTemplateVisualType.Composite,
                Layers =
                {
                    new ParticleTemplate
                    {
                        Id = "fx.lightning_strike_test.bolt",
                        Name = "Bolt",
                        VisualType = ParticleTemplateVisualType.Lightning,
                        SpawnMode = ParticleSpawnMode3D.Burst,
                        BurstSpawnCount = 1,
                        SpawnRate = 10f,
                        Lifetime = 0.45f,
                        Size = 0.16f,
                        BranchCount = 4,
                        DisplacementScale = 0.32f,
                        Chaos = 8.0f,
                        SegmentLength = 0.20f,
                        TargetOffset = new Vector3(0f, 3.6f, 0f),
                        CoreColor = new Vector4(0.9f, 0.98f, 1f, 1f),
                        GlowColor = new Vector4(0.4f, 0.65f, 1f, 0.35f),
                        MaxParticles = 2048,
                    },
                    new ParticleTemplate
                    {
                        Id = "fx.lightning_strike_test.sparks",
                        Name = "Impact Sparks",
                        VisualType = ParticleTemplateVisualType.Quad,
                        SpawnMode = ParticleSpawnMode3D.Burst,
                        BurstSpawnCount = 70,
                        SpawnRate = 120f,
                        Lifetime = 0.4f,
                        Size = 0.06f,
                        StartColor = new Vector4(0.75f, 0.9f, 1f, 1f),
                        EndColor = new Vector4(0.2f, 0.4f, 1f, 0f),
                        InitialVelocity = new Vector3(0f, 1.8f, 0f),
                        VelocityVariance = 0f,
                        InitialVelocityMin = new Vector3(-2.2f, 0.2f, -2.2f),
                        InitialVelocityMax = new Vector3(2.2f, 3.8f, 2.2f),
                        MaxParticles = 4096,
                        LocalOffset = new Vector3(0f, 0.1f, 0f),
                    },
                    new ParticleTemplate
                    {
                        Id = "fx.lightning_strike_test.ash",
                        Name = "Impact Dust",
                        VisualType = ParticleTemplateVisualType.Quad,
                        SpawnMode = ParticleSpawnMode3D.Burst,
                        BurstSpawnCount = 50,
                        SpawnRate = 80f,
                        Lifetime = 1.4f,
                        Size = 0.2f,
                        StartColor = new Vector4(0.45f, 0.42f, 0.4f, 0.5f),
                        EndColor = new Vector4(0.2f, 0.18f, 0.16f, 0f),
                        // Floor wash around impact — mostly XZ.
                        InitialVelocity = new Vector3(0f, 0.25f, 0f),
                        VelocityVariance = 0f,
                        InitialVelocityMin = new Vector3(-1.1f, 0.0f, -1.1f),
                        InitialVelocityMax = new Vector3(1.1f, 0.7f, 1.1f),
                        MaxParticles = 4096,
                    },
                }
            });

            // Fire whip: continuous fire quads + ribbon whip + ember sparks.
            lib.Templates.Add(new ParticleTemplate
            {
                Id = "fx.fire_whip_test",
                Name = "Fire Whip (Composite Test)",
                Category = "Composites",
                VisualType = ParticleTemplateVisualType.Composite,
                Layers =
                {
                    new ParticleTemplate
                    {
                        Id = "fx.fire_whip_test.flame",
                        Name = "Flame",
                        VisualType = ParticleTemplateVisualType.Quad,
                        SpawnMode = ParticleSpawnMode3D.Timed,
                        SpawnDurationSeconds = 1.2f,
                        SpawnRate = 90f,
                        Lifetime = 0.85f,
                        Size = 0.16f,
                        StartColor = new Vector4(1f, 0.55f, 0.15f, 0.85f),
                        EndColor = new Vector4(0.4f, 0.05f, 0.02f, 0f),
                        InitialVelocity = new Vector3(0f, 1.6f, 0f),
                        VelocityVariance = 0f,
                        InitialVelocityMin = new Vector3(-0.5f, 1.0f, -0.5f),
                        InitialVelocityMax = new Vector3(0.5f, 2.4f, 0.5f),
                        MaxParticles = 4096,
                    },
                    new ParticleTemplate
                    {
                        Id = "fx.fire_whip_test.ribbon",
                        Name = "Whip Ribbon",
                        VisualType = ParticleTemplateVisualType.Ribbon,
                        SpawnMode = ParticleSpawnMode3D.Timed,
                        SpawnDurationSeconds = 0.9f,
                        SpawnRate = 45f,
                        Lifetime = 0.7f,
                        Size = 0.14f,
                        RibbonWidth = 0.14f,
                        NodeSpacing = 0.06f,
                        Stiffness = 0.88f,
                        TrailDrag = 2.2f,
                        StartColor = new Vector4(1f, 0.7f, 0.25f, 0.9f),
                        EndColor = new Vector4(1f, 0.15f, 0.05f, 0f),
                        InitialVelocity = new Vector3(0f, 0.5f, 2.8f),
                        VelocityVariance = 0.4f,
                        MaxParticles = 4096,
                    },
                    new ParticleTemplate
                    {
                        Id = "fx.fire_whip_test.embers",
                        Name = "Embers",
                        VisualType = ParticleTemplateVisualType.Quad,
                        SpawnMode = ParticleSpawnMode3D.Timed,
                        SpawnDurationSeconds = 1.0f,
                        SpawnRate = 55f,
                        Lifetime = 1.4f,
                        Size = 0.06f,
                        StartColor = new Vector4(1f, 0.45f, 0.1f, 0.75f),
                        EndColor = new Vector4(0.3f, 0.05f, 0.02f, 0f),
                        InitialVelocity = new Vector3(0f, 1.2f, 0f),
                        VelocityVariance = 0f,
                        InitialVelocityMin = new Vector3(-0.95f, 0.4f, -0.95f),
                        InitialVelocityMax = new Vector3(0.95f, 2.1f, 0.95f),
                        MaxParticles = 4096,
                    },
                }
            });

            // Portal open: swirl quads + rim ribbon + purple fork lightning.
            lib.Templates.Add(new ParticleTemplate
            {
                Id = "fx.portal_open_test",
                Name = "Portal Open (Composite Test)",
                Category = "Composites",
                VisualType = ParticleTemplateVisualType.Composite,
                Layers =
                {
                    new ParticleTemplate
                    {
                        Id = "fx.portal_open_test.swirl",
                        Name = "Swirl",
                        VisualType = ParticleTemplateVisualType.Quad,
                        SpawnMode = ParticleSpawnMode3D.Burst,
                        BurstSpawnCount = 110,
                        SpawnRate = 100f,
                        Lifetime = 1.2f,
                        Size = 0.18f,
                        StartColor = new Vector4(0.65f, 0.3f, 1f, 0.8f),
                        EndColor = new Vector4(0.15f, 0.05f, 0.55f, 0f),
                        InitialVelocity = new Vector3(0f, 1.2f, 0f),
                        VelocityVariance = 0f,
                        InitialVelocityMin = new Vector3(-1.5f, 0.3f, -1.5f),
                        InitialVelocityMax = new Vector3(1.5f, 2.6f, 1.5f),
                        MaxParticles = 4096,
                    },
                    new ParticleTemplate
                    {
                        Id = "fx.portal_open_test.helix",
                        Name = "Helix",
                        VisualType = ParticleTemplateVisualType.Ribbon,
                        SpawnMode = ParticleSpawnMode3D.Timed,
                        SpawnDurationSeconds = 1.4f,
                        SpawnRate = 50f,
                        Lifetime = 1.1f,
                        Size = 0.12f,
                        RibbonWidth = 0.12f,
                        NodeSpacing = 0.06f,
                        Stiffness = 0.9f,
                        TrailDrag = 2.0f,
                        StartColor = new Vector4(0.8f, 0.45f, 1f, 0.8f),
                        EndColor = new Vector4(0.25f, 0.05f, 0.7f, 0f),
                        InitialVelocity = new Vector3(0.4f, 1.8f, 0.4f),
                        VelocityVariance = 0.5f,
                        MaxParticles = 4096,
                    },
                    new ParticleTemplate
                    {
                        Id = "fx.portal_open_test.fork",
                        Name = "Fork",
                        VisualType = ParticleTemplateVisualType.Lightning,
                        SpawnMode = ParticleSpawnMode3D.Burst,
                        BurstSpawnCount = 1,
                        SpawnRate = 8f,
                        Lifetime = 0.4f,
                        Size = 0.14f,
                        BranchCount = 4,
                        DisplacementScale = 0.38f,
                        Chaos = 7.0f,
                        SegmentLength = 0.22f,
                        TargetOffset = new Vector3(0.4f, 3.0f, 0.4f),
                        CoreColor = new Vector4(0.9f, 0.5f, 1f, 1f),
                        GlowColor = new Vector4(0.4f, 0.1f, 0.85f, 0.4f),
                        MaxParticles = 2048,
                    },
                }
            });
        }

        private static void AddExpandedCatalog(ParticleTemplateLibrary lib)
        {
            // Local helpers keep the catalog dense and readable.
            // All expanded entries ship hidden — they are building blocks, not polished FX.
            void Q(string id, string name, string cat, ParticleSpawnMode3D mode,
                float rate, float life, float size, Vector4 sc, Vector4 ec, Vector3 vel, float var,
                uint burst = 0, float timed = 0f, int maxP = 4096)
            {
                ParticleTemplate.DeriveAnisotropicQuadVelocity(vel, var, out Vector3 velMin, out Vector3 velMax);
                lib.Templates.Add(new ParticleTemplate
                {
                    Id = id,
                    Name = name,
                    Category = cat,
                    VisualType = ParticleTemplateVisualType.Quad,
                    IsHiddenFromBrowser = true,
                    SpawnMode = mode,
                    BurstSpawnCount = burst,
                    SpawnDurationSeconds = timed,
                    SpawnRate = rate,
                    Lifetime = life,
                    Size = size,
                    StartColor = sc,
                    EndColor = ec,
                    InitialVelocity = vel,
                    VelocityVariance = 0f,
                    InitialVelocityMin = velMin,
                    InitialVelocityMax = velMax,
                    MaxParticles = maxP
                });
            }

            void R(string id, string name, string cat, ParticleSpawnMode3D mode,
                float rate, float life, float width, float spacing, float stiff, float drag,
                Vector4 sc, Vector4 ec, Vector3 vel, float var,
                uint burst = 0, float timed = 0f)
            {
                lib.Templates.Add(new ParticleTemplate
                {
                    Id = id,
                    Name = name,
                    Category = cat,
                    VisualType = ParticleTemplateVisualType.Ribbon,
                    IsHiddenFromBrowser = true,
                    SpawnMode = mode,
                    BurstSpawnCount = burst,
                    SpawnDurationSeconds = timed,
                    SpawnRate = rate,
                    Lifetime = life,
                    Size = width,
                    RibbonWidth = width,
                    NodeSpacing = spacing,
                    Stiffness = stiff,
                    TrailDrag = drag,
                    StartColor = sc,
                    EndColor = ec,
                    InitialVelocity = vel,
                    VelocityVariance = var,
                    MaxParticles = 4096
                });
            }

            void L(string id, string name, string cat,
                float life, float size, int branches, float disp, float chaos, float segLen,
                Vector3 target, Vector4 core, Vector4 glow, uint burst = 1)
            {
                lib.Templates.Add(new ParticleTemplate
                {
                    Id = id,
                    Name = name,
                    Category = cat,
                    VisualType = ParticleTemplateVisualType.Lightning,
                    IsHiddenFromBrowser = true,
                    SpawnMode = ParticleSpawnMode3D.Burst,
                    BurstSpawnCount = burst,
                    SpawnRate = 8f,
                    Lifetime = life,
                    Size = size,
                    BranchCount = branches,
                    DisplacementScale = disp,
                    Chaos = chaos,
                    SegmentLength = segLen,
                    TargetOffset = target,
                    CoreColor = core,
                    GlowColor = glow,
                    MaxParticles = 2048
                });
            }

            // Explosions
            Q("quad.explosion_small", "Explosion (Small)", "Explosions", ParticleSpawnMode3D.Burst, 120, 0.85f, 0.28f,
                new(1f, 0.75f, 0.25f, 0.95f), new(0.6f, 0.08f, 0.02f, 0f), new(0, 2.4f, 0), 2.2f, 140);
            Q("quad.explosion_medium", "Explosion (Medium)", "Explosions", ParticleSpawnMode3D.Burst, 180, 1.1f, 0.38f,
                new(1f, 0.65f, 0.2f, 0.9f), new(0.45f, 0.05f, 0.02f, 0f), new(0, 2.8f, 0), 2.8f, 220, maxP: 8192);
            Q("quad.explosion_large", "Explosion (Large)", "Explosions", ParticleSpawnMode3D.Burst, 220, 1.45f, 0.55f,
                new(1f, 0.55f, 0.15f, 0.88f), new(0.25f, 0.04f, 0.01f, 0f), new(0, 3.2f, 0), 3.4f, 320, maxP: 8192);
            Q("quad.explosion_grenade", "Explosion (Grenade)", "Explosions", ParticleSpawnMode3D.Burst, 160, 0.7f, 0.22f,
                new(1f, 0.85f, 0.35f, 1f), new(0.7f, 0.15f, 0.05f, 0f), new(0, 3.5f, 0), 3.0f, 180);
            Q("quad.explosion_magic", "Explosion (Magic)", "Explosions", ParticleSpawnMode3D.Burst, 140, 1.2f, 0.32f,
                new(0.7f, 0.4f, 1f, 0.9f), new(0.15f, 0.05f, 0.55f, 0f), new(0, 2.0f, 0), 2.0f, 160);
            Q("quad.explosion_ice", "Explosion (Ice)", "Explosions", ParticleSpawnMode3D.Burst, 130, 1.0f, 0.26f,
                new(0.75f, 0.95f, 1f, 0.85f), new(0.2f, 0.45f, 1f, 0f), new(0, 1.8f, 0), 2.1f, 150);
            Q("quad.explosion_poison", "Explosion (Poison)", "Explosions", ParticleSpawnMode3D.Burst, 110, 1.35f, 0.34f,
                new(0.45f, 1f, 0.2f, 0.7f), new(0.1f, 0.3f, 0.05f, 0f), new(0, 1.4f, 0), 1.6f, 140);
            Q("quad.mushroom_burst", "Mushroom Burst", "Explosions", ParticleSpawnMode3D.Burst, 90, 2.2f, 0.42f,
                new(0.85f, 0.55f, 0.2f, 0.75f), new(0.2f, 0.12f, 0.08f, 0f), new(0, 4.0f, 0), 1.2f, 100);

            // Debris
            Q("quad.debris_wood", "Debris (Wood)", "Debris", ParticleSpawnMode3D.Burst, 80, 1.4f, 0.12f,
                new(0.55f, 0.35f, 0.15f, 0.95f), new(0.25f, 0.15f, 0.06f, 0f), new(0, 2.6f, 0), 2.5f, 70);
            Q("quad.debris_rock", "Debris (Rock)", "Debris", ParticleSpawnMode3D.Burst, 70, 1.6f, 0.14f,
                new(0.45f, 0.42f, 0.38f, 1f), new(0.2f, 0.18f, 0.15f, 0f), new(0, 2.2f, 0), 2.3f, 65);
            Q("quad.debris_metal", "Debris (Metal)", "Debris", ParticleSpawnMode3D.Burst, 85, 1.3f, 0.10f,
                new(0.75f, 0.78f, 0.82f, 1f), new(0.3f, 0.32f, 0.35f, 0f), new(0, 2.8f, 0), 2.7f, 80);
            Q("quad.debris_glass", "Debris (Glass)", "Debris", ParticleSpawnMode3D.Burst, 100, 1.1f, 0.08f,
                new(0.85f, 0.95f, 1f, 0.75f), new(0.4f, 0.55f, 0.7f, 0f), new(0, 2.4f, 0), 2.8f, 110);
            Q("quad.debris_bone", "Debris (Bone)", "Debris", ParticleSpawnMode3D.Burst, 60, 1.5f, 0.11f,
                new(0.92f, 0.88f, 0.78f, 0.95f), new(0.55f, 0.5f, 0.4f, 0f), new(0, 2.0f, 0), 2.0f, 55);
            Q("quad.debris_confetti", "Debris (Confetti)", "Debris", ParticleSpawnMode3D.Burst, 120, 2.4f, 0.10f,
                new(1f, 0.35f, 0.55f, 0.9f), new(0.2f, 0.1f, 0.6f, 0f), new(0, 3.5f, 0), 2.5f, 140);

            // Shockwaves
            Q("quad.shockwave_ring", "Shockwave Ring", "Shockwaves", ParticleSpawnMode3D.Burst, 60, 0.55f, 0.45f,
                new(0.9f, 0.95f, 1f, 0.65f), new(0.4f, 0.55f, 1f, 0f), new(0, 0.15f, 0), 0.2f, 48);
            Q("quad.shockwave_blast", "Shockwave Blast", "Shockwaves", ParticleSpawnMode3D.Burst, 90, 0.7f, 0.5f,
                new(1f, 0.9f, 0.6f, 0.7f), new(1f, 0.4f, 0.1f, 0f), new(0, 0.4f, 0), 0.5f, 70);
            Q("quad.shockwave_sonic", "Shockwave Sonic", "Shockwaves", ParticleSpawnMode3D.Burst, 70, 0.6f, 0.4f,
                new(0.65f, 0.85f, 1f, 0.55f), new(0.2f, 0.35f, 0.8f, 0f), new(0, 0.25f, 0), 0.3f, 55);
            Q("quad.shockwave_magic", "Shockwave Magic", "Shockwaves", ParticleSpawnMode3D.Burst, 75, 0.75f, 0.42f,
                new(0.85f, 0.45f, 1f, 0.6f), new(0.25f, 0.05f, 0.7f, 0f), new(0, 0.35f, 0), 0.4f, 60);
            R("ribbon.shock_arc", "Shock Arc", "Shockwaves", ParticleSpawnMode3D.Burst, 40, 0.55f, 0.2f, 0.08f, 0.95f, 1.5f,
                new(0.9f, 0.95f, 1f, 0.8f), new(0.3f, 0.5f, 1f, 0f), new(0, 0.1f, 3.5f), 0.2f, 12);

            // Sparks variants
            Q("quad.sparks_weld", "Sparks (Weld)", "Sparks", ParticleSpawnMode3D.Burst, 180, 0.55f, 0.06f,
                new(1f, 0.95f, 0.55f, 1f), new(1f, 0.35f, 0.05f, 0f), new(0, 2.8f, 0), 2.2f, 120);
            Q("quad.sparks_grind", "Sparks (Grind)", "Sparks", ParticleSpawnMode3D.Timed, 200, 0.45f, 0.05f,
                new(1f, 0.9f, 0.45f, 1f), new(1f, 0.25f, 0.05f, 0f), new(1.5f, 1.2f, 0), 2.5f, timed: 1.5f);
            Q("quad.sparks_electric", "Sparks (Electric)", "Sparks", ParticleSpawnMode3D.Burst, 140, 0.4f, 0.07f,
                new(0.7f, 0.9f, 1f, 1f), new(0.2f, 0.4f, 1f, 0f), new(0, 1.5f, 0), 2.0f, 100);
            Q("quad.sparks_magic", "Sparks (Magic)", "Sparks", ParticleSpawnMode3D.Burst, 150, 0.7f, 0.08f,
                new(1f, 0.55f, 1f, 0.95f), new(0.3f, 0.1f, 0.8f, 0f), new(0, 1.8f, 0), 1.8f, 110);
            Q("quad.sparks_fireworks", "Sparks (Fireworks)", "Sparks", ParticleSpawnMode3D.Burst, 220, 1.4f, 0.09f,
                new(1f, 0.4f, 0.5f, 1f), new(1f, 0.85f, 0.2f, 0f), new(0, 4.5f, 0), 3.5f, 200, maxP: 8192);
            Q("quad.sparks_forge", "Sparks (Forge)", "Sparks", ParticleSpawnMode3D.Constant, 90, 0.65f, 0.07f,
                new(1f, 0.7f, 0.25f, 0.95f), new(0.8f, 0.15f, 0.05f, 0f), new(0, 1.6f, 0), 1.5f);
            Q("quad.sparks_flint", "Sparks (Flint)", "Sparks", ParticleSpawnMode3D.Burst, 100, 0.35f, 0.05f,
                new(1f, 0.85f, 0.4f, 1f), new(1f, 0.3f, 0.05f, 0f), new(0.8f, 1.0f, 0), 1.8f, 40);

            // Steam / Fog
            Q("quad.steam_vent", "Steam Vent", "Steam", ParticleSpawnMode3D.Constant, 45, 2.8f, 0.3f,
                new(0.9f, 0.92f, 0.95f, 0.35f), new(0.7f, 0.75f, 0.8f, 0f), new(0, 1.4f, 0), 0.45f);
            Q("quad.steam_puff", "Steam Puff", "Steam", ParticleSpawnMode3D.Burst, 55, 2.0f, 0.34f,
                new(0.92f, 0.94f, 0.96f, 0.4f), new(0.65f, 0.7f, 0.75f, 0f), new(0, 1.1f, 0), 0.5f, 80);
            Q("quad.steam_kettle", "Steam Kettle", "Steam", ParticleSpawnMode3D.Timed, 70, 1.6f, 0.22f,
                new(0.95f, 0.96f, 0.98f, 0.45f), new(0.7f, 0.72f, 0.76f, 0f), new(0, 2.2f, 0), 0.35f, timed: 2.5f);
            Q("quad.fog_ground", "Fog (Ground)", "Fog", ParticleSpawnMode3D.Constant, 25, 5.5f, 0.55f,
                new(0.7f, 0.75f, 0.8f, 0.18f), new(0.5f, 0.55f, 0.6f, 0f), new(0.15f, 0.05f, 0), 0.2f, maxP: 8192);
            Q("quad.fog_dense", "Fog (Dense)", "Fog", ParticleSpawnMode3D.Constant, 35, 4.8f, 0.65f,
                new(0.6f, 0.65f, 0.7f, 0.25f), new(0.35f, 0.4f, 0.45f, 0f), new(0.1f, 0.02f, 0.05f), 0.15f, maxP: 8192);
            Q("quad.fog_rolling", "Fog (Rolling)", "Fog", ParticleSpawnMode3D.Timed, 40, 4.0f, 0.5f,
                new(0.75f, 0.78f, 0.82f, 0.22f), new(0.45f, 0.5f, 0.55f, 0f), new(0.4f, 0.08f, 0), 0.25f, timed: 8f, maxP: 8192);
            Q("quad.mist_morning", "Mist (Morning)", "Fog", ParticleSpawnMode3D.Constant, 20, 6.0f, 0.48f,
                new(0.85f, 0.88f, 0.9f, 0.15f), new(0.65f, 0.7f, 0.75f, 0f), new(0.08f, 0.03f, 0.04f), 0.12f);

            // Rain / Weather sheets
            Q("quad.rain_sheet", "Rain Sheet", "Weather", ParticleSpawnMode3D.Constant, 180, 1.1f, 0.05f,
                new(0.55f, 0.7f, 1f, 0.45f), new(0.35f, 0.5f, 0.9f, 0f), new(0, -6.5f, 0), 0.8f, maxP: 8192);
            Q("quad.rain_heavy", "Rain (Heavy)", "Weather", ParticleSpawnMode3D.Constant, 260, 0.9f, 0.06f,
                new(0.5f, 0.65f, 0.95f, 0.5f), new(0.3f, 0.45f, 0.85f, 0f), new(0.4f, -8.0f, 0), 1.0f, maxP: 8192);
            Q("quad.rain_drizzle", "Rain (Drizzle)", "Weather", ParticleSpawnMode3D.Constant, 90, 1.4f, 0.04f,
                new(0.65f, 0.78f, 1f, 0.3f), new(0.45f, 0.6f, 0.9f, 0f), new(0, -4.0f, 0), 0.5f);
            Q("quad.sleet", "Sleet", "Weather", ParticleSpawnMode3D.Constant, 120, 1.2f, 0.05f,
                new(0.8f, 0.88f, 1f, 0.5f), new(0.55f, 0.7f, 0.95f, 0f), new(0.2f, -5.5f, 0), 0.7f);
            Q("quad.hail", "Hail", "Weather", ParticleSpawnMode3D.Burst, 100, 0.85f, 0.07f,
                new(0.9f, 0.95f, 1f, 0.85f), new(0.6f, 0.75f, 0.95f, 0f), new(0, -7.0f, 0), 1.5f, 90);
            R("ribbon.rain_streak", "Rain Streak", "Weather", ParticleSpawnMode3D.Constant, 100, 0.5f, 0.04f, 0.04f, 0.98f, 4.5f,
                new(0.55f, 0.7f, 1f, 0.55f), new(0.35f, 0.5f, 0.9f, 0f), new(0, -7.5f, 0), 0.3f);

            // Leaves / Nature
            Q("quad.leaf_swirl", "Leaf Swirl", "Nature", ParticleSpawnMode3D.Timed, 40, 3.5f, 0.14f,
                new(0.55f, 0.7f, 0.2f, 0.85f), new(0.45f, 0.25f, 0.05f, 0f), new(0.6f, 0.4f, 0.3f), 0.9f, timed: 5f);
            Q("quad.leaf_fall", "Leaf Fall", "Nature", ParticleSpawnMode3D.Constant, 25, 5.0f, 0.13f,
                new(0.7f, 0.45f, 0.1f, 0.8f), new(0.4f, 0.2f, 0.05f, 0f), new(0.15f, -0.35f, 0.1f), 0.4f);
            Q("quad.petal_cherry", "Petals (Cherry)", "Nature", ParticleSpawnMode3D.Constant, 35, 4.2f, 0.1f,
                new(1f, 0.7f, 0.8f, 0.75f), new(0.9f, 0.4f, 0.55f, 0f), new(0.2f, -0.25f, 0.15f), 0.35f);
            Q("quad.seeds_dandelion", "Seeds (Dandelion)", "Nature", ParticleSpawnMode3D.Burst, 50, 4.5f, 0.09f,
                new(0.95f, 0.95f, 0.9f, 0.7f), new(0.8f, 0.8f, 0.75f, 0f), new(0.3f, 0.8f, 0.2f), 0.7f, 60);
            Q("quad.pollen", "Pollen", "Nature", ParticleSpawnMode3D.Constant, 55, 3.8f, 0.05f,
                new(1f, 0.95f, 0.55f, 0.4f), new(0.9f, 0.75f, 0.2f, 0f), new(0.1f, 0.15f, 0.08f), 0.25f);

            // Sand / Dust / Ash
            Q("quad.sand_blow", "Sand Blow", "Sand", ParticleSpawnMode3D.Timed, 110, 2.0f, 0.1f,
                new(0.85f, 0.7f, 0.4f, 0.55f), new(0.55f, 0.4f, 0.2f, 0f), new(1.8f, 0.25f, 0.2f), 0.8f, timed: 4f);
            Q("quad.sand_whirl", "Sand Whirl", "Sand", ParticleSpawnMode3D.Timed, 90, 2.4f, 0.12f,
                new(0.8f, 0.65f, 0.35f, 0.5f), new(0.5f, 0.35f, 0.15f, 0f), new(0.9f, 0.6f, 0.9f), 1.0f, timed: 5f);
            Q("quad.sand_kick", "Sand Kick", "Sand", ParticleSpawnMode3D.Burst, 80, 1.1f, 0.14f,
                new(0.82f, 0.68f, 0.38f, 0.6f), new(0.5f, 0.38f, 0.18f, 0f), new(0.5f, 1.2f, 0), 1.4f, 90);
            Q("quad.ash_rise", "Ash Rise", "Ash", ParticleSpawnMode3D.Constant, 50, 3.6f, 0.08f,
                new(0.35f, 0.32f, 0.3f, 0.55f), new(0.15f, 0.12f, 0.1f, 0f), new(0.05f, 0.9f, 0.05f), 0.45f);
            Q("quad.ash_fall", "Ash Fall", "Ash", ParticleSpawnMode3D.Constant, 60, 4.0f, 0.07f,
                new(0.4f, 0.38f, 0.36f, 0.5f), new(0.18f, 0.15f, 0.12f, 0f), new(0.1f, -0.4f, 0.05f), 0.35f);
            Q("quad.ash_burst", "Ash Burst", "Ash", ParticleSpawnMode3D.Burst, 100, 1.8f, 0.12f,
                new(0.3f, 0.28f, 0.26f, 0.65f), new(0.1f, 0.08f, 0.06f, 0f), new(0, 1.5f, 0), 1.5f, 110);
            Q("quad.cinder_storm", "Cinder Storm", "Ash", ParticleSpawnMode3D.Timed, 80, 2.5f, 0.09f,
                new(1f, 0.45f, 0.1f, 0.7f), new(0.2f, 0.05f, 0.02f, 0f), new(0.3f, 1.2f, 0.2f), 0.9f, timed: 6f);

            // Portal / Shield / Teleport
            Q("quad.portal_swirl", "Portal Swirl", "Portal", ParticleSpawnMode3D.Constant, 70, 1.8f, 0.16f,
                new(0.55f, 0.25f, 1f, 0.7f), new(0.15f, 0.05f, 0.55f, 0f), new(0.4f, 0.8f, 0.4f), 0.7f);
            Q("quad.portal_burst", "Portal Burst", "Portal", ParticleSpawnMode3D.Burst, 120, 0.9f, 0.22f,
                new(0.7f, 0.35f, 1f, 0.85f), new(0.2f, 0.05f, 0.7f, 0f), new(0, 1.5f, 0), 1.8f, 130);
            Q("quad.portal_rim", "Portal Rim", "Portal", ParticleSpawnMode3D.Timed, 90, 1.2f, 0.12f,
                new(0.85f, 0.55f, 1f, 0.8f), new(0.35f, 0.1f, 0.9f, 0f), new(0.8f, 0.2f, 0.8f), 0.5f, timed: 2f);
            R("ribbon.portal_helix", "Portal Helix", "Portal", ParticleSpawnMode3D.Timed, 55, 1.4f, 0.14f, 0.06f, 0.88f, 2.2f,
                new(0.75f, 0.4f, 1f, 0.75f), new(0.25f, 0.05f, 0.7f, 0f), new(0.5f, 2.0f, 0.5f), 0.4f, timed: 2.5f);
            Q("quad.shield_hit", "Shield Hit", "Shield", ParticleSpawnMode3D.Burst, 80, 0.55f, 0.18f,
                new(0.45f, 0.85f, 1f, 0.8f), new(0.15f, 0.35f, 1f, 0f), new(0, 0.8f, 0), 1.2f, 70);
            Q("quad.shield_break", "Shield Break", "Shield", ParticleSpawnMode3D.Burst, 140, 0.9f, 0.16f,
                new(0.55f, 0.9f, 1f, 0.9f), new(0.2f, 0.4f, 1f, 0f), new(0, 1.6f, 0), 2.0f, 160);
            Q("quad.shield_aura", "Shield Aura", "Shield", ParticleSpawnMode3D.Constant, 40, 2.0f, 0.2f,
                new(0.4f, 0.8f, 1f, 0.35f), new(0.15f, 0.4f, 0.9f, 0f), new(0, 0.35f, 0), 0.3f);
            R("ribbon.shield_arc", "Shield Arc", "Shield", ParticleSpawnMode3D.Burst, 30, 0.6f, 0.16f, 0.07f, 0.95f, 1.8f,
                new(0.5f, 0.9f, 1f, 0.75f), new(0.15f, 0.4f, 1f, 0f), new(0, 1.0f, 2.5f), 0.25f, 8);
            Q("quad.teleport_out", "Teleport Out", "Teleport", ParticleSpawnMode3D.Burst, 100, 0.7f, 0.16f,
                new(0.4f, 0.95f, 1f, 0.85f), new(0.1f, 0.35f, 0.9f, 0f), new(0, 2.5f, 0), 1.5f, 110);
            Q("quad.teleport_in", "Teleport In", "Teleport", ParticleSpawnMode3D.Burst, 100, 0.7f, 0.16f,
                new(0.55f, 1f, 0.75f, 0.85f), new(0.1f, 0.55f, 0.3f, 0f), new(0, -1.5f, 0), 1.4f, 110);
            Q("quad.teleport_sparkle", "Teleport Sparkle", "Teleport", ParticleSpawnMode3D.Timed, 80, 1.1f, 0.09f,
                new(0.75f, 1f, 0.95f, 0.8f), new(0.2f, 0.55f, 0.9f, 0f), new(0.3f, 1.0f, 0.3f), 0.8f, timed: 1.2f);
            L("lightning.teleport_arc", "Teleport Arc", "Teleport", 0.35f, 0.14f, 3, 0.32f, 6.5f, 0.2f,
                new(0, 2.8f, 0), new(0.6f, 1f, 0.95f, 1f), new(0.15f, 0.55f, 0.9f, 0.4f));

            // Hit impacts
            Q("quad.hit_slash", "Hit (Slash)", "Impacts", ParticleSpawnMode3D.Burst, 70, 0.4f, 0.12f,
                new(1f, 1f, 1f, 0.9f), new(0.7f, 0.1f, 0.1f, 0f), new(1.5f, 0.5f, 0), 1.6f, 50);
            Q("quad.hit_blunt", "Hit (Blunt)", "Impacts", ParticleSpawnMode3D.Burst, 60, 0.55f, 0.18f,
                new(0.7f, 0.7f, 0.7f, 0.8f), new(0.35f, 0.35f, 0.35f, 0f), new(0, 1.2f, 0), 1.3f, 55);
            Q("quad.hit_pierce", "Hit (Pierce)", "Impacts", ParticleSpawnMode3D.Burst, 50, 0.35f, 0.08f,
                new(0.95f, 0.95f, 1f, 0.95f), new(0.5f, 0.55f, 0.7f, 0f), new(0, 0.6f, 2.0f), 1.0f, 40);
            Q("quad.hit_fire", "Hit (Fire)", "Impacts", ParticleSpawnMode3D.Burst, 80, 0.6f, 0.14f,
                new(1f, 0.65f, 0.2f, 0.9f), new(0.8f, 0.1f, 0.02f, 0f), new(0, 1.8f, 0), 1.5f, 70);
            Q("quad.hit_ice", "Hit (Ice)", "Impacts", ParticleSpawnMode3D.Burst, 75, 0.65f, 0.12f,
                new(0.7f, 0.9f, 1f, 0.85f), new(0.2f, 0.45f, 1f, 0f), new(0, 1.2f, 0), 1.4f, 65);
            Q("quad.hit_poison", "Hit (Poison)", "Impacts", ParticleSpawnMode3D.Burst, 70, 0.7f, 0.13f,
                new(0.55f, 1f, 0.25f, 0.75f), new(0.15f, 0.35f, 0.1f, 0f), new(0, 1.0f, 0), 1.2f, 60);
            Q("quad.hit_blood", "Hit (Blood)", "Impacts", ParticleSpawnMode3D.Burst, 90, 0.75f, 0.1f,
                new(0.65f, 0.05f, 0.08f, 0.95f), new(0.25f, 0.02f, 0.03f, 0f), new(0.4f, 0.8f, 0.2f), 1.6f, 85);
            Q("quad.hit_crit", "Hit (Critical)", "Impacts", ParticleSpawnMode3D.Burst, 100, 0.55f, 0.15f,
                new(1f, 0.9f, 0.35f, 1f), new(1f, 0.35f, 0.05f, 0f), new(0, 2.2f, 0), 2.0f, 95);
            R("ribbon.hit_slash_trail", "Hit Slash Trail", "Impacts", ParticleSpawnMode3D.Burst, 25, 0.35f, 0.12f, 0.05f, 0.95f, 2.5f,
                new(1f, 1f, 1f, 0.9f), new(0.8f, 0.1f, 0.1f, 0f), new(3.0f, 0.2f, 0.5f), 0.3f, 6);
            L("lightning.hit_arc", "Hit Arc", "Impacts", 0.25f, 0.12f, 2, 0.22f, 7.5f, 0.16f,
                new(0.5f, 1.5f, 0), new(0.9f, 0.95f, 1f, 1f), new(0.35f, 0.55f, 1f, 0.35f));

            // Extra ambience / utility across categories
            Q("quad.embers_whirl", "Embers Whirl", "Fire", ParticleSpawnMode3D.Timed, 85, 2.2f, 0.08f,
                new(1f, 0.5f, 0.15f, 0.7f), new(0.5f, 0.05f, 0.02f, 0f), new(0.5f, 1.0f, 0.5f), 0.8f, timed: 5f);
            Q("quad.smoke_bomb", "Smoke Bomb", "Smoke", ParticleSpawnMode3D.Burst, 70, 3.2f, 0.4f,
                new(0.4f, 0.42f, 0.45f, 0.55f), new(0.2f, 0.2f, 0.22f, 0f), new(0, 0.8f, 0), 0.7f, 100);
            Q("quad.dust_footstep", "Dust Footstep", "Dust", ParticleSpawnMode3D.Burst, 40, 0.7f, 0.18f,
                new(0.55f, 0.5f, 0.4f, 0.4f), new(0.35f, 0.3f, 0.25f, 0f), new(0, 0.5f, 0), 0.6f, 35);
            Q("quad.waterfall_mist", "Waterfall Mist", "Water", ParticleSpawnMode3D.Constant, 55, 2.5f, 0.28f,
                new(0.75f, 0.9f, 1f, 0.3f), new(0.45f, 0.7f, 1f, 0f), new(0.15f, -0.4f, 0.1f), 0.35f);
            Q("quad.holy_burst", "Holy Burst", "Magic", ParticleSpawnMode3D.Burst, 90, 1.0f, 0.2f,
                new(1f, 0.95f, 0.7f, 0.85f), new(1f, 0.8f, 0.25f, 0f), new(0, 2.0f, 0), 1.3f, 100);
            Q("quad.shadow_wisp", "Shadow Wisp", "Magic", ParticleSpawnMode3D.Constant, 30, 2.8f, 0.18f,
                new(0.25f, 0.1f, 0.35f, 0.55f), new(0.05f, 0.02f, 0.1f, 0f), new(0.1f, 0.7f, 0.1f), 0.4f);
            Q("quad.energy_orb_burst", "Energy Orb Burst", "Energy", ParticleSpawnMode3D.Burst, 110, 0.8f, 0.15f,
                new(0.4f, 1f, 0.9f, 0.9f), new(0.1f, 0.35f, 0.9f, 0f), new(0, 1.6f, 0), 1.7f, 120);
            R("ribbon.meteor_trail", "Meteor Trail", "Energy", ParticleSpawnMode3D.Timed, 50, 1.2f, 0.2f, 0.07f, 0.9f, 2.0f,
                new(1f, 0.7f, 0.25f, 0.85f), new(1f, 0.15f, 0.05f, 0f), new(0, -3.5f, 1.5f), 0.4f, timed: 1.5f);
            L("lightning.shield_zap", "Shield Zap", "Shield", 0.3f, 0.13f, 3, 0.28f, 8f, 0.18f,
                new(0.8f, 2.0f, 0.3f), new(0.7f, 0.95f, 1f, 1f), new(0.25f, 0.55f, 1f, 0.4f));
            L("lightning.portal_fork", "Portal Fork", "Portal", 0.4f, 0.15f, 4, 0.4f, 7f, 0.22f,
                new(0.6f, 3.2f, 0.6f), new(0.85f, 0.45f, 1f, 1f), new(0.4f, 0.1f, 0.8f, 0.4f));
            Q("quad.blizzard_gust", "Blizzard Gust", "Weather", ParticleSpawnMode3D.Timed, 140, 2.2f, 0.08f,
                new(0.9f, 0.95f, 1f, 0.55f), new(0.7f, 0.85f, 1f, 0f), new(1.5f, -0.2f, 0.4f), 0.7f, timed: 4f, maxP: 8192);
            Q("quad.volcano_ash", "Volcano Ash", "Ash", ParticleSpawnMode3D.Constant, 70, 4.5f, 0.16f,
                new(0.25f, 0.2f, 0.18f, 0.45f), new(0.08f, 0.05f, 0.04f, 0f), new(0.2f, 1.5f, 0.1f), 0.6f, maxP: 8192);
        }
    }
}
