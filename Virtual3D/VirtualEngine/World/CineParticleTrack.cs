using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text.Json.Serialization;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw.Particles;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>Begin/Stop trigger keyframe for <see cref="CineParticleTrack"/>.</summary>
    public class CineParticleTriggerKeyframe : CineKeyframe<string>
    {
        public CineParticleTriggerKeyframe()
        {
            Value = "Begin";
        }

        public CineParticleTriggerKeyframe(float time, string trigger, EasingType easing = EasingType.Step)
            : base(time, trigger ?? "Begin", easing)
        {
        }

        [JsonIgnore]
        [Browsable(false)]
        public CineParticleTrack? OwnerTrack { get; set; }

        [ShowInEditor]
        [Category("Particle FX")]
        [Description("Begin = start/restart FX. Stop = stop FX.")]
        public string Trigger
        {
            get => Value ?? "Begin";
            set => Value = string.IsNullOrWhiteSpace(value) ? "Begin" : value;
        }

        [ShowInEditor]
        [Category("Particle FX")]
        [JsonIgnore]
        [Description("When enabled, stop this FX when the cinematic ends.")]
        public bool StopAtEndOfCine
        {
            get => OwnerTrack?.StopAtEndOfCine ?? true;
            set
            {
                if (OwnerTrack != null)
                    OwnerTrack.StopAtEndOfCine = value;
            }
        }
    }

    /// <summary>One-shot Begin/Stop sub-track (edge-fired like <see cref="CineEventTrack"/>).</summary>
    public class CineParticleTriggerTrack : CineEventTrack
    {
        [JsonIgnore]
        [Browsable(false)]
        public CineParticleTrack? OwnerParticleTrack { get; set; }

        public CineParticleTriggerTrack()
        {
            Name = "Triggers";
        }

        public override CineKeyframe<string> CreateKeyframe(float time, string value, EasingType easing = EasingType.Linear)
        {
            var kf = new CineParticleTriggerKeyframe(time, value, EasingType.Step)
            {
                OwnerTrack = OwnerParticleTrack
            };
            return kf;
        }
    }

    /// <summary>
    /// Full emitter parameter snapshot for one cinematic keyframe.
    /// Afterburner fields are filled when the source is an <see cref="AfterburnerParticleEmitter"/>.
    /// </summary>
    public struct CineParticleParamPose
    {
        // Shared
        public float SpawnRate { get; set; }
        public float Size { get; set; }
        public float Lifetime { get; set; }
        public float Intensity { get; set; }

        // Afterburner
        public bool IsAfterburner { get; set; }
        public float NozzleSize { get; set; }
        public float EndRadius { get; set; }
        public float Length { get; set; }
        public float Opacity { get; set; }
        public float EmissiveStrength { get; set; }
        public float SoftDepthFade { get; set; }
        public float DiamondCount { get; set; }
        public float DiamondSpacing { get; set; }
        public float DiamondBrightness { get; set; }
        public float FlickerSpeed { get; set; }
        public float RibbonWidth { get; set; }
        public float RibbonNodeSpacing { get; set; }
        public float RibbonLifetime { get; set; }

        public static CineParticleParamPose FromEmitter(GpuParticleEmitter e)
        {
            var pose = new CineParticleParamPose
            {
                SpawnRate = e.SpawnRate,
                Size = ReadSize(e),
                Lifetime = ReadLifetime(e),
                Intensity = 1f
            };

            if (e is AfterburnerParticleEmitter ab)
            {
                pose.IsAfterburner = true;
                pose.NozzleSize = ab.NozzleSize;
                pose.EndRadius = ab.EndRadius;
                pose.Length = ab.Length;
                pose.Opacity = ab.Opacity;
                pose.EmissiveStrength = ab.EmissiveStrength;
                pose.SoftDepthFade = ab.SoftDepthFade;
                pose.DiamondCount = ab.DiamondCount;
                pose.DiamondSpacing = ab.DiamondSpacing;
                pose.DiamondBrightness = ab.DiamondBrightness;
                pose.FlickerSpeed = ab.FlickerSpeed;
                pose.RibbonWidth = ab.RibbonWidth;
                pose.RibbonNodeSpacing = ab.RibbonNodeSpacing;
                pose.RibbonLifetime = ab.RibbonLifetime > 0.01f ? ab.RibbonLifetime : ab.Lifetime;
                pose.Intensity = Math.Max(0.01f, ab.Opacity);
                pose.Size = ab.NozzleSize;
                pose.Lifetime = pose.RibbonLifetime;
            }

            return pose;
        }

        public void ApplyTo(GpuParticleEmitter e)
        {
            if (e is AfterburnerParticleEmitter ab)
            {
                // Absolute values from the pose (do not scale plume as a side-effect of nozzle).
                ab.StartRadius = Math.Max(0.01f, IsAfterburner ? NozzleSize : Size);
                if (IsAfterburner)
                {
                    ab.EndRadius = Math.Max(0.01f, EndRadius);
                    ab.Length = Math.Max(0f, Length);
                    ab.Opacity = Math.Clamp(Opacity, 0f, 2f);
                    ab.EmissiveStrength = Math.Max(0f, EmissiveStrength);
                    ab.SoftDepthFade = Math.Max(0f, SoftDepthFade);
                    ab.DiamondCount = Math.Clamp(DiamondCount, 0f, 16f);
                    ab.DiamondSpacing = Math.Clamp(DiamondSpacing, 0.02f, 0.25f);
                    ab.DiamondBrightness = Math.Max(0f, DiamondBrightness);
                    ab.FlickerSpeed = Math.Max(0f, FlickerSpeed);
                    ab.RibbonWidth = Math.Max(0.002f, RibbonWidth);
                    ab.RibbonNodeSpacing = Math.Clamp(RibbonNodeSpacing, 0.01f, 0.5f);
                    ab.RibbonLifetime = Math.Max(0.08f, RibbonLifetime > 0.01f ? RibbonLifetime : Lifetime);
                }
                else
                {
                    ab.Opacity = Math.Clamp(Intensity, 0f, 2f);
                    ab.RibbonLifetime = Math.Max(0.08f, Lifetime);
                }
                ab.IsActive = true;
                return;
            }

            if (e is StreakParticleEmitter streak && streak.TipDriven)
            {
                streak.RibbonWidth = Math.Max(0.001f, Size);
                streak.Size = streak.RibbonWidth;
                streak.Lifetime = Math.Max(0.01f, Lifetime);
                streak.IsActive = true;
                return;
            }

            e.SpawnRate = Math.Max(0f, SpawnRate);
            e.Size = Math.Max(0.001f, Size);
            e.Lifetime = Math.Max(0.01f, Lifetime);
            if (e is QuadParticleEmitter quad)
                quad.StartSize = e.Size;
            if (e.SpawnMode == ParticleSpawnMode3D.Constant)
                e.IsActive = true;
        }

        public static CineParticleParamPose Lerp(CineParticleParamPose a, CineParticleParamPose b, float t, EasingType easing)
        {
            float e = Easing.Evaluate(easing, t);
            if (e <= 0f) return a;
            if (e >= 1f) return b;

            static float L(float x, float y, float u) => x + (y - x) * u;

            bool ab = e >= 1f ? b.IsAfterburner : a.IsAfterburner;
            return new CineParticleParamPose
            {
                SpawnRate = L(a.SpawnRate, b.SpawnRate, e),
                Size = L(a.Size, b.Size, e),
                Lifetime = L(a.Lifetime, b.Lifetime, e),
                Intensity = L(a.Intensity, b.Intensity, e),
                IsAfterburner = ab,
                NozzleSize = L(a.NozzleSize, b.NozzleSize, e),
                EndRadius = L(a.EndRadius, b.EndRadius, e),
                Length = L(a.Length, b.Length, e),
                Opacity = L(a.Opacity, b.Opacity, e),
                EmissiveStrength = L(a.EmissiveStrength, b.EmissiveStrength, e),
                SoftDepthFade = L(a.SoftDepthFade, b.SoftDepthFade, e),
                DiamondCount = L(a.DiamondCount, b.DiamondCount, e),
                DiamondSpacing = L(a.DiamondSpacing, b.DiamondSpacing, e),
                DiamondBrightness = L(a.DiamondBrightness, b.DiamondBrightness, e),
                FlickerSpeed = L(a.FlickerSpeed, b.FlickerSpeed, e),
                RibbonWidth = L(a.RibbonWidth, b.RibbonWidth, e),
                RibbonNodeSpacing = L(a.RibbonNodeSpacing, b.RibbonNodeSpacing, e),
                RibbonLifetime = L(a.RibbonLifetime, b.RibbonLifetime, e)
            };
        }

        private static float ReadSize(GpuParticleEmitter e) => e switch
        {
            AfterburnerParticleEmitter ab => ab.StartRadius,
            StreakParticleEmitter ribbon => ribbon.RibbonWidth,
            _ => e.Size
        };

        private static float ReadLifetime(GpuParticleEmitter e) => e switch
        {
            AfterburnerParticleEmitter ab => ab.RibbonLifetime > 0.01f ? ab.RibbonLifetime : e.Lifetime,
            _ => e.Lifetime
        };
    }

    /// <summary>Inspector keyframe for <see cref="CineParticleParamTrack"/>.</summary>
    public class CineParticleParamKeyframe : CineKeyframe<CineParticleParamPose>
    {
        public CineParticleParamKeyframe() { }
        public CineParticleParamKeyframe(float time, CineParticleParamPose value, EasingType easing)
            : base(time, value, easing) { }

        [ShowInEditor, Category("Common")] public float SpawnRate
        {
            get => Value.SpawnRate;
            set { var v = Value; v.SpawnRate = value; Value = v; }
        }
        [ShowInEditor, Category("Common")] public float Size
        {
            get => Value.Size;
            set { var v = Value; v.Size = value; Value = v; }
        }
        [ShowInEditor, Category("Common")] public float Lifetime
        {
            get => Value.Lifetime;
            set { var v = Value; v.Lifetime = value; Value = v; }
        }
        [ShowInEditor, Category("Common")] public float Intensity
        {
            get => Value.Intensity;
            set
            {
                var v = Value;
                v.Intensity = value;
                if (v.IsAfterburner) v.Opacity = value;
                Value = v;
            }
        }

        [ShowInEditor, Category("Afterburner")] public float NozzleSize
        {
            get => Value.NozzleSize;
            set { var v = Value; v.NozzleSize = value; Value = v; }
        }
        [ShowInEditor, Category("Afterburner")] public float EndRadius
        {
            get => Value.EndRadius;
            set { var v = Value; v.EndRadius = value; Value = v; }
        }
        [ShowInEditor, Category("Afterburner")] public float Length
        {
            get => Value.Length;
            set { var v = Value; v.Length = value; Value = v; }
        }
        [ShowInEditor, Category("Afterburner")] public float Opacity
        {
            get => Value.Opacity;
            set
            {
                var v = Value;
                v.Opacity = value;
                if (v.IsAfterburner) v.Intensity = value;
                Value = v;
            }
        }
        [ShowInEditor, Category("Afterburner")] public float EmissiveStrength
        {
            get => Value.EmissiveStrength;
            set { var v = Value; v.EmissiveStrength = value; Value = v; }
        }
        [ShowInEditor, Category("Afterburner")] public float SoftDepthFade
        {
            get => Value.SoftDepthFade;
            set { var v = Value; v.SoftDepthFade = value; Value = v; }
        }
        [ShowInEditor, Category("Afterburner")] public float DiamondCount
        {
            get => Value.DiamondCount;
            set { var v = Value; v.DiamondCount = value; Value = v; }
        }
        [ShowInEditor, Category("Afterburner")] public float DiamondSpacing
        {
            get => Value.DiamondSpacing;
            set { var v = Value; v.DiamondSpacing = value; Value = v; }
        }
        [ShowInEditor, Category("Afterburner")] public float DiamondBrightness
        {
            get => Value.DiamondBrightness;
            set { var v = Value; v.DiamondBrightness = value; Value = v; }
        }
        [ShowInEditor, Category("Afterburner")] public float FlickerSpeed
        {
            get => Value.FlickerSpeed;
            set { var v = Value; v.FlickerSpeed = value; Value = v; }
        }
        [ShowInEditor, Category("Afterburner Ribbon")] public float RibbonWidth
        {
            get => Value.RibbonWidth;
            set { var v = Value; v.RibbonWidth = value; Value = v; }
        }
        [ShowInEditor, Category("Afterburner Ribbon")] public float RibbonNodeSpacing
        {
            get => Value.RibbonNodeSpacing;
            set { var v = Value; v.RibbonNodeSpacing = value; Value = v; }
        }
        [ShowInEditor, Category("Afterburner Ribbon")] public float RibbonLifetime
        {
            get => Value.RibbonLifetime;
            set { var v = Value; v.RibbonLifetime = value; Value = v; }
        }
    }

    /// <summary>One keyframe = full emitter param pose (billboard + afterburner), eased as a unit.</summary>
    public class CineParticleParamTrack : CineTrack<CineParticleParamPose>
    {
        public CineParticleParamTrack()
        {
            Name = "Params";
        }

        public override CineKeyframe<CineParticleParamPose> CreateKeyframe(
            float time, CineParticleParamPose value, EasingType easing = EasingType.Linear)
            => new CineParticleParamKeyframe(time, value, easing);

        public override CineParticleParamPose Evaluate(float time)
        {
            if (Keyframes.Count == 0) return default;
            if (Keyframes.Count == 1) return Keyframes[0].Value;

            var (prevIdx, nextIdx) = FindBracket(time);
            if (prevIdx == -1) return Keyframes[nextIdx].Value;
            if (nextIdx == -1) return Keyframes[prevIdx].Value;

            var prev = Keyframes[prevIdx];
            var next = Keyframes[nextIdx];
            float t = (time - prev.Time) / (next.Time - prev.Time);
            return CineParticleParamPose.Lerp(prev.Value, next.Value, t, prev.Easing);
        }

        public override void Apply(float time, object? context = null) { /* parent composite applies */ }
    }

    /// <summary>
    /// Composite cinematic track that drives a scene particle FX:
    /// a <see cref="ParticleFXNode"/> (all layers) or a <see cref="ParticleEffectInstance"/> (one layer).
    /// Begin/Stop triggers plus a unified param pose track (billboard + afterburner).
    /// Legacy Intensity/SpawnRate/Size/Lifetime float tracks still apply when present.
    /// </summary>
    public class CineParticleTrack : CineTrackBase, IJsonOnDeserialized
    {
        private GraphNode? _cachedTarget;
        private string? _cachedStableId;
        private string? _cachedName;
        private string? _cachedHostId;
        private int _cachedLayerIndex = int.MinValue;
        private bool _hasBaseline;
        private readonly List<EmitterBaseline> _baselines = new();
        private bool _fxBegunByTrack;
        private object? _lastContext;

        private struct EmitterBaseline
        {
            public GpuParticleEmitter Emitter;
            public float SpawnRate;
            public float Size;
            public float Lifetime;
            public float Opacity;
            public float Emissive;
            public float StartRadius;
            public float EndRadius;
            public float Length;
            public float SoftDepthFade;
            public float DiamondCount;
            public float DiamondSpacing;
            public float DiamondBrightness;
            public float FlickerSpeed;
            public float RibbonWidth;
            public float RibbonNodeSpacing;
            public float RibbonLifetime;
        }

        /// <summary>
        /// StableId of the hosting <see cref="ParticleFXNode"/> when the track targets a
        /// transient FX layer. Layers are recreated on scene load, so this + <see cref="LayerIndex"/>
        /// is the durable binding (not the layer's own StableId).
        /// </summary>
        [ShowInEditor]
        [Category("Particle FX")]
        [Description("StableId of the parent ParticleFXNode when targeting a specific FX layer.")]
        public string HostStableId { get; set; } = "";

        /// <summary>
        /// Index into <see cref="ParticleFXNode.Effects"/>. -1 = entire host (all layers)
        /// or a standalone ParticleEffectInstance.
        /// </summary>
        [ShowInEditor]
        [Category("Particle FX")]
        [Description("Layer index under the host ParticleFXNode (-1 = whole host / standalone).")]
        public int LayerIndex { get; set; } = -1;

        /// <summary>Preferred binding — unique across duplicate Names.</summary>
        [ShowInEditor]
        [Category("Particle FX")]
        [Description("StableId of the ParticleFXNode or ParticleEffectInstance (preferred when Names collide).")]
        public string NodeStableId { get; set; } = "";

        /// <summary>Fallback when StableId is empty or not found.</summary>
        [ShowInEditor]
        [Category("Particle FX")]
        [Description("Scene node Name used when StableId is empty or unresolved.")]
        public string NodeName { get; set; } = "";

        [ShowInEditor]
        [Category("Particle FX")]
        [Description("When enabled, stop the FX when the cinematic ends. When disabled, FX keeps playing.")]
        public bool StopAtEndOfCine { get; set; } = true;

        public CineParticleTriggerTrack TriggerTrack { get; set; } = new();
        /// <summary>Unified param pose (one diamond = all FX params including afterburner).</summary>
        public CineParticleParamTrack ParamTrack { get; set; } = new();
        /// <summary>Legacy float tracks — still applied when present and ParamTrack is empty.</summary>
        public CineFloatTrack IntensityTrack { get; set; } = new() { Name = "Intensity" };
        public CineFloatTrack SpawnRateTrack { get; set; } = new() { Name = "Spawn Rate" };
        public CineFloatTrack SizeTrack { get; set; } = new() { Name = "Size" };
        public CineFloatTrack LifetimeTrack { get; set; } = new() { Name = "Lifetime" };

        public CineParticleTrack()
        {
            Name = "Particle FX Track";
            TrackColor = new Vector4(1.0f, 0.55f, 0.15f, 1.0f);
            BindSubTracks();
        }

        public void OnDeserialized()
        {
            TriggerTrack ??= new CineParticleTriggerTrack();
            ParamTrack ??= new CineParticleParamTrack();
            IntensityTrack ??= new CineFloatTrack { Name = "Intensity" };
            SpawnRateTrack ??= new CineFloatTrack { Name = "Spawn Rate" };
            SizeTrack ??= new CineFloatTrack { Name = "Size" };
            LifetimeTrack ??= new CineFloatTrack { Name = "Lifetime" };

            for (int i = 0; i < TriggerTrack.Keyframes.Count; i++)
            {
                var kf = TriggerTrack.Keyframes[i];
                if (kf is CineParticleTriggerKeyframe)
                    continue;
                TriggerTrack.Keyframes[i] = new CineParticleTriggerKeyframe(kf.Time, kf.Value, kf.Easing)
                {
                    Name = kf.Name,
                    Category = kf.Category,
                    IsActive = kf.IsActive
                };
            }

            for (int i = 0; i < ParamTrack.Keyframes.Count; i++)
            {
                var kf = ParamTrack.Keyframes[i];
                if (kf is CineParticleParamKeyframe)
                    continue;
                ParamTrack.Keyframes[i] = new CineParticleParamKeyframe(kf.Time, kf.Value, kf.Easing)
                {
                    Name = kf.Name,
                    Category = kf.Category,
                    IsActive = kf.IsActive
                };
            }

            TriggerTrack.OnDeserialized();
            ParamTrack.OnDeserialized();
            IntensityTrack.OnDeserialized();
            SpawnRateTrack.OnDeserialized();
            SizeTrack.OnDeserialized();
            LifetimeTrack.OnDeserialized();
            BindSubTracks();
        }

        private void BindSubTracks()
        {
            TriggerTrack.OwnerParticleTrack = this;
            TriggerTrack.OnApply = TriggerTrackFire;

            foreach (var kf in TriggerTrack.Keyframes)
            {
                if (kf is CineParticleTriggerKeyframe pk)
                    pk.OwnerTrack = this;
            }

            if (string.IsNullOrWhiteSpace(ParamTrack.Name)) ParamTrack.Name = "Params";
            if (string.IsNullOrWhiteSpace(IntensityTrack.Name)) IntensityTrack.Name = "Intensity";
            if (string.IsNullOrWhiteSpace(SpawnRateTrack.Name)) SpawnRateTrack.Name = "Spawn Rate";
            if (string.IsNullOrWhiteSpace(SizeTrack.Name)) SizeTrack.Name = "Size";
            if (string.IsNullOrWhiteSpace(LifetimeTrack.Name)) LifetimeTrack.Name = "Lifetime";
        }

        private void TriggerTrackFire(string trigger)
        {
            bool offlineExport = GameManager.ActiveCinematicContext is CinePlaybackContext { OfflineExport: true };
            if (GameCine.SuppressOneShotEvents && !offlineExport)
                return;
            if (!GameCine.IsAnyPlaying && !offlineExport)
                return;
            HandleTrigger(trigger);
        }

        public override int KeyframeCount =>
            TriggerTrack.KeyframeCount +
            ParamTrack.KeyframeCount +
            IntensityTrack.KeyframeCount +
            SpawnRateTrack.KeyframeCount +
            SizeTrack.KeyframeCount +
            LifetimeTrack.KeyframeCount;

        public override float GetLastKeyframeTime()
        {
            float max = 0f;
            max = Math.Max(max, TriggerTrack.GetLastKeyframeTime());
            max = Math.Max(max, ParamTrack.GetLastKeyframeTime());
            max = Math.Max(max, IntensityTrack.GetLastKeyframeTime());
            max = Math.Max(max, SpawnRateTrack.GetLastKeyframeTime());
            max = Math.Max(max, SizeTrack.GetLastKeyframeTime());
            max = Math.Max(max, LifetimeTrack.GetLastKeyframeTime());
            return max;
        }

        public override float Duration => GetLastKeyframeTime();

        private List<float> GetUniqueTimes()
        {
            var times = new HashSet<float>();
            foreach (var kf in TriggerTrack.Keyframes) times.Add(kf.Time);
            foreach (var kf in ParamTrack.Keyframes) times.Add(kf.Time);
            foreach (var kf in IntensityTrack.Keyframes) times.Add(kf.Time);
            foreach (var kf in SpawnRateTrack.Keyframes) times.Add(kf.Time);
            foreach (var kf in SizeTrack.Keyframes) times.Add(kf.Time);
            foreach (var kf in LifetimeTrack.Keyframes) times.Add(kf.Time);
            var sorted = new List<float>(times);
            sorted.Sort();
            return sorted;
        }

        public override float GetKeyframeTime(int index)
        {
            var times = GetUniqueTimes();
            if (index >= 0 && index < times.Count) return times[index];
            return 0f;
        }

        public override int FindKeyframeIndexAt(float time, float tolerance)
        {
            var times = GetUniqueTimes();
            for (int i = 0; i < times.Count; i++)
            {
                if (Math.Abs(times[i] - time) <= tolerance) return i;
            }
            return -1;
        }

        public override void SetKeyframeTime(int index, float newTime)
        {
            float oldTime = GetKeyframeTime(index);

            void UpdateTrack<T>(CineTrack<T> track)
            {
                for (int i = 0; i < track.Keyframes.Count; i++)
                {
                    if (Math.Abs(track.Keyframes[i].Time - oldTime) < 0.001f)
                        track.SetKeyframeTime(i, newTime);
                }
            }

            UpdateTrack(TriggerTrack);
            UpdateTrack(ParamTrack);
            UpdateTrack(IntensityTrack);
            UpdateTrack(SpawnRateTrack);
            UpdateTrack(SizeTrack);
            UpdateTrack(LifetimeTrack);
        }

        public override void RemoveKeyframe(int index)
        {
            float time = GetKeyframeTime(index);

            void RemoveFromTrack<T>(CineTrack<T> track)
            {
                for (int i = track.Keyframes.Count - 1; i >= 0; i--)
                {
                    if (Math.Abs(track.Keyframes[i].Time - time) < 0.001f)
                        track.RemoveKeyframe(i);
                }
            }

            RemoveFromTrack(TriggerTrack);
            RemoveFromTrack(ParamTrack);
            RemoveFromTrack(IntensityTrack);
            RemoveFromTrack(SpawnRateTrack);
            RemoveFromTrack(SizeTrack);
            RemoveFromTrack(LifetimeTrack);
        }

        public override void ClearKeyframes()
        {
            TriggerTrack.ClearKeyframes();
            ParamTrack.ClearKeyframes();
            IntensityTrack.ClearKeyframes();
            SpawnRateTrack.ClearKeyframes();
            SizeTrack.ClearKeyframes();
            LifetimeTrack.ClearKeyframes();
        }

        public override void VisitKeyframes(Action<CineTrackBase, object, float> visitor)
        {
            BindSubTracks();
            foreach (var kf in TriggerTrack.Keyframes)
                visitor(TriggerTrack, kf, kf.Time);
            foreach (var kf in ParamTrack.Keyframes)
                visitor(ParamTrack, kf, kf.Time);
            foreach (var kf in IntensityTrack.Keyframes)
                visitor(IntensityTrack, kf, kf.Time);
            foreach (var kf in SpawnRateTrack.Keyframes)
                visitor(SpawnRateTrack, kf, kf.Time);
            foreach (var kf in SizeTrack.Keyframes)
                visitor(SizeTrack, kf, kf.Time);
            foreach (var kf in LifetimeTrack.Keyframes)
                visitor(LifetimeTrack, kf, kf.Time);
        }

        public override void SortKeyframes()
        {
            TriggerTrack.SortKeyframes();
            ParamTrack.SortKeyframes();
            IntensityTrack.SortKeyframes();
            SpawnRateTrack.SortKeyframes();
            SizeTrack.SortKeyframes();
            LifetimeTrack.SortKeyframes();
        }

        public override void OnPlaybackStart(object? context)
        {
            _lastContext = context;
            InvalidateCache();
            TriggerTrack.ResetPlayback();
            _fxBegunByTrack = false;

            var target = ResolveTarget(context);
            if (target != null)
            {
                CaptureBaseline(target);
                // Editor OnInit Stops layers when not in RunMode.Playing — re-arm so
                // SpawnRate/Size curves can emit without a separate Begin key.
                if (HasParamKeys())
                    EnsurePlaying(target);
            }
        }

        public override void OnPlaybackStop(object? context)
        {
            var target = ResolveTarget(context);

            if (!GameCine.CommittingFinalState && _hasBaseline && target != null)
                RestoreBaseline();

            if (StopAtEndOfCine || !GameCine.CommittingFinalState)
            {
                StopTarget(target);
                _fxBegunByTrack = false;
            }

            _hasBaseline = false;
            _baselines.Clear();
            InvalidateCache();
        }

        public override void Apply(float time, object? context = null)
        {
            if (!IsEnabled || IsMuted)
                return;

            _lastContext = context;

            // Edge-fire Begin/Stop (respects SuppressOneShotEvents inside OnApply).
            TriggerTrack.Apply(time, context);

            var target = ResolveTarget(context);
            if (target == null)
                return;

            if (!_hasBaseline)
                CaptureBaseline(target);

            if (HasParamKeys())
                EnsurePlaying(target);

            ApplyParamCurves(time);
        }

        public override void Stop()
        {
            // Continuous stop used when muted/disabled mid-play.
            var target = _cachedTarget ?? ResolveTarget(null);
            if (StopAtEndOfCine || _fxBegunByTrack)
                StopTarget(target);
            _fxBegunByTrack = false;
        }

        public void HandleTrigger(string trigger)
        {
            if (string.IsNullOrWhiteSpace(trigger))
                return;

            var target = ResolveTarget(_lastContext);
            if (target == null)
            {
                Console.WriteLine($"[CineParticleTrack] Trigger '{trigger}': particle FX not found " +
                                  $"(StableId='{NodeStableId}', Name='{NodeName}').");
                return;
            }

            if (trigger.Equals("Begin", StringComparison.OrdinalIgnoreCase) ||
                trigger.Equals("Play", StringComparison.OrdinalIgnoreCase))
            {
                BeginTarget(target);
                _fxBegunByTrack = true;
            }
            else if (trigger.Equals("Stop", StringComparison.OrdinalIgnoreCase))
            {
                StopTarget(target);
                _fxBegunByTrack = false;
            }
        }

        public void AddBeginTrigger(float time) =>
            AddTrigger(time, "Begin");

        public void AddStopTrigger(float time) =>
            AddTrigger(time, "Stop");

        public void AddTrigger(float time, string trigger)
        {
            BindSubTracks();
            var kf = TriggerTrack.AddKeyframe(time, trigger);
            if (kf is CineParticleTriggerKeyframe pk)
                pk.OwnerTrack = this;
        }

        public void AddParamKeyframe(CineFloatTrack track, float time, float value, float threshold = 0f)
        {
            if (track == null) return;
            track.AddKeyframe(time, value, threshold);
        }

        /// <summary>
        /// Snapshot current emitter params into one pose keyframe at <paramref name="time"/>.
        /// Afterburner FX records Length, NozzleSize, EndRadius, Opacity, diamonds, ribbon, etc.
        /// Playback interpolates the whole pose with that keyframe's <see cref="EasingType"/>.
        /// </summary>
        public void RecordParamKeyframes(float time, float threshold = 0f)
        {
            var target = ResolveTarget(_lastContext);
            if (target == null)
                return;

            GpuParticleEmitter? e = null;
            foreach (var fx in EnumerateEffects(target))
            {
                if (fx.Emitters.Count > 0)
                {
                    e = fx.Emitters[0];
                    break;
                }
            }
            if (e == null) return;

            ParamTrack.AddKeyframe(time, CineParticleParamPose.FromEmitter(e), threshold);
        }

        /// <summary>
        /// If <paramref name="node"/> is a particle FX host or layer, create a particle track;
        /// otherwise return null (caller should fall back to a 3D node track).
        /// </summary>
        public static CineParticleTrack? TryCreateForGraphNode(GraphNode node)
        {
            if (node is ParticleFXNode pfx)
                return CreateForNode(pfx);
            if (node is ParticleEffectInstance fx && !fx.IsGraphRoot)
                return CreateForEffect(fx);
            return null;
        }

        public static bool IsParticleCinematicTarget(GraphNode node) =>
            node is ParticleFXNode || (node is ParticleEffectInstance fx && !fx.IsGraphRoot);

        public static CineParticleTrack CreateForNode(ParticleFXNode node)
        {
            node.EnsureStableId();
            return new CineParticleTrack
            {
                HostStableId = node.StableId ?? "",
                LayerIndex = -1,
                NodeStableId = node.StableId ?? "",
                NodeName = node.Name ?? "",
                Name = "FX: " + (string.IsNullOrWhiteSpace(node.Name) ? "Particle" : node.Name)
            };
        }

        public static CineParticleTrack CreateForEffect(ParticleEffectInstance fx)
        {
            fx.EnsureStableId();

            if (fx.Parent is ParticleFXNode host)
            {
                host.EnsureStableId();
                int idx = host.IndexOfEffect(fx);
                string hostLabel = string.IsNullOrWhiteSpace(host.Name) ? "Particle" : host.Name;
                string layerLabel = string.IsNullOrWhiteSpace(fx.Name) ? $"Layer {Math.Max(0, idx)}" : fx.Name;
                return new CineParticleTrack
                {
                    HostStableId = host.StableId ?? "",
                    LayerIndex = idx,
                    NodeStableId = fx.StableId ?? "",
                    NodeName = fx.Name ?? "",
                    Name = $"FX: {hostLabel}/{layerLabel}"
                };
            }

            return new CineParticleTrack
            {
                HostStableId = "",
                LayerIndex = -1,
                NodeStableId = fx.StableId ?? "",
                NodeName = fx.Name ?? "",
                Name = "FX: " + (string.IsNullOrWhiteSpace(fx.Name) ? "Particle" : fx.Name)
            };
        }

        public bool IsChildTrack(CineTrackBase track) =>
            track == TriggerTrack ||
            track == ParamTrack ||
            track == IntensityTrack ||
            track == SpawnRateTrack ||
            track == SizeTrack ||
            track == LifetimeTrack;

        private void InvalidateCache()
        {
            _cachedTarget = null;
            _cachedStableId = null;
            _cachedName = null;
            _cachedHostId = null;
            _cachedLayerIndex = int.MinValue;
        }

        private GraphNode? ResolveTarget(object? context)
        {
            if (_cachedTarget != null &&
                string.Equals(_cachedStableId, NodeStableId, StringComparison.Ordinal) &&
                string.Equals(_cachedName, NodeName, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(_cachedHostId, HostStableId, StringComparison.Ordinal) &&
                _cachedLayerIndex == LayerIndex)
            {
                return _cachedTarget;
            }

            GameGraph? graph = null;
            if (context is CinePlaybackContext playback)
                graph = playback.Graph;
            graph ??= CurrentScene.Graph;

            GraphNode? found = null;
            if (graph != null)
            {
                // 1) Host ParticleFXNode + layer index (survives asset reload of transient layers).
                if (!string.IsNullOrWhiteSpace(HostStableId))
                {
                    ParticleFXNode? host = null;
                    foreach (var root in graph.Roots)
                    {
                        host = FindParticleFxHostByStableId(root, HostStableId);
                        if (host != null) break;
                    }

                    if (host != null)
                    {
                        if (LayerIndex >= 0 && LayerIndex < host.Effects.Count)
                            found = host.Effects[LayerIndex];
                        else if (LayerIndex < 0)
                            found = host;
                        else if (!string.IsNullOrWhiteSpace(NodeName))
                        {
                            foreach (var layer in host.Effects)
                            {
                                if (string.Equals(layer.Name, NodeName, StringComparison.OrdinalIgnoreCase))
                                {
                                    found = layer;
                                    break;
                                }
                            }
                        }
                    }
                }

                // 2) Direct StableId (works for ParticleFXNode hosts; layers often regenerate ids).
                if (found == null && !string.IsNullOrWhiteSpace(NodeStableId))
                {
                    foreach (var root in graph.Roots)
                    {
                        found = FindParticleTargetByStableId(root, NodeStableId);
                        if (found != null) break;
                    }
                }

                // 3) Name fallback (ambiguous when duplicates exist).
                if (found == null && !string.IsNullOrWhiteSpace(NodeName))
                {
                    foreach (var root in graph.Roots)
                    {
                        found = FindParticleTargetByName(root, NodeName);
                        if (found != null) break;
                    }
                }
            }

            if (found == null && !string.IsNullOrWhiteSpace(NodeName))
            {
                var byName = CurrentScene.FindNodeByName(NodeName);
                if (byName is ParticleFXNode pfx)
                    found = pfx;
                else if (byName is ParticleEffectInstance fx && !fx.IsGraphRoot)
                    found = fx;
            }

            _cachedTarget = found;
            _cachedStableId = NodeStableId;
            _cachedName = NodeName;
            _cachedHostId = HostStableId;
            _cachedLayerIndex = LayerIndex;
            return found;
        }

        private static ParticleFXNode? FindParticleFxHostByStableId(GraphNode node, string stableId)
        {
            if (node is ParticleFXNode pfx &&
                string.Equals(pfx.StableId, stableId, StringComparison.Ordinal))
                return pfx;

            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                {
                    var found = FindParticleFxHostByStableId(gn, stableId);
                    if (found != null) return found;
                }
            }
            return null;
        }

        private static GraphNode? FindParticleTargetByStableId(GraphNode node, string stableId)
        {
            if (IsParticleMatch(node) &&
                string.Equals(node.StableId, stableId, StringComparison.Ordinal))
                return node;

            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                {
                    var found = FindParticleTargetByStableId(gn, stableId);
                    if (found != null) return found;
                }
            }
            return null;
        }

        private static GraphNode? FindParticleTargetByName(GraphNode node, string name)
        {
            if (IsParticleMatch(node) &&
                string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase))
                return node;

            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                {
                    var found = FindParticleTargetByName(gn, name);
                    if (found != null) return found;
                }
            }
            return null;
        }

        private static bool IsParticleMatch(GraphNode node) =>
            node is ParticleFXNode || (node is ParticleEffectInstance fx && !fx.IsGraphRoot);

        private static IEnumerable<ParticleEffectInstance> EnumerateEffects(GraphNode target)
        {
            if (target is ParticleFXNode pfx)
            {
                foreach (var fx in pfx.Effects)
                    yield return fx;
            }
            else if (target is ParticleEffectInstance fx && !fx.IsGraphRoot)
            {
                yield return fx;
            }
        }

        private static void BeginTarget(GraphNode? target)
        {
            if (target is ParticleFXNode pfx)
                pfx.Begin();
            else if (target is ParticleEffectInstance fx)
                fx.PlayOnce();
        }

        private static void StopTarget(GraphNode? target)
        {
            if (target is ParticleFXNode pfx)
                pfx.Stop();
            else if (target is ParticleEffectInstance fx)
                fx.Stop();
        }

        private bool HasParamKeys() =>
            ParamTrack.KeyframeCount > 0 ||
            IntensityTrack.KeyframeCount > 0 ||
            SpawnRateTrack.KeyframeCount > 0 ||
            SizeTrack.KeyframeCount > 0 ||
            LifetimeTrack.KeyframeCount > 0;

        /// <summary>
        /// Scene/editor often leaves Constant emitters inactive (OnInit Stop when not Playing).
        /// Param curves only change floats — without this, CollectActiveSpawnRequests skips them.
        /// </summary>
        private static void EnsurePlaying(GraphNode target)
        {
            foreach (var fx in EnumerateEffects(target))
            {
                if (!fx.IsPlaying)
                {
                    fx.PlayOnce();
                    continue;
                }

                foreach (var e in fx.Emitters)
                {
                    if (e.SpawnMode == ParticleSpawnMode3D.Constant ||
                        e.SpawnMode == ParticleSpawnMode3D.Timed)
                        e.IsActive = true;
                }
            }
        }

        private void CaptureBaseline(GraphNode target)
        {
            _baselines.Clear();
            foreach (var fx in EnumerateEffects(target))
            {
                foreach (var e in fx.Emitters)
                {
                    var b = new EmitterBaseline
                    {
                        Emitter = e,
                        SpawnRate = e.SpawnRate,
                        Size = e.Size,
                        Lifetime = e.Lifetime,
                    };
                    if (e is AfterburnerParticleEmitter ab)
                    {
                        b.Opacity = ab.Opacity;
                        b.Emissive = ab.EmissiveStrength;
                        b.StartRadius = ab.StartRadius;
                        b.EndRadius = ab.EndRadius;
                        b.Length = ab.Length;
                        b.SoftDepthFade = ab.SoftDepthFade;
                        b.DiamondCount = ab.DiamondCount;
                        b.DiamondSpacing = ab.DiamondSpacing;
                        b.DiamondBrightness = ab.DiamondBrightness;
                        b.FlickerSpeed = ab.FlickerSpeed;
                        b.RibbonWidth = ab.RibbonWidth;
                        b.RibbonNodeSpacing = ab.RibbonNodeSpacing;
                        b.RibbonLifetime = ab.RibbonLifetime;
                    }
                    else if (e is StreakParticleEmitter ribbon)
                    {
                        b.RibbonWidth = ribbon.RibbonWidth;
                    }
                    _baselines.Add(b);
                }
            }
            _hasBaseline = _baselines.Count > 0;
        }

        private void RestoreBaseline()
        {
            foreach (var b in _baselines)
            {
                var e = b.Emitter;
                if (e == null) continue;
                e.SpawnRate = b.SpawnRate;
                e.Size = b.Size;
                e.Lifetime = b.Lifetime;
                if (e is AfterburnerParticleEmitter ab)
                {
                    ab.Opacity = b.Opacity;
                    ab.EmissiveStrength = b.Emissive;
                    ab.StartRadius = b.StartRadius;
                    ab.EndRadius = b.EndRadius;
                    ab.Length = b.Length;
                    ab.SoftDepthFade = b.SoftDepthFade;
                    ab.DiamondCount = b.DiamondCount;
                    ab.DiamondSpacing = b.DiamondSpacing;
                    ab.DiamondBrightness = b.DiamondBrightness;
                    ab.FlickerSpeed = b.FlickerSpeed;
                    ab.RibbonWidth = b.RibbonWidth;
                    ab.RibbonNodeSpacing = b.RibbonNodeSpacing;
                    ab.RibbonLifetime = b.RibbonLifetime;
                }
                else if (e is StreakParticleEmitter ribbon)
                {
                    ribbon.RibbonWidth = b.RibbonWidth > 0f ? b.RibbonWidth : b.Size;
                    ribbon.Size = ribbon.RibbonWidth;
                }
            }
        }

        private void ApplyParamCurves(float time)
        {
            if (ParamTrack.KeyframeCount > 0)
            {
                var pose = ParamTrack.Evaluate(time);
                foreach (var b in _baselines)
                {
                    if (b.Emitter != null)
                        pose.ApplyTo(b.Emitter);
                }
                return;
            }

            ApplyLegacyFloatCurves(time);
        }

        /// <summary>Back-compat for cines that only have Intensity/SpawnRate/Size/Lifetime tracks.</summary>
        private void ApplyLegacyFloatCurves(float time)
        {
            bool hasIntensity = IntensityTrack.KeyframeCount > 0;
            bool hasRate = SpawnRateTrack.KeyframeCount > 0;
            bool hasSize = SizeTrack.KeyframeCount > 0;
            bool hasLife = LifetimeTrack.KeyframeCount > 0;
            if (!hasIntensity && !hasRate && !hasSize && !hasLife)
                return;

            float intensity = hasIntensity ? Math.Max(0f, IntensityTrack.Evaluate(time)) : 1f;
            float rate = hasRate ? Math.Max(0f, SpawnRateTrack.Evaluate(time)) : 0f;
            float size = hasSize ? Math.Max(0.001f, SizeTrack.Evaluate(time)) : 0f;
            float life = hasLife ? Math.Max(0.01f, LifetimeTrack.Evaluate(time)) : 0f;

            foreach (var b in _baselines)
            {
                var e = b.Emitter;
                if (e == null) continue;

                if (hasRate)
                {
                    bool skipRate = e is AfterburnerParticleEmitter
                        || (e is StreakParticleEmitter streak && streak.TipDriven);
                    if (!skipRate)
                    {
                        e.SpawnRate = rate;
                        if (e.SpawnMode == ParticleSpawnMode3D.Constant)
                            e.IsActive = true;
                    }
                }

                if (hasLife)
                {
                    if (e is AfterburnerParticleEmitter abLife)
                        abLife.RibbonLifetime = life;
                    else
                        e.Lifetime = life;
                }

                if (hasSize)
                    WriteSize(e, size);

                if (hasIntensity)
                {
                    if (e is AfterburnerParticleEmitter ab)
                    {
                        ab.Opacity = Math.Clamp(b.Opacity * intensity, 0f, 2f);
                        ab.EmissiveStrength = Math.Max(0f, b.Emissive * intensity);
                    }
                    else
                    {
                        if (!hasSize)
                            WriteSize(e, ReadSizeFromBaseline(b) * Math.Max(0.01f, intensity));
                    }
                }
            }
        }

        private static float ReadSizeFromBaseline(EmitterBaseline b)
        {
            if (b.StartRadius > 0f) return b.StartRadius;
            if (b.RibbonWidth > 0f) return b.RibbonWidth;
            return b.Size;
        }

        private static void WriteSize(GpuParticleEmitter e, float size)
        {
            switch (e)
            {
                case AfterburnerParticleEmitter ab:
                    ab.NozzleSize = size;
                    break;
                case StreakParticleEmitter ribbon:
                    ribbon.RibbonWidth = size;
                    ribbon.Size = size;
                    break;
                default:
                    e.Size = size;
                    if (e is QuadParticleEmitter quad)
                    {
                        quad.StartSize = size;
                    }
                    break;
            }
        }
    }
}
