using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;
using Virtual3D.UI;

namespace Virtual3D.Graphs
{
    // --- EVENTS ---

    [NodeCategory("Events")]
    [Node("On Begin Play")]
    public class OnBeginPlayNode : LogicNode
    {
        private EditorPin _out;
        public OnBeginPlayNode() : base("On Begin Play", "Fired when the game or actor starts.")
        {
            _out = AddOutput("Out", PinType.Flow);
        }
        public override EditorPin? Execute(LogicContext context) => _out;
    }

    [NodeCategory("Events")]
    [Node("On Tick")]
    public class OnTickNode : LogicNode
    {
        private EditorPin _out;
        private EditorPin _deltaSeconds;
        public OnTickNode() : base("On Tick", "Fired every frame.")
        {
            _out = AddOutput("Out", PinType.Flow);
            _deltaSeconds = AddOutput("Delta Seconds", PinType.Float);
        }
        public override EditorPin? Execute(LogicContext context) => _out;
        public override object? GetOutputValue(EditorPin pin, LogicContext context)
        {
            if (pin == _deltaSeconds) return context.DeltaTime;
            return null;
        }
    }

    [NodeCategory("Events")]
    [Node("On Overlap Begin")]
    public class OnOverlapBeginNode : LogicNode
    {
        private EditorPin _out;
        private EditorPin _otherActor;
        public OnOverlapBeginNode() : base("On Overlap Begin", "Fired when this actor starts overlapping another.")
        {
            _out = AddOutput("Out", PinType.Flow);
            _otherActor = AddOutput("Other Actor", PinType.Wildcard);
        }
        public override EditorPin? Execute(LogicContext context) => _out;
    }

    [NodeCategory("Events")]
    [Node("On Overlap End")]
    public class OnOverlapEndNode : LogicNode
    {
        private EditorPin _out;
        private EditorPin _otherActor;
        public OnOverlapEndNode() : base("On Overlap End", "Fired when this actor stops overlapping another.")
        {
            _out = AddOutput("Out", PinType.Flow);
            _otherActor = AddOutput("Other Actor", PinType.Wildcard);
        }
        public override EditorPin? Execute(LogicContext context) => _out;
    }

    // --- FLOW CONTROL ---

    [NodeCategory("Flow Control")]
    [Node("Branch")]
    public class BranchNode : LogicNode
    {
        private EditorPin _in;
        private EditorPin _condition;
        private EditorPin _true;
        private EditorPin _false;

        public BranchNode() : base("Branch", "If/Else control flow")
        {
            _in = AddInput("In", PinType.Flow);
            _condition = AddInput("Condition", PinType.Int); 
            _true = AddOutput("True", PinType.Flow);
            _false = AddOutput("False", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var cond = GetInputValue(_condition, context);
            bool value = false;
            if (cond is int i) value = i != 0;
            if (cond is float f) value = Math.Abs(f) > 0.001f;
            if (cond is bool b) value = b;

            return value ? _true : _false;
        }
    }

    [NodeCategory("Flow Control")]
    [Node("Sequence")]
    public class SequenceNode : LogicNode
    {
        private List<EditorPin> _outputs = new List<EditorPin>();

        public SequenceNode() : base("Sequence", "Executes multiple flow pins in order")
        {
            AddInput("In", PinType.Flow);
            _outputs.Add(AddOutput("Then 0", PinType.Flow));
            _outputs.Add(AddOutput("Then 1", PinType.Flow));
        }

        public override EditorPin? Execute(LogicContext context)
        {
            // Interpreter handles the multi-pin execution stack
            return null; 
        }
    }

    [NodeCategory("Flow Control")]
    [Node("For Loop")]
    public class ForLoopNode : LogicNode
    {
        private EditorPin _firstIndex;
        private EditorPin _lastIndex;
        private EditorPin _loopBody;
        private EditorPin _index;
        private EditorPin _completed;

        public ForLoopNode() : base("For Loop", "Iterates from First Index to Last Index.")
        {
            AddInput("In", PinType.Flow);
            _firstIndex = AddInput("First Index", PinType.Int);
            _lastIndex = AddInput("Last Index", PinType.Int);
            _loopBody = AddOutput("Loop Body", PinType.Flow);
            _index = AddOutput("Index", PinType.Int);
            _completed = AddOutput("Completed", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context) => null; // Interpreter logic
    }

    [NodeCategory("Flow Control")]
    [Node("While Loop")]
    public class WhileLoopNode : LogicNode
    {
        private EditorPin _condition;
        private EditorPin _loopBody;
        private EditorPin _completed;

        public WhileLoopNode() : base("While Loop", "Executes as long as condition is true.")
        {
            AddInput("In", PinType.Flow);
            _condition = AddInput("Condition", PinType.Int);
            _loopBody = AddOutput("Loop Body", PinType.Flow);
            _completed = AddOutput("Completed", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context) => null; // Interpreter logic
    }

    [NodeCategory("Flow Control")]
    [Node("Do Once")]
    public class DoOnceNode : LogicNode
    {
        private EditorPin _reset;
        private EditorPin _out;
        private bool _done = false;

        public DoOnceNode() : base("Do Once", "Executes the output pin only once until reset.")
        {
            AddInput("In", PinType.Flow);
            _reset = AddInput("Reset", PinType.Flow);
            _out = AddOutput("Out", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            // State needs to be per-context (per-instance)
            return _out;
        }
    }

    [NodeCategory("Flow Control")]
    [Node("Do N")]
    public class DoNNode : LogicNode
    {
        private EditorPin _n;
        private EditorPin _reset;
        private EditorPin _out;
        private EditorPin _counter;

        public DoNNode() : base("Do N", "Executes output N times then stops until reset.")
        {
            AddInput("In", PinType.Flow);
            _n = AddInput("N", PinType.Int);
            _reset = AddInput("Reset", PinType.Flow);
            _out = AddOutput("Out", PinType.Flow);
            _counter = AddOutput("Counter", PinType.Int);
        }

        public override EditorPin? Execute(LogicContext context) => _out;
    }

    [NodeCategory("Flow Control")]
    [Node("Gate")]
    public class GateNode : LogicNode
    {
        private EditorPin _open;
        private EditorPin _close;
        private EditorPin _toggle;
        private EditorPin _out;

        public GateNode() : base("Gate", "Allows or blocks flow based on state.")
        {
            AddInput("Enter", PinType.Flow);
            _open = AddInput("Open", PinType.Flow);
            _close = AddInput("Close", PinType.Flow);
            _toggle = AddInput("Toggle", PinType.Flow);
            _out = AddOutput("Exit", PinType.Flow);
            AddInput("Start Closed", PinType.Int);
        }

        public override EditorPin? Execute(LogicContext context) => _out;
    }

    [NodeCategory("Flow Control")]
    [Node("MultiGate")]
    public class MultiGateNode : LogicNode
    {
        private EditorPin _reset;
        public MultiGateNode() : base("MultiGate", "Executes different output pins in sequence or random.")
        {
            AddInput("In", PinType.Flow);
            _reset = AddInput("Reset", PinType.Flow);
            AddInput("Is Random", PinType.Int);
            AddInput("Loop", PinType.Int);
            AddOutput("Out 0", PinType.Flow);
            AddOutput("Out 1", PinType.Flow);
        }
        public override EditorPin? Execute(LogicContext context) => null;
    }

    // --- LATENT & TIMERS ---

    [NodeCategory("Flow Control")]
    [Node("Delay")]
    public class DelayNode : LogicNode
    {
        private EditorPin _duration;
        private EditorPin _out;

        public DelayNode() : base("Delay", "Pauses execution for a set duration.")
        {
            AddInput("In", PinType.Flow);
            _duration = AddInput("Duration", PinType.Float);
            _out = AddOutput("Out", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context) => null; // Latent
    }

    [NodeCategory("Flow Control")]
    [Node("Retriggerable Delay")]
    public class RetriggerableDelayNode : LogicNode
    {
        public RetriggerableDelayNode() : base("Retriggerable Delay", "Pauses execution, resets timer on re-entry.")
        {
            AddInput("In", PinType.Flow);
            AddInput("Duration", PinType.Float);
            AddOutput("Out", PinType.Flow);
        }
        public override EditorPin? Execute(LogicContext context) => null;
    }

    [NodeCategory("Flow Control")]
    [Node("Set Timer by Event")]
    public class SetTimerByEventNode : LogicNode
    {
        public SetTimerByEventNode() : base("Set Timer by Event", "Calls an event after a delay.")
        {
            AddInput("In", PinType.Flow);
            AddInput("Event", PinType.Flow);
            AddInput("Time", PinType.Float);
            AddInput("Looping", PinType.Int);
            AddOutput("Out", PinType.Flow);
            AddOutput("Timer Handle", PinType.Wildcard);
        }
        public override EditorPin? Execute(LogicContext context) => null;
    }

    [NodeCategory("Flow Control")]
    [Node("Clear Timer")]
    public class ClearTimerNode : LogicNode
    {
        public ClearTimerNode() : base("Clear Timer", "Stop an active timer.")
        {
            AddInput("In", PinType.Flow);
            AddInput("Timer Handle", PinType.Wildcard);
            AddOutput("Out", PinType.Flow);
        }
        public override EditorPin? Execute(LogicContext context) => null;
    }

    [NodeCategory("Flow Control")]
    [Node("Pause/Resume Timer")]
    public class PauseResumeTimerNode : LogicNode
    {
        public PauseResumeTimerNode() : base("Pause/Resume Timer", "Temporary halts or continues a timer.")
        {
            AddInput("In", PinType.Flow);
            AddInput("Timer Handle", PinType.Wildcard);
            AddInput("Pause", PinType.Int);
            AddOutput("Out", PinType.Flow);
        }
        public override EditorPin? Execute(LogicContext context) => null;
    }

    // --- ACTOR QUERIES ---

    [NodeCategory("GraphNode")]
    [Node("Get All Actors of Class")]
    public class GetAllActorsOfClassNode : LogicNode
    {
        public GetAllActorsOfClassNode() : base("Get All Actors of Class", "Finds all active actors of a type.")
        {
            AddInput("In", PinType.Flow);
            AddInput("Class", PinType.Wildcard);
            AddOutput("Out", PinType.Flow);
            AddOutput("Actors", PinType.Wildcard); // Array type needed
        }
        public override EditorPin? Execute(LogicContext context) => null;
    }

    [NodeCategory("GraphNode")]
    [Node("Get All Actors with Tag")]
    public class GetAllActorsWithTagNode : LogicNode
    {
        public GetAllActorsWithTagNode() : base("Get All Actors with Tag", "Finds all actors with a specific tag.")
        {
            AddInput("In", PinType.Flow);
            AddInput("Tag", PinType.Wildcard); // String
            AddOutput("Out", PinType.Flow);
            AddOutput("Actors", PinType.Wildcard);
        }
        public override EditorPin? Execute(LogicContext context) => null;
    }

    [NodeCategory("GraphNode")]
    [Node("Actor Has Tag")]
    public class ActorHasTagNode : LogicNode
    {
        public ActorHasTagNode() : base("Actor Has Tag", "Returns true if the actor has the tag.")
        {
            AddInput("Actor", PinType.Wildcard);
            AddInput("Tag", PinType.Wildcard);
            AddOutput("Result", PinType.Int);
        }
        public override EditorPin? Execute(LogicContext context) => null;
    }

    [NodeCategory("GraphNode")]
    [Node("Get Component by Class")]
    public class GetComponentByClassNode : LogicNode
    {
        public GetComponentByClassNode() : base("Get Component by Class", "Finds a component on an actor.")
        {
            AddInput("Actor", PinType.Wildcard);
            AddInput("Class", PinType.Wildcard);
            AddOutput("Component", PinType.Wildcard);
        }
        public override EditorPin? Execute(LogicContext context) => null;
    }

    // --- MISC ---

    [NodeCategory("Flow Control")]
    [Node("Stop All Latent Actions")]
    public class StopAllLatentActionsNode : LogicNode
    {
        public StopAllLatentActionsNode() : base("Stop All Latent Actions", "Cancels all delays and timers.")
        {
            AddInput("In", PinType.Flow);
            AddOutput("Out", PinType.Flow);
        }
        public override EditorPin? Execute(LogicContext context) => null;
    }

    [NodeCategory("GraphNode")]
    [Node("Get GraphNode")]
    public class GetGraphNodeNode : LogicNode
    {
        private EditorPin _node;
        public GetGraphNodeNode() : base("Get GraphNode", "Returns the actor this logic graph is running on.")
        {
            _node = AddOutput("Node", PinType.GraphNode);
        }
        public override EditorPin? Execute(LogicContext context) => null;
        public override object? GetOutputValue(EditorPin pin, LogicContext context)
        {
            if (pin == _node) return context.Self;
            return null;
        }
    }

    [NodeCategory("GameGraph")]
    [Node("Get Active Graph")]
    public class GetActiveGraphNode : LogicNode
    {
        public GetActiveGraphNode() : base("Get Active Graph", "Returns the current executing graph.")
        {
            AddOutput("Graph", PinType.Wildcard);
        }
        public override EditorPin? Execute(LogicContext context) => null;
    }
}
