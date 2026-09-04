using Virtual3D.Core;
using Virtual3D.Audio;
using System.Collections.Generic;
using System;
using System.Linq;
using OpenTK.Mathematics;
using System.Text.Json.Serialization;

namespace Virtual3D.World
{
    /// <summary>
    /// A cinematic track that displays subtitles from a conversation file (.conv).
    /// Each keyframe holds a path to a conversation file that is played linearly via its first choices.
    /// </summary>
    public class CineNarrationTrack : CineTrack<string>
    {
        [JsonIgnore]
        private Dictionary<string, Conversation?> _convCache = new Dictionary<string, Conversation?>();
        [JsonIgnore]
        private Dictionary<string, GameSound?> _soundCache = new Dictionary<string, GameSound?>();
        [JsonIgnore]
        private Channel? _channel;
        [JsonIgnore]
        private string? _lastNodeAudioPath;

        private static readonly HashSet<CineNarrationTrack> _liveNarrationTracks = new();

        /// <summary>Hard-stop every narration channel still registered as live (scrub end / leave play).</summary>
        public static void StopAllLive()
        {
            foreach (var track in _liveNarrationTracks.ToArray())
            {
                try { track.StopAudio(); }
                catch (Exception ex) { Console.WriteLine($"[CineNarrationTrack] StopAllLive failed: {ex.Message}"); }
            }
            _liveNarrationTracks.Clear();
            GameManager.ActiveNarrationText = null;
            GameManager.ActiveNarrationProgress = 0f;
        }

        public CineNarrationTrack()
        {
            Name = "Narration Track";
            TrackColor = new Vector4(0.9f, 0.8f, 0.2f, 1.0f);
        }

        /// <summary>
        /// Narration VO is exempt from time-track pitch (channel AffectedByTimeTracks = false).
        /// Kept as a no-op so callers can stay uniform.
        /// </summary>
        public static void ApplyGlobalPitch(float pitch)
        {
            // No-op: TimedAudio respects AffectedByTimeTracks on the narration channel.
        }

        public override void Apply(float time, object? context = null)
        {
            if (!IsEnabled || IsMuted || Keyframes.Count == 0) 
            {
                StopAudio();
                return;
            }
 
            var playbackContext = context as CinePlaybackContext;
            if (playbackContext == null) return;
 
            // Find the active keyframe
            var (prevIdx, nextIdx) = FindBracket(time);
            if (prevIdx == -1) 
            {
                StopAudio();
                return;
            }
 
            var kf = Keyframes[prevIdx];
            string convPath = kf.Value;
            if (string.IsNullOrEmpty(convPath)) 
            {
                StopAudio();
                return;
            }
 
            var conv = GetOrLoadConversation(convPath);
            if (conv == null) return;
 
            float relativeTime = time - kf.Time;
            float currentTimeAccumulator = 0;
 
            var currentNode = conv.RootNode;
            while (currentNode != null)
            {
                float nodeDuration = currentNode.Duration;
                
                if (relativeTime >= currentTimeAccumulator && relativeTime < currentTimeAccumulator + nodeDuration)
                {
                    playbackContext.CurrentSubtitle = currentNode.LongText;
                    
                    // Calculate normalized progress based on actual audio length (excluding 1.5s buffer)
                    float nodeOffset = relativeTime - currentTimeAccumulator;
                    playbackContext.SubtitleProgress = Math.Clamp(nodeOffset / currentNode.AudioDuration, 0.0f, 1.0f);
                    
                    // Sync to Engine Global for Map Rendering
                    GameManager.ActiveNarrationText = playbackContext.CurrentSubtitle;
                    GameManager.ActiveNarrationProgress = playbackContext.SubtitleProgress;
                    
                    // Only start OpenAL while the cine is Playing or an explicit audio scrub
                    // is in progress. Overlay Apply during playhead drag used to start VO
                    // that then kept playing after the mouse was released.
                    if (GameCine.IsAnyPlaying || GameCine.IsAudioScrubbing)
                    {
                        if (currentNode.AudioPath != _lastNodeAudioPath)
                        {
                            PlayNodeAudio(currentNode.AudioPath);
                            _lastNodeAudioPath = currentNode.AudioPath;
                        }
                    }
                    return;
                }
 
                currentTimeAccumulator += nodeDuration;
                if (currentNode.Choices != null && currentNode.Choices.Count > 0)
                {
                    currentNode = currentNode.Choices[0];
                }
                else
                {
                    break;
                }
            }
 
            playbackContext.CurrentSubtitle = string.Empty;
            GameManager.ActiveNarrationText = null;
            StopAudio();
        }

        private void PlayNodeAudio(string audioPath)
        {
            if (GameManager.CineExportInProgress) return;
            if (string.IsNullOrEmpty(audioPath))
            {
                StopAudio();
                return;
            }

            if (_channel == null) _channel = new Channel();

            try
            {
                string fullPath = ResourceManager.GetPath(audioPath);
                if (System.IO.File.Exists(fullPath))
                {
                    if (!_soundCache.TryGetValue(audioPath, out var sound) || sound == null)
                    {
                        sound = GameSound.FromFile(fullPath);
                        _soundCache[audioPath] = sound;
                    }

                    _channel.Stop();
                    _channel.BindBuffer(sound.BufferId);
                    _channel.ConfigureAs2D(); // Narration is always flat 2D (not SoundNode spatial)
                    _channel.Volume = 4.5f;
                    _channel.AffectedByTimeTracks = false;
                    _channel.Pitch = 1f;
                    _channel.Play();
                    _liveNarrationTracks.Add(this);
                    Console.WriteLine($"[CineNarrationTrack] Playing audio: {audioPath}");
                }
                else
                {
                    Console.WriteLine($"[CineNarrationTrack] Audio file not found: {fullPath}");
                    StopAudio();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CineNarrationTrack] Audio playback error: {ex.Message}");
            }
        }

        private void StopAudio()
        {
            if (_channel != null)
            {
                try { _channel.Stop(); } catch { }
            }
            _liveNarrationTracks.Remove(this);
            _lastNodeAudioPath = null;
        }

        public override void ScrubAudio(float time, object? context = null)
        {
            GameCine? cine = context as GameCine
                ?? (context as CinePlaybackContext)?.Cinematic;
            if (cine != null && !cine.IsTrackAudible(this))
            {
                StopAudio();
                return;
            }

            if (!IsEnabled || IsMuted || Keyframes.Count == 0)
            {
                StopAudio();
                return;
            }

            var (prevIdx, _) = FindBracket(time);
            if (prevIdx < 0)
            {
                StopAudio();
                return;
            }

            var kf = Keyframes[prevIdx];
            if (string.IsNullOrEmpty(kf.Value))
            {
                StopAudio();
                return;
            }

            var conv = GetOrLoadConversation(kf.Value);
            if (conv == null) return;

            float relativeTime = time - kf.Time;
            float accum = 0f;
            var node = conv.RootNode;
            while (node != null)
            {
                float nodeDuration = node.Duration;
                if (relativeTime >= accum && relativeTime < accum + nodeDuration)
                {
                    float nodeOffset = relativeTime - accum;
                    if (!string.IsNullOrEmpty(node.AudioPath))
                    {
                        if (_lastNodeAudioPath != node.AudioPath || _channel == null || !_channel.IsPlaying)
                            PlayNodeAudio(node.AudioPath);
                        _channel?.Seek(Math.Max(0f, nodeOffset));
                        if (_channel != null && !_channel.IsPlaying)
                            _channel.Play();
                    }
                    else
                    {
                        StopAudio();
                    }
                    return;
                }
                accum += nodeDuration;
                if (node.Choices != null && node.Choices.Count > 0) node = node.Choices[0];
                else break;
            }

            StopAudio();
        }

        public override void Stop()
        {
            StopAudio();
            ClearNarrationGlobals();
            base.Stop();
        }

        public override void OnPlaybackStop(object? context)
        {
            StopAudio();
            ClearNarrationGlobals();
            base.OnPlaybackStop(context);
        }

        private static void ClearNarrationGlobals()
        {
            GameManager.ActiveNarrationText = null;
            GameManager.ActiveNarrationProgress = 0f;
        }

        public Conversation? GetOrLoadConversation(string path)
        {
            if (_convCache.TryGetValue(path, out var conv)) return conv;
            
            var loaded = ResourceManager.LoadConversation(path);
            if (loaded != null)
            {
                // Synchronize node durations with audio length + 1.5s as requested
                var node = loaded.RootNode;
                while (node != null)
                {
                    if (!string.IsNullOrEmpty(node.AudioPath))
                    {
                        try
                        {
                            string fullPath = ResourceManager.GetPath(node.AudioPath);
                            if (System.IO.File.Exists(fullPath))
                            {
                                try
                                {
                                    using (var reader = new NAudio.Wave.AudioFileReader(fullPath))
                                    {
                                        node.AudioDuration = (float)reader.TotalTime.TotalSeconds;
                                        node.Duration = node.AudioDuration + 1.5f;
                                    }
                                }
                                catch (Exception ex)
                                {
                                    Console.WriteLine($"[CineNarrationTrack] Error calculating duration for {node.AudioPath}: {ex.Message}");
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[CineNarrationTrack] Error calculating duration for {node.AudioPath}: {ex.Message}");
                        }
                    }
                    
                    if (node.Choices != null && node.Choices.Count > 0) node = node.Choices[0];
                    else break;
                }
            }

            _convCache[path] = loaded;
            return loaded;
        }

        public override float Duration 
        {
            get
            {
                if (Keyframes.Count == 0) return 0;
                var lastKf = Keyframes[^1];
                return lastKf.Time + GetConversationDuration(lastKf.Value);
            }
        }

        public float GetConversationDuration(string path)
        {
            var conv = GetOrLoadConversation(path);
            if (conv == null) return 0;

            float total = 0;
            var currentNode = conv.RootNode;
            while (currentNode != null)
            {
                total += currentNode.Duration;
                if (currentNode.Choices != null && currentNode.Choices.Count > 0)
                {
                    currentNode = currentNode.Choices[0];
                }
                else
                {
                    break;
                }
            }
            return total;
        }
        
        public override void SortKeyframes()
        {
            base.SortKeyframes();
            _convCache.Clear(); // Clear cache as order/content might have changed (though path is key)
        }

        public override string Evaluate(float time)
        {
            if (Keyframes.Count == 0) return string.Empty;
            
            var (prevIdx, nextIdx) = FindBracket(time);
            if (prevIdx == -1) return string.Empty;

            var kf = Keyframes[prevIdx];
            float relativeTime = time - kf.Time;

            var conv = GetOrLoadConversation(kf.Value);
            if (conv == null) return string.Empty;

            float accum = 0;
            var node = conv.RootNode;
            while (node != null)
            {
                if (relativeTime >= accum && relativeTime < accum + node.Duration)
                {
                    return node.LongText;
                }
                accum += node.Duration;
                if (node.Choices != null && node.Choices.Count > 0) node = node.Choices[0];
                else break;
            }
            return string.Empty;
        }
    }
}
