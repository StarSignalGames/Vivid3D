using System;
using OpenTK.Mathematics;
using Virtual3D.UI;

namespace Virtual3D.Graphs
{
    [NodeCategory("System")]
    [Node("Print String")]
    public class PrintStringNode : LogicNode
    {
        private EditorPin _in;
        private EditorPin _message;
        private EditorPin _out;

        public PrintStringNode() : base("Print String", "Prints a message to the console")
        {
            _in = AddInput("In", PinType.Flow);
            _message = AddInput("Message", PinType.Wildcard);
            _out = AddOutput("Out", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var msg = GetInputValue(_message, context);
            Console.WriteLine($"[Script LOG]: {msg}");
            return _out;
        }
    }
}
