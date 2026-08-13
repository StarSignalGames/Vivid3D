using Virtual3D.Core;
using Virtual3D.World;
using Virtual3D.UI;
using Virtual3D.Input;
using OpenTK.Mathematics;
using System;

namespace VirtualWar
{
    /// <summary>
    /// Blend-space character that pathfinds on LMB click and drives locomotion from local movement.
    /// </summary>
    public class TestAgent : TestBS
    {
        private NavAgent? _navAgent;
        private Vector3 _lastWorldPos;
        private bool _hasLastWorldPos;

        [UserProperty]
        public GraphNode? GameCamera { get; set; }

        public float MoveSpeed { get; set; } = 5.0f;
        public float AgentRadius { get; set; } = 0.75f;

        public override void OnInit()
        {
            base.OnInit();

            _navAgent = GetComponent<NavAgent>() ?? AddComponent<NavAgent>();
            _navAgent.AgentRadius = AgentRadius;
            _hasLastWorldPos = false;
        }

        public override void Update(float dt)
        {
            base.Update(dt);

            if (ProjectInfo.CurrentRunMode != RunMode.Playing || _navAgent == null || Graph == null)
                return;

            _navAgent.AgentRadius = AgentRadius;

            HandleClickToMove();
            UpdateBlendSpaceFromMovement(dt);
        }

        private void HandleClickToMove()
        {
            if (Graph!.NavMesh == null || !GameInput.GetPrimary())
                return;

            var camera = ResolveCamera();
            if (camera == null)
                return;

            Vector2 viewport = GameInput.PlayViewportSize;
            if (viewport.X <= 0f || viewport.Y <= 0f)
                return;

            Vector2 mouse = GameInput.PlayMousePosition;
            if (mouse.X < 0f || mouse.Y < 0f || mouse.X > viewport.X || mouse.Y > viewport.Y)
                return;

            var hit = Graph.MousePick(mouse.X, mouse.Y, camera, viewport);
            if (hit.Hit)
                _navAgent!.MoveTo(hit.Position, MoveSpeed, rotate: true);
        }

        private void UpdateBlendSpaceFromMovement(float dt)
        {
            Vector3 worldPos = WorldPosition;
            Vector2 localMove = Vector2.Zero;

            if (_hasLastWorldPos && dt > 0.0001f)
            {
                Vector3 delta = worldPos - _lastWorldPos;
                Vector2 velocity = new Vector2(delta.X, delta.Z) / dt;

                Vector2 forward = new Vector2(Forward.X, Forward.Z);
                Vector2 right = new Vector2(Right.X, Right.Z);
                if (forward.LengthSquared > 0.0001f)
                    forward.Normalize();
                if (right.LengthSquared > 0.0001f)
                    right.Normalize();

                float strafe = Vector2.Dot(velocity, right);
                float forwardSpeed = Vector2.Dot(velocity, forward);
                localMove = new Vector2(strafe, forwardSpeed);

                float maxSpeed = Math.Max(MoveSpeed, 0.01f);
                localMove /= maxSpeed;

                if (localMove.LengthSquared > 1f)
                    localMove.Normalize();
            }

            _lastWorldPos = worldPos;
            _hasLastWorldPos = true;

            BlendSpaceCoord = localMove.LengthSquared < 0.01f ? Vector2.Zero : localMove;
        }

        private CameraComponent? ResolveCamera()
        {
            if (GameCamera != null)
            {
                var assigned = GameCamera.GetComponent<CameraComponent>();
                if (assigned != null)
                    return assigned;
            }

            if (Graph == null)
                return null;

            foreach (var root in Graph.Roots)
            {
                var cam = FindCameraRecursive(root);
                if (cam != null)
                    return cam;
            }

            return null;
        }

        private static CameraComponent? FindCameraRecursive(GraphNode node)
        {
            if (node.Name == "Editor Camera")
            {
                foreach (var child in node.Children)
                {
                    if (child is GraphNode childNode)
                    {
                        var nested = FindCameraRecursive(childNode);
                        if (nested != null)
                            return nested;
                    }
                }
                return null;
            }

            var cam = node.GetComponent<CameraComponent>();
            if (cam != null)
                return cam;

            foreach (var child in node.Children)
            {
                if (child is GraphNode childNode)
                {
                    var found = FindCameraRecursive(childNode);
                    if (found != null)
                        return found;
                }
            }

            return null;
        }
    }
}
