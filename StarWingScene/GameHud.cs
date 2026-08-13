using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Input;
using Virtual3D.UI;
using Virtual3D.World;

/// <summary>
/// Scene HUD — crosshair, acceleration meter, radar, and missile lock-on reticles.
/// </summary>
public class GameHud : HudBase
{
    private const float MaxDistanceFromCenter = 128f;
    private const float MouseSensitivity = 0.5f;
    private const float VerticalSensitivityScale = 0.85f;
    private const float RecenterSpeed = 7f;

    private const float AccelBarWidth = 16f;
    private const float AccelBarHeight = 128f;
    private const float AccelBarMargin = 24f;

    private const float RadarWidth = 256f;
    private const float RadarHeight = 128f;
    private const float RadarMargin = 24f;
    private const float RadarRange = 200f;
    private const float PlayerBlipSize = 3f;
    private const float TrackBlipSize = 5f;

    private const float LockAcquireSeconds = 3f;
    private const float LockReticlePadding = 8f;
    private const float LockReticleMinSize = 28f;
    private const float LockLineThickness = 2f;

    private UICollection? _hudUi;
    private TextLabel? _statusLabel;
    private Tex2D? _crosshair;
    private float _elapsed;
    private Vector2 _offset;

    private GameNode? _lockCandidate;
    private float _lockAcquireTimer;
    private GameNode? _lockedTarget;

    /// <summary>Player craft registered by <see cref="StarshipNode"/>.</summary>
    public static GameNode? PlayerNode { get; set; }

    /// <summary>Trackable contacts (e.g. space mines) shown on the radar / lock-on.</summary>
    public static List<GameNode> TrackableNodes { get; } = new List<GameNode>();

    /// <summary>Current hard lock for missiles (null if none).</summary>
    public static GameNode? LockedTarget { get; private set; }

    /// <summary>True while a hard lock is held.</summary>
    public static bool HasMissileLock => LockedTarget != null;

    /// <summary>True while a visible candidate has the acquire rectangle (not yet hard-locked).</summary>
    public static bool IsAcquiringLock { get; private set; }

    /// <summary>0–1 progress toward hard lock while <see cref="IsAcquiringLock"/>.</summary>
    public static float LockAcquireProgress { get; private set; }

    /// <summary>Crosshair offset from screen center in pixels (updated while HUD is live).</summary>
    public static Vector2 AimOffset { get; private set; }

    /// <summary>Aim offset normalized to about [-1, 1] within the max aim radius.</summary>
    public static Vector2 AimNormalized { get; private set; }

    /// <summary>Max pixel distance of the crosshair from center.</summary>
    public static float AimRadius => MaxDistanceFromCenter;

    public static void RegisterTrackable(GameNode node)
    {
        if (node == null)
            return;
        if (!TrackableNodes.Contains(node))
            TrackableNodes.Add(node);
    }

    public static void UnregisterTrackable(GameNode node)
    {
        if (node == null)
            return;
        TrackableNodes.Remove(node);
        if (ReferenceEquals(LockedTarget, node))
            LockedTarget = null;
    }

    /// <summary>
    /// Lock-on only considers living <see cref="GameEnemy"/> contacts (HP &gt; 0).
    /// </summary>
    public static bool IsLockableTarget(GameNode? node)
    {
        if (node is not GameEnemy enemy)
            return false;
        if (enemy.IsDead)
            return false;
        return enemy.HP > 0f;
    }

    private static void PublishLockState(GameNode? locked, GameNode? candidate, float acquireTimer)
    {
        LockedTarget = locked;
        IsAcquiringLock = locked == null && candidate != null;
        LockAcquireProgress = IsAcquiringLock
            ? Math.Clamp(acquireTimer / LockAcquireSeconds, 0f, 1f)
            : (locked != null ? 1f : 0f);
    }

    public override void OnInit()
    {
        _hudUi = AddUI("ui/gamehud.ui");
        _statusLabel = FindControl<TextLabel>(_hudUi, "StatusLabel");
        if (_statusLabel == null)
            Console.WriteLine("[GameHud] Warning: StatusLabel not found in ui/gamehud.ui");
        else
            _statusLabel.Text = "GameHud ready";

        try
        {
            _crosshair = LoadTexture("ui/crosshair.png");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[GameHud] Failed to load ui/crosshair.png: {ex.Message}");
            _crosshair = null;
        }

        _offset = Vector2.Zero;
        ClearLockState();
        PublishAim();
    }

    public override void OnUpdate(float dt)
    {
        _elapsed += dt;
        if (_statusLabel != null)
            _statusLabel.Text = $"Accel  {StarshipNode.Acceleration:0}   Missiles  {StarshipNode.MissilesRemaining}";

        float dx = GameInput.MouseDeltaX * MouseSensitivity;
        float dy = GameInput.MouseDeltaY * MouseSensitivity * VerticalSensitivityScale;
        bool mouseMoving = dx != 0f || dy != 0f;

        if (mouseMoving)
        {
            _offset.X += dx;
            _offset.Y += dy;

            _offset.X = Math.Clamp(_offset.X, -MaxDistanceFromCenter, MaxDistanceFromCenter);
            _offset.Y = Math.Clamp(_offset.Y, -MaxDistanceFromCenter, MaxDistanceFromCenter);
        }
        else if (_offset.LengthSquared > 1e-4f)
        {
            float t = 1f - MathF.Exp(-RecenterSpeed * Math.Max(dt, 0f));
            _offset = Vector2.Lerp(_offset, Vector2.Zero, t);
            if (_offset.LengthSquared < 0.25f)
                _offset = Vector2.Zero;
        }

        PublishAim();
        UpdateMissileLock(dt);
    }

    public override void OnDrawHud()
    {
        Vector2 screen = GetScreenSize();
        if (screen.X <= 0f || screen.Y <= 0f)
            return;

        DrawAccelerationMeter(screen);
        DrawMissileCounter(screen);
        DrawRadar(screen);
        DrawLockReticle(screen);
        DrawCrosshair(screen);
    }

    private void UpdateMissileLock(float dt)
    {
        // Drop destroyed / dead / unregistered targets.
        if (_lockedTarget != null
            && (!TrackableNodes.Contains(_lockedTarget) || !IsLockableTarget(_lockedTarget)))
            ClearHardLock();
        if (_lockCandidate != null
            && (!TrackableNodes.Contains(_lockCandidate) || !IsLockableTarget(_lockCandidate)))
        {
            _lockCandidate = null;
            _lockAcquireTimer = 0f;
        }

        // Space cancels a hard lock → back to square candidate stage.
        if (_lockedTarget != null
            && (GameInput.IsKeyPressed(Keys.Space) || GameInput.IsActionPressed("Jump")))
        {
            ClearHardLock();
        }

        Vector2 screen = GetScreenSize();
        CameraComponent? cam = CurrentScene.ActiveCamera;
        if (cam == null || screen.X < 1f || screen.Y < 1f)
            return;

        // Hard lock sticks until cancelled — no need to reacquire.
        if (_lockedTarget != null)
        {
            PublishLockState(_lockedTarget, null, LockAcquireSeconds);
            return;
        }

        GameNode? visible = FindBestVisibleCandidate(cam, screen);
        if (visible == null)
        {
            _lockCandidate = null;
            _lockAcquireTimer = 0f;
            PublishLockState(null, null, 0f);
            return;
        }

        if (!ReferenceEquals(_lockCandidate, visible))
        {
            _lockCandidate = visible;
            _lockAcquireTimer = 0f;
        }
        else
        {
            _lockAcquireTimer += Math.Max(dt, 0f);
            if (_lockAcquireTimer >= LockAcquireSeconds)
            {
                _lockedTarget = _lockCandidate;
                _lockCandidate = null;
                _lockAcquireTimer = 0f;
                PublishLockState(_lockedTarget, null, LockAcquireSeconds);
                return;
            }
        }

        PublishLockState(null, _lockCandidate, _lockAcquireTimer);
    }

    private GameNode? FindBestVisibleCandidate(CameraComponent cam, Vector2 screen)
    {
        GameNode? player = PlayerNode;
        Vector2 aim = screen * 0.5f + _offset;
        GameNode? best = null;
        float bestScore = float.MaxValue;

        for (int i = TrackableNodes.Count - 1; i >= 0; i--)
        {
            GameNode? node = TrackableNodes[i];
            if (node == null)
            {
                TrackableNodes.RemoveAt(i);
                continue;
            }
            if (ReferenceEquals(node, player))
                continue;
            if (!IsLockableTarget(node))
                continue;

            if (!TryGetTargetScreenRect(node, cam, screen, out Vector2 rectPos, out Vector2 rectSize, out Vector2 center))
                continue;

            // Must be on-screen (rect intersects viewport).
            if (rectPos.X + rectSize.X < 0f || rectPos.Y + rectSize.Y < 0f
                || rectPos.X > screen.X || rectPos.Y > screen.Y)
                continue;

            float score = (center - aim).LengthSquared;
            if (score < bestScore)
            {
                bestScore = score;
                best = node;
            }
        }

        return best;
    }

    private void DrawLockReticle(Vector2 screen)
    {
        CameraComponent? cam = CurrentScene.ActiveCamera;
        if (cam == null)
            return;

        if (_lockedTarget != null)
        {
            if (TryGetTargetScreenRect(_lockedTarget, cam, screen, out Vector2 pos, out Vector2 size, out _))
            {
                Vector4 color = new Vector4(1f, 0.25f, 0.2f, 0.95f);
                DrawLockPyramid(pos, size, color);
            }
            return;
        }

        if (_lockCandidate == null)
            return;

        if (!TryGetTargetScreenRect(_lockCandidate, cam, screen, out Vector2 cPos, out Vector2 cSize, out _))
            return;

        // Soft yellow → hotter as acquire progresses.
        float t = Math.Clamp(_lockAcquireTimer / LockAcquireSeconds, 0f, 1f);
        Vector4 boxColor = Vector4.Lerp(
            new Vector4(0.95f, 0.9f, 0.25f, 0.85f),
            new Vector4(1f, 0.55f, 0.15f, 0.95f),
            t);
        RenderRectOutline(cPos, cSize, boxColor, LockLineThickness);
    }

    private void DrawLockPyramid(Vector2 rectPos, Vector2 rectSize, Vector4 color)
    {
        // 4-point diamond (pyramid silhouette) fitted to the target screen bounds.
        float minX = rectPos.X;
        float minY = rectPos.Y;
        float maxX = rectPos.X + rectSize.X;
        float maxY = rectPos.Y + rectSize.Y;
        float cx = (minX + maxX) * 0.5f;
        float cy = (minY + maxY) * 0.5f;

        Vector2 top = new Vector2(cx, minY);
        Vector2 right = new Vector2(maxX, cy);
        Vector2 bottom = new Vector2(cx, maxY);
        Vector2 left = new Vector2(minX, cy);

        RenderLine(top, right, color, LockLineThickness);
        RenderLine(right, bottom, color, LockLineThickness);
        RenderLine(bottom, left, color, LockLineThickness);
        RenderLine(left, top, color, LockLineThickness);
    }

    private bool TryGetTargetScreenRect(
        GameNode node,
        CameraComponent cam,
        Vector2 screen,
        out Vector2 rectPos,
        out Vector2 rectSize,
        out Vector2 center)
    {
        rectPos = Vector2.Zero;
        rectSize = Vector2.Zero;
        center = Vector2.Zero;

        if (!TryGetSubtreeWorldBounds(node, out BoundingBox aabb))
        {
            // Fallback: small box around the node origin.
            float r = 1.5f;
            aabb = new BoundingBox(
                node.WorldPosition - new Vector3(r),
                node.WorldPosition + new Vector3(r));
        }

        float minX = float.MaxValue, minY = float.MaxValue;
        float maxX = float.MinValue, maxY = float.MinValue;
        int projected = 0;

        Vector3[] corners =
        {
            new Vector3(aabb.Min.X, aabb.Min.Y, aabb.Min.Z),
            new Vector3(aabb.Max.X, aabb.Min.Y, aabb.Min.Z),
            new Vector3(aabb.Min.X, aabb.Max.Y, aabb.Min.Z),
            new Vector3(aabb.Max.X, aabb.Max.Y, aabb.Min.Z),
            new Vector3(aabb.Min.X, aabb.Min.Y, aabb.Max.Z),
            new Vector3(aabb.Max.X, aabb.Min.Y, aabb.Max.Z),
            new Vector3(aabb.Min.X, aabb.Max.Y, aabb.Max.Z),
            new Vector3(aabb.Max.X, aabb.Max.Y, aabb.Max.Z),
        };

        for (int i = 0; i < corners.Length; i++)
        {
            if (!NodeInteractionSystem.TryProjectToScreen(corners[i], cam, screen, out Vector2 sp))
                continue;
            projected++;
            minX = MathF.Min(minX, sp.X);
            minY = MathF.Min(minY, sp.Y);
            maxX = MathF.Max(maxX, sp.X);
            maxY = MathF.Max(maxY, sp.Y);
        }

        if (projected == 0)
            return false;

        // Pad + clamp to a readable minimum size.
        minX -= LockReticlePadding;
        minY -= LockReticlePadding;
        maxX += LockReticlePadding;
        maxY += LockReticlePadding;

        float w = MathF.Max(maxX - minX, LockReticleMinSize);
        float h = MathF.Max(maxY - minY, LockReticleMinSize);
        float cx = (minX + maxX) * 0.5f;
        float cy = (minY + maxY) * 0.5f;
        rectPos = new Vector2(cx - w * 0.5f, cy - h * 0.5f);
        rectSize = new Vector2(w, h);
        center = new Vector2(cx, cy);
        return true;
    }

    private static bool TryGetSubtreeWorldBounds(GraphNode root, out BoundingBox aabb)
    {
        aabb = default;
        bool any = false;
        CollectSubtreeBounds(root, ref aabb, ref any);
        return any;
    }

    private static void CollectSubtreeBounds(GraphNode node, ref BoundingBox aabb, ref bool any)
    {
        foreach (var comp in node.Components)
        {
            Mesh? mesh = comp is StaticMeshComponent sm ? sm.Mesh
                : comp is SkeletalMeshComponent sk ? sk.Mesh : null;
            if (mesh == null)
                continue;

            Matrix4 world = comp.Owner?.WorldMatrix ?? node.WorldMatrix;
            BoundingBox worldBox = mesh.LocalAABB.Transform(world);
            aabb = any ? BoundingBox.Union(aabb, worldBox) : worldBox;
            any = true;
        }

        foreach (var child in node.Children)
        {
            if (child is GraphNode gn)
                CollectSubtreeBounds(gn, ref aabb, ref any);
        }
    }

    private void ClearHardLock()
    {
        _lockedTarget = null;
        _lockCandidate = null;
        _lockAcquireTimer = 0f;
        PublishLockState(null, null, 0f);
    }

    private void ClearLockState()
    {
        ClearHardLock();
    }

    private void DrawCrosshair(Vector2 screen)
    {
        if (_crosshair == null)
            return;

        float w = _crosshair.Width > 1 ? _crosshair.Width : 32f;
        float h = _crosshair.Height > 1 ? _crosshair.Height : 32f;
        w = Math.Min(w, 114f);
        h = Math.Min(h, 114f);
        Vector2 size = new Vector2(w, h);
        Vector2 center = (screen - size) * 0.5f;
        Vector2 pos = center + _offset;
        RenderTexture(_crosshair, pos, size);
    }

    private void DrawAccelerationMeter(Vector2 screen)
    {
        Tex2D? white = GameManager.BlankWhite;
        if (white == null)
            return;

        float x = AccelBarMargin;
        float y = screen.Y - AccelBarMargin - AccelBarHeight;
        Vector2 boxPos = new Vector2(x, y);
        Vector2 boxSize = new Vector2(AccelBarWidth, AccelBarHeight);

        RenderTexture(white, boxPos, boxSize, new Vector4(0.05f, 0.08f, 0.12f, 0.75f));

        float t = Math.Clamp(
            StarshipNode.Acceleration / StarshipNode.MaxAcceleration,
            0f,
            1f);
        if (t > 1e-4f)
        {
            float fillH = AccelBarHeight * t;
            Vector2 fillPos = new Vector2(x, y + AccelBarHeight - fillH);
            Vector2 fillSize = new Vector2(AccelBarWidth, fillH);
            RenderTexture(white, fillPos, fillSize, new Vector4(0.35f, 0.95f, 1f, 0.9f));
        }

        Vector4 edge = new Vector4(0.55f, 0.85f, 1f, 0.85f);
        float th = 1.5f;
        RenderTexture(white, boxPos, new Vector2(boxSize.X, th), edge);
        RenderTexture(white, new Vector2(x, y + boxSize.Y - th), new Vector2(boxSize.X, th), edge);
        RenderTexture(white, boxPos, new Vector2(th, boxSize.Y), edge);
        RenderTexture(white, new Vector2(x + boxSize.X - th, y), new Vector2(th, boxSize.Y), edge);
    }

    private void DrawMissileCounter(Vector2 screen)
    {
        Tex2D? white = GameManager.BlankWhite;
        if (white == null)
            return;

        const float cell = 10f;
        const float gap = 3f;
        const int perRow = 8;
        int total = Math.Max(0, StarshipNode.MissilesRemaining);
        int rows = Math.Max(1, (16 + perRow - 1) / perRow);

        float blockW = perRow * cell + (perRow - 1) * gap;
        float blockH = rows * cell + (rows - 1) * gap;
        float x0 = AccelBarMargin + AccelBarWidth + 12f;
        float y0 = screen.Y - AccelBarMargin - blockH;

        for (int i = 0; i < 16; i++)
        {
            int row = i / perRow;
            int col = i % perRow;
            float x = x0 + col * (cell + gap);
            float y = y0 + row * (cell + gap);
            bool filled = i < total;
            Vector4 color = filled
                ? new Vector4(1f, 0.75f, 0.2f, 0.95f)
                : new Vector4(0.15f, 0.15f, 0.18f, 0.55f);
            RenderTexture(white, new Vector2(x, y), new Vector2(cell, cell * 0.45f), color);
        }
    }

    private void DrawRadar(Vector2 screen)
    {
        Tex2D? white = GameManager.BlankWhite;
        if (white == null)
            return;

        float radarX = screen.X - RadarMargin - RadarWidth;
        float radarY = screen.Y - RadarMargin - RadarHeight;
        Vector2 radarPos = new Vector2(radarX, radarY);
        Vector2 radarSize = new Vector2(RadarWidth, RadarHeight);

        RenderTexture(white, radarPos, radarSize, new Vector4(0.02f, 0.06f, 0.04f, 0.7f));

        Vector4 edge = new Vector4(0.2f, 0.7f, 0.35f, 0.85f);
        float th = 1.5f;
        RenderTexture(white, radarPos, new Vector2(radarSize.X, th), edge);
        RenderTexture(white, new Vector2(radarX, radarY + radarSize.Y - th), new Vector2(radarSize.X, th), edge);
        RenderTexture(white, radarPos, new Vector2(th, radarSize.Y), edge);
        RenderTexture(white, new Vector2(radarX + radarSize.X - th, radarY), new Vector2(th, radarSize.Y), edge);

        float halfW = RadarWidth * 0.5f;
        float halfH = RadarHeight * 0.5f;
        float playerBlip = PlayerBlipSize;
        Vector2 playerPos = new Vector2(
            radarX + halfW - playerBlip * 0.5f,
            radarY + halfH - playerBlip * 0.5f);
        RenderTexture(white, playerPos, new Vector2(playerBlip, playerBlip), new Vector4(0.2f, 1f, 0.35f, 1f));

        GameNode? player = PlayerNode;
        if (player == null)
            return;

        float halfBlip = TrackBlipSize * 0.5f;
        Vector4 blipColor = new Vector4(1f, 0.35f, 0.2f, 1f);

        for (int i = TrackableNodes.Count - 1; i >= 0; i--)
        {
            GameNode? node = TrackableNodes[i];
            if (node == null || ReferenceEquals(node, player))
            {
                if (node == null)
                    TrackableNodes.RemoveAt(i);
                continue;
            }

            Vector3 offset = node.WorldPosition - player.WorldPosition;
            Vector3 fwd = player.TransformDirection(StarshipNode.NoseLocal);
            Vector3 right = player.TransformDirection(Vector3.UnitX);
            Vector3 up = player.TransformDirection(Vector3.UnitY);
            if (fwd.LengthSquared > 1e-8f) fwd.Normalize();
            if (right.LengthSquared > 1e-8f) right.Normalize();
            if (up.LengthSquared > 1e-8f) up.Normalize();

            float lx = Vector3.Dot(offset, right);
            float ly = Vector3.Dot(offset, up);
            float lz = Vector3.Dot(offset, fwd);

            float ny;
            float nx;
            if (lz < 0f)
            {
                ny = 1f;
                float azBack = MathF.Atan2(lx, Math.Max(-lz, 1e-4f));
                nx = Math.Clamp(-azBack / (MathF.PI * 0.5f), -1f, 1f);
            }
            else
            {
                float az = MathF.Atan2(lx, Math.Max(lz, 1e-4f));
                nx = Math.Clamp(-az / (MathF.PI * 0.5f), -1f, 1f);

                float forwardDist = MathF.Sqrt(lx * lx + lz * lz);
                float elev = MathF.Atan2(ly, Math.Max(forwardDist, 1e-4f));
                ny = Math.Clamp(-elev / (MathF.PI * 0.5f), -1f, 1f);
            }

            float px = radarX + halfW + nx * (halfW - halfBlip) - halfBlip;
            float py = radarY + halfH + ny * (halfH - halfBlip) - halfBlip;
            RenderTexture(white, new Vector2(px, py), new Vector2(TrackBlipSize, TrackBlipSize), blipColor);
        }
    }

    public override void OnDestroy()
    {
        Console.WriteLine("[GameHud] Destroyed");
        if (_hudUi != null)
        {
            RemoveUI(_hudUi);
            _hudUi = null;
        }
        _statusLabel = null;
        _crosshair = null;
        _offset = Vector2.Zero;
        ClearLockState();
        PublishAim();
    }

    private void PublishAim()
    {
        AimOffset = _offset;
        float r = MaxDistanceFromCenter > 1e-4f ? MaxDistanceFromCenter : 1f;
        AimNormalized = new Vector2(
            Math.Clamp(_offset.X / r, -1f, 1f),
            Math.Clamp(_offset.Y / r, -1f, 1f));
    }
}
