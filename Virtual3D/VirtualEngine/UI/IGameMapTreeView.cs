using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.World;
using Virtual3D.Input;
using System.Collections.Generic;
using System;

namespace Virtual3D.UI
{
    public class ITreeNode : UIControl
    {
        public GameObject TargetObject { get; set; }
        public int Depth { get; set; }
        public Action<GameObject>? OnSelected { get; set; }
        public Action<GameObject>? OnDoubleClicked { get; set; }
        public Action? OnToggle { get; set; }
        public Action? OnHierarchyChanged { get; set; }
        public Action<GameObject, GameObject>? OnDropAttempt { get; set; }
        public GameObject? SelectedObject { get; set; }
        private bool _isDragging;
        private Vector2 _dragStart;
        private bool _isDropTarget;

        public ITreeNode(GameObject obj, int depth)
        {
            TargetObject = obj;
            Depth = depth;
            Size = new Vector2(100, 24);
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            float indent = Depth * 8.0f;
            float indicatorOffset = 5.0f;
            float nameOffset = 25.0f;
            
            // Highlight if selected
            if (SelectedObject == TargetObject)
            {
                renderer.DrawRect(Vector2.Zero, Size, new Vector4(0.3f, 0.4f, 0.6f, 1.0f), null);
            }
            
            float cy = (Size.Y / 2.0f);

            // Render Indicator and Name
            float textY = cy - (font?.Height ?? 14) * 0.8f / 2.0f + (font?.Ascent ?? 14) * 0.8f;
            
            if (TargetObject.Children.Count > 0)
            {
                string indicator = TargetObject.IsExpanded ? "v" : ">";
                font?.DrawString(renderer, indicator, new Vector2(indent + indicatorOffset, textY), 0.8f, GameUI.CurrentTheme.TreeViewTextColor);
            }
            
            font?.DrawString(renderer, TargetObject.Name, new Vector2(indent + nameOffset, textY), 0.8f, GameUI.CurrentTheme.TreeViewTextColor);

            // Drop target hilight
            bool isDataValid = GameUI.DragData is GameObject || (GameUI.DragData is Virtual3D.UI.DragContent dc && dc.Extension == ".cs");
            if (_isDropTarget && isDataValid)
            {
                renderer.DrawRectOutline(Vector2.Zero, Size, new Vector4(1, 1, 0, 1), 2.0f);
            }

            base.OnRender(renderer, font);
        }

        public override void OnMouseDown(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton button)
        {
            base.OnMouseDown(button);
            if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left)
            {
                // Use LocalMouseHit for consistently correct local-space interaction 
                // regardless of 3D transformation or window nesting.
                Vector2 localMouse = LocalMouseHit;
                float indent = Depth * 8.0f;

                // Check for indicator click (approximate)
                if (localMouse.X >= indent && localMouse.X <= indent + 20)
                {
                    TargetObject.IsExpanded = !TargetObject.IsExpanded;
                    OnToggle?.Invoke();
                }
                else
                {
                    _isDragging = true;
                    _dragStart = GameInput.MousePosition;
                }
            }
        }

        public override void OnMouseMove(Vector2 position)
        {
            base.OnMouseMove(position);

            if (_isDragging && !GameInput.IsButtonDown((int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left))
            {
                _isDragging = false;
            }

            if (_isDragging && GameUI.DragData == null)
            {
                if (Vector2.Distance(position, _dragStart) > 5.0f)
                {
                    string text = TargetObject.Name ?? "Node";
                    var font = GameUI.CurrentFont;
                    Vector2 textSize = font != null ? font.MeasureString(text, 0.8f) : new Vector2(120, 16);
                    Vector2 previewSize = textSize + new Vector2(36, 20);
                    GameUI.StartDrag(TargetObject, this, (r, origin) => {
                        if (font != null) {
                            var size = font.MeasureString(text, 0.8f) + new Vector2(20, 10);
                            r.DrawRect(origin, size, new Vector4(0.12f, 0.12f, 0.15f, 0.85f), null);
                            r.DrawRectOutline(origin, size, new Vector4(0.3f, 0.5f, 1.0f, 0.8f), 1f);
                            font.DrawString(r, text, origin + new Vector2(10, 5 + font.Ascent * 0.8f), 0.8f, Vector4.One);
                        }
                    }, previewSize, new Vector2(16, 16));
                }
            }
        }

        public override void OnMouseUp(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton button)
        {
            base.OnMouseUp(button);
            if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left)
            {
                if (_isDragging)
                {
                    _isDragging = false;
                    if (GameUI.DragData == null)
                    {
                        OnSelected?.Invoke(TargetObject);
                    }
                }
                else
                {
                    OnSelected?.Invoke(TargetObject);
                }
                // If we were dragging and just let go, but didn't drop on anything, cleanup
                if (GameUI.DragSource == this)
                {
                    GameUI.EndDrag();
                }
            }
        }

        public override void OnDragEnter(object data)
        {
            base.OnDragEnter(data);
            if (data is GameObject draggedObj && draggedObj != TargetObject && !IsDescendantOf(TargetObject, draggedObj))
            {
                _isDropTarget = true;
            }
            else if (data is Virtual3D.UI.DragContent dragContent && dragContent.Extension == ".cs")
            {
                _isDropTarget = true;
            }
        }

        public override void OnDragLeave(object data)
        {
            base.OnDragLeave(data);
            _isDropTarget = false;
        }

        public override void OnDrop(object data)
        {
            base.OnDrop(data);
            if (data is GameObject draggedObj)
            {
                OnDropAttempt?.Invoke(draggedObj, TargetObject);
            }
            else if (data is Virtual3D.UI.DragContent dragContent && dragContent.Extension == ".cs")
            {
                string scriptName = System.IO.Path.GetFileNameWithoutExtension(dragContent.FilePath);
                var scriptInstance = Virtual3D.Scripting.ScriptManager.Instance.InstantiateScript(scriptName);
                if (scriptInstance != null)
                {
                    // Ensure unique name
                    var tree = FindParent<IGameMapTreeView>();
                    if (tree != null)
                    {
                        scriptInstance.Name = GameObject.GetUniqueName(scriptName, tree.GetAllNames());
                    }

                    scriptInstance.OnInit();
                    TargetObject.AddChild(scriptInstance);
                    TargetObject.IsExpanded = true;
                    OnHierarchyChanged?.Invoke();
                    OnSelected?.Invoke(scriptInstance);
                }
            }
            _isDropTarget = false;
        }

        private bool IsDescendantOf(GameObject potentialParent, GameObject dragged)
        {
            var p = potentialParent.Parent;
            while (p != null)
            {
                if (p == dragged) return true;
                p = p.Parent;
            }
            return false;
        }

        public override void OnDoubleClick(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton button)
        {
            base.OnDoubleClick(button);
            if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left)
            {
                OnDoubleClicked?.Invoke(TargetObject);
            }
        }

        private T? FindParent<T>() where T : UIControl
        {
            var p = Parent;
            while (p != null)
            {
                if (p is T result) return result;
                p = p.Parent;
            }
            return null;
        }
    }

    public class IGameMapTreeView : UIControl
    {
        private IVBox _container;
        private List<GameObject> _roots = new List<GameObject>();
        public Action<GameObject>? OnItemSelected { get; set; }
        public Action<GameObject>? OnItemDoubleClicked { get; set; }
        public delegate void ReparentHandler(GameObject obj, GameObject? oldParent, GameObject? newParent);
        public event ReparentHandler? OnObjectReparented;
        private GameObject? _selectedObject;
        public GameObject? SelectedObject 
        { 
            get => _selectedObject;
            set { if (_selectedObject != value) { _selectedObject = value; RefreshSelection(); } }
        }
        
        public void RefreshSelection()
        {
            foreach (var child in _container.Children)
            {
                if (child is ITreeNode node)
                {
                    node.SelectedObject = SelectedObject;
                }
            }
        }
        public string SearchQuery { get; set; } = "";

        public Action<GameObject>? OnObjectDroppedOnRoot;
        public float MinHeight { get; set; } = 100f;
        private bool _isDropTarget;

        public IGameMapTreeView()
        {
            _container = new IVBox { Padding = Vector4.Zero, Interval = 0, AutoSizeChildren = false, StretchWidth = true };
            AddChild(_container);
        }

        public void SetRoots(IEnumerable<GameObject> roots)
        {
            _roots.Clear();
            _roots.AddRange(roots);
            Rebuild();
        }

        public List<string> GetAllNames()
        {
            var names = new List<string>();
            foreach (var root in _roots)
            {
                GetAllNamesRecursive(root, names);
            }
            return names;
        }

        private void GetAllNamesRecursive(GameObject obj, List<string> names)
        {
            names.Add(obj.Name);
            foreach (var child in obj.Children)
            {
                GetAllNamesRecursive(child, names);
            }
        }

        public void Rebuild()
        {
            _container.ClearChildren();
            foreach (var root in _roots)
            {
                if (root.Parent == null)
                {
                    AddNodesRecursive(root, 0);
                }
            }
            
            // Re-calculate container size
            float totalHeight = 0;
            foreach (var child in _container.Children)
            {
                totalHeight += child.Size.Y;
            }
            _container.Size = new Vector2(Size.X, totalHeight);
            
            // Ensure this control is at least MinHeight tall so drops can reach it
            float finalHeight = System.Math.Max(totalHeight, MinHeight);
            Size = new Vector2(Size.X, finalHeight);
        }

        private void AddNodesRecursive(GameObject obj, int depth)
        {
            var node = new ITreeNode(obj, depth);
            node.SelectedObject = SelectedObject;
            node.OnSelected = (o) => OnItemSelected?.Invoke(o);
            node.OnDoubleClicked = (o) => OnItemDoubleClicked?.Invoke(o);
            node.OnToggle = () => Rebuild();
            node.OnHierarchyChanged = () => Rebuild();
            
            bool isSearching = !string.IsNullOrEmpty(SearchQuery);
            bool match = obj.Name.Contains(SearchQuery, StringComparison.OrdinalIgnoreCase);
            bool hasMatchingDescendant = false;

            if (isSearching)
            {
                hasMatchingDescendant = HasMatchRecursive(obj, SearchQuery);
                if (!match && !hasMatchingDescendant) return;
            }

            node.OnDropAttempt = (dragged, target) => {
                if (dragged != target && !IsDescendantOf(dragged, target))
                {
                    GameObject? oldParent = dragged.Parent;
                    target.AddChild(dragged);
                    target.IsExpanded = true;
                    OnObjectReparented?.Invoke(dragged, oldParent, target);
                    Rebuild();
                }
            };
            _container.AddChild(node);

            if (obj.IsExpanded || (isSearching && hasMatchingDescendant))
            {
                foreach (var child in obj.Children)
                {
                    AddNodesRecursive(child, depth + 1);
                }
            }
        }

        private bool HasMatchRecursive(GameObject obj, string query)
        {
            foreach (var child in obj.Children)
            {
                if (child.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
                if (HasMatchRecursive(child, query)) return true;
            }
            return false;
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            if (_container.Size.X != Size.X)
            {
                _container.Size = new Vector2(Size.X, _container.Size.Y);
            }
        }

        public override void OnDragEnter(object data)
        {
            base.OnDragEnter(data);
            if (data is Virtual3D.UI.DragContent dc && dc.Extension == ".cs")
            {
                _isDropTarget = true;
            }
            else if (data is GameObject)
            {
                _isDropTarget = true;
            }
        }

        public override void OnDragLeave(object data)
        {
            base.OnDragLeave(data);
            _isDropTarget = false;
        }

        public override void OnDrop(object data)
        {
            base.OnDrop(data);
            if (data is GameObject draggedObj)
            {
                if (draggedObj.Parent != null)
                {
                    GameObject? oldParent = draggedObj.Parent;
                    draggedObj.Parent.RemoveChild(draggedObj);
                    OnObjectReparented?.Invoke(draggedObj, oldParent, null);
                    Rebuild();
                }
            }
            else if (data is Virtual3D.UI.DragContent dragContent && dragContent.Extension == ".cs")
            {
                string scriptName = System.IO.Path.GetFileNameWithoutExtension(dragContent.FilePath);
                var scriptInstance = Virtual3D.Scripting.ScriptManager.Instance.InstantiateScript(scriptName);
                if (scriptInstance != null)
                {
                    var existingNames = GetAllNames();
                    scriptInstance.Name = GameObject.GetUniqueName(scriptName, existingNames);
                    scriptInstance.OnInit();
                    OnObjectDroppedOnRoot?.Invoke(scriptInstance);
                }
            }
        }

        private bool IsDescendantOf(GameObject dragged, GameObject potentialParent)
        {
            var p = potentialParent.Parent;
            while (p != null)
            {
                if (p == dragged) return true;
                p = p.Parent;
            }
            return false;
        }
    }
}
