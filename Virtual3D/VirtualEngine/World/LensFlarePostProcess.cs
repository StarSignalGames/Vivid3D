using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.Draw;
using Virtual3D.ECS;
using Virtual3D.UI;
using Virtual3D.Vulkan;

namespace Virtual3D.World
{
    public enum IrisType
    {
        Radial,
        Cinema
    }

    public class LensFlarePostProcess : PostProcess, IDynamicProperties
    {
        public override string Name => "Lens Flare";

        // Modern screen-space flares (Chapman + Unity HDRP-style regular/reversed/warped/streaks).

        [Category("Lens Flare")]
        [Description("Brightness threshold for flare generation.")]
        [Range(0.0f, 2.0f)]
        public float Threshold { get; set; } = 0.85f;

        [Category("Lens Flare")]
        [Description("Soft knee width as a fraction of Threshold (Jimenez bright-pass).")]
        [Range(0.0f, 1.0f)]
        public float SoftKnee { get; set; } = 0.4f;

        [Category("Lens Flare")]
        [Description("Overall strength of the lens flare.")]
        [Range(0.0f, 10.0f)]
        public float Intensity { get; set; } = 0.75f;

        [Category("Lens Flare")]
        [Description("Color tint of all flare features.")]
        public Vector3 FlareColor { get; set; } = new Vector3(1.0f, 0.95f, 0.9f);

        [Category("Ghosts")]
        [Description("Number of reflection ghosts.")]
        public int GhostCount { get; set; } = 3;

        [Category("Ghosts")]
        [Description("Per-sample dimmer (HDRP Sample Dimmer).")]
        [Range(0.05f, 1.0f)]
        public float SampleDimmer { get; set; } = 0.5f;

        /// <summary>Legacy alias for SampleDimmer (scene serialization).</summary>
        [Browsable(false)]
        public float GhostSpacing
        {
            get => SampleDimmer;
            set => SampleDimmer = Math.Clamp(value, 0.05f, 1.0f);
        }

        [Category("Ghosts")]
        [Description("How far ghosts start from the source (HDRP Starting Position).")]
        [Range(0.1f, 3.0f)]
        public float StartingPosition { get; set; } = 1.25f;

        [Category("Ghosts")]
        [Description("Scale of regular/reversed ghost sampling (HDRP Scale).")]
        [Range(0.25f, 4.0f)]
        public float GhostScale { get; set; } = 1.5f;

        [Category("Ghosts")]
        [Description("Strength of mirrored (regular) ghosts.")]
        [Range(0.0f, 3.0f)]
        public float RegularMultiplier { get; set; } = 1.0f;

        [Category("Ghosts")]
        [Description("Strength of flipped (reversed) ghosts.")]
        [Range(0.0f, 3.0f)]
        public float ReversedMultiplier { get; set; } = 1.0f;

        [Category("Ghosts")]
        [Description("Strength of polar warped flares + Chapman halo.")]
        [Range(0.0f, 3.0f)]
        public float WarpedMultiplier { get; set; } = 1.0f;

        [Category("Ghosts")]
        [Description("Halo ring radius in UV space.")]
        [Range(0.05f, 0.9f)]
        public float HaloRadius { get; set; } = 0.45f;

        [Category("Ghosts")]
        [Description("Halo ring thickness.")]
        [Range(0.01f, 0.4f)]
        public float HaloThickness { get; set; } = 0.1f;

        [Category("Ghosts")]
        [Description("XY stretch of the warped polar halo.")]
        public Vector2 WarpedScale { get; set; } = new Vector2(1.0f, 1.0f);

        [Category("Ghosts")]
        [Description("Emphasize flares toward screen edges (never fully kills center).")]
        [Range(0.0f, 1.0f)]
        public float Vignette { get; set; } = 0.35f;

        [Category("Optical")]
        [Description("Barrel + radial chromatic aberration (red/blue prism split).")]
        [Range(0.0f, 0.35f)]
        public float ChromaticAberration { get; set; } = 0.07f;

        [Category("Optical")]
        [Description("Spectral tint along ghosts (red/magenta/blue).")]
        [Range(0.0f, 1.0f)]
        public float SpectralStrength { get; set; } = 0.5f;

        [Category("Optical")]
        [Description("Procedural lens dirt / micro-scratches on composite.")]
        [Range(0.0f, 1.0f)]
        public float DirtIntensity { get; set; } = 0.25f;

        [Category("Optical")]
        [Description("Chapman starburst mask on composite (detail only, not rays).")]
        [Range(0.0f, 1.0f)]
        public float StarburstIntensity { get; set; } = 0.15f;

        [Category("Streaks")]
        [Description("Anamorphic streak strength (0 = off). Combines with ghosts.")]
        [Range(0.0f, 3.0f)]
        public float StreakIntensity { get; set; } = 0.35f;

        [Category("Streaks")]
        [Description("Length of anamorphic streaks.")]
        [Range(0.0f, 1.0f)]
        public float StreakLength { get; set; } = 0.5f;

        [Category("Streaks")]
        [Description("Streak angle in degrees (0 = horizontal).")]
        [Range(-180.0f, 180.0f)]
        public float StreakOrientation { get; set; } = 0.0f;

        [Category("Streaks")]
        [Description("Localizes streaks to brighter cores (higher = tighter).")]
        [Range(0.0f, 1.0f)]
        public float StreakThreshold { get; set; } = 0.25f;

        [Category("Streaks")]
        [Description("Tint for anamorphic streaks.")]
        public Vector3 StreakColor { get; set; } = new Vector3(0.55f, 0.7f, 1.0f);

        [Category("Iris")]
        [Description("Enable diffraction iris spikes into the flare buffer.")]
        public bool EnableIris { get; set; } = false;

        [Category("Iris")]
        [Description("Type of iris starburst.")]
        public IrisType IrisType { get; set; } = IrisType.Radial;

        [Category("Iris")]
        [Description("Strength of the diffraction spikes.")]
        public float IrisIntensity { get; set; } = 0.25f;

        [Category("Iris")]
        [Description("Length of the diffraction spikes.")]
        public float IrisStreakLength { get; set; } = 0.2f;

        [Category("Iris")]
        [Description("Angular spread of the fan in Cinema mode.")]
        public float IrisFanSpread { get; set; } = 0.08f;

        [Category("Iris")]
        [Description("Color of the diffraction spikes.")]
        public Vector3 IrisColor { get; set; } = new Vector3(0.7f, 0.85f, 1.0f);

        [Browsable(false)]
        [Obsolete("Use StreakIntensity / ghost multipliers instead.")]
        public bool CinematicMode
        {
            get => StreakIntensity > 0.01f && RegularMultiplier < 0.01f;
            set
            {
                if (value)
                {
                    StreakIntensity = Math.Max(StreakIntensity, 1.0f);
                    RegularMultiplier = 0f;
                    ReversedMultiplier = 0f;
                    WarpedMultiplier = 0f;
                }
            }
        }

        private static readonly System.Collections.Generic.IReadOnlyList<PostProcessPreset> _presets = new[]
        {
            // ── Reference implementations ────────────────────────────────────
            new PostProcessPreset("Chapman Classic", new()
            {
                ["Threshold"] = 1.2f, ["SoftKnee"] = 0.4f, ["Intensity"] = 0.55f,
                ["FlareColor"] = new Vector3(1f, 0.95f, 0.88f),
                ["GhostCount"] = 3, ["SampleDimmer"] = 0.55f, ["StartingPosition"] = 1.25f, ["GhostScale"] = 1.5f,
                ["RegularMultiplier"] = 1.0f, ["ReversedMultiplier"] = 0.85f, ["WarpedMultiplier"] = 1.0f,
                ["HaloRadius"] = 0.45f, ["HaloThickness"] = 0.1f, ["WarpedScale"] = new Vector2(1f, 1f),
                ["Vignette"] = 0.45f, ["ChromaticAberration"] = 0.045f, ["SpectralStrength"] = 0.358f,
                ["DirtIntensity"] = 0.2f, ["StarburstIntensity"] = 0.12f,
                ["StreakIntensity"] = 0f, ["EnableIris"] = false
            }),
            new PostProcessPreset("HDRP Default", new()
            {
                ["Threshold"] = 1.15f, ["SoftKnee"] = 0.35f, ["Intensity"] = 0.55f,
                ["FlareColor"] = new Vector3(1f, 1f, 1f),
                ["GhostCount"] = 3, ["SampleDimmer"] = 0.5f, ["StartingPosition"] = 1.25f, ["GhostScale"] = 1.5f,
                ["RegularMultiplier"] = 1.0f, ["ReversedMultiplier"] = 1.0f, ["WarpedMultiplier"] = 1.0f,
                ["HaloRadius"] = 0.42f, ["HaloThickness"] = 0.09f, ["WarpedScale"] = new Vector2(1f, 1f),
                ["Vignette"] = 0.45f, ["ChromaticAberration"] = 0.067f, ["SpectralStrength"] = 0.413f,
                ["DirtIntensity"] = 0.15f, ["StarburstIntensity"] = 0.1f,
                ["StreakIntensity"] = 0.4f, ["StreakLength"] = 0.5f, ["StreakOrientation"] = 0f,
                ["StreakThreshold"] = 0.25f, ["StreakColor"] = new Vector3(0.55f, 0.55f, 1f),
                ["EnableIris"] = false
            }),
            new PostProcessPreset("HDRP Cinematic", new()
            {
                ["Threshold"] = 1.1f, ["SoftKnee"] = 0.35f, ["Intensity"] = 0.52f,
                ["FlareColor"] = new Vector3(1f, 0.97f, 0.94f),
                ["GhostCount"] = 3, ["SampleDimmer"] = 0.5f, ["StartingPosition"] = 1.25f, ["GhostScale"] = 1.5f,
                ["RegularMultiplier"] = 1.0f, ["ReversedMultiplier"] = 1.0f, ["WarpedMultiplier"] = 0.9f,
                ["HaloRadius"] = 0.45f, ["HaloThickness"] = 0.1f, ["WarpedScale"] = new Vector2(1.05f, 0.95f),
                ["Vignette"] = 0.45f, ["ChromaticAberration"] = 0.059f, ["SpectralStrength"] = 0.468f,
                ["DirtIntensity"] = 0.28f, ["StarburstIntensity"] = 0.18f,
                ["StreakIntensity"] = 0.55f, ["StreakLength"] = 0.55f, ["StreakOrientation"] = 0f,
                ["StreakThreshold"] = 0.22f, ["StreakColor"] = new Vector3(0.5f, 0.65f, 1.05f),
                ["EnableIris"] = false
            }),

            // ── Anamorphic / film ────────────────────────────────────────────
            new PostProcessPreset("Anamorphic Blue", new()
            {
                ["Threshold"] = 1.05f, ["SoftKnee"] = 0.4f, ["Intensity"] = 0.5f,
                ["FlareColor"] = new Vector3(0.85f, 0.92f, 1.05f),
                ["GhostCount"] = 2, ["SampleDimmer"] = 0.45f, ["StartingPosition"] = 1.2f, ["GhostScale"] = 1.4f,
                ["RegularMultiplier"] = 0.55f, ["ReversedMultiplier"] = 0.4f, ["WarpedMultiplier"] = 0.5f,
                ["HaloRadius"] = 0.4f, ["HaloThickness"] = 0.08f, ["WarpedScale"] = new Vector2(1.4f, 0.7f),
                ["Vignette"] = 0.45f, ["ChromaticAberration"] = 0.069f, ["SpectralStrength"] = 0.385f,
                ["DirtIntensity"] = 0.2f, ["StarburstIntensity"] = 0.08f,
                ["StreakIntensity"] = 1.25f, ["StreakLength"] = 0.75f, ["StreakOrientation"] = 0f,
                ["StreakThreshold"] = 0.2f, ["StreakColor"] = new Vector3(0.35f, 0.55f, 1.25f),
                ["EnableIris"] = false
            }),
            new PostProcessPreset("JJ Abrams", new()
            {
                ["Threshold"] = 0.95f, ["SoftKnee"] = 0.5f, ["Intensity"] = 0.7f,
                ["FlareColor"] = new Vector3(1.05f, 0.95f, 0.85f),
                ["GhostCount"] = 4, ["SampleDimmer"] = 0.6f, ["StartingPosition"] = 1.1f, ["GhostScale"] = 1.65f,
                ["RegularMultiplier"] = 1.15f, ["ReversedMultiplier"] = 1.0f, ["WarpedMultiplier"] = 0.85f,
                ["HaloRadius"] = 0.48f, ["HaloThickness"] = 0.12f, ["WarpedScale"] = new Vector2(1.35f, 0.75f),
                ["Vignette"] = 0.4f, ["ChromaticAberration"] = 0.045f, ["SpectralStrength"] = 0.495f,
                ["DirtIntensity"] = 0.15f, ["StarburstIntensity"] = 0.25f,
                ["StreakIntensity"] = 1.45f, ["StreakLength"] = 0.85f, ["StreakOrientation"] = 0f,
                ["StreakThreshold"] = 0.15f, ["StreakColor"] = new Vector3(0.55f, 0.75f, 1.3f),
                ["EnableIris"] = true, ["IrisIntensity"] = 0.35f, ["IrisType"] = IrisType.Radial
            }),
            new PostProcessPreset("Subtle Anamorphic", new()
            {
                ["Threshold"] = 1.05f, ["SoftKnee"] = 0.3f, ["Intensity"] = 0.55f,
                ["FlareColor"] = new Vector3(1f, 0.98f, 0.96f),
                ["GhostCount"] = 2, ["SampleDimmer"] = 0.4f, ["StartingPosition"] = 1.3f, ["GhostScale"] = 1.35f,
                ["RegularMultiplier"] = 0.45f, ["ReversedMultiplier"] = 0.3f, ["WarpedMultiplier"] = 0.35f,
                ["HaloRadius"] = 0.38f, ["HaloThickness"] = 0.07f, ["WarpedScale"] = new Vector2(1.2f, 0.85f),
                ["Vignette"] = 0.45f, ["ChromaticAberration"] = 0.045f, ["SpectralStrength"] = 0.358f,
                ["DirtIntensity"] = 0.1f, ["StarburstIntensity"] = 0.05f,
                ["StreakIntensity"] = 0.4f, ["StreakLength"] = 0.45f, ["StreakOrientation"] = 0f,
                ["StreakThreshold"] = 0.3f, ["StreakColor"] = new Vector3(0.6f, 0.7f, 1.0f),
                ["EnableIris"] = false
            }),
            new PostProcessPreset("Ring of Fire", new()
            {
                ["Threshold"] = 1.0f, ["SoftKnee"] = 0.45f, ["Intensity"] = 0.55f,
                ["FlareColor"] = new Vector3(1.05f, 0.85f, 0.7f),
                ["GhostCount"] = 3, ["SampleDimmer"] = 0.5f, ["StartingPosition"] = 1.15f, ["GhostScale"] = 1.55f,
                ["RegularMultiplier"] = 0.5f, ["ReversedMultiplier"] = 0.45f, ["WarpedMultiplier"] = 1.4f,
                ["HaloRadius"] = 0.55f, ["HaloThickness"] = 0.16f, ["WarpedScale"] = new Vector2(1.15f, 1.15f),
                ["Vignette"] = 0.4f, ["ChromaticAberration"] = 0.079f, ["SpectralStrength"] = 0.385f,
                ["DirtIntensity"] = 0.35f, ["StarburstIntensity"] = 0.2f,
                ["StreakIntensity"] = 0.25f, ["StreakLength"] = 0.4f,
                ["StreakColor"] = new Vector3(1.0f, 0.55f, 0.35f),
                ["EnableIris"] = false
            }),

            // ── Games / known looks ──────────────────────────────────────────
            new PostProcessPreset("Cyberpunk 2077", new()
            {
                ["Threshold"] = 1.0f, ["SoftKnee"] = 0.4f, ["Intensity"] = 0.58f,
                ["FlareColor"] = new Vector3(0.9f, 0.95f, 1.1f),
                ["GhostCount"] = 4, ["SampleDimmer"] = 0.55f, ["StartingPosition"] = 1.2f, ["GhostScale"] = 1.55f,
                ["RegularMultiplier"] = 1.0f, ["ReversedMultiplier"] = 0.75f, ["WarpedMultiplier"] = 0.95f,
                ["HaloRadius"] = 0.44f, ["HaloThickness"] = 0.1f, ["WarpedScale"] = new Vector2(1.1f, 0.9f),
                ["Vignette"] = 0.45f, ["ChromaticAberration"] = 0.081f, ["SpectralStrength"] = 0.495f,
                ["DirtIntensity"] = 0.4f, ["StarburstIntensity"] = 0.15f,
                ["StreakIntensity"] = 0.7f, ["StreakLength"] = 0.6f, ["StreakOrientation"] = 0f,
                ["StreakThreshold"] = 0.2f, ["StreakColor"] = new Vector3(0.45f, 0.85f, 1.2f),
                ["EnableIris"] = false
            }),
            new PostProcessPreset("Mass Effect", new()
            {
                ["Threshold"] = 1.15f, ["SoftKnee"] = 0.35f, ["Intensity"] = 0.5f,
                ["FlareColor"] = new Vector3(0.95f, 0.98f, 1.08f),
                ["GhostCount"] = 3, ["SampleDimmer"] = 0.5f, ["StartingPosition"] = 1.25f, ["GhostScale"] = 1.45f,
                ["RegularMultiplier"] = 0.9f, ["ReversedMultiplier"] = 0.7f, ["WarpedMultiplier"] = 0.75f,
                ["HaloRadius"] = 0.42f, ["HaloThickness"] = 0.09f, ["WarpedScale"] = new Vector2(1.05f, 0.95f),
                ["Vignette"] = 0.45f, ["ChromaticAberration"] = 0.067f, ["SpectralStrength"] = 0.413f,
                ["DirtIntensity"] = 0.22f, ["StarburstIntensity"] = 0.12f,
                ["StreakIntensity"] = 0.65f, ["StreakLength"] = 0.55f,
                ["StreakColor"] = new Vector3(0.5f, 0.65f, 1.15f),
                ["EnableIris"] = false
            }),
            new PostProcessPreset("MGS5", new()
            {
                ["Threshold"] = 1.25f, ["SoftKnee"] = 0.3f, ["Intensity"] = 0.4f,
                ["FlareColor"] = new Vector3(1f, 0.98f, 0.95f),
                ["GhostCount"] = 2, ["SampleDimmer"] = 0.45f, ["StartingPosition"] = 1.3f, ["GhostScale"] = 1.4f,
                ["RegularMultiplier"] = 0.75f, ["ReversedMultiplier"] = 0.55f, ["WarpedMultiplier"] = 0.65f,
                ["HaloRadius"] = 0.4f, ["HaloThickness"] = 0.08f, ["WarpedScale"] = new Vector2(1f, 1f),
                ["Vignette"] = 0.45f, ["ChromaticAberration"] = 0.045f, ["SpectralStrength"] = 0.358f,
                ["DirtIntensity"] = 0.18f, ["StarburstIntensity"] = 0.08f,
                ["StreakIntensity"] = 0.5f, ["StreakLength"] = 0.5f,
                ["StreakColor"] = new Vector3(0.55f, 0.6f, 1.0f),
                ["EnableIris"] = false
            }),
            new PostProcessPreset("Battlefield Dirt", new()
            {
                ["Threshold"] = 1.1f, ["SoftKnee"] = 0.4f, ["Intensity"] = 0.5f,
                ["FlareColor"] = new Vector3(1.02f, 0.96f, 0.88f),
                ["GhostCount"] = 3, ["SampleDimmer"] = 0.5f, ["StartingPosition"] = 1.2f, ["GhostScale"] = 1.5f,
                ["RegularMultiplier"] = 0.95f, ["ReversedMultiplier"] = 0.8f, ["WarpedMultiplier"] = 0.85f,
                ["HaloRadius"] = 0.45f, ["HaloThickness"] = 0.1f, ["WarpedScale"] = new Vector2(1f, 1f),
                ["Vignette"] = 0.45f, ["ChromaticAberration"] = 0.045f, ["SpectralStrength"] = 0.358f,
                ["DirtIntensity"] = 0.75f, ["StarburstIntensity"] = 0.2f,
                ["StreakIntensity"] = 0.35f, ["StreakLength"] = 0.45f,
                ["StreakColor"] = new Vector3(0.7f, 0.75f, 0.95f),
                ["EnableIris"] = true, ["IrisIntensity"] = 0.3f
            }),
            new PostProcessPreset("No Man's Sky", new()
            {
                ["Threshold"] = 0.95f, ["SoftKnee"] = 0.5f, ["Intensity"] = 0.6f,
                ["FlareColor"] = new Vector3(1.05f, 0.9f, 1.05f),
                ["GhostCount"] = 4, ["SampleDimmer"] = 0.65f, ["StartingPosition"] = 1.15f, ["GhostScale"] = 1.6f,
                ["RegularMultiplier"] = 1.05f, ["ReversedMultiplier"] = 0.9f, ["WarpedMultiplier"] = 1.1f,
                ["HaloRadius"] = 0.5f, ["HaloThickness"] = 0.14f, ["WarpedScale"] = new Vector2(1.2f, 1.1f),
                ["Vignette"] = 0.4f, ["ChromaticAberration"] = 0.045f, ["SpectralStrength"] = 0.468f,
                ["DirtIntensity"] = 0.2f, ["StarburstIntensity"] = 0.3f,
                ["StreakIntensity"] = 0.45f, ["StreakLength"] = 0.55f,
                ["StreakColor"] = new Vector3(0.9f, 0.55f, 1.15f),
                ["EnableIris"] = false
            }),
            new PostProcessPreset("Batman Knight", new()
            {
                ["Threshold"] = 1.2f, ["SoftKnee"] = 0.35f, ["Intensity"] = 0.55f,
                ["FlareColor"] = new Vector3(0.95f, 0.98f, 1.05f),
                ["GhostCount"] = 3, ["SampleDimmer"] = 0.5f, ["StartingPosition"] = 1.25f, ["GhostScale"] = 1.5f,
                ["RegularMultiplier"] = 0.85f, ["ReversedMultiplier"] = 0.7f, ["WarpedMultiplier"] = 0.7f,
                ["HaloRadius"] = 0.42f, ["HaloThickness"] = 0.09f, ["WarpedScale"] = new Vector2(1f, 1f),
                ["Vignette"] = 0.45f, ["ChromaticAberration"] = 0.045f, ["SpectralStrength"] = 0.358f,
                ["DirtIntensity"] = 0.3f, ["StarburstIntensity"] = 0.35f,
                ["StreakIntensity"] = 0.2f, ["StreakLength"] = 0.35f,
                ["StreakColor"] = new Vector3(0.7f, 0.8f, 1.0f),
                ["EnableIris"] = true, ["IrisIntensity"] = 0.4f, ["IrisType"] = IrisType.Radial
            }),

            // ── Mood / photographic ──────────────────────────────────────────
            new PostProcessPreset("Subtle Photographic", new()
            {
                ["Threshold"] = 1.05f, ["SoftKnee"] = 0.28f, ["Intensity"] = 0.55f,
                ["FlareColor"] = new Vector3(1f, 0.99f, 0.97f),
                ["GhostCount"] = 2, ["SampleDimmer"] = 0.4f, ["StartingPosition"] = 1.35f, ["GhostScale"] = 1.3f,
                ["RegularMultiplier"] = 0.55f, ["ReversedMultiplier"] = 0.35f, ["WarpedMultiplier"] = 0.4f,
                ["HaloRadius"] = 0.38f, ["HaloThickness"] = 0.06f, ["WarpedScale"] = new Vector2(1f, 1f),
                ["Vignette"] = 0.45f, ["ChromaticAberration"] = 0.045f, ["SpectralStrength"] = 0.358f,
                ["DirtIntensity"] = 0.12f, ["StarburstIntensity"] = 0.04f,
                ["StreakIntensity"] = 0.12f, ["StreakLength"] = 0.35f,
                ["StreakColor"] = new Vector3(0.75f, 0.8f, 0.95f),
                ["EnableIris"] = false
            }),
            new PostProcessPreset("Soft Cinematic", new()
            {
                ["Threshold"] = 1.15f, ["SoftKnee"] = 0.45f, ["Intensity"] = 0.4f,
                ["FlareColor"] = new Vector3(1.02f, 0.97f, 0.92f),
                ["GhostCount"] = 3, ["SampleDimmer"] = 0.5f, ["StartingPosition"] = 1.25f, ["GhostScale"] = 1.45f,
                ["RegularMultiplier"] = 0.85f, ["ReversedMultiplier"] = 0.7f, ["WarpedMultiplier"] = 0.8f,
                ["HaloRadius"] = 0.46f, ["HaloThickness"] = 0.11f, ["WarpedScale"] = new Vector2(1.05f, 0.95f),
                ["Vignette"] = 0.45f, ["ChromaticAberration"] = 0.045f, ["SpectralStrength"] = 0.385f,
                ["DirtIntensity"] = 0.25f, ["StarburstIntensity"] = 0.12f,
                ["StreakIntensity"] = 0.4f, ["StreakLength"] = 0.5f,
                ["StreakColor"] = new Vector3(0.6f, 0.7f, 1.0f),
                ["EnableIris"] = false
            }),
            new PostProcessPreset("Golden Hour", new()
            {
                ["Threshold"] = 1.05f, ["SoftKnee"] = 0.45f, ["Intensity"] = 0.55f,
                ["FlareColor"] = new Vector3(1.15f, 0.9f, 0.65f),
                ["GhostCount"] = 3, ["SampleDimmer"] = 0.55f, ["StartingPosition"] = 1.2f, ["GhostScale"] = 1.5f,
                ["RegularMultiplier"] = 0.95f, ["ReversedMultiplier"] = 0.75f, ["WarpedMultiplier"] = 0.9f,
                ["HaloRadius"] = 0.48f, ["HaloThickness"] = 0.12f, ["WarpedScale"] = new Vector2(1.1f, 1f),
                ["Vignette"] = 0.4f, ["ChromaticAberration"] = 0.067f, ["SpectralStrength"] = 0.44f,
                ["DirtIntensity"] = 0.3f, ["StarburstIntensity"] = 0.15f,
                ["StreakIntensity"] = 0.45f, ["StreakLength"] = 0.55f,
                ["StreakColor"] = new Vector3(1.15f, 0.7f, 0.4f),
                ["EnableIris"] = false
            }),
            new PostProcessPreset("Cold Sci-Fi", new()
            {
                ["Threshold"] = 1.1f, ["SoftKnee"] = 0.35f, ["Intensity"] = 0.5f,
                ["FlareColor"] = new Vector3(0.8f, 0.95f, 1.15f),
                ["GhostCount"] = 3, ["SampleDimmer"] = 0.5f, ["StartingPosition"] = 1.25f, ["GhostScale"] = 1.55f,
                ["RegularMultiplier"] = 0.9f, ["ReversedMultiplier"] = 0.85f, ["WarpedMultiplier"] = 0.95f,
                ["HaloRadius"] = 0.44f, ["HaloThickness"] = 0.1f, ["WarpedScale"] = new Vector2(1.15f, 0.85f),
                ["Vignette"] = 0.45f, ["ChromaticAberration"] = 0.069f, ["SpectralStrength"] = 0.468f,
                ["DirtIntensity"] = 0.2f, ["StarburstIntensity"] = 0.18f,
                ["StreakIntensity"] = 0.75f, ["StreakLength"] = 0.65f,
                ["StreakColor"] = new Vector3(0.4f, 0.85f, 1.3f),
                ["EnableIris"] = false
            }),
            new PostProcessPreset("Neon Night", new()
            {
                ["Threshold"] = 0.9f, ["SoftKnee"] = 0.5f, ["Intensity"] = 0.62f,
                ["FlareColor"] = new Vector3(1.05f, 0.85f, 1.1f),
                ["GhostCount"] = 4, ["SampleDimmer"] = 0.6f, ["StartingPosition"] = 1.15f, ["GhostScale"] = 1.6f,
                ["RegularMultiplier"] = 1.0f, ["ReversedMultiplier"] = 0.9f, ["WarpedMultiplier"] = 1.0f,
                ["HaloRadius"] = 0.46f, ["HaloThickness"] = 0.12f, ["WarpedScale"] = new Vector2(1.2f, 0.9f),
                ["Vignette"] = 0.4f, ["ChromaticAberration"] = 0.045f, ["SpectralStrength"] = 0.413f,
                ["DirtIntensity"] = 0.35f, ["StarburstIntensity"] = 0.22f,
                ["StreakIntensity"] = 0.9f, ["StreakLength"] = 0.7f,
                ["StreakColor"] = new Vector3(1.1f, 0.35f, 0.95f),
                ["EnableIris"] = false
            }),
            new PostProcessPreset("Dreamy Soft", new()
            {
                ["Threshold"] = 0.85f, ["SoftKnee"] = 0.65f, ["Intensity"] = 0.55f,
                ["FlareColor"] = new Vector3(1.05f, 0.95f, 1.0f),
                ["GhostCount"] = 3, ["SampleDimmer"] = 0.7f, ["StartingPosition"] = 1.1f, ["GhostScale"] = 1.35f,
                ["RegularMultiplier"] = 0.8f, ["ReversedMultiplier"] = 0.65f, ["WarpedMultiplier"] = 1.05f,
                ["HaloRadius"] = 0.52f, ["HaloThickness"] = 0.18f, ["WarpedScale"] = new Vector2(1.1f, 1.1f),
                ["Vignette"] = 0.75f, ["ChromaticAberration"] = 0.054f, ["SpectralStrength"] = 0.468f,
                ["DirtIntensity"] = 0.15f, ["StarburstIntensity"] = 0.1f,
                ["StreakIntensity"] = 0.3f, ["StreakLength"] = 0.45f,
                ["StreakColor"] = new Vector3(0.85f, 0.7f, 1.05f),
                ["EnableIris"] = false
            }),
            new PostProcessPreset("High Contrast Sun", new()
            {
                ["Threshold"] = 1.05f, ["SoftKnee"] = 0.22f, ["Intensity"] = 0.55f,
                ["FlareColor"] = new Vector3(1f, 0.98f, 0.95f),
                ["GhostCount"] = 3, ["SampleDimmer"] = 0.45f, ["StartingPosition"] = 1.35f, ["GhostScale"] = 1.55f,
                ["RegularMultiplier"] = 1.0f, ["ReversedMultiplier"] = 0.85f, ["WarpedMultiplier"] = 0.7f,
                ["HaloRadius"] = 0.4f, ["HaloThickness"] = 0.07f, ["WarpedScale"] = new Vector2(1f, 1f),
                ["Vignette"] = 0.45f, ["ChromaticAberration"] = 0.045f, ["SpectralStrength"] = 0.358f,
                ["DirtIntensity"] = 0.2f, ["StarburstIntensity"] = 0.15f,
                ["StreakIntensity"] = 0.25f, ["StreakLength"] = 0.4f,
                ["StreakColor"] = new Vector3(0.65f, 0.7f, 0.95f),
                ["EnableIris"] = false
            }),
            new PostProcessPreset("Vintage Film", new()
            {
                ["Threshold"] = 1.2f, ["SoftKnee"] = 0.4f, ["Intensity"] = 0.55f,
                ["FlareColor"] = new Vector3(1.08f, 0.92f, 0.75f),
                ["GhostCount"] = 3, ["SampleDimmer"] = 0.55f, ["StartingPosition"] = 1.25f, ["GhostScale"] = 1.45f,
                ["RegularMultiplier"] = 0.9f, ["ReversedMultiplier"] = 0.7f, ["WarpedMultiplier"] = 0.8f,
                ["HaloRadius"] = 0.45f, ["HaloThickness"] = 0.11f, ["WarpedScale"] = new Vector2(1.05f, 1f),
                ["Vignette"] = 0.45f, ["ChromaticAberration"] = 0.059f, ["SpectralStrength"] = 0.413f,
                ["DirtIntensity"] = 0.55f, ["StarburstIntensity"] = 0.18f,
                ["StreakIntensity"] = 0.3f, ["StreakLength"] = 0.45f,
                ["StreakColor"] = new Vector3(1.0f, 0.75f, 0.5f),
                ["EnableIris"] = false
            }),

            // ── Feature-focused ──────────────────────────────────────────────
            new PostProcessPreset("Ghosts Only", new()
            {
                ["Threshold"] = 1.2f, ["SoftKnee"] = 0.35f, ["Intensity"] = 0.55f,
                ["FlareColor"] = new Vector3(1f, 0.96f, 0.92f),
                ["GhostCount"] = 4, ["SampleDimmer"] = 0.55f, ["StartingPosition"] = 1.2f, ["GhostScale"] = 1.55f,
                ["RegularMultiplier"] = 1.15f, ["ReversedMultiplier"] = 1.0f, ["WarpedMultiplier"] = 0.35f,
                ["HaloRadius"] = 0.4f, ["HaloThickness"] = 0.08f, ["WarpedScale"] = new Vector2(1f, 1f),
                ["Vignette"] = 0.45f, ["ChromaticAberration"] = 0.059f, ["SpectralStrength"] = 0.468f,
                ["DirtIntensity"] = 0.2f, ["StarburstIntensity"] = 0.08f,
                ["StreakIntensity"] = 0f, ["EnableIris"] = false
            }),
            new PostProcessPreset("Streaks Only", new()
            {
                ["Threshold"] = 1.1f, ["SoftKnee"] = 0.35f, ["Intensity"] = 0.4f,
                ["FlareColor"] = new Vector3(1f, 1f, 1f),
                ["GhostCount"] = 1, ["SampleDimmer"] = 0.3f, ["StartingPosition"] = 1.25f, ["GhostScale"] = 1.5f,
                ["RegularMultiplier"] = 0f, ["ReversedMultiplier"] = 0f, ["WarpedMultiplier"] = 0f,
                ["Vignette"] = 0.5f, ["ChromaticAberration"] = 0.067f, ["SpectralStrength"] = 0.358f,
                ["DirtIntensity"] = 0.15f, ["StarburstIntensity"] = 0.05f,
                ["StreakIntensity"] = 1.35f, ["StreakLength"] = 0.8f, ["StreakOrientation"] = 0f,
                ["StreakThreshold"] = 0.2f, ["StreakColor"] = new Vector3(0.45f, 0.7f, 1.25f),
                ["EnableIris"] = false
            }),
            new PostProcessPreset("Warped Halo", new()
            {
                ["Threshold"] = 1.15f, ["SoftKnee"] = 0.4f, ["Intensity"] = 0.55f,
                ["FlareColor"] = new Vector3(0.95f, 0.98f, 1.05f),
                ["GhostCount"] = 2, ["SampleDimmer"] = 0.45f, ["StartingPosition"] = 1.25f, ["GhostScale"] = 1.5f,
                ["RegularMultiplier"] = 0.35f, ["ReversedMultiplier"] = 0.25f, ["WarpedMultiplier"] = 1.5f,
                ["HaloRadius"] = 0.52f, ["HaloThickness"] = 0.15f, ["WarpedScale"] = new Vector2(1.25f, 0.85f),
                ["Vignette"] = 0.45f, ["ChromaticAberration"] = 0.069f, ["SpectralStrength"] = 0.495f,
                ["DirtIntensity"] = 0.25f, ["StarburstIntensity"] = 0.15f,
                ["StreakIntensity"] = 0.2f, ["StreakLength"] = 0.4f,
                ["StreakColor"] = new Vector3(0.55f, 0.75f, 1.1f),
                ["EnableIris"] = false
            }),
            new PostProcessPreset("Spectral Rainbow", new()
            {
                ["Threshold"] = 1.05f, ["SoftKnee"] = 0.4f, ["Intensity"] = 0.5f,
                ["FlareColor"] = new Vector3(1f, 1f, 1f),
                ["GhostCount"] = 5, ["SampleDimmer"] = 0.65f, ["StartingPosition"] = 1.15f, ["GhostScale"] = 1.6f,
                ["RegularMultiplier"] = 1.0f, ["ReversedMultiplier"] = 0.95f, ["WarpedMultiplier"] = 0.9f,
                ["HaloRadius"] = 0.45f, ["HaloThickness"] = 0.1f, ["WarpedScale"] = new Vector2(1.1f, 1f),
                ["Vignette"] = 0.45f, ["ChromaticAberration"] = 0.073f, ["SpectralStrength"] = 0.55f,
                ["DirtIntensity"] = 0.2f, ["StarburstIntensity"] = 0.2f,
                ["StreakIntensity"] = 0.35f, ["StreakLength"] = 0.5f,
                ["StreakColor"] = new Vector3(0.8f, 0.6f, 1.15f),
                ["EnableIris"] = false
            }),
            new PostProcessPreset("Cinema Iris", new()
            {
                ["Threshold"] = 1.15f, ["SoftKnee"] = 0.35f, ["Intensity"] = 0.55f,
                ["FlareColor"] = new Vector3(1f, 0.97f, 0.95f),
                ["GhostCount"] = 2, ["SampleDimmer"] = 0.45f, ["StartingPosition"] = 1.25f, ["GhostScale"] = 1.45f,
                ["RegularMultiplier"] = 0.7f, ["ReversedMultiplier"] = 0.55f, ["WarpedMultiplier"] = 0.6f,
                ["HaloRadius"] = 0.42f, ["HaloThickness"] = 0.08f, ["WarpedScale"] = new Vector2(1f, 1f),
                ["Vignette"] = 0.45f, ["ChromaticAberration"] = 0.045f, ["SpectralStrength"] = 0.358f,
                ["DirtIntensity"] = 0.25f, ["StarburstIntensity"] = 0.35f,
                ["StreakIntensity"] = 0.3f, ["StreakLength"] = 0.45f,
                ["StreakColor"] = new Vector3(0.55f, 0.7f, 1.05f),
                ["EnableIris"] = true, ["IrisIntensity"] = 0.45f, ["IrisType"] = IrisType.Cinema,
                ["IrisFanSpread"] = 0.08f, ["IrisColor"] = new Vector3(0.7f, 0.85f, 1.1f)
            }),
            new PostProcessPreset("FPS Neon", new()
            {
                ["Threshold"] = 0.95f, ["SoftKnee"] = 0.45f, ["Intensity"] = 0.65f,
                ["FlareColor"] = new Vector3(1.05f, 0.95f, 1.05f),
                ["GhostCount"] = 3, ["SampleDimmer"] = 0.55f, ["StartingPosition"] = 1.2f, ["GhostScale"] = 1.5f,
                ["RegularMultiplier"] = 0.9f, ["ReversedMultiplier"] = 0.75f, ["WarpedMultiplier"] = 0.85f,
                ["HaloRadius"] = 0.43f, ["HaloThickness"] = 0.1f, ["WarpedScale"] = new Vector2(1.15f, 0.9f),
                ["Vignette"] = 0.4f, ["ChromaticAberration"] = 0.045f, ["SpectralStrength"] = 0.35f,
                ["DirtIntensity"] = 0.3f, ["StarburstIntensity"] = 0.2f,
                ["StreakIntensity"] = 1.0f, ["StreakLength"] = 0.7f,
                ["StreakColor"] = new Vector3(0.7f, 0.9f, 1.25f),
                ["EnableIris"] = false
            }),
            new PostProcessPreset("Nuclear Bloom", new()
            {
                ["Threshold"] = 0.75f, ["SoftKnee"] = 0.7f, ["Intensity"] = 0.75f,
                ["FlareColor"] = new Vector3(1.1f, 1.05f, 0.85f),
                ["GhostCount"] = 4, ["SampleDimmer"] = 0.7f, ["StartingPosition"] = 1.1f, ["GhostScale"] = 1.4f,
                ["RegularMultiplier"] = 1.1f, ["ReversedMultiplier"] = 0.95f, ["WarpedMultiplier"] = 1.2f,
                ["HaloRadius"] = 0.55f, ["HaloThickness"] = 0.2f, ["WarpedScale"] = new Vector2(1.2f, 1.15f),
                ["Vignette"] = 0.7f, ["ChromaticAberration"] = 0.079f, ["SpectralStrength"] = 0.495f,
                ["DirtIntensity"] = 0.25f, ["StarburstIntensity"] = 0.25f,
                ["StreakIntensity"] = 0.85f, ["StreakLength"] = 0.75f,
                ["StreakColor"] = new Vector3(0.95f, 1.05f, 0.55f),
                ["EnableIris"] = false
            }),
            new PostProcessPreset("Off Axis Tilt", new()
            {
                ["Threshold"] = 1.15f, ["SoftKnee"] = 0.35f, ["Intensity"] = 0.55f,
                ["FlareColor"] = new Vector3(1f, 0.97f, 0.95f),
                ["GhostCount"] = 3, ["SampleDimmer"] = 0.5f, ["StartingPosition"] = 1.25f, ["GhostScale"] = 1.5f,
                ["RegularMultiplier"] = 0.9f, ["ReversedMultiplier"] = 0.8f, ["WarpedMultiplier"] = 0.85f,
                ["HaloRadius"] = 0.44f, ["HaloThickness"] = 0.1f, ["WarpedScale"] = new Vector2(1.3f, 0.8f),
                ["Vignette"] = 0.45f, ["ChromaticAberration"] = 0.059f, ["SpectralStrength"] = 0.413f,
                ["DirtIntensity"] = 0.25f, ["StarburstIntensity"] = 0.15f,
                ["StreakIntensity"] = 0.7f, ["StreakLength"] = 0.6f, ["StreakOrientation"] = 12f,
                ["StreakThreshold"] = 0.22f, ["StreakColor"] = new Vector3(0.5f, 0.7f, 1.15f),
                ["EnableIris"] = false
            }),
        };
        public override System.Collections.Generic.IReadOnlyList<PostProcessPreset> Presets => _presets;

        // ── GL path ──────────────────────────────────────────────────────────
        private Shader? _thresholdShader;
        private Shader? _genShader;
        private Shader? _blurShader;
        private Shader? _streakShader;
        private Shader? _irisShader;
        private Shader? _compositeShader;

        private RenderTarget2D? _thresholdTarget;
        private RenderTarget2D? _flareTarget;
        private RenderTarget2D? _blurTarget;

        // ── Vulkan push constants (must match ShadersVK layouts) ─────────────
        [StructLayout(LayoutKind.Sequential)]
        private struct ThresholdPush
        {
            public int DstW, DstH;
            public float SrcTexelX, SrcTexelY;
            public float Threshold;
            public float SoftKnee;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GenPush
        {
            public int DstW, DstH;
            public int GhostCount;
            public float SampleDimmer;
            public float Aspect;
            public float HaloRadius;
            public float HaloThickness;
            public float ChromaticAberration;
            public float RegularMul;
            public float ReversedMul;
            public float WarpedMul;
            public float Vignette;
            public float StartingPosition;
            public float GhostScale;
            public float SpectralStrength;
            public float WarpedScaleX;
            public float WarpedScaleY;
            public float ColorR, ColorG, ColorB;
            public float FeatureGain;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StreakPush
        {
            public int DstW, DstH;
            public int Samples;
            public int Additive;
            public float Spacing;
            public float OrientationRad;
            public float ChromaticAberration;
            public float StreakThreshold;
            public float ColorR, ColorG, ColorB;
            public float Intensity;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IrisPush
        {
            public int DstW, DstH;
            public int Samples;
            public int IrisType;
            public float Spacing;
            public float Aspect;
            public float FanSpread;
            public float Phase;
            public float ColorR, ColorG, ColorB;
            public float Pad1;
            public float CenterX, CenterY;
            public float Pad2, Pad3;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BlurPush
        {
            public int DstW, DstH;
            public float TexelX, TexelY;
            public int Horizontal;
            public float Pad0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CompositePush
        {
            public int DstW, DstH;
            public float Intensity;
            public float DirtIntensity;
            public float StarburstIntensity;
            public float StarburstPhase;
            public float Aspect;
            public float Pad0;
        }

        private Pipeline _thresholdPipeline, _genPipeline, _streakPipeline, _irisPipeline, _blurPipeline, _compositePipeline;
        private PipelineLayout _thresholdLayout, _genLayout, _streakLayout, _irisLayout, _blurLayout, _compositeLayout;
        private DescriptorSetLayout _twoBindingDsLayout, _compositeDsLayout;
        private DescriptorSet[] _thresholdSets = new DescriptorSet[2];
        private DescriptorSet[] _genSets = new DescriptorSet[2];
        private DescriptorSet[] _streakSets = new DescriptorSet[2];
        private DescriptorSet[] _irisSets = new DescriptorSet[2];
        private DescriptorSet[] _blurHSets = new DescriptorSet[2];
        private DescriptorSet[] _blurVSets = new DescriptorSet[2];
        private DescriptorSet[] _compositeSets = new DescriptorSet[2];
        private Sampler _sampler;

        // Dual-buffered quarter-res intermediates [frame]
        private Image[] _vkThreshold = new Image[2];
        private DeviceMemory[] _vkThresholdMem = new DeviceMemory[2];
        private ImageView[] _vkThresholdView = new ImageView[2];
        private Image[] _vkFlare = new Image[2];
        private DeviceMemory[] _vkFlareMem = new DeviceMemory[2];
        private ImageView[] _vkFlareView = new ImageView[2];
        private Image[] _vkBlur = new Image[2];
        private DeviceMemory[] _vkBlurMem = new DeviceMemory[2];
        private ImageView[] _vkBlurView = new ImageView[2];
        private int _vkWidth, _vkHeight;

        private long _loadedThresholdTicks, _loadedGenTicks, _loadedStreakTicks;
        private long _loadedIrisTicks, _loadedBlurTicks, _loadedCompositeTicks;

        public LensFlarePostProcess()
        {
            InitializeShaders();
        }

        private void InitializeShaders()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string vertPath = Path.Combine(baseDir, "Shaders/pp_vert.vert");

            try
            {
                if (File.Exists(vertPath))
                {
                    string thresh = Path.Combine(baseDir, "Shaders/pp_bloom_threshold.frag");
                    string gen = Path.Combine(baseDir, "Shaders/pp_lensflare_gen.frag");
                    string blur = Path.Combine(baseDir, "Shaders/pp_bloom_blur.frag");
                    string streak = Path.Combine(baseDir, "Shaders/pp_lensflare_streak.frag");
                    string iris = Path.Combine(baseDir, "Shaders/pp_lensflare_starburst.frag");
                    string comp = Path.Combine(baseDir, "Shaders/pp_lensflare_composite.frag");
                    if (File.Exists(thresh)) _thresholdShader = new Shader(vertPath, thresh);
                    if (File.Exists(gen)) _genShader = new Shader(vertPath, gen);
                    if (File.Exists(blur)) _blurShader = new Shader(vertPath, blur);
                    if (File.Exists(streak)) _streakShader = new Shader(vertPath, streak);
                    if (File.Exists(iris)) _irisShader = new Shader(vertPath, iris);
                    if (File.Exists(comp)) _compositeShader = new Shader(vertPath, comp);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[LensFlare] GL shader init failed: {ex.Message}");
            }
        }

        public bool IsPropertyVisible(string propertyName)
        {
            if (propertyName == nameof(IrisFanSpread)) return EnableIris && IrisType == IrisType.Cinema;
            if (propertyName == nameof(IrisType) || propertyName == nameof(IrisIntensity) ||
                propertyName == nameof(IrisStreakLength) || propertyName == nameof(IrisColor))
                return EnableIris;
            if (propertyName == nameof(StreakLength) || propertyName == nameof(StreakOrientation) ||
                propertyName == nameof(StreakThreshold) || propertyName == nameof(StreakColor))
                return StreakIntensity > 0.001f;
            return true;
        }

        public override void Resize(int width, int height)
        {
            base.Resize(width, height);

            _thresholdTarget?.Dispose();
            _flareTarget?.Dispose();
            _blurTarget?.Dispose();

            int fw = Math.Max(1, width / 4);
            int fh = Math.Max(1, height / 4);

            _thresholdTarget = new RenderTarget2D(fw, fh);
            _flareTarget = new RenderTarget2D(fw, fh);
            _blurTarget = new RenderTarget2D(fw, fh);
        }

        public override void Apply(Draw2D renderer, RenderTarget2D source, RenderTarget2D? destination, Action<Draw2D, string>? maskRequest = null)
        {
            if (_thresholdTarget == null || _flareTarget == null || _blurTarget == null ||
                _thresholdShader == null || _genShader == null || _blurShader == null ||
                _streakShader == null || _compositeShader == null)
            {
                return;
            }

            _thresholdShader.SetFloat("uThreshold", Threshold);
            renderer.DrawFBOToFBO(source, _thresholdTarget, _thresholdShader);

            bool wroteFlare = false;
            if (RegularMultiplier > 0.001f || ReversedMultiplier > 0.001f || WarpedMultiplier > 0.001f)
            {
                _genShader.SetInt("uGhostCount", GhostCount);
                _genShader.SetFloat("uGhostSpacing", SampleDimmer);
                _genShader.SetVector3("uFlareColor", FlareColor);
                renderer.DrawFBOToFBO(_thresholdTarget, _flareTarget, _genShader);
                wroteFlare = true;
            }

            if (StreakIntensity > 0.001f)
            {
                _streakShader.SetInt("uSamples", 32);
                _streakShader.SetFloat("uSpacing", StreakLength / 32.0f);
                _streakShader.SetVector3("uStreakColor", StreakColor);
                if (wroteFlare)
                    renderer.DrawFBOToFBO(_thresholdTarget, _flareTarget, _streakShader, BlendMode.Additive);
                else
                    renderer.DrawFBOToFBO(_thresholdTarget, _flareTarget, _streakShader);
                wroteFlare = true;
            }

            if (EnableIris && _irisShader != null)
            {
                _irisShader.SetInt("uSamples", 32);
                _irisShader.SetInt("uIrisType", (int)IrisType);
                _irisShader.SetFloat("uSpacing", IrisStreakLength / 32.0f);
                _irisShader.SetVector3("uIrisColor", IrisColor * IrisIntensity);
                _irisShader.SetVector2("uCenter", new Vector2(0.5f, 0.5f));
                _irisShader.SetFloat("uAspect", (float)_flareTarget.Width / Math.Max(_flareTarget.Height, 1));
                _irisShader.SetFloat("uFanSpread", IrisFanSpread);
                renderer.DrawFBOToFBO(_thresholdTarget, _flareTarget, _irisShader, BlendMode.Additive);
                wroteFlare = true;
            }

            if (!wroteFlare)
            {
                if (destination != null) renderer.DrawFBOToFBO(source, destination);
                return;
            }

            _blurShader.SetFloat("uBlurRadius", 1.0f);
            _blurShader.SetBool("horizontal", true);
            renderer.DrawFBOToFBO(_flareTarget, _blurTarget, _blurShader);
            _blurShader.SetBool("horizontal", false);
            renderer.DrawFBOToFBO(_blurTarget, _flareTarget, _blurShader);

            if (destination != null) renderer.PushRenderTarget(destination);

            renderer.Begin();
            renderer.SetShader(_compositeShader);
            _compositeShader.SetFloat("uIntensity", Intensity);

            OpenTK.Graphics.OpenGL4.GL.ActiveTexture(OpenTK.Graphics.OpenGL4.TextureUnit.Texture1);
            OpenTK.Graphics.OpenGL4.GL.BindTexture(OpenTK.Graphics.OpenGL4.TextureTarget.Texture2D, _flareTarget.Handle);
            _compositeShader.SetInt("texture0", 0);
            _compositeShader.SetInt("texture1", 1);

            renderer.DrawFBOToScreen(source);
            renderer.End();

            if (destination != null) renderer.PopRenderTarget();
            OpenTK.Graphics.OpenGL4.GL.ActiveTexture(OpenTK.Graphics.OpenGL4.TextureUnit.Texture0);
        }

        public override unsafe void ApplyVulkan(VulkanRTManager rt, CommandBuffer cmd, Image sourceImage, ImageView sourceView, Image dstImage, ImageView dstView, CameraComponent camera)
        {
            if (!Enabled) return;

            int width = rt.RenderWidth;
            int height = rt.RenderHeight;
            if (width <= 0 || height <= 0 || sourceImage.Handle == 0 || dstImage.Handle == 0)
            {
                CopyThrough(rt, cmd, sourceImage, dstImage, width, height);
                return;
            }

            int fIdx = GameRenderer.FrameIndex & 1;
            int otherIdx = fIdx ^ 1;

            if (!EnsureVulkanPipelines(rt, otherIdx))
            {
                CopyThrough(rt, cmd, sourceImage, dstImage, width, height);
                return;
            }

            if (!EnsureQuarterImages(rt, cmd, width, height, fIdx, otherIdx))
            {
                CopyThrough(rt, cmd, sourceImage, dstImage, width, height);
                return;
            }

            uint qw = (uint)Math.Max(1, width / 4);
            uint qh = (uint)Math.Max(1, height / 4);
            float srcTexelX = 1.0f / width;
            float srcTexelY = 1.0f / height;
            float qTexelX = 1.0f / qw;
            float qTexelY = 1.0f / qh;

            // Barrier: scene readable, quarter targets writable
            {
                var barriers = stackalloc ImageMemoryBarrier[4];
                barriers[0] = Barrier(sourceImage, AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentWriteBit, AccessFlags.ShaderReadBit);
                barriers[1] = Barrier(_vkThreshold[fIdx], AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit, AccessFlags.ShaderWriteBit);
                barriers[2] = Barrier(_vkFlare[fIdx], AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit, AccessFlags.ShaderWriteBit);
                barriers[3] = Barrier(_vkBlur[fIdx], AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit, AccessFlags.ShaderWriteBit);
                VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 4, barriers);
            }

            // 1. Soft-knee threshold
            WriteTwoBinding(rt, _thresholdSets[fIdx], sourceView, _vkThresholdView[fIdx]);
            DispatchTwo(rt, cmd, _thresholdPipeline, _thresholdLayout, _thresholdSets[fIdx],
                new ThresholdPush
                {
                    DstW = (int)qw, DstH = (int)qh,
                    SrcTexelX = srcTexelX, SrcTexelY = srcTexelY,
                    Threshold = Threshold,
                    SoftKnee = SoftKnee
                }, sizeof(ThresholdPush), qw, qh);

            {
                var b = Barrier(_vkThreshold[fIdx], AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit);
                VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 1, &b);
            }

            float aspect = (float)qw / Math.Max(qh, 1);
            float phase = 0f;
            if (camera?.Owner != null)
            {
                var f = camera.Owner.Forward;
                phase = f.X + f.Y * 2.0f + f.Z * 3.0f;
            }

            bool wroteGhosts = RegularMultiplier > 0.001f || ReversedMultiplier > 0.001f || WarpedMultiplier > 0.001f;
            bool wroteStreak = StreakIntensity > 0.001f;
            bool wroteIris = EnableIris;

            if (!wroteGhosts && !wroteStreak && !wroteIris)
            {
                CopyThrough(rt, cmd, sourceImage, dstImage, width, height);
                return;
            }

            // 2. Ghost / halo feature generation (Chapman + HDRP regular/reversed/warped)
            if (wroteGhosts)
            {
                WriteTwoBinding(rt, _genSets[fIdx], _vkThresholdView[fIdx], _vkFlareView[fIdx]);
                DispatchTwo(rt, cmd, _genPipeline, _genLayout, _genSets[fIdx],
                    new GenPush
                    {
                        DstW = (int)qw, DstH = (int)qh,
                        GhostCount = GhostCount,
                        SampleDimmer = SampleDimmer,
                        Aspect = aspect,
                        HaloRadius = HaloRadius,
                        HaloThickness = HaloThickness,
                        ChromaticAberration = ChromaticAberration,
                        RegularMul = RegularMultiplier,
                        ReversedMul = ReversedMultiplier,
                        WarpedMul = WarpedMultiplier,
                        Vignette = Vignette,
                        StartingPosition = StartingPosition,
                        GhostScale = GhostScale,
                        SpectralStrength = SpectralStrength,
                        WarpedScaleX = WarpedScale.X,
                        WarpedScaleY = WarpedScale.Y,
                        ColorR = FlareColor.X, ColorG = FlareColor.Y, ColorB = FlareColor.Z,
                        FeatureGain = 1.35f // threshold-buffer gain (HDRP 0.1 assumes bloom mips)
                    }, sizeof(GenPush), qw, qh);
            }

            // 3. Anamorphic streaks (additive when ghosts already wrote)
            if (wroteStreak)
            {
                if (wroteGhosts)
                {
                    var b = Barrier(_vkFlare[fIdx], AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
                    VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 1, &b);
                }

                WriteTwoBinding(rt, _streakSets[fIdx], _vkThresholdView[fIdx], _vkFlareView[fIdx], storageReadWrite: wroteGhosts);
                float orientRad = StreakOrientation * (MathF.PI / 180f);
                DispatchTwo(rt, cmd, _streakPipeline, _streakLayout, _streakSets[fIdx],
                    new StreakPush
                    {
                        DstW = (int)qw, DstH = (int)qh,
                        Samples = 32,
                        Additive = wroteGhosts ? 1 : 0,
                        Spacing = StreakLength / 32.0f,
                        OrientationRad = orientRad,
                        ChromaticAberration = ChromaticAberration * 1.25f,
                        StreakThreshold = StreakThreshold,
                        ColorR = StreakColor.X, ColorG = StreakColor.Y, ColorB = StreakColor.Z,
                        Intensity = StreakIntensity * 0.85f
                    }, sizeof(StreakPush), qw, qh);
            }

            // 4. Iris / diffraction spikes
            if (wroteIris)
            {
                {
                    var b = Barrier(_vkFlare[fIdx], AccessFlags.ShaderWriteBit | AccessFlags.ShaderReadBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
                    VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 1, &b);
                }

                // If nothing wrote yet, clear isn't available — gen with zeros via streak-less path: force a zero write by skipping
                if (!wroteGhosts && !wroteStreak)
                {
                    // First write zeros by running streak with intensity 0 is wasteful; use gen with all muls 0
                    WriteTwoBinding(rt, _genSets[fIdx], _vkThresholdView[fIdx], _vkFlareView[fIdx]);
                    DispatchTwo(rt, cmd, _genPipeline, _genLayout, _genSets[fIdx],
                        new GenPush { DstW = (int)qw, DstH = (int)qh, Aspect = aspect, ColorR = 0, ColorG = 0, ColorB = 0 },
                        sizeof(GenPush), qw, qh);
                    var b2 = Barrier(_vkFlare[fIdx], AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
                    VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 1, &b2);
                }

                WriteTwoBinding(rt, _irisSets[fIdx], _vkThresholdView[fIdx], _vkFlareView[fIdx], storageReadWrite: true);
                // Mask path: IrisColor * IrisIntensity acts as mask strength (0-1).
                var irisTint = IrisColor * Math.Clamp(IrisIntensity, 0f, 1f);
                DispatchTwo(rt, cmd, _irisPipeline, _irisLayout, _irisSets[fIdx],
                    new IrisPush
                    {
                        DstW = (int)qw, DstH = (int)qh,
                        Samples = 32,
                        IrisType = (int)IrisType,
                        Spacing = IrisStreakLength / 32.0f,
                        Aspect = aspect,
                        FanSpread = IrisFanSpread,
                        Phase = phase,
                        ColorR = irisTint.X, ColorG = irisTint.Y, ColorB = irisTint.Z,
                        CenterX = 0.5f, CenterY = 0.5f
                    }, sizeof(IrisPush), qw, qh);
            }

            // Flare readable for blur H
            {
                var barriers = stackalloc ImageMemoryBarrier[2];
                barriers[0] = Barrier(_vkFlare[fIdx], AccessFlags.ShaderWriteBit | AccessFlags.ShaderReadBit, AccessFlags.ShaderReadBit);
                barriers[1] = Barrier(_vkBlur[fIdx], AccessFlags.ShaderWriteBit | AccessFlags.ShaderReadBit, AccessFlags.ShaderWriteBit);
                VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 2, barriers);
            }

            // 5a. Blur H — light blur (ghosts stay readable; avoid sunburst mush)
            float blurRadius = 0.65f;
            WriteTwoBinding(rt, _blurHSets[fIdx], _vkFlareView[fIdx], _vkBlurView[fIdx]);
            DispatchTwo(rt, cmd, _blurPipeline, _blurLayout, _blurHSets[fIdx],
                new BlurPush
                {
                    DstW = (int)qw, DstH = (int)qh,
                    TexelX = qTexelX * blurRadius, TexelY = qTexelY * blurRadius,
                    Horizontal = 1
                }, sizeof(BlurPush), qw, qh);

            // 5b. Blur V
            {
                var barriers = stackalloc ImageMemoryBarrier[2];
                barriers[0] = Barrier(_vkBlur[fIdx], AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit);
                barriers[1] = Barrier(_vkFlare[fIdx], AccessFlags.ShaderReadBit, AccessFlags.ShaderWriteBit);
                VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 2, barriers);
            }

            WriteTwoBinding(rt, _blurVSets[fIdx], _vkBlurView[fIdx], _vkFlareView[fIdx]);
            DispatchTwo(rt, cmd, _blurPipeline, _blurLayout, _blurVSets[fIdx],
                new BlurPush
                {
                    DstW = (int)qw, DstH = (int)qh,
                    TexelX = qTexelX * blurRadius, TexelY = qTexelY * blurRadius,
                    Horizontal = 0
                }, sizeof(BlurPush), qw, qh);

            // 6. Composite + dirt + starburst
            {
                var barriers = stackalloc ImageMemoryBarrier[2];
                barriers[0] = Barrier(_vkFlare[fIdx], AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit);
                barriers[1] = Barrier(dstImage, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit, AccessFlags.ShaderWriteBit);
                VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 2, barriers);
            }

            WriteComposite(rt, _compositeSets[fIdx], sourceView, _vkFlareView[fIdx], dstView);
            DispatchTwo(rt, cmd, _compositePipeline, _compositeLayout, _compositeSets[fIdx],
                new CompositePush
                {
                    DstW = width, DstH = height,
                    Intensity = Intensity,
                    DirtIntensity = DirtIntensity,
                    StarburstIntensity = StarburstIntensity,
                    StarburstPhase = phase,
                    Aspect = (float)width / Math.Max(height, 1)
                }, sizeof(CompositePush), (uint)width, (uint)height);
        }

        private unsafe bool EnsureQuarterImages(VulkanRTManager rt, CommandBuffer cmd, int width, int height, int fIdx, int otherIdx)
        {
            bool need = _vkWidth != width || _vkHeight != height
                || _vkThreshold[0].Handle == 0 || _vkThreshold[1].Handle == 0
                || _vkFlare[0].Handle == 0 || _vkFlare[1].Handle == 0
                || _vkBlur[0].Handle == 0 || _vkBlur[1].Handle == 0;

            if (!need)
                return _vkThreshold[fIdx].Handle != 0 && _vkFlare[fIdx].Handle != 0 && _vkBlur[fIdx].Handle != 0;

            bool hadOld = _vkThreshold[0].Handle != 0 || _vkThreshold[1].Handle != 0;
            if (hadOld)
            {
                try { rt.WaitForPostProcessGpuComplete(otherIdx); }
                catch { }
            }

            _vkWidth = width;
            _vkHeight = height;
            uint qw = (uint)Math.Max(1, width / 4);
            uint qh = (uint)Math.Max(1, height / 4);
            var usage = ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit;

            for (int i = 0; i < 2; i++)
            {
                DestroyQuarterSlot(rt, i);

                (_vkThreshold[i], _vkThresholdMem[i], _) = rt.CreatePublicInternalImage(qw, qh, Format.R16G16B16A16Sfloat, usage);
                _vkThresholdView[i] = rt.CreatePublicView(_vkThreshold[i], Format.R16G16B16A16Sfloat);
                (_vkFlare[i], _vkFlareMem[i], _) = rt.CreatePublicInternalImage(qw, qh, Format.R16G16B16A16Sfloat, usage);
                _vkFlareView[i] = rt.CreatePublicView(_vkFlare[i], Format.R16G16B16A16Sfloat);
                (_vkBlur[i], _vkBlurMem[i], _) = rt.CreatePublicInternalImage(qw, qh, Format.R16G16B16A16Sfloat, usage);
                _vkBlurView[i] = rt.CreatePublicView(_vkBlur[i], Format.R16G16B16A16Sfloat);

                if (_vkThreshold[i].Handle == 0 || _vkFlare[i].Handle == 0 || _vkBlur[i].Handle == 0
                    || _vkThresholdView[i].Handle == 0 || _vkFlareView[i].Handle == 0 || _vkBlurView[i].Handle == 0)
                {
                    return false;
                }

                rt.TransitionPublicImageLayout(cmd, _vkThreshold[i], Format.R16G16B16A16Sfloat, ImageLayout.Undefined, ImageLayout.General);
                rt.TransitionPublicImageLayout(cmd, _vkFlare[i], Format.R16G16B16A16Sfloat, ImageLayout.Undefined, ImageLayout.General);
                rt.TransitionPublicImageLayout(cmd, _vkBlur[i], Format.R16G16B16A16Sfloat, ImageLayout.Undefined, ImageLayout.General);
            }

            return true;
        }

        private void DestroyQuarterSlot(VulkanRTManager rt, int i)
        {
            if (_vkThreshold[i].Handle != 0)
            {
                rt.DestroyPublicImage(_vkThreshold[i], _vkThresholdMem[i], _vkThresholdView[i]);
                _vkThreshold[i] = default; _vkThresholdMem[i] = default; _vkThresholdView[i] = default;
            }
            if (_vkFlare[i].Handle != 0)
            {
                rt.DestroyPublicImage(_vkFlare[i], _vkFlareMem[i], _vkFlareView[i]);
                _vkFlare[i] = default; _vkFlareMem[i] = default; _vkFlareView[i] = default;
            }
            if (_vkBlur[i].Handle != 0)
            {
                rt.DestroyPublicImage(_vkBlur[i], _vkBlurMem[i], _vkBlurView[i]);
                _vkBlur[i] = default; _vkBlurMem[i] = default; _vkBlurView[i] = default;
            }
        }

        private unsafe void WriteTwoBinding(VulkanRTManager rt, DescriptorSet set, ImageView srcView, ImageView dstView, bool storageReadWrite = false)
        {
            var sampler = _sampler;
            var srcInfo = new DescriptorImageInfo { Sampler = sampler, ImageView = srcView, ImageLayout = ImageLayout.General };
            var dstInfo = new DescriptorImageInfo { ImageView = dstView, ImageLayout = ImageLayout.General };
            var writes = stackalloc WriteDescriptorSet[2];
            writes[0] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &srcInfo
            };
            writes[1] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = 1,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageImage,
                PImageInfo = &dstInfo
            };
            rt.Context.Vk.UpdateDescriptorSets(rt.Context.Device, 2, writes, 0, null);
            _ = storageReadWrite; // same storage binding; shader does imageLoad/Store
        }

        private unsafe void WriteComposite(VulkanRTManager rt, DescriptorSet set, ImageView sceneView, ImageView flareView, ImageView dstView)
        {
            var sampler = _sampler;
            var sceneInfo = new DescriptorImageInfo { Sampler = sampler, ImageView = sceneView, ImageLayout = ImageLayout.General };
            var flareInfo = new DescriptorImageInfo { Sampler = sampler, ImageView = flareView, ImageLayout = ImageLayout.General };
            var dstInfo = new DescriptorImageInfo { ImageView = dstView, ImageLayout = ImageLayout.General };
            var writes = stackalloc WriteDescriptorSet[3];
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &sceneInfo };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &flareInfo };
            writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &dstInfo };
            rt.Context.Vk.UpdateDescriptorSets(rt.Context.Device, 3, writes, 0, null);
        }

        private unsafe void DispatchTwo<T>(VulkanRTManager rt, CommandBuffer cmd, Pipeline pipeline, PipelineLayout layout, DescriptorSet set, T push, int pushSize, uint w, uint h) where T : unmanaged
        {
            rt.Context.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, pipeline);
            var ds = set;
            rt.Context.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, layout, 0, 1, &ds, 0, null);
            rt.Context.Vk.CmdPushConstants(cmd, layout, ShaderStageFlags.ComputeBit, 0, (uint)pushSize, &push);
            rt.Context.Vk.CmdDispatch(cmd, (w + 7) / 8, (h + 7) / 8, 1);
        }

        private static ImageMemoryBarrier Barrier(Image image, AccessFlags src, AccessFlags dst) =>
            new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.General,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Image = image,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                SrcAccessMask = src,
                DstAccessMask = dst,
            };

        private static unsafe void CopyThrough(VulkanRTManager rt, CommandBuffer cmd, Image sourceImage, Image dstImage, int width, int height)
        {
            if (sourceImage.Handle == 0 || dstImage.Handle == 0 || width <= 0 || height <= 0)
                return;
            if (sourceImage.Handle == dstImage.Handle)
                return;

            var barriers = stackalloc ImageMemoryBarrier[2];
            barriers[0] = Barrier(sourceImage, AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentWriteBit, AccessFlags.TransferReadBit);
            barriers[1] = Barrier(dstImage, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit, AccessFlags.TransferWriteBit);
            VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 2, barriers);

            var subresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1);
            var region = new ImageCopy
            {
                SrcSubresource = subresource,
                DstSubresource = subresource,
                Extent = new Extent3D((uint)width, (uint)height, 1)
            };
            rt.Context.Vk.CmdCopyImage(cmd, sourceImage, ImageLayout.General, dstImage, ImageLayout.General, 1, &region);

            var restore = Barrier(dstImage, AccessFlags.TransferWriteBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
            VulkanSync.SubmitBarriers(rt.Context.Vk, cmd, 0, 0, null, 0, null, 1, &restore);
        }

        private unsafe bool EnsureVulkanPipelines(VulkanRTManager rt, int otherFrameIdx)
        {
            try
            {
                CompileIfNeeded("pp_lensflare_threshold.comp");
                CompileIfNeeded("pp_lensflare_gen.comp");
                CompileIfNeeded("pp_lensflare_streak.comp");
                CompileIfNeeded("pp_lensflare_starburst.comp");
                CompileIfNeeded("pp_lensflare_blur.comp");
                CompileIfNeeded("pp_lensflare_composite.comp");
            }
            catch { }

            long th = SpvTicks("pp_lensflare_threshold.comp.spv");
            long ge = SpvTicks("pp_lensflare_gen.comp.spv");
            long st = SpvTicks("pp_lensflare_streak.comp.spv");
            long ir = SpvTicks("pp_lensflare_starburst.comp.spv");
            long bl = SpvTicks("pp_lensflare_blur.comp.spv");
            long co = SpvTicks("pp_lensflare_composite.comp.spv");

            bool needInit = _thresholdPipeline.Handle == 0 || _genPipeline.Handle == 0 || _streakPipeline.Handle == 0
                || _irisPipeline.Handle == 0 || _blurPipeline.Handle == 0 || _compositePipeline.Handle == 0
                || th != _loadedThresholdTicks || ge != _loadedGenTicks || st != _loadedStreakTicks
                || ir != _loadedIrisTicks || bl != _loadedBlurTicks || co != _loadedCompositeTicks;

            if (!needInit)
                return _thresholdPipeline.Handle != 0;

            bool hadPipelines = _thresholdPipeline.Handle != 0;
            if (hadPipelines)
            {
                try { rt.WaitForPostProcessGpuComplete(otherFrameIdx); }
                catch { }
            }

            DestroyVulkanPipelines(rt);
            try
            {
                InitVulkanPipelines(rt);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[LensFlare] Pipeline init failed: {ex.Message}");
                DestroyVulkanPipelines(rt);
                return false;
            }

            _loadedThresholdTicks = th;
            _loadedGenTicks = ge;
            _loadedStreakTicks = st;
            _loadedIrisTicks = ir;
            _loadedBlurTicks = bl;
            _loadedCompositeTicks = co;
            return _thresholdPipeline.Handle != 0;
        }

        private static void CompileIfNeeded(string compName)
        {
            string src = Path.Combine(VulkanShaderCompiler.SHADER_DIR, compName);
            string spv = src + ".spv";
            if (File.Exists(src) && (!File.Exists(spv) || File.GetLastWriteTimeUtc(src) > File.GetLastWriteTimeUtc(spv)))
                VulkanShaderCompiler.CompileShader(src, spv, out _);
        }

        private static long SpvTicks(string fileName)
        {
            try
            {
                string? path = FindSpvPath(fileName);
                if (path != null && File.Exists(path))
                    return File.GetLastWriteTimeUtc(path).Ticks;
            }
            catch { }
            return 0;
        }

        private static string? FindSpvPath(string fileName)
        {
            try
            {
                string dev = Path.Combine(VulkanShaderCompiler.SHADER_DIR, fileName);
                if (File.Exists(dev)) return dev;
                string local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ShadersVK", fileName);
                if (File.Exists(local)) return local;
            }
            catch { }
            return null;
        }

        private unsafe void InitVulkanPipelines(VulkanRTManager rt)
        {
            var samplerInfo = new SamplerCreateInfo
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = Filter.Linear,
                MinFilter = Filter.Linear,
                AddressModeU = SamplerAddressMode.ClampToEdge,
                AddressModeV = SamplerAddressMode.ClampToEdge,
                AddressModeW = SamplerAddressMode.ClampToEdge,
                MipmapMode = SamplerMipmapMode.Linear,
                MaxLod = 0f
            };
            rt.Context.Vk.CreateSampler(rt.Context.Device, &samplerInfo, null, out _sampler);

            // Shared 2-binding layout: sampled src + storage dst
            {
                var bindings = new DescriptorSetLayoutBinding[]
                {
                    new() { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                    new() { Binding = 1, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit }
                };
                fixed (DescriptorSetLayoutBinding* p = bindings)
                {
                    var info = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 2, PBindings = p };
                    rt.Context.Vk.CreateDescriptorSetLayout(rt.Context.Device, &info, null, out _twoBindingDsLayout);
                }
            }

            CreatePipe(rt, "pp_lensflare_threshold.comp.spv", (uint)sizeof(ThresholdPush), _twoBindingDsLayout, out _thresholdLayout, out _thresholdPipeline, _thresholdSets);
            CreatePipe(rt, "pp_lensflare_gen.comp.spv", (uint)sizeof(GenPush), _twoBindingDsLayout, out _genLayout, out _genPipeline, _genSets);
            CreatePipe(rt, "pp_lensflare_streak.comp.spv", (uint)sizeof(StreakPush), _twoBindingDsLayout, out _streakLayout, out _streakPipeline, _streakSets);
            CreatePipe(rt, "pp_lensflare_starburst.comp.spv", (uint)sizeof(IrisPush), _twoBindingDsLayout, out _irisLayout, out _irisPipeline, _irisSets);
            CreatePipe(rt, "pp_lensflare_blur.comp.spv", (uint)sizeof(BlurPush), _twoBindingDsLayout, out _blurLayout, out _blurPipeline, null);
            _blurHSets[0] = rt.AllocatePublicSet(_twoBindingDsLayout);
            _blurHSets[1] = rt.AllocatePublicSet(_twoBindingDsLayout);
            _blurVSets[0] = rt.AllocatePublicSet(_twoBindingDsLayout);
            _blurVSets[1] = rt.AllocatePublicSet(_twoBindingDsLayout);

            // Composite: 2 sampled + 1 storage
            {
                var bindings = new DescriptorSetLayoutBinding[]
                {
                    new() { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                    new() { Binding = 1, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit },
                    new() { Binding = 2, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit }
                };
                fixed (DescriptorSetLayoutBinding* p = bindings)
                {
                    var info = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 3, PBindings = p };
                    rt.Context.Vk.CreateDescriptorSetLayout(rt.Context.Device, &info, null, out _compositeDsLayout);
                }
                CreatePipe(rt, "pp_lensflare_composite.comp.spv", (uint)sizeof(CompositePush), _compositeDsLayout, out _compositeLayout, out _compositePipeline, _compositeSets);
            }
        }

        private unsafe void CreatePipe(VulkanRTManager rt, string spvName, uint pushSize, DescriptorSetLayout dsLayout, out PipelineLayout pipeLayout, out Pipeline pipeline, DescriptorSet[]? sets)
        {
            var ds = dsLayout;
            var push = new PushConstantRange { StageFlags = ShaderStageFlags.ComputeBit, Offset = 0, Size = pushSize };
            var layoutInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = &ds,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &push
            };
            rt.Context.Vk.CreatePipelineLayout(rt.Context.Device, &layoutInfo, null, out pipeLayout);

            var code = VulkanShaderCompiler.LoadShaderBytes(spvName);
            var module = rt.CreatePublicShaderModule(code);
            var stage = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.ComputeBit,
                Module = module,
                PName = (byte*)Silk.NET.Core.Native.SilkMarshal.StringToPtr("main")
            };
            var info = new ComputePipelineCreateInfo
            {
                SType = StructureType.ComputePipelineCreateInfo,
                Stage = stage,
                Layout = pipeLayout
            };
            rt.Context.Vk.CreateComputePipelines(rt.Context.Device, default, 1, &info, null, out pipeline);
            rt.Context.Vk.DestroyShaderModule(rt.Context.Device, module, null);
            Silk.NET.Core.Native.SilkMarshal.Free((IntPtr)stage.PName);

            if (sets != null)
            {
                sets[0] = rt.AllocatePublicSet(dsLayout);
                sets[1] = rt.AllocatePublicSet(dsLayout);
            }
        }

        private unsafe void DestroyVulkanPipelines(VulkanRTManager rt)
        {
            var vk = rt.Context.Vk;
            var device = rt.Context.Device;

            void KillPipe(ref Pipeline p)
            {
                if (p.Handle != 0) { vk.DestroyPipeline(device, p, null); p = default; }
            }
            void KillLayout(ref PipelineLayout l)
            {
                if (l.Handle != 0) { vk.DestroyPipelineLayout(device, l, null); l = default; }
            }
            void KillDs(ref DescriptorSetLayout d)
            {
                if (d.Handle != 0) { vk.DestroyDescriptorSetLayout(device, d, null); d = default; }
            }

            KillPipe(ref _thresholdPipeline);
            KillPipe(ref _genPipeline);
            KillPipe(ref _streakPipeline);
            KillPipe(ref _irisPipeline);
            KillPipe(ref _blurPipeline);
            KillPipe(ref _compositePipeline);
            KillLayout(ref _thresholdLayout);
            KillLayout(ref _genLayout);
            KillLayout(ref _streakLayout);
            KillLayout(ref _irisLayout);
            KillLayout(ref _blurLayout);
            KillLayout(ref _compositeLayout);
            KillDs(ref _twoBindingDsLayout);
            KillDs(ref _compositeDsLayout);

            if (_sampler.Handle != 0) { vk.DestroySampler(device, _sampler, null); _sampler = default; }

            Array.Clear(_thresholdSets);
            Array.Clear(_genSets);
            Array.Clear(_streakSets);
            Array.Clear(_irisSets);
            Array.Clear(_blurHSets);
            Array.Clear(_blurVSets);
            Array.Clear(_compositeSets);
        }

        public override unsafe void Dispose()
        {
            base.Dispose();
            _thresholdShader?.Dispose();
            _genShader?.Dispose();
            _blurShader?.Dispose();
            _streakShader?.Dispose();
            _irisShader?.Dispose();
            _compositeShader?.Dispose();
            _thresholdTarget?.Dispose();
            _flareTarget?.Dispose();
            _blurTarget?.Dispose();

            if (VulkanRTManager.Current != null)
            {
                var rt = VulkanRTManager.Current;
                try
                {
                    rt.WaitForPostProcessGpuComplete(0);
                    rt.WaitForPostProcessGpuComplete(1);
                }
                catch { }

                DestroyQuarterSlot(rt, 0);
                DestroyQuarterSlot(rt, 1);
                DestroyVulkanPipelines(rt);
            }
        }
    }
}
