using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;

namespace Virtual3D.World
{
    /// <summary>
    /// Drives skeletal animation from a 2D blend space on a GameNode's mesh.
    /// </summary>
    public class BlendSpaceComponent : NodeComponent
    {
        private readonly BlendSpacePlayer _player = new();
        private GraphNode? _meshRoot;

        public Vector2 SamplePosition
        {
            get => _player.SamplePosition;
            set => _player.TargetSamplePosition = value;
        }

        /// <summary>Desired blend-space coordinates (same as assigning <see cref="SamplePosition"/>).</summary>
        public Vector2 TargetSamplePosition
        {
            get => _player.TargetSamplePosition;
            set => _player.TargetSamplePosition = value;
        }

        /// <summary>Blend-space units per second when easing toward the target coordinate.</summary>
        public float CoordSmoothSpeed
        {
            get => _player.CoordSmoothSpeed;
            set => _player.CoordSmoothSpeed = value;
        }

        public bool IsLoaded => _player.IsLoaded;

        public bool Load(string blendSpacePath, GraphNode meshRoot)
        {
            _meshRoot = meshRoot;
            return _player.Load(blendSpacePath, meshRoot);
        }

        public override void OnUpdate(float dt)
        {
            if (_meshRoot == null)
                return;

            bool previewInEditor = ProjectInfo.Mode == EngineMode.Editor;
            if (ProjectInfo.CurrentRunMode != RunMode.Playing && !previewInEditor)
            {
                _player.ResetToBindPose(_meshRoot);
                return;
            }

            _player.Update(dt, _meshRoot);
        }
    }
}
