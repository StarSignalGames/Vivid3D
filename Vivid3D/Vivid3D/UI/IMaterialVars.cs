using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;
using Vivid3D.UI;
using Vivid3D.Draw;
using Vivid3D.Graphs;
using Vivid3D.Core;
using Font = Vivid3D.Draw.Font;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    public class IMaterialVars : IWindow
    {
        private EditorGraph? _graph;
        private IVBox _listContainer;
        private IToolBar _varsToolbar;

        public void SetGraph(EditorGraph graph)
        {
            Graph = graph;
        }

        public EditorGraph? Graph
        {
            get => _graph;
            set
            {
                if (_graph != value)
                {
                    _graph = value;
                    RebuildList();
                }
            }
        }

        public IMaterialVars()
        {
            Title = Loc.T("Variables");
            ShowTitleBar = true;
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.15f, 1.0f);

            // Standard ToolBar property usage
            _varsToolbar = new IToolBar { Size = new Vector2(100, 32) };
            var addBtn = new TextButton
            {
                Text = Loc.T("+ Create Var"),
                Size = new Vector2(110, 24),
                TextScale = 0.7f,
                NormalColor = new Vector4(0.2f, 0.45f, 0.2f, 1.0f),
                ShowBody = true
            };
            addBtn.OnClick = CreateVariable;
            _varsToolbar.AddTool(addBtn);
            
            ToolBar = _varsToolbar;

            // List Container in the standard scroll area
            _listContainer = new IVBox { Padding = new Vector4(5), Interval = 5, AutoSizeChildren = false, StretchWidth = true };
            AddChild(_listContainer);
        }

        private void CreateVariable()
        {
            if (_graph == null) return;

            string baseName = "uNewVar";
            string name = baseName;
            int counter = 1;
            while (_graph.Variables.Any(v => v.Name == name))
            {
                name = baseName + counter++;
            }

            _graph.Variables.Add(new GraphVariable { Name = name, Type = GraphVarType.Float, DefaultValue = 0.0f });
            RebuildList();
        }

        public void RebuildList()
        {
            _listContainer?.ClearChildren();
            if (_graph == null || _listContainer == null) return;

            foreach (var variable in _graph.Variables)
            {
                _listContainer.AddChild(CreateVariableRow(variable));
            }
        }

        private UIControl CreateVariableRow(GraphVariable variable)
        {
            float rowW = Math.Max(Size.X - 10, 250);
            
            // Outer container is now a vertical stack
            var row = new IVBox { 
                AutoSizeChildren = false, 
                Interval = 2, 
                Padding = new Vector4(5, 4, 5, 4), 
                StretchWidth = true,
                BackgroundColor = new Vector4(0.18f, 0.18f, 0.22f, 1.0f )
            };
            row.Size = new Vector2(rowW, 64); // Approx two lines plus spacing

            // Line 1: Identity & Management (Name, Type, Delete)
            var line1 = new IHBox { Size = new Vector2(rowW, 26), Interval = 5, AutoSizeChildren = false };
            
            var nameInput = new TextInput { Text = variable.Name, Size = new Vector2(110, 24), TextScale = 0.7f };
            nameInput.OnTextChanged = (val) => variable.Name = val;
            line1.AddChild(nameInput);

            var typeSelector = new EnumSelector(typeof(GraphVarType)) { SelectedValue = variable.Type, TextScale = 0.6f, ShowTypePrefix = false };
            typeSelector.Size = new Vector2(typeSelector.GetPreferredSize().X, 24);
            typeSelector.OnValueChanged = (val) =>
            {
                var newType = (GraphVarType)val;
                if (variable.Type != newType)
                {
                    variable.Type = newType;
                    variable.DefaultValue = GetDefaultValueForType(newType);
                    RebuildList(); 
                }
            };
            line1.AddChild(typeSelector);

            // Spacer to push delete button to the right
            line1.AddChild(new UIControl { IsFlexible = true });

            var delBtn = new TextButton { Text = "X", Size = new Vector2(24, 24), TextScale = 0.7f, NormalColor = new Vector4(0.45f, 0.2f, 0.2f, 1.0f), ShowBody = true };
            delBtn.OnClick = () =>
            {
                _graph.Variables.Remove(variable);
                RebuildList();
            };
            line1.AddChild(delBtn);
            row.AddChild(line1);

            // Line 2: Value Configuration
            // StretchLastChild: the value area takes whatever width is left, so it follows the real panel width
            // (a width baked in at build time ran past the panel edge and hid the 2nd/3rd vector fields).
            var line2 = new IHBox { Size = new Vector2(rowW, 26), Interval = 8, AutoSizeChildren = false, StretchLastChild = true, Padding = new Vector4(10, 0, 0, 0) };
            
            line2.AddChild(new TextLabel { Text = Loc.T("Value:"), Size = new Vector2(40, 24), TextScale = 0.6f, TextColor = new Vector4(0.7f, 0.7f, 0.7f, 1.0f) });

            // Number / vector rows split the width equally between their inputs and track the area as it resizes;
            // texture and matrix rows keep their own fixed sizes.
            bool equalSplit = variable.Type != GraphVarType.Tex2D && variable.Type != GraphVarType.Matrix;
            var valueArea = new IHBox { Size = new Vector2(rowW - 65, 24), Interval = 4, AutoSizeChildren = equalSplit };
            PopulateValueArea(valueArea, variable);
            line2.AddChild(valueArea);
            
            row.AddChild(line2);

            return row;
        }

        private object GetDefaultValueForType(GraphVarType type)
        {
            switch (type)
            {
                case GraphVarType.Int: return 0;
                case GraphVarType.Float: return 0.0f;
                case GraphVarType.Vec2: return new Vector2(0, 0);
                case GraphVarType.Vec3: return new Vector3(0, 0, 0);
                case GraphVarType.Vec4: return new Vector4(0, 0, 0, 0);
                case GraphVarType.Matrix: return Matrix4.Identity;
                case GraphVarType.Tex2D: return "white";
                default: return 0.0f;
            }
        }

        private void PopulateValueArea(IHBox container, GraphVariable variable)
        {
            container.ClearChildren();
            float availW = container.Size.X;

            if (variable.Type == GraphVarType.Float)
            {
                var input = new NumberInput { Text = variable.DefaultValue.ToString(), Size = new Vector2(availW, 24), TextScale = 0.7f };
                input.OnTextChanged = (val) => { if (float.TryParse(val, out float f)) variable.DefaultValue = f; };
                container.AddChild(input);
            }
            else if (variable.Type == GraphVarType.Int)
            {
                var input = new NumberInput { Text = variable.DefaultValue.ToString(), Size = new Vector2(container.Size.X, 24), TextScale = 0.7f };
                input.OnTextChanged = (val) => { if (float.TryParse(val, out float f)) variable.DefaultValue = (int)f; };
                container.AddChild(input);
            }
            else if (variable.Type == GraphVarType.Vec2)
            {
                var v2 = (Vector2)variable.DefaultValue;
                container.AddChild(CreateComponentInput("X", v2.X, (f) => variable.DefaultValue = new Vector2(f, ((Vector2)variable.DefaultValue).Y), container.Size.X / 2 - 2));
                container.AddChild(CreateComponentInput("Y", v2.Y, (f) => variable.DefaultValue = new Vector2(((Vector2)variable.DefaultValue).X, f), container.Size.X / 2 - 2));
            }
            else if (variable.Type == GraphVarType.Vec3)
            {
                var v3 = (Vector3)variable.DefaultValue;
                float itemW = (container.Size.X - 4) / 3;
                container.AddChild(CreateComponentInput("X", v3.X, (f) => variable.DefaultValue = new Vector3(f, ((Vector3)variable.DefaultValue).Y, ((Vector3)variable.DefaultValue).Z), itemW));
                container.AddChild(CreateComponentInput("Y", v3.Y, (f) => variable.DefaultValue = new Vector3(((Vector3)variable.DefaultValue).X, f, ((Vector3)variable.DefaultValue).Z), itemW));
                container.AddChild(CreateComponentInput("Z", v3.Z, (f) => variable.DefaultValue = new Vector3(((Vector3)variable.DefaultValue).X, ((Vector3)variable.DefaultValue).Y, f), itemW));
            }
            else if (variable.Type == GraphVarType.Vec4)
            {
                float itemW = (container.Size.X - 6) / 4;
                container.AddChild(CreateComponentInput("X", ((Vector4)variable.DefaultValue).X, (f) => variable.DefaultValue = new Vector4(f, ((Vector4)variable.DefaultValue).Y, ((Vector4)variable.DefaultValue).Z, ((Vector4)variable.DefaultValue).W), itemW));
                container.AddChild(CreateComponentInput("Y", ((Vector4)variable.DefaultValue).Y, (f) => variable.DefaultValue = new Vector4(((Vector4)variable.DefaultValue).X, f, ((Vector4)variable.DefaultValue).Z, ((Vector4)variable.DefaultValue).W), itemW));
                container.AddChild(CreateComponentInput("Z", ((Vector4)variable.DefaultValue).Z, (f) => variable.DefaultValue = new Vector4(((Vector4)variable.DefaultValue).X, ((Vector4)variable.DefaultValue).Y, f, ((Vector4)variable.DefaultValue).W), itemW));
                container.AddChild(CreateComponentInput("W", ((Vector4)variable.DefaultValue).W, (f) => variable.DefaultValue = new Vector4(((Vector4)variable.DefaultValue).X, ((Vector4)variable.DefaultValue).Y, ((Vector4)variable.DefaultValue).Z, f), itemW));
            }
            else if (variable.Type == GraphVarType.Matrix)
            {
                var label = new TextLabel { Text = Loc.T("(Identity Matrix)"), Size = new Vector2(container.Size.X, 24), TextScale = 0.6f };
                container.AddChild(label);
            }
            else if (variable.Type == GraphVarType.Tex2D)
            {
                var slot = new TextureSlot(variable) { Size = new Vector2(container.Size.X, 64) };
                slot.OnChanged = () => RebuildList();
                container.AddChild(slot);
            }
        }

        private class TextureSlot : UIControl
        {
            private GraphVariable _variable;
            public Action? OnChanged { get; set; }
            private Tex2D? _previewTex;
            private string? _lastPath;

            public TextureSlot(GraphVariable variable)
            {
                _variable = variable;
                BackgroundColor = new Vector4(0.1f, 0.1f, 0.12f, 1.0f);
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                string path = _variable.DefaultValue.ToString() ?? "none";
                
                // Update preview texture if path changed
                if (path != _lastPath)
                {
                    _lastPath = path;
                    if (path == "white") _previewTex = Tex2D.WhiteTexture;
                    else _previewTex = ResourceManager.LoadTexture(path);
                }

                // Background
                renderer.DrawRect(Vector2.Zero, Size, BackgroundColor, null);
                renderer.DrawRectOutline(Vector2.Zero, Size, new Vector4(0.4f, 0.4f, 0.45f, 1.0f), 1f);

                // Preview Box (64x64)
                Vector2 boxSize = new Vector2(64, 64);
                renderer.DrawRect(Vector2.Zero, boxSize, Vector4.One, _previewTex);
                renderer.DrawRectOutline(Vector2.Zero, boxSize, new Vector4(0.5f, 0.5f, 0.5f, 1.0f), 1f);

                // Text to the side
                string fileName = path == "white" ? Loc.T("Default White") : System.IO.Path.GetFileName(path);
                if (font != null)
                {
                    font.DrawString(renderer, fileName, new Vector2(70, Size.Y * 0.5f - 6), 0.65f, Vector4.One);
                    font.DrawString(renderer, Loc.T("Drag & Drop to replace"), new Vector2(70, Size.Y * 0.5f + 10), 0.5f, new Vector4(1, 1, 1, 0.4f));
                }
            }

            public override void OnDragEnter(object data)
            {
                base.OnDragEnter(data);
                if (data is DragContent drag && !drag.IsFolder)
                {
                    string ext = drag.Extension.ToLower();
                    if (ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".tga" || ext == ".bmp" || ext == ".hdr")
                    {
                        BackgroundColor = new Vector4(0.2f, 0.3f, 0.2f, 1.0f);
                    }
                }
            }

            public override void OnDragLeave(object data)
            {
                base.OnDragLeave(data);
                BackgroundColor = new Vector4(0.1f, 0.1f, 0.12f, 1.0f);
            }

            public override void OnDrop(object data)
            {
                base.OnDrop(data);
                if (data is DragContent drag && !drag.IsFolder)
                {
                    string ext = drag.Extension.ToLower();
                    if (ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".tga" || ext == ".bmp" || ext == ".hdr")
                    {
                        _variable.DefaultValue = drag.FilePath;
                        OnChanged?.Invoke();
                    }
                }
                BackgroundColor = new Vector4(0.1f, 0.1f, 0.12f, 1.0f);
            }
        }

        private UIControl CreateComponentInput(string label, float value, Action<float> onChanged, float width)
        {
            // The number input itself is the child, so the equal-split layout can resize it.
            var input = new NumberInput { Text = value.ToString(System.Globalization.CultureInfo.InvariantCulture), Size = new Vector2(width, 24), TextScale = 0.65f };
            input.OnTextChanged = (t) => { if (float.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float f)) onChanged(f); };
            return input;
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            // Synchronize variable row widths and total height
            if (_listContainer != null)
            {
                float contentHeight = _listContainer.GetContentHeight();
                if (_listContainer.Size.X != Size.X || _listContainer.Size.Y != contentHeight)
                {
                    _listContainer.Size = new Vector2(Size.X, contentHeight);
                }
            }
        }
    }
}
