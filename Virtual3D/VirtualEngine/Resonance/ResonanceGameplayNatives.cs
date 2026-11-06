using System.Reflection;
using OpenTK.Windowing.GraphicsLibraryFramework;
using ResonanceLang;
using ResonanceLang.Runtime;
using Virtual3D.Core;
using Virtual3D.Input;
using Virtual3D.World;

namespace VirtualEngine.Resonance;

/// <summary>
/// Optional gameplay natives for Resonance FPS / inventory scripts.
/// PlayerBag is resolved by type name so VirtualEngine does not reference game assemblies.
/// </summary>
public static class ResonanceGameplayNatives
{
    static Type? _playerBagType;
    static bool _playerBagResolved;

    /// <summary>Call after ScriptManager recompiles so PlayerBag is rediscovered.</summary>
    public static void InvalidatePlayerBagTypeCache()
    {
        _playerBagResolved = false;
        _playerBagType = null;
    }

    public static void Register(ResonanceRT rt)
    {
        rt.RegisterNative("play_ui_blocked", _ =>
            RlValue.FromBool(IsPlayUiBlocked()));

        rt.RegisterNative("input_action_down", args =>
            RlValue.FromBool(args.Count > 0 && GameInput.IsActionDown(args[0].AsString())));

        rt.RegisterNative("input_action_pressed", args =>
            RlValue.FromBool(args.Count > 0 && GameInput.IsActionPressed(args[0].AsString())));

        rt.RegisterNative("input_key_pressed", args =>
        {
            if (args.Count < 1) return RlValue.FromBool(false);
            if (!Enum.TryParse(args[0].AsString(), ignoreCase: true, out Keys key))
                return RlValue.FromBool(false);
            return RlValue.FromBool(GameInput.IsKeyPressed(key));
        });

        rt.RegisterNative("input_button_down", args =>
        {
            int button = args.Count > 0 ? (int)args[0].AsNumber() : 0;
            return RlValue.FromBool(GameInput.IsButtonDown(button));
        });

        rt.RegisterNative("input_mouse_gui", _ =>
            RlValue.FromBool(GameInput.MouseMode == MouseMode.GUI));

        rt.RegisterNative("interaction_current_target", _ =>
        {
            GraphNode? t = NodeInteractionSystem.CurrentTarget;
            return t == null ? RlValue.Null : WrapNode(rt, t);
        });

        rt.RegisterNative("interaction_set_hover_outline", args =>
        {
            GraphNode? node = null;
            if (args.Count > 0 && args[0].Kind == RlValueKind.Object)
                node = args[0].AsObject().Host as GraphNode;
            NodeInteractionSystem.PlayHoverOutlineTarget = node;
            return RlValue.Null;
        });

        rt.RegisterNative("interaction_clear_hover_outline", _ =>
        {
            NodeInteractionSystem.PlayHoverOutlineTarget = null;
            return RlValue.Null;
        });

        rt.RegisterNative("interaction_clear_focus", _ =>
        {
            NodeInteractionSystem.ClearFocus();
            return RlValue.Null;
        });

        rt.RegisterNative("interaction_is_player_node", args =>
        {
            if (args.Count < 1 || args[0].Kind != RlValueKind.Object)
                return RlValue.FromBool(false);
            return RlValue.FromBool(NodeInteractionSystem.IsPlayerNode(args[0].AsObject().Host as GraphNode));
        });

        rt.RegisterNative("player_bag_tick", args =>
        {
            float dt = args.Count > 0 ? (float)args[0].AsNumber() : 0f;
            InvokePlayerBag("Tick", new object[] { dt }, new[] { typeof(float) });
            return RlValue.Null;
        });

        rt.RegisterNative("player_equip_slot", args =>
        {
            int slot = args.Count > 0 ? (int)args[0].AsNumber() : 0;
            InvokePlayerBag("TryEquipQuickSlot", new object[] { slot }, new[] { typeof(int) });
            return RlValue.Null;
        });

        rt.RegisterNative("player_can_fire", _ =>
            RlValue.FromBool(GetPlayerBagBool("CanFireEquipped")));

        rt.RegisterNative("player_has_equipped", _ =>
            RlValue.FromBool(GetPlayerBagProperty("Equipped") != null));

        rt.RegisterNative("player_is_holstering", _ =>
            RlValue.FromBool(GetPlayerBagBool("IsHolstering")));

        rt.RegisterNative("player_is_holstering_from_aim", _ =>
            RlValue.FromBool(IsHolsteringFromAim()));

        rt.RegisterNative("player_fire_tick", args =>
        {
            float dt = args.Count > 0 ? (float)args[0].AsNumber() : 0f;
            bool primaryHeld = args.Count > 1 && args[1].AsBool();
            bool primaryPressed = args.Count > 2 && args[2].AsBool();
            TickEquippedFire(dt, primaryHeld, primaryPressed);
            return RlValue.Null;
        });
    }

    public static bool IsPlayUiBlocked() =>
        GameManager.ActiveInGameUI != null || CurrentScene.SuppressPlayUi;

    public static bool IsAimHeld()
    {
        if (GetPlayerBagProperty("Equipped") == null)
            return false;
        if (GetPlayerBagBool("IsHolstering"))
            return false;
        if (!GameInput.IsButtonDown((int)MouseButton.Right))
            return false;
        if (IsPlayUiBlocked())
            return false;
        return true;
    }

    public static bool IsHolsteringFromAim() => GetPlayerBagBool("IsHolsteringFromAim");

    static RlValue WrapNode(ResonanceRT rt, GraphNode node)
    {
        if (node is RlFpsController bound && bound.TryGetInstance(out var existing))
        {
            existing.Host = bound;
            return RlValue.FromObject(existing);
        }

        string prefer = "GameNode";
        if (node is RlFpsController rlFps && !string.IsNullOrWhiteSpace(rlFps.ClassName) &&
            rt.TryGetClass(rlFps.ClassName, out _))
            prefer = rlFps.ClassName;
        else if (node is FPSController && rt.TryGetClass("FPSController", out _))
            prefer = "FPSController";

        if (!rt.TryGetClass(prefer, out var type) && !rt.TryGetClass("GameNode", out type))
            return RlValue.Null;

        if (!rt.TryNew(type!.Name, out var proxy))
            proxy = new RlObject(type);
        proxy.Host = node;
        return RlValue.FromObject(proxy);
    }

    static Type? PlayerBagType()
    {
        if (_playerBagResolved)
            return _playerBagType;
        _playerBagResolved = true;
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                var t = asm.GetType("PlayerBag") ?? asm.GetTypes().FirstOrDefault(x => x.Name == "PlayerBag");
                if (t != null && t.IsAbstract && t.IsSealed)
                {
                    _playerBagType = t;
                    break;
                }
            }
            catch
            {
                // Dynamic / reflection-only assemblies.
            }
        }
        return _playerBagType;
    }

    static object? GetPlayerBagProperty(string name)
    {
        var t = PlayerBagType();
        if (t == null) return null;
        return t.GetProperty(name, BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
    }

    static bool GetPlayerBagBool(string name)
    {
        var v = GetPlayerBagProperty(name);
        return v is bool b && b;
    }

    static void InvokePlayerBag(string method, object[] args, Type[] argTypes)
    {
        var t = PlayerBagType();
        if (t == null) return;
        var m = t.GetMethod(method, BindingFlags.Public | BindingFlags.Static, binder: null, types: argTypes, modifiers: null)
                ?? t.GetMethod(method, BindingFlags.Public | BindingFlags.Static);
        try { m?.Invoke(null, args); }
        catch (Exception ex)
        {
            EngineDiagnostics.PrintError($"[RL] player native {method}: {ex.InnerException?.Message ?? ex.Message}");
        }
    }

    static void TickEquippedFire(float dt, bool primaryHeld, bool primaryPressed)
    {
        if (!GetPlayerBagBool("CanFireEquipped"))
            return;
        var equipped = GetPlayerBagProperty("Equipped");
        if (equipped == null)
            return;
        var tick = equipped.GetType().GetMethod(
            "TickFire",
            BindingFlags.Public | BindingFlags.Instance,
            binder: null,
            types: new[] { typeof(float), typeof(bool), typeof(bool), typeof(bool), typeof(bool) },
            modifiers: null);
        if (tick == null)
            return;
        try
        {
            tick.Invoke(equipped, new object[] { dt, primaryHeld, primaryPressed, false, false });
        }
        catch (Exception ex)
        {
            EngineDiagnostics.PrintError($"[RL] player_fire_tick: {ex.InnerException?.Message ?? ex.Message}");
        }
    }
}
