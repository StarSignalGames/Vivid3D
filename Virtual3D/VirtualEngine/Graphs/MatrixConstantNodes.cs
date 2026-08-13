using Virtual3D.UI;
using OpenTK.Mathematics;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Virtual3D.Graphs
{
    [Node("Matrix 3x3 Constant")]
    [NodeCategory("Constants")]
    public class Matrix3ConstantNode : MaterialNode
    {
        [System.ComponentModel.Category("Value")]
        public Matrix3 Value { get; set; } = Matrix3.Identity;

        private const float CellWidth = 40f;
        private const float RowHeight = 22f;
        private const float Gap       = 2f;
        private const float BodyPad   = 6f;

        public override float GetBodyContentHeight()
            => BodyPad + 3 * (RowHeight + Gap);

        public Matrix3ConstantNode() : base("Matrix 3x3 Constant", "A constant 3x3 matrix.")
        {
            AddOutput("Value", PinType.Mat3);
        }

        public override List<UIControl> CreateInlineControls(float nodeWidth)
        {
            var culture = CultureInfo.InvariantCulture;
            float rowW = nodeWidth - 20;
            var container = new IVBox
            {
                Interval = (int)Gap,
                Padding = new Vector4(0, BodyPad * 0.5f, 0, 0),
                AutoSizeChildren = false,
                Size = new Vector2(rowW, GetBodyContentHeight())
            };

            for (int r = 0; r < 3; r++)
            {
                var row = new IHBox { Interval = (int)Gap, AutoSizeChildren = false, Size = new Vector2(rowW, RowHeight) };
                for (int c = 0; c < 3; c++)
                {
                    int rowIdx = r;
                    int colIdx = c;
                    var input = new NumberInput
                    {
                        Text = Value[rowIdx, colIdx].ToString("0.##", culture),
                        Size = new Vector2((rowW - 2 * Gap) / 3f, RowHeight),
                        TextScale = 0.55f,
                        CanFocus = true
                    };
                    input.OnTextChanged = text => {
                        if (float.TryParse(text, NumberStyles.Any, culture, out float v)) {
                            var m = Value;
                            m[rowIdx, colIdx] = v;
                            Value = m;
                        }
                    };
                    input.OnUpdateAction = _ => {
                        if (!input.IsEditing)
                            input.SetValue(Value[rowIdx, colIdx], notify: false);
                    };
                    row.AddChild(input);
                }
                container.AddChild(row);
            }
            return new List<UIControl> { container };
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) {
                context.TryGetVariable(Outputs[0], out string e);
                return e;
            }
            string varName = $"node_m3_{Math.Abs(GetHashCode())}";
            var cul = CultureInfo.InvariantCulture;
            string val = $"mat3({Value.M11.ToString(cul)}, {Value.M12.ToString(cul)}, {Value.M13.ToString(cul)}, " +
                         $"{Value.M21.ToString(cul)}, {Value.M22.ToString(cul)}, {Value.M23.ToString(cul)}, " +
                         $"{Value.M31.ToString(cul)}, {Value.M32.ToString(cul)}, {Value.M33.ToString(cul)})";
            context.AddCode($"    mat3 {varName} = {val};");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Matrix 4x4 Constant")]
    [NodeCategory("Constants")]
    public class Matrix4ConstantNode : MaterialNode
    {
        [System.ComponentModel.Category("Value")]
        public Matrix4 Value { get; set; } = Matrix4.Identity;

        private const float RowHeight = 20f;
        private const float Gap       = 2f;
        private const float BodyPad   = 6f;

        public override float GetBodyContentHeight()
            => BodyPad + 4 * (RowHeight + Gap);

        public Matrix4ConstantNode() : base("Matrix 4x4 Constant", "A constant 4x4 matrix.")
        {
            AddOutput("Value", PinType.Mat4);
        }

        public override List<UIControl> CreateInlineControls(float nodeWidth)
        {
            var culture = CultureInfo.InvariantCulture;
            float rowW = nodeWidth - 20;
            var container = new IVBox
            {
                Interval = (int)Gap,
                Padding = new Vector4(0, BodyPad * 0.5f, 0, 0),
                AutoSizeChildren = false,
                Size = new Vector2(rowW, GetBodyContentHeight())
            };

            for (int r = 0; r < 4; r++)
            {
                var row = new IHBox { Interval = (int)Gap, AutoSizeChildren = false, Size = new Vector2(rowW, RowHeight) };
                for (int c = 0; c < 4; c++)
                {
                    int rowIdx = r;
                    int colIdx = c;
                    var input = new NumberInput
                    {
                        Text = Value[rowIdx, colIdx].ToString("0.##", culture),
                        Size = new Vector2((rowW - 3 * Gap) / 4f, RowHeight),
                        TextScale = 0.5f,
                        CanFocus = true
                    };
                    input.OnTextChanged = text => {
                        if (float.TryParse(text, NumberStyles.Any, culture, out float v)) {
                            var m = Value;
                            m[rowIdx, colIdx] = v;
                            Value = m;
                        }
                    };
                    input.OnUpdateAction = _ => {
                        if (!input.IsEditing)
                            input.SetValue(Value[rowIdx, colIdx], notify: false);
                    };
                    row.AddChild(input);
                }
                container.AddChild(row);
            }
            return new List<UIControl> { container };
        }

        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) {
                context.TryGetVariable(Outputs[0], out string e);
                return e;
            }
            string varName = $"node_m4_{Math.Abs(GetHashCode())}";
            var cul = CultureInfo.InvariantCulture;
            // GLSL mat4 is column-major in constructor if passing 16 floats, or we can use mat4(vec4, vec4, vec4, vec4)
            // OpenTK Matrix4 is row-major in storage but properties are M11, M12...
            string val = $"mat4({Value.M11.ToString(cul)}, {Value.M12.ToString(cul)}, {Value.M13.ToString(cul)}, {Value.M14.ToString(cul)}, " +
                         $"{Value.M21.ToString(cul)}, {Value.M22.ToString(cul)}, {Value.M23.ToString(cul)}, {Value.M24.ToString(cul)}, " +
                         $"{Value.M31.ToString(cul)}, {Value.M32.ToString(cul)}, {Value.M33.ToString(cul)}, {Value.M34.ToString(cul)}, " +
                         $"{Value.M41.ToString(cul)}, {Value.M42.ToString(cul)}, {Value.M43.ToString(cul)}, {Value.M44.ToString(cul)})";
            context.AddCode($"    mat4 {varName} = {val};");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }
}
