using Virtual3D.Core;
using Virtual3D.World;
using Virtual3D.Input;
using Virtual3D.UI;
using OpenTK.Mathematics;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using JoltPhysicsSharp;

/// <summary>
/// Pilot character with WASD locomotion + mouse look, driving pilotBS blend space.
/// Jolt capsule physics (FPS-style) with existing third-person controls unchanged.
/// </summary>
public class PilotNode : GameNode
{
    private const float MaxGeometryUpSpeed = 1.25f;

    private float _lookPitch;
    private GraphNode? _cameraNode;
    private Vector3 _cameraBaseLocalPos;
    private Vector3 _cameraBaseEuler;
    private bool _cameraBaseCached;
    private bool _wasPlaying;
    private bool _meshFeetAligned;
    private readonly List<(GraphNode Node, Vector3 LocalPos)> _meshAlignBackup = new();

    /// <summary>Desired world-space capsule radius (meters). ~70% of FPS default for a tighter third-person fit.</summary>
    private const float WorldCapsuleRadius = 0.245f;
    /// <summary>Desired world-space cylinder height between caps (meters).</summary>
    private const float WorldCapsuleCylinderHeight = 1.1f;

    public PilotNode()
    {
        Name = "Pilot";
        ApplyPhysicsDefaults();
    }

    private void ApplyPhysicsDefaults()
    {
        PhysicsType = PhysicsType.Capsule;
        IsStatic = false;
        PhysicsEnabled = true;
        CollisionLayer = Layers.Player;
        FreezePhysicsRotation = true;
        Friction = 0.8f;
        Restitution = 0.1f;
        FitCapsuleToWorldSize();
    }

    /// <summary>
    /// Capsule shape is multiplied by LocalScale in the engine, so inflate local dims
    /// so the world capsule stays near FPS size when the mesh is scaled (e.g. 0.2).
    /// </summary>
    private void FitCapsuleToWorldSize()
    {
        float sxz = MathF.Max(MathF.Max(LocalScale.X, LocalScale.Z), 1e-4f);
        float sy = MathF.Max(LocalScale.Y, 1e-4f);
        CapsuleRadius = WorldCapsuleRadius / sxz;
        CapsuleCylinderHeight = WorldCapsuleCylinderHeight / sy;
    }

    [ShowInEditor]
    [Category("Pilot")]
    [Description("Mouse look sensitivity (radians per pixel of mouse delta).")]
    public float MouseLookSpeed { get; set; } = 0.0025f;

    [ShowInEditor]
    [Category("Pilot")]
    [Description("Forward / back walk speed in units per second.")]
    public float MoveSpeed { get; set; } = 3.5f;

    [ShowInEditor]
    [Category("Pilot")]
    [Description("Left / right strafe speed in units per second.")]
    public float StrafeSpeed { get; set; } = 3.0f;

    [ShowInEditor]
    [Category("Pilot")]
    [Description("Camera height above the feet (world meters).")]
    public float CameraOrbitHeight { get; set; } = 1.2f;

    [ShowInEditor]
    [Category("Pilot")]
    [Description("Camera offset to the player's right (world meters).")]
    public float CameraShoulderRight { get; set; } = 0.55f;

    [ShowInEditor]
    [Category("Pilot")]
    [Description("Camera distance behind the player (world meters).")]
    public float CameraBackDistance { get; set; } = 1.85f;

    [ShowInEditor]
    [Category("Pilot")]
    [Description("Look-at distance ahead of the player so the HUD crosshair aims forward, not at the body.")]
    public float CameraAimDistance { get; set; } = 40f;

    [ShowInEditor]
    [Category("Pilot")]
    [Description("Max look-up/down pitch in degrees.")]
    public float MaxPitchDegrees { get; set; } = 75f;

    [ShowInEditor]
    [Category("Pilot")]
    [Description("Pull the camera this far in front of a collision hit along the shoulder ray.")]
    public float CameraCollisionPadding { get; set; } = 0.25f;

    [ShowInEditor]
    [Category("Pilot")]
    [Description("Closest the camera may sit to the shoulder pivot when blocked by geometry.")]
    public float MinCameraDistance { get; set; } = 0.4f;

    [Browsable(false)]
    public float CapsuleHalfHeight => CapsuleCylinderHeight * 0.5f + CapsuleRadius;

    public override void SaveState()
    {
        // GameGraph.Play creates Jolt bodies before GameNode.OnInit, so capsule
        // sizing / PhysicsType must be correct here (after LocalScale is known).
        ApplyPhysicsDefaults();
        base.SaveState();
    }

    public override void OnInit()
    {
        base.OnInit();
        Console.WriteLine("[PilotNode] OnInit: loading skeletal mesh and blend space...");
        SetSkeletalMesh("3d/player/walk1.fbx");
        SetBlendSpace("assets/blendspaces/pilotBS.blendspace.json");
        BlendSpaceCoord = Vector2.Zero;
        CacheCameraNode();
        _cameraBaseCached = false;

        ApplyPhysicsDefaults();
        // Capsule is centered on the node (FPS style); Mixamo pivot is at the feet —
        // drop the mesh so soles sit on the capsule bottom / ground.
        AlignMeshToCapsuleFeet();
    }

    public override void Update(float dt)
    {
        Profiler.ProfileCall("PilotNode.Update");
        try
        {
            base.Update(dt);

            bool playing = ProjectInfo.CurrentRunMode == RunMode.Playing;
            if (!playing)
            {
                if (_wasPlaying)
                {
                    RestoreCameraBaseTransform();
                    RestoreMeshFeetAlign();
                    _cameraBaseCached = false;
                    _lookPitch = 0f;
                }

                _wasPlaying = false;
                BlendSpaceCoord = Vector2.Zero;
                return;
            }

            if (!_wasPlaying)
            {
                AlignMeshToCapsuleFeet();
                CacheCameraOrbitState();
                _lookPitch = 0f;
            }

            _wasPlaying = true;

            // Cinematic owns the view — freeze locomotion, camera collision, and blend sampling
            // (same contract as FPSController).
            if (GameCine.IsAnyPlaying)
            {
                LinearVelocity = Vector3.Zero;
                AngularVelocity = Vector3.Zero;
                BlendSpaceCoord = Vector2.Zero;
                return;
            }

            ApplyMouseLook();
            Vector2 move = GameInput.GetMovement();
            ApplyWalkPhysics(move);
            if (_cameraNode != null && _cameraBaseCached)
            {
                Profiler.ProfileCall("PilotNode.ShoulderCamera");
                UpdateShoulderCamera();
                Profiler.EndCall("PilotNode.ShoulderCamera");
            }
            BlendSpaceCoord = move.LengthSquared < 0.01f ? Vector2.Zero : move;
        }
        finally
        {
            Profiler.EndCall("PilotNode.Update");
        }
    }

    /// <summary>
    /// Jolt capsule is centered on <see cref="GraphNode.WorldPosition"/>. Character meshes
    /// use a feet pivot, so without this the body floats by <see cref="CapsuleHalfHeight"/>.
    /// </summary>
    private void AlignMeshToCapsuleFeet()
    {
        ApplyPhysicsDefaults();
        if (_meshFeetAligned)
            return;

        float feetY = -CapsuleHalfHeight;
        _meshAlignBackup.Clear();
        foreach (var child in Children.OfType<GraphNode>())
        {
            if (child.GetComponent<CameraComponent>() != null)
                continue;

            _meshAlignBackup.Add((child, child.LocalPosition));
            var lp = child.LocalPosition;
            child.LocalPosition = new Vector3(lp.X, feetY, lp.Z);
        }

        _meshFeetAligned = true;
        _cameraBaseCached = false;
    }

    private void RestoreMeshFeetAlign()
    {
        if (!_meshFeetAligned)
            return;

        foreach (var (node, pos) in _meshAlignBackup)
        {
            if (node.Parent == this)
                node.LocalPosition = pos;
        }

        _meshAlignBackup.Clear();
        _meshFeetAligned = false;
    }

    private void CacheCameraNode()
    {
        _cameraNode = null;
        foreach (var child in Children)
        {
            if (child is not GraphNode node)
                continue;
            if (node.GetComponent<CameraComponent>() != null)
            {
                _cameraNode = node;
                return;
            }
        }
    }

    private void CacheCameraOrbitState()
    {
        if (_cameraNode == null || _cameraNode.Parent != this)
            CacheCameraNode();

        if (_cameraNode == null)
        {
            _cameraBaseCached = false;
            return;
        }

        _cameraBaseLocalPos = _cameraNode.LocalPosition;
        _cameraBaseEuler = _cameraNode.EulerRotation;
        _cameraBaseCached = true;
    }

    private void RestoreCameraBaseTransform()
    {
        if (!_cameraBaseCached || _cameraNode == null)
            return;

        _cameraNode.LocalPosition = _cameraBaseLocalPos;
        _cameraNode.EulerRotation = _cameraBaseEuler;
    }

    private void ApplyMouseLook()
    {
        if (_cameraNode == null || _cameraNode.Parent != this)
        {
            CacheCameraNode();
            _cameraBaseCached = false;
        }

        if (!_cameraBaseCached)
            CacheCameraOrbitState();

        Vector2 look = GameInput.GetLook();

        float yawDelta = -look.X * MouseLookSpeed;
        if (MathF.Abs(yawDelta) > 1e-8f)
        {
            RotateAround(Vector3.UnitY, yawDelta);
            SyncPhysicsYaw();
        }

        _lookPitch += look.Y * MouseLookSpeed;
        float maxPitch = MathHelper.DegreesToRadians(Math.Max(1f, MaxPitchDegrees));
        _lookPitch = MathHelper.Clamp(_lookPitch, -maxPitch, maxPitch);
    }

    private void SyncPhysicsYaw()
    {
        if (!PhysicsBodyID.HasValue)
            return;

        GameGraph? g = Graph ?? CurrentScene.Graph;
        if (g == null || g.BodyInterface.IsNull)
            return;

        try
        {
            var q = WorldMatrix.ExtractRotation();
            var jq = new System.Numerics.Quaternion(q.X, q.Y, q.Z, q.W);
            g.BodyInterface.SetRotation(PhysicsBodyID.Value, jq, Activation.Activate);
            AngularVelocity = Vector3.Zero;
        }
        catch
        {
            // Binding differences across Jolt versions.
        }
    }

    /// <summary>
    /// FPS-style locomotion via Jolt linear velocity. Terrain contact is owned by the
    /// capsule physics body — no mesh grounding raycasts.
    /// </summary>
    private void ApplyWalkPhysics(Vector2 move)
    {
        Vector3 v = LinearVelocity;

        Vector3 localWish = new Vector3(
            -move.X * StrafeSpeed,
            0f,
            -move.Y * MoveSpeed);

        float x = 0f;
        float z = 0f;
        if (localWish.LengthSquared > 1e-8f)
        {
            Vector3 worldWish = TransformDirection(localWish);
            worldWish.Y = 0f;
            if (worldWish.LengthSquared > 1e-8f)
                worldWish.Normalize();

            float speed = localWish.Length;
            x = worldWish.X * speed;
            z = worldWish.Z * speed;
        }

        // Keep physics Y; only damp upward pops from terrain/mesh contact normals.
        float y = SuppressGeometryLaunch(v.Y);
        LinearVelocity = new Vector3(x, y, z);
    }

    private static float SuppressGeometryLaunch(float verticalSpeed)
    {
        if (verticalSpeed <= 0f)
            return verticalSpeed;
        return MathF.Min(verticalSpeed, MaxGeometryUpSpeed);
    }

    /// <summary>
    /// Over-the-shoulder camera: sits to the player's right, looks along pitched forward
    /// so screen-center / HUD crosshair aims ahead of the character (not at their back).
    /// </summary>
    private void UpdateShoulderCamera()
    {
        float sx = MathF.Max(LocalScale.X, 1e-4f);
        float sy = MathF.Max(LocalScale.Y, 1e-4f);
        float sz = MathF.Max(LocalScale.Z, 1e-4f);

        // World meters → parent local (node is uniformly scaled ~0.2).
        float heightLocal = MathF.Max(0.2f, CameraOrbitHeight) / sy;
        float rightLocal = CameraShoulderRight / sx;
        float backLocal = CameraBackDistance / sz;
        float aimLocal = MathF.Max(1f, CameraAimDistance) / sz;

        // Pivot on the body centerline at shoulder height (feet at -CapsuleHalfHeight).
        Vector3 pivotLocal = new(0f, -CapsuleHalfHeight + heightLocal, 0f);

        // Mesh faces +Z: behind = -Z, player-right = -X (right-handed Y-up).
        Vector3 shoulderOffset = new(-rightLocal, 0f, -backLocal);
        Quaternion pitchQ = Quaternion.FromAxisAngle(Vector3.UnitX, _lookPitch);
        Vector3 pitchedOffset = Vector3.Transform(shoulderOffset, pitchQ);
        Vector3 desiredLocal = pivotLocal + pitchedOffset;

        // Converge look-at onto the player's aim axis so crosshair is forward, not on the pilot.
        Vector3 lookDirLocal = Vector3.Transform(Vector3.UnitZ, pitchQ);
        Vector3 aimTargetLocal = pivotLocal + lookDirLocal * aimLocal;

        // Keep camera above the ground a little.
        float minCamLocalY = -CapsuleHalfHeight + 0.15f / sy;
        if (desiredLocal.Y < minCamLocalY)
            desiredLocal.Y = minCamLocalY;

        Vector3 worldPivot = TransformPosition(pivotLocal);
        Vector3 worldDesired = TransformPosition(desiredLocal);
        Vector3 worldCam = ResolveCameraWorldPosition(worldPivot, worldDesired);

        _cameraNode!.LocalPosition = InverseTransformPosition(worldCam);
        AimCameraAtLocalPoint(_cameraNode, aimTargetLocal);
    }

    private Vector3 ResolveCameraWorldPosition(Vector3 worldPivot, Vector3 worldDesired)
    {
        Vector3 delta = worldDesired - worldPivot;
        float desiredDist = delta.Length;
        if (desiredDist < 1e-6f)
            return worldDesired;

        Vector3 dir = delta / desiredDist;
        GameGraph? graph = Graph ?? CurrentScene.Graph;
        if (graph == null)
            return worldDesired;

        // Ignore self + InfiniteGround (visual follow-plane is huge and blocks look-down).
        var ignore = new List<GraphNode> { this };
        foreach (var root in graph.Roots)
            CollectCameraIgnoreNodes(root, ignore);

        RayCastHit hit = graph.RayCast(
            worldPivot,
            worldDesired,
            onlyGizmos: false,
            ignoreNodes: ignore,
            ignoreSubtrees: true,
            query: RayCastQuery.StaticOpenCL);

        if (!hit.Hit)
            return worldDesired;

        float padding = Math.Max(0f, CameraCollisionPadding);
        float minDist = Math.Max(0.05f, MinCameraDistance);
        float blockedDist = Math.Max(minDist, hit.Distance - padding);
        blockedDist = Math.Min(blockedDist, desiredDist);
        return worldPivot + dir * blockedDist;
    }

    private static void CollectCameraIgnoreNodes(GraphNode node, List<GraphNode> ignore)
    {
        if (node.Name is "__InfiniteGroundPlane" or "__InfiniteGroundPhysics" or "InfiniteGroundNode")
            ignore.Add(node);

        foreach (var child in node.Children.OfType<GraphNode>())
            CollectCameraIgnoreNodes(child, ignore);
    }

    private static void AimCameraAtLocalPoint(GraphNode node, Vector3 localTarget)
    {
        Vector3 dir = localTarget - node.LocalPosition;
        if (dir.LengthSquared < 1e-10f)
            return;
        dir.Normalize();

        Vector3 forward = dir;
        Vector3 up = Vector3.UnitY;
        Vector3 right = Vector3.Cross(forward, up);
        if (right.LengthSquared < 1e-8f)
        {
            up = MathF.Abs(forward.X) < 0.9f ? Vector3.UnitX : Vector3.UnitZ;
            right = Vector3.Cross(forward, up);
        }

        right.Normalize();
        Vector3 trueUp = Vector3.Normalize(Vector3.Cross(right, forward));

        node.LocalRotation = new Matrix4(
            new Vector4(right, 0f),
            new Vector4(trueUp, 0f),
            new Vector4(-forward, 0f),
            Vector4.UnitW);
    }
}
