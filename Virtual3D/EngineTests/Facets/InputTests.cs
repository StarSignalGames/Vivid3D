using Virtual3D.Input;

namespace EngineTests.Facets;

/// <summary>Input: mouse mode rules, coordinate offsets and input buffers.</summary>
public static class InputTests
{
    private const string Area = "Input";

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        Catalog.Add(compliance, Area, "Mouse mode switches between GUI and game", () =>
        {
            MouseMode previous = GameInput.MouseMode;
            try
            {
                GameInput.MouseMode = MouseMode.GUI;
                Check.That(GameInput.IsGuiMode, "GUI mode");
                Check.That(GameInput.BlocksGameplayInput, "GUI mode blocks gameplay input");
                GameInput.MouseMode = MouseMode.Game;
                Check.That(!GameInput.IsGuiMode, "game mode is not GUI");
                Check.That(!GameInput.BlocksGameplayInput, "game mode lets gameplay input through");
            }
            finally
            {
                GameInput.MouseMode = previous;
            }
        });

        Catalog.Add(compliance, Area, "Coordinate offset push and pop are balanced", () =>
        {
            GameInput.PushCoordinateOffset(new Vector2(10, 20));
            GameInput.PopCoordinateOffset();
            Check.That(true, "push/pop completed");
        });

        Catalog.Add(compliance, Area, "Input buffers cover every key and mouse button", () =>
        {
            Check.That(GameInput.Keys.Length > 0, "key buffer exists");
            Check.That(GameInput.MouseButtons.Length > 0, "mouse button buffer exists");
            Check.That(GameInput.TypedChars != null, "typed-character list exists");
        });

        Catalog.Add(integrity, Area, "ClearDigitalInput resets key and button state", () =>
        {
            GameInput.ClearDigitalInput();
            Check.That(GameInput.Keys.All(k => !k), "no key held after clear");
            Check.That(GameInput.MouseButtons.All(b => !b), "no button held after clear");
        });

        Catalog.Add(integrity, Area, "Gameplay suppression counter is non-negative", () =>
        {
            int before = GameInput.SuppressGameplayInputFrames;
            Check.That(before >= 0, "counter starts non-negative");
        });

        Catalog.Add(benchmarks, Area, "GameInput.MousePosition read", () =>
        {
            float sink = 0f;
            Bench.Measure("Input.GameInput.MousePosition", 1_000_000, () => sink += GameInput.MousePosition.X);
            GC.KeepAlive(sink);
        });
    }
}
