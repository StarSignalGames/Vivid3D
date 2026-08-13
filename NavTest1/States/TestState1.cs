using Virtual3D.States;
using Virtual3D.Draw;
using System;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;

namespace VirtualWar.States
{
    public class TestState1 : GameState
    {
        public override void InitState()
        {
            base.InitState();
            Console.WriteLine("[TestState1] InitState called!");
            
            // Set and load scene
            SetScene("n5.scene");
        }

        public override void RenderState(FrameEventArgs args)
        {
            base.RenderState(args);
            RenderScene();
        }
    }
}
