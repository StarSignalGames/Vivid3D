using Virtual3D.World;

namespace Virtual3D.Core
{
    /// <summary>Undoable duration-block resize (time / skeletal tracks).</summary>
    public class ResizeKeyframeCommand : ICommand
    {
        private readonly object _keyframe;
        private readonly CineTrackBase _track;
        private readonly float _oldTime;
        private readonly float _oldDuration;
        private readonly float _newTime;
        private readonly float _newDuration;

        public string Description => "Resize Keyframe";

        public ResizeKeyframeCommand(
            CineTrackBase track,
            object keyframe,
            float oldTime,
            float oldDuration,
            float newTime,
            float newDuration)
        {
            _track = track;
            _keyframe = keyframe;
            _oldTime = oldTime;
            _oldDuration = oldDuration;
            _newTime = newTime;
            _newDuration = newDuration;
        }

        public void Execute() => Apply(_newTime, _newDuration);
        public void Undo() => Apply(_oldTime, _oldDuration);

        private void Apply(float time, float duration)
        {
            if (_keyframe is CineTimeKeyframe timeKf)
            {
                timeKf.Time = time;
                timeKf.Duration = duration;
            }
            else if (_keyframe is CineSkeletalAnimKeyframe skelKf)
            {
                skelKf.Time = time;
                skelKf.Duration = duration;
            }
            else if (_keyframe is CineTextKeyframe textKf)
            {
                textKf.Time = time;
                textKf.Duration = duration;
            }
            else if (_keyframe is CineVideoKeyframe videoKf)
            {
                videoKf.Time = time;
                videoKf.Duration = duration;
            }
            _track.SortKeyframes();
        }
    }
}
