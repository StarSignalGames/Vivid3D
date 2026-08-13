using Virtual3D.States;
using Virtual3D.Input;
using Virtual3D.Core;
using OpenTK.Windowing.Common;
using System;

namespace Y.States
{
    /// <summary>
    /// Loads and plays the HWScene opening map (<c>s1.scene</c>).
    /// </summary>
    public class SBeginGame : GameState
    {
        public override void InitState()
        {
            base.InitState();
            Console.WriteLine("[SBeginGame] Loading opening scene s1.scene");
            SetScene("s2.scene");

            // Ensure look/grab even when previewing from the editor (Mode=Editor, RunMode=Playing).
            ProjectInfo.CurrentRunMode = RunMode.Playing;
            GameInput.SetMouseMode(MouseMode.Game, Window);
        }

        public override void RenderState(FrameEventArgs args)
        {
            base.RenderState(args);
            RenderScene();
        }
    }
}
