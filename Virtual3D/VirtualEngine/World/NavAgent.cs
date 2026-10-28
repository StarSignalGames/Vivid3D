using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using OpenTK.Graphics.OpenGL4;
using Virtual3D.Core;
using Virtual3D.Draw;

namespace Virtual3D.World
{
    public class NavAgent : NodeComponent
    {
        private List<Vector3> _currentPath = new List<Vector3>();
        private int _currentWaypoint = 0;
        private float _speed = 2.0f;
        private bool _isMoving = false;
        private bool _faceMovement = true;
        private Vector3 _finalTarget;
        private float _replanTimer = 0.0f;
        private const float ReplanInterval = 0.3f;
        private float _currentPathCost = 0.0f;

        // Steering Configuration
        private Vector3 _velocity = Vector3.Zero;
        private float _rotationSpeed = 8.0f;
        private float _stoppingDistance = 2.0f;
        private float _currentRotationY = 0.0f;
        private Vector3 _lookDirection = Vector3.UnitZ;
        /// <summary>Pitch/roll from EulerRotation; only Y is driven while pathing.</summary>
        private Vector3 _restEuler;
        private bool _hasRestOrientation;

        // Avoidance
        public float AgentRadius { get; set; } = 1.5f;
        public bool AvoidanceEnabled { get; set; } = true;
        /// <summary>
        /// Added to yaw when writing <see cref="GraphNode.EulerRotation"/> (e.g. π when the
        /// mesh forward is opposite the engine −Z forward).
        /// </summary>
        public float FacingYawOffsetRadians { get; set; }

        /// <summary>True while following a path after <see cref="MoveTo"/>.</summary>
        public bool IsMoving => _isMoving;
        private float _avoidanceWeight = 12.0f;
        private bool _isRegistered = false;

        private Mesh? _pathMesh;
        private MaterialSimple? _debugMaterial;

        public NavAgent()
        {
            Queue = RenderQueue.Transparent;
            _debugMaterial = new MaterialSimple();
            _debugMaterial.Color = new Vector4(1.0f, 0.0f, 1.0f, 1.0f); // Bright Magenta
        }

        public override void OnAttach()
        {
            if (Owner != null)
                CaptureRestOrientation();
        }

        private void CaptureRestOrientation()
        {
            if (Owner == null) return;
            // Same path as the properties panel / GuardLookAround: only yaw changes.
            _restEuler = Owner.EulerRotation;
            // Strip FacingYawOffset so ApplyFacingRotation round-trips the authored pose.
            _currentRotationY = MathHelper.DegreesToRadians(_restEuler.Y) - FacingYawOffsetRadians;
            _hasRestOrientation = true;
            _lookDirection = new Vector3(MathF.Sin(_currentRotationY), 0f, MathF.Cos(_currentRotationY));
        }

        private void ApplyFacingRotation()
        {
            if (Owner == null) return;
            if (!_hasRestOrientation)
                CaptureRestOrientation();
            var e = _restEuler;
            e.Y = MathHelper.RadiansToDegrees(_currentRotationY + FacingYawOffsetRadians);
            Owner.EulerRotation = e;
        }

        public override void OnDetach()
        {
            Owner?.Graph?.Agents.Remove(this);
        }

        public void MoveTo(Vector3 target, float speed, bool rotate)
        {
            if (Owner == null || Owner.Graph == null || Owner.Graph.NavMesh == null) return;
            if (Owner.Graph.State != GraphState.Playing) return;

            _speed = speed;
            _faceMovement = rotate;
            _finalTarget = target;
            
            // Initial path find
            Replan(true);
            _replanTimer = ReplanInterval;
            _currentWaypoint = 0;
            _isMoving = _currentPath.Count > 0;
            _currentPathCost = 0; // Fresh move
            
            if (Owner != null)
                CaptureRestOrientation();

            _velocity = Vector3.Zero;

            UpdatePathMesh();
        }

        /// <summary>Stops path following and clears crowd registration (called when play mode ends).</summary>
        public void StopNavigation()
        {
            _isMoving = false;
            _currentPath.Clear();
            _currentWaypoint = 0;
            _velocity = Vector3.Zero;
            _replanTimer = 0;
            _currentPathCost = 0;
            _pathMesh = null;

            if (Owner?.Graph != null)
                Owner.Graph.Agents.Remove(this);

            _isRegistered = false;
        }

        private void Replan(bool force = false)
        {
            if (Owner == null || Owner.Graph == null || Owner.Graph.NavMesh == null) return;
            
            Vector3 currentPos = Owner.WorldMatrix.ExtractTranslation();
            
            // --- LAZY STOIC LOGIC ---
            // If our current path is still clean (no agents in the way), 
            // we "trust the plan" and avoid the expensive/unstable A* re-evaluation.
            if (!force && _currentPath.Count > 0 && IsPathStillValid()) return;

            var result = Owner.Graph.NavMesh.FindPath(
                currentPos, 
                _finalTarget, 
                p => Owner.Graph.GetInfluenceAt(p, this)
            );

            bool shouldSwitch = result.Path.Count > 0;
            if (shouldSwitch || _currentPath.Count == 0)
            {
                _currentPath = result.Path;
                _currentPathCost = result.Cost;
                _currentWaypoint = 0;

                if (_currentPath.Count > 1 && (currentPos - _currentPath[0]).Length < 1.0f)
                    _currentWaypoint = 1;

                Owner.Graph.SetDebugNavPath(_currentPath);
                UpdatePathMesh();
            }
            
            else if (result.Path.Count == 0)
            {
                Owner.Graph.SetDebugNavPath(null);
            }

            _isMoving = _currentPath.Count > 0;
        }

        private float CalculateRemainingCost(Vector3 currentPos)
        {
            if (_currentPath == null || _currentWaypoint >= _currentPath.Count) return float.MaxValue;
            
            float cost = (currentPos - _currentPath[_currentWaypoint]).Length;
            for (int i = _currentWaypoint; i < _currentPath.Count - 1; i++)
            {
                cost += (_currentPath[i + 1] - _currentPath[i]).Length;
            }
            return cost;
        }

        private bool IsPathStillValid()
        {
            if (_currentPath == null || _currentWaypoint >= _currentPath.Count || Owner?.Graph == null) return false;
            
            // --- CONSERVATIVE BLOCKAGE CHECK ---
            // Only check the NEXT 2 nodes. If someone is standing 10m away, we don't care yet.
            int limit = Math.Min(2, _currentPath.Count - _currentWaypoint);
            for (int i = 0; i < limit; i++)
            {
                if (Owner.Graph.GetInfluenceAt(_currentPath[_currentWaypoint + i], this) < -1.0f) return false;
            }
            return true;
        }

        private void UpdatePathMesh()
        {
            if (_currentPath == null || _currentPath.Count < 2)
            {
                _pathMesh = null;
                return;
            }

            Vertex[] vData = new Vertex[_currentPath.Count];
            uint[] iData = new uint[_currentPath.Count];
            for (int i = 0; i < _currentPath.Count; i++)
            {
                // Lift path slightly to avoid depth fighting with floor
                vData[i] = new Vertex(_currentPath[i] + new Vector3(0, 0.15f, 0), Vector3.UnitY, Vector2.Zero, Vector3.UnitX, Vector4.One);
                iData[i] = (uint)i;
            }

            _pathMesh = new Mesh(vData, iData);
            _pathMesh.PrimitiveType = PrimitiveType.LineStrip;
        }

        public override void OnRender()
        {
            if (!_isMoving || _pathMesh == null || _debugMaterial == null) return;

            GL.LineWidth(4.0f);
            
            _debugMaterial.Apply(Matrix4.Identity, Renderer.ViewMatrix, Renderer.ProjectionMatrix, Matrix4.Identity);
            _pathMesh.Draw();
            
            GL.LineWidth(1.0f);
        }

        public override void Update(float dt)
        {
            if (Owner?.Graph == null || Owner.Graph.State != GraphState.Playing)
            {
                if (_isMoving)
                    StopNavigation();
                else if (_isRegistered && Owner?.Graph != null)
                {
                    Owner.Graph.Agents.Remove(this);
                    _isRegistered = false;
                }
                return;
            }

            // --- CROWD REGISTRY FIX ---
            if (!_isRegistered && Owner?.Graph != null)
            {
                if (!Owner.Graph.Agents.Contains(this)) Owner.Graph.Agents.Add(this);
                _isRegistered = true;
            }

            if (!_isMoving || Owner == null)
            {
                _isMoving = false;
                _velocity = Vector3.Lerp(_velocity, Vector3.Zero, 10.0f * dt);
                return;
            }

            // --- CONSERVATIVE REPLANNING ---
            _replanTimer -= dt;
            if (_replanTimer <= 0)
            {
                Replan(false);
                _replanTimer = ReplanInterval;
                // No more UpdatePathMesh() here to stop flickering
            }

            if (_currentWaypoint >= _currentPath.Count)
            {
                _isMoving = false;
                return;
            }

            Vector3 currentPos = Owner.WorldMatrix.ExtractTranslation();
            
            // --- LOOK-AHEAD TARGETING ---
            // Find a point further down the path to steer toward for smoothness
            int targetIdx = _currentWaypoint;
            float lookAheadDist = 2.0f;
            float acc = (currentPos - _currentPath[targetIdx]).Length;
            while (acc < lookAheadDist && targetIdx < _currentPath.Count - 1)
            {
                targetIdx++;
                acc += (_currentPath[targetIdx] - _currentPath[targetIdx - 1]).Length;
            }

            Vector3 nextPos = _currentPath[targetIdx];
            Vector3 toTarget = nextPos - currentPos;
            float dist = (_currentPath[_currentWaypoint] - currentPos).Length; // Real distance to CURRENT waypoint

            // 1. Determine Desired Velocity
            Vector3 direction = toTarget.Length > 0.01f ? toTarget.Normalized() : Vector3.UnitZ;
            float desiredSpeed = _speed;

            // --- LINK MOVEMENT TO ROTATION ---
            Vector3 forward = new Vector3(MathF.Sin(_currentRotationY), 0, MathF.Cos(_currentRotationY));
            float dot = Vector3.Dot(forward, direction);
            float rotationFactor = Math.Max(0.2f, dot); // Slightly more aggressive minimum speed
            desiredSpeed *= rotationFactor;

            // 2. Arrival Behavior (Slow down if near final target)
            bool isFinalWaypoint = (_currentWaypoint >= _currentPath.Count - 1);
            if (isFinalWaypoint && dist < _stoppingDistance)
            {
                desiredSpeed *= (dist / _stoppingDistance);
            }

            // 3. Selective Avoidance (No Drift, Just Speed & Nudge)
            if (AvoidanceEnabled && Owner?.Graph != null)
            {
                float neighborDist = AgentRadius * 2.0f; 

                foreach (var other in Owner.Graph.Agents)
                {
                    if (other == this) continue;
                    
                    Vector3 otherPos = other.Owner?.WorldMatrix.ExtractTranslation() ?? Vector3.Zero;
                    Vector3 diff = currentPos - otherPos;
                    float d = diff.Length;
                    float minSeparation = AgentRadius + other.AgentRadius;

                    if (d < neighborDist && d > 0.001f)
                    {
                        // Scaling Speed: Slow down if another agent is in our personal space
                        desiredSpeed *= MathHelper.Clamp(d / neighborDist, 0.2f, 1.0f);

                        // Hard Collision Resolution: Positional Nudge ONLY
                        if (d < minSeparation)
                        {
                            float overlap = minSeparation - d;
                            Owner.LocalPosition += (diff / d) * (overlap * 0.5f);
                        }
                    }
                }
            }

            // 4. Rigid Movement (100% Path Locking)
            _velocity = direction * desiredSpeed;
            Owner.LocalPosition += _velocity * dt;

            // 5. Check Waypoint Progression
            bool hasPassedWaypoint = false;
            if (!isFinalWaypoint && _velocity.Length > 0.5f)
            {
                // Dot Product: If the vector to the waypoint is opposite to our velocity, we've passed it.
                float dotToWaypoint = Vector3.Dot(toTarget.Normalized(), _velocity.Normalized());
                if (dotToWaypoint < 0) hasPassedWaypoint = true;
            }

            float threshold = isFinalWaypoint ? 0.6f : 1.5f; 
            if (dist < threshold || hasPassedWaypoint)
            {
                _currentWaypoint++;
                if (_currentWaypoint >= _currentPath.Count)
                {
                    _isMoving = false;
                }
                else
                {
                    // Recalculate immediately when a waypoint is reached for tighter turns
                    Replan(false);
                    _replanTimer = ReplanInterval;
                }
            }

            // 6. Professional Cinematic Rotation
            if (_faceMovement && _velocity.Length > 0.2f)
            {
                // Velocity Filtering: Use a very smooth lerp for the visual heading
                _lookDirection = Vector3.Lerp(_lookDirection, direction, MathHelper.Clamp(8.0f * dt, 0, 1));
                
                float targetAngle = (float)Math.Atan2(_lookDirection.X, _lookDirection.Z);
                
                // Wrap angle to avoid infinite spinning
                float deltaAngle = targetAngle - _currentRotationY;
                while (deltaAngle > MathF.PI) deltaAngle -= MathF.PI * 2;
                while (deltaAngle < -MathF.PI) deltaAngle += MathF.PI * 2;

                // Apply Smooth Damping to the angle
                _currentRotationY += deltaAngle * _rotationSpeed * dt;
                ApplyFacingRotation();
            }
            else if (_velocity.Length < 0.1f)
            {
                // Friction for the look direction when slowing down
                _velocity = Vector3.Lerp(_velocity, Vector3.Zero, 10.0f * dt);
            }
        }
    }
}
