using System;
using System.ComponentModel;
using System.IO;
using OpenTK.Mathematics;
using Virtual3D.Audio;
using Virtual3D.Core;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>
    /// Scene node that plays a <b>3D spatial</b> (.wav/.mp3) sound at its world position,
    /// relative to the active camera (OpenAL listener). Non-SoundNode audio (narration,
    /// conversation, cine music, PlaySound) stays 2D and is not attenuated by camera distance.
    /// </summary>
    public class SoundNode : GameNode
    {
        private string _audioPath = "";
        private float _volume = 1f;
        private float _pitch = 1f;
        private bool _looping = true;
        private float _maxDistance = 50f;
        private GameSound? _sound;
        private Channel? _channel;
        private string _loadedPath = "";

        public SoundNode()
        {
            Name = "Sound";
        }

        /// <summary>Project-relative or absolute path to a .wav / .mp3 asset.</summary>
        [ShowInEditor]
        [Category("Audio")]
        [Description("Path to the .wav or .mp3 file this node plays.")]
        public string AudioPath
        {
            get => _audioPath;
            set
            {
                string next = value ?? "";
                if (string.Equals(_audioPath, next, StringComparison.OrdinalIgnoreCase))
                    return;
                _audioPath = next;
                bool wasPlaying = _channel?.IsPlaying == true;
                ReleaseChannel();
                _sound?.Dispose();
                _sound = null;
                _loadedPath = "";
                if (wasPlaying)
                    Play();
            }
        }

        /// <summary>Playback gain. 1 = normal.</summary>
        [ShowInEditor]
        [Category("Audio")]
        [Range(0f, 4f)]
        [Description("Volume multiplier. 1 = normal.")]
        public float Volume
        {
            get => _volume;
            set
            {
                _volume = Math.Max(0f, value);
                if (_channel != null)
                    _channel.Volume = _volume;
            }
        }

        /// <summary>Playback pitch. 1 = normal.</summary>
        [ShowInEditor]
        [Category("Audio")]
        [Range(0.01f, 4f)]
        [Description("Pitch multiplier. 1 = normal.")]
        public float Pitch
        {
            get => _pitch;
            set
            {
                _pitch = Math.Max(0.01f, value);
                if (_channel != null)
                    _channel.Pitch = _pitch;
            }
        }

        /// <summary>When true, the sound loops while playing.</summary>
        [ShowInEditor]
        [Category("Audio")]
        [Description("Loop the sound while it is playing.")]
        public bool Looping
        {
            get => _looping;
            set
            {
                _looping = value;
                if (_channel != null)
                    _channel.Looping = _looping;
            }
        }

        /// <summary>OpenAL attenuation range (world units). Volume reaches silence at this distance.</summary>
        [ShowInEditor]
        [Category("Audio")]
        [Range(1f, 500f)]
        [Description("Distance at which the sound is fully silent (linear falloff from the listener/camera).")]
        public float MaxDistance
        {
            get => _maxDistance;
            set
            {
                _maxDistance = Math.Max(0.1f, value);
                SyncSpatialPlayback();
            }
        }

        /// <summary>
        /// If true, playback starts when the scene enters Play mode.
        /// If false, call <see cref="Play"/> from a script or interaction.
        /// </summary>
        [ShowInEditor]
        [Category("Audio")]
        [Description("If true, the sound starts when the scene plays. If false, call Play().")]
        public bool StartOnPlay { get; set; } = true;

        /// <summary>
        /// When true, cinematic video export mixes this source even if OpenAL is not playing
        /// (offline export, or GameAudio not initialized).
        /// </summary>
        [Browsable(false)]
        public bool MixInCineExport { get; set; }

        /// <summary>
        /// When true, this node's pitch follows cinematic time tracks / global time scale.
        /// Default true so in-flight world sounds (e.g. fans) slow with time tracks.
        /// </summary>
        [ShowInEditor]
        [Category("Audio")]
        [DisplayName("Effected By Time Tracks")]
        [Description("When enabled, pitch follows cinematic time-track speed. Default on for world sounds.")]
        public bool AffectedByTimeTracks { get; set; } = true;

        /// <summary>True while the OpenAL channel is actively playing.</summary>
        [Browsable(false)]
        public bool IsSoundPlaying => _channel?.IsPlaying == true;

        public static bool IsAudioPath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;
            string ext = Path.GetExtension(path);
            return ext.Equals(".wav", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".mp3", StringComparison.OrdinalIgnoreCase);
        }

        public static string SuggestNodeName(string assetPath)
        {
            string name = Path.GetFileNameWithoutExtension(assetPath) ?? "Sound";
            return string.IsNullOrWhiteSpace(name) ? "Sound" : name;
        }

        /// <summary>
        /// Start (or restart) 3D sound playback at this node's world position.
        /// Use when <see cref="StartOnPlay"/> is false, or to restart manually.
        /// </summary>
        public new void Play()
        {
            StartPlayback();
        }

        /// <summary>Stop audio playback without ending GraphNode play state.</summary>
        public void StopSound()
        {
            ReleaseChannel();
        }

        /// <summary>Pause OpenAL source (keeps channel for resume).</summary>
        public void PauseSound()
        {
            _channel?.Pause();
        }

        /// <summary>Resume after <see cref="PauseSound"/>.</summary>
        public void ResumeSound()
        {
            if (_channel != null)
                _channel.Play();
        }

        public override void OnInit()
        {
            base.OnInit();
            if (StartOnPlay && ProjectInfo.CurrentRunMode == RunMode.Playing)
                StartPlayback();
        }

        public override void Stop()
        {
            ReleaseChannel();
            base.Stop();
        }

        public override void Update(float dt)
        {
            base.Update(dt);

            if (_channel == null || !_channel.IsPlaying)
                return;

            SyncSpatialPlayback();
        }

        /// <summary>
        /// Push authored volume/pitch/loop/position/max-distance to the live channel.
        /// Channel applies distance gain vs <see cref="GameAudio.ListenerWorldPosition"/>.
        /// </summary>
        public void SyncSpatialPlayback()
        {
            if (_channel == null)
                return;

            _channel.Volume = _volume;
            _channel.Pitch = _pitch;
            _channel.AffectedByTimeTracks = AffectedByTimeTracks;
            _channel.Looping = _looping;
            _channel.SetWorldPosition(WorldPosition, _maxDistance);
        }

        /// <summary>
        /// Called after the audio listener is placed each frame. Syncs every SoundNode in the
        /// bound scene (even if a parent has UpdateEnabled=false).
        /// </summary>
        public static void SyncAllInScene()
        {
            var graph = CurrentScene.Graph;
            if (graph == null)
                return;

            foreach (var root in graph.Roots)
                WalkSync(root);
        }

        /// <summary>Resolved filesystem path for export mixing, or null if missing.</summary>
        public string? GetResolvedAudioFile()
        {
            if (string.IsNullOrWhiteSpace(_audioPath))
                return null;
            string path = ResolveAudioPath(_audioPath);
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
                return path;

            try
            {
                string resolved = ResourceManager.GetPath(_audioPath);
                if (!string.IsNullOrWhiteSpace(resolved) && File.Exists(resolved))
                    return resolved;
            }
            catch { }

            return null;
        }

        /// <summary>Start looping StartOnPlay world sounds so offline export can mix them.</summary>
        public static void PrepareForCineExport(GameGraph? graph)
        {
            if (graph == null)
                return;

            void Walk(GraphNode node)
            {
                if (node is SoundNode sound &&
                    sound.StartOnPlay &&
                    sound.GetResolvedAudioFile() != null)
                {
                    sound.MixInCineExport = true;
                    if (sound.Looping && !sound.IsSoundPlaying)
                        sound.Play();
                }

                foreach (var child in node.Children)
                {
                    if (child is GraphNode gn)
                        Walk(gn);
                }
            }

            foreach (var root in graph.Roots)
                Walk(root);
        }

        public static void CollectForCineExport(GameGraph? graph, Action<SoundNode> visit)
        {
            if (graph == null || visit == null)
                return;

            void Walk(GraphNode node)
            {
                if (node is SoundNode sound)
                    visit(sound);

                foreach (var child in node.Children)
                {
                    if (child is GraphNode gn)
                        Walk(gn);
                }
            }

            foreach (var root in graph.Roots)
                Walk(root);
        }

        private static void WalkSync(GraphNode node)
        {
            if (node is SoundNode sound)
                sound.SyncSpatialPlayback();

            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                    WalkSync(gn);
            }
        }

        private void StartPlayback()
        {
            if (!GameAudio.IsInitialized)
            {
                Console.WriteLine("[SoundNode] GameAudio is not initialized.");
                return;
            }

            if (!EnsureSoundLoaded())
                return;

            ReleaseChannel();

            try
            {
                _channel = new Channel();
                _channel.BindBuffer(_sound!.BufferId);
                SyncSpatialPlayback();
                _channel.Play();
                Console.WriteLine(
                    $"[SoundNode] {Name}: started 3D playback (MaxDist={_maxDistance:F1}, Vol={_volume:F2}, Path='{AudioPath}')");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SoundNode] Play failed: {ex.Message}");
                ReleaseChannel();
            }
        }

        private bool EnsureSoundLoaded()
        {
            if (string.IsNullOrWhiteSpace(_audioPath))
            {
                Console.WriteLine("[SoundNode] No AudioPath set.");
                return false;
            }

            string path = ResolveAudioPath(_audioPath);
            string normalized = ResourceManager.NormalizePath(path);
            if (string.IsNullOrEmpty(normalized)
                || (!ResourceManager.VFileExists(normalized) && !File.Exists(path)))
            {
                Console.WriteLine($"[SoundNode] Audio file not found: {_audioPath}");
                return false;
            }

            if (_sound != null && string.Equals(_loadedPath, normalized, StringComparison.OrdinalIgnoreCase))
                return true;

            try
            {
                _sound?.Dispose();
                // GameSound.FromFile / DecodeFile read via ResourceManager.LoadVFileData (disk or VFS).
                _sound = GameSound.FromFile(normalized);
                _loadedPath = normalized;
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SoundNode] Failed to load '{normalized}': {ex.Message}");
                _sound = null;
                _loadedPath = "";
                return false;
            }
        }

        private static string ResolveAudioPath(string audioPath)
        {
            if (Path.IsPathRooted(audioPath) && File.Exists(audioPath))
                return audioPath;

            string normalized = ResourceManager.NormalizePath(audioPath);
            if (ResourceManager.VFileExists(normalized))
                return normalized;

            if (!string.IsNullOrEmpty(ProjectInfo.CurrentProjectPath))
            {
                string candidate = Path.Combine(ProjectInfo.CurrentProjectPath, audioPath);
                if (File.Exists(candidate))
                    return candidate;
            }

            return normalized;
        }

        private void ReleaseChannel()
        {
            if (_channel == null)
                return;
            _channel.Stop();
            _channel.Dispose();
            _channel = null;
        }
    }
}
