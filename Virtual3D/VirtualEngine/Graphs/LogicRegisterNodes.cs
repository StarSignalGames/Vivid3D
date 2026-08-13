using System;
using Virtual3D.Core;
using Virtual3D.UI;

namespace Virtual3D.Graphs
{
    /// <summary>Writes a value into the global <see cref="Register"/> by string name.</summary>
    [NodeCategory("Register")]
    [Node("Register Set")]
    public class LogicRegisterSetNode : LogicNode
    {
        private readonly EditorPin _name;
        private readonly EditorPin _value;
        private readonly EditorPin _out;

        public LogicRegisterSetNode() : base("Register Set", "Sets a global Register value by string name.")
        {
            AddInput("In", PinType.Flow);
            _name = AddInput("Name", PinType.String, "Found Red Key");
            _value = AddInput("Value", PinType.Wildcard);
            _out = AddOutput("Out", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var name = GetInputValue<string>(_name, context);
            if (string.IsNullOrEmpty(name))
            {
                Console.WriteLine("[Register Set] Name is empty.");
                return _out;
            }

            var value = GetInputValue(_value, context);
            Register.SetDynamic(name, value);
            return _out;
        }
    }

    /// <summary>Reads a value from the global <see cref="Register"/> by string name.</summary>
    [NodeCategory("Register")]
    [Node("Register Get")]
    public class LogicRegisterGetNode : LogicNode
    {
        private readonly EditorPin _name;
        private readonly EditorPin _value;
        private readonly EditorPin _exists;

        public LogicRegisterGetNode() : base("Register Get", "Gets a global Register value by string name.")
        {
            _name = AddInput("Name", PinType.String, "Found Red Key");
            _value = AddOutput("Value", PinType.Wildcard);
            _exists = AddOutput("Exists", PinType.Bool);
        }

        public override EditorPin? Execute(LogicContext context) => null;

        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            var name = GetInputValue<string>(_name, context) ?? "";

            if (outputPin == _exists)
                return !string.IsNullOrEmpty(name) && Register.ValueExists(name);

            if (outputPin == _value)
            {
                if (string.IsNullOrEmpty(name))
                    return null;
                return Register.TryGetDynamic(name, out var value) ? value : null;
            }

            return null;
        }
    }

    /// <summary>Checks whether a name exists in the global <see cref="Register"/>.</summary>
    [NodeCategory("Register")]
    [Node("Register Exists")]
    public class LogicRegisterExistsNode : LogicNode
    {
        private readonly EditorPin _name;
        private readonly EditorPin _exists;

        public LogicRegisterExistsNode() : base("Register Exists", "Returns true if a global Register name exists.")
        {
            _name = AddInput("Name", PinType.String, "Found Red Key");
            _exists = AddOutput("Exists", PinType.Bool);
        }

        public override EditorPin? Execute(LogicContext context) => null;

        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            if (outputPin != _exists)
                return null;

            var name = GetInputValue<string>(_name, context);
            return !string.IsNullOrEmpty(name) && Register.ValueExists(name);
        }
    }

    /// <summary>Removes a name from the global <see cref="Register"/>.</summary>
    [NodeCategory("Register")]
    [Node("Register Remove")]
    public class LogicRegisterRemoveNode : LogicNode
    {
        private readonly EditorPin _name;
        private readonly EditorPin _out;
        private readonly EditorPin _removed;

        public LogicRegisterRemoveNode() : base("Register Remove", "Removes a global Register entry by string name.")
        {
            AddInput("In", PinType.Flow);
            _name = AddInput("Name", PinType.String, "Found Red Key");
            _out = AddOutput("Out", PinType.Flow);
            _removed = AddOutput("Removed", PinType.Bool);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var name = GetInputValue<string>(_name, context);
            bool removed = !string.IsNullOrEmpty(name) && Register.Remove(name);
            context.SetCachedValue(_removed, removed);
            return _out;
        }

        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            if (outputPin == _removed)
                return context.GetCachedValue(_removed) ?? false;
            return null;
        }
    }
}
