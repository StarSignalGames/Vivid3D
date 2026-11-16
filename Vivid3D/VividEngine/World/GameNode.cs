using Vivid3D.Core;
using Vivid3D.Draw;
using Vivid3D.UI;
using OpenTK.Mathematics;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

namespace Vivid3D.World
{
    /// <summary>A node in the game world that can hold a mesh, animation, and behaviour. It is the base for everything placed in a scene that the game controls.</summary>
    public partial class GameNode : GraphNode
    {
        private GraphNode? _meshRoot;

        public string? SkeletalMeshPath { get; private set; }
        public string? StaticMeshPath { get; private set; }
        public string? BlendSpacePath { get; private set; }

        /// <summary>
        /// When true, this node is treated as a player (local or multiplayer).
        /// Used by <see cref="NodeInteraction.ColliderForPlayer"/> for Entered/Left filtering.
        /// </summary>
        [ShowInEditor]
        [Category("General")]
        [Description("Marks this GameNode as a player (local or multiplayer).")]
        public bool IsPlayer { get; set; }

        public GameNode()
        {
            Name = "GameNode";
        }

        /// <summary>
        /// Virtual initialization method called when the scene starts or when dragged and dropped into the viewport.
        /// </summary>
        public virtual void OnInit()
        {
        }

        /// <summary>
        /// Called only when this node is created by dropping its script into the scene.
        /// Not called for scene load or for objects constructed in gameplay code.
        /// </summary>
        public virtual void OnPlacedInEditor()
        {
        }

        /// <summary>
        /// Called after a node dropped into the Scene View has been given its drop position (OnPlacedInEditor runs
        /// before that, so a position set there is overwritten). Lets a node snap or align itself, e.g. onto a
        /// game's play plane.
        /// </summary>
        public virtual void OnPositionedInEditor()
        {
        }

        /// <summary>First direct child of type <typeparamref name="T"/>, or null.</summary>
        public T? GetChild<T>() where T : GraphNode
        {
            foreach (var child in GraphChildren)
            {
                if (child is T t)
                    return t;
            }
            return null;
        }

        /// <summary>Every direct child of type <typeparamref name="T"/>.</summary>
        public List<T> GetChildList<T>() where T : GraphNode
        {
            var list = new List<T>();
            foreach (var child in GraphChildren)
            {
                if (child is T t)
                    list.Add(t);
            }
            return list;
        }

        /// <summary>First component of type <typeparamref name="T"/>, or null.</summary>
        /// <remarks>Same as <see cref="GraphNode.GetComponent{T}"/> — re-exposed for GameNode scripts.</remarks>
        public new T? GetComponent<T>() where T : NodeComponent =>
            base.GetComponent<T>();

        /// <summary>Every component of type <typeparamref name="T"/>.</summary>
        public List<T> GetComponentList<T>() where T : NodeComponent
        {
            var list = new List<T>();
            var children = Children;
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] is T t)
                    list.Add(t);
            }
            return list;
        }

        public override void Play()
        {
            bool wasPlaying = IsPlaying;
            if (!wasPlaying)
            {
                SaveState();
            }
            base.Play();
            if (!wasPlaying)
            {
                OnInit();
            }
        }

        public override void Stop()
        {
            bool wasPlaying = IsPlaying;
            base.Stop();
            if (wasPlaying)
            {
                RestoreState();
            }
        }

        public override void Update(float dt)
        {
            base.Update(dt);
        }

        // -------------------------------------------------------------------------
        // Transform helpers (local ↔ world)
        // -------------------------------------------------------------------------
        //
        // Space semantics (same as <see cref="TransformSpace"/> / <see cref="Move"/>):
        //   Local  — treat the input as local to this node; return world-space result.
        //   World  — treat the input as world-space; return local-space result.
        //

        /// <summary>
        /// Transforms a point (position) including rotation, scale, and translation.
        /// </summary>
        /// <param name="position">Point to transform.</param>
        /// <param name="space">
        /// <see cref="TransformSpace.Local"/>: local → world;
        /// <see cref="TransformSpace.World"/>: world → local.
        /// </param>
        public Vector3 TransformPosition(Vector3 position, TransformSpace space = TransformSpace.Local)
        {
            return space == TransformSpace.Local
                ? Vector3.TransformPosition(position, WorldMatrix)
                : Vector3.TransformPosition(position, InvertWorldMatrix());
        }

        /// <summary>
        /// Transforms a free vector (direction with scale, no translation).
        /// Non-uniform scale is applied; length is not preserved.
        /// </summary>
        public Vector3 TransformVector(Vector3 vector, TransformSpace space = TransformSpace.Local)
        {
            return space == TransformSpace.Local
                ? Vector3.TransformVector(vector, WorldMatrix)
                : Vector3.TransformVector(vector, InvertWorldMatrix());
        }

        /// <summary>
        /// Transforms a surface normal with the inverse-transpose of the basis
        /// (correct under non-uniform scale). Result is renormalized when possible.
        /// </summary>
        public Vector3 TransformNormal(Vector3 normal, TransformSpace space = TransformSpace.Local)
        {
            Vector3 n = space == TransformSpace.Local
                ? Vector3.TransformNormal(normal, WorldMatrix)
                : Vector3.TransformNormal(normal, InvertWorldMatrix());
            return SafeNormalize(n);
        }

        /// <summary>
        /// Transforms a direction using rotation only (scale and translation ignored).
        /// Length is preserved; result is renormalized when possible.
        /// </summary>
        public Vector3 TransformDirection(Vector3 direction, TransformSpace space = TransformSpace.Local)
        {
            Matrix4 rot = WorldRotation;
            Vector3 d = space == TransformSpace.Local
                ? Vector3.TransformVector(direction, rot)
                : Vector3.TransformVector(direction, Matrix4.Invert(rot));
            return SafeNormalize(d);
        }

        /// <summary>World-space point → this node's local space.</summary>
        public Vector3 InverseTransformPosition(Vector3 worldPosition) =>
            TransformPosition(worldPosition, TransformSpace.World);

        /// <summary>World-space vector → this node's local space (includes scale).</summary>
        public Vector3 InverseTransformVector(Vector3 worldVector) =>
            TransformVector(worldVector, TransformSpace.World);

        /// <summary>World-space normal → this node's local space.</summary>
        public Vector3 InverseTransformNormal(Vector3 worldNormal) =>
            TransformNormal(worldNormal, TransformSpace.World);

        /// <summary>World-space direction → this node's local space (rotation only).</summary>
        public Vector3 InverseTransformDirection(Vector3 worldDirection) =>
            TransformDirection(worldDirection, TransformSpace.World);

        /// <summary>
        /// Location of <paramref name="worldPosition"/> relative to this node.
        /// Local space returns the point in this node's coordinates (origin at the node);
        /// world space returns the world-space offset from this node.
        /// </summary>
        public Vector3 GetRelativePosition(Vector3 worldPosition, TransformSpace space = TransformSpace.Local)
        {
            return space == TransformSpace.Local
                ? InverseTransformPosition(worldPosition)
                : worldPosition - WorldPosition;
        }

        /// <summary>
        /// Direction from this node toward <paramref name="worldTarget"/>, in
        /// <paramref name="space"/>. Returns zero if the points coincide.
        /// </summary>
        public Vector3 GetDirectionTo(Vector3 worldTarget, TransformSpace space = TransformSpace.World)
        {
            Vector3 delta = worldTarget - WorldPosition;
            if (delta.LengthSquared < 1e-12f)
                return Vector3.Zero;
            Vector3 dir = SafeNormalize(delta);
            return space == TransformSpace.Local
                ? InverseTransformDirection(dir)
                : dir;
        }

        /// <summary>
        /// Distance from this node's world position to <paramref name="worldPosition"/>.
        /// </summary>
        public float GetDistanceTo(Vector3 worldPosition) =>
            (worldPosition - WorldPosition).Length;

        /// <summary>
        /// Squared distance from this node's world position to <paramref name="worldPosition"/>.
        /// </summary>
        public float GetDistanceSquaredTo(Vector3 worldPosition) =>
            (worldPosition - WorldPosition).LengthSquared;

        // -------------------------------------------------------------------------
        // Orientation helpers
        // -------------------------------------------------------------------------
        //
        // Node axes (world): Right = +X (Row0), Up = +Y (Row1), Forward = -Z (-Row2).
        // AlignToVector points local +Y along the given direction.
        //

        /// <summary>
        /// World-space up axis of this node (+Y).
        /// </summary>
        public Vector3 Up => WorldMatrix.Row1.Xyz;

        /// <summary>
        /// Rotates this node so its local <b>Y axis</b> points along <paramref name="direction"/>.
        /// Twist around Y is preserved from the current forward when possible.
        /// </summary>
        /// <param name="direction">Target direction for +Y.</param>
        /// <param name="space">
        /// <see cref="TransformSpace.World"/> (default): direction is world-space;
        /// <see cref="TransformSpace.Local"/>: direction is in this node's current local space.
        /// </param>
        public void AlignToVector(Vector3 direction, TransformSpace space = TransformSpace.World)
        {
            Vector3 worldDir = space == TransformSpace.Local
                ? TransformDirection(direction)
                : SafeNormalize(direction);
            if (worldDir.LengthSquared < 1e-12f)
                return;

            SetWorldRotation(RotationAligningAxis(Vector3.UnitY, worldDir, Forward));
        }

        /// <summary>
        /// Same as <see cref="AlignToVector(Vector3, TransformSpace)"/>, but uses
        /// <paramref name="twistReference"/> (world-space) to resolve roll around Y
        /// instead of the current forward.
        /// </summary>
        public void AlignToVector(Vector3 direction, Vector3 twistReference, TransformSpace space = TransformSpace.World)
        {
            Vector3 worldDir = space == TransformSpace.Local
                ? TransformDirection(direction)
                : SafeNormalize(direction);
            if (worldDir.LengthSquared < 1e-12f)
                return;

            Vector3 twist = space == TransformSpace.Local
                ? TransformDirection(twistReference)
                : SafeNormalize(twistReference);
            if (twist.LengthSquared < 1e-12f)
                twist = Forward;

            SetWorldRotation(RotationAligningAxis(Vector3.UnitY, worldDir, twist));
        }

        /// <summary>
        /// Points local +Y toward <paramref name="worldTarget"/> (from this node's position).
        /// </summary>
        public void AlignToPoint(Vector3 worldTarget)
        {
            Vector3 delta = worldTarget - WorldPosition;
            if (delta.LengthSquared < 1e-12f)
                return;
            AlignToVector(delta, TransformSpace.World);
        }

        /// <summary>
        /// Rotates this node so its <b>Forward</b> (−Z) points along <paramref name="direction"/>.
        /// Up is kept as close as possible to world +Y (or the current up if nearly parallel).
        /// </summary>
        public void FaceDirection(Vector3 direction, TransformSpace space = TransformSpace.World)
        {
            Vector3 worldDir = space == TransformSpace.Local
                ? TransformDirection(direction)
                : SafeNormalize(direction);
            if (worldDir.LengthSquared < 1e-12f)
                return;

            SetWorldRotation(RotationLookingAlongForward(worldDir, Vector3.UnitY));
        }

        /// <summary>
        /// Points <b>Forward</b> (−Z) at <paramref name="worldTarget"/>.
        /// </summary>
        public void LookAt(Vector3 worldTarget)
        {
            Vector3 delta = worldTarget - WorldPosition;
            if (delta.LengthSquared < 1e-12f)
                return;
            FaceDirection(delta, TransformSpace.World);
        }

        /// <summary>
        /// Points <b>Forward</b> at <paramref name="worldTarget"/>, using
        /// <paramref name="worldUp"/> as the preferred up hint for roll.
        /// </summary>
        public void LookAt(Vector3 worldTarget, Vector3 worldUp)
        {
            Vector3 delta = worldTarget - WorldPosition;
            if (delta.LengthSquared < 1e-12f)
                return;

            Vector3 forward = SafeNormalize(delta);
            Vector3 upHint = SafeNormalize(worldUp);
            if (upHint.LengthSquared < 1e-12f)
                upHint = Vector3.UnitY;

            SetWorldRotation(RotationLookingAlongForward(forward, upHint));
        }

        /// <summary>
        /// Aligns a chosen local axis to <paramref name="direction"/>.
        /// </summary>
        /// <param name="localAxis">Axis in local space (e.g. <see cref="Vector3.UnitY"/>).</param>
        /// <param name="direction">World-space direction that axis should point along.</param>
        /// <param name="twistReference">Optional world-space hint for roll (defaults to current forward).</param>
        public void AlignAxisToVector(Vector3 localAxis, Vector3 direction, Vector3? twistReference = null)
        {
            Vector3 axis = SafeNormalize(localAxis);
            Vector3 worldDir = SafeNormalize(direction);
            if (axis.LengthSquared < 1e-12f || worldDir.LengthSquared < 1e-12f)
                return;

            Vector3 twist = twistReference.HasValue
                ? SafeNormalize(twistReference.Value)
                : Forward;
            if (twist.LengthSquared < 1e-12f)
                twist = -Vector3.UnitZ;

            SetWorldRotation(RotationAligningAxis(axis, worldDir, twist));
        }

        /// <summary>
        /// Rotates this node in world space by <paramref name="radians"/> around
        /// <paramref name="worldAxis"/> (through the node's origin).
        /// </summary>
        public void RotateAround(Vector3 worldAxis, float radians)
        {
            Vector3 axis = SafeNormalize(worldAxis);
            if (axis.LengthSquared < 1e-12f || MathF.Abs(radians) < 1e-12f)
                return;

            Quaternion delta = Quaternion.FromAxisAngle(axis, radians);
            Quaternion current = WorldMatrix.ExtractRotation();
            SetWorldRotation((delta * current).Normalized());
        }

        /// <summary>
        /// Sets this node's world-space rotation from a quaternion (converts to local if parented).
        /// </summary>
        public void SetWorldRotation(Quaternion worldRotation)
        {
            worldRotation = worldRotation.Normalized();
            if (Parent is GraphNode parentNode)
            {
                Quaternion parentRot = parentNode.WorldMatrix.ExtractRotation();
                LocalRotation = Matrix4.CreateFromQuaternion((parentRot.Inverted() * worldRotation).Normalized());
            }
            else
            {
                LocalRotation = Matrix4.CreateFromQuaternion(worldRotation);
            }

            UpdateWorldTransform(Parent is GraphNode p ? p.WorldMatrix : Matrix4.Identity);
        }

        /// <summary>
        /// Sets this node's world-space rotation from a matrix's rotational part.
        /// </summary>
        public void SetWorldRotation(Matrix4 worldRotation) =>
            SetWorldRotation(worldRotation.ExtractRotation());

        /// <summary>
        /// Builds a world rotation that maps <paramref name="fromLocalAxis"/> onto
        /// <paramref name="toWorldDirection"/>, using <paramref name="twistHint"/> for roll.
        /// </summary>
        private static Quaternion RotationAligningAxis(Vector3 fromLocalAxis, Vector3 toWorldDirection, Vector3 twistHint)
        {
            Vector3 from = SafeNormalize(fromLocalAxis);
            Vector3 to = SafeNormalize(toWorldDirection);
            if (from.LengthSquared < 1e-12f || to.LengthSquared < 1e-12f)
                return Quaternion.Identity;

            // Rotation that takes `from` → `to`.
            Quaternion align = FromToRotation(from, to);

            // Orthonormal basis in world space with `to` as the aligned axis.
            // Map the rest of the local frame through `align`, then remove unwanted twist
            // by reconstructing from `to` + projected twist hint when aligning Y specifically
            // is the common case — general path: apply FromTo only (minimal twist).
            // Prefer an explicit twist when the aligned axis is (near) Y:
            if (Vector3.Dot(from, Vector3.UnitY) > 0.999f)
            {
                Vector3 up = to;
                Vector3 forwardHint = SafeNormalize(twistHint);
                if (forwardHint.LengthSquared < 1e-12f)
                    forwardHint = -Vector3.UnitZ;

                Vector3 projected = forwardHint - up * Vector3.Dot(forwardHint, up);
                if (projected.LengthSquared < 1e-8f)
                {
                    Vector3 alt = MathF.Abs(Vector3.Dot(up, Vector3.UnitX)) < 0.9f
                        ? Vector3.UnitX
                        : Vector3.UnitZ;
                    projected = alt - up * Vector3.Dot(alt, up);
                }

                Vector3 forward = SafeNormalize(projected);
                // Right-handed: Right = Forward × Up, Forward = Up × Right
                Vector3 right = SafeNormalize(Vector3.Cross(forward, up));
                forward = SafeNormalize(Vector3.Cross(up, right));
                return BasisToQuaternion(right, up, forward);
            }

            return align;
        }

        /// <summary>
        /// Builds a world rotation whose Forward (−Z) is <paramref name="forward"/>,
        /// with roll resolved against <paramref name="upHint"/>.
        /// </summary>
        private static Quaternion RotationLookingAlongForward(Vector3 forward, Vector3 upHint)
        {
            Vector3 fwd = SafeNormalize(forward);
            if (fwd.LengthSquared < 1e-12f)
                return Quaternion.Identity;

            Vector3 up = SafeNormalize(upHint);
            if (up.LengthSquared < 1e-12f)
                up = Vector3.UnitY;

            Vector3 right = Vector3.Cross(fwd, up); // Forward × Up? Wait: Right = Forward × Up
            // Cross(Forward, Up): Cross(-Z, Y) for default = +X. Cross(fwd, up) with fwd=+Z would be -X.
            // Our Forward is the look direction. Right = Cross(Forward, Up) in RH Y-up with Forward=-Z:
            // Cross(-Z, Y) = Cross((0,0,-1),(0,1,0)) = (1,0,0). So Right = Cross(Forward, Up).
            right = Vector3.Cross(fwd, up);
            if (right.LengthSquared < 1e-8f)
            {
                // forward || upHint — pick an alternate up
                Vector3 alt = MathF.Abs(Vector3.Dot(fwd, Vector3.UnitY)) < 0.9f
                    ? Vector3.UnitY
                    : Vector3.UnitX;
                right = Vector3.Cross(fwd, alt);
            }
            right = SafeNormalize(right);
            Vector3 trueUp = SafeNormalize(Vector3.Cross(right, fwd)); // Right × Forward = Up?
            // Cross(Right, Forward) = Cross(X, -Z) = Cross((1,0,0),(0,0,-1)) = (0,1,0) = Up. Yes.
            return BasisToQuaternion(right, trueUp, fwd);
        }

        private static Quaternion BasisToQuaternion(Vector3 right, Vector3 up, Vector3 forward)
        {
            // Rows: Right, Up, -Forward (matches GraphNode WorldMatrix convention).
            var m = new Matrix4(
                new Vector4(right, 0f),
                new Vector4(up, 0f),
                new Vector4(-forward, 0f),
                new Vector4(0f, 0f, 0f, 1f));
            return m.ExtractRotation().Normalized();
        }

        private static Quaternion FromToRotation(Vector3 from, Vector3 to)
        {
            from = SafeNormalize(from);
            to = SafeNormalize(to);
            float dot = Math.Clamp(Vector3.Dot(from, to), -1f, 1f);
            if (dot > 0.999999f)
                return Quaternion.Identity;
            if (dot < -0.999999f)
            {
                Vector3 axis = Vector3.Cross(Vector3.UnitX, from);
                if (axis.LengthSquared < 1e-8f)
                    axis = Vector3.Cross(Vector3.UnitY, from);
                return Quaternion.FromAxisAngle(SafeNormalize(axis), MathF.PI);
            }

            Vector3 rotAxis = SafeNormalize(Vector3.Cross(from, to));
            float angle = MathF.Acos(dot);
            return Quaternion.FromAxisAngle(rotAxis, angle);
        }

        private Matrix4 InvertWorldMatrix() => Matrix4.Invert(WorldMatrix);

        private static Vector3 SafeNormalize(Vector3 v)
        {
            float lenSq = v.LengthSquared;
            if (lenSq < 1e-12f)
                return Vector3.Zero;
            return v * (1f / MathF.Sqrt(lenSq));
        }

        // -------------------------------------------------------------------------
        // Raycasts (ignore this node's mesh subtree at the scene level)
        // -------------------------------------------------------------------------

        private IEnumerable<GraphNode> SelfIgnoreList => new GraphNode[] { this };

        /// <summary>
        /// Cast from this node's world position along <paramref name="direction"/>.
        /// <see cref="TransformSpace.Local"/> treats direction in local axes;
        /// <see cref="TransformSpace.World"/> uses world axes as-is.
        /// Own meshes / child meshes are ignored.
        /// </summary>
        public RayCastHit RayCast(Vector3 direction, float maxDistance, TransformSpace space = TransformSpace.Local)
        {
            Vector3 worldDir = space == TransformSpace.Local
                ? TransformDirection(direction)
                : SafeNormalize(direction);
            if (worldDir.LengthSquared < 1e-12f || maxDistance <= 0f)
                return RayCastHit.Miss;

            Vector3 from = WorldPosition;
            Vector3 to = from + worldDir * maxDistance;
            return SceneRayCast(from, to);
        }

        /// <summary>Cast from this node to a world-space end point (ignores self).</summary>
        public RayCastHit RayCastTo(Vector3 worldEnd) =>
            SceneRayCast(WorldPosition, worldEnd);

        /// <summary>Cast from this node toward another node's position (ignores self).</summary>
        public RayCastHit RayCastTo(GraphNode target)
        {
            if (target == null)
                return RayCastHit.Miss;
            return RayCastTo(target.WorldPosition);
        }

        /// <summary>
        /// Cast along local +Y (up) — useful after <see cref="AlignToVector"/>.
        /// </summary>
        public RayCastHit RayCastUp(float maxDistance) =>
            RayCast(Vector3.UnitY, maxDistance, TransformSpace.Local);

        /// <summary>Cast along local Forward (−Z).</summary>
        public RayCastHit RayCastForward(float maxDistance) =>
            RayCast(-Vector3.UnitZ, maxDistance, TransformSpace.Local);

        /// <summary>Cast along world +Y from this node.</summary>
        public RayCastHit RayCastWorldUp(float maxDistance) =>
            RayCast(Vector3.UnitY, maxDistance, TransformSpace.World);

        /// <summary>Cast along world −Y (down) from this node — ground probes, etc.</summary>
        public RayCastHit RayCastDown(float maxDistance) =>
            RayCast(-Vector3.UnitY, maxDistance, TransformSpace.World);

        /// <summary>
        /// Sphere-style probe: cast in <paramref name="direction"/> and also report whether
        /// anything is within <paramref name="maxDistance"/> (same as <see cref="RayCast"/>).
        /// </summary>
        public bool RayCast(Vector3 direction, float maxDistance, out RayCastHit hit, TransformSpace space = TransformSpace.Local)
        {
            hit = RayCast(direction, maxDistance, space);
            return hit.Hit;
        }

        private RayCastHit SceneRayCast(Vector3 from, Vector3 to)
        {
            GameGraph? graph = Graph ?? CurrentScene.Graph;
            if (graph == null)
                return RayCastHit.Miss;
            // Gameplay probes (grounded, LOS, snap) must not rebuild skeletal pick caches —
            // GameplayStatic: scene meshes via ScenePick (no skeletal refresh). Editor mouse pick uses EditorPick.
            return graph.RayCast(from, to, onlyGizmos: false, SelfIgnoreList, ignoreSubtrees: true, RayCastQuery.GameplayStatic);
        }

        /// <summary>
        /// Loads a static mesh from the given path using the ResourceManager and attaches it.
        /// </summary>
        /// <param name="path">The relative path to the static mesh file.</param>
        public void SetStaticMesh(string path)
        {
            StaticMeshPath = ResourceManager.NormalizePath(path);
            TryAdoptExistingMeshRoot();
            if (_meshRoot != null) return;

            var model = ResourceManager.LoadModel(path);
            if (model != null && model.RootNode != null)
            {
                _meshRoot = model.RootNode;
                ApplyAuthoredRenderFlagsToMeshRoot(_meshRoot);
                AddChild(_meshRoot);
            }
        }

        /// <summary>
        /// Loads a skeletal mesh from the given path using the ResourceManager and attaches it.
        /// </summary>
        /// <param name="path">The relative path to the skeletal mesh file.</param>
        public void SetSkeletalMesh(string path)
        {
            SkeletalMeshPath = ResourceManager.NormalizePath(path);
            TryAdoptExistingMeshRoot();
            if (_meshRoot != null)
            {
                // Mesh already adopted (e.g. after load) — keep MovementType/RenderKind in sync.
                ApplyAuthoredRenderFlagsToMeshRoot(_meshRoot);
                return;
            }

            var model = ResourceManager.LoadModel(path);
            if (model != null && model.RootNode != null)
            {
                _meshRoot = model.RootNode;
                ApplyAuthoredRenderFlagsToMeshRoot(_meshRoot);
                AddChild(_meshRoot);
            }
        }

        /// <summary>
        /// Runtime mesh trees are not scene-serialized; copy GameNode flags onto the mesh so
        /// ECS shadows / MovementType match what the user set on the character.
        /// </summary>
        private void ApplyAuthoredRenderFlagsToMeshRoot(GraphNode meshRoot)
        {
            meshRoot.RenderKind = RenderKind;
            meshRoot.UseODO = UseODO;
            meshRoot.EnvironmentMapping = EnvironmentMapping;
            meshRoot.CastShadows = CastShadows;
            meshRoot.SetMovementType(MovementType, bubbleToGameNode: false);
        }

        /// <summary>
        /// Target 2D sample position in the active blend space (0,0 = idle center).
        /// The component eases the actual sample toward this value each frame.
        /// </summary>
        public Vector2 BlendSpaceCoord
        {
            get => GetComponent<BlendSpaceComponent>()?.TargetSamplePosition ?? Vector2.Zero;
            set
            {
                var comp = GetComponent<BlendSpaceComponent>();
                if (comp != null)
                    comp.TargetSamplePosition = value;
            }
        }

        /// <summary>
        /// Current smoothed blend-space sample position (may lag behind <see cref="BlendSpaceCoord"/>).
        /// </summary>
        public Vector2 BlendSpaceCoordCurrent
        {
            get => GetComponent<BlendSpaceComponent>()?.SamplePosition ?? Vector2.Zero;
        }

        /// <summary>
        /// Loads a blend space JSON asset and applies it to the attached skeletal mesh.
        /// Call <see cref="SetSkeletalMesh"/> first.
        /// </summary>
        public bool SetBlendSpace(string blendSpacePath)
        {
            BlendSpacePath = ResourceManager.NormalizePath(blendSpacePath);
            TryAdoptExistingMeshRoot();
            if (_meshRoot == null)
            {
                Console.WriteLine("[GameNode] SetBlendSpace: call SetSkeletalMesh first.");
                return false;
            }

            var comp = GetComponent<BlendSpaceComponent>() ?? AddComponent<BlendSpaceComponent>();
            return comp.Load(BlendSpacePath, _meshRoot);
        }

        /// <summary>
        /// Reconnects runtime mesh and blend space after scene load (editor + play).
        /// </summary>
        internal virtual void RestoreAfterSceneLoad()
        {
            TryAdoptExistingMeshRoot();
            EnsureRuntimeMeshLoaded();
            // Mesh may already exist (adopted) — EnsureRuntimeMeshLoaded skips SetSkeletalMesh,
            // so always push authored MovementType / RenderKind onto the runtime tree.
            if (_meshRoot != null)
                ApplyAuthoredRenderFlagsToMeshRoot(_meshRoot);
            SetupSkeletalHierarchy();
            RebindBlendSpaceIfNeeded();
        }

        private void SetupSkeletalHierarchy()
        {
            if (_meshRoot == null)
                return;

            Skeleton? skeleton = null;
            foreach (var node in ModelImporter.GetAllNodes(_meshRoot))
            {
                foreach (var comp in node.Components)
                {
                    if (comp is SkeletalMeshComponent sk && sk.Skeleton != null)
                    {
                        skeleton = sk.Skeleton;
                        break;
                    }
                }
                if (skeleton != null)
                    break;
            }

            if (skeleton == null)
                return;

            var animator = _meshRoot.GetComponent<AnimatorComponent>();
            var setupModel = new ImportedModel
            {
                RootNode = _meshRoot,
                Skeleton = skeleton
            };
            if (animator != null)
                setupModel.Animations.AddRange(animator.Animations);

            ModelImporter.PostLoadSetup(setupModel);
        }

        internal void ApplyScenePaths(string? skeletalMeshPath, string? staticMeshPath, string? blendSpacePath)
        {
            if (!string.IsNullOrEmpty(skeletalMeshPath))
                SkeletalMeshPath = ResourceManager.NormalizePath(skeletalMeshPath);
            if (!string.IsNullOrEmpty(staticMeshPath))
                StaticMeshPath = ResourceManager.NormalizePath(staticMeshPath);
            if (!string.IsNullOrEmpty(blendSpacePath))
                BlendSpacePath = ResourceManager.NormalizePath(blendSpacePath);
        }

        /// <summary>
        /// True when this node can rebuild its model from a mesh path on load. Only then is the imported tree left
        /// out of the scene file; a model parented by hand (no path) has nothing to rebuild it from and must be saved
        /// as ordinary children, otherwise the play snapshot / save / stop-reload silently drops it.
        /// </summary>
        private bool MeshRootIsReloadable =>
            !string.IsNullOrEmpty(StaticMeshPath) || !string.IsNullOrEmpty(SkeletalMeshPath);

        internal bool ShouldSkipSerializingChild(GraphNode child)
        {
            if (!MeshRootIsReloadable)
                return false;
            if (_meshRoot != null)
                return child == _meshRoot;
            return IsLikelyRuntimeMeshRoot(child);
        }

        /// <summary>
        /// RenderKind to persist on the GameNode. Imported mesh trees are not serialized, so the
        /// kind the user set on the mesh (or a skipped runtime mesh root) is the value that matters.
        /// </summary>
        internal RenderKind GetSerializedRenderKind()
        {
            var mesh = GetRuntimeMeshRootForSerialize();
            return mesh != null ? mesh.RenderKind : RenderKind;
        }

        /// <summary>
        /// MovementType to persist. Prefer Dynamic if either the GameNode or its runtime mesh
        /// was marked Dynamic (mesh trees are skipped on save).
        /// </summary>
        internal MovementType GetSerializedMovementType()
        {
            MovementType resolved = MovementType;
            if (resolved != MovementType.Dynamic)
            {
                var mesh = GetRuntimeMeshRootForSerialize();
                if (mesh != null && mesh.MovementType == MovementType.Dynamic)
                    resolved = MovementType.Dynamic;
                else if (_meshRoot != null)
                {
                    foreach (var n in ModelImporter.GetAllNodes(_meshRoot))
                    {
                        if (n.MovementType == MovementType.Dynamic)
                        {
                            resolved = MovementType.Dynamic;
                            break;
                        }
                    }
                }
            }

            // Keep the GameNode field in sync so reloads / ApplyAuthoredRenderFlags don't wipe Dynamic.
            if (resolved == MovementType.Dynamic && MovementType != MovementType.Dynamic)
                SetMovementType(MovementType.Dynamic, bubbleToGameNode: false);

            return resolved;
        }

        /// <summary>
        /// Per-node RenderKind under the runtime mesh, only when the tree is mixed.
        /// Uniform trees are covered by <see cref="GetSerializedRenderKind"/>.
        /// </summary>
        internal Dictionary<string, string>? CollectMeshRenderKindsForSerialize()
        {
            var mesh = GetRuntimeMeshRootForSerialize();
            if (mesh == null)
                return null;

            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var n in ModelImporter.GetAllNodes(mesh))
            {
                string path = ReferenceEquals(n, mesh) ? "" : BuildPathRelativeTo(n, mesh);
                dict[path] = n.RenderKind.ToString();
            }

            string? first = null;
            foreach (var kind in dict.Values)
            {
                if (first == null)
                {
                    first = kind;
                    continue;
                }
                if (!string.Equals(first, kind, StringComparison.Ordinal))
                    return dict;
            }

            return null;
        }

        internal void ApplyMeshRenderKinds(Dictionary<string, string>? kinds)
        {
            if (kinds == null || kinds.Count == 0)
                return;

            TryAdoptExistingMeshRoot();
            EnsureRuntimeMeshLoaded();
            if (_meshRoot == null)
                return;

            foreach (var kv in kinds.OrderBy(k => CountPathSegments(k.Key)))
            {
                GraphNode? target = string.IsNullOrEmpty(kv.Key)
                    ? _meshRoot
                    : ResolvePathUnderMeshRoot(kv.Key);
                if (target == null)
                    continue;
                if (Enum.TryParse<RenderKind>(kv.Value, out var kind))
                    target.RenderKind = kind;
            }
        }

        private GraphNode? GetRuntimeMeshRootForSerialize()
        {
            if (_meshRoot != null)
                return _meshRoot;

            foreach (var child in GraphChildren)
            {
                if (IsLikelyRuntimeMeshRoot(child))
                    return child;
            }

            return null;
        }

        private static int CountPathSegments(string path)
        {
            if (string.IsNullOrEmpty(path))
                return 0;
            int count = 1;
            foreach (char c in path)
            {
                if (c == '/')
                    count++;
            }
            return count;
        }

        /// <summary>
        /// User-authored nodes under the runtime mesh (Particle FX, sounds, etc.) that must
        /// survive scene save even though the mesh root itself is not serialized.
        /// </summary>
        internal List<(string ParentPath, GraphNode Attachment)> CollectMeshAttachmentsForSerialize()
        {
            var result = new List<(string, GraphNode)>();
            // When the model tree is saved as ordinary children, its attachments are saved with it.
            if (_meshRoot == null || !MeshRootIsReloadable)
                return result;

            foreach (var node in ModelImporter.GetAllNodes(_meshRoot))
            {
                if (ReferenceEquals(node, _meshRoot))
                    continue;
                if (!IsSerializableMeshAttachment(node))
                    continue;

                // Nested under another attachment — saved with that attachment's Children.
                if (node.Parent is GraphNode parentAtt && IsSerializableMeshAttachment(parentAtt))
                    continue;

                string parentPath = "";
                if (node.Parent is GraphNode parent && !ReferenceEquals(parent, _meshRoot))
                    parentPath = BuildPathRelativeToMeshRoot(parent);

                result.Add((parentPath, node));
            }

            return result;
        }

        /// <summary>Reparent <paramref name="attachment"/> under the mesh root (or a path beneath it).</summary>
        internal void AttachUnderMeshRoot(string parentPath, GraphNode attachment)
        {
            if (attachment == null)
                return;

            TryAdoptExistingMeshRoot();
            EnsureRuntimeMeshLoaded();
            if (_meshRoot == null)
            {
                AddChild(attachment);
                return;
            }

            GraphNode parent = ResolvePathUnderMeshRoot(parentPath) ?? _meshRoot;
            parent.AddChild(attachment);
        }

        private string BuildPathRelativeToMeshRoot(GraphNode node)
            => BuildPathRelativeTo(node, _meshRoot);

        private static string BuildPathRelativeTo(GraphNode node, GraphNode? root)
        {
            var parts = new List<string>();
            GraphNode? n = node;
            while (n != null && !ReferenceEquals(n, root))
            {
                parts.Add(n.Name);
                n = n.Parent as GraphNode;
            }

            parts.Reverse();
            return string.Join("/", parts);
        }

        private GraphNode? ResolvePathUnderMeshRoot(string parentPath)
        {
            if (_meshRoot == null)
                return null;
            if (string.IsNullOrWhiteSpace(parentPath))
                return _meshRoot;

            GraphNode current = _meshRoot;
            foreach (string segment in parentPath.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                GraphNode? next = current.GraphChildren
                    .FirstOrDefault(c => string.Equals(c.Name, segment, StringComparison.Ordinal));
                if (next == null)
                    return _meshRoot;
                current = next;
            }

            return current;
        }

        private static bool IsSerializableMeshAttachment(GraphNode node)
        {
            if (node is ParticleFXNode)
                return true;
            if (node is SoundNode)
                return true;
            return false;
        }

        private void TryAdoptExistingMeshRoot()
        {
            if (_meshRoot != null) return;

            GraphNode? candidate = null;
            foreach (var child in GraphChildren.ToList())
            {
                if (!IsLikelyRuntimeMeshRoot(child))
                    continue;

                if (candidate == null)
                    candidate = child;
                else
                    RemoveChild(child);
            }

            _meshRoot = candidate;
        }

        private void EnsureRuntimeMeshLoaded()
        {
            if (_meshRoot != null)
                return;

            if (!string.IsNullOrEmpty(SkeletalMeshPath))
                SetSkeletalMesh(SkeletalMeshPath);
            else if (!string.IsNullOrEmpty(StaticMeshPath))
                SetStaticMesh(StaticMeshPath);
        }

        /// <summary>
        /// True for an imported model tree under a GameNode (FBX/etc.), not authored
        /// scene children. Procedural cubes and nested GameNodes used to match because
        /// they carry <see cref="StaticMeshComponent"/> — adopt then deleted every
        /// sibling after the first (rl_movechildren / foreach_scan lost 5 of 6 kids).
        /// </summary>
        private static bool IsLikelyRuntimeMeshRoot(GraphNode child)
        {
            if (child.ProceduralPrimitive != ProceduralPrimitiveType.None)
                return false;
            // Nested GameNode / RlGameNode are gameplay nodes, never the import mesh root.
            if (child is GameNode)
                return false;

            bool hasSkeletal = false;
            bool hasStatic = false;
            foreach (var node in ModelImporter.GetAllNodes(child))
            {
                if (node.GetComponent<SkeletalMeshComponent>() != null)
                    hasSkeletal = true;
                if (node.GetComponent<StaticMeshComponent>() != null)
                    hasStatic = true;
            }

            return hasSkeletal || hasStatic;
        }

        private void RebindBlendSpaceIfNeeded()
        {
            if (_meshRoot == null || string.IsNullOrEmpty(BlendSpacePath))
                return;

            var comp = GetComponent<BlendSpaceComponent>() ?? AddComponent<BlendSpaceComponent>();
            if (comp.IsLoaded)
                return;

            Vector2 savedTarget = comp.TargetSamplePosition;
            Vector2 savedSample = comp.SamplePosition;
            comp.Load(BlendSpacePath, _meshRoot);
            comp.TargetSamplePosition = savedTarget;
            comp.SamplePosition = savedSample;
        }

        /// <summary>
        /// Clears the previously loaded mesh root if it exists.
        /// </summary>
        private void ClearMeshRoot()
        {
            if (_meshRoot != null)
            {
                RemoveChild(_meshRoot);
                _meshRoot = null;
            }
        }
    }
}
