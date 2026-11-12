using Vivid3D.Core;
using System;

namespace Vivid3D.World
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
