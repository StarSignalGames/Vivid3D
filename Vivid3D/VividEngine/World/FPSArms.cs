using System;
using OpenTK.Mathematics;
using Vivid3D.Draw;

namespace Vivid3D.World
{
    /// <summary>
    /// First-person arms / viewmodel owned by an <see cref="FPSController"/> (<c>controller.Arms</c>).
    /// <see cref="SetMesh(GraphNode)"/> parents a skeletal arms model to the FPS camera;
    /// <see cref="SetAnimation"/> plays a clip on it through <see cref="SkeletalMeshComponent.SetAnimation"/>.
    /// The controller ticks it every frame, so scripts only choose the mesh and the clip.
    /// </summary>
    public sealed class FPSArms
    {
        public const string ModelNodeName = "FPS View";

        /// <summary>Default camera-space placement of the arms root.</summary>
        public static readonly Vector3 DefaultLocalPosition = new(0f, -0.08f, -0.15f);

        /// <summary>A placement lower than this is a stale saved offset that buries the hold under the lens.</summary>
        const float BuriedY = -0.35f;
        const float ViewNearPlane = 0.03f;

        readonly FPSController _owner;
        GraphNode? _model;

        public FPSArms(FPSController owner) => _owner = owner;

        /// <summary>The arms model root (child of the FPS camera), or null when no mesh is set.</summary>
        public GraphNode? Model
        {
            get
            {
                if (_model != null && _model.Parent != null)
                    return _model;
                // Scene load restores the child without going through SetMesh.
                var found = _owner.FindChildByName(ModelNodeName);
                if (found != null)
                    Adopt(found);
                else
                    _model = null;
                return _model;
            }
        }

        public bool HasMesh => Model != null;

        /// <summary>The arms' skeletal mesh, or null.</summary>
        public SkeletalMeshComponent? Mesh => Model?.GetSkeletalMesh();

        public AnimatorComponent? Animator => Mesh?.Animator;

        /// <summary>Camera-space position of the arms root.</summary>
        public Vector3 LocalPosition
        {
            get => Model?.LocalPosition ?? DefaultLocalPosition;
            set { var m = Model; if (m != null) m.LocalPosition = value; }
        }

        /// <summary>Spawn the model file and use it as the arms. Returns false if it could not be loaded.</summary>
        public bool SetMesh(string modelPath)
        {
            if (string.IsNullOrWhiteSpace(modelPath))
                return false;
            var node = CurrentScene.SpawnModel(modelPath, DefaultLocalPosition, ModelNodeName);
            if (node == null)
                return false;
            return SetMesh(node);
        }

        /// <summary>
        /// Use an arms model (a model root with a skeletal mesh and clips) as the arms. Any previous arms are removed.
        /// The model is detached from wherever it was and parented to the FPS camera.
        /// </summary>
        public bool SetMesh(GraphNode model)
        {
            if (model == null)
                return false;

            var head = GetHead();
            if (head == null)
                return false;

            if (_model != null && !ReferenceEquals(_model, model))
                Clear();

            if (!ReferenceEquals(model.Parent, head))
            {
                if (model.Parent is GraphNode oldParent)
                    oldParent.RemoveChild(model);
                else
                    model.Graph?.RemoveRoot(model);
                head.AddChild(model, false);
            }

            model.Name = ModelNodeName;
            model.LocalPosition = DefaultLocalPosition;
            Adopt(model);

            var cam = _owner.GetCamera();
            if (cam != null)
                cam.NearPlane = ViewNearPlane;
            return true;
        }

        /// <summary>Remove the arms model from the controller.</summary>
        public void Clear()
        {
            var model = _model ?? _owner.FindChildByName(ModelNodeName);
            _model = null;
            if (model == null)
                return;
            if (model.Parent is GraphNode parent)
                parent.RemoveChild(model);
            else
                model.Graph?.RemoveRoot(model);
        }

        // ---- Animation (forwards to the arms' SkeletalMeshComponent) --------

        /// <summary>Play a clip on the arms from frame 0. loop=true repeats; false plays once and holds the last frame.</summary>
        public bool SetAnimation(string name, bool loop) => Mesh?.SetAnimation(name, loop) ?? false;

        public bool HasAnimation(string name) => Mesh?.HasAnimation(name) ?? false;
        public string CurrentAnimation => Mesh?.CurrentAnimation ?? "";
        public bool IsAnimationPlaying => Mesh?.IsAnimationPlaying ?? false;
        public bool IsAnimationFinished => Mesh?.IsAnimationFinished ?? false;
        public bool IsAnimationLooping => Mesh?.IsAnimationLooping ?? false;
        public float AnimationTime => Mesh?.AnimationTime ?? 0f;
        public float AnimationDuration => Mesh?.AnimationDuration ?? 0f;
        public float AnimationProgress => Mesh?.AnimationProgress ?? 0f;

        public float AnimationSpeed
        {
            get => Mesh?.AnimationSpeed ?? 1f;
            set { var m = Mesh; if (m != null) m.AnimationSpeed = value; }
        }

        public void RestartAnimation() => Mesh?.RestartAnimation();
        public void PauseAnimation() => Mesh?.PauseAnimation();
        public void ResumeAnimation() => Mesh?.ResumeAnimation();
        public void StopAnimation() => Mesh?.StopAnimation();

        /// <summary>Called by <see cref="FPSController.Update"/>: keeps placement sane and advances the animator.</summary>
        internal void Update(float dt)
        {
            var model = Model;
            if (model == null)
                return;

            if (model.LocalPosition.Y < BuriedY)
                model.LocalPosition = DefaultLocalPosition;

            Animator?.Advance(dt);
        }

        GraphNode? GetHead()
        {
            _owner.EnsureSetup();
            return _owner.GetCamera()?.Owner;
        }

        void Adopt(GraphNode model)
        {
            _model = model;

            // First-person mesh the player never sees lit: skipping shadows avoids an early skin pass.
            model.CastShadows = false;
            foreach (var n in ModelImporter.GetAllNodes(model))
                n.CastShadows = false;

            // The controller clocks the arms (Update), so the graph child walk must not advance it too.
            var anim = model.GetSkeletalMesh()?.Animator;
            if (anim != null)
                anim.ManualAdvance = true;
        }
    }
}
