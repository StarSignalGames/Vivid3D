using Virtual3D.Draw;
using Virtual3D.Input;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System;
using System.Collections.Generic;
using System.Linq;
using Virtual3D.Graphs;

namespace Virtual3D.UI
{
    public class IGraphEditor : UIControl
    {
        public EditorGraph? Graph { get; private set; }
        public Action<IEnumerable<EditorNode>>? OnSelectionChanged;
        public Action? OnRightClick;
        
        private Vector2 _viewOffset = Vector2.Zero;
        private float _zoom = 1.0f;

        // Layout Animation State
        private bool _isAnimatingLayout;
        private float _animationElapsed;
        private const float AnimationDuration = 0.4f; // 400ms
        private Dictionary<EditorNode, Vector2> _animStartPositions = new();
        private Dictionary<EditorNode, Vector2> _animEndPositions = new();
        private Vector2 _animStartViewOffset;
        private Vector2 _animEndViewOffset;
        private bool _skipFirstAnimationUpdate;
        
        private bool _isPanning;
        private Vector2 _lastMousePos;

        // Wire drag state
        private EditorPin? _dragPin;
        private INodeControl? _dragPinNode;

        // Selection state
        private HashSet<INodeControl> _selectedNodes = new HashSet<INodeControl>();
        public IEnumerable<INodeControl> SelectedNodes => _selectedNodes;
        private bool _isSelecting;
        private bool _prepareSelecting;
        private Vector2 _mouseDownPos;
        private Vector2 _selectionStart;
        private Vector2 _selectionEnd;

        public IGraphEditor()
        {
            Name = "GraphEditor";
            BackgroundColor = new Vector4(0.2f, 0.2f, 0.25f, 1.0f);
            Size = new Vector2(800, 600);
            ClipsContent = true;
            AcceptsChildren = true;
            CanFocus = true;
        }

        public override float GetContentHeight() => 5000;

        public override void ClearChildren()
        {
            base.ClearChildren();
            _selectedNodes.Clear();
            OnSelectionChanged?.Invoke(Enumerable.Empty<EditorNode>());
        }

        public void SetGraph(EditorGraph graph)
        {
            Graph = graph;
            ClearChildren();
            foreach (var node in graph.Nodes)
            {
                AddChild(new INodeControl(node));
            }
            UpdateChildPositions();
        }

        /// <summary>
        /// Sets the graph and triggers a smooth animated pan to the center of the elements.
        /// </summary>
        public void SetGraphAnimated(EditorGraph graph)
        {
            // Capture old state (likely empty or different graph)
            var oldPositions = new Dictionary<EditorNode, Vector2>();
            foreach(var child in Children.OfType<INodeControl>())
                oldPositions[child.Node] = child.Node.Position;

            SetGraph(graph);
            
            // Trigger animation
            BeginLayoutAnimation(oldPositions);
        }

        public void AddNodeToView(EditorNode node)
        {
            if (Graph != null && !Graph.Nodes.Contains(node))
            {
                Graph.AddNode(node);
            }
            var ctrl = new INodeControl(node);
            AddChild(ctrl);
            ctrl.Position = node.Position + _viewOffset;
        }

        public Vector2 ScreenToGraph(Vector2 screenPos)
        {
            // screenPos is relative to the editor's top-left
            return screenPos - _viewOffset;
        }

        /// <summary>Called by INodeControl when the user presses LMB on a pin.</summary>
        public void BeginWireDrag(EditorPin pin, INodeControl sourceNode)
        {
            _dragPin = pin;
            _dragPinNode = sourceNode;
            GameUI.MouseLockedControl = this;
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button == MouseButton.Right)
            {
                _isPanning = true;
                _lastMousePos = LocalMouseHit;
                _mouseDownPos = LocalMouseHit;
                GameUI.MouseLockedControl = this;
                Console.WriteLine($"[IGraphEditor] RMB Down at {LocalMouseHit}. Locking mouse.");
            }
            else if (button == MouseButton.Left)
            {
                // If we clicked the background, start marquee selection
                bool hitNode = Children.OfType<INodeControl>().Any(c => c.IsMouseOver());
                if (!hitNode)
                {
                    _prepareSelecting = true;
                    _mouseDownPos = LocalMouseHit;
                    
                    if (!GameInput.IsKeyDown(Keys.LeftShift) && !GameInput.IsKeyDown(Keys.RightShift))
                    {
                        ClearSelection();
                    }
                    GameUI.MouseLockedControl = this;
                }
            }
        }

        public override void OnMouseUp(MouseButton button)
        {
            base.OnMouseUp(button);

            if (button == MouseButton.Left)
            {
                if (_dragPin != null)
                {
                    EditorPin? target = FindPinAtMouse();
                    if (target != null && target != _dragPin && Graph != null)
                    {
                        var link = Graph.Connect(_dragPin, target);
                        if (link != null)
                        {
                            _dragPinNode?.RefreshInlineControls();
                            FindNodeControl(target.Owner)?.RefreshInlineControls();

                            // Try auto-complete helpers (Vector completion etc)
                            Vector2 graphPos = ScreenToGraph(LocalMouseHit);
                            var helpers = ContextHelperManager.GetConnectionHelpers(_dragPin, target, graphPos);
                            if (helpers.Count > 0)
                            {
                                ShowHelperPopup(LocalMouseHit, helpers);
                            }
                        }
                        else
                        {
                            // Try connection helpers (Type conversion)
                            Vector2 graphPos = ScreenToGraph(LocalMouseHit);
                            var helpers = ContextHelperManager.GetConnectionHelpers(_dragPin, target, graphPos);
                            if (helpers.Count > 0)
                            {
                                ShowHelperPopup(LocalMouseHit, helpers);
                            }
                        }
                    }
                    _dragPin = null;
                    _dragPinNode = null;
                }
                else if (_isSelecting || _prepareSelecting)
                {
                    if (_isSelecting) ApplySelectionRect();
                    _isSelecting = false;
                    _prepareSelecting = false;
                    _selectionStart = Vector2.Zero;
                    _selectionEnd = Vector2.Zero;
                }

                if (GameUI.MouseLockedControl == this) GameUI.MouseLockedControl = null;
            }

            if (button == MouseButton.Right)
            {
                _isPanning = false;
                float dist = Vector2.Distance(_mouseDownPos, LocalMouseHit);
                Console.WriteLine($"[IGraphEditor] RMB Up at {LocalMouseHit}. dist={dist}");
                if (dist < 10.0f) // Relaxed from 5.0f
                {
                    OnRightClick?.Invoke();
                }
                if (GameUI.MouseLockedControl == this) GameUI.MouseLockedControl = null;
            }
        }

        public override void OnMouseMove(Vector2 position)
        {
            base.OnMouseMove(position);
            if (_isPanning)
            {
                // Note: We use LocalMouseHit directly here because it handles 
                // transformations and offsets within the editor control.
                Vector2 delta = LocalMouseHit - _lastMousePos;
                _viewOffset += delta;
                _lastMousePos = LocalMouseHit;
                UpdateChildPositions();
            }
            else if (_isSelecting || _prepareSelecting)
            {
                if (_prepareSelecting)
                {
                    if (Vector2.Distance(_mouseDownPos, LocalMouseHit) > 5.0f)
                    {
                        _isSelecting = true;
                        _prepareSelecting = false;
                        _selectionStart = _mouseDownPos;
                        _selectionEnd = LocalMouseHit;
                    }
                }

                if (_isSelecting)
                {
                    _selectionEnd = LocalMouseHit;
                }
            }
        }


        public Vector2 GetViewOffset() => _viewOffset;
        public void RefreshLayout() => UpdateChildPositions();

        /// <summary>
        /// Begin an animated transition from current node positions to their new positions.
        /// Call this AFTER all node.Position values have been set to their final destinations.
        /// </summary>
        public void BeginLayoutAnimation(Dictionary<EditorNode, Vector2> oldPositions, bool autoCenter = true)
        {
            _animStartPositions.Clear();
            _animEndPositions.Clear();

            foreach (var child in Children.OfType<INodeControl>())
            {
                var node = child.Node;
                Vector2 endPos = node.Position;
                Vector2 startPos = oldPositions.ContainsKey(node) ? oldPositions[node] : endPos;
                
                _animStartPositions[node] = startPos;
                _animEndPositions[node] = endPos;

                // Start nodes at their old positions
                node.Position = startPos;
            }

            // Compute target view offset
            _animStartViewOffset = _viewOffset;
            _animEndViewOffset = autoCenter ? ComputeCenteredViewOffset() : _viewOffset;

            _animationElapsed = 0f;
            _isAnimatingLayout = true;
            _skipFirstAnimationUpdate = true; // Prevents snapping if layout calculation was slow
        }

        private Vector2 ComputeCenteredViewOffset()
        {
            if (Graph == null || Graph.Nodes.Count == 0) return _viewOffset;

            float minX = float.MaxValue, minY = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue;

            foreach (var node in Graph.Nodes)
            {
                Vector2 endPos = _animEndPositions.ContainsKey(node) ? _animEndPositions[node] : node.Position;
                Vector2 size = node.Size;
                
                // Fallback if size hasn't been calculated yet
                if (size.X <= 0 || size.Y <= 0) size = new Vector2(200, 150);

                if (endPos.X < minX) minX = endPos.X;
                if (endPos.Y < minY) minY = endPos.Y;
                if (endPos.X + size.X > maxX) maxX = endPos.X + size.X;
                if (endPos.Y + size.Y > maxY) maxY = endPos.Y + size.Y;
            }

            // Center of the bounding box in graph space
            float cx = (minX + maxX) / 2f;
            float cy = (minY + maxY) / 2f;

            // We want that center to map to the center of our editor viewport
            Vector2 viewSize = Size;
            if (viewSize.X <= 0 || viewSize.Y <= 0)
            {
                // Fallback to parent or window size if not layouted yet
                viewSize = Parent?.Size ?? new Vector2(1920, 1080);
            }

            return new Vector2(viewSize.X / 2f - cx, viewSize.Y / 2f - cy);
        }

        /// <summary>Ease-out cubic: fast start, gentle deceleration.</summary>
        private static float EaseOutCubic(float t)
        {
            t = Math.Clamp(t, 0f, 1f);
            float f = 1f - t;
            return 1f - f * f * f;
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);

            if (_isAnimatingLayout)
            {
                float dt = (float)args.Time;
                
                if (_skipFirstAnimationUpdate)
                {
                    dt = 0;
                    _skipFirstAnimationUpdate = false;
                }

                // Cap dt to prevent massive jumps during hitches
                dt = MathHelper.Min(dt, 0.1f);

                _animationElapsed += dt;
                float t = EaseOutCubic(_animationElapsed / AnimationDuration);

                // Lerp view offset
                _viewOffset = Vector2.Lerp(_animStartViewOffset, _animEndViewOffset, t);

                // Lerp each node position
                foreach (var child in Children.OfType<INodeControl>())
                {
                    var node = child.Node;
                    if (_animStartPositions.TryGetValue(node, out var startPos) &&
                        _animEndPositions.TryGetValue(node, out var endPos))
                    {
                        node.Position = Vector2.Lerp(startPos, endPos, t);
                    }
                }

                UpdateChildPositions();

                if (_animationElapsed >= AnimationDuration)
                {
                    // Snap to final positions
                    foreach (var child in Children.OfType<INodeControl>())
                    {
                        var node = child.Node;
                        if (_animEndPositions.TryGetValue(node, out var endPos))
                        {
                            node.Position = endPos;
                        }
                    }
                    _viewOffset = _animEndViewOffset;
                    UpdateChildPositions();

                    _isAnimatingLayout = false;
                    _animStartPositions.Clear();
                    _animEndPositions.Clear();
                }
            }
        }

        public void UpdateChildPositions()
        {
            foreach (var child in Children.OfType<INodeControl>())
            {
                child.Position = child.Node.Position + _viewOffset;
            }
        }

        public void ZoomToFitOrSelection()
        {
            if (Graph == null || Graph.Nodes.Count == 0) return;

            List<EditorNode> targets;
            if (_selectedNodes.Count > 0)
            {
                targets = _selectedNodes.Select(c => c.Node).ToList();
            }
            else
            {
                targets = Graph.Nodes.ToList();
            }

            float minX = float.MaxValue, minY = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue;

            foreach (var node in targets)
            {
                Vector2 endPos = node.Position;
                var nodeCtrl = FindNodeControl(node);
                Vector2 size = nodeCtrl != null ? nodeCtrl.Size : node.Size;
                if (size.X <= 0 || size.Y <= 0) size = new Vector2(200, 150);

                if (endPos.X < minX) minX = endPos.X;
                if (endPos.Y < minY) minY = endPos.Y;
                if (endPos.X + size.X > maxX) maxX = endPos.X + size.X;
                if (endPos.Y + size.Y > maxY) maxY = endPos.Y + size.Y;
            }

            float cx = (minX + maxX) / 2f;
            float cy = (minY + maxY) / 2f;

            Vector2 viewSize = Size;
            if (viewSize.X <= 0 || viewSize.Y <= 0)
            {
                viewSize = Parent?.Size ?? new Vector2(1920, 1080);
            }

            Vector2 targetViewOffset = new Vector2(viewSize.X / 2f - cx, viewSize.Y / 2f - cy);

            _animStartPositions.Clear();
            _animEndPositions.Clear();
            foreach (var child in Children.OfType<INodeControl>())
            {
                var node = child.Node;
                _animStartPositions[node] = node.Position;
                _animEndPositions[node] = node.Position;
            }

            _animStartViewOffset = _viewOffset;
            _animEndViewOffset = targetViewOffset;

            _animationElapsed = 0f;
            _isAnimatingLayout = true;
            _skipFirstAnimationUpdate = true;
        }

        private EditorPin? FindPinAtMouse()
        {
            // Check every node's pins using their HitTestPin in local space
            foreach (var nodeCtrl in Children.OfType<INodeControl>())
            {
                // Convert our LocalMouseHit into the node's local space
                Vector2 localToNode = LocalMouseHit - nodeCtrl.Position;
                EditorPin? hit = nodeCtrl.HitTestPin(localToNode);
                if (hit != null) return hit;
            }
            return null;
        }

        private EditorLink? FindLinkAtMouse(Vector2 mousePos)
        {
            if (Graph == null) return null;
            foreach (var link in Graph.Links)
            {
                Vector2 p1 = GetPinPos(link.Start);
                Vector2 p2 = GetPinPos(link.End);
                
                // Sample the same bezier logic used in OnRender
                float dx = Math.Abs(p2.X - p1.X) * 0.5f + 30f;
                Vector2 cp1 = p1 + new Vector2(dx, 0);
                Vector2 cp2 = p2 - new Vector2(dx, 0);

                const int samples = 12; // Fewer samples for hit-test is fine
                for (int i = 0; i <= samples; i++)
                {
                    float t = i / (float)samples;
                    float it = 1f - t;
                    Vector2 p = it * it * it * p1
                              + 3 * it * it * t * cp1
                              + 3 * it * t  * t * cp2
                              + t  * t  * t * p2;
                    
                    if (Vector2.Distance(mousePos, p) < 10.0f) // 10px hit radius
                    {
                        return link;
                    }
                }
            }
            return null;
        }

        public override bool ProcessInput(bool inputConsumed = false)
        {
            bool consumed = base.ProcessInput(inputConsumed);
            
            // Handle Keyboard Deletion, Panning Zoom-to-fit, and Shift+A menu opening
            bool editorOrChildFocused = IsFocused || Children.OfType<INodeControl>().Any(c => c.IsFocused);

            if (!inputConsumed && editorOrChildFocused)
            {
                if (GameInput.IsKeyPressed(Keys.F))
                {
                    ZoomToFitOrSelection();
                    return true;
                }

                if (GameInput.IsKeyPressed(Keys.A) && (GameInput.IsKeyDown(Keys.LeftShift) || GameInput.IsKeyDown(Keys.RightShift)))
                {
                    OnRightClick?.Invoke();
                    return true;
                }

                if (GameInput.IsKeyPressed(Keys.Delete) || GameInput.IsKeyPressed(Keys.Backspace))
                {
                    // 1. Delete Multi-Selection first
                    if (_selectedNodes.Count > 0)
                    {
                        var targets = _selectedNodes.ToList();
                        foreach (var nodeCtrl in targets)
                        {
                            DeleteNode(nodeCtrl);
                        }
                        OnSelectionChanged?.Invoke(Enumerable.Empty<EditorNode>());
                        return true;
                    }

                    // 2. Fallback to hovered pin or link if no multi-select
                    EditorPin? pin = FindPinAtMouse();
                    if (pin != null && Graph != null)
                    {
                        var linksToRemove = pin.Links.ToList();
                        var affectedNodes = linksToRemove.Select(l => l.End.Owner == pin.Owner ? l.Start.Owner : l.End.Owner).Distinct().ToList();
                        
                        foreach (var l in linksToRemove) Graph.Disconnect(l);
                        
                        // Refresh this node
                        FindNodeControl(pin.Owner)?.RefreshInlineControls();
                        // Refresh neighbors
                        foreach(var neighbor in affectedNodes) FindNodeControl(neighbor)?.RefreshInlineControls();

                        return true;
                    }

                    EditorLink? link = FindLinkAtMouse(LocalMouseHit);
                    if (link != null && Graph != null)
                    {
                        var n1 = link.Start.Owner;
                        var n2 = link.End.Owner;
                        Graph.Disconnect(link);
                        FindNodeControl(n1)?.RefreshInlineControls();
                        FindNodeControl(n2)?.RefreshInlineControls();
                        return true;
                    }
                }
            }

            return consumed;
        }

        public void ClearSelection()
        {
            if (_selectedNodes.Count == 0) return;
            foreach (var node in _selectedNodes) node.IsSelected = false;
            _selectedNodes.Clear();
            OnSelectionChanged?.Invoke(Enumerable.Empty<EditorNode>());
        }

        public void SelectNode(INodeControl node, bool multi)
        {
            if (!multi) 
            {
                foreach (var n in _selectedNodes) n.IsSelected = false;
                _selectedNodes.Clear();
            }
            _selectedNodes.Add(node);
            node.IsSelected = true;
            OnSelectionChanged?.Invoke(_selectedNodes.Select(c => c.Node));
        }

        public void DeleteNode(INodeControl nodeCtrl)
        {
            if (Graph == null) return;
            
            // Disconnect all pins
            foreach (var pin in nodeCtrl.Node.Inputs.Concat(nodeCtrl.Node.Outputs))
            {
                var links = pin.Links.ToList();
                foreach (var l in links) Graph.Disconnect(l);
            }
            
            Graph.RemoveNode(nodeCtrl.Node);
            RemoveChild(nodeCtrl);
            _selectedNodes.Remove(nodeCtrl);
        }

        public void DeleteSelectedNodes()
        {
            if (_selectedNodes.Count == 0) return;
            var targets = _selectedNodes.ToList();
            foreach (var nodeCtrl in targets)
                DeleteNode(nodeCtrl);
            OnSelectionChanged?.Invoke(Enumerable.Empty<EditorNode>());
        }

        private void ApplySelectionRect()
        {
            Vector2 min = new Vector2(MathHelper.Min(_selectionStart.X, _selectionEnd.X), MathHelper.Min(_selectionStart.Y, _selectionEnd.Y));
            Vector2 max = new Vector2(MathHelper.Max(_selectionStart.X, _selectionEnd.X), MathHelper.Max(_selectionStart.Y, _selectionEnd.Y));

            foreach (var nodeCtrl in Children.OfType<INodeControl>())
            {
                // Check intersection
                bool intersects = !(nodeCtrl.Position.X > max.X || nodeCtrl.Position.X + nodeCtrl.Size.X < min.X ||
                                    nodeCtrl.Position.Y > max.Y || nodeCtrl.Position.Y + nodeCtrl.Size.Y < min.Y);
                
                if (intersects)
                {
                    SelectNode(nodeCtrl, true);
                }
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            base.OnRender(renderer, font);

            if (Graph == null) return;

            // Draw committed links
            foreach (var link in Graph.Links)
            {
                Vector2 start = GetPinPos(link.Start);
                Vector2 end   = GetPinPos(link.End);
                Vector4 col = GetPinColor(link.Start.Type);
                DrawBezierLink(renderer, start, end, col, 2.0f, link.Start.Type);
            }

            // Draw in-progress wire
            if (_dragPin != null && _dragPinNode != null)
            {
                Vector2 pinWorld = _dragPinNode.GetPinWorldCenter(_dragPin);
                Vector2 cursor   = LocalMouseHit;
                Vector4 wireCol  = GetPinColor(_dragPin.Type);

                // Highlight valid drop targets
                EditorPin? hover = FindPinAtMouse();
                bool canConnect = hover != null
                    && hover != _dragPin
                    && hover.Direction != _dragPin.Direction
                    && hover.Type == _dragPin.Type
                    && hover.Owner != _dragPin.Owner;

                if (canConnect && hover != null)
                {
                    // Snap to target pin and brighten wire
                    cursor  = GetPinPos(hover);
                    wireCol = new Vector4(MathHelper.Min(wireCol.X + 0.3f, 1f),
                                         MathHelper.Min(wireCol.Y + 0.3f, 1f),
                                         MathHelper.Min(wireCol.Z + 0.3f, 1f), 1f);

                    // Draw highlight ring on target pin
                    DrawPinHighlight(renderer, cursor, wireCol);
                }

                DrawBezierLink(renderer, pinWorld, cursor, wireCol, 2.5f, _dragPin.Type);
            }

            // Draw Marquee selection
            if (_isSelecting)
            {
                Vector2 min = new Vector2(MathHelper.Min(_selectionStart.X, _selectionEnd.X), MathHelper.Min(_selectionStart.Y, _selectionEnd.Y));
                Vector2 max = new Vector2(MathHelper.Max(_selectionStart.X, _selectionEnd.X), MathHelper.Max(_selectionStart.Y, _selectionEnd.Y));
                renderer.DrawRect(min, max - min, new Vector4(0.4f, 0.6f, 1.0f, 0.15f), null);
                renderer.DrawRectOutline(min, max - min, new Vector4(0.4f, 0.6f, 1.0f, 0.5f), 1.0f);
            }
        }

        // ─── Helpers ──────────────────────────────────────────────────────────

        private void DrawBezierLink(Draw2D renderer, Vector2 start, Vector2 end, Vector4 color, float thickness, PinType type = PinType.Float)
        {
            // Simple 4-point bezier approximated by line segments
            float dx = Math.Abs(end.X - start.X) * 0.5f + 30f;
            Vector2 cp1 = start + new Vector2(dx, 0);
            Vector2 cp2 = end   - new Vector2(dx, 0);

            const int segments = 24;
            Vector2 prev = start;
            Vector2 dir = Vector2.Zero;

            for (int i = 1; i <= segments; i++)
            {
                float t = i / (float)segments;
                float it = 1f - t;
                Vector2 p = it * it * it * start
                          + 3 * it * it * t * cp1
                          + 3 * it * t  * t * cp2
                          + t  * t  * t * end;
                
                renderer.DrawLine(prev, p, color, thickness);
                if (i == segments) 
                {
                    dir = (p - prev).Normalized();
                }
                prev = p;
            }

            // Draw arrowhead for Flow connections
            if (type == PinType.Flow)
            {
                float arrowSize = 8.0f;
                // Offset the arrow head back from the pin center so it's not obscured by the pin rect
                Vector2 arrowTip = end - dir * 9.0f;
                
                // Create two lines forming a V pointing towards 'end'
                Vector2 perp = new Vector2(-dir.Y, dir.X);
                Vector2 p1 = arrowTip - dir * arrowSize + perp * (arrowSize * 0.6f);
                Vector2 p2 = arrowTip - dir * arrowSize - perp * (arrowSize * 0.6f);
                
                renderer.DrawLine(arrowTip, p1, color, thickness + 0.5f);
                renderer.DrawLine(arrowTip, p2, color, thickness + 0.5f);
            }
        }

        private void DrawPinHighlight(Draw2D renderer, Vector2 center, Vector4 color)
        {
            renderer.DrawCircle(center, 9f, new Vector4(color.X, color.Y, color.Z, 0.35f), 32);
        }

        private Vector2 GetPinPos(EditorPin pin)
        {
            var nodeCtrl = Children.OfType<INodeControl>().FirstOrDefault(c => c.Node == pin.Owner);
            if (nodeCtrl == null) return Vector2.Zero;
            return nodeCtrl.GetPinWorldCenter(pin);
        }

        private Vector4 GetPinColor(PinType type) => type switch
        {
            PinType.Flow        => new Vector4(1, 1, 1, 1),
            PinType.Bool        => new Vector4(0.8f, 0.0f, 0.0f, 1),    // Maroon/Red
            PinType.Int         => new Vector4(0.1f, 0.8f, 0.8f, 1),    // Cyan
            PinType.Float       => new Vector4(0.6f, 1.0f, 0.3f, 1),    // Lime Green
            PinType.Vec2        => new Vector4(1, 0.8f, 0.1f, 1),       // Gold
            PinType.Vec3        => new Vector4(1, 0.8f, 0.1f, 1),       // Gold
            PinType.Vec4        => new Vector4(1, 0.8f, 0.1f, 1),       // Gold
            PinType.String      => new Vector4(1, 0.2f, 0.8f, 1),       // Magenta
            PinType.Tex2D       => new Vector4(0.8f, 0.2f, 1.0f, 1),    // Purple
            PinType.Sampler2D   => new Vector4(0.8f, 0.2f, 1.0f, 1),    // Purple
            PinType.SamplerCube => new Vector4(0.8f, 0.2f, 1.0f, 1),    // Purple
            PinType.Mat3        => new Vector4(0.3f, 0.3f, 0.8f, 1),    // Blue
            PinType.Mat4        => new Vector4(0.3f, 0.3f, 0.8f, 1),    // Blue
            PinType.GraphNode   => new Vector4(0.0f, 0.4f, 0.9f, 1),    // Deep Blue
            PinType.GameGraph   => new Vector4(0.0f, 0.4f, 0.9f, 1),    // Deep Blue
            PinType.LogicGraph  => new Vector4(0.0f, 0.4f, 0.9f, 1),    // Deep Blue
            PinType.KeyboardKey => new Vector4(1.0f, 0.5f, 0.0f, 1),    // Orange
            PinType.MouseButton => new Vector4(1.0f, 0.5f, 0.0f, 1),    // Orange
            PinType.Wildcard    => new Vector4(0.6f, 0.6f, 0.6f, 1),    // Gray
            _                   => Vector4.One
        };

        public void ShowHelperPopup(Vector2 pos, List<HelperSuggestion> helpers)
        {
            if (OwnerUI == null) return;

            var menu = new IVerticalMenu();
            menu.BackgroundColor = new Vector4(0.15f, 0.15f, 0.25f, 1.0f); // Slight blue tint for suggestions
            
            foreach (var h in helpers)
            {
                var item = new IMenuItem(h.Title, () => {
                    if (Graph != null) h.Action(Graph, AddNodeToView);
                });
                menu.AddItem(item);
            }

            OwnerUI.AddOverlay(menu);
            menu.Open(pos + GetAbsolutePosition());
        }

        private INodeControl? FindNodeControl(EditorNode node)
        {
            return Children.OfType<INodeControl>().FirstOrDefault(c => c.Node == node);
        }
    }
}
