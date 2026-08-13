using Virtual3D.Core;
using Virtual3D.World;
using Virtual3D.Input;
using OpenTK.Mathematics;
using System;

namespace VirtualWar
{
    public class TestBS : GameNode
    {
        public override void OnInit()
        {
            base.OnInit();
            Console.WriteLine("[TestBS] OnInit: loading skeletal mesh and blend space...");
            SetSkeletalMesh("char/basec1.fbx");
            SetBlendSpace("assets/BlendSpaces/bs1.blendspace.json");
        }

        public override void Update(float dt)
        {
            base.Update(dt);

            if (ProjectInfo.CurrentRunMode == RunMode.Playing)
            {
                BlendSpaceCoord = GameInput.GetMovement();
            }
        }
    }
}
