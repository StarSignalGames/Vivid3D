using System.ComponentModel;
using ResonanceLang.Runtime;
using Virtual3D.UI;
using Virtual3D.World;

namespace Virtual3D.World;

/// <summary>
/// C# host for Resonance <c>class … &lt; NodeInteraction</c>.
/// Play-mode <b>E</b> still routes through <see cref="Clicked"/> via NodeInteractionSystem.
/// </summary>
public class RlNodeInteraction : NodeInteraction
{
    RlObject? _instance;
    bool _bound;
    int _bindGeneration = -1;
    string _scriptPath = "";
    string _className = "";

    public RlNodeInteraction()
    {
        Name = "RlNodeInteraction";
        Category = "Resonance";
    }

    [ShowInEditor]
    [Category("Resonance")]
    public string ScriptPath
    {
        get => _scriptPath;
        set
        {
            _scriptPath = value ?? "";
            InvalidateBind();
        }
    }

    [ShowInEditor]
    [Category("Resonance")]
    public string ClassName
    {
        get => _className;
        set
        {
            _className = value ?? "";
            InvalidateBind();
        }
    }

    void InvalidateBind()
    {
        _bound = false;
        _instance = null;
    }

    bool EnsureBound()
    {
        var session = VirtualEngine.Resonance.ResonanceSession.Current;
        if (_bound && _instance != null && _bindGeneration == session.RuntimeGeneration)
            return true;
        if (string.IsNullOrWhiteSpace(ScriptPath))
            return false;

        var cls = string.IsNullOrWhiteSpace(ClassName)
            ? Path.GetFileNameWithoutExtension(ScriptPath)
            : ClassName;
        if (!session.TryCreateInstance(ScriptPath, cls, out var instance, out var error))
        {
            Virtual3D.Core.EngineDiagnostics.PrintError($"[RlNodeInteraction] {Name}: {error}");
            _bound = false;
            // Keep any prior _instance — Clicked/Detach may still be mid CallRl.
            return false;
        }

        _instance = instance;
        _instance.Host = this;
        _className = cls;
        _bound = true;
        _bindGeneration = session.RuntimeGeneration;
        return true;
    }

    void CallRl(string method, params object[] args)
    {
        if (!EnsureBound() || _instance == null) return;
        var inst = _instance;
        inst.Host = this;
        VirtualEngine.Resonance.ResonanceSession.Current.Call(Node, null, inst, method, args);
    }

    public override void OnAttach()
    {
        base.OnAttach();
        CallRl("OnAttach");
    }

    public override void OnDetach()
    {
        CallRl("OnDetach");
        base.OnDetach();
    }

    public override void UpdateInteraction(float dt)
    {
        base.UpdateInteraction(dt);
        CallRl("UpdateInteraction", dt);
    }

    public override void Clicked()
    {
        base.Clicked();
        CallRl("Clicked");
    }

    public override void DoubleClicked()
    {
        base.DoubleClicked();
        CallRl("DoubleClicked");
    }

    public override void Used()
    {
        base.Used();
        CallRl("Used");
    }

    public override void Entered()
    {
        base.Entered();
        CallRl("Entered");
    }

    public override void Left()
    {
        base.Left();
        CallRl("Left");
    }
}
