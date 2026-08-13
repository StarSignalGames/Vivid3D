using Virtual3D.Core;
using System;

namespace Virtual3D.World
{
    public class GameComponent : NodeComponent
    {
        public GameNode? Node => Owner as GameNode;

        public GameComponent()
        {
            Name = "GameComponent";
            Category = "Gameplay";
        }
    }
}
