using ResonanceLang.Runtime;
using Virtual3D.Core;
using Virtual3D.UI;

namespace VirtualEngine.Resonance;

/// <summary>
/// Host for a Resonance <c>*.editormod</c> class that inherits <c>EditorWindow</c>.
/// Lifecycle mirrors C# <see cref="IEditorWindow"/>: <c>Init</c> sets the menu path,
/// <c>Build</c> constructs declarative <c>ui … end</c> content.
/// </summary>
public sealed class RlEditorWindow : IEditorWindow
{
    static readonly Dictionary<string, RlEditorWindow> Singletons = new(StringComparer.OrdinalIgnoreCase);

    [ThreadStatic] static RlEditorWindow? _current;
    [ThreadStatic] static string? _menuProbe;

    readonly string _scriptPath;
    readonly string _className;
    RlObject? _instance;
    int _bindGeneration = -1;
    bool _bound;

    static RlEditorWindow()
    {
        IEditorWindow.SingletonsCleared += ClearSingletons;
    }

    public RlEditorWindow(string scriptPath, string className)
    {
        _scriptPath = scriptPath ?? "";
        _className = string.IsNullOrWhiteSpace(className)
            ? Path.GetFileNameWithoutExtension(_scriptPath)
            : className;
        // Base ctor already called InitEditorWindow via IEditorWindow() — but fields
        // weren't set yet. Re-run init now that paths are assigned.
        RunInit();
    }

    /// <summary>Active window while RL <c>Init</c>/<c>Build</c>/handlers run.</summary>
    public static RlEditorWindow? Current => _current;

    /// <summary>Last <c>set_menu</c> path (used when probing for discovery).</summary>
    public static string? LastMenuProbe
    {
        get => _menuProbe;
        set => _menuProbe = value;
    }

    public string ScriptPath => _scriptPath;
    public string ClassName => _className;

    public static string MakeKey(string scriptPath, string className) =>
        $"{Path.GetFullPath(scriptPath)}::{className}";

    public static RlEditorWindow Open(string scriptPath, string className)
    {
        string key = MakeKey(scriptPath, className);
        if (Singletons.TryGetValue(key, out var existing))
        {
            existing.EnsureContentBuilt();
            existing.IsVisible = true;
            return existing;
        }

        var window = new RlEditorWindow(scriptPath, className);
        window.EnsureContentBuilt();

        Action? pluginOnClose = window.OnClose;
        window.OnClose = () =>
        {
            if (window.Singleton)
                Singletons.Remove(key);
            pluginOnClose?.Invoke();
        };

        if (window.Singleton)
            Singletons[key] = window;

        return window;
    }

    public new static void ClearSingletons()
    {
        foreach (var window in Singletons.Values)
            window.IsVisible = false;
        Singletons.Clear();
    }

    /// <summary>
    /// Lightweight probe used by <see cref="EditorPluginManager"/> — constructs, runs Init only.
    /// </summary>
    public static bool TryProbe(string scriptPath, string className, out string menuPath, out string title, out string error)
    {
        menuPath = "";
        title = "";
        error = "";
        try
        {
            LastMenuProbe = null;
            var session = ResonanceSession.Current;
            if (!session.TryCreateInstance(scriptPath, className, out var instance, out error))
                return false;

            using (PushCurrent(null))
            {
                LastMenuProbe = null;
                session.CallEditor(instance, "Init");
                menuPath = LastMenuProbe?.Trim() ?? "";
            }

            if (string.IsNullOrWhiteSpace(menuPath))
            {
                error = $"{className}: Init() must call set_menu(\"Top/Sub\")";
                return false;
            }

            if (!menuPath.Contains('/'))
            {
                error = $"{className}: menu path '{menuPath}' must include a top level and sub level (e.g. MyGame/MyEditor)";
                return false;
            }

            title = menuPath.Split('/').Last().Trim();
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    protected override void InitEditorWindow()
    {
        // Real init runs from ctor after ScriptPath/ClassName are set (see RunInit).
    }

    void RunInit()
    {
        if (string.IsNullOrWhiteSpace(_scriptPath))
            return;

        if (!EnsureBound())
            return;

        using (PushCurrent(this))
        {
            LastMenuProbe = null;
            ResonanceSession.Current.CallEditor(_instance!, "Init");
            var menu = LastMenuProbe?.Trim();
            if (!string.IsNullOrEmpty(menu))
                SetMenuName(menu);
        }
    }

    protected override void BuildEditorContent()
    {
        if (!EnsureBound() || _instance == null)
            return;

        using (PushCurrent(this))
        {
            var session = ResonanceSession.Current;
            session.Runtime.UiHost = (roots, self) =>
            {
                var builder = new RlGuiBuilder(this, self ?? _instance!, method =>
                {
                    using (PushCurrent(this))
                        ResonanceSession.Current.CallEditor(_instance!, method);
                });
                builder.Build(roots);
            };

            try
            {
                session.CallEditor(_instance, "Build");
            }
            finally
            {
                session.Runtime.UiHost = null;
            }
        }
    }

    bool EnsureBound()
    {
        var session = ResonanceSession.Current;
        if (_bound && _instance != null && _bindGeneration == session.RuntimeGeneration)
            return true;

        if (!session.TryCreateInstance(_scriptPath, _className, out var instance, out var error))
        {
            EngineDiagnostics.PrintError($"[RlEditorWindow] {error}");
            _bound = false;
            _instance = null;
            return false;
        }

        _instance = instance;
        _bound = true;
        _bindGeneration = session.RuntimeGeneration;
        return true;
    }

    public void ApplyMenuFromNative(string menuPath)
    {
        LastMenuProbe = menuPath;
        if (_current == this)
            SetMenuName(menuPath);
    }

    static CurrentScope PushCurrent(RlEditorWindow? window) => new(window);

    readonly struct CurrentScope : IDisposable
    {
        readonly RlEditorWindow? _prev;
        public CurrentScope(RlEditorWindow? window)
        {
            _prev = _current;
            _current = window;
        }

        public void Dispose() => _current = _prev;
    }
}
