using Virtual3D.UI;
using Virtual3D.Graphs;
using OpenTK.Mathematics;
using System;
using System.Linq;

namespace VirtualEditor.UI
{
    public class IPostProcessGraph : IWindow
    {
        public IGraphEditor Editor { get; private set; }

        public IPostProcessGraph()
        {
            Title = "Post Process Graph";
            ShowTitleBar = true;
            IsDraggable = false;
            IsResizable = false;
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            Size = new Vector2(800, 600);
            EnableScrollbar = false;

            Editor = new PostProcessGraphEditor();
            Editor.IsInternal = true; 
            Editor.Position = new Vector2(0, 0);
            Editor.HorizontalAnchor = UIAnchorX.Stretch;
            Editor.VerticalAnchor = UIAnchorY.Stretch;
            Editor.ClipsContent = true;
            
            base.AddChild(Editor);
        }

        protected override void LayoutControls()
        {
            base.LayoutControls();

            float contentOffset = GetContentOffset();

            Editor.Position = new Vector2(0, contentOffset);
            Editor.Size = new Vector2(Size.X, Math.Max(1, Size.Y - contentOffset));
        }

        public void SetGraph(EditorGraph graph)
        {
            Editor.SetGraph(graph);
        }

        public void SetGraphAnimated(EditorGraph graph)
        {
            Editor.SetGraphAnimated(graph);
        }

        private class PostProcessGraphEditor : IGraphEditor
        {
            public override void OnDrop(object data)
            {
                base.OnDrop(data);

                if (data is DragContent drag)
                {
                    if (drag.Extension == ".png")
                    {
                        var node = new Texture2DNode();
                        node.TexturePath = drag.FilePath;
                        node.Position = ScreenToGraph(LocalMouseHit);
                        AddNodeToView(node);
                        Console.WriteLine($"[PostProcessGraphEditor] Dropped texture: {drag.FilePath} -> Spawned node at {node.Position}");
                    }
                }
            }
        }
    }
}
