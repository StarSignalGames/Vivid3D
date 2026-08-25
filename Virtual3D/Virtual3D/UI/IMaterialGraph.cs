using Virtual3D.UI;
using Virtual3D.Graphs;
using OpenTK.Mathematics;
using System;
using System.Linq;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    public class IMaterialGraph : IWindow
    {
        public IGraphEditor Editor { get; private set; }

        public IMaterialGraph()
        {
            Title = Loc.T("Material Graph");
            ShowTitleBar = true;
            IsDraggable = false;
            IsResizable = false;
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            Size = new Vector2(800, 600);
            EnableScrollbar = false;

            Editor = new MaterialGraphEditor();
            Editor.IsInternal = true; 
            Editor.Position = new Vector2(0, 0);
            Editor.HorizontalAnchor = UIAnchorX.Stretch;
            Editor.VerticalAnchor = UIAnchorY.Stretch;
            Editor.ClipsContent = true;
            
            base.AddChild(Editor);
        }

        protected override void LayoutControls()
        {
            base.LayoutControls(); // Layouts title bar, menu, toolbar, scroll container

            // GetContentOffset() returns the Y below the title bar + main menu + IWindow toolbar.
            float contentOffset = GetContentOffset(); // Y below title bar

            // Editor fills the rest of the content area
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

        private class MaterialGraphEditor : IGraphEditor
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
                        Console.WriteLine($"[MaterialGraphEditor] Dropped texture: {drag.FilePath} -> Spawned node at {node.Position}");

                        // Trigger Context Helpers for Drop
                        var helpers = Virtual3D.Graphs.ContextHelperManager.GetDropHelpers(drag.FilePath, node.Position);
                        if (helpers.Count > 0)
                        {
                            this.ShowHelperPopup(LocalMouseHit, helpers);
                        }
                    }
                }
            }
        }
    }
}
