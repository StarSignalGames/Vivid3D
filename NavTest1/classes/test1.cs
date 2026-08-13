using Virtual3D.Core;
using Virtual3D.World;
using Virtual3D.UI;
using Virtual3D.Input;
using OpenTK.Mathematics;
using System;

namespace VirtualWar
{
    public class test1 : GameNode
    {
        [UserProperty]
        public GraphNode? TestCam { get; set; }

        [UserProperty]
        public testComp1? TestComp1 { get; set; }

        public override void OnInit()
        {
            base.OnInit();
            Console.WriteLine("[test1] OnInit called! Loading static mesh Test/player.fbx...");
            SetStaticMesh("Test/player.fbx");
        }

        public override void Update(float dt)
        {
            base.Update(dt);

            if (ProjectInfo.CurrentRunMode == RunMode.Playing)
            {
                float turnSpeed = 0.15f;
                var euler = EulerRotation;
                euler.Y -= GameInput.MouseDeltaX * turnSpeed;

                if (TestCam != null)
                {
                    float distance = 5.0f;
                    float height = 2.0f;

                    Vector3 targetCamPos = WorldPosition - Forward * distance + Vector3.UnitY * height;
                    TestCam.LocalPosition = targetCamPos;

                    Vector3 targetLookAt = WorldPosition + Vector3.UnitY * 1.2f;
                    Matrix4 view = Matrix4.LookAt(targetCamPos, targetLookAt, Vector3.UnitY);
                    TestCam.LocalRotation = Matrix4.Invert(view).ClearTranslation();
                }

                if (TestComp1 != null && TestComp1.TurnNode != null)
                {
                    var rot = TestComp1.TurnNode.EulerRotation;
                    rot.Y += 45.0f * dt;
                    TestComp1.TurnNode.EulerRotation = rot;
                }
            }
        }
    }
}
