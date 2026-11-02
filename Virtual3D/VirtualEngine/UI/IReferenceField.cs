using System;
using System.IO;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using Virtual3D.Scripting;
using Virtual3D.World;
using Font = Virtual3D.Draw.Font;

namespace Virtual3D.UI
{
    /// <summary>
    /// Base class for drop-target "reference" fields: a labelled slot that highlights while a
    /// compatible item is dragged over it and displays the currently assigned value. Derived
    /// fields decide which payloads are accepted and how the value is stored/displayed.
    /// </summary>
    public abstract class IReferenceField : UIControl
    {
        protected const float ClearButtonWidth = 20f;

        /// <summary>Text shown when no value is assigned.</summary>
        public string Placeholder { get; set; } = "Drop here";

        /// <summary>When set, shown instead of <see cref="DisplayText"/> (e.g. multi-select &lt;Diff&gt;).</summary>
        public string? PlaceholderOverride { get; set; }

        /// <summary>Only payloads whose resolved type is assignable to this type are accepted.</summary>
        public Type FilterType { get; set; } = typeof(object);

        /// <summary>Optional icon drawn at the left of the slot when a value is assigned.</summary>
        public Tex2D? Icon { get; set; }

        protected bool _dragOver;

        public override Vector2 DefaultSize => new Vector2(220, 26);

        protected IReferenceField()
        {
            Size = DefaultSize;
        }

        /// <summary>Text drawn in the slot (assigned value name, or the placeholder when empty).</summary>
        protected abstract string DisplayText { get; }

        /// <summary>True when a value is currently assigned (enables the clear button).</summary>
        protected abstract bool HasValue { get; }

        /// <summary>Clears the assigned value.</summary>
        public abstract void Clear();

        /// <summary>Returns true if the dragged payload would be accepted by this field.</summary>
        protected abstract bool CanAccept(object data);

        public override void OnDragEnter(object data)
        {
            if (CanAccept(data))
                _dragOver = true;
            Parent?.OnDragEnter(data);
        }

        public override void OnDragLeave(object data)
        {
            _dragOver = false;
            Parent?.OnDragLeave(data);
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button == MouseButton.Left && HasValue && _isHovered &&
                LocalMouseHit.X >= Size.X - ClearButtonWidth)
            {
                Clear();
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            float radius = theme?.ButtonCornerRadius ?? 4f;

            Vector4 bg = theme?.InputBgColor ?? new Vector4(0.12f, 0.12f, 0.14f, 1f);
            Vector4 accent = theme?.EnumBorderHoverColor ?? new Vector4(0.35f, 0.55f, 0.95f, 1f);
            Vector4 border = _dragOver ? accent : (theme?.InputBorderColor ?? new Vector4(0.30f, 0.30f, 0.32f, 1f));

            renderer.DrawRoundedRect(Vector2.Zero, Size, bg, radius, BlendMode.Alpha);
            if (_dragOver)
                renderer.DrawRoundedRect(Vector2.Zero, Size, accent * new Vector4(1f, 1f, 1f, 0.18f), radius, BlendMode.Alpha);
            renderer.DrawRoundedRectOutline(Vector2.Zero, Size, border, radius, _dragOver ? 1.5f : 1f, BlendMode.Alpha);

            Font? drawFont = theme?.Font ?? font ?? GameUI.CurrentFont;
            if (drawFont == null)
                return;

            float textX = 8f;
            if (Icon != null && HasValue)
            {
                float iconSize = Size.Y - 8f;
                renderer.DrawRect(new Vector2(6f, 4f), new Vector2(iconSize, iconSize), Vector4.One, Icon, BlendMode.Alpha);
                textX = 6f + iconSize + 6f;
            }

            Vector4 textColor = HasValue
                ? (theme?.TextColor ?? Vector4.One)
                : (theme?.SearchBarPlaceholderColor ?? new Vector4(0.5f, 0.5f, 0.5f, 1f));

            float scale = 0.74f;
            float ty = (Size.Y - drawFont.Height * scale) * 0.5f + drawFont.Ascent * scale;
            string text = !string.IsNullOrEmpty(PlaceholderOverride) ? PlaceholderOverride : DisplayText;
            drawFont.DrawString(renderer, text, new Vector2(textX, ty), scale, textColor);

            if (HasValue)
            {
                Vector4 xColor = _isHovered ? (theme?.TextColor ?? Vector4.One) : new Vector4(0.60f, 0.60f, 0.63f, 1f);
                float cx = Size.X - ClearButtonWidth * 0.5f;
                float cy = Size.Y * 0.5f;
                const float r = 4f;
                renderer.DrawLine(new Vector2(cx - r, cy - r), new Vector2(cx + r, cy + r), xColor, 1.5f);
                renderer.DrawLine(new Vector2(cx - r, cy + r), new Vector2(cx + r, cy - r), xColor, 1.5f);
            }
        }
    }

    /// <summary>
    /// Drop-target field that accepts a live scene-graph node (a <see cref="GraphNode"/>, e.g. a
    /// <c>GameNode</c> subclass) dragged from the Scene Graph tree. Set <see cref="IReferenceField.FilterType"/>
    /// to constrain which node types are accepted (defaults to any <see cref="GraphNode"/>).
    /// </summary>
    public sealed class INodeReferenceField : IReferenceField
    {
        private GraphNode? _value;

        public GraphNode? Value
        {
            get => _value;
            set
            {
                if (!ReferenceEquals(_value, value))
                {
                    _value = value;
                    OnValueChanged?.Invoke(_value);
                }
            }
        }

        public Action<GraphNode?>? OnValueChanged { get; set; }

        /// <summary>Optional extra filter (e.g. Resonance class name / subclass check).</summary>
        public Func<GraphNode, bool>? AcceptPredicate { get; set; }

        public INodeReferenceField()
        {
            FilterType = typeof(GraphNode);
            Placeholder = "Drop a scene node";
        }

        protected override string DisplayText => _value != null ? _value.Name : Placeholder;
        protected override bool HasValue => _value != null;
        public override void Clear() => Value = null;

        bool Matches(GraphNode node) =>
            FilterType.IsAssignableFrom(node.GetType())
            && (AcceptPredicate == null || AcceptPredicate(node));

        protected override bool CanAccept(object data) =>
            data is GraphNode node && Matches(node);

        public override void OnDrop(object data)
        {
            _dragOver = false;
            if (data is GraphNode node && Matches(node))
            {
                Value = node;
                GameUI.EndDrag();
            }
        }
    }

    /// <summary>
    /// Drop-target field that accepts a raw class/script (a <c>.cs</c> file) dragged from the
    /// Content Browser. The dropped file's class is resolved via <see cref="ScriptManager"/> and
    /// accepted only when assignable to <see cref="IReferenceField.FilterType"/> (defaults to
    /// <see cref="GameNode"/>). Stores the resolved <see cref="Type"/> plus the source script path.
    /// </summary>
    public sealed class IClassReferenceField : IReferenceField
    {
        private Type? _value;
        private string? _scriptPath;

        public Type? Value
        {
            get => _value;
            set
            {
                if (_value != value)
                {
                    _value = value;
                    OnValueChanged?.Invoke(_value);
                }
            }
        }

        /// <summary>Absolute path of the dropped script file, when a value is assigned.</summary>
        public string? ScriptPath => _scriptPath;

        public Action<Type?>? OnValueChanged { get; set; }

        public IClassReferenceField()
        {
            FilterType = typeof(GameNode);
            Placeholder = "Drop a class script";
        }

        protected override string DisplayText => _value != null ? _value.Name : Placeholder;
        protected override bool HasValue => _value != null;

        public override void Clear()
        {
            _scriptPath = null;
            Value = null;
        }

            private Type? ResolveType(object data)
            {
                if (data is not DragContent dc || dc.IsFolder)
                    return null;

                string ext = dc.Extension;
                if (string.IsNullOrEmpty(ext))
                    ext = Path.GetExtension(dc.FilePath);
                if (!string.Equals(ext, ".cs", StringComparison.OrdinalIgnoreCase))
                    return null;

                string className = Path.GetFileNameWithoutExtension(dc.FilePath);
                if (string.IsNullOrWhiteSpace(className))
                    return null;

                var scripts = ScriptManager.Instance;
                Type? type = scripts?.GetScriptType(className);
                if (type == null && scripts != null)
                {
                    // Same as scene-graph script drops: compile if the type isn't loaded yet.
                    scripts.CompileScripts();
                    if (!string.IsNullOrWhiteSpace(scripts.LastCompilationError))
                    {
                        Console.WriteLine($"[IClassReferenceField] Script compile failed while resolving '{className}':\n{scripts.LastCompilationError}");
                        return null;
                    }
                    type = scripts.GetScriptType(className);
                }

                if (type == null)
                {
                    Console.WriteLine($"[IClassReferenceField] Could not find script class '{className}' for drop.");
                    return null;
                }

                if (!FilterType.IsAssignableFrom(type))
                {
                    Console.WriteLine(
                        $"[IClassReferenceField] '{className}' ({type.FullName}) is not assignable to {FilterType.Name}.");
                    return null;
                }

                return type;
            }

        protected override bool CanAccept(object data) => ResolveType(data) != null;

        public override void OnDrop(object data)
        {
            _dragOver = false;
            Type? type = ResolveType(data);
            if (type != null)
            {
                if (data is DragContent dc)
                    _scriptPath = dc.FilePath;
                Value = type;
                GameUI.EndDrag();
            }
        }

        /// <summary>
        /// Shared resolve used by property-row backgrounds so dropping on the label/row
        /// (not only the slot control) still assigns the class reference.
        /// </summary>
        public static Type? TryResolveScriptType(object data, Type filterType)
        {
            if (data is not DragContent dc || dc.IsFolder)
                return null;

            string ext = dc.Extension;
            if (string.IsNullOrEmpty(ext))
                ext = Path.GetExtension(dc.FilePath);
            if (!string.Equals(ext, ".cs", StringComparison.OrdinalIgnoreCase))
                return null;

            string className = Path.GetFileNameWithoutExtension(dc.FilePath);
            if (string.IsNullOrWhiteSpace(className))
                return null;

            var scripts = ScriptManager.Instance;
            Type? type = scripts?.GetScriptType(className);
            if (type == null && scripts != null)
            {
                scripts.CompileScripts();
                if (!string.IsNullOrWhiteSpace(scripts.LastCompilationError))
                    return null;
                type = scripts.GetScriptType(className);
            }

            if (type == null || !filterType.IsAssignableFrom(type))
                return null;

            return type;
        }
    }
}
