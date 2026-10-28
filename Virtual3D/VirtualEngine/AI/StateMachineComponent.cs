using System;
using System.ComponentModel;
using System.IO;
using Virtual3D.Core;
using Virtual3D.UI;
using Virtual3D.World;

namespace Virtual3D.AI
{
    /// <summary>
    /// Attaches a hierarchical .stm machine to a 3D <see cref="GameNode"/> (or derived).
    /// Substates receive that node as <see cref="GameSubState.Owner"/> for move / anim / nav.
    /// </summary>
    public class StateMachineComponent : NodeComponent
    {
        private StateMachineAsset? _asset;
        private StateMachineInstance? _instance;
        private string _assetPath = "";
        private string? _loadedPath;

        public StateMachineComponent()
        {
            Name = "StateMachine";
            Category = "AI";
        }

        /// <summary>Project-relative or absolute path to a .stm asset.</summary>
        [ShowInEditor]
        [Category("State Machine")]
        [DisplayName("Asset Path")]
        public string AssetPath
        {
            get => _assetPath;
            set
            {
                _assetPath = value ?? "";
                if (_instance != null && IsPlaying())
                    ReloadAndStart();
            }
        }

        [Browsable(false)]
        public StateMachineInstance? Instance => _instance;

        /// <summary>Leaf name while playing (debug).</summary>
        [ShowInEditor]
        [Category("State Machine")]
        [DisplayName("Active Leaf")]
        [ReadOnly(true)]
        public string ActiveLeafName => _instance?.ActiveLeafName ?? "(stopped)";

        [Browsable(false)]
        public GameNode? Node => Owner as GameNode;

        public override void OnAttach()
        {
            base.OnAttach();
            if (IsPlaying())
                ReloadAndStart();
        }

        public override void OnDetach()
        {
            _instance?.Stop();
            _instance = null;
            base.OnDetach();
        }

        public override void OnUpdate(float dt)
        {
            if (!IsPlaying())
            {
                if (_instance != null && _instance.IsRunning)
                    _instance.Stop();
                return;
            }

            if (_instance == null || !string.Equals(_loadedPath, ResolvePath(), StringComparison.OrdinalIgnoreCase))
                ReloadAndStart();

            _instance?.Update(dt);
        }

        /// <summary>Fire a named interrupt (HeardNoise, SeePlayer, …). Editor wires OnEvent edges.</summary>
        public void SendEvent(string eventName) => _instance?.SendEvent(eventName);

        public void Restart() => ReloadAndStart();

        private void ReloadAndStart()
        {
            _instance?.Stop();
            _instance = null;
            _asset = null;
            _loadedPath = null;

            var node = Node;
            if (node == null) return;

            string path = ResolvePath();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return;

            _asset = StateMachineAsset.Load(path);
            _loadedPath = path;
            _instance = new StateMachineInstance(_asset, node);
            _instance.Start();
        }

        private string ResolvePath()
        {
            if (string.IsNullOrWhiteSpace(_assetPath))
                return "";
            if (Path.IsPathRooted(_assetPath))
                return _assetPath;
            string project = ProjectInfo.CurrentProjectPath ?? "";
            return string.IsNullOrEmpty(project) ? _assetPath : Path.Combine(project, _assetPath);
        }

        private static bool IsPlaying()
            => ProjectInfo.CurrentRunMode == RunMode.Playing;
    }
}
