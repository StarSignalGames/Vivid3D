using System;
using System.Collections.Generic;
using JoltPhysicsSharp;
using Vivid3D.Draw;
using OpenTK.Mathematics;
using NVec3 = System.Numerics.Vector3;

namespace Vivid3D.World
{
    /// <summary>
    /// Wheeled vehicles: a node whose <see cref="GraphNode.PhysicsType"/> is <see cref="PhysicsType.Vehicle"/> becomes a
    /// Jolt <see cref="VehicleConstraint"/> (wheel raycasts, suspension, engine, gearbox, differentials) on Play. Nothing
    /// is set up by hand: the chassis shape, the wheels (their position, radius and width) and the drivetrain come from
    /// the node's own hierarchy and its Vehicle settings (see GraphNode.Vehicle.cs for the naming rules).
    ///
    /// Per physics step: <see cref="PreStepVehicles"/> hands the node's VehicleThrottle / Steer / Brake / HandBrake to
    /// Jolt's controller; after the step <see cref="PostStepVehicles"/> reads speed / rpm / gear back and moves each wheel
    /// pivot (suspension travel + steering) and wheel mesh (spin) to where Jolt says the wheel is.
    /// </summary>
    public partial class GameGraph
    {
        /// <summary>Mass (kg) of a vehicle whose Weight is 0.</summary>
        internal const float DefaultVehicleMass = 1500f;

        /// <summary>+1 when SetDriverInput's "right" turns the vehicle to its right (forward is -Z, right is +X).</summary>
        private const float VehicleSteerSign = 1f;

        /// <summary>Seconds of released controls before the coast braking starts.</summary>
        private const float CoastDelaySeconds = 0.1f;

        /// <summary>Seconds of released controls before a (nearly) stopped vehicle is held with a full brake.</summary>
        private const float HoldDelaySeconds = 0.3f;

        private readonly Dictionary<GraphNode, VehicleRuntime> _vehicles = new();

        private sealed class WheelRig
        {
            public GraphNode Pivot = null!;
            /// <summary>The spinning child of the pivot; null when the pivot itself is the wheel.</summary>
            public GraphNode? Mesh;
            /// <summary>Pivot's rest orientation + scale relative to the vehicle body (no translation).</summary>
            public Matrix4 PivotLinear;
            /// <summary>Inverse of the pivot parent's rest transform relative to the vehicle body.</summary>
            public Matrix4 ParentRelInverse;
            /// <summary>The wheel mesh's rest local transform under the pivot.</summary>
            public Matrix4 MeshRestLocal;
            public Matrix4 PivotLinearInverse;
        }

        private sealed class VehicleRuntime
        {
            public GraphNode Node = null!;
            public BodyID Body;
            public VehicleConstraint Constraint = null!;
            public WheeledVehicleController Controller = null!;
            public VehicleCollisionTester Tester = null!;
            public VehicleConstraintSettings ConstraintSettings = null!;
            public WheeledVehicleControllerSettings ControllerSettings = null!;
            public WheelSettingsWV[] WheelSettings = Array.Empty<WheelSettingsWV>();
            public WheelRig[] Wheels = Array.Empty<WheelRig>();
            /// <summary>Seconds with no throttle / brake / handbrake input in a row (the automatic braking waits for it).</summary>
            public float IdleSeconds;
        }

        // ------------------------------------------------------------------ finding the wheels

        private static bool NameHas(GraphNode n, string part) =>
            !string.IsNullOrEmpty(part) && n.Name != null && n.Name.Contains(part, StringComparison.OrdinalIgnoreCase);

        /// <summary>The (pivot, wheel mesh) pairs under a vehicle node, in scene order. A wheel node with no pivot is returned as its own pivot.</summary>
        private static List<(GraphNode pivot, GraphNode? mesh)> FindVehicleWheels(GraphNode vehicle)
        {
            var found = new List<(GraphNode, GraphNode?)>();
            void Walk(GraphNode n)
            {
                foreach (GraphNode child in n.GraphChildren)
                {
                    if (child is NodeComponent)
                        continue;
                    if (NameHas(child, vehicle.VehicleWheelPivotName))
                    {
                        GraphNode? mesh = null;
                        foreach (GraphNode c in child.GraphChildren)
                        {
                            if (NameHas(c, vehicle.VehicleWheelName)) { mesh = c; break; }
                        }
                        found.Add((child, mesh));
                        continue;   // everything under a pivot belongs to the wheel
                    }
                    if (NameHas(child, vehicle.VehicleWheelName))
                    {
                        found.Add((child, null));
                        continue;
                    }
                    Walk(child);
                }
            }
            Walk(vehicle);
            return found;
        }

        private void CollectVerticesExcluding(GraphNode node, Matrix4 invRigid, List<NVec3> points, int stride, HashSet<GraphNode> exclude)
        {
            if (exclude.Contains(node) || !GraphNode.IsEffectivelyVisible(node))
                return;
            CollectVerticesOfNode(node, invRigid, points, stride);
            foreach (GraphNode child in node.GraphChildren)
                CollectVerticesExcluding(child, invRigid, points, stride, exclude);
        }

        private static void CollectVerticesOfNode(GraphNode node, Matrix4 invRigid, List<NVec3> points, int stride)
        {
            int step = Math.Max(1, stride);
            foreach (NodeComponent component in node.Components)
            {
                if (!component.IsEnabled)
                    continue;
                Mesh? mesh = component is StaticMeshComponent sm ? sm.Mesh : component is SkeletalMeshComponent sk ? sk.Mesh : null;
                if (mesh?.Vertices == null)
                    continue;
                Matrix4 world = node.WorldMatrix;
                Vertex[] vertices = mesh.Vertices;
                for (int i = 0; i < vertices.Length; i += step)
                {
                    Vector3 p = Vector3.TransformPosition(Vector3.TransformPosition(vertices[i].Position, world), invRigid);
                    points.Add(new NVec3(p.X, p.Y, p.Z));
                }
            }
        }

        private static Matrix4 RigidInverse(GraphNode node)
        {
            Matrix4 rigid = Matrix4.CreateFromQuaternion(node.WorldMatrix.ExtractRotation()) * Matrix4.CreateTranslation(node.WorldPosition);
            return Matrix4.Invert(rigid);
        }

        // ------------------------------------------------------------------ chassis shape

        /// <summary>Convex hull of every mesh under the vehicle except the wheels, in the node's rigid frame.</summary>
        private Shape? CreateVehicleChassisShape(GraphNode node)
        {
            var exclude = new HashSet<GraphNode>();
            foreach (var (pivot, _) in FindVehicleWheels(node))
                exclude.Add(pivot);

            Matrix4 invRigid = RigidInverse(node);
            int total = CountMeshVertices(node);
            var points = new List<NVec3>();
            CollectVerticesExcluding(node, invRigid, points, Math.Max(1, total / 256), exclude);
            if (points.Count < 4)
            {
                points.Clear();
                points.Add(new NVec3(-1f, 0.6f, -1f));
                points.Add(new NVec3(1f, 0.6f, -1f));
                points.Add(new NVec3(-1f, 0.6f, 1f));
                points.Add(new NVec3(1f, 0.6f, 1f));
                points.Add(new NVec3(-1f, 1.6f, -1f));
                points.Add(new NVec3(1f, 1.6f, -1f));
                points.Add(new NVec3(-1f, 1.6f, 1f));
                points.Add(new NVec3(1f, 1.6f, 1f));
            }
            // Ground clearance: a hull that reaches down to the tyres rests on its belly, carrying the weight the
            // suspension should carry, and the wheels get no grip. Keep it a little above the lowest wheel's bottom.
            float lowestWheel = float.MaxValue, smallestRadius = float.MaxValue;
            foreach (var (pivot, mesh) in FindVehicleWheels(node))
            {
                var wp = new List<NVec3>();
                CollectVerticesExcluding(mesh ?? pivot, invRigid, wp, 1, new HashSet<GraphNode>());
                if (wp.Count == 0)
                    continue;
                float lo = float.MaxValue, hi = float.MinValue;
                foreach (NVec3 p in wp) { lo = MathF.Min(lo, p.Y); hi = MathF.Max(hi, p.Y); }
                lowestWheel = MathF.Min(lowestWheel, lo);
                smallestRadius = MathF.Min(smallestRadius, 0.5f * (hi - lo));
            }
            if (lowestWheel != float.MaxValue)
            {
                float minY = lowestWheel + 0.35f * smallestRadius;
                for (int i = 0; i < points.Count; i++)
                {
                    if (points[i].Y < minY)
                        points[i] = new NVec3(points[i].X, minY, points[i].Z);
                }
            }
            Shape shape = new ConvexHullShapeSettings(points.ToArray()).Create();
            return HasShapeError(shape) ? null : shape;
        }

        // ------------------------------------------------------------------ building the vehicle

        private static float Deg2Rad(float d) => d * (MathF.PI / 180f);

        /// <summary>The binding hands Jolt's column-major Mat44 over as a Matrix4x4 (translation in M14/M24/M34); OpenTK is row-vector, so transpose.</summary>
        private static Matrix4 ToTk(in System.Numerics.Matrix4x4 m) => new Matrix4(
            m.M11, m.M21, m.M31, m.M41,
            m.M12, m.M22, m.M32, m.M42,
            m.M13, m.M23, m.M33, m.M43,
            m.M14, m.M24, m.M34, m.M44);

        private static Matrix4 LinearOnly(Matrix4 m)
        {
            m.Row3 = new Vector4(0f, 0f, 0f, 1f);
            m.M14 = 0f; m.M24 = 0f; m.M34 = 0f;
            return m;
        }

        private void TryCreateVehicle(GraphNode node, Body body)
        {
            if (_vehicles.ContainsKey(node))
                return;
            try
            {
                CreateVehicle(node, body);
            }
            catch (Exception ex)
            {
                Console.WriteLine("[Vehicle] Setting up '" + node.Name + "' failed: " + ex.Message);
                DisposeVehicle(node);
            }
        }

        private void CreateVehicle(GraphNode node, Body body)
        {
            var wheelNodes = FindVehicleWheels(node);
            if (wheelNodes.Count == 0)
            {
                Console.WriteLine("[Vehicle] '" + node.Name + "' has no wheels: needs descendant nodes named like \"" + node.VehicleWheelPivotName
                    + "\" containing a child named like \"" + node.VehicleWheelName + "\". It behaves as a plain convex body.");
                return;
            }

            Matrix4 invRigid = RigidInverse(node);
            int n = wheelNodes.Count;
            var rig = new WheelRig[n];
            var center = new NVec3[n];
            var radius = new float[n];
            var width = new float[n];

            for (int i = 0; i < n; i++)
            {
                var (pivot, mesh) = wheelNodes[i];
                Matrix4 pivotRel = pivot.WorldMatrix * invRigid;
                Matrix4 parentRel = pivot.Parent is GraphNode pp ? pp.WorldMatrix * invRigid : Matrix4.Identity;
                Matrix4 linear = LinearOnly(pivotRel);
                rig[i] = new WheelRig
                {
                    Pivot = pivot,
                    Mesh = mesh,
                    PivotLinear = linear,
                    PivotLinearInverse = Matrix4.Invert(linear),
                    ParentRelInverse = Matrix4.Invert(parentRel),
                    MeshRestLocal = mesh?.LocalMatrix ?? Matrix4.Identity
                };
                Vector3 c = pivotRel.ExtractTranslation();
                center[i] = new NVec3(c.X, c.Y, c.Z);

                // Radius and width from the wheel mesh (axle along X).
                var pts = new List<NVec3>();
                CollectVerticesExcluding(mesh ?? pivot, invRigid, pts, 1, new HashSet<GraphNode>());
                if (pts.Count > 0)
                {
                    NVec3 lo = pts[0], hi = pts[0];
                    foreach (NVec3 p in pts)
                    {
                        lo = NVec3.Min(lo, p);
                        hi = NVec3.Max(hi, p);
                    }
                    width[i] = MathF.Max(0.01f, hi.X - lo.X);
                    radius[i] = MathF.Max(0.02f, 0.5f * MathF.Max(hi.Y - lo.Y, hi.Z - lo.Z));
                }
                else
                {
                    width[i] = 0.2f;
                    radius[i] = 0.35f;
                }
            }

            // Which wheel is where: left/right by X, axles by Z (forward is -Z).
            float meanX = 0f, meanZ = 0f;
            for (int i = 0; i < n; i++) { meanX += center[i].X; meanZ += center[i].Z; }
            meanX /= n; meanZ /= n;
            var order = new List<int>();
            for (int i = 0; i < n; i++) order.Add(i);
            order.Sort((a, b) => center[a].Z.CompareTo(center[b].Z));

            // Axles: consecutive wheels (by Z) closer than a wheel radius share one. Each axle is (left index, right index), -1 when absent.
            var axles = new List<(int left, int right, float z)>();
            for (int k = 0; k < order.Count;)
            {
                int first = order[k];
                int left = -1, right = -1;
                float zSum = 0f;
                int count = 0;
                while (k < order.Count && MathF.Abs(center[order[k]].Z - center[first].Z) <= MathF.Max(radius[first], 0.1f))
                {
                    int w = order[k];
                    if (center[w].X < meanX) { if (left < 0) left = w; else if (right < 0) right = w; }
                    else { if (right < 0) right = w; else if (left < 0) left = w; }
                    zSum += center[w].Z;
                    count++;
                    k++;
                }
                axles.Add((left, right, zSum / count));
            }
            axles.Sort((a, b) => a.z.CompareTo(b.z));   // front (most negative Z) first

            bool AxleSelected(int axleIndex, VehicleAxles which) => which switch
            {
                VehicleAxles.All => true,
                VehicleAxles.None => false,
                VehicleAxles.Front => axleIndex == 0,
                VehicleAxles.Rear => axleIndex == axles.Count - 1,
                _ => false
            };
            var driven = new bool[n];
            var steered = new bool[n];
            var rear = new bool[n];
            for (int a = 0; a < axles.Count; a++)
            {
                foreach (int w in new[] { axles[a].left, axles[a].right })
                {
                    if (w < 0) continue;
                    driven[w] = AxleSelected(a, node.VehicleDrive);
                    steered[w] = AxleSelected(a, node.VehicleSteering);
                    rear[w] = axles.Count > 1 && a == axles.Count - 1;
                }
            }

            // Suspension: the wheel sits at its pivot when the spring is compressed by its share of the weight.
            float gravity = 9.81f;
            try { gravity = MathF.Abs(PhysicsSystem.Gravity.Y); } catch { }
            float freq = MathF.Max(0.3f, node.VehicleSuspensionFrequency);
            float travel = MathF.Max(0.02f, node.VehicleSuspensionTravel);
            float omega = 2f * MathF.PI * freq;
            float sag = MathF.Min(gravity / (omega * omega), travel * 0.8f);
            // Stiffness/damping from the frequency and the share of the mass each wheel carries, so the spring sags exactly
            // by g / omega^2 (Jolt's own frequency mode scales with the effective mass at the wheel, which sags far more).
            float mass = node.Mass > 0f ? node.Mass : DefaultVehicleMass;
            float wheelMass = mass / n;
            float stiffness = wheelMass * omega * omega;
            float damping = 2f * node.VehicleSuspensionDamping * wheelMass * omega;

            var wheelSettings = new WheelSettingsWV[n];
            for (int i = 0; i < n; i++)
            {
                float minLen = MathF.Max(0.01f, 0.1f * radius[i]);
                float maxLen = minLen + travel;
                var ws = new WheelSettingsWV
                {
                    Position = new NVec3(center[i].X, center[i].Y + (maxLen - sag), center[i].Z),
                    SuspensionDirection = new NVec3(0f, -1f, 0f),
                    SteeringAxis = new NVec3(0f, 1f, 0f),
                    WheelUp = new NVec3(0f, 1f, 0f),
                    WheelForward = new NVec3(0f, 0f, -1f),
                    SuspensionMinLength = minLen,
                    SuspensionMaxLength = maxLen,
                    SuspensionSpring = new SpringSettings(SpringMode.StiffnessAndDamping, stiffness, damping),
                    Radius = radius[i],
                    Width = width[i],
                    Inertia = 10f * radius[i] * radius[i],
                    MaxSteerAngle = steered[i] ? Deg2Rad(node.VehicleMaxSteerAngle) : 0f,
                    MaxBrakeTorque = node.VehicleBrakeTorque,
                    MaxHandBrakeTorque = rear[i] || axles.Count <= 1 ? node.VehicleHandBrakeTorque : 0f
                };
                EnsureTireCurves(ws, node.VehicleGrip);
                wheelSettings[i] = ws;
            }

            var controller = new WheeledVehicleControllerSettings();
            VehicleEngineSettings engine = controller.Engine;
            engine.MaxTorque = node.VehicleEngineTorque;
            engine.MaxRPM = MathF.Max(engine.MinRPM + 500f, node.VehicleMaxRpm);
            if (engine.NormalizedTorque.PointCount == 0)
            {
                engine.NormalizedTorque.AddPoint(0f, 0.8f);
                engine.NormalizedTorque.AddPoint(1f, 0.8f);
            }
            controller.Engine = engine;
            controller.Transmission.Mode = node.VehicleAutomatic ? TransmissionMode.Auto : TransmissionMode.Manual;

            int drivenAxles = 0;
            for (int a = 0; a < axles.Count; a++)
                if (AxleSelected(a, node.VehicleDrive)) drivenAxles++;
            int diffIndex = 0;
            for (int a = 0; a < axles.Count; a++)
            {
                if (!AxleSelected(a, node.VehicleDrive))
                    continue;
                controller.AddDifferential(axles[a].left, axles[a].right);
                VehicleDifferentialSettings diff = controller.GetDifferential(diffIndex);
                diff.EngineTorqueRatio = 1f / drivenAxles;
                controller.SetDifferential(diffIndex, diff);
                diffIndex++;
            }

            var antiRoll = new List<VehicleAntiRollBar>();
            if (node.VehicleAntiRoll > 0f)
            {
                foreach (var (left, right, _) in axles)
                {
                    if (left >= 0 && right >= 0)
                        antiRoll.Add(new VehicleAntiRollBar { LeftWheel = left, RightWheel = right, Stiffness = node.VehicleAntiRoll });
                }
            }

            var settings = new VehicleConstraintSettings
            {
                Up = new NVec3(0f, 1f, 0f),
                Forward = new NVec3(0f, 0f, -1f),
                MaxPitchRollAngle = Deg2Rad(Math.Clamp(node.VehicleMaxTiltAngle, 10f, 180f)),
                Wheels = Array.ConvertAll(wheelSettings, w => (WheelSettings)w),
                AntiRollBars = antiRoll.ToArray(),
                Controller = controller
            };

            var constraint = new VehicleConstraint(body, settings);
            var tester = new VehicleCollisionTesterRay(Layers.Create(Layers.Moving));
            constraint.SetVehicleCollisionTester(tester);
            PhysicsSystem.AddConstraint(constraint);
            PhysicsSystem.AddStepListener(constraint);

            _vehicles[node] = new VehicleRuntime
            {
                Node = node,
                Body = body.ID,
                Constraint = constraint,
                Controller = constraint.GetController<WheeledVehicleController>(),
                Tester = tester,
                ConstraintSettings = settings,
                ControllerSettings = controller,
                WheelSettings = wheelSettings,
                Wheels = rig
            };
            Console.WriteLine("[Vehicle] '" + node.Name + "': " + n + " wheels, " + axles.Count + " axles, " + drivenAxles + " driven.");
        }

        /// <summary>Jolt's default tire friction curves (the native settings come up with none, which gives no grip at all).</summary>
        private static void EnsureTireCurves(WheelSettingsWV ws, float grip)
        {
            if (ws.LongitudinalFriction.PointCount == 0)
            {
                // x = slip ratio, y = friction coefficient.
                ws.LongitudinalFriction.AddPoint(0f, 0f);
                ws.LongitudinalFriction.AddPoint(0.06f, 1.2f);
                ws.LongitudinalFriction.AddPoint(0.2f, 1.0f);
            }
            if (ws.LateralFriction.PointCount == 0)
            {
                // x = slip angle in degrees, y = friction coefficient.
                ws.LateralFriction.AddPoint(0f, 0f);
                ws.LateralFriction.AddPoint(3f, 1.2f);
                ws.LateralFriction.AddPoint(20f, 1.0f);
            }
            ScaleCurve(ws.LongitudinalFriction, grip);
            ScaleCurve(ws.LateralFriction, grip);
        }

        /// <summary>Multiply every point's value (friction) of a curve by <paramref name="k"/>.</summary>
        private static void ScaleCurve(LinearCurve curve, float k)
        {
            if (MathF.Abs(k - 1f) < 1e-4f)
                return;
            int n = curve.PointCount;
            var pts = new System.Numerics.Vector2[n];
            for (int i = 0; i < n; i++)
                pts[i] = curve.GetPoint(i);
            curve.Clear();
            for (int i = 0; i < n; i++)
                curve.AddPoint(pts[i].X, pts[i].Y * k);
        }

        // ------------------------------------------------------------------ per step

        private void PreStepVehicles(float dt)
        {
            if (_vehicles.Count == 0)
                return;
            foreach (VehicleRuntime v in _vehicles.Values)
            {
                GraphNode node = v.Node;
                float throttle = Math.Clamp(node.VehicleThrottle, -1f, 1f);
                float steer = Math.Clamp(node.VehicleSteer, -1f, 1f);
                float brake = Math.Clamp(node.VehicleBrake, 0f, 1f);
                float hand = Math.Clamp(node.VehicleHandBrake, 0f, 1f);

                // Throttle against the direction of travel is a brake first (Jolt would drive the engine against the wheels).
                var q = BodyInterface.GetRotation(v.Body);
                NVec3 forward = NVec3.Transform(new NVec3(0f, 0f, -1f), q);
                float speed = NVec3.Dot(BodyInterface.GetLinearVelocity(v.Body), forward);
                float drive = throttle;
                if ((throttle > 0f && speed < -1f) || (throttle < 0f && speed > 1f))
                {
                    brake = 1f;
                    drive = 0f;
                }

                // No throttle and no brake: coast against rolling resistance, and hold still once (nearly) stopped so the
                // vehicle does not creep down a slope. This waits until the controls have been released for a moment: a
                // driver (or a script steering toward a target) that lets go for a frame or two must not be braked, or a
                // vehicle at rest never gets going (the hold is a full brake).
                if (throttle == 0f && brake == 0f && hand == 0f)
                    v.IdleSeconds += dt;
                else
                    v.IdleSeconds = 0f;
                if (v.IdleSeconds > CoastDelaySeconds)
                    brake = (MathF.Abs(speed) < 1f && v.IdleSeconds > HoldDelaySeconds) ? 1f : Math.Clamp(node.VehicleCoastBrake, 0f, 1f);

                if (!node.VehicleAutomatic)
                    v.Controller.Transmission.Set(throttle < 0f ? -1 : 1, 1f);

                v.Controller.SetDriverInput(drive, steer * VehicleSteerSign, brake, hand);
                if (throttle != 0f || steer != 0f || brake != 0f || hand != 0f)
                    BodyInterface.ActivateBody(v.Body);
            }
        }

        private void PostStepVehicles()
        {
            if (_vehicles.Count == 0)
                return;
            foreach (VehicleRuntime v in _vehicles.Values)
            {
                GraphNode node = v.Node;
                var q = BodyInterface.GetRotation(v.Body);
                NVec3 forward = NVec3.Transform(new NVec3(0f, 0f, -1f), q);
                node.VehicleSpeed = NVec3.Dot(BodyInterface.GetLinearVelocity(v.Body), forward);
                node.VehicleRpm = v.Controller.Engine.CurrentRPM;
                node.VehicleGear = v.Controller.Transmission.CurrentGear;

                var right = new NVec3(1f, 0f, 0f);
                var up = new NVec3(0f, 1f, 0f);
                bool grounded = false;
                for (int i = 0; i < v.Wheels.Length; i++)
                {
                    WheelRig w = v.Wheels[i];
                    Wheel wheel = v.Constraint.GetWheel(i);
                    grounded |= wheel.HasContact;

                    System.Numerics.Matrix4x4 m = v.Constraint.GetWheelLocalTransform(i, in right, in up);
                    Matrix4 full = ToTk(in m);
                    Vector3 pos = full.ExtractTranslation();
                    Matrix4 rotFull = LinearOnly(full);
                    Matrix4 steer = Matrix4.CreateRotationY(wheel.SteerAngle);
                    Matrix4 translate = Matrix4.CreateTranslation(pos);

                    if (w.Mesh == null)
                    {
                        // The pivot is the wheel: it steers and spins.
                        ApplyLocal(w.Pivot, w.PivotLinear * rotFull * translate * w.ParentRelInverse);
                        continue;
                    }

                    // Pivot: suspension position + steering. Mesh: the spin (rotation left after taking the steering out).
                    ApplyLocal(w.Pivot, w.PivotLinear * steer * translate * w.ParentRelInverse);
                    Matrix4 spin = rotFull * Matrix4.Invert(steer);
                    ApplyLocal(w.Mesh, w.MeshRestLocal * (w.PivotLinear * spin * w.PivotLinearInverse));
                }
                node.VehicleGrounded = grounded;
            }
        }

        /// <summary>Set a node's local pose from a matrix (its scale is left as authored).</summary>
        private static void ApplyLocal(GraphNode node, Matrix4 local)
        {
            node.LocalPosition = local.ExtractTranslation();
            node.LocalRotation = Matrix4.CreateFromQuaternion(local.ExtractRotation());
        }

        // ------------------------------------------------------------------ teardown

        private void DisposeVehicle(GraphNode node)
        {
            if (!_vehicles.Remove(node, out VehicleRuntime? v))
                return;
            DisposeRuntime(v);
        }

        private void DisposeAllVehicles()
        {
            foreach (VehicleRuntime v in _vehicles.Values)
                DisposeRuntime(v);
            _vehicles.Clear();
        }

        private void DisposeRuntime(VehicleRuntime v)
        {
            try { PhysicsSystem?.RemoveStepListener(v.Constraint); } catch { }
            try { PhysicsSystem?.RemoveConstraint(v.Constraint); } catch { }
            try { v.Constraint.Dispose(); } catch { }
            try { v.Tester.Dispose(); } catch { }
            try { v.ControllerSettings.Dispose(); } catch { }
            foreach (WheelSettingsWV ws in v.WheelSettings)
            {
                try { ws.Dispose(); } catch { }
            }
        }
    }
}
