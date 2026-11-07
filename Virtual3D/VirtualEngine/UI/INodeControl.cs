using Virtual3D.Draw;
using Virtual3D.Input;
using Virtual3D.Graphs;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System.Collections.Generic;
using System;
using System.Linq;

namespace Virtual3D.UI
{
    public class INodeControl : UIControl
    {
        public EditorNode Node { get; }
        public bool IsSelected { get; set; }
        private bool _isDraggingNode;
        private Vector2 _dragOffset;

        /// <summary>
        /// Subscribe to this to be notified whenever the user focuses a node.
        /// Fired with the <see cref="EditorNode"/> that was clicked.
        /// </summary>
        public static Action<EditorNode>? OnNodeFocused;

        /// <summary>Fired when the user double-clicks a node (e.g. drill into a composite state).</summary>
        public static Action<EditorNode>? OnNodeDoubleClicked;

        public const float HeaderHeight = 24;
        public const float PinHeight = 20;
        public const float PinRadius = 5;
        public const float Padding = 10;

        public float GetBaseWidth()
        {
            float maxInputW = 0;
            float maxOutputW = 0;
            float scale = 0.7f;
            float charW = 7.5f;

            var fontToUse = GameUI.CurrentTheme?.Font ?? GameUI.CurrentFont;

            foreach (var pin in Node.Inputs)
            {
                if (IsHeaderPin(pin)) continue;
                string label = $"{pin.Name} ({pin.Type})";
                if (pin.Links.Count == 0 && !string.IsNullOrEmpty(pin.VisualDefaultValue))
                {
                    label += $" ({pin.VisualDefaultValue})";
                }
                float w = (fontToUse != null) ? fontToUse.MeasureString(label, scale).X : label.Length * charW;
                maxInputW = MathHelper.Max(maxInputW, w);
            }
            foreach (var pin in Node.Outputs)
            {
                if (IsHeaderPin(pin)) continue;
                string label = $"{pin.Name} ({pin.Type})";
                float w = (fontToUse != null) ? fontToUse.MeasureString(label, scale).X : label.Length * charW;
                maxOutputW = MathHelper.Max(maxOutputW, w);
            }

            string displayTitle = FormatTitle(Node.Name);
            float headerW = (fontToUse != null) ? fontToUse.MeasureString(displayTitle, 0.9f).X : displayTitle.Length * 10.0f;

            float width = MathHelper.Max(headerW + Padding * 6, maxInputW + maxOutputW + Padding * 4 + PinRadius * 4);
            return MathHelper.Max(width, 140);
        }

        public void RefreshInlineControls()
        {
            // Clear existing controls
            ClearChildren();

            float baseWidth = GetBaseWidth();

            // Re-create from node logic
            var inlineControls = Node.CreateInlineControls(baseWidth);
            foreach (var ctrl in inlineControls)
            {
                AddChild(ctrl);
            }

            RecalculateSize(null);
            RepositionInlineControls();
        }

        public INodeControl(EditorNode node)
        {
            Node = node;
            Name = node.Name;
            CanBeEdited = true;
            CanFocus = true;
            Tooltip = node.Description;
            Position = node.Position;

            float baseWidth = GetBaseWidth();

            // Add inline controls provided by the node
            var inlineControls = node.CreateInlineControls(baseWidth);
            foreach (var ctrl in inlineControls)
            {
                AddChild(ctrl);
            }

            RecalculateSize(null);
            RepositionInlineControls();
            Node.OnPinsChanged += HandlePinsChanged;
        }

        private void HandlePinsChanged()
        {
            RecalculateSize(null);
            RepositionInlineControls();
        }

        private bool IsHeaderPin(EditorPin pin)
        {
            if (pin.Type != PinType.Flow) return false;
            // Explicit Top/Bottom/Left/Right flow anchors are always "header" style (no body row).
            if (pin.Side != EditorPinSide.Auto) return true;
            if (pin.IsInput) return Node.Inputs.FirstOrDefault(p => p.Type == PinType.Flow) == pin;
            return Node.Outputs.FirstOrDefault(p => p.Type == PinType.Flow) == pin;
        }

        /// <summary>Local-space center of a flow/header pin (accounts for Top/Bottom state pins).</summary>
        private Vector2 GetHeaderPinLocalCenter(EditorPin pin)
        {
            // State-graph Top/Bottom ports sit just outside the card (match StateGraphVisualStyle).
            if (Node is Virtual3D.Graphs.StateMachineEditorNode
                && pin.ResolvedSide is EditorPinSide.Top or EditorPinSide.Bottom)
                return StateGraphVisualStyle.PortLocal(this, pin);

            float pinXOffset = 6.0f;
            return pin.ResolvedSide switch
            {
                EditorPinSide.Top => new Vector2(Size.X * 0.5f, 5f),
                EditorPinSide.Bottom => new Vector2(Size.X * 0.5f, Size.Y - 5f),
                EditorPinSide.Left => new Vector2(PinRadius + pinXOffset, HeaderHeight * 0.5f),
                EditorPinSide.Right => new Vector2(Size.X - PinRadius - pinXOffset, HeaderHeight * 0.5f),
                _ => pin.IsInput
                    ? new Vector2(PinRadius + pinXOffset, HeaderHeight * 0.5f)
                    : new Vector2(Size.X - PinRadius - pinXOffset, HeaderHeight * 0.5f)
            };
        }

        public void RecalculateSize(Font? font)
        {
            var fontToUse = font ?? GameUI.CurrentTheme?.Font ?? GameUI.CurrentFont;

            // State cards: VisualStyle owns width/height from title+caption (wrap/ellipsis).
            // The pin-label heuristic would crush them and let captions spill.
            if (Node is Virtual3D.Graphs.StateMachineEditorNode sn)
            {
                StateGraphVisualStyle.FitNodeSize(sn, fontToUse ?? GameUI.CurrentFont);
                Size = sn.Size;
                return;
            }

            float maxInputW = 0;
            float maxOutputW = 0;
            float scale = 0.7f;
            float charW = 7.5f; // Heuristic if font is null


            foreach (var pin in Node.Inputs)
            {
                if (IsHeaderPin(pin)) continue;
                string label = $"{pin.Name} ({pin.Type})";
                if (pin.Links.Count == 0 && !string.IsNullOrEmpty(pin.VisualDefaultValue))
                {
                    label += $" ({pin.VisualDefaultValue})";
                }
                float w = (fontToUse != null) ? fontToUse.MeasureString(label, scale).X : label.Length * charW;
                maxInputW = MathHelper.Max(maxInputW, w);
            }
            foreach (var pin in Node.Outputs)
            {
                if (IsHeaderPin(pin)) continue;
                string label = $"{pin.Name} ({pin.Type})";
                float w = (fontToUse != null) ? fontToUse.MeasureString(label, scale).X : label.Length * charW;
                maxOutputW = MathHelper.Max(maxOutputW, w);
            }

            // Estimate header width
            string displayTitle = FormatTitle(Node.Name);
            float headerW = (fontToUse != null) ? fontToUse.MeasureString(displayTitle, 0.9f).X : displayTitle.Length * 10.0f;

            // Calculate pins height excluding titlebar pins
            int inputCount = 0;
            foreach (var pin in Node.Inputs) if (!IsHeaderPin(pin)) inputCount++;
            int outputCount = 0;
            foreach (var pin in Node.Outputs) if (!IsHeaderPin(pin)) outputCount++;

            float width = MathHelper.Max(headerW + Padding * 6, maxInputW + maxOutputW + Padding * 4 + PinRadius * 4);
            float pinsHeight = MathHelper.Max(inputCount, outputCount) * PinHeight;

            if (Node.SideBySideLayout)
            {
                float maxInlineW = 0;
                float maxInlineH = 0;
                foreach (var child in Children)
                {
                    maxInlineW = MathHelper.Max(maxInlineW, child.Size.X);
                    maxInlineH = MathHelper.Max(maxInlineH, child.Size.Y);
                }

                const float previewGap = 12;
                width = MathHelper.Max(width, Padding + maxInlineW + previewGap + maxOutputW + PinRadius * 2 + 6 + Padding);
                float bodyHeight = MathHelper.Max(pinsHeight, maxInlineH);
                Size = new Vector2((float)Math.Ceiling(width), (float)Math.Ceiling(HeaderHeight + Padding + bodyHeight + Padding));
            }
            else
            {
                width = MathHelper.Max(width, 140); // Minimum width

                // Adjust width dynamically based on children (inline controls)
                foreach (var child in Children)
                {
                    // Try to match to an input pin by name
                    var pin = Node.Inputs.FirstOrDefault(p => p.Name == child.Name && !IsHeaderPin(p));
                    if (pin != null)
                    {
                        // Pin-matching inline control: must fit between input and output labels
                        width = MathHelper.Max(width, maxInputW + maxOutputW + child.Size.X + 66);
                    }
                    else
                    {
                        // Stacking layout: must fit within container width with padding
                        width = MathHelper.Max(width, child.Size.X + Padding * 2);
                    }
                }

                float height = HeaderHeight + Padding + pinsHeight + Padding + 5;
                height += Node.GetBodyContentHeight(); // Inline controls space
                // Top/Bottom flow pins need edge clearance (state graphs)
                if (Node.Inputs.Concat(Node.Outputs).Any(p =>
                        p.ResolvedSide is EditorPinSide.Top or EditorPinSide.Bottom))
                    height += 10f;
                Size = new Vector2((float)Math.Ceiling(width), (float)Math.Ceiling(height));
            }

            // Sync with data model for smart layout
            Node.Size = Size;
        }

        /// <summary>
        /// When the inline preview is taller than the output pin column, shift pins down so they stay
        /// vertically aligned with the preview instead of hugging the top of the body (which clips into the header).
        /// </summary>
        private float GetSideBySideOutputPinYOffset()
        {
            if (!Node.SideBySideLayout) return 0f;

            int outputCount = 0;
            foreach (var pin in Node.Outputs)
            {
                if (!IsHeaderPin(pin)) outputCount++;
            }

            float outputPinsHeight = outputCount * PinHeight;
            float maxInlineH = 0f;
            foreach (var child in Children)
            {
                maxInlineH = Math.Max(maxInlineH, child.Size.Y);
            }

            float bodyContentHeight = Math.Max(outputPinsHeight, maxInlineH);
            return (bodyContentHeight - outputPinsHeight) * 0.5f;
        }

        private void RepositionInlineControls()
        {
            float inlinePad = 10;
            float bodyYStart = HeaderHeight + Padding;
            float pinXOffset = 6.0f;
            var font = GameUI.CurrentTheme?.Font ?? GameUI.CurrentFont;

            // 1. Calculate max label widths for layout columns
            float maxInputLabelWidth = 0;
            float maxOutputLabelWidth = 0;

            foreach (var pin in Node.Inputs)
            {
                if (IsHeaderPin(pin)) continue;
                string labelPrefix = $"{pin.Name} ({pin.Type})";
                float w = font?.MeasureString(labelPrefix, 0.7f).X ?? (labelPrefix.Length * 7.5f);
                maxInputLabelWidth = Math.Max(maxInputLabelWidth, w);
            }
            foreach (var pin in Node.Outputs)
            {
                if (IsHeaderPin(pin)) continue;
                string labelPrefix = $"{pin.Name} ({pin.Type})";
                float w = font?.MeasureString(labelPrefix, 0.7f).X ?? (labelPrefix.Length * 7.5f);
                maxOutputLabelWidth = Math.Max(maxOutputLabelWidth, w);
            }

            int outputCount = 0;
            foreach (var pin in Node.Outputs)
            {
                if (!IsHeaderPin(pin)) outputCount++;
            }

            if (Node.SideBySideLayout)
            {
                float pinOffset = GetSideBySideOutputPinYOffset();
                float outputPinsHeight = outputCount * PinHeight;
                float maxInlineH = 0f;
                foreach (var child in Children)
                {
                    maxInlineH = Math.Max(maxInlineH, child.Size.Y);
                }

                float bodyContentHeight = Math.Max(outputPinsHeight, maxInlineH);

                foreach (var child in Children)
                {
                    child.Position = new Vector2(
                        inlinePad,
                        bodyYStart + (bodyContentHeight - child.Size.Y) * 0.5f);
                }
                return;
            }

            // 2. Position controls (stacked / pin-matched layout)
            float currentBottomY = bodyYStart + MathHelper.Max(Node.Inputs.Count, Node.Outputs.Count) * PinHeight + 10;

            foreach (var child in Children)
            {
                var pin = Node.Inputs.FirstOrDefault(p => p.Name == child.Name && !IsHeaderPin(p));
                if (pin != null)
                {
                    int idx = 0;
                    foreach (var p in Node.Inputs) { if (p == pin) break; if (!IsHeaderPin(p)) idx++; }

                    float pinY = bodyYStart + idx * PinHeight + (PinHeight - child.Size.Y) * 0.5f;

                    float leftBound = (PinRadius + pinXOffset) + PinRadius + 7 + maxInputLabelWidth + 10;
                    float rightBound = Size.X - ((PinRadius + pinXOffset) + PinRadius + 7 + maxOutputLabelWidth + 10);

                    child.Position = new Vector2(leftBound, pinY);
                    child.Size = new Vector2(MathHelper.Max(40, rightBound - leftBound), child.Size.Y);
                }
                else
                {
                    child.Position = new Vector2(inlinePad, currentBottomY);
                    child.Size = new Vector2(Size.X - inlinePad * 2, child.Size.Y);
                    currentBottomY += child.Size.Y + 5;
                }
            }
        }

        /// <summary>Returns the pin under local point 'p', or null.</summary>
        public EditorPin? HitTestPin(Vector2 p)
        {
            float pinXOffset = 6.0f;
            float hitR = PinRadius + 6; // Larger hit area

            // Check Header Pins (Left/Right data-flow or Top/Bottom state-flow)
            foreach (var pin in Node.Inputs.Concat(Node.Outputs))
            {
                if (!IsHeaderPin(pin)) continue;
                if (Vector2.Distance(p, GetHeaderPinLocalCenter(pin)) <= hitR) return pin;
            }

            // Check Body Pins
            float y = HeaderHeight + Padding;
            foreach (var pin in Node.Inputs)
            {
                if (IsHeaderPin(pin)) continue;
                float pinCX = PinRadius + pinXOffset;
                float pinCY = y + PinHeight * 0.5f;
                if (Vector2.Distance(p, new Vector2(pinCX, pinCY)) <= hitR) return pin;
                y += PinHeight;
            }

            float outputY = HeaderHeight + Padding + GetSideBySideOutputPinYOffset();
            foreach (var pin in Node.Outputs)
            {
                if (IsHeaderPin(pin)) continue;
                float pinCX = Size.X - PinRadius - pinXOffset;
                float pinCY = outputY + PinHeight * 0.5f;
                if (Vector2.Distance(p, new Vector2(pinCX, pinCY)) <= hitR) return pin;
                outputY += PinHeight;
            }

            return null;
        }

        /// <summary>Returns the world-space center of the given pin.</summary>
        public Vector2 GetPinWorldCenter(EditorPin pin)
        {
            float pinXOffset = 6.0f;
            if (IsHeaderPin(pin))
                return Position + GetHeaderPinLocalCenter(pin);

            float y = HeaderHeight + Padding;
            if (pin.IsInput)
            {
                int idx = 0;
                foreach (var p in Node.Inputs)
                {
                    if (p == pin) break;
                    if (!IsHeaderPin(p)) idx++;
                }
                y += idx * PinHeight + PinHeight * 0.5f;
                return Position + new Vector2(PinRadius + pinXOffset, y);
            }
            else
            {
                int idx = 0;
                foreach (var p in Node.Outputs)
                {
                    if (p == pin) break;
                    if (!IsHeaderPin(p)) idx++;
                }
                float outputY = HeaderHeight + Padding + GetSideBySideOutputPinYOffset();
                y = outputY + idx * PinHeight + PinHeight * 0.5f;
                return Position + new Vector2(Size.X - PinRadius - pinXOffset, y);
            }
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button == MouseButton.Left)
            {
                // 1. Pin click takes priority over everything
                EditorPin? hitPin = HitTestPin(LocalMouseHit);
                if (hitPin != null && Parent is IGraphEditor gEditor)
                {
                    gEditor.BeginWireDrag(hitPin, this);
                    return;
                }

                // 2. Bring to front + fire focus callback
                var p = Parent;
                if (p != null)
                {
                    p.RemoveChild(this);
                    p.AddChild(this);
                    Focus();
                }

                if (Parent is IGraphEditor editor)
                {
                    bool shift = GameInput.IsKeyDown(Keys.LeftShift) || GameInput.IsKeyDown(Keys.RightShift);
                    editor.SelectNode(this, shift);
                }

                OnNodeFocused?.Invoke(Node);

                // 3. Header drag
                if (LocalMouseHit.Y <= HeaderHeight)
                {
                    _isDraggingNode = true;
                    _dragOffset = LocalMouseHit;
                    GameUI.MouseLockedControl = this;
                }
            }
        }

        public override void OnMouseUp(MouseButton button)
        {
            base.OnMouseUp(button);
            if (button == MouseButton.Left)
            {
                _isDraggingNode = false;
                if (GameUI.MouseLockedControl == this) GameUI.MouseLockedControl = null;
            }
        }

        public override void OnDoubleClick(MouseButton button)
        {
            base.OnDoubleClick(button);
            if (button == MouseButton.Left)
                OnNodeDoubleClicked?.Invoke(Node);
        }

        public override void OnMouseMove(Vector2 position)
        {
            base.OnMouseMove(position);
            if (_isDraggingNode && Parent != null)
            {
                // Use PARENT local mouse hit for stable dragging
                Vector2 parentMouse = Parent.LocalMouseHit;
                Vector2 newPos = parentMouse - _dragOffset;
                Console.WriteLine($"[NodeControl] Dragging. Node: {Node.Name}, ParentMouse: {parentMouse}, NewPos: {newPos}");
                
                // Update the underlying node position
                if (Parent is IGraphEditor editor)
                {
                    Node.Position = newPos - editor.GetViewOffset();
                    editor.RefreshLayout(); 
                }
                else
                {
                    Position = newPos;
                }
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            if (Parent is IGraphEditor ge && ge.VisualStyle.TryDrawNode(this, renderer, font))
            {
                // Domain style owns the full card (including captions). Only draw real inline editors.
                if (Children.Count > 0)
                    base.OnRender(renderer, font);
                return;
            }

            float radius = 8.0f;
            Vector4 bodyColTop = new Vector4(0.14f, 0.14f, 0.16f, 0.95f);
            Vector4 bodyColBottom = new Vector4(0.08f, 0.08f, 0.10f, 0.95f);
            Vector4 bordCol = new Vector4(0.4f, 0.4f, 0.45f, 1.0f);
            Vector4 headCol = Node.GetTitleColor();

            Vector4 headColTop = headCol;
            Vector4 headColBottom = headCol * 0.7f; headColBottom.W = 1.0f;

            // 1. Background Body (Full node size)
            renderer.DrawRoundedRectGradientVertical(Vector2.Zero, Size, bodyColTop, bodyColBottom, radius, BlendMode.Alpha);
            
            // 2. Header (Rounded Top)
            renderer.DrawRoundedRectGradientVertical(Vector2.Zero, new Vector2(Size.X, HeaderHeight), headColTop, headColBottom, radius, BlendMode.Alpha);
            // Overlap the bottom rounding of the header to make it flat where it meets the body
            renderer.DrawRectGradientVertical(new Vector2(0, radius), new Vector2(Size.X, HeaderHeight - radius + 1), 
                Vector4.Lerp(headColTop, headColBottom, radius / HeaderHeight), headColBottom, null);
            
            // Subtle Separator line
            renderer.DrawLine(new Vector2(0, HeaderHeight), new Vector2(Size.X, HeaderHeight), new Vector4(1, 1, 1, 0.08f));
            
            float scale = 0.9f;
            Font drawFont = font ?? GameUI.CurrentFont;
            float textY = (HeaderHeight - drawFont.Height * scale) * 0.5f + drawFont.Ascent * scale;
            
            // Offset title text if there's a Left-side flow In pin (not Top/Bottom state pins)
            float titleX = Padding;
            if (Node.Inputs.Any(p => IsHeaderPin(p) && p.ResolvedSide is EditorPinSide.Left or EditorPinSide.Auto))
                titleX += PinRadius * 2 + 10;
            
            drawFont.DrawString(renderer, FormatTitle(Node.Name), new Vector2(titleX, textY), scale, Vector4.One);

            // Pins
            RenderPins(renderer, drawFont);

            // Final Border Outline (covers everything) - Inset slightly by 0.5px to avoid viewport edge clipping
            renderer.DrawRoundedRectOutline(new Vector2(0.5f, 0.5f), Size - new Vector2(1f, 1f), bordCol, radius, 1.0f);

            // Selection Border (if focused or multi-selected) - Now matched to the rounded node body
            if (IsFocused || IsSelected)
            {
                renderer.DrawRoundedRectOutline(new Vector2(0.5f, 0.5f), Size - new Vector2(1f, 1f), new Vector4(1, 0.8f, 0, 0.5f), radius, 2.0f);
            }

            base.OnRender(renderer, font);
        }

        private void RenderPins(Draw2D renderer, Font? font)
        {
            float pinXOffset = 6.0f;
            float bodyYStart = HeaderHeight + Padding;

            // --- HEADER / EDGE FLOW PINS ---
            foreach (var pin in Node.Inputs.Concat(Node.Outputs))
            {
                if (!IsHeaderPin(pin)) continue;
                Vector2 c = GetHeaderPinLocalCenter(pin);
                renderer.DrawRect(c - new Vector2(5, 5), new Vector2(10, 10), Vector4.One, null);
            }

            // --- BODY PINS ---
            float inputY = bodyYStart;
            foreach (var pin in Node.Inputs)
            {
                if (IsHeaderPin(pin)) continue;
                
                Vector4 color = GetPinColor(pin.Type);
                float pinCenter = PinRadius + pinXOffset;
                
                if (pin.Type == PinType.Flow)
                    renderer.DrawRect(new Vector2(pinCenter - 5, inputY + PinHeight * 0.5f - 5), new Vector2(10, 10), Vector4.One, null);
                else
                    renderer.DrawCircle(new Vector2(pinCenter, inputY + PinHeight * 0.5f), PinRadius, color, 32);
                
                bool hasEditor = HasChildNamed(pin.Name);
                string label = $"{pin.Name} ({pin.Type})";
                if (!hasEditor && pin.Links.Count == 0 && !string.IsNullOrEmpty(pin.VisualDefaultValue))
                    label += $" ({pin.VisualDefaultValue})";
                
                font?.DrawString(renderer, label, new Vector2(pinCenter + PinRadius + 7, inputY + 15), 0.7f, new Vector4(0.75f, 0.75f, 0.8f, 1.0f));
                inputY += PinHeight;
            }

            float outputY = bodyYStart + GetSideBySideOutputPinYOffset();
            foreach (var pin in Node.Outputs)
            {
                if (IsHeaderPin(pin)) continue;
                
                Vector4 color = GetPinColor(pin.Type);
                float pinCenter = Size.X - PinRadius - pinXOffset;
                
                if (pin.Type == PinType.Flow)
                    renderer.DrawRect(new Vector2(pinCenter - 5, outputY + PinHeight * 0.5f - 5), new Vector2(10, 10), Vector4.One, null);
                else
                    renderer.DrawCircle(new Vector2(pinCenter, outputY + PinHeight * 0.5f), PinRadius, color, 32);

                string label = $"{pin.Name} ({pin.Type})";
                float textWidth = font != null ? PinLabelWidth(font, label) : label.Length * 7.0f;
                font?.DrawString(renderer, label, new Vector2(pinCenter - PinRadius - 7 - textWidth, outputY + 15), 0.7f, new Vector4(0.75f, 0.75f, 0.8f, 1.0f));
                outputY += PinHeight;
            }
        }

        // Pin labels are re-measured every frame while the node is drawn; widths only change with font or text.
        private Font? _pinLabelFont;
        private readonly Dictionary<string, float> _pinLabelWidths = new(StringComparer.Ordinal);

        private float PinLabelWidth(Font font, string label)
        {
            if (!ReferenceEquals(font, _pinLabelFont) || _pinLabelWidths.Count > 256)
            {
                _pinLabelWidths.Clear();
                _pinLabelFont = font;
            }
            if (!_pinLabelWidths.TryGetValue(label, out float w))
            {
                w = font.MeasureString(label, 0.7f).X;
                _pinLabelWidths[label] = w;
            }
            return w;
        }

        private bool HasChildNamed(string name)
        {
            foreach (var c in Children)
                if (c.Name == name)
                    return true;
            return false;
        }

        private Vector4 GetPinColor(PinType type)
        {
            return type switch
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
        }

        private string FormatTitle(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            
            // If the name contains common separators like dots or colons, 
            // assume it's a library path/identifier and don't format it.
            if (name.Contains(".") || name.Contains(":")) return name;

            var sb = new System.Text.StringBuilder();
            sb.Append(name[0]);
            for (int i = 1; i < name.Length; i++)
            {
                if (char.IsUpper(name[i]) && name[i-1] != ' ' && !char.IsPunctuation(name[i-1])) sb.Append(' ');
                sb.Append(name[i]);
            }
            return sb.ToString();
        }
    }
}
