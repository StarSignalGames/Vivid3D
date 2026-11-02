using System;
using System.Collections.Generic;
using System.Linq;
using Virtual3D.World;

namespace Virtual3D.AI
{
    /// <summary>
    /// Runtime HFSM with Unity/UE/XState-style features:
    /// Entry/Exit/Any, conduits, aliases, history, finals, delayed transitions,
    /// blackboard guards, and parallel regions.
    /// </summary>
    public sealed class StateMachineInstance
    {
        private readonly StateMachineAsset _asset;
        private readonly GameNode _owner;
        private readonly Dictionary<string, GameSubState?> _leafInstances = new(StringComparer.Ordinal);
        private readonly List<string> _activeChain = new(); // primary root → leaf
        private readonly Dictionary<string, List<string>> _parallelChains = new(StringComparer.Ordinal); // regionId → chain
        private readonly Dictionary<string, string> _historyShallow = new(StringComparer.Ordinal); // compositeId → last child
        private readonly Dictionary<string, List<string>> _historyDeep = new(StringComparer.Ordinal); // compositeId → chain suffix
        private readonly Queue<string> _pendingEvents = new();
        private readonly List<(string FromId, float Remaining, string TransitionId)> _delayTimers = new();
        private string? _pendingGoToId;
        private string? _pendingCompleteFromId;
        private readonly Random _rng = new();

        public StateMachineAsset Asset => _asset;
        public GameNode Owner => _owner;
        public StateBlackboard Blackboard { get; } = new();
        public bool IsRunning { get; private set; }
        public string? LastEvent { get; private set; }
        public IReadOnlyList<string> ActiveChainIds => _activeChain;

        public event Action? ActiveChainChanged;

        public StateMachineInstance(StateMachineAsset asset, GameNode owner)
        {
            _asset = asset ?? throw new ArgumentNullException(nameof(asset));
            _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        }

        public void Start()
        {
            Stop();
            IsRunning = true;
            Blackboard.Clear();
            string? entry = _asset.EntryNodeId ?? _asset.Nodes.FirstOrDefault()?.Id;
            if (entry == null) return;
            TransitionTo(entry);
        }

        public void Stop()
        {
            ExitActiveChain();
            foreach (var kv in _parallelChains.ToList())
                ExitChain(kv.Value);
            _parallelChains.Clear();
            _activeChain.Clear();
            _pendingEvents.Clear();
            _delayTimers.Clear();
            _pendingGoToId = null;
            _pendingCompleteFromId = null;
            IsRunning = false;
            ActiveChainChanged?.Invoke();
        }

        public void SendEvent(string eventName)
        {
            if (!IsRunning || string.IsNullOrWhiteSpace(eventName)) return;
            _pendingEvents.Enqueue(eventName.Trim());
        }

        internal void RequestComplete(string fromNodeId)
        {
            if (!IsRunning) return;
            _pendingCompleteFromId = fromNodeId;
        }

        internal void RequestGoToByName(string stateName)
        {
            var node = _asset.FindNodeByName(stateName);
            if (node == null)
            {
                Console.WriteLine($"[StateMachine] GoTo unknown state '{stateName}' on '{_owner.Name}'");
                return;
            }
            _pendingGoToId = node.Id;
        }

        public int NextRandom(int count) => count <= 1 ? 0 : _rng.Next(count);
        public float NextFloat() => (float)_rng.NextDouble();

        public void Update(float dt)
        {
            if (!IsRunning) return;

            for (int i = 0; i < _activeChain.Count; i++)
            {
                if (_leafInstances.TryGetValue(_activeChain[i], out var sub) && sub != null)
                    sub.InternalUpdate(dt);
            }

            foreach (var chain in _parallelChains.Values)
            {
                for (int i = 0; i < chain.Count; i++)
                {
                    if (_leafInstances.TryGetValue(chain[i], out var sub) && sub != null)
                        sub.InternalUpdate(dt);
                }
            }

            TickDelayTimers(dt);
            ResolvePending();
        }

        private void TickDelayTimers(float dt)
        {
            for (int i = _delayTimers.Count - 1; i >= 0; i--)
            {
                var t = _delayTimers[i];
                t.Remaining -= dt;
                if (t.Remaining > 0f)
                {
                    _delayTimers[i] = t;
                    continue;
                }

                _delayTimers.RemoveAt(i);
                var def = _asset.Transitions.FirstOrDefault(x => x.Id == t.TransitionId);
                if (def != null && IsNodeActive(t.FromId))
                {
                    TransitionTo(def.ToId);
                    return;
                }
            }
        }

        private void ResolvePending()
        {
            if (_pendingGoToId != null)
            {
                string id = _pendingGoToId;
                _pendingGoToId = null;
                _pendingCompleteFromId = null;
                TransitionTo(id);
                return;
            }

            // Drain Completes in one tick. Exit nodes only queue the parent Complete —
            // without this loop a parallel sibling can overwrite that pending id next
            // frame and leave the machine stranded (LookAround → Exit → hang in Idle anim).
            int completeGuard = 0;
            while (_pendingCompleteFromId != null && completeGuard++ < 16)
            {
                string from = _pendingCompleteFromId;
                _pendingCompleteFromId = null;
                if (TryPickOnComplete(from, out string? toId) && toId != null)
                {
                    TransitionTo(toId);
                    continue;
                }

                // Final / Exit with no edge: bubble complete to parent composite
                var fromNode = _asset.FindNode(from);
                if (fromNode?.Kind is StateNodeKind.Final or StateNodeKind.Exit
                    && !string.IsNullOrEmpty(fromNode.ParentId))
                {
                    _pendingCompleteFromId = fromNode.ParentId;
                    continue;
                }

                break;
            }

            while (_pendingEvents.Count > 0)
            {
                string ev = _pendingEvents.Dequeue();
                LastEvent = ev;
                if (TryPickOnEvent(ev, out string? toId) && toId != null)
                {
                    TransitionTo(toId);
                    return;
                }
            }

            // Guard / Automatic evaluation from active leaf (low priority after events)
            if (_activeChain.Count > 0)
            {
                string leaf = _activeChain[^1];
                if (TryPickAutomaticOrGuard(leaf, out string? autoTo) && autoTo != null)
                    TransitionTo(autoTo);
            }
        }

        private bool TryPickOnComplete(string fromId, out string? toId)
        {
            toId = null;
            var matches = CollectTransitions(fromId, StateTransitionTrigger.OnComplete, null);
            if (matches.Count == 0) return false;
            toId = ResolveDestination(PickWeighted(matches).ToId);
            return toId != null;
        }

        private bool TryPickOnEvent(string eventName, out string? toId)
        {
            toId = null;
            // Leaf → root, then Any State in each scope (Unity Any State)
            for (int c = _activeChain.Count - 1; c >= 0; c--)
            {
                string nodeId = _activeChain[c];
                var best = BestPriority(CollectTransitions(nodeId, StateTransitionTrigger.OnEvent, eventName));
                if (best != null)
                {
                    toId = ResolveDestination(best.ToId);
                    return toId != null;
                }

                var node = _asset.FindNode(nodeId);
                string? scope = node?.ParentId;
                var any = _asset.FindChildOfKind(scope, StateNodeKind.Any);
                if (any != null)
                {
                    best = BestPriority(CollectTransitions(any.Id, StateTransitionTrigger.OnEvent, eventName));
                    if (best != null)
                    {
                        toId = ResolveDestination(best.ToId);
                        return toId != null;
                    }
                }
            }
            return false;
        }

        private bool TryPickAutomaticOrGuard(string fromId, out string? toId)
        {
            toId = null;
            var autos = CollectTransitions(fromId, StateTransitionTrigger.Automatic, null);
            autos.AddRange(CollectTransitions(fromId, StateTransitionTrigger.Guard, null)
                .Where(t => EvaluateGuard(t.GuardKey)));
            if (autos.Count == 0) return false;
            var best = BestPriority(autos);
            if (best == null) return false;
            toId = ResolveDestination(best.ToId);
            return toId != null;
        }

        private List<StateMachineTransitionDef> CollectTransitions(
            string fromId, StateTransitionTrigger trigger, string? eventName)
        {
            var list = new List<StateMachineTransitionDef>();
            for (int i = 0; i < _asset.Transitions.Count; i++)
            {
                var t = _asset.Transitions[i];
                if (t.Trigger != trigger) continue;
                if (!SourceMatches(t.FromId, fromId)) continue;
                if (trigger == StateTransitionTrigger.OnEvent
                    && !string.Equals(t.EventName, eventName, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (trigger == StateTransitionTrigger.Guard && !EvaluateGuard(t.GuardKey))
                    continue;
                list.Add(t);
            }
            return list;
        }

        /// <summary>True if transition source is this node, or an alias that includes it.</summary>
        private bool SourceMatches(string transitionFromId, string activeNodeId)
        {
            if (string.Equals(transitionFromId, activeNodeId, StringComparison.Ordinal))
                return true;

            var src = _asset.FindNode(transitionFromId);
            if (src == null || src.Kind != StateNodeKind.Alias) return false;
            if (src.GlobalAlias)
            {
                var active = _asset.FindNode(activeNodeId);
                return active != null && string.Equals(active.ParentId, src.ParentId, StringComparison.Ordinal)
                       && active.Kind is StateNodeKind.Leaf or StateNodeKind.Composite or StateNodeKind.Parallel
                           or StateNodeKind.Final;
            }
            return src.AliasSourceIds.Contains(activeNodeId, StringComparer.Ordinal);
        }

        private bool EvaluateGuard(string? guardKey)
        {
            if (string.IsNullOrWhiteSpace(guardKey)) return false;
            string key = guardKey.Trim();
            bool invert = key.StartsWith('!');
            if (invert) key = key[1..].Trim();
            bool value = Blackboard.GetBool(key);
            return invert ? !value : value;
        }

        private static StateMachineTransitionDef? BestPriority(List<StateMachineTransitionDef> matches)
        {
            if (matches.Count == 0) return null;
            StateMachineTransitionDef? best = null;
            for (int i = 0; i < matches.Count; i++)
            {
                var t = matches[i];
                if (best == null || t.Priority > best.Priority)
                    best = t;
            }
            return best;
        }

        private StateMachineTransitionDef PickWeighted(List<StateMachineTransitionDef> matches)
        {
            // Weight ≤ 0 means disabled (e.g. Search parked at weight 0).
            var live = matches.Where(t => t.Weight > 0f).ToList();
            if (live.Count == 0) return matches[0];
            if (live.Count == 1) return live[0];
            float total = 0f;
            for (int i = 0; i < live.Count; i++)
                total += live[i].Weight;
            float roll = NextFloat() * total;
            float acc = 0f;
            for (int i = 0; i < live.Count; i++)
            {
                acc += live[i].Weight;
                if (roll <= acc) return live[i];
            }
            return live[^1];
        }

        private string? ResolveDestination(string targetId)
        {
            var target = _asset.FindNode(targetId);
            if (target == null) return null;

            // Conduit: immediately follow best Automatic / Guard / weighted Complete out
            int guard = 0;
            while (target.Kind == StateNodeKind.Conduit && guard++ < 8)
            {
                var outs = CollectTransitions(target.Id, StateTransitionTrigger.Automatic, null);
                outs.AddRange(CollectTransitions(target.Id, StateTransitionTrigger.Guard, null));
                outs.AddRange(CollectTransitions(target.Id, StateTransitionTrigger.OnComplete, null));
                if (outs.Count == 0) return null;
                var pick = outs.Any(t => t.Trigger == StateTransitionTrigger.OnComplete)
                    ? PickWeighted(outs.Where(t => t.Trigger == StateTransitionTrigger.OnComplete).ToList())
                    : BestPriority(outs);
                if (pick == null) return null;
                target = _asset.FindNode(pick.ToId);
                if (target == null) return null;
            }

            if (target.Kind == StateNodeKind.History)
                return ResolveHistory(target);

            if (target.Kind == StateNodeKind.Entry)
            {
                // Follow Entry Automatic edge or composite DefaultChildId
                var outs = CollectTransitions(target.Id, StateTransitionTrigger.Automatic, null);
                if (outs.Count > 0)
                {
                    var dest = ResolveDestination(BestPriority(outs)!.ToId);
                    if (dest != null) return dest;
                }
                if (!string.IsNullOrEmpty(target.ParentId))
                {
                    var parent = _asset.FindNode(target.ParentId);
                    if (parent != null && !string.IsNullOrEmpty(parent.DefaultChildId)
                        && parent.DefaultChildId != target.Id)
                        return ResolveDestination(parent.DefaultChildId!);
                    var firstLeaf = _asset.ChildrenOf(target.ParentId)
                        .FirstOrDefault(c => c.Kind is StateNodeKind.Leaf or StateNodeKind.Final
                            or StateNodeKind.Composite or StateNodeKind.Parallel);
                    if (firstLeaf != null) return ResolveDestination(firstLeaf.Id);
                }
                return null;
            }

            return target.Id;
        }

        private string? ResolveHistory(StateMachineNodeDef historyNode)
        {
            string? compositeId = historyNode.ParentId;
            if (compositeId == null) return null;

            if (historyNode.HistoryMode == HistoryMode.Deep
                && _historyDeep.TryGetValue(compositeId, out var deep)
                && deep.Count > 0)
                return deep[^1];

            if (_historyShallow.TryGetValue(compositeId, out var shallow))
                return ResolveDestination(shallow);

            var composite = _asset.FindNode(compositeId);
            if (composite?.DefaultChildId != null)
                return ResolveDestination(composite.DefaultChildId);
            return null;
        }

        private void TransitionTo(string targetId)
        {
            var resolved = ResolveDestination(targetId);
            if (resolved == null) return;
            var target = _asset.FindNode(resolved);
            if (target == null) return;

            if (target.Kind == StateNodeKind.Exit)
            {
                // Leaving this scope — complete parent
                if (!string.IsNullOrEmpty(target.ParentId))
                    RequestComplete(target.ParentId!);
                return;
            }

            // Record where we were (Unity-style) so History can restore past interrupts
            var previous = _activeChain.Count > 0 ? _activeChain.ToList() : null;

            if (target.Kind == StateNodeKind.Parallel)
            {
                EnterParallel(target);
                if (previous != null) RecordHistory(previous);
                return;
            }

            target = ResolveToLeaf(target);
            if (target == null) return;

            var newChain = BuildChainTo(target.Id);
            ApplyChain(newChain);
            if (previous != null)
                RecordHistory(previous);
            else
                RecordHistory(newChain);
            ScheduleDelaysForActive();
        }

        private void EnterParallel(StateMachineNodeDef parallel)
        {
            // Enter parallel container on main chain, then each region independently.
            var containerChain = BuildChainTo(parallel.Id);
            ApplyChain(containerChain);

            var regions = _asset.ChildrenOf(parallel.Id)
                .Where(c => c.Kind is StateNodeKind.Leaf or StateNodeKind.Composite
                    or StateNodeKind.Parallel or StateNodeKind.Final)
                .ToList();

            _parallelChains.Clear();
            foreach (var region in regions)
            {
                var leaf = ResolveToLeaf(region);
                if (leaf == null) continue;
                var chain = BuildChainTo(leaf.Id);
                // Only the region subtree (from parallel child down)
                int start = chain.IndexOf(region.Id);
                if (start < 0) start = 0;
                var regionChain = chain.Skip(start).ToList();
                _parallelChains[region.Id] = regionChain;
                for (int i = 0; i < regionChain.Count; i++)
                    EnterNode(regionChain[i]);
            }

            ScheduleDelaysForActive();
            ActiveChainChanged?.Invoke();
        }

        private StateMachineNodeDef? ResolveToLeaf(StateMachineNodeDef node)
        {
            var guard = 0;
            while (node.Kind is StateNodeKind.Composite && guard++ < 32)
            {
                // Prefer Entry routing
                var entry = _asset.FindChildOfKind(node.Id, StateNodeKind.Entry);
                if (entry != null)
                {
                    var viaEntry = ResolveDestination(entry.Id);
                    if (viaEntry != null)
                    {
                        var next = _asset.FindNode(viaEntry);
                        if (next != null && next.Id != node.Id)
                        {
                            node = next;
                            continue;
                        }
                    }
                }

                string? childId = node.DefaultChildId;
                if (string.IsNullOrEmpty(childId))
                {
                    var first = _asset.ChildrenOf(node.Id)
                        .FirstOrDefault(c => c.Kind is StateNodeKind.Leaf or StateNodeKind.Final
                            or StateNodeKind.Composite or StateNodeKind.Parallel);
                    if (first == null) return node;
                    childId = first.Id;
                }
                var child = _asset.FindNode(childId);
                if (child == null) return node;
                node = child;
            }
            return node;
        }

        private List<string> BuildChainTo(string leafId)
        {
            var stack = new List<string>();
            string? id = leafId;
            while (!string.IsNullOrEmpty(id))
            {
                stack.Add(id);
                var n = _asset.FindNode(id);
                id = n?.ParentId;
            }
            stack.Reverse();
            return stack;
        }

        private void ApplyChain(List<string> newChain)
        {
            int common = 0;
            while (common < _activeChain.Count && common < newChain.Count
                   && _activeChain[common] == newChain[common])
                common++;

            for (int i = _activeChain.Count - 1; i >= common; i--)
                ExitNode(_activeChain[i]);

            // Leaving a parallel must Exit region leaves (timers / NavAgent), not just drop them.
            if (_parallelChains.Count > 0)
            {
                foreach (var kv in _parallelChains.ToList())
                    ExitChain(kv.Value);
                _parallelChains.Clear();
            }

            _activeChain.Clear();
            _activeChain.AddRange(newChain);

            for (int i = common; i < newChain.Count; i++)
                EnterNode(newChain[i]);

            ActiveChainChanged?.Invoke();
        }

        private void ExitChain(List<string> chain)
        {
            for (int i = chain.Count - 1; i >= 0; i--)
                ExitNode(chain[i]);
        }

        private void ExitActiveChain()
        {
            for (int i = _activeChain.Count - 1; i >= 0; i--)
                ExitNode(_activeChain[i]);
        }

        private void RecordHistory(List<string> chain)
        {
            for (int i = 0; i < chain.Count - 1; i++)
            {
                var parent = _asset.FindNode(chain[i]);
                if (parent == null || !parent.IsComposite) continue;
                string childId = chain[i + 1];
                _historyShallow[parent.Id] = childId;
                _historyDeep[parent.Id] = chain.Skip(i + 1).ToList();
            }
        }

        private void ScheduleDelaysForActive()
        {
            _delayTimers.Clear();
            if (_activeChain.Count == 0) return;
            string leaf = _activeChain[^1];
            foreach (var t in _asset.Transitions)
            {
                if (t.Trigger != StateTransitionTrigger.AfterDelay) continue;
                if (!SourceMatches(t.FromId, leaf)) continue;
                if (t.DelaySeconds <= 0f) continue;
                _delayTimers.Add((leaf, t.DelaySeconds, t.Id));
            }
        }

        private void EnterNode(string nodeId)
        {
            var def = _asset.FindNode(nodeId);
            if (def == null || !def.IsRunnableLeaf) return;

            if (!_leafInstances.TryGetValue(nodeId, out var sub) || sub == null)
            {
                sub = GameSubStateRegistry.Create(def.TypeName);
                if (sub != null)
                {
                    sub.Bind(this, _owner, nodeId, def.Name);
                    _leafInstances[nodeId] = sub;
                }
                else if (!string.IsNullOrEmpty(def.TypeName))
                {
                    Console.WriteLine($"[StateMachine] Missing GameSubState type '{def.TypeName}' for '{def.Name}'");
                }
            }

            sub?.InternalEnter();

            // Final states complete immediately after enter
            if (def.Kind == StateNodeKind.Final)
                RequestComplete(nodeId);
        }

        private void ExitNode(string nodeId)
        {
            if (_leafInstances.TryGetValue(nodeId, out var sub) && sub != null)
                sub.InternalExit();
        }

        public bool IsNodeActive(string nodeId)
        {
            for (int i = 0; i < _activeChain.Count; i++)
                if (_activeChain[i] == nodeId) return true;
            foreach (var chain in _parallelChains.Values)
            {
                for (int i = 0; i < chain.Count; i++)
                    if (chain[i] == nodeId) return true;
            }
            return false;
        }

        public string? ActiveLeafName
        {
            get
            {
                if (_activeChain.Count == 0) return null;
                return _asset.FindNode(_activeChain[^1])?.Name;
            }
        }
    }
}
