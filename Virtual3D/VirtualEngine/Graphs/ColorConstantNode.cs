using Virtual3D.UI;
using OpenTK.Mathematics;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Virtual3D.Graphs
{
    [Node("Color Constant")]
    [NodeCategory("Constants")]
    public class ColorConstantNode : MaterialNode
    {
        [System.ComponentModel.Category("Value")]
        public Vector4 Value { get; set; } = Vector4.One;

        private const float RowHeight = 22f;
        private const float RowGap   = 3f;
        private const float BodyPad  = 6f;
        private const int   Channels = 4;

        public override float GetBodyContentHeight()
            => BodyPad + Channels * (RowHeight + RowGap);

        public ColorConstantNode() : base("Color Constant", "A constant RGBA color value.")
        {
            AddOutput("Value", PinType.Vec4);
        }

        public override List<UIControl> CreateInlineControls(float nodeWidth)
        {
            var culture = CultureInfo.InvariantCulture;
            var channels = new (string Label, Vector4 Color, Func<float> Get, Action<float> Set)[]
            {
                ("R", new Vector4(0.9f, 0.1f, 0.1f, 1f), () => Value.X, v => Value = new Vector4(v,       Value.Y, Value.Z, Value.W)),
                ("G", new Vector4(0.1f, 0.9f, 0.1f, 1f), () => Value.Y, v => Value = new Vector4(Value.X, v,       Value.Z, Value.W)),
                ("B", new Vector4(0.1f, 0.1f, 0.9f, 1f), () => Value.Z, v => Value = new Vector4(Value.X, Value.Y, v,       Value.W)),
                ("A", new Vector4(0.5f, 0.5f, 0.5f, 1f), () => Value.W, v => Value = new Vector4(Value.X, Value.Y, Value.Z, v      )),
            };

            float rowW = nodeWidth - 20;
            var container = new IVBox
            {
                Interval         = (int)RowGap,
                Padding          = new Vector4(0, BodyPad * 0.5f, 0, 0),
                AutoSizeChildren = false,
                Size             = new Vector2(rowW, GetBodyContentHeight())
            };

            foreach (var ch in channels)
            {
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
                var get = ch.Get;
                var set = ch.Set;

                var input = new NumberInput
                {
                    Text      = get().ToString("0.###", culture),
                    Size      = new Vector2(inputW, RowHeight),
                    TextScale = 0.65f,
                    Min       = 0f,
                    Max       = 1f,
                    CanFocus  = true
                };

                input.OnTextChanged = text =>
                {
                    if (float.TryParse(text, NumberStyles.Any, culture, out float v))
                        set(v);
                };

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

            string varName = $"node_color_{Math.Abs(GetHashCode())}";
            var cul = CultureInfo.InvariantCulture;
            context.AddCode($"    vec4 {varName} = vec4({Value.X.ToString(cul)}, {Value.Y.ToString(cul)}, {Value.Z.ToString(cul)}, {Value.W.ToString(cul)});");
            
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }
}
