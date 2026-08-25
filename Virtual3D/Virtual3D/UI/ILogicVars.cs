using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;
using Virtual3D.UI;
using Virtual3D.Draw;
using Virtual3D.Graphs;
using Virtual3D.Core;
using Font = Virtual3D.Draw.Font;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    public class ILogicVars : IWindow
    {
        private EditorGraph? _graph;
        private IVBox _listContainer;
        private IToolBar _varsToolbar;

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

        public ILogicVars()
        {
            Title = Loc.T("Logic Variables");
            ShowTitleBar = true;
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.15f, 1.0f);

            _varsToolbar = new IToolBar { Size = new Vector2(100, 32) };
            var addBtn = new TextButton
            {
                Text = Loc.T("+ Variable"),
                Size = new Vector2(90, 24),
                TextScale = 0.7f,
                NormalColor = new Vector4(0.2f, 0.45f, 0.2f, 1.0f),
                ShowBody = true
            };
            addBtn.OnClick = CreateVariable;
            _varsToolbar.AddTool(addBtn);
            
            ToolBar = _varsToolbar;

            _listContainer = new IVBox { Padding = new Vector4(5), Interval = 5, AutoSizeChildren = false, StretchWidth = true };
            AddChild(_listContainer);
        }

        private void CreateVariable()
        {
            if (_graph == null) return;

            string baseName = "vNewVar";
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
            
            var row = new IVBox { 
                AutoSizeChildren = false, 
                Interval = 2, 
                Padding = new Vector4(5, 4, 5, 4), 
                StretchWidth = true,
                BackgroundColor = new Vector4(0.18f, 0.18f, 0.22f, 1.0f )
            };
            row.Size = new Vector2(rowW, 64);

            var line1 = new IHBox { Size = new Vector2(rowW, 26), Interval = 5, AutoSizeChildren = false };
            
            var nameInput = new TextInput { Text = variable.Name, Size = new Vector2(110, 24), TextScale = 0.7f };
            nameInput.OnTextChanged = (val) => {
                variable.Name = val;
                _graph?.NotifyVariableModified(variable);
            };
            line1.AddChild(nameInput);

            var availableTypes = new[] { 
                GraphVarType.Float, GraphVarType.Int, GraphVarType.Vec2, GraphVarType.Vec3, 
                GraphVarType.Vec4, GraphVarType.Matrix, GraphVarType.String, 
                GraphVarType.GraphNode, GraphVarType.GameGraph 
            };

            var typeSelector = new EnumSelector(typeof(GraphVarType)) { 
                SelectedValue = variable.Type, 
                TextScale = 0.6f, 
                ShowTypePrefix = false 
            };
            typeSelector.Size = new Vector2(typeSelector.GetPreferredSize().X, 24);
            typeSelector.OnValueChanged = (val) =>
            {
                var newType = (GraphVarType)val;
                if (variable.Type != newType)
                {
                    variable.Type = newType;
                    variable.DefaultValue = GetDefaultValueForType(newType);
                    _graph?.NotifyVariableModified(variable);
                    RebuildList(); 
                }
            };
            line1.AddChild(typeSelector);

            line1.AddChild(new UIControl { IsFlexible = true });

            var delBtn = new TextButton { Text = "X", Size = new Vector2(24, 24), TextScale = 0.7f, NormalColor = new Vector4(0.45f, 0.2f, 0.2f, 1.0f), ShowBody = true };
            delBtn.OnClick = () =>
            {
                _graph.Variables.Remove(variable);
                RebuildList();
            };
            line1.AddChild(delBtn);
            row.AddChild(line1);

            var line2 = new IHBox { Size = new Vector2(rowW, 26), Interval = 8, AutoSizeChildren = false, Padding = new Vector4(10, 0, 0, 0) };
            line2.AddChild(new TextLabel { Text = Loc.T("Value:"), Size = new Vector2(40, 24), TextScale = 0.6f, TextColor = new Vector4(0.7f, 0.7f, 0.7f, 1.0f) });

            var valueArea = new IHBox { Size = new Vector2(rowW - 65, 24), Interval = 4, AutoSizeChildren = false };
            PopulateValueArea(valueArea, variable);
            line2.AddChild(valueArea);
            
            row.AddChild(line2);

            return row;
        }

        private object GetDefaultValueForType(GraphVarType type)
        {
            return type switch
            {
                GraphVarType.Int => 0,
                GraphVarType.Float => 0.0f,
                GraphVarType.Vec2 => Vector2.Zero,
                GraphVarType.Vec3 => Vector3.Zero,
                GraphVarType.Vec4 => Vector4.Zero,
                GraphVarType.Matrix => Matrix4.Identity,
                GraphVarType.String => "",
                GraphVarType.GraphNode => null!,
                GraphVarType.GameGraph => null!,
                _ => 0.0f
            };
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
                var input = new NumberInput { Text = variable.DefaultValue.ToString(), Size = new Vector2(availW, 24), TextScale = 0.7f };
                input.OnTextChanged = (val) => { if (float.TryParse(val, out float f)) variable.DefaultValue = (int)f; };
                container.AddChild(input);
            }
            else if (variable.Type == GraphVarType.String)
            {
                var input = new TextInput { Text = variable.DefaultValue?.ToString() ?? "", Size = new Vector2(availW, 24), TextScale = 0.7f };
                input.OnTextChanged = (val) => variable.DefaultValue = val;
                container.AddChild(input);
            }
            else if (variable.Type == GraphVarType.Vec2)
            {
                var v2 = (Vector2)variable.DefaultValue;
                container.AddChild(CreateComponentInput("X", v2.X, (f) => variable.DefaultValue = new Vector2(f, ((Vector2)variable.DefaultValue).Y), availW / 2 - 2));
                container.AddChild(CreateComponentInput("Y", v2.Y, (f) => variable.DefaultValue = new Vector2(((Vector2)variable.DefaultValue).X, f), availW / 2 - 2));
            }
            else if (variable.Type == GraphVarType.Vec3)
            {
                var v3 = (Vector3)variable.DefaultValue;
                float itemW = (availW - 4) / 3;
                container.AddChild(CreateComponentInput("X", v3.X, (f) => variable.DefaultValue = new Vector3(f, ((Vector3)variable.DefaultValue).Y, ((Vector3)variable.DefaultValue).Z), itemW));
                container.AddChild(CreateComponentInput("Y", v3.Y, (f) => variable.DefaultValue = new Vector3(((Vector3)variable.DefaultValue).X, f, ((Vector3)variable.DefaultValue).Z), itemW));
                container.AddChild(CreateComponentInput("Z", v3.Z, (f) => variable.DefaultValue = new Vector3(((Vector3)variable.DefaultValue).X, ((Vector3)variable.DefaultValue).Y, f), itemW));
            }
            else if (variable.Type == GraphVarType.Vec4)
            {
                float itemW = (availW - 6) / 4;
                container.AddChild(CreateComponentInput("X", ((Vector4)variable.DefaultValue).X, (f) => variable.DefaultValue = new Vector4(f, ((Vector4)variable.DefaultValue).Y, ((Vector4)variable.DefaultValue).Z, ((Vector4)variable.DefaultValue).W), itemW));
                container.AddChild(CreateComponentInput("Y", ((Vector4)variable.DefaultValue).Y, (f) => variable.DefaultValue = new Vector4(((Vector4)variable.DefaultValue).X, f, ((Vector4)variable.DefaultValue).Z, ((Vector4)variable.DefaultValue).W), itemW));
                container.AddChild(CreateComponentInput("Z", ((Vector4)variable.DefaultValue).Z, (f) => variable.DefaultValue = new Vector4(((Vector4)variable.DefaultValue).X, ((Vector4)variable.DefaultValue).Y, f, ((Vector4)variable.DefaultValue).W), itemW));
                container.AddChild(CreateComponentInput("W", ((Vector4)variable.DefaultValue).W, (f) => variable.DefaultValue = new Vector4(((Vector4)variable.DefaultValue).X, ((Vector4)variable.DefaultValue).Y, ((Vector4)variable.DefaultValue).Z, f), itemW));
            }
            else if (variable.Type == GraphVarType.Matrix)
            {
                var label = new TextLabel { Text = Loc.T("(Identity Matrix)"), Size = new Vector2(availW, 24), TextScale = 0.6f };
                container.AddChild(label);
            }
            else
            {
                var label = new TextLabel { Text = Loc.T("(Context Assigned)"), Size = new Vector2(availW, 24), TextScale = 0.6f, TextColor = new Vector4(0.5f, 0.5f, 0.5f, 1.0f) };
                container.AddChild(label);
            }
        }

        private UIControl CreateComponentInput(string label, float value, Action<float> onChanged, float width)
        {
            var box = new IHBox { Size = new Vector2(width, 24), Interval = 0, AutoSizeChildren = false };
            var input = new NumberInput { Text = value.ToString(System.Globalization.CultureInfo.InvariantCulture), Size = new Vector2(width, 24), TextScale = 0.65f };
            input.OnTextChanged = (t) => { if (float.TryParse(t, out float f)) onChanged(f); };
            box.AddChild(input);
            return box;
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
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
