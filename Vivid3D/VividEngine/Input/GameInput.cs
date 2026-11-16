using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Vivid3D.Core;

namespace Vivid3D.Input
{
    public enum MouseMode
    {
        Game,
        GUI
    }

    /// <summary>Static input services for the game: the mouse mode, coordinate offsets, and whether the user interface is blocking gameplay input.</summary>
    public static class GameInput
    {
        private static Stack<Vector2> _offsetStack = new Stack<Vector2>();
        private static Vector2 _currentOffset = Vector2.Zero;

        public static void PushCoordinateOffset(Vector2 offset)
        {
            _offsetStack.Push(offset);
            _currentOffset += offset;
        }

        public static void PopCoordinateOffset()
        {
            if (_offsetStack.Count > 0)
            {
                _currentOffset -= _offsetStack.Pop();
            }
        }

        /// <summary>Scene-view size while the editor is in play mode (for game-node mouse picking).</summary>
        public static Vector2 PlayViewportSize { get; set; }

        /// <summary>Mouse position in play-viewport coordinates while the editor is in play mode.</summary>
        public static Vector2 PlayMousePosition { get; set; }

        /// <summary>True while the editor's scene view owns the play viewport size and mouse (editor play mode).
        /// GameState must not overwrite them with the whole window's size and raw window mouse coordinates.</summary>
        public static bool PlayInputFromEditor { get; set; }

        /// <summary>
        /// Game: cursor locked for look (unlimited turn). GUI: free cursor for in-game UI.
        /// </summary>
        public static MouseMode MouseMode { get; set; } = MouseMode.GUI;

        /// <summary>
        /// True when in-game UI owns the cursor (<see cref="MouseMode.GUI"/>).
        /// Gameplay facades (<see cref="GetMovement"/>, look, Jump/Fire/Interact/…) return idle
        /// so menus like PlayerMenu do not leave WASD driving the FPS controller.
        /// </summary>
        public static bool IsGuiMode => MouseMode == MouseMode.GUI;

        /// <summary>Alias for <see cref="IsGuiMode"/> — gameplay input should be ignored.</summary>
        public static bool BlocksGameplayInput => IsGuiMode;

        /// <summary>True when play mode is active and the cursor should be grabbed for look.</summary>
        public static bool IsGameMouseLocked =>
            MouseMode == MouseMode.Game
            && ProjectInfo.CurrentRunMode == RunMode.Playing
            && !SuppressHostCursorGrab;

        /// <summary>
        /// When true, <see cref="SyncHostCursor"/> keeps the host cursor free even in Game mouse mode.
        /// Used by embedded Game Preview during menus/intro so chrome stays draggable; cleared
        /// when a <c>GameState</c> is active so look grab matches S3DEditor play.
        /// </summary>
        public static bool SuppressHostCursorGrab { get; set; }

        /// <summary>Apply <see cref="CursorState"/> on the host for the current <see cref="MouseMode"/>.</summary>
        public static void SyncHostCursor(IStateHost? host)
        {
            if (host == null) return;
            CursorState desired = GameCursorOverlay.DesiredHostCursorState();
            if (host.CursorState != desired)
                host.CursorState = desired;
        }

        /// <summary>
        /// While the cursor is free for UI during play, look deltas must stay zero so FPS
        /// controllers and other gameplay code that read <see cref="MouseDeltaX"/> /
        /// <see cref="GetLook"/> do not rotate the view. Editor (non-play) keeps deltas.
        /// </summary>
        public static void SuppressLookDeltaInGuiMode()
        {
            if (MouseMode == MouseMode.GUI && ProjectInfo.CurrentRunMode == RunMode.Playing)
            {
                MouseDeltaX = 0f;
                MouseDeltaY = 0f;
            }
        }

        /// <summary>
        /// When true, the next LightWindow mouse sample re-baselines screen position so a
        /// Grabbed/pointer-lock transition does not become a huge look yaw (esp. Wayland).
        /// </summary>
        public static bool ResetScreenMouseBaseline { get; set; }

        /// <summary>Switch mouse mode and sync the host cursor immediately.</summary>
        public static void SetMouseMode(MouseMode mode, IStateHost? host = null)
        {
            MouseMode = mode;
            // Game look needs host grab / warp. Leaving SuppressHostCursorGrab true after
            // main-menu Exit→Play confines deltas to the screen and clamps yaw.
            if (mode == MouseMode.Game)
            {
                SuppressHostCursorGrab = false;
                // Pointer-lock / Grabbed recenters the cursor — swallow that teleport as look.
                ResetScreenMouseBaseline = true;
                SuppressMouseDeltaFrames = Math.Max(SuppressMouseDeltaFrames, 4);
                // Drop any keys held from editor UI / focus so WASD cannot phantom-drive.
                ClearDigitalInput();
                SuppressGameplayInputFrames = Math.Max(SuppressGameplayInputFrames, 8);
                MouseDeltaX = 0f;
                MouseDeltaY = 0f;
                ScreenMouseDeltaX = 0f;
                ScreenMouseDeltaY = 0f;
            }
            SuppressLookDeltaInGuiMode();
            SyncHostCursor(host ?? GameManager.StateHost);
        }

        public static float MouseX;
        public static float MouseY;
        public static float MouseDeltaX;
        public static float MouseDeltaY;
        public static float ScreenMouseDeltaX;
        public static float ScreenMouseDeltaY;

        /// <summary>
        /// True per-update cursor delta (OS GetCursorPos). Use for editor look/orbit/pan —
        /// <see cref="MouseDeltaX"/> from OpenTK is often 0 at uncapped rates.
        /// </summary>
        public static Vector2 TrueMouseDelta => new Vector2(ScreenMouseDeltaX, ScreenMouseDeltaY);

        /// <summary>
        /// When &gt; 0, the next input sample(s) zero mouse deltas (used after SetCursorPos wraps
        /// so the teleport does not rotate/translate/orbit).
        /// </summary>
        public static int SuppressMouseDeltaFrames { get; set; }

        /// <summary>
        /// Editor RMB look / orbit hides the OS cursor and wraps at the monitor edge.
        /// <see cref="GameCursorOverlay.DesiredHostCursorState"/> reads this.
        /// </summary>
        public static bool EditorLookCursorHidden { get; set; }

        /// <summary>
        /// Editor RMB look grabs the cursor the same way play-mode FPS look does,
        /// so <see cref="MouseDeltaX"/> is raw relative motion instead of a polled screen position.
        /// </summary>
        public static bool EditorLookCursorGrabbed { get; set; }

        /// <summary>
        /// Editor RMB look, invoked from the window update immediately after the mouse
        /// poll. Same sample the FPS controller reads later in the frame — not buried
        /// in the UI tree walk.
        /// </summary>
        public static Action? EditorLookTick;

        public static void ConsumeMouseDeltaSuppression()
        {
            if (SuppressMouseDeltaFrames <= 0)
                return;
            MouseDeltaX = 0f;
            MouseDeltaY = 0f;
            ScreenMouseDeltaX = 0f;
            ScreenMouseDeltaY = 0f;
            SuppressMouseDeltaFrames--;
        }
        public static bool[] MouseButtons = new bool[(int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Last];
        private static bool[] _prevMouseButtons = new bool[(int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Last];
        private static float[] _clickTimer = new float[(int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Last];
        private static bool[] _doubleClicked = new bool[(int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Last];
        public const float DoubleClickThreshold = 0.3f;

        public static List<char> TypedChars = new List<char>();
        public static bool[] Keys = new bool[(int)OpenTK.Windowing.GraphicsLibraryFramework.Keys.LastKey];
        private static bool[] _prevKeys = new bool[(int)OpenTK.Windowing.GraphicsLibraryFramework.Keys.LastKey];

        /// <summary>
        /// Named GLFW keys only. Do NOT poll every int in 0..LastKey — that range is sparse and
        /// invalid codes have returned false positives on Linux/Wayland (phantom WASD / spin-off).
        /// </summary>
        private static readonly OpenTK.Windowing.GraphicsLibraryFramework.Keys[] PollKeys =
            Enum.GetValues<OpenTK.Windowing.GraphicsLibraryFramework.Keys>()
                .Where(k => (int)k >= 0 && (int)k < (int)OpenTK.Windowing.GraphicsLibraryFramework.Keys.LastKey)
                .Distinct()
                .ToArray();

        /// <summary>Frames to ignore WASD/look after Play (focus / pointer-lock settle).</summary>
        public static int SuppressGameplayInputFrames { get; set; }

        public static float DeltaTime;

        /// <summary>
        /// Sample keyboard into <see cref="Keys"/>. Clears first, then writes only named key codes.
        /// Safe on Windows and Linux.
        /// </summary>
        public static void PollKeyboard(KeyboardState keyboard)
        {
            Array.Clear(Keys);
            for (int i = 0; i < PollKeys.Length; i++)
            {
                var key = PollKeys[i];
                int idx = (int)key;
                Keys[idx] = keyboard.IsKeyDown(key);
            }
        }

        /// <summary>Zero key + mouse button state (call when entering Play so UI clicks don't stick).</summary>
        public static void ClearDigitalInput()
        {
            Array.Clear(Keys);
            Array.Clear(_prevKeys);
            Array.Clear(MouseButtons);
            Array.Clear(_prevMouseButtons);
            MouseDeltaX = 0f;
            MouseDeltaY = 0f;
            ScreenMouseDeltaX = 0f;
            ScreenMouseDeltaY = 0f;
        }

        public static Func<string>? GetClipboardFunc;
        public static Action<string>? SetClipboardAction;

        public static string ClipboardString 
        { 
            get
            {
                try
                {
                    return GetClipboardFunc?.Invoke() ?? "";
                }
                catch
                {
                    return "";
                }
            }
            set
            {
                try
                {
                    SetClipboardAction?.Invoke(value);
                }
                catch
                {
                }
            }
        }

        public static Vector2 MousePosition => new Vector2(MouseX, MouseY);
        public static OpenTK.Mathematics.Vector2 MouseScrollDelta;

        /// <summary>Mouse wheel movement this frame (notches; + = wheel pushed away from the user). A plain
        /// property so scripts can read it without touching the field.</summary>
        public static float MouseWheelY => MouseScrollDelta.Y;

        private static uint _inputFrameId;
        private static uint _scrollConsumedFrameId;

        public static void BeginInputFrame() => _inputFrameId++;

        /// <summary>Returns true once per input frame so wheel is never applied twice.</summary>
        public static bool TryConsumeScrollDelta(out OpenTK.Mathematics.Vector2 delta)
        {
            delta = MouseScrollDelta;
            if (delta == OpenTK.Mathematics.Vector2.Zero)
                return false;
            if (_scrollConsumedFrameId == _inputFrameId)
                return false;

            _scrollConsumedFrameId = _inputFrameId;
            return true;
        }

        /// <summary>Cursor position in screen (desktop) coordinates.</summary>
        public static float ScreenMouseX;
        public static float ScreenMouseY;
        public static OpenTK.Mathematics.Vector2 ScreenMousePosition =>
            new OpenTK.Mathematics.Vector2(ScreenMouseX, ScreenMouseY);

        /// <summary>Real (wall-clock) seconds since the process started, updated each input frame. Use for timing
        /// presses; the game's frame clock can run at a different speed to real time.</summary>
        public static double WallSeconds { get; private set; }

        // Presses latched from real mouse-down events (see LatchMouseDown). Polling the button state once per frame
        // misses a click that goes down and up inside one frame, so a fast double-click arrived as nothing.
        private static readonly bool[] _latchedPress = new bool[(int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Last];
        private static readonly bool[] _latchedDouble = new bool[(int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Last];
        private static readonly bool[] _pressThisFrame = new bool[(int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Last];
        private static readonly bool[] _doubleThisFrame = new bool[(int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Last];
        private static readonly long[] _lastDownTicks = new long[(int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Last];
        private static readonly bool[] _suppressPoll = new bool[(int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Last];
        public const double LatchDoubleClickSeconds = 0.5;

        /// <summary>Called from the window's mouse-down event (main thread), so no press is lost between frames.</summary>
        public static void LatchMouseDown(int button)
        {
            if (button < 0 || button >= _latchedPress.Length) return;
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            _latchedPress[button] = true;
            if (_lastDownTicks[button] != 0
                && (now - _lastDownTicks[button]) / (double)System.Diagnostics.Stopwatch.Frequency <= LatchDoubleClickSeconds)
            {
                _latchedDouble[button] = true;
                _lastDownTicks[button] = 0;   // a third quick press is a single press
            }
            else
            {
                _lastDownTicks[button] = now;
            }
        }

        public static void Update(float dt)
        {
            DeltaTime = dt;
            WallSeconds = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
            for (int i = 0; i < MouseButtons.Length; i++)
            {
                // One physical press can arrive twice: as a window mouse-down event (latched) and as a change in the
                // per-frame button poll. Count it once: a latched press suppresses the poll edge until the button is up.
                bool latched = _latchedPress[i];
                bool polled = MouseButtons[i] && !_prevMouseButtons[i];
                if (latched)
                    _suppressPoll[i] = true;
                if (!MouseButtons[i])
                    _suppressPoll[i] = false;
                _pressThisFrame[i] = latched || (polled && !_suppressPoll[i]);
                _doubleThisFrame[i] = _latchedDouble[i];
                _latchedPress[i] = false;
                _latchedDouble[i] = false;

                _doubleClicked[i] = false;
                _clickTimer[i] += dt;

                if (MouseButtons[i] && !_prevMouseButtons[i]) // IsButtonPressed
                {
                    if (_clickTimer[i] < DoubleClickThreshold)
                    {
                        _doubleClicked[i] = true;
                        _clickTimer[i] = DoubleClickThreshold; // Prevent immediate repeat
                    }
                    else
                    {
                        _clickTimer[i] = 0;
                    }
                }

                _prevMouseButtons[i] = MouseButtons[i];
            }
            for (int i = 0; i < Keys.Length; i++)
            {
                _prevKeys[i] = Keys[i];
            }
            TypedChars.Clear();
            MouseScrollDelta = OpenTK.Mathematics.Vector2.Zero;
        }

        public static bool IsButtonDown(int button)
        {
            if (button < 0 || button >= MouseButtons.Length) return false;
            return MouseButtons[button];
        }

        public static bool IsButtonPressed(int button)
        {
            if (button < 0 || button >= MouseButtons.Length) return false;
            return _pressThisFrame[button];
        }

        public static bool IsButtonReleased(int button)
        {
            if (button < 0 || button >= MouseButtons.Length) return false;
            return !MouseButtons[button] && _prevMouseButtons[button];
        }

        public static bool IsDoubleClicked(int button)
        {
            if (button < 0 || button >= _doubleClicked.Length) return false;
            return _doubleClicked[button] || _doubleThisFrame[button];
        }

        public static bool IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys key)
        {
            int k = (int)key;
            if (k < 0 || k >= Keys.Length) return false;
            return Keys[k];
        }

        public static bool IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys key)
        {
            int k = (int)key;
            if (k < 0 || k >= Keys.Length) return false;
            return Keys[k] && !_prevKeys[k];
        }

        public enum InputType
        {
            X360,
            PS4,
            MouseKB
        }

        public static InputType CurrentInputType { get; set; } = InputType.MouseKB;

        public static OpenTK.Mathematics.Vector2 GetMovement()
        {
            if (BlocksGameplayInput || SuppressGameplayInputFrames > 0)
                return OpenTK.Mathematics.Vector2.Zero;

            if (CurrentInputType == InputType.MouseKB)
            {
                float x = 0;
                float y = 0;

                if (IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.W)) y -= 1;
                if (IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.S)) y += 1;
                if (IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.A)) x -= 1;
                if (IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.D)) x += 1;

                var vec = new OpenTK.Mathematics.Vector2(x, y);
                if (vec.LengthSquared > 0) vec.Normalize();
                return vec;
            }

            return OpenTK.Mathematics.Vector2.Zero;
        }

        public static bool GetPrimary()
        {
            if (BlocksGameplayInput)
                return false;
            if (CurrentInputType == InputType.MouseKB)
            {
                return IsButtonPressed((int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left);
            }
            return false;
        }

        public static OpenTK.Mathematics.Vector2 GetLook()
        {
            // GUI cursor must not drive camera look — deltas are also zeroed at sample time.
            if (BlocksGameplayInput || SuppressGameplayInputFrames > 0)
                return OpenTK.Mathematics.Vector2.Zero;

            if (CurrentInputType == InputType.MouseKB)
            {
                // Drop pathological samples (pointer-lock engage / OS warp) on every platform.
                const float maxPx = 120f;
                const float deadzonePx = 0.35f;
                float dx = MouseDeltaX;
                float dy = MouseDeltaY;
                if (MathF.Abs(dx) > maxPx || MathF.Abs(dy) > maxPx)
                    return OpenTK.Mathematics.Vector2.Zero;
                if (MathF.Abs(dx) < deadzonePx) dx = 0f;
                if (MathF.Abs(dy) < deadzonePx) dy = 0f;
                if (dx == 0f && dy == 0f)
                    return OpenTK.Mathematics.Vector2.Zero;
                return new OpenTK.Mathematics.Vector2(dx, dy);
            }

            return OpenTK.Mathematics.Vector2.Zero;
        }

        /// <summary>Call once per frame after polling (decrements play-enter grace).</summary>
        public static void TickGameplayInputSuppression()
        {
            if (SuppressGameplayInputFrames > 0)
                SuppressGameplayInputFrames--;
        }

        #region Named Mapping System

        public static float GetAxisValue(string axisName)
        {
            if (CurrentInputType == InputType.MouseKB)
            {
                switch (axisName)
                {
                    case "Horizontal":
                        if (BlocksGameplayInput) return 0f;
                        float h = 0;
                        if (IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.D)) h += 1;
                        if (IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.A)) h -= 1;
                        return h;
                    case "Vertical":
                        if (BlocksGameplayInput) return 0f;
                        float v = 0;
                        if (IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.W)) v += 1;
                        if (IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.S)) v -= 1;
                        return v;
                    case "LookHorizontal": return BlocksGameplayInput ? 0f : MouseDeltaX;
                    case "LookVertical": return BlocksGameplayInput ? 0f : MouseDeltaY;
                    case "MouseX": return MouseX;
                    case "MouseY": return MouseY;
                }
            }
            return 0;
        }

        public static bool IsActionDown(string actionName)
        {
            if (BlocksGameplayInput)
                return false;
            if (CurrentInputType == InputType.MouseKB)
            {
                switch (actionName)
                {
                    case "Jump": return IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Space);
                    case "Fire": return IsButtonDown((int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left);
                    case "Interact": return IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.E);
                    case "ShowQuestPath": return IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Q);
                    case "Sprint":
                        return IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftShift)
                            || IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightShift);
                    case "Crouch":
                        return IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.C)
                            || IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftAlt);
                }
            }
            return false;
        }

        public static bool IsActionPressed(string actionName)
        {
            if (BlocksGameplayInput)
                return false;
            if (CurrentInputType == InputType.MouseKB)
            {
                switch (actionName)
                {
                    case "Jump": return IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Space);
                    case "Fire": return IsButtonPressed((int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left);
                    case "Interact": return IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.E);
                    case "ShowQuestPath": return IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Q);
                    case "Sprint":
                        return IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftShift)
                            || IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightShift);
                    case "Crouch":
                        return IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.C)
                            || IsKeyPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftAlt);
                }
            }
            return false;
        }

        public static bool IsActionReleased(string actionName)
        {
            if (BlocksGameplayInput)
                return false;
            if (CurrentInputType == InputType.MouseKB)
            {
                switch (actionName)
                {
                    case "Jump": return !IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Space) && _prevKeys[(int)OpenTK.Windowing.GraphicsLibraryFramework.Keys.Space];
                    case "Fire": return IsButtonReleased((int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left);
                    case "Interact": return !IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.E) && _prevKeys[(int)OpenTK.Windowing.GraphicsLibraryFramework.Keys.E];
                    case "ShowQuestPath": return !IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Q) && _prevKeys[(int)OpenTK.Windowing.GraphicsLibraryFramework.Keys.Q];
                    case "Sprint":
                        return (!IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftShift) && _prevKeys[(int)OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftShift])
                            || (!IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightShift) && _prevKeys[(int)OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightShift]);
                    case "Crouch":
                        return (!IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.C) && _prevKeys[(int)OpenTK.Windowing.GraphicsLibraryFramework.Keys.C])
                            || (!IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftAlt) && _prevKeys[(int)OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftAlt]);
                }
            }
            return false;
        }

        #endregion
    }
}
