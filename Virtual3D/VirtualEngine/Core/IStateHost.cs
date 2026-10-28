using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.States;

namespace Virtual3D.Core
{
    /// <summary>
    /// Interface representing a host environment that can run and manage States.
    /// This allows states to run in a real GameWindow or within an editor preview via GameRunner.
    /// </summary>
    public interface IStateHost
    {
        Vector2i ClientSize { get; }
        Vector2i FramebufferSize { get; }
        MouseState MouseState { get; }
        KeyboardState KeyboardState { get; }
        Vector2i Location { get; set; }
        WindowBorder WindowBorder { get; set; }
        WindowState WindowState { get; set; }
        Draw.Tex2D? Cursor { get; set; }
        CursorState CursorState { get; set; }
        /// <summary>Client-relative mouse position; set to warp/recenter the cursor.</summary>
        Vector2 MousePosition { get; set; }
        bool IsFocused { get; }
        string Title { get; set; }
        Virtual3D.Audio.GameMusic ThemeMusic { get; }
        int FPS { get; }

        /// <summary>
        /// When true, the OS caption is hidden and the editor draws a custom shell title bar
        /// that shares a light gradient with the menu/toolbar.
        /// </summary>
        bool UseCustomShellChrome { get; }
        
        void PushState(State state);
        void PopState();
        void Close();
        State? GetCurrentState();
    }
}
