using Virtual3D.UI;
using Virtual3D.World;
using System;

namespace VirtualWar
{
    public class testComp1 : GameComponent
    {
        [UserProperty]
        public float Turn { get; set; }

        [UserProperty]
        public GraphNode? TurnNode { get; set; }

        public override void OnAttach()
        {
            base.OnAttach();
            Console.WriteLine($"[testComp1] Attached to GameNode: {Node?.Name ?? "null"}");
        }

        public override void OnUpdate(float dt)
        {
            base.OnUpdate(dt);
        }
    }
}
