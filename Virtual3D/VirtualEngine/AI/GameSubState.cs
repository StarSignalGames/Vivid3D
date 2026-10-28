using System;
using System.Collections.Generic;
using Virtual3D.World;

namespace Virtual3D.AI
{
    /// <summary>
    /// Code-authored leaf behavior for a 3D <see cref="GameNode"/> state machine.
    /// Prefer editor-wired <c>OnComplete</c> / <c>OnEvent</c> edges; use the helpers below
    /// so Idle→Patrol (timed, random, or event) stays a few lines — not a transition table.
    /// </summary>
    public abstract class GameSubState
    {
        private readonly List<TimerJob> _timers = new();
        private bool _completed;

        public GameNode Owner { get; private set; } = null!;
        public StateMachineInstance Machine { get; private set; } = null!;
        public string NodeId { get; private set; } = "";
        public string NodeName { get; private set; } = "";
        public float TimeInState { get; private set; }

        public StateBlackboard Blackboard => Machine.Blackboard;

        internal void Bind(StateMachineInstance machine, GameNode owner, string nodeId, string nodeName)
        {
            Machine = machine;
            Owner = owner;
            NodeId = nodeId;
            NodeName = nodeName;
        }

        public virtual void OnEnter() { }
        public virtual void OnUpdate(float dt) { }
        public virtual void OnExit() { }

        internal void InternalEnter()
        {
            _completed = false;
            TimeInState = 0f;
            _timers.Clear();
            OnEnter();
        }

        internal void InternalUpdate(float dt)
        {
            TimeInState += dt;
            TickTimers(dt);
            OnUpdate(dt);
        }

        internal void InternalExit()
        {
            _timers.Clear();
            OnExit();
        }

        /// <summary>
        /// Finish this leaf. The machine picks an editor <c>OnComplete</c> edge from this node
        /// (weighted random if several). Idle can just <c>WaitThenCompleteRandom(2,5)</c>.
        /// </summary>
        protected void Complete()
        {
            if (_completed) return;
            _completed = true;
            Machine.RequestComplete(NodeId);
        }

        /// <summary>Jump to a state by graph node name (bypasses OnComplete wiring).</summary>
        protected void GoTo(string stateName) => Machine.RequestGoToByName(stateName);

        /// <summary>Pick one of the named states at random and go there.</summary>
        protected void GoToRandom(params string[] stateNames)
        {
            if (stateNames == null || stateNames.Length == 0) return;
            int i = Machine.NextRandom(stateNames.Length);
            GoTo(stateNames[i]);
        }

        /// <summary>Raise a machine event (same as <see cref="StateMachineComponent.SendEvent"/>).</summary>
        protected void SendEvent(string eventName) => Machine.SendEvent(eventName);

        protected void After(float seconds, Action action)
        {
            if (action == null || seconds < 0f) return;
            _timers.Add(new TimerJob { Remaining = seconds, Interval = 0f, Action = action, Repeat = false });
        }

        protected void AfterRandom(float minSeconds, float maxSeconds, Action action)
        {
            float t = Lerp(minSeconds, maxSeconds, Machine.NextFloat());
            After(t, action);
        }

        protected void Every(float seconds, Action action)
        {
            if (action == null || seconds <= 0f) return;
            _timers.Add(new TimerJob { Remaining = seconds, Interval = seconds, Action = action, Repeat = true });
        }

        /// <summary>Wait, then <see cref="Complete"/> — editor wires where Idle goes next.</summary>
        protected void WaitThenComplete(float seconds) => After(seconds, Complete);

        /// <summary>Wait a random duration, then Complete (typical Idle → Patrol via graph weights).</summary>
        protected void WaitThenCompleteRandom(float minSeconds, float maxSeconds)
            => AfterRandom(minSeconds, maxSeconds, Complete);

        /// <summary>Wait, then jump by name (when you do not want an OnComplete edge).</summary>
        protected void WaitThenGoTo(float seconds, string stateName)
            => After(seconds, () => GoTo(stateName));

        protected void WaitThenGoToRandom(float minSeconds, float maxSeconds, params string[] stateNames)
            => AfterRandom(minSeconds, maxSeconds, () => GoToRandom(stateNames));

        private void TickTimers(float dt)
        {
            for (int i = _timers.Count - 1; i >= 0; i--)
            {
                var job = _timers[i];
                job.Remaining -= dt;
                if (job.Remaining > 0f)
                {
                    _timers[i] = job;
                    continue;
                }

                try { job.Action(); }
                catch (Exception ex)
                {
                    Console.WriteLine($"[GameSubState] Timer on '{NodeName}': {ex.Message}");
                }

                if (job.Repeat)
                {
                    job.Remaining = job.Interval;
                    _timers[i] = job;
                }
                else
                {
                    _timers.RemoveAt(i);
                }
            }
        }

        private static float Lerp(float a, float b, float t)
        {
            if (b < a) (a, b) = (b, a);
            return a + (b - a) * t;
        }

        private struct TimerJob
        {
            public float Remaining;
            public float Interval;
            public Action Action;
            public bool Repeat;
        }
    }
}
