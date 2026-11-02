using OpenTK.Mathematics;
using ResonanceLang.Runtime;
using Virtual3D.UI;

namespace VirtualEngine.Resonance;

/// <summary>
/// Materializes declarative Resonance <c>ui … end</c> trees onto an <see cref="IEditorWindow"/>
/// using VirtualEngine retained controls.
/// </summary>
public sealed class RlGuiBuilder
{
    readonly IEditorWindow _window;
    readonly RlObject _self;
    readonly Action<string> _callMethod;
    readonly List<BoundLabel> _boundLabels = new();
    readonly List<BoundCheckbox> _boundChecks = new();
    ILabel? _statusLabel;
    string? _statusBind;
    SplitLayoutState? _split;

    public RlGuiBuilder(IEditorWindow window, RlObject self, Action<string> callMethod)
    {
        _window = window;
        _self = self;
        _callMethod = callMethod;
    }

    public void Build(IReadOnlyList<UiRuntimeElement> roots)
    {
        foreach (var el in roots)
            BuildRoot(el);

        // status may appear before hsplit in the ui tree
        if (_statusBind != null && _split != null)
        {
            _statusLabel = _split.Layout.StatusLabel;
            if (!_boundLabels.Any(b => b.Field == _statusBind && ReferenceEquals(b.Label, _statusLabel)))
                _boundLabels.Add(new BoundLabel(_statusLabel, _statusBind));
        }

        WireRefresh();
        RefreshBinds();
    }

    void BuildRoot(UiRuntimeElement el)
    {
        switch (el.Kind.ToLowerInvariant())
        {
            case "chrome":
                ApplyChrome(el);
                break;
            case "toolbar":
                BuildToolbar(el);
                break;
            case "hsplit":
                BuildHSplit(el);
                break;
            case "status":
                _statusBind = el.Bind;
                break;
            case "vbox":
            case "hbox":
            case "panel":
                _window.AddChild(BuildContainer(el, fillWindow: true));
                break;
            default:
                throw new RlRuntimeException(
                    $"ui root element '{el.Kind}' is not supported (use chrome/toolbar/hsplit/vbox)");
        }
    }

    void ApplyChrome(UiRuntimeElement el)
    {
        string title = PropString(el, "title") ?? _window.Title ?? "Editor";
        var size = PropVec2(el, "size") ?? new Vector2(640, 420);
        _window.ApplyStandardChrome(size, title);
    }

    void BuildToolbar(UiRuntimeElement el)
    {
        var toolbar = _window.CreateToolbar(height: 36f, interval: 6f);
        foreach (var child in el.Children)
        {
            if (!child.Kind.Equals("button", StringComparison.OrdinalIgnoreCase))
                continue;
            var text = PositionalString(child) ?? PropString(child, "text") ?? "Button";
            var style = ParseStyle(PropString(child, "style"));
            var handler = child.OnClick;
            _window.AddToolbarButton(toolbar, text, style, handler == null ? null : () => _callMethod(handler));
        }

        _window.ToolBar = toolbar;
    }

    void BuildHSplit(UiRuntimeElement el)
    {
        float left = PropFloat(el, "left") ?? 220f;
        var layout = _window.CreateSplitLayout(
            sidebarWidth: left,
            statusHeight: 28f,
            pad: 10f,
            gap: 10f,
            sidebarPadding: 10f,
            sidebarInterval: 8f,
            initialBodySize: new Vector2(
                Math.Max(400, _window.Size.X - 40),
                Math.Max(280, _window.Size.Y - 80)));

        if (el.Children.Count > 0)
            layout.SidebarContent.AddChild(BuildContainer(el.Children[0], fillWindow: false));

        UIControl mainContent = el.Children.Count > 1
            ? BuildContainer(el.Children[1], fillWindow: false)
            : new UIControl { Size = new Vector2(400, 300), CanBeEdited = false };

        _window.MountSplitLayout(layout, mainContent, mainInset: 2f);
        _split = new SplitLayoutState(layout, mainContent);
    }

    UIControl BuildContainer(UiRuntimeElement el, bool fillWindow)
    {
        var kind = el.Kind.ToLowerInvariant();
        Vector2 size = fillWindow
            ? new Vector2(Math.Max(100, _window.Size.X - 20), Math.Max(100, _window.Size.Y - 60))
            : new Vector2(220, 280);

        if (kind == "hbox")
        {
            var hbox = _window.CreateHBox(size, interval: 8f);
            foreach (var child in el.Children)
                hbox.AddChild(BuildChildControl(child));
            return hbox;
        }

        if (kind == "panel")
        {
            var panel = _window.CreateInset(size);
            var inner = _window.CreateVBox(size, pad: 8f, interval: 8f);
            foreach (var child in el.Children)
                AddToVBox(inner, child);
            panel.AddChild(inner);
            return panel;
        }

        var vbox = _window.CreateVBox(size, pad: 8f, interval: 8f, sidebarPadding: 8f);
        foreach (var child in el.Children)
            AddToVBox(vbox, child);
        return vbox;
    }

    UIControl BuildChildControl(UiRuntimeElement el)
    {
        var kind = el.Kind.ToLowerInvariant();
        if (kind is "vbox" or "hbox" or "panel")
            return BuildContainer(el, fillWindow: false);

        var host = _window.CreateVBox(new Vector2(200, 40), pad: 0f, interval: 4f);
        AddToVBox(host, el);
        return host;
    }

    void AddToVBox(IVBox parent, UiRuntimeElement el)
    {
        switch (el.Kind.ToLowerInvariant())
        {
            case "header":
            {
                var text = PositionalString(el) ?? PropString(el, "text") ?? "";
                parent.AddChild(_window.CreateSectionHeader(text, width: Math.Max(160, parent.Size.X - 16)));
                break;
            }
            case "label":
            {
                var text = PositionalString(el) ?? "";
                var label = _window.CreateLabel(text, Math.Max(160, parent.Size.X - 16));
                if (el.Bind != null)
                    _boundLabels.Add(new BoundLabel(label, el.Bind));
                parent.AddChild(label);
                break;
            }
            case "checkbox":
            {
                var text = PositionalString(el) ?? PropString(el, "text") ?? "";
                string? bind = el.Bind;
                var check = _window.AddCheckboxRow(parent, text, onChanged: v =>
                {
                    if (bind == null) return;
                    _self.Fields[bind] = RlValue.FromBool(v);
                }, rowWidth: Math.Max(200, parent.Size.X - 16));
                if (bind != null)
                {
                    if (_self.Fields.TryGetValue(bind, out var cur) && cur.Kind == RlValueKind.Bool)
                        check.IsChecked = cur.AsBool();
                    _boundChecks.Add(new BoundCheckbox(check, bind));
                }

                break;
            }
            case "button":
            {
                var text = PositionalString(el) ?? "Button";
                var style = ParseStyle(PropString(el, "style"));
                var handler = el.OnClick;
                var btn = new IButton
                {
                    Text = text,
                    Size = new Vector2(120, 28),
                    TextScale = 0.8f,
                    OnClick = handler == null ? null : () => _callMethod(handler)
                };
                ApplyButtonColors(btn, style);
                parent.AddChild(btn);
                break;
            }
            case "gap":
            {
                float h = PropFloat(el, "height") ?? 8f;
                parent.AddChild(_window.CreateGap(h));
                break;
            }
            case "vbox":
            case "hbox":
            case "panel":
                parent.AddChild(BuildContainer(el, fillWindow: false));
                break;
        }
    }

    void WireRefresh()
    {
        if (_split != null)
        {
            var prev = _split.Layout.Root.OnUpdateAction;
            _split.Layout.Root.OnUpdateAction = args =>
            {
                prev?.Invoke(args);
                _window.LayoutSplit(_split.Layout, _split.Main);
                RefreshBinds();
            };
            return;
        }

        var prevWin = _window.OnUpdateAction;
        _window.OnUpdateAction = args =>
        {
            prevWin?.Invoke(args);
            RefreshBinds();
        };
    }

    void RefreshBinds()
    {
        foreach (var b in _boundLabels)
        {
            if (!_self.Fields.TryGetValue(b.Field, out var v)) continue;
            b.Label.Text = FormatValue(v);
        }

        foreach (var c in _boundChecks)
        {
            if (!_self.Fields.TryGetValue(c.Field, out var v) || v.Kind != RlValueKind.Bool) continue;
            bool want = v.AsBool();
            if (c.Check.IsChecked != want)
                c.Check.IsChecked = want;
        }
    }

    static string FormatValue(RlValue v) => v.Kind switch
    {
        RlValueKind.String => v.AsString(),
        RlValueKind.Bool => v.AsBool() ? "true" : "false",
        RlValueKind.Number => v.AsNumber().ToString(System.Globalization.CultureInfo.InvariantCulture),
        RlValueKind.Null => "",
        _ => v.AsString()
    };

    static string? PositionalString(UiRuntimeElement el) =>
        el.Positional.Count > 0 ? el.Positional[0].AsString() : null;

    static string? PropString(UiRuntimeElement el, string name) =>
        el.Named.TryGetValue(name, out var v) ? v.AsString() : null;

    static float? PropFloat(UiRuntimeElement el, string name)
    {
        if (!el.Named.TryGetValue(name, out var v)) return null;
        if (v.Kind == RlValueKind.Number) return (float)v.AsNumber();
        return null;
    }

    static Vector2? PropVec2(UiRuntimeElement el, string name)
    {
        if (!el.Named.TryGetValue(name, out var v)) return null;
        if (v.Kind != RlValueKind.Object) return null;
        var o = v.AsObject();
        float x = o.Fields.TryGetValue("x", out var xv) ? (float)xv.AsNumber() : 0f;
        float y = o.Fields.TryGetValue("y", out var yv) ? (float)yv.AsNumber() : 0f;
        return new Vector2(x, y);
    }

    static IWindow.ToolbarButtonStyle ParseStyle(string? style) =>
        style?.ToLowerInvariant() switch
        {
            "primary" => IWindow.ToolbarButtonStyle.Primary,
            "danger" => IWindow.ToolbarButtonStyle.Danger,
            _ => IWindow.ToolbarButtonStyle.Neutral
        };

    static void ApplyButtonColors(IButton button, IWindow.ToolbarButtonStyle style)
    {
        var (color, hover) = style switch
        {
            IWindow.ToolbarButtonStyle.Primary => (
                new Vector4(0.16f, 0.42f, 0.28f, 1f),
                new Vector4(0.22f, 0.54f, 0.34f, 1f)),
            IWindow.ToolbarButtonStyle.Danger => (
                new Vector4(0.28f, 0.18f, 0.18f, 1f),
                new Vector4(0.40f, 0.24f, 0.24f, 1f)),
            _ => (
                new Vector4(0.22f, 0.22f, 0.26f, 1f),
                new Vector4(0.30f, 0.30f, 0.36f, 1f))
        };
        button.Color = color;
        button.HoverColor = hover;
    }

    sealed record BoundLabel(ILabel Label, string Field);
    sealed record BoundCheckbox(ICheckbox Check, string Field);
    sealed record SplitLayoutState(IWindow.SplitLayout Layout, UIControl Main);
}
