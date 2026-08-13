using Virtual3D.Core;
using OpenTK.Mathematics;
using System;
using System.ComponentModel;

namespace Virtual3D.World
{
    public enum RenderQueue
    {
        Opaque,
        Transparent
    }

    public abstract class NodeComponent : GameObject
    {
        public GraphNode? Owner => Parent as GraphNode;

        [Browsable(false)]
        public bool IsEnabled { get; set; } = true;

        [Browsable(false)]
        public bool IsVisible { get; set; } = true;

        [Browsable(false)]
        public int EntityID { get; set; } = -1;

        [Browsable(false)]
        public RenderQueue Queue { get; set; } = RenderQueue.Opaque;

        [Browsable(false)]
        public Virtual3D.Core.BoundingBox WorldAABB { get; set; }

        public NodeComponent()
        {
            Name = "Component";
            Category = "Component";
        }

        public virtual void OnAttach() { }
        public virtual void OnDetach() { }
        public virtual void OnUpdate(float dt) { }
        public virtual void OnRender() { }

        public override void Update(float dt)
        {
            if (IsEnabled)
            {
                OnUpdate(dt);
            }
            base.Update(dt);
        }
    }
}
