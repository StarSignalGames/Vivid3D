using System;
using System.IO;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Draw;
using Virtual3D.Input;
using Virtual3D.IO;
using Virtual3D.UI;

namespace Virtual3D.Core
{
    /// <summary>
    /// Optional project game cursor (Test Project / GamePlayer). Replaces the OS arrow at 24×24
    /// while the mouse is free for UI. Supports static images and engine-decoded .ani animation.
    /// Empty project setting = standard system cursor.
    /// </summary>
    public static class GameCursorOverlay
    {
        public const float SizePx = 24f;

        private static Tex2D? _staticTexture;
        private static AniCursorImporter.Clip? _aniClip;
        private static string? _loadedKey;
        private static int _aniStep;
        private static double _aniStepElapsed;
        private static bool _loggedMissing;
        private static bool _hostCursorSynced;

        /// <summary>True when a custom cursor should hide the OS pointer and be drawn in-game.</summary>
        public static bool IsActive
        {
            get
            {
                if (!ShouldReplaceOsCursor())
                    return false;
                return EnsureLoaded();
            }
        }

        public static bool ShouldReplaceOsCursor()
        {
            if (string.IsNullOrWhiteSpace(ProjectSettings.Current.GameCursorPath)
                && ProjectBuildBranding.ResolveShippedGameCursorAbsolutePath() == null)
                return false;
            if (GameInput.IsGameMouseLocked)
                return false;
            if (GameInput.MouseMode != MouseMode.GUI)
                return false;
            return ProjectInfo.IsStandaloneGamePlayer || ProjectInfo.UseProjectGameCursor;
        }

        /// <summary>Invalidate cached texture / animation (path changed or project reload).</summary>
        public static void Invalidate()
        {
            _staticTexture?.Dispose();
            _staticTexture = null;
            _aniClip?.Dispose();
            _aniClip = null;
            _loadedKey = null;
            _aniStep = 0;
            _aniStepElapsed = 0;
            _loggedMissing = false;
            _hostCursorSynced = false;
        }

        public static CursorState DesiredHostCursorState()
        {
            if (GameInput.IsGameMouseLocked || GameInput.EditorLookCursorGrabbed)
                return CursorState.Grabbed;
            if (GameInput.EditorLookCursorHidden)
                return CursorState.Hidden;
            if (IsActive && ProjectInfo.IsStandaloneGamePlayer)
                return CursorState.Hidden;
            return CursorState.Normal;
        }

        public static void Draw(Draw2D renderer, Vector2 localMouse)
        {
            if (!EnsureLoaded())
                return;

            // Keep OS pointer hidden while our sprite is drawn (SyncHostCursor may have run before load).
            if (!_hostCursorSynced)
            {
                GameInput.SyncHostCursor(GameManager.StateHost);
                _hostCursorSynced = true;
            }

            Tex2D? tex = CurrentFrameTexture();
            if (tex == null)
                return;

            AdvanceAnimation(GameManager.DeltaTime);
            tex = CurrentFrameTexture() ?? tex;
            tex.EnsureGpuUpload();
            renderer.DrawRect(localMouse, new Vector2(SizePx, SizePx), Vector4.One, tex);
        }

        private static Tex2D? CurrentFrameTexture()
        {
            if (_aniClip != null && _aniClip.StepCount > 0 && _aniClip.Frames.Length > 0)
            {
                int step = Math.Clamp(_aniStep, 0, _aniClip.StepCount - 1);
                int frame = _aniClip.Sequence[step];
                frame = Math.Clamp(frame, 0, _aniClip.Frames.Length - 1);
                return _aniClip.Frames[frame];
            }

            return _staticTexture;
        }

        private static void AdvanceAnimation(float dt)
        {
            if (_aniClip == null || _aniClip.StepCount <= 0 || dt <= 0f)
                return;

            _aniStepElapsed += dt;
            int guard = 0;
            while (guard++ < 64 && _aniStepElapsed >= _aniClip.StepDurations[_aniStep])
            {
                _aniStepElapsed -= _aniClip.StepDurations[_aniStep];
                _aniStep = (_aniStep + 1) % _aniClip.StepCount;
            }
        }

        private static bool EnsureLoaded()
        {
            string? rel = ProjectSettings.Current.GameCursorPath?.Trim();
            string? shipped = ProjectBuildBranding.ResolveShippedGameCursorAbsolutePath();
            if (string.IsNullOrEmpty(rel) && string.IsNullOrEmpty(shipped))
            {
                Invalidate();
                return false;
            }

            string key = !string.IsNullOrEmpty(rel)
                ? rel.Replace('\\', '/')
                : ("shipped:" + shipped!.Replace('\\', '/'));

            if ((_staticTexture != null || _aniClip != null)
                && string.Equals(_loadedKey, key, StringComparison.OrdinalIgnoreCase))
                return true;

            Invalidate();
            _loadedKey = key;

            try
            {
                if (!TryReadCursorBytes(rel, shipped, out byte[] bytes, out string resolvedExt, out string sourceLabel))
                {
                    if (!_loggedMissing)
                    {
                        Console.WriteLine($"[GameCursor] Missing cursor bytes (settings='{rel}', shipped='{shipped}')");
                        _loggedMissing = true;
                    }
                    _loadedKey = null;
                    return false;
                }

                if (AniCursorImporter.IsAniExtension(resolvedExt))
                {
                    _aniClip = AniCursorImporter.TryLoad(bytes);
                    if (_aniClip == null || _aniClip.Frames.Length == 0)
                    {
                        Console.WriteLine($"[GameCursor] ANI decode failed ({sourceLabel})");
                        _loadedKey = null;
                        return false;
                    }

                    Console.WriteLine($"[GameCursor] Loaded ANI ({_aniClip.Frames.Length} frames, {_aniClip.StepCount} steps) from {sourceLabel}");
                    _aniStep = 0;
                    _aniStepElapsed = 0;
                    return true;
                }

                _staticTexture = new Tex2D(bytes);
                Console.WriteLine($"[GameCursor] Loaded static cursor from {sourceLabel}");
                return _staticTexture != null;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameCursor] Load failed ({key}): {ex.Message}");
                Invalidate();
                return false;
            }
        }

        private static bool TryReadCursorBytes(
            string? configuredRel,
            string? shippedAbs,
            out byte[] bytes,
            out string ext,
            out string sourceLabel)
        {
            bytes = Array.Empty<byte>();
            ext = "";
            sourceLabel = "";

            // 1) Loose file Create Build copies next to game/
            if (!string.IsNullOrEmpty(shippedAbs) && File.Exists(shippedAbs))
            {
                bytes = File.ReadAllBytes(shippedAbs);
                ext = Path.GetExtension(shippedAbs);
                sourceLabel = shippedAbs;
                return bytes.Length > 16;
            }

            if (string.IsNullOrEmpty(configuredRel))
                return false;

            string key = configuredRel.Replace('\\', '/');
            ext = Path.GetExtension(key);

            string? root = ProjectInfo.CurrentProjectPath;
            if (!string.IsNullOrEmpty(root))
            {
                string abs = Path.IsPathRooted(key)
                    ? key
                    : Path.Combine(root, key.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(abs))
                {
                    bytes = File.ReadAllBytes(abs);
                    sourceLabel = abs;
                    return bytes.Length > 16;
                }
            }

            byte[]? vfs = ResourceManager.LoadVFileData(key);
            if (vfs != null && vfs.Length > 16)
            {
                bytes = vfs;
                sourceLabel = "vfs:" + key;
                return true;
            }

            return false;
        }
    }
}
