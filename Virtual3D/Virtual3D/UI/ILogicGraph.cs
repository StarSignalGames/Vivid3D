using Virtual3D.UI;
using Virtual3D.Graphs;
using OpenTK.Mathematics;
using System;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    /// <summary>Dockable host for the logic graph canvas.</summary>
    public class ILogicGraph : IWindow
    {
        public IGraphEditor Editor { get; private set; }

        public ILogicGraph()
        {
            Title = Loc.T("Logic Graph");
            ShowTitleBar = true;
            IsDraggable = false;
            IsResizable = false;
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            Size = new Vector2(800, 600);
            EnableScrollbar = false;

            Editor = new IGraphEditor
            {
                IsInternal = true,
                Position = Vector2.Zero,
                HorizontalAnchor = UIAnchorX.Stretch,
                VerticalAnchor = UIAnchorY.Stretch,
                ClipsContent = true
            };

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
    }
}
