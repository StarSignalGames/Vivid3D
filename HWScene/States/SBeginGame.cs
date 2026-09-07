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
            Virtual3D.Core.MemDiag.Checkpoint("SBeginGame.InitState before SetScene");
            Console.WriteLine("[SBeginGame] Loading opening scene s2rt.scene");
            SetLoadingUI("ui/loading.ui");
            SetScene("s2rt.scene");
            Virtual3D.Core.MemDiag.Checkpoint("SBeginGame.InitState after SetScene");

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
