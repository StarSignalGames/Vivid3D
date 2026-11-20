using OpenTK.Mathematics;
using Keys = OpenTK.Windowing.GraphicsLibraryFramework.Keys;
using Vivid3D.Core;
using Vivid3D.Input;

namespace VirtualEditor.Mcp
{
    /// <summary>
    /// Synthetic input for the MCP bridge. The editor polls mouse/keyboard into the static <see cref="GameInput"/> every frame
    /// (LightWindow.OnUpdateFrameCore) and then runs <see cref="FramePhase.BeforeUpdate"/> callbacks just before the active state updates.
    /// While a script is active, <see cref="Tick"/> overwrites that polled state for one frame per step, so UI hover/click/drag/keys behave as if a user did it.
    /// With no script active nothing is touched and the real mouse/keyboard work as usual.
    /// </summary>
    public static class McpInput
    {
        public sealed class Step
        {
            public float? X;
            public float? Y;
            /// <summary>Bitmask of held mouse buttons (bit 0 left, 1 right, 2 middle).</summary>
            public int Buttons;
            public Keys[] Keys = Array.Empty<Keys>();
            public string? Text;
            public float Scroll;
        }

        private sealed class Script
        {
            public required List<Step> Steps;
            public int Index;
            public readonly TaskCompletionSource Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private static readonly object Gate = new();
        private static readonly Queue<Script> Pending = new();
        private static Script? _active;
        private static bool _installed;
        private static float _lastX, _lastY;

        public static void Install()
        {
            if (_installed) return;
            _installed = true;
            FrameDefer.Always(FramePhase.BeforeUpdate, Tick);
        }

        /// <summary>Queues steps (one per frame). The task completes after the last step has been applied.</summary>
        public static Task Run(List<Step> steps)
        {
            var s = new Script { Steps = steps };
            if (steps.Count == 0)
            {
                s.Done.SetResult();
                return s.Done.Task;
            }

            lock (Gate) Pending.Enqueue(s);
            return s.Done.Task;
        }

        private static void Tick()
        {
            if (_active == null)
            {
                lock (Gate)
                {
                    if (Pending.Count == 0) return;
                    _active = Pending.Dequeue();
                }

                _lastX = GameInput.MouseX;
                _lastY = GameInput.MouseY;
            }

            Script s = _active;
            Step step = s.Steps[s.Index++];

            float x = step.X ?? _lastX, y = step.Y ?? _lastY;
            float dx = x - _lastX, dy = y - _lastY;
            _lastX = x;
            _lastY = y;

            GameInput.MouseX = x;
            GameInput.MouseY = y;
            GameInput.MouseDeltaX = dx;
            GameInput.MouseDeltaY = dy;
            GameInput.ScreenMouseDeltaX = dx;
            GameInput.ScreenMouseDeltaY = dy;
            GameInput.ScreenMouseX += dx;
            GameInput.ScreenMouseY += dy;

            for (int i = 0; i < GameInput.MouseButtons.Length; i++)
                GameInput.MouseButtons[i] = (step.Buttons & (1 << i)) != 0;

            foreach (Keys k in step.Keys)
            {
                int idx = (int)k;
                if (idx >= 0 && idx < GameInput.Keys.Length) GameInput.Keys[idx] = true;
            }

            if (!string.IsNullOrEmpty(step.Text))
            {
                foreach (char c in step.Text)
                    GameInput.TypedChars.Add(c);
            }

            GameInput.MouseScrollDelta = new Vector2(0f, step.Scroll);

            if (s.Index >= s.Steps.Count)
            {
                _active = null;
                s.Done.TrySetResult();
            }
        }

        // ------------------------------------------------------------------ step builders

        public static List<Step> Click(float x, float y, int button, bool doubleClick)
        {
            int mask = 1 << button;
            var steps = new List<Step>
            {
                new() { X = x, Y = y },          // hover
                new() { X = x, Y = y },          // let hover/focus settle
                new() { X = x, Y = y, Buttons = mask },
                new() { X = x, Y = y }
            };
            if (doubleClick)
            {
                steps.Add(new Step { X = x, Y = y, Buttons = mask });
                steps.Add(new Step { X = x, Y = y });
            }

            return steps;
        }

        public static List<Step> Move(float x, float y) => new() { new Step { X = x, Y = y }, new Step { X = x, Y = y } };

        public static List<Step> Drag(float x0, float y0, float x1, float y1, int button, int moveSteps)
        {
            int mask = 1 << button;
            moveSteps = Math.Clamp(moveSteps, 2, 120);
            var steps = new List<Step> { new() { X = x0, Y = y0 }, new() { X = x0, Y = y0 }, new() { X = x0, Y = y0, Buttons = mask } };
            for (int i = 1; i <= moveSteps; i++)
            {
                float t = i / (float)moveSteps;
                steps.Add(new Step { X = x0 + (x1 - x0) * t, Y = y0 + (y1 - y0) * t, Buttons = mask });
            }

            steps.Add(new Step { X = x1, Y = y1, Buttons = mask });
            steps.Add(new Step { X = x1, Y = y1 });
            return steps;
        }

        public static List<Step> Scroll(float x, float y, float notches) => new()
        {
            new Step { X = x, Y = y },
            new Step { X = x, Y = y },
            new Step { X = x, Y = y, Scroll = notches },
            new Step { X = x, Y = y }
        };

        public static List<Step> Key(Keys key, Keys[] modifiers, int holdFrames)
        {
            var all = modifiers.Append(key).ToArray();
            var steps = new List<Step> { new() { Keys = modifiers } };
            for (int i = 0; i < Math.Clamp(holdFrames, 1, 60); i++)
                steps.Add(new Step { Keys = all });
            steps.Add(new Step { Keys = modifiers });
            steps.Add(new Step());
            return steps;
        }

        public static List<Step> Type(string text)
        {
            var steps = new List<Step>();
            const int perFrame = 6;
            for (int i = 0; i < text.Length; i += perFrame)
                steps.Add(new Step { Text = text.Substring(i, Math.Min(perFrame, text.Length - i)) });
            steps.Add(new Step());
            return steps;
        }

        public static List<Step> Settle(int frames) => Enumerable.Range(0, Math.Clamp(frames, 1, 60)).Select(_ => new Step()).ToList();

        public static bool TryParseKey(string name, out Keys key)
        {
            string n = name.Trim().Replace(" ", "");
            switch (n.ToLowerInvariant())
            {
                case "ctrl": case "control": key = Keys.LeftControl; return true;
                case "shift": key = Keys.LeftShift; return true;
                case "alt": key = Keys.LeftAlt; return true;
                case "esc": key = Keys.Escape; return true;
                case "return": case "enter": key = Keys.Enter; return true;
                case "del": key = Keys.Delete; return true;
                case "bksp": case "backspace": key = Keys.Backspace; return true;
                case "space": key = Keys.Space; return true;
                case "pgup": key = Keys.PageUp; return true;
                case "pgdn": key = Keys.PageDown; return true;
            }

            if (n.Length == 1 && char.IsDigit(n[0])) return Enum.TryParse($"D{n}", true, out key);
            return Enum.TryParse(n, true, out key);
        }
    }
}
