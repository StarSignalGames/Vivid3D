using Virtual3D.UI;
using OpenTK.Mathematics;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Virtual3D.Graphs
{
    /// <summary>
    /// A node that outputs a constant float value.
    /// Provides an inline float input directly on the node card.
    /// </summary>
    [Node("Float Constant")]
    [NodeCategory("Constants")]
    public class FloatConstantNode : MaterialNode
    {
        [System.ComponentModel.Category("Value")]
        public float Value { get; set; } = 1.0f;

        private const float RowHeight = 22f;
        private const float BodyPad  = 6f;

        public override float GetBodyContentHeight()
            => BodyPad + RowHeight;

        public FloatConstantNode() : base("Float Constant", "A constant floating-point value (e.g. 1.0).")
        {
            AddOutput("Value", PinType.Float);
        }

        public override List<UIControl> CreateInlineControls(float nodeWidth)
        {
            var culture = CultureInfo.InvariantCulture;
            float rowW = nodeWidth - 20;

            var container = new IVBox
            {
                Padding          = new Vector4(0, BodyPad * 0.5f, 0, 0),
                AutoSizeChildren = false,
                Size             = new Vector2(rowW, GetBodyContentHeight())
            };

            var row = new IHBox
            {
                Size             = new Vector2(rowW, RowHeight),
                Interval         = 0,
                AutoSizeChildren = false
            };

            // Accent bar (Grey for float)
            row.AddChild(new AccentBar { Color = new Vector4(0.5f, 0.5f, 0.5f, 1f), Size = new Vector2(4, RowHeight) });
            
            row.AddChild(new TextLabel
            {
                Text      = "V",
                Size      = new Vector2(18, RowHeight),
                TextScale = 0.65f,
                TextColor = new Vector4(0.75f, 0.75f, 0.82f, 1f)
            });

            float inputW = rowW - 4 - 18;

            var input = new NumberInput
            {
                Text      = Value.ToString("0.###", culture),
                Size      = new Vector2(inputW, RowHeight),
                TextScale = 0.65f,
                Min       = -9999f,
                Max       =  9999f,
                CanFocus  = true
            };

            input.OnTextChanged = text =>
            {
                if (float.TryParse(text, NumberStyles.Any, culture, out float v))
                    Value = v;
            };

            input.OnUpdateAction = _ =>
            {
                if (!input.IsEditing)
                    input.SetValue(Value, notify: false);
            };

            row.AddChild(input);
            container.AddChild(row);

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

            string varName = $"node_f_{Math.Abs(GetHashCode())}";
            context.AddCode($"    float {varName} = {Value.ToString("0.###", CultureInfo.InvariantCulture)};");
            
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }
}
