using Virtual3D.World;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

namespace Virtual3D.Core
{
    /// <summary>
    /// Undoable insert of keyframes (paste / duplicate). Inverse of <see cref="DeleteKeyframesCommand"/>.
    /// </summary>
    public class AddKeyframesCommand : ICommand
    {
        public class KeyframeData
        {
            public CineTrackBase Track { get; set; }
            public object Keyframe { get; set; }

            public KeyframeData(CineTrackBase track, object keyframe)
            {
                Track = track;
                Keyframe = keyframe;
            }
        }

        private readonly List<KeyframeData> _keyframes;

        public string Description => $"Add {_keyframes.Count} Keyframe(s)";

        public AddKeyframesCommand(List<KeyframeData> keyframes)
        {
            _keyframes = new List<KeyframeData>(keyframes);
            foreach (var data in _keyframes)
            {
                var owner = ResolveKeyframeOwner(data.Track, data.Keyframe);
                if (owner != null)
                    data.Track = owner;
            }
        }

        public void Execute()
        {
            foreach (var data in _keyframes)
                TryAddKeyframe(data.Track, data.Keyframe);
            ReSortTracks();
        }

        public void Undo()
        {
            foreach (var data in _keyframes)
                TryRemoveKeyframe(data.Track, data.Keyframe);
            ReSortTracks();
        }

        private void ReSortTracks()
        {
            var updated = new HashSet<CineTrackBase>();
            foreach (var data in _keyframes)
                updated.Add(data.Track);
            foreach (var track in updated)
                track.SortKeyframes();
        }

        private static CineTrackBase? ResolveKeyframeOwner(CineTrackBase track, object keyframe)
        {
            if (ListContainsKeyframe(track, keyframe))
                return track;

            if (track is CineAudioTrack audio)
            {
                if (ListContainsKeyframe(audio.VolumeTrack, keyframe))
                    return audio.VolumeTrack;
                if (ListContainsKeyframe(audio.TriggerTrack, keyframe))
                    return audio.TriggerTrack;
                // Fresh clones are not in any list yet — prefer trigger/volume by type.
                if (keyframe is CineAudioTriggerKeyframe)
                    return audio.TriggerTrack;
                return audio.VolumeTrack;
            }

            if (track is CineParticleTrack particle)
            {
                foreach (var child in EnumerateParticleChildren(particle))
                {
                    if (ListContainsKeyframe(child, keyframe))
                        return child;
                }
                if (keyframe is CineParticleTriggerKeyframe)
                    return particle.TriggerTrack;
                if (keyframe is CineParticleParamKeyframe)
                    return particle.ParamTrack;
            }

            return track;
        }

        private static IEnumerable<CineTrackBase> EnumerateParticleChildren(CineParticleTrack particle)
        {
            yield return particle.TriggerTrack;
            yield return particle.ParamTrack;
            yield return particle.IntensityTrack;
            yield return particle.SpawnRateTrack;
            yield return particle.SizeTrack;
            yield return particle.LifetimeTrack;
        }

        private static IList? GetKeyframesList(CineTrackBase track)
        {
            var prop = track.GetType().GetProperty(
                "Keyframes",
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy);
            return prop?.GetValue(track) as IList;
        }

        private static bool ListContainsKeyframe(CineTrackBase track, object keyframe)
        {
            var list = GetKeyframesList(track);
            return list != null && list.Contains(keyframe);
        }

        private static void TryRemoveKeyframe(CineTrackBase track, object keyframe)
        {
            GetKeyframesList(track)?.Remove(keyframe);
        }

        private static void TryAddKeyframe(CineTrackBase track, object keyframe)
        {
            var list = GetKeyframesList(track);
            if (list == null) return;
            if (!list.Contains(keyframe))
                list.Add(keyframe);
        }
    }
}
