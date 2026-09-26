using System;
using System.ComponentModel;
using System.Text.Json.Serialization;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>
    /// Local transform snapshot for a 3D <see cref="GraphNode"/> cinematic keyframe.
    /// Orientation is stored as a quaternion (<see cref="RotationQuat"/>) so playback
    /// never depends on unstable Euler decompositions near gimbal lock (e.g. pitch ±90°).
    /// </summary>
    public struct Cine3DNodePose
    {
        [Category("3D Node Pose")] public Vector3 Position { get; set; }

        /// <summary>
        /// Local orientation as quaternion XYZ + W. Source of truth for playback.
        /// Legacy keyframes may leave this at zero and use <see cref="EulerRotation"/> instead.
        /// </summary>
        [Category("3D Node Pose")] public Vector4 RotationQuat { get; set; }

        /// <summary>
        /// Legacy / inspector Euler (degrees). Prefer <see cref="RotationQuat"/> when non-zero.
        /// </summary>
        [Category("3D Node Pose")] public Vector3 EulerRotation { get; set; }

        [Category("3D Node Pose")] public Vector3 Scale { get; set; }

        [JsonIgnore]
        public bool HasRotationQuat
        {
            get
            {
                float s = MathF.Abs(RotationQuat.X) + MathF.Abs(RotationQuat.Y)
                        + MathF.Abs(RotationQuat.Z) + MathF.Abs(RotationQuat.W);
                return s > 1e-5f;
            }
        }

        public static Cine3DNodePose FromNode(GraphNode node)
        {
            Quaternion q = Quaternion.Normalize(node.LocalRotation.ExtractRotation());
            return new Cine3DNodePose
            {
                Position = node.LocalPosition,
                RotationQuat = new Vector4(q.X, q.Y, q.Z, q.W),
                EulerRotation = node.EulerRotation,
                Scale = node.LocalScale
            };
        }

        public void ApplyTo(GraphNode node)
        {
            node.LocalPosition = Position;
            node.LocalScale = Scale;
            // Apply via matrix so GraphNode refreshes Euler from the same orientation we interpolated.
            node.LocalRotation = Matrix4.CreateFromQuaternion(GetOrientation());

            Matrix4 parentWorld = node.Parent is GraphNode parent
                ? parent.WorldMatrix
                : Matrix4.Identity;
            node.UpdateWorldTransform(parentWorld);
        }

        /// <summary>
        /// Builds a local pose for <paramref name="target"/> that matches a world camera transform
        /// (used when recording from the editor viewport into a camera node).
        /// </summary>
        public static Cine3DNodePose FromWorldCamera(GraphNode target, GraphNode viewNode)
        {
            Matrix4 parentWorld = target.Parent is GraphNode parent
                ? parent.WorldMatrix
                : Matrix4.Identity;

            Matrix4 newWorld = Matrix4.CreateScale(target.LocalScale)
                * Matrix4.CreateFromQuaternion(viewNode.WorldMatrix.ExtractRotation())
                * Matrix4.CreateTranslation(viewNode.WorldPosition);
            Matrix4 newLocal = newWorld * Matrix4.Invert(parentWorld);

            Quaternion q = Quaternion.Normalize(newLocal.ExtractRotation());
            return new Cine3DNodePose
            {
                Position = newLocal.ExtractTranslation(),
                RotationQuat = new Vector4(q.X, q.Y, q.Z, q.W),
                EulerRotation = ExtractEulerDegrees(q),
                Scale = target.LocalScale
            };
        }

        public Quaternion GetOrientation()
        {
            if (HasRotationQuat)
            {
                var q = new Quaternion(RotationQuat.X, RotationQuat.Y, RotationQuat.Z, RotationQuat.W);
                float lenSq = q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W;
                if (lenSq > 1e-8f)
                    return Quaternion.Normalize(q);
            }

            return EulerDegreesToQuaternion(EulerRotation);
        }

        public void SetOrientation(Quaternion q)
        {
            q = Quaternion.Normalize(q);
            RotationQuat = new Vector4(q.X, q.Y, q.Z, q.W);
            EulerRotation = ExtractEulerDegrees(q);
        }

        public void SetOrientationFromEuler(Vector3 eulerDeg)
        {
            SetOrientation(EulerDegreesToQuaternion(eulerDeg));
        }

        /// <summary>Flip quaternion hemisphere to match <paramref name="reference"/> (shortest-path continuity).</summary>
        public void AlignHemisphereTo(Quaternion reference)
        {
            Quaternion q = GetOrientation();
            float dot = reference.X * q.X + reference.Y * q.Y + reference.Z * q.Z + reference.W * q.W;
            if (dot < 0f)
                SetOrientation(new Quaternion(-q.X, -q.Y, -q.Z, -q.W));
        }

        private static Vector3 ExtractEulerDegrees(Quaternion q)
        {
            Matrix4 m = Matrix4.CreateFromQuaternion(q);
            float pitch = MathF.Asin(Math.Clamp(-m.M32, -1f, 1f));
            float yaw, roll;
            if (MathF.Abs(m.M32) < 0.99999f)
            {
                yaw = MathF.Atan2(m.M31, m.M33);
                roll = MathF.Atan2(m.M12, m.M22);
            }
            else
            {
                yaw = MathF.Atan2(-m.M13, m.M11);
                roll = 0f;
            }

            return new Vector3(
                MathHelper.RadiansToDegrees(pitch),
                MathHelper.RadiansToDegrees(yaw),
                MathHelper.RadiansToDegrees(roll));
        }

        /// <summary>Same Rx * Ry * Rz (degrees) convention as <see cref="GraphNode.EulerRotation"/>.</summary>
        private static Quaternion EulerDegreesToQuaternion(Vector3 eulerDeg)
        {
            float pitch = MathHelper.DegreesToRadians(eulerDeg.X);
            float yaw = MathHelper.DegreesToRadians(eulerDeg.Y);
            float roll = MathHelper.DegreesToRadians(eulerDeg.Z);
            Matrix4 m = Matrix4.CreateRotationX(pitch)
                      * Matrix4.CreateRotationY(yaw)
                      * Matrix4.CreateRotationZ(roll);
            return Quaternion.Normalize(m.ExtractRotation());
        }

        public static Cine3DNodePose Lerp(Cine3DNodePose a, Cine3DNodePose b, float t, EasingType easing)
        {
            float e = Easing.Evaluate(easing, t);
            if (e <= 0f) return a;
            if (e >= 1f) return b;

            Quaternion qa = a.GetOrientation();
            Quaternion qb = b.GetOrientation();

            float dot = qa.X * qb.X + qa.Y * qb.Y + qa.Z * qb.Z + qa.W * qb.W;
            if (dot < 0f)
                qb = new Quaternion(-qb.X, -qb.Y, -qb.Z, -qb.W);

            Quaternion q = Quaternion.Slerp(qa, qb, e);
            q = Quaternion.Normalize(q);

            return new Cine3DNodePose
            {
                Position = a.Position + (b.Position - a.Position) * e,
                RotationQuat = new Vector4(q.X, q.Y, q.Z, q.W),
                EulerRotation = ExtractEulerDegrees(q),
                Scale = a.Scale + (b.Scale - a.Scale) * e
            };
        }
    }

    /// <summary>
    /// Inspector-friendly keyframe for <see cref="Cine3DNodeTrack"/>.
    /// </summary>
    public class Cine3DNodeKeyframe : CineKeyframe<Cine3DNodePose>
    {
        public Cine3DNodeKeyframe() { }
        public Cine3DNodeKeyframe(float time, Cine3DNodePose value, EasingType easing) : base(time, value, easing) { }

        [ShowInEditor]
        [Category("Keyframe Data")]
        public Vector3 Position
        {
            get => Value.Position;
            set { var v = Value; v.Position = value; Value = v; }
        }

        [ShowInEditor]
        [Category("Keyframe Data")]
        [Description("Local Euler degrees (converted to/from the stored quaternion).")]
        public Vector3 EulerRotation
        {
            get => Value.HasRotationQuat
                ? ExtractEulerForDisplay(Value.GetOrientation())
                : Value.EulerRotation;
            set
            {
                var v = Value;
                v.SetOrientationFromEuler(value);
                Value = v;
            }
        }

        [ShowInEditor]
        [Category("Keyframe Data")]
        public Vector3 Scale
        {
            get => Value.Scale;
            set { var v = Value; v.Scale = value; Value = v; }
        }

        private static Vector3 ExtractEulerForDisplay(Quaternion q)
        {
            Matrix4 m = Matrix4.CreateFromQuaternion(q);
            float pitch = MathF.Asin(Math.Clamp(-m.M32, -1f, 1f));
            float yaw, roll;
            if (MathF.Abs(m.M32) < 0.99999f)
            {
                yaw = MathF.Atan2(m.M31, m.M33);
                roll = MathF.Atan2(m.M12, m.M22);
            }
            else
            {
                yaw = MathF.Atan2(-m.M13, m.M11);
                roll = 0f;
            }

            return new Vector3(
                MathHelper.RadiansToDegrees(pitch),
                MathHelper.RadiansToDegrees(yaw),
                MathHelper.RadiansToDegrees(roll));
        }
    }

    /// <summary>
    /// Animates a 3D <see cref="GraphNode"/> local transform. When the node (or a child)
    /// owns a <see cref="CameraComponent"/> and <see cref="ActivateCamera"/> is true,
    /// playback activates that camera and restores the previous active camera on stop.
    /// </summary>
    public class Cine3DNodeTrack : CineTrack<Cine3DNodePose>
    {
        /// <summary>Scene node name resolved via <see cref="CinePlaybackContext.Graph"/> / <see cref="CurrentScene"/>.</summary>
        [ShowInEditor]
        [Category("3D Node")]
        public string NodeName { get; set; } = "Node";

        /// <summary>Preferred binding when Names collide or nodes are renamed.</summary>
        [ShowInEditor]
        [Category("3D Node")]
        [Description("StableId of the target GraphNode (preferred when Names collide).")]
        public string NodeStableId { get; set; } = "";

        /// <summary>
        /// When true, if the target node has a camera, make it the active game camera while this cinematic plays.
        /// </summary>
        [Category("Camera")]
        [Description("Activate this node's CameraComponent (or child camera) for the duration of playback.")]
        public bool ActivateCamera { get; set; } = true;

        private Cine3DNodePose _initialPose;
        private bool _hasInitialPose;
        private bool _didActivateCamera;
        private GraphNode? _cachedNode;
        private string? _cachedStableId;
        private string? _cachedName;

        public Cine3DNodeTrack()
        {
            Name = "3D Node Track";
            TrackColor = new Vector4(0.95f, 0.55f, 0.2f, 1.0f);
        }

        public override CineKeyframe<Cine3DNodePose> CreateKeyframe(float time, Cine3DNodePose value, EasingType easing = EasingType.Linear)
        {
            return new Cine3DNodeKeyframe(time, value, easing);
        }

        public override Cine3DNodePose Evaluate(float time)
        {
            if (Keyframes.Count == 0) return default;
            if (Keyframes.Count == 1) return Keyframes[0].Value;

            var (prevIdx, nextIdx) = FindBracket(time);
            if (prevIdx == -1) return Keyframes[nextIdx].Value;
            if (nextIdx == -1) return Keyframes[prevIdx].Value;

            var prev = Keyframes[prevIdx];
            var next = Keyframes[nextIdx];
            float t = (time - prev.Time) / (next.Time - prev.Time);
            return Cine3DNodePose.Lerp(prev.Value, next.Value, t, prev.Easing);
        }

        public override void Apply(float time, object? context = null)
        {
            if (!IsEnabled || IsMuted || Keyframes.Count == 0) return;

            GraphNode? node = ResolveNode(context);
            if (node == null) return;

            Evaluate(time).ApplyTo(node);

            if (!ActivateCamera)
                return;
            if (GameManager.ActiveCinematic?.HasAudibleCameraShotTrack() == true)
                return;

            CameraComponent? cam = FindCameraOnNode(node);
            if (cam == null)
                return;

            if (context is CinePlaybackContext playback)
            {
                if (!playback.Camera3DStashed)
                {
                    playback.SavedActiveCamera3D = playback.CaptureActiveCamera3D();
                    playback.Camera3DStashed = true;
                }
                playback.ApplyCinematicCameraOverride(cam);
            }
            else
            {
                CurrentScene.SetActiveCamera(cam);
            }
        }

        public override void OnPlaybackStart(object? context)
        {
            _didActivateCamera = false;
            _hasInitialPose = false;
            _cachedNode = null;

            GraphNode? node = ResolveNode(context);
            if (node != null)
            {
                _initialPose = Cine3DNodePose.FromNode(node);
                _hasInitialPose = true;
            }

            if (!ActivateCamera || !IsEnabled || IsMuted)
                return;

            // Director shot track owns ActivateCamera when present.
            if (GameManager.ActiveCinematic?.HasAudibleCameraShotTrack() == true)
                return;

            CameraComponent? cam = FindCameraOnNode(node);
            if (cam == null)
                return;

            var playback = context as CinePlaybackContext;
            if (playback != null)
            {
                if (!playback.Camera3DStashed)
                {
                    playback.SavedActiveCamera3D = playback.CaptureActiveCamera3D();
                    playback.Camera3DStashed = true;
                }

                playback.ApplyCinematicCameraOverride(cam);
            }
            else
            {
                CurrentScene.SetActiveCamera(cam);
            }

            _didActivateCamera = true;
        }

        public override void OnPlaybackStop(object? context)
        {
            // NestLevel is not decremented until after all nested OnPlaybackStop calls.
            // NestLevel > 1 / SuppressNestedPoseRestore ⇒ overlapping sibling nest still live.
            bool siblingNestStillPlaying =
                context is CinePlaybackContext nestCtx
                && (nestCtx.SuppressNestedPoseRestore || nestCtx.CinematicNestLevel > 1);

            if (!GameCine.CommittingFinalState && !siblingNestStillPlaying)
            {
                GraphNode? node = ResolveNode(context);
                if (_hasInitialPose && node != null)
                    _initialPose.ApplyTo(node);
            }

            // Nested cinematic clips restore poses only; the parent cinematic track
            // owns host-camera stash / restore so the next clip can start cleanly.
            if (context is CinePlaybackContext nested && nested.CinematicNestLevel > 0)
            {
                _didActivateCamera = false;
                _hasInitialPose = false;
                return;
            }

            if (context is CinePlaybackContext playback && playback.Camera3DStashed)
            {
                playback.RestoreHostCamera(playback.SavedActiveCamera3D);
            }

            _didActivateCamera = false;
            _hasInitialPose = false;
        }

        public void RecordKeyframe(float time, GraphNode node, float threshold = 0f, CameraComponent? viewportCamera = null)
        {
            Cine3DNodePose pose;

            if (viewportCamera?.Owner is GraphNode viewNode && FindCameraOnNode(node) != null)
            {
                pose = Cine3DNodePose.FromWorldCamera(node, viewNode);
                pose.ApplyTo(node);
            }
            else
            {
                pose = Cine3DNodePose.FromNode(node);
            }

            // Keep quaternion hemisphere continuous with the previous key so tiny gizmo
            // edits near pitch ±90° do not flip to the long arc on playback.
            if (Keyframes.Count > 0)
            {
                int prevIdx = -1;
                float best = float.MaxValue;
                for (int i = 0; i < Keyframes.Count; i++)
                {
                    float d = Math.Abs(Keyframes[i].Time - time);
                    if (d < best && Keyframes[i].Time <= time + 1e-4f)
                    {
                        best = d;
                        prevIdx = i;
                    }
                }
                if (prevIdx < 0)
                    prevIdx = 0;
                pose.AlignHemisphereTo(Keyframes[prevIdx].Value.GetOrientation());
            }

            AddKeyframe(time, pose, threshold);
        }

        public static Cine3DNodeTrack CreateForNode(GraphNode node)
        {
            // Skinned characters must animate ModelRoot — the GPU mesh follows that transform, not a mesh child.
            GraphNode target = CineSkeletalAnimTrack.ResolveTransformTarget(node);
            target.EnsureStableId();
            var track = new Cine3DNodeTrack
            {
                NodeStableId = target.StableId ?? "",
                NodeName = target.Name,
                Name = "3D Node: " + target.Name,
                ActivateCamera = FindCameraOnNode(target) != null
            };
            return track;
        }

        public GraphNode? ResolveNode(object? context)
        {
            if (_cachedNode != null &&
                string.Equals(_cachedStableId, NodeStableId, StringComparison.Ordinal) &&
                string.Equals(_cachedName, NodeName, StringComparison.OrdinalIgnoreCase))
            {
                return PromoteToModelRoot(_cachedNode);
            }

            GameGraph? graph = null;
            if (context is CinePlaybackContext playback)
                graph = playback.Graph;
            graph ??= CurrentScene.Graph;

            GraphNode? found = null;
            if (graph != null)
            {
                if (!string.IsNullOrWhiteSpace(NodeStableId))
                {
                    foreach (var root in graph.Roots)
                    {
                        found = FindByStableId(root, NodeStableId);
                        if (found != null) break;
                    }
                }

                if (found == null && !string.IsNullOrWhiteSpace(NodeName))
                {
                    foreach (var root in graph.Roots)
                    {
                        found = FindNodeByName(root, NodeName);
                        if (found != null) break;
                    }
                }
            }

            if (found == null && !string.IsNullOrWhiteSpace(NodeName))
                found = CurrentScene.FindNodeByName(NodeName);

            found = PromoteToModelRoot(found);
            _cachedNode = found;
            _cachedStableId = NodeStableId;
            _cachedName = NodeName;
            return found;
        }

        /// <summary>If this node is part of a skinned model, drive the ModelRoot (what rendering uses).</summary>
        private static GraphNode? PromoteToModelRoot(GraphNode? node)
        {
            if (node == null) return null;
            return CineSkeletalAnimTrack.FindModelRoot(node) ?? node;
        }

        private static GraphNode? FindByStableId(GraphNode node, string stableId)
        {
            if (string.Equals(node.StableId, stableId, StringComparison.Ordinal))
                return node;
            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                {
                    var found = FindByStableId(gn, stableId);
                    if (found != null) return found;
                }
            }
            return null;
        }

        private static GraphNode? FindNodeByName(GraphNode node, string name)
        {
            if (string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase))
                return node;
            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                {
                    var found = FindNodeByName(gn, name);
                    if (found != null) return found;
                }
            }
            return null;
        }

        /// <summary>Finds a CameraComponent on the node or any descendant (e.g. FPS Controller → FPS Camera).</summary>
        public static CameraComponent? FindCameraOnNode(GraphNode? node)
        {
            if (node == null) return null;

            var direct = node.GetComponent<CameraComponent>();
            if (direct != null) return direct;

            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                {
                    var cam = FindCameraOnNode(gn);
                    if (cam != null) return cam;
                }
            }

            return null;
        }
    }
}
