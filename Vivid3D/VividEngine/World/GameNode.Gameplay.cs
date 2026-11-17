using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;
using Vivid3D.Core;

namespace Vivid3D.World
{
    /// <summary>Gameplay helpers: motion, recursive find, physics, attach, timers.</summary>
    public partial class GameNode
    {
        // ---- Recursive Find (Get* = direct; Find* = recursive) ----------------

        /// <summary>First descendant of type <typeparamref name="T"/> (depth-first), or null.</summary>
        public T? FindChild<T>() where T : GraphNode
        {
            foreach (var child in GraphChildren)
            {
                if (child is T match) return match;
                var nested = (child as GameNode)?.FindChild<T>() ?? FindChildIn<T>(child);
                if (nested != null) return nested;
            }
            return null;
        }

        private static T? FindChildIn<T>(GraphNode node) where T : GraphNode
        {
            foreach (var child in node.GraphChildren)
            {
                if (child is T match) return match;
                var nested = FindChildIn<T>(child);
                if (nested != null) return nested;
            }
            return null;
        }

        /// <summary>All descendants of type <typeparamref name="T"/>.</summary>
        public List<T> FindChildList<T>() where T : GraphNode
        {
            var list = new List<T>();
            CollectChildrenRecursive(this, list);
            return list;
        }

        private static void CollectChildrenRecursive<T>(GraphNode node, List<T> list) where T : GraphNode
        {
            foreach (var child in node.GraphChildren)
            {
                if (child is T match) list.Add(match);
                CollectChildrenRecursive(child, list);
            }
        }

        public GraphNode? FindChildByName(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            foreach (var child in GraphChildren)
            {
                if (string.Equals(child.Name, name, StringComparison.OrdinalIgnoreCase))
                    return child;
                var nested = (child as GameNode)?.FindChildByName(name);
                if (nested == null)
                {
                    nested = FindChildByNameIn(child, name);
                }
                if (nested != null) return nested;
            }
            return null;
        }

        private static GraphNode? FindChildByNameIn(GraphNode node, string name)
        {
            foreach (var child in node.GraphChildren)
            {
                if (string.Equals(child.Name, name, StringComparison.OrdinalIgnoreCase))
                    return child;
                var nested = FindChildByNameIn(child, name);
                if (nested != null) return nested;
            }
            return null;
        }

        /// <summary>First component of type T on this node or any descendant.</summary>
        public T? FindComponent<T>() where T : NodeComponent
        {
            var own = GetComponent<T>();
            if (own != null) return own;
            foreach (var child in GraphChildren)
            {
                if (child is GameNode gn)
                {
                    var found = gn.FindComponent<T>();
                    if (found != null) return found;
                }
                else
                {
                    var c = child.GetComponent<T>();
                    if (c != null) return c;
                }
            }
            return null;
        }

        public T GetOrAddComponent<T>() where T : NodeComponent, new()
        {
            var existing = GetComponent<T>();
            if (existing != null) return existing;
            return AddComponent<T>();
        }

        // ---- Motion ---------------------------------------------------------

        public void MoveToward(Vector3 worldTarget, float maxDistanceThisFrame)
        {
            if (maxDistanceThisFrame <= 0f) return;
            Vector3 delta = worldTarget - WorldPosition;
            float dist = delta.Length;
            if (dist < 1e-6f) return;
            float step = MathF.Min(dist, maxDistanceThisFrame);
            // Prefer world translation via LocalPosition when unparented; else bake through parent.
            Vector3 next = WorldPosition + delta * (step / dist);
            SetWorldPosition(next);
        }

        public void MoveAlong(Vector3 direction, float distance, TransformSpace space = TransformSpace.World)
        {
            if (distance == 0f) return;
            Vector3 worldDir = space == TransformSpace.Local
                ? TransformDirection(direction)
                : (direction.LengthSquared > 1e-12f ? direction.Normalized() : Vector3.Zero);
            if (worldDir.LengthSquared < 1e-12f) return;
            SetWorldPosition(WorldPosition + worldDir * distance);
        }

        public void RotateToward(Vector3 worldDirection, float maxRadiansThisFrame)
        {
            Vector3 target = worldDirection.LengthSquared > 1e-12f ? worldDirection.Normalized() : Vector3.Zero;
            if (target.LengthSquared < 1e-12f || maxRadiansThisFrame <= 0f) return;

            Vector3 current = Forward;
            float angle = GameMaths.AngleBetween(current, target);
            if (angle < 1e-5f) return;
            float t = MathF.Min(1f, maxRadiansThisFrame / angle);
            Vector3 blended = Vector3.Lerp(current, target, t);
            if (blended.LengthSquared < 1e-12f) return;
            FaceDirection(blended, TransformSpace.World);
        }

        public void SmoothLookAt(Vector3 worldTarget, float maxRadiansThisFrame)
        {
            Vector3 delta = worldTarget - WorldPosition;
            if (delta.LengthSquared < 1e-12f) return;
            RotateToward(delta, maxRadiansThisFrame);
        }

        public void Orbit(GraphNode target, float yawRadiansDelta, float distance, float height = 0f)
        {
            if (target == null) return;
            Vector3 center = target.WorldPosition + new Vector3(0, height, 0);
            Vector3 offset = WorldPosition - center;
            offset.Y = 0;
            if (offset.LengthSquared < 1e-6f)
                offset = -Vector3.UnitZ * distance;
            else
                offset = offset.Normalized() * distance;

            Quaternion yaw = Quaternion.FromAxisAngle(Vector3.UnitY, yawRadiansDelta);
            offset = Vector3.Transform(offset, yaw);
            SetWorldPosition(center + offset);
            LookAt(target.WorldPosition);
        }

        public void Follow(GraphNode target, Vector3 localOffset, float smoothing, float dt)
        {
            if (target == null) return;
            Vector3 desired = Vector3.TransformPosition(localOffset, target.WorldMatrix);
            SetWorldPosition(GameMaths.Damp(WorldPosition, desired, smoothing, dt));
        }

        public void SetWorldPosition(Vector3 worldPosition)
        {
            if (Parent is GraphNode parent)
            {
                Matrix4 inv = Matrix4.Invert(parent.WorldMatrix);
                LocalPosition = Vector3.TransformPosition(worldPosition, inv);
            }
            else
            {
                LocalPosition = worldPosition;
            }
            UpdateWorldTransform(Parent is GraphNode p ? p.WorldMatrix : Matrix4.Identity);
        }

        public void SnapToGround(float maxDistance = 1000f, float offset = 0f)
        {
            var hit = RayCastDown(maxDistance);
            if (!hit.Hit) return;
            SetWorldPosition(hit.Position + Vector3.UnitY * offset);
        }

        public bool IsGrounded(float probeDistance = 0.2f) =>
            RayCastDown(probeDistance).Hit;

        // ---- Attach / detach ------------------------------------------------

        public void AttachTo(GraphNode newParent, bool keepWorld = true)
        {
            if (newParent == null) return;
            if (Parent is GraphNode oldParent)
                oldParent.RemoveChild(this);
            else
                Graph?.Roots.Remove(this);

            newParent.AddChild(this, preserveWorldTransform: keepWorld);
        }

        public void Detach(bool keepWorld = true, bool addAsSceneRoot = true)
        {
            Vector3 worldPos = WorldPosition;
            Quaternion worldRot = WorldMatrix.ExtractRotation();
            var graph = Graph;

            if (Parent is GraphNode parent)
                parent.RemoveChild(this);
            else
                graph?.Roots.Remove(this);

            if (keepWorld)
            {
                LocalPosition = worldPos;
                LocalRotation = Matrix4.CreateFromQuaternion(worldRot);
            }

            if (addAsSceneRoot && graph != null && !graph.Roots.Contains(this))
                graph.AddRoot(this);
        }

        // ---- Physics (Jolt) -------------------------------------------------

        public Vector3 LinearVelocity
        {
            get
            {
                if (!TryGetBodyInterface(out var bi) || !PhysicsBodyID.HasValue)
                    return Vector3.Zero;
                try
                {
                    var v = bi.GetLinearVelocity(PhysicsBodyID.Value);
                    return new Vector3((float)v.X, (float)v.Y, (float)v.Z);
                }
                catch { return Vector3.Zero; }
            }
            set
            {
                if (!TryGetBodyInterface(out var bi) || !PhysicsBodyID.HasValue) return;
                try
                {
                    bi.SetLinearVelocity(PhysicsBodyID.Value, new System.Numerics.Vector3(value.X, value.Y, value.Z));
                }
                catch { /* binding may differ across Jolt versions */ }
            }
        }

        public Vector3 AngularVelocity
        {
            get
            {
                if (!TryGetBodyInterface(out var bi) || !PhysicsBodyID.HasValue)
                    return Vector3.Zero;
                try
                {
                    var v = bi.GetAngularVelocity(PhysicsBodyID.Value);
                    return new Vector3((float)v.X, (float)v.Y, (float)v.Z);
                }
                catch { return Vector3.Zero; }
            }
            set
            {
                if (!TryGetBodyInterface(out var bi) || !PhysicsBodyID.HasValue) return;
                try
                {
                    bi.SetAngularVelocity(PhysicsBodyID.Value, new System.Numerics.Vector3(value.X, value.Y, value.Z));
                }
                catch { /* binding may differ across Jolt versions */ }
            }
        }

        /// <summary>
        /// Make this node a free-floating spaceship body: a convex-hull dynamic body with no gravity and the given
        /// damping (0 = coasts forever), locked to the XZ plane (moves in X/Z, turns about Y). Safe to call before or
        /// during play: the body is rebuilt if it already exists, otherwise it is created with these settings on Play.
        /// </summary>
        public void EnableSpacePhysics(float mass, float linearDamping = 0f, float angularDamping = 0f)
        {
            PhysicsType = PhysicsType.Convex;
            PhysicsEnabled = true;
            IsStatic = false;
            MovementType = MovementType.Dynamic;
            if (mass > 0f)
                Mass = mass;
            PhysicsGravityScale = 0f;
            PhysicsLinearDamping = MathF.Max(0f, linearDamping);
            PhysicsAngularDamping = MathF.Max(0f, angularDamping);
            PhysicsPlanarXZ = true;
            Graph?.RebuildPhysicsBody(this);
        }

        /// <summary>
        /// Make this node a solid, immovable sphere (a planet): a static Jolt sphere body sized from the node's mesh
        /// bounds and world scale, so dynamic bodies (ships) collide with it and are knocked and spun by the contact.
        /// <paramref name="restitution"/> is the bounce, <paramref name="friction"/> the grip on a glancing hit.
        /// Call it once the mesh and scale are in place (e.g. on Play); the body is rebuilt if it already exists.
        /// </summary>
        public void EnableStaticSphereBody(float restitution = 0.2f, float friction = 0.3f)
        {
            EnableStaticSphereBody(restitution, friction, 0f);
        }

        /// <summary>
        /// Same, with the sphere's radius given in world units (<paramref name="radius"/> &gt; 0) instead of derived
        /// from the mesh. Use it when the model is nested under inner nodes that scale or rotate it, which the
        /// mesh-derived radius does not see (the ship then sinks into the planet).
        /// </summary>
        public void EnableStaticSphereBody(float restitution, float friction, float radius)
        {
            PhysicsBodyWorldY = null;
            EnableStaticSphereBodyCore(restitution, friction, radius);
        }

        /// <summary>
        /// Same, with the sphere's CENTRE placed at world height <paramref name="bodyWorldY"/> instead of this node's
        /// own Y. For a top-down game whose ships fly on one plane: a planet drawn below (or above) that plane needs its
        /// collision sphere centred on the plane, so the sphere's cross-section there is the full planet disc.
        /// </summary>
        public void EnableStaticSphereBody(float restitution, float friction, float radius, float bodyWorldY)
        {
            PhysicsBodyWorldY = bodyWorldY;
            EnableStaticSphereBodyCore(restitution, friction, radius);
        }

        private void EnableStaticSphereBodyCore(float restitution, float friction, float radius)
        {
            PhysicsType = PhysicsType.Sphere;
            PhysicsEnabled = true;
            IsStatic = true;
            Restitution = restitution;
            Friction = friction;
            PhysicsSphereRadius = radius;
            Graph?.RebuildPhysicsBody(this);
        }

        private GraphNode? _bankVisual;
        private Matrix4 _bankBase = Matrix4.Identity;

        /// <summary>
        /// Visual-only roll: tilt <paramref name="visual"/> (a child holding the ship's model) by
        /// <paramref name="angleRadians"/> about <paramref name="axis"/> given in THIS node's local space
        /// (right-hand rule: positive rolls a ship facing along the axis to its right). The physics body is untouched,
        /// so it works while the body is locked to yaw only. Pass 0 to put the visual back exactly as authored.
        /// </summary>
        public void SetBankRoll(GraphNode? visual, Vector3 axis, float angleRadians)
        {
            if (visual == null)
                return;
            if (!ReferenceEquals(visual, _bankVisual))
            {
                _bankVisual = visual;
                _bankBase = visual.LocalRotation;   // the authored rotation, before any roll
            }

            if (MathF.Abs(angleRadians) < 1e-5f)
            {
                visual.LocalRotation = _bankBase;
                return;
            }

            if (axis.LengthSquared < 1e-8f)
                axis = Vector3.UnitZ;
            axis.Normalize();
            // Row-vector convention: authored rotation first, then the roll in this node's space.
            visual.LocalRotation = _bankBase * Matrix4.CreateFromAxisAngle(axis, angleRadians);
        }

        /// <summary>Apply a linear impulse in world space.</summary>
        public void AddImpulse(Vector3 impulse) =>
            AddImpulse(impulse, TransformSpace.World);

        /// <summary>
        /// Apply a linear impulse.
        /// <see cref="TransformSpace.Local"/>: direction is in this node's local axes;
        /// <see cref="TransformSpace.World"/>: world axes as-is.
        /// </summary>
        public void AddImpulse(Vector3 impulse, TransformSpace space)
        {
            Vector3 world = ToWorldPhysicsVector(impulse, space);
            if (!TryGetBodyInterface(out var bi) || !PhysicsBodyID.HasValue) return;
            try
            {
                bi.AddImpulse(PhysicsBodyID.Value, new System.Numerics.Vector3(world.X, world.Y, world.Z));
            }
            catch { }
        }

        /// <summary>Force the physics body to Dynamic (used when picking up Carryables).</summary>
        public void ForceDynamicPhysics()
        {
            if (!TryGetBodyInterface(out var bi) || !PhysicsBodyID.HasValue) return;
            try
            {
                bi.SetMotionType(PhysicsBodyID.Value, JoltPhysicsSharp.MotionType.Dynamic, JoltPhysicsSharp.Activation.Activate);
            }
            catch { }
        }

        /// <summary>Physics-body rotation if available, otherwise world-matrix rotation.</summary>
        public Quaternion GetPhysicsRotation()
        {
            if (TryGetBodyInterface(out var bi) && PhysicsBodyID.HasValue)
            {
                try
                {
                    var q = bi.GetRotation(PhysicsBodyID.Value);
                    return new Quaternion(q.X, q.Y, q.Z, q.W);
                }
                catch { }
            }
            return WorldMatrix.ExtractRotation();
        }

        /// <summary>Apply a continuous force in world space.</summary>
        public void AddForce(Vector3 force) =>
            AddForce(force, TransformSpace.World);

        /// <summary>
        /// Apply a continuous force.
        /// <see cref="TransformSpace.Local"/>: direction is in this node's local axes;
        /// <see cref="TransformSpace.World"/>: world axes as-is.
        /// </summary>
        public void AddForce(Vector3 force, TransformSpace space)
        {
            Vector3 world = ToWorldPhysicsVector(force, space);
            if (!TryGetBodyInterface(out var bi) || !PhysicsBodyID.HasValue) return;
            try
            {
                bi.AddForce(PhysicsBodyID.Value, new System.Numerics.Vector3(world.X, world.Y, world.Z));
            }
            catch { }
        }

        /// <summary>Apply torque in world space.</summary>
        public void AddTorque(Vector3 torque) =>
            AddTorque(torque, TransformSpace.World);

        /// <summary>
        /// Apply torque.
        /// <see cref="TransformSpace.Local"/>: axis is in this node's local axes;
        /// <see cref="TransformSpace.World"/>: world axes as-is.
        /// </summary>
        public void AddTorque(Vector3 torque, TransformSpace space)
        {
            Vector3 world = ToWorldPhysicsVector(torque, space);
            if (!TryGetBodyInterface(out var bi) || !PhysicsBodyID.HasValue) return;
            try
            {
                bi.AddTorque(PhysicsBodyID.Value, new System.Numerics.Vector3(world.X, world.Y, world.Z));
            }
            catch { }
        }

        /// <summary>Apply an angular impulse in world space.</summary>
        public void AddAngularImpulse(Vector3 angularImpulse) =>
            AddAngularImpulse(angularImpulse, TransformSpace.World);

        /// <summary>
        /// Apply an angular impulse.
        /// <see cref="TransformSpace.Local"/>: axis is in this node's local axes;
        /// <see cref="TransformSpace.World"/>: world axes as-is.
        /// </summary>
        public void AddAngularImpulse(Vector3 angularImpulse, TransformSpace space)
        {
            Vector3 world = ToWorldPhysicsVector(angularImpulse, space);
            if (!TryGetBodyInterface(out var bi) || !PhysicsBodyID.HasValue) return;
            try
            {
                bi.AddAngularImpulse(PhysicsBodyID.Value, new System.Numerics.Vector3(world.X, world.Y, world.Z));
            }
            catch { }
        }

        /// <summary>
        /// Converts a physics vector to world space. Uses rotation only (no scale) so
        /// impulse/force magnitudes stay stable on scaled nodes.
        /// </summary>
        private Vector3 ToWorldPhysicsVector(Vector3 vector, TransformSpace space)
        {
            if (space == TransformSpace.World)
                return vector;
            // Preserve magnitude: rotate unit direction then scale back.
            float mag = vector.Length;
            if (mag < 1e-12f)
                return Vector3.Zero;
            Vector3 dir = TransformDirection(vector / mag);
            return dir * mag;
        }

        private bool TryGetBodyInterface(out JoltPhysicsSharp.BodyInterface bi)
        {
            bi = default!;
            var g = Graph ?? CurrentScene.Graph;
            if (g == null || g.BodyInterface.IsNull) return false;
            bi = g.BodyInterface;
            return true;
        }

        // ---- Timers (node-scoped convenience) -------------------------------

        public int InvokeAfter(float seconds, Action action) =>
            SceneScheduler.InvokeAfter(seconds, action);

        public int TweenTo(Vector3 worldTarget, float duration, Action? onComplete = null)
        {
            Vector3 start = WorldPosition;
            return SceneScheduler.Tween(duration, t =>
            {
                SetWorldPosition(Vector3.Lerp(start, worldTarget, t));
            }, onComplete, SceneScheduler.EaseInOutQuad);
        }

        public bool TryUseCooldown(string name, float seconds) =>
            SceneScheduler.TryUseCooldown($"{Name}.{name}", seconds);

        public bool IsOnCooldown(string name) =>
            SceneScheduler.IsOnCooldown($"{Name}.{name}");
    }
}
