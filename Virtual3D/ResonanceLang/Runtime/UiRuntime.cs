using ResonanceLang.Ast;
using ResonanceLang.Syntax;

namespace ResonanceLang.Runtime;

/// <summary>Evaluated declarative UI element ready for a host builder (VirtualEngine Gui).</summary>
public sealed class UiRuntimeElement
{
    public UiRuntimeElement(
        string kind,
        IReadOnlyDictionary<string, RlValue> named,
        IReadOnlyList<RlValue> positional,
        string? onClick,
        string? bind,
        IReadOnlyList<UiRuntimeElement> children,
        SourceSpan span)
    {
        Kind = kind;
        Named = named;
        Positional = positional;
        OnClick = onClick;
        Bind = bind;
        Children = children;
        Span = span;
    }

    public string Kind { get; }
    public IReadOnlyDictionary<string, RlValue> Named { get; }
    public IReadOnlyList<RlValue> Positional { get; }
    /// <summary>Method name for <c>on_click:</c> (not invoked during build).</summary>
    public string? OnClick { get; }
    /// <summary>Field name for <c>bind:</c>.</summary>
    public string? Bind { get; }
    public IReadOnlyList<UiRuntimeElement> Children { get; }
    public SourceSpan Span { get; }
}

/// <summary>Host callback that materializes a <c>ui … end</c> tree into retained controls.</summary>
public delegate void UiBlockHost(IReadOnlyList<UiRuntimeElement> roots, RlObject? self);
