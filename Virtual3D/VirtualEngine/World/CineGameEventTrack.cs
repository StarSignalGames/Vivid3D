using System;
using System.ComponentModel;
using System.IO;
using System.Text.Json.Serialization;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>
    /// Inspector-friendly keyframe that holds a project-relative <c>.event</c> path.
    /// </summary>
    public class CineGameEventKeyframe : CineKeyframe<string>
    {
        public CineGameEventKeyframe() { }

        public CineGameEventKeyframe(float time, string eventPath, EasingType easing = EasingType.Step)
            : base(time, eventPath ?? "", easing) { }

        [ShowInEditor]
        [Category("Event")]
        [Description("Project-relative path to a .event file fired when the playhead reaches this keyframe.")]
        public string EventPath
        {
            get => Value ?? "";
            set => Value = value ?? "";
        }
    }

    /// <summary>
    /// One-shot track that starts a <see cref="GameEvent"/> (<c>.event</c> asset) when the
    /// playhead crosses each keyframe. Drag .event files from the Content Browser onto the timeline.
    /// Runners are hosted by <see cref="GlobalEventHost"/> so they continue after the cinematic ends.
    /// </summary>
    public class CineGameEventTrack : CineEventTrack
    {
        [JsonIgnore]
        private object? _lastContext;

        public CineGameEventTrack()
        {
            Name = "Game Event";
            TrackColor = new Vector4(0.2f, 0.8f, 0.8f, 1.0f);
            OnApply = StartEventAtPath;
        }

        public override CineKeyframe<string> CreateKeyframe(float time, string value, EasingType easing = EasingType.Linear)
            => new CineGameEventKeyframe(time, value, EasingType.Step);

        public override void Apply(float time, object? context = null)
        {
            _lastContext = context;
            base.Apply(time, context);
        }

        private void StartEventAtPath(string path)
        {
            // Seek/scrub resets and re-Applies past keyframes — never spawn runners then.
            if (GameCine.SuppressOneShotEvents)
                return;
            // FinishPlayback applies end keys while still counted as playing; also allow
            // CommittingFinalState so BeginGameplay cannot be dropped if count already hit 0.
            if (!GameCine.IsAnyPlaying && !GameCine.CommittingFinalState)
                return;
            if (string.IsNullOrWhiteSpace(path))
                return;

            string normalized = ResourceManager.NormalizePath(path);
            if (string.IsNullOrWhiteSpace(normalized))
                return;

            var playback = _lastContext as CinePlaybackContext;
            GameGraph? graph = playback?.Graph ?? CurrentScene.Graph;
            GameMap? map = playback?.Map ?? GameManager.CurrentMap;

            var runner = EventRunner.Start(normalized, graph, map);
            if (runner != null)
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[CineGameEventTrack] Started global '{normalized}'.");
        }

        /// <summary>Display name helper for UI (filename without extension).</summary>
        public static string DisplayNameForPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return "Game Event";
            return "Event: " + Path.GetFileNameWithoutExtension(path);
        }
    }
}
