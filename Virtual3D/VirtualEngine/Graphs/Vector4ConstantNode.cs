using Virtual3D.UI;
using OpenTK.Mathematics;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Virtual3D.Graphs
{
    /// <summary>
    /// A node that outputs a constant Vector4 value.
    /// Provides inline X/Y/Z/W float inputs directly on the node card.
    /// </summary>
    [Node("Vector4 Constant")]
    [NodeCategory("Constants")]
    public class Vector4ConstantNode : MaterialNode
    {
        [System.ComponentModel.Category("Value")]
        public Vector4 Value { get; set; } = Vector4.One;

        // One row per channel: 22px input + 3px gap, plus top padding
        private const float RowHeight = 22f;
        private const float RowGap   = 3f;
        private const float BodyPad  = 6f;
        private const int   Channels = 4;

        public override float GetBodyContentHeight()
            => BodyPad + Channels * (RowHeight + RowGap);

        public Vector4ConstantNode() : base("Vector4 Constant", "A constant vector with four components (X, Y, Z, W).")
        {
            AddOutput("Value", PinType.Vec4);
        }

        public override List<UIControl> CreateInlineControls(float nodeWidth)
        {
            var culture = CultureInfo.InvariantCulture;

            // (label, accent colour, getter, setter)
            var channels = new (string Label, Vector4 Color, Func<float> Get, Action<float> Set)[]
            {
                ("X", new Vector4(0.9f, 0.3f, 0.3f, 1f), () => Value.X, v => Value = new Vector4(v,       Value.Y, Value.Z, Value.W)),
                ("Y", new Vector4(0.3f, 0.9f, 0.3f, 1f), () => Value.Y, v => Value = new Vector4(Value.X, v,       Value.Z, Value.W)),
                ("Z", new Vector4(0.3f, 0.5f, 1.0f, 1f), () => Value.Z, v => Value = new Vector4(Value.X, Value.Y, v,       Value.W)),
                ("W", new Vector4(0.7f, 0.7f, 0.7f, 1f), () => Value.W, v => Value = new Vector4(Value.X, Value.Y, Value.Z, v      )),
            };

            float rowW = nodeWidth - 20;

            // Outer VBox stacks the four rows
            var container = new IVBox
            {
                Interval         = (int)RowGap,
                Padding          = new Vector4(0, BodyPad * 0.5f, 0, 0),
                AutoSizeChildren = false,
                Size             = new Vector2(rowW, GetBodyContentHeight())
            };

            foreach (var ch in channels)
            {
                // Row: [4px accent] [18px label] [fill NumberInput]
                var row = new IHBox
                {
                    Size             = new Vector2(rowW, RowHeight),
                    Interval         = 0,
                    AutoSizeChildren = false
                };

                row.AddChild(new AccentBar { Color = ch.Color, Size = new Vector2(4, RowHeight) });
                row.AddChild(new TextLabel
                {
                    Text      = ch.Label,
                    Size      = new Vector2(18, RowHeight),
                    LeftPadding = 4.0f,
                    TextScale = 0.65f,
                    TextColor = new Vector4(0.75f, 0.75f, 0.82f, 1f)
                });

                float inputW = rowW - 4 - 18;

                // Capture for closure
                var get = ch.Get;
                var set = ch.Set;

                var input = new NumberInput
                {
                    Text      = get().ToString("0.###", culture),
                    Size      = new Vector2(inputW, RowHeight),
                    TextScale = 0.65f,
                    Min       = -9999f,
                    Max       =  9999f,
                    CanFocus  = true
                };

                input.OnTextChanged = text =>
                {
                    if (float.TryParse(text, NumberStyles.Any, culture, out float v))
                        set(v);
                };

                // Sync display when not focused
                input.OnUpdateAction = _ =>
                {
                    if (!input.IsEditing)
                        input.SetValue(get(), notify: false);
                };

                row.AddChild(input);
                container.AddChild(row);
            }

            return new List<UIControl> { container };
        }

        /// <summary>Tiny coloured vertical accent bar for channel labelling.</summary>
        private class AccentBar : UIControl
        {
            public Vector4 Color { get; set; }
            public override void OnRender(Virtual3D.Draw.Draw2D renderer, Virtual3D.Draw.Font? font)
                => renderer.DrawRect(Vector2.Zero, Size, Color, null);
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this))
            {
                context.TryGetVariable(Outputs[0], out string existingVar);
                return existingVar;
            }

            string varName = $"node_v4_{Math.Abs(GetHashCode())}";
            var culture = CultureInfo.InvariantCulture;
            context.AddCode($"    vec4 {varName} = vec4({Value.X.ToString(culture)}, {Value.Y.ToString(culture)}, {Value.Z.ToString(culture)}, {Value.W.ToString(culture)});");
            
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }
}
