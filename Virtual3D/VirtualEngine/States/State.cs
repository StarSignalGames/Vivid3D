using System;
using OpenTK.Windowing.Common;
using Virtual3D.Core;
using Virtual3D.UI;
using Virtual3D.Vulkan;

namespace Virtual3D.States
{
    public abstract class State
    {
        public IStateHost Window { get; set; }
        public GameUI UI { get; protected set; } = new GameUI();

        public virtual void InitState() { }
        
        public virtual void UpdateState(FrameEventArgs args) 
        {
            Profiler.ProfileCall("State.UI.Update");
            UI.Host = Window;
            GameManager.CurrentUI = UI;
            UI.Update(args);
            Profiler.EndCall("State.UI.Update");
        }

        public virtual void RenderState(FrameEventArgs args) 
        {
            // UI Render needs a renderer passed to it, but RenderState signature doesn't have it.
            // We might need to pass the renderer or have the state manage it.
            // For now, let's assume the concrete state calls UI.Render(renderer) inside its RenderState override.
        }
        
        public virtual void ResizeState(ResizeEventArgs e) { }

        public virtual void DestroyState()
        {
            // Do not force CurrentRunMode = Stopped here. Popping SMainMenu → SBeginGame
            // used to clear Playing and skip GameState HUD / conversation startup.
            // RunMode is owned by GameRunner.Stop, editor StopPlay, and explicit play entry.

            GameUI.ClearStatics();

            try
            {
                VulkanEngine.Context?.SafeDeviceWaitIdle();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[State] SafeDeviceWaitIdle during teardown: {ex.Message}");
            }

            FloatingWindowManager.Shutdown();
            NotificationManager.Shutdown();
        }
    }
}
