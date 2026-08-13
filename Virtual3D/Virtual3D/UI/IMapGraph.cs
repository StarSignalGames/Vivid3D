using Virtual3D.UI;
using OpenTK.Mathematics;

namespace VirtualEditor.UI
{
    public class IMapGraph : IWindow
    {
        public IGameMapTreeView TreeView { get; private set; }

        public IMapGraph()
        {
            Title = "Map Graph";
            ShowTitleBar = true;
            IsDraggable = false;
            IsResizable = false;
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.15f, 1.0f);
            GlassContent = false;
            GlassTitleBar = false;

            TreeView = new IGameMapTreeView();
            TreeView.OnItemSelected = (obj) => EditorGlobals.SelectedObject = obj;
            AddChild(TreeView);

            var toolBar = new IToolBar();
            var searchBar = new TextInput { Placeholder = "Search...", Size = new Vector2(200, 24), TextScale = 0.75f };
            searchBar.OnTextChanged = (text) => {
                TreeView.SearchQuery = text;
                TreeView.Rebuild();
            };
            toolBar.AddTool(searchBar);
            ToolBar = toolBar;
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            
            // Sync selection
            if (TreeView.SelectedObject != EditorGlobals.SelectedObject)
            {
                TreeView.SelectedObject = EditorGlobals.SelectedObject;
            }

            // Ensure TreeView fills the full window content area so drops work everywhere
            float availH = Size.Y - (ShowTitleBar ? TitleBarHeight : 0) - 2;
            TreeView.MinHeight = availH;
            if (TreeView.Size.X != Size.X || TreeView.Size.Y < availH)
            {
                TreeView.Size = new Vector2(Size.X, System.Math.Max(TreeView.Size.Y, availH));
            }
        }
    }
}
