using Virtual3D.UI;
using Virtual3D.Draw;
using OpenTK.Mathematics;
using System;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using Font = Virtual3D.Draw.Font;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    public class IUIControls : IWindow
    {
        private IVBox _list;
        // Search bar moved to ToolBar

        public Action<Type>? OnControlTypeSelected { get; set; }

        private class UIControlTypeButton : TextButton
        {
            public Type ControlType { get; set; }
            public Action<Type>? OnSelected { get; set; }
            private Vector2 _mouseDownPos;

            public override void OnMouseDown(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton button)
            {
                base.OnMouseDown(button);
                if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left)
                {
                    _mouseDownPos = Virtual3D.Input.GameInput.MousePosition;
                }
            }

            public override void OnDoubleClick(OpenTK.Windowing.GraphicsLibraryFramework.MouseButton button)
            {
                base.OnDoubleClick(button);
                if (button == OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left)
                {
                    OnSelected?.Invoke(ControlType);
                }
            }

            private bool _isDragging = false;

            public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
            {
                base.OnUpdate(args);
                
                // Only start dragging if WE are the locked control (meaning the click started on US)
                if (!_isDragging && GameUI.MouseLockedControl == this && Virtual3D.Input.GameInput.IsButtonDown((int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left))
                {
                    float dist = Vector2.Distance(_mouseDownPos, Virtual3D.Input.GameInput.MousePosition);
                    if (dist > 10)
                    {
                        _isDragging = true;
                        Vector2 previewSize = ResolvePreviewSize(ControlType);
                        GameUI.StartDrag(ControlType, this, (renderer, pos) =>
                        {
                            var theme = GameUI.CurrentTheme;
                            Vector4 fill = theme?.DragPreviewIconPlateColor ?? new Vector4(0.12f, 0.14f, 0.18f, 0.85f);
                            Vector4 border = theme?.DragPreviewBorderColor ?? new Vector4(0.45f, 0.55f, 0.85f, 0.95f);
                            Vector4 textCol = theme?.DragPreviewTextColor ?? Vector4.One;

                            // Inset content area inside the OS drag-preview chrome.
                            Vector2 size = previewSize - new Vector2(8, 8);
                            renderer.DrawRect(pos, size, fill, null);
                            renderer.DrawRectOutline(pos, size, border, 1.5f);

                            Font? f = GameUI.CurrentFont ?? theme?.Font;
                            if (f != null)
                            {
                                float scale = 0.8f;
                                Vector2 textSize = f.MeasureString(ControlType.Name, scale);
                                Vector2 textPos = pos + new Vector2(
                                    Math.Max(6f, (size.X - textSize.X) * 0.5f),
                                    Math.Max(f.Ascent * scale + 4f, size.Y * 0.5f));
                                f.DrawString(renderer, ControlType.Name, textPos, scale, textCol);
                            }
                        }, previewSize, new Vector2(16, 16));
                    }
                }

                if (_isDragging && !Virtual3D.Input.GameInput.IsButtonDown((int)OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left))
                {
                    _isDragging = false;
                }
            }

            private static Vector2 ResolvePreviewSize(Type controlType)
            {
                try
                {
                    if (Activator.CreateInstance(controlType) is UIControl temp)
                    {
                        Vector2 d = temp.DefaultSize;
                        float w = Math.Clamp(d.X > 0 ? d.X : 120f, 80f, 220f);
                        float h = Math.Clamp(d.Y > 0 ? d.Y : 40f, 28f, 120f);
                        return new Vector2(w + 8f, h + 8f);
                    }
                }
                catch { }

                return new Vector2(140f, 48f);
            }
        }

        public IUIControls()
        {
            Title = Loc.T("UI Controls");
            ShowTitleBar = true;
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.15f, 1.0f);

            var toolBar = new IToolBar();
            var searchBar = new TextInput
            {
                Placeholder = Loc.T("Search Controls..."),
                Size = new Vector2(200, 24),
                TextScale = 0.75f
            };
            searchBar.OnTextChanged = (t) => PopulateUIList();
            toolBar.AddTool(searchBar);
            ToolBar = toolBar;

            _list = new IVBox
            {
                AutoSizeChildren = false,
                Interval = 2,
                Padding = new Vector4(5, 5, 5, 5),
                VerticalAlignment = VAlignment.Top
            };
            AddChild(_list);

            PopulateUIList();
        }

        private TextInput? GetSearchBar() => ToolBar?.Children.OfType<TextInput>().FirstOrDefault();

        private void PopulateUIList()
        {
            _list.ClearChildren();

            // Find all types in the current assembly and relevant ones that inherit from UIControl
            var assemblies = new[] { 
                Assembly.GetExecutingAssembly(), 
                typeof(UIControl).Assembly 
            };

            var uiTypes = assemblies
                .SelectMany(a => a.GetTypes())
                .Where(t => t.IsSubclassOf(typeof(UIControl)) && !t.IsAbstract && t.IsPublic && (t.Namespace?.StartsWith("Virtual3D") == true))
                .OrderBy(t => t.Name)
                .AsEnumerable();

            string query = GetSearchBar()?.Text ?? "";
            if (!string.IsNullOrEmpty(query))
            {
                uiTypes = uiTypes.Where(t => t.Name.Contains(query, StringComparison.OrdinalIgnoreCase));
            }

            foreach (var type in uiTypes)
            {
                var btn = new UIControlTypeButton
                {
                    Text = type.Name,
                    ControlType = type,
                    Size = new Vector2(230, 22),
                    TextScale = 0.8f,
                    ShowBody = true,
                    IgnoreThemeColors = false,
                    IgnoreThemeTextures = false,
                    OnSelected = (t) => OnControlTypeSelected?.Invoke(t)
                };
                
                Type capturedType = type;
                btn.OnClick = () => {
                    OnControlTypeSelected?.Invoke(capturedType);
                };
                
                _list.AddChild(btn);
            }
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            
            float targetW = Size.X - 10;
            // List width update
            float listHeight = _list.GetContentHeight();
            if (_list.Size.X != targetW || _list.Size.Y != listHeight)
            {
                _list.Size = new Vector2(targetW, listHeight);
            }
        }
    }
}

