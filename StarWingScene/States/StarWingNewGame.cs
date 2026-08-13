using Virtual3D.States;
using Virtual3D.Input;
using Virtual3D.Core;
using OpenTK.Windowing.Common;
using System;

namespace Y.States
{
    /// <summary>
    /// New Game play state: loads and runs <c>scene4.scene</c>.
    /// </summary>
    public class StarWingNewGame : GameState
    {
        public override void InitState()
        {
            base.InitState();
            Console.WriteLine("[StarWingNewGame] Loading scene4.scene");
            SetScene("scene5.scene");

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
