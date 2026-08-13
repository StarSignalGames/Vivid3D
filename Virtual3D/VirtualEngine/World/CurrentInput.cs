using OpenTK.Mathematics;
using Virtual3D.Input;

namespace Virtual3D.World
{
    /// <summary>Thin play-mode input façade for scripts.</summary>
    public static class CurrentInput
    {
        public static bool IsActionDown(string action) => GameInput.IsActionDown(action);
        public static bool IsActionPressed(string action) => GameInput.IsActionPressed(action);
        public static bool IsActionReleased(string action) => GameInput.IsActionReleased(action);
        public static Vector2 Move => GameInput.GetMovement();
        public static Vector2 Look => GameInput.GetLook();
        public static Vector2 MousePosition =>
            GameInput.PlayViewportSize.X >= 1f ? GameInput.PlayMousePosition : GameInput.MousePosition;
        public static RayCastHit CursorPick() => CurrentScene.MousePick(MousePosition);
    }
}
