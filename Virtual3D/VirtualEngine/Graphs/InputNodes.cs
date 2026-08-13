using System;
using OpenTK.Mathematics;
using Virtual3D.UI;
using Virtual3D.Input;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace Virtual3D.Graphs
{
    [NodeCategory("Input")]
    public abstract class InputNode : LogicNode
    {
        public InputNode(string name, string description = "") : base(name, description) { }
    }

    #region Axis and Action Nodes

    [Node("Input Axis")]
    public class InputAxisNode : InputNode
    {
        public InputAxisNode() : base("Input Axis", "Returns the current value of a named input axis (e.g., 'Horizontal').")
        {
            AddInput("Axis Name", PinType.String, "Horizontal");
            AddOutput("Axis Value", PinType.Float);
        }

        public override EditorPin? Execute(LogicContext context) => null;

        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            var axisName = GetInputValue(Inputs[0], context) as string;
            if (string.IsNullOrEmpty(axisName)) return 0.0f;
            return GameInput.GetAxisValue(axisName);
        }
    }

    [Node("Input Action")]
    public class InputActionNode : InputNode
    {
        public InputActionNode() : base("Input Action", "Fires events when a named action (e.g., 'Jump') is pressed or released.")
        {
            AddInput("Action Name", PinType.String, "Jump");
            AddOutput("Pressed", PinType.Flow);
            AddOutput("Released", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var actionName = GetInputValue(Inputs[0], context) as string;
            if (string.IsNullOrEmpty(actionName)) return null;

            if (GameInput.IsActionPressed(actionName)) return Outputs[0];
            if (GameInput.IsActionReleased(actionName)) return Outputs[1];

            return null;
        }
    }

    #endregion

    #region Mouse Nodes

    [Node("Get Mouse Position")]
    public class GetMousePositionNode : InputNode
    {
        public GetMousePositionNode() : base("Get Mouse Position", "Returns the current mouse coordinates in screen space.")
        {
            AddOutput("Position", PinType.Vec2);
        }

        public override EditorPin? Execute(LogicContext context) => null;

        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            return GameInput.MousePosition;
        }
    }

    [Node("Get Mouse Delta")]
    public class GetMouseDeltaNode : InputNode
    {
        public GetMouseDeltaNode() : base("Get Mouse Delta", "Returns the mouse movement since the last frame.")
        {
            AddOutput("Delta", PinType.Vec2);
        }

        public override EditorPin? Execute(LogicContext context) => null;

        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            return new Vector2(GameInput.MouseDeltaX, GameInput.MouseDeltaY);
        }
    }

    [Node("Is Mouse Button Down")]
    public class IsMouseButtonDownNode : InputNode
    {
        public IsMouseButtonDownNode() : base("Is Mouse Button Down", "Checks if a specific mouse button is currently held.")
        {
            AddInput("Button Index", PinType.Int, "0");
            AddOutput("Is Down", PinType.Bool);
        }

        public override EditorPin? Execute(LogicContext context) => null;

        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            var btn = (int)(GetInputValue(Inputs[0], context) ?? 0);
            return GameInput.IsButtonDown(btn);
        }
    }

    #endregion

    #region Keyboard Nodes

    [Node("Is Key Down")]
    public class IsKeyDownNode : InputNode
    {
        public IsKeyDownNode() : base("Is Key Down", "Checks if a specific keyboard key is currently held.")
        {
            AddInput("Key Name", PinType.String, "Space");
            AddOutput("Is Down", PinType.Bool);
        }

        public override EditorPin? Execute(LogicContext context) => null;

        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            var keyStr = GetInputValue(Inputs[0], context) as string;
            if (Enum.TryParse<Keys>(keyStr, true, out var key))
            {
                return GameInput.IsKeyDown(key);
            }
            return false;
        }
    }

    [Node("On Key Event")]
    public class OnKeyEventNode : InputNode
    {
        public OnKeyEventNode() : base("On Key Event", "Fires when a specific key is pressed or released.")
        {
            AddInput("Key Name", PinType.String, "Space");
            AddOutput("Pressed", PinType.Flow);
            AddOutput("Released", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var keyStr = GetInputValue(Inputs[0], context) as string;
            if (Enum.TryParse<Keys>(keyStr, true, out var key))
            {
                if (GameInput.IsKeyPressed(key)) return Outputs[0];
                // Manually check release since GameInput doesn't have a direct IsKeyReleased mapping yet
                // (Note: This logic is simplified and depends on the Tick loop calling this node)
            }
            return null;
        }
    }

    #endregion

    #region Gamepad Nodes

    [Node("Get Gamepad Axis Value")]
    public class GetGamepadAxisNode : InputNode
    {
        public GetGamepadAxisNode() : base("Get Gamepad Axis", "Returns the value of a gamepad analog axis.")
        {
            AddInput("Axis Index", PinType.Int, "0");
            AddOutput("Value", PinType.Float);
        }

        public override EditorPin? Execute(LogicContext context) => null;

        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            // Placeholder: GameInput doesn't expose gamepad axes directly yet
            return 0.0f;
        }
    }

    [Node("Gamepad Rumble")]
    public class GamepadRumbleNode : InputNode
    {
        public GamepadRumbleNode() : base("Gamepad Rumble", "Triggers hardware vibration.")
        {
            AddInput("Exec", PinType.Flow);
            AddInput("Force", PinType.Float, "1.0");
            AddInput("Duration", PinType.Float, "0.5");
            AddOutput("Done", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            // Placeholder: Hardware feedback implementation
            return Outputs[0];
        }
    }

    #endregion
}
