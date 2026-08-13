using Virtual3D.UI;
using OpenTK.Mathematics;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Virtual3D.Graphs
{
    [Node("Vector3 Constant")]
    [NodeCategory("Constants")]
    public class Vector3ConstantNode : MaterialNode
    {
        [System.ComponentModel.Category("Value")]
        public Vector3 Value { get; set; } = Vector3.One;

        private const float RowHeight = 22f;
        private const float RowGap   = 3f;
        private const float BodyPad  = 6f;
        private const int   Channels = 3;

        public override float GetBodyContentHeight()
            => BodyPad + Channels * (RowHeight + RowGap);

        public Vector3ConstantNode() : base("Vector3 Constant", "A constant vector with three components (X, Y, Z).")
        {
            AddOutput("Value", PinType.Vec3);
        }

        public override List<UIControl> CreateInlineControls(float nodeWidth)
        {
            var culture = CultureInfo.InvariantCulture;
            var channels = new (string Label, Vector4 Color, Func<float> Get, Action<float> Set)[]
            {
                ("X", new Vector4(0.9f, 0.3f, 0.3f, 1f), () => Value.X, v => Value = new Vector3(v,       Value.Y, Value.Z)),
                ("Y", new Vector4(0.3f, 0.9f, 0.3f, 1f), () => Value.Y, v => Value = new Vector3(Value.X, v,       Value.Z)),
                ("Z", new Vector4(0.3f, 0.5f, 1.0f, 1f), () => Value.Z, v => Value = new Vector3(Value.X, Value.Y, v      )),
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
                    Min       = -9999f,
                    Max       =  9999f,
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

            string varName = $"node_v3_{Math.Abs(GetHashCode())}";
            var culture = CultureInfo.InvariantCulture;
            context.AddCode($"    vec3 {varName} = vec3({Value.X.ToString(culture)}, {Value.Y.ToString(culture)}, {Value.Z.ToString(culture)});");
            
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }
}
