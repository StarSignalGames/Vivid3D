using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;

namespace Virtual3D.World
{
    /// <summary>
    /// Plays the FPS viewmodel idle clip.
    ///
    /// Pre-strip working behavior: sample the clip's absolute keys (Blender / pivot space).
    /// The Assimp-collapsed node rest does not match those keys (~60° on hand.R). The strip-era
    /// "delta from Assimp rest" path forced frame 0 onto that mismatched rest and broke the hold.
    /// Absolute sampling matches what a default IsPlaying animator did when the pose last looked right.
    /// </summary>
    public sealed class ViewModelIdlePlayer : NodeComponent
    {
        public string ClipName { get; set; } = "FPS_Arms_Rig|Pistol_Idle";

        float _ticks;
        bool _logged;

        public override void OnAttach()
        {
            var anim = Owner?.GetComponent<AnimatorComponent>();
            if (anim != null)
            {
                anim.ManualAdvance = true;
                anim.IsPlaying = false;
            }
        }

        /// <summary>
        /// When true the owning controller calls <see cref="Tick"/> every frame and the
        /// graph child walk must not tick this component a second time.
        /// </summary>
        public bool ExternallyDriven { get; set; }

        public override void OnUpdate(float dt)
        {
            if (!ExternallyDriven)
                Tick(dt);
        }

        public void Tick(float dt)
        {
            var root = Owner;
            if (root == null)
                return;

            GameRenderer.DebugBindPoseNoSkinning = false;

            var anim = root.GetComponent<AnimatorComponent>();
            if (anim == null || anim.Animations.Count == 0)
            {
                LogOnce($"no AnimatorComponent/clips on '{root.Name}' (animator={(anim != null)})");
                return;
            }

            anim.ManualAdvance = true;
            anim.IsPlaying = false;

            var clip = anim.FindClip(ClipName)
                ?? anim.Animations.Find(a => a.Name.Contains("Idle", StringComparison.OrdinalIgnoreCase));
            if (clip == null || clip.Duration <= 0.0001f)
            {
                LogOnce($"no idle clip on '{root.Name}' (anims={anim.Animations.Count})");
                return;
            }

            float tps = clip.TicksPerSecond > 0.0001f ? clip.TicksPerSecond : 30f;
            _ticks += MathF.Max(dt, 0f) * tps;
            if (_ticks > clip.Duration)
                _ticks %= clip.Duration;

            int applied = ApplyAbsolute(root, clip, _ticks);
            PushSkin(root);
            VulkanRTManager.Current?.InvalidateFrozenBindPoseSkin();

            if (!_logged)
            {
                _logged = true;
                EngineDiagnostics.PrintEditor(
                    $"[ViewModelIdlePlayer] absolute '{clip.Name}' channels={clip.Channels.Count} applied={applied}");
            }
        }

        static int ApplyAbsolute(GraphNode root, AnimationClip clip, float timeTicks)
        {
            var nodes = ModelImporter.GetAllNodes(root);
            int applied = 0;
            foreach (var kvp in clip.Channels)
            {
                string key = ModelImporter.NormalizeBoneName(kvp.Key);
                if (string.IsNullOrEmpty(key))
                    continue;

                var node = ModelImporter.FindNodeFuzzy(nodes, key);
                if (node == null)
                    continue;

                var channel = kvp.Value;
                if (channel.RotationKeys.Count > 0)
                {
                    Quaternion rot = AnimationBlender.InterpolateRotation(channel, timeTicks);
                    node.SetLocalRotationFromAnimation(Matrix4.CreateFromQuaternion(rot));
                }
                if (channel.PositionKeys.Count > 0)
                    node.LocalPosition = AnimationBlender.InterpolatePosition(channel, timeTicks);
                if (channel.ScalingKeys.Count > 0)
                    node.LocalScale = AnimationBlender.InterpolateScaling(channel, timeTicks);

                applied++;
            }
            return applied;
        }

        static void PushSkin(GraphNode root)
        {
            Matrix4 parent = root.Parent is GraphNode p ? p.WorldMatrix : Matrix4.Identity;
            root.UpdateWorldTransform(parent);
            foreach (var node in ModelImporter.GetAllNodes(root))
            {
                foreach (var comp in node.Components)
                {
                    if (comp is SkeletalMeshComponent skel)
                        skel.UpdateBoneMatrices();
                }
            }
        }

        void LogOnce(string msg)
        {
            if (_logged) return;
            _logged = true;
            EngineDiagnostics.PrintEditor($"[ViewModelIdlePlayer] {msg}");
        }
    }
}
