using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.UI;

namespace Virtual3D.Graphs
{
    public static class LogicMathHelper
    {
        private static Matrix3 AddMatrix3(Matrix3 a, Matrix3 b)
        {
            return new Matrix3(
                a.Row0 + b.Row0,
                a.Row1 + b.Row1,
                a.Row2 + b.Row2
            );
        }

        private static Matrix3 SubtractMatrix3(Matrix3 a, Matrix3 b)
        {
            return new Matrix3(
                a.Row0 - b.Row0,
                a.Row1 - b.Row1,
                a.Row2 - b.Row2
            );
        }

        private static Matrix4 AddMatrix4(Matrix4 a, Matrix4 b)
        {
            return new Matrix4(
                a.Row0 + b.Row0,
                a.Row1 + b.Row1,
                a.Row2 + b.Row2,
                a.Row3 + b.Row3
            );
        }

        private static Matrix4 SubtractMatrix4(Matrix4 a, Matrix4 b)
        {
            return new Matrix4(
                a.Row0 - b.Row0,
                a.Row1 - b.Row1,
                a.Row2 - b.Row2,
                a.Row3 - b.Row3
            );
        }

        public static object Add(object a, object b, PinType type)
        {
            try
            {
                return type switch
                {
                    PinType.Int => ConvertToInt(a) + ConvertToInt(b),
                    PinType.Float => ConvertToFloat(a) + ConvertToFloat(b),
                    PinType.Vec2 => ConvertToVec2(a) + ConvertToVec2(b),
                    PinType.Vec3 => ConvertToVec3(a) + ConvertToVec3(b),
                    PinType.Vec4 => ConvertToVec4(a) + ConvertToVec4(b),
                    PinType.Mat3 => AddMatrix3(ConvertToMat3(a), ConvertToMat3(b)),
                    PinType.Mat4 => AddMatrix4(ConvertToMat4(a), ConvertToMat4(b)),
                    _ => a
                };
            }
            catch { return a; }
        }

        public static object Subtract(object a, object b, PinType type)
        {
            try
            {
                return type switch
                {
                    PinType.Int => ConvertToInt(a) - ConvertToInt(b),
                    PinType.Float => ConvertToFloat(a) - ConvertToFloat(b),
                    PinType.Vec2 => ConvertToVec2(a) - ConvertToVec2(b),
                    PinType.Vec3 => ConvertToVec3(a) - ConvertToVec3(b),
                    PinType.Vec4 => ConvertToVec4(a) - ConvertToVec4(b),
                    PinType.Mat3 => SubtractMatrix3(ConvertToMat3(a), ConvertToMat3(b)),
                    PinType.Mat4 => SubtractMatrix4(ConvertToMat4(a), ConvertToMat4(b)),
                    _ => a
                };
            }
            catch { return a; }
        }

        public static object Multiply(object a, object b, PinType type)
        {
            try
            {
                // Vector * scalar (either order), e.g. velocity * Delta Time.
                if (TryScaleVector(a, b, out object scaled) || TryScaleVector(b, a, out scaled))
                    return scaled;

                return type switch
                {
                    PinType.Int => ConvertToInt(a) * ConvertToInt(b),
                    PinType.Float => ConvertToFloat(a) * ConvertToFloat(b),
                    PinType.Vec2 => ConvertToVec2(a) * ConvertToVec2(b),
                    PinType.Vec3 => ConvertToVec3(a) * ConvertToVec3(b),
                    PinType.Vec4 => ConvertToVec4(a) * ConvertToVec4(b),
                    PinType.Mat3 => ConvertToMat3(a) * ConvertToMat3(b),
                    PinType.Mat4 => ConvertToMat4(a) * ConvertToMat4(b),
                    _ => a
                };
            }
            catch { return a; }
        }

        private static bool IsRuntimeScalar(object v)
        {
            if (v is float or int or double) return true;
            return v is string s && float.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _);
        }

        private static bool IsRuntimeVector(object v) => v is Vector2 or Vector3 or Vector4;

        private static bool TryScaleVector(object vector, object scalar, out object result)
        {
            result = vector;
            if (!IsRuntimeVector(vector) || !IsRuntimeScalar(scalar))
                return false;
            float s = scalar is string str
                ? float.Parse(str, System.Globalization.CultureInfo.InvariantCulture)
                : ConvertToFloat(scalar);
            result = vector switch
            {
                Vector2 v2 => v2 * s,
                Vector3 v3 => v3 * s,
                Vector4 v4 => v4 * s,
                _ => vector
            };
            return true;
        }

        public static object Divide(object a, object b, PinType type)
        {
            try
            {
                return type switch
                {
                    PinType.Int => ConvertToInt(b) != 0 ? ConvertToInt(a) / ConvertToInt(b) : 0,
                    PinType.Float => ConvertToFloat(b) != 0 ? ConvertToFloat(a) / ConvertToFloat(b) : 0f,
                    PinType.Vec2 => DivideVec2(ConvertToVec2(a), ConvertToVec2(b)),
                    PinType.Vec3 => DivideVec3(ConvertToVec3(a), ConvertToVec3(b)),
                    PinType.Vec4 => DivideVec4(ConvertToVec4(a), ConvertToVec4(b)),
                    _ => a
                };
            }
            catch { return a; }
        }

        public static object Modulo(object a, object b, PinType type)
        {
            try
            {
                return type switch
                {
                    PinType.Int => ConvertToInt(b) != 0 ? ConvertToInt(a) % ConvertToInt(b) : 0,
                    PinType.Float => ConvertToFloat(b) != 0 ? ConvertToFloat(a) % ConvertToFloat(b) : 0f,
                    PinType.Vec2 => ModuloVec2(ConvertToVec2(a), ConvertToVec2(b)),
                    PinType.Vec3 => ModuloVec3(ConvertToVec3(a), ConvertToVec3(b)),
                    PinType.Vec4 => ModuloVec4(ConvertToVec4(a), ConvertToVec4(b)),
                    _ => a
                };
            }
            catch { return a; }
        }

        public static object Min(object a, object b, PinType type)
        {
            try
            {
                return type switch
                {
                    PinType.Int => Math.Min(ConvertToInt(a), ConvertToInt(b)),
                    PinType.Float => Math.Min(ConvertToFloat(a), ConvertToFloat(b)),
                    PinType.Vec2 => Vector2.ComponentMin(ConvertToVec2(a), ConvertToVec2(b)),
                    PinType.Vec3 => Vector3.ComponentMin(ConvertToVec3(a), ConvertToVec3(b)),
                    PinType.Vec4 => Vector4.ComponentMin(ConvertToVec4(a), ConvertToVec4(b)),
                    _ => a
                };
            }
            catch { return a; }
        }

        public static object Max(object a, object b, PinType type)
        {
            try
            {
                return type switch
                {
                    PinType.Int => Math.Max(ConvertToInt(a), ConvertToInt(b)),
                    PinType.Float => Math.Max(ConvertToFloat(a), ConvertToFloat(b)),
                    PinType.Vec2 => Vector2.ComponentMax(ConvertToVec2(a), ConvertToVec2(b)),
                    PinType.Vec3 => Vector3.ComponentMax(ConvertToVec3(a), ConvertToVec3(b)),
                    PinType.Vec4 => Vector4.ComponentMax(ConvertToVec4(a), ConvertToVec4(b)),
                    _ => a
                };
            }
            catch { return a; }
        }

        public static object Power(object a, object b, PinType type)
        {
            try
            {
                return type switch
                {
                    PinType.Int => (int)Math.Pow(ConvertToInt(a), ConvertToInt(b)),
                    PinType.Float => (float)Math.Pow(ConvertToFloat(a), ConvertToFloat(b)),
                    PinType.Vec2 => PowVec2(ConvertToVec2(a), ConvertToVec2(b)),
                    PinType.Vec3 => PowVec3(ConvertToVec3(a), ConvertToVec3(b)),
                    PinType.Vec4 => PowVec4(ConvertToVec4(a), ConvertToVec4(b)),
                    _ => a
                };
            }
            catch { return a; }
        }

        public static object Abs(object a, PinType type)
        {
            try
            {
                return type switch
                {
                    PinType.Int => Math.Abs(ConvertToInt(a)),
                    PinType.Float => Math.Abs(ConvertToFloat(a)),
                    PinType.Vec2 => AbsVec2(ConvertToVec2(a)),
                    PinType.Vec3 => AbsVec3(ConvertToVec3(a)),
                    PinType.Vec4 => AbsVec4(ConvertToVec4(a)),
                    _ => a
                };
            }
            catch { return a; }
        }

        public static object Sin(object a, PinType type)
        {
            try
            {
                return type switch
                {
                    PinType.Float => (float)Math.Sin(ConvertToFloat(a)),
                    PinType.Vec2 => SinVec2(ConvertToVec2(a)),
                    PinType.Vec3 => SinVec3(ConvertToVec3(a)),
                    PinType.Vec4 => SinVec4(ConvertToVec4(a)),
                    _ => a
                };
            }
            catch { return a; }
        }

        public static object Cos(object a, PinType type)
        {
            try
            {
                return type switch
                {
                    PinType.Float => (float)Math.Cos(ConvertToFloat(a)),
                    PinType.Vec2 => CosVec2(ConvertToVec2(a)),
                    PinType.Vec3 => CosVec3(ConvertToVec3(a)),
                    PinType.Vec4 => CosVec4(ConvertToVec4(a)),
                    _ => a
                };
            }
            catch { return a; }
        }

        public static object Tan(object a, PinType type)
        {
            try
            {
                return type switch
                {
                    PinType.Float => (float)Math.Tan(ConvertToFloat(a)),
                    PinType.Vec2 => TanVec2(ConvertToVec2(a)),
                    PinType.Vec3 => TanVec3(ConvertToVec3(a)),
                    PinType.Vec4 => TanVec4(ConvertToVec4(a)),
                    _ => a
                };
            }
            catch { return a; }
        }

        public static object Sqrt(object a, PinType type)
        {
            try
            {
                return type switch
                {
                    PinType.Float => (float)Math.Sqrt(ConvertToFloat(a)),
                    PinType.Vec2 => SqrtVec2(ConvertToVec2(a)),
                    PinType.Vec3 => SqrtVec3(ConvertToVec3(a)),
                    PinType.Vec4 => SqrtVec4(ConvertToVec4(a)),
                    _ => a
                };
            }
            catch { return a; }
        }

        public static object Clamp(object v, object min, object max, PinType type)
        {
            try
            {
                return type switch
                {
                    PinType.Int => Math.Clamp(ConvertToInt(v), ConvertToInt(min), ConvertToInt(max)),
                    PinType.Float => Math.Clamp(ConvertToFloat(v), ConvertToFloat(min), ConvertToFloat(max)),
                    PinType.Vec2 => ClampVec2(ConvertToVec2(v), ConvertToVec2(min), ConvertToVec2(max)),
                    PinType.Vec3 => ClampVec3(ConvertToVec3(v), ConvertToVec3(min), ConvertToVec3(max)),
                    PinType.Vec4 => ClampVec4(ConvertToVec4(v), ConvertToVec4(min), ConvertToVec4(max)),
                    _ => v
                };
            }
            catch { return v; }
        }

        public static float Dot(object a, object b, PinType type)
        {
            if (type == PinType.Vec2) return Vector2.Dot(ConvertToVec2(a), ConvertToVec2(b));
            if (type == PinType.Vec3) return Vector3.Dot(ConvertToVec3(a), ConvertToVec3(b));
            if (type == PinType.Vec4) return Vector4.Dot(ConvertToVec4(a), ConvertToVec4(b));
            return 0f;
        }

        public static Vector3 Cross(object a, object b)
        {
            return Vector3.Cross(ConvertToVec3(a), ConvertToVec3(b));
        }

        public static object Normalize(object a, PinType type)
        {
            if (type == PinType.Vec2)
            {
                var v = ConvertToVec2(a);
                return v.LengthSquared > 0 ? v.Normalized() : Vector2.Zero;
            }
            if (type == PinType.Vec3)
            {
                var v = ConvertToVec3(a);
                return v.LengthSquared > 0 ? v.Normalized() : Vector3.Zero;
            }
            if (type == PinType.Vec4)
            {
                var v = ConvertToVec4(a);
                return v.LengthSquared > 0 ? v.Normalized() : Vector4.Zero;
            }
            return a;
        }

        public static float Length(object a, PinType type)
        {
            if (type == PinType.Vec2) return ConvertToVec2(a).Length;
            if (type == PinType.Vec3) return ConvertToVec3(a).Length;
            if (type == PinType.Vec4) return ConvertToVec4(a).Length;
            return 0f;
        }

        public static float Distance(object a, object b, PinType type)
        {
            if (type == PinType.Vec2) return (ConvertToVec2(a) - ConvertToVec2(b)).Length;
            if (type == PinType.Vec3) return (ConvertToVec3(a) - ConvertToVec3(b)).Length;
            if (type == PinType.Vec4) return (ConvertToVec4(a) - ConvertToVec4(b)).Length;
            return 0f;
        }

        public static object Transform(object v, object m, PinType type)
        {
            try
            {
                var mat = ConvertToMat4(m);
                if (type == PinType.Vec3)
                {
                    var vec = ConvertToVec3(v);
                    var v4 = new Vector4(vec.X, vec.Y, vec.Z, 1.0f);
                    var res = Vector4.TransformRow(v4, mat);
                    return res.Xyz;
                }
                if (type == PinType.Vec4)
                {
                    var vec = ConvertToVec4(v);
                    return Vector4.TransformRow(vec, mat);
                }
                return v;
            }
            catch { return v; }
        }

        // Conversion Helpers
        public static int ConvertToInt(object v)
        {
            if (v is int i) return i;
            if (v is float f) return (int)f;
            return 0;
        }

        public static float ConvertToFloat(object v)
        {
            if (v is float f) return f;
            if (v is int i) return (float)i;
            return 0f;
        }

        public static Vector2 ConvertToVec2(object v)
        {
            if (v is Vector2 vec) return vec;
            if (v is float f) return new Vector2(f, f);
            if (v is int i) return new Vector2(i, i);
            return Vector2.Zero;
        }

        public static Vector3 ConvertToVec3(object v)
        {
            if (v is Vector3 vec) return vec;
            if (v is float f) return new Vector3(f, f, f);
            if (v is int i) return new Vector3(i, i, i);
            if (v is Vector2 v2) return new Vector3(v2.X, v2.Y, 0f);
            return Vector3.Zero;
        }

        public static Vector4 ConvertToVec4(object v)
        {
            if (v is Vector4 vec) return vec;
            if (v is float f) return new Vector4(f, f, f, f);
            if (v is int i) return new Vector4(i, i, i, i);
            if (v is Vector3 v3) return new Vector4(v3.X, v3.Y, v3.Z, 1f);
            return Vector4.Zero;
        }

        public static Matrix3 ConvertToMat3(object v)
        {
            if (v is Matrix3 m) return m;
            return Matrix3.Identity;
        }

        public static Matrix4 ConvertToMat4(object v)
        {
            if (v is Matrix4 m) return m;
            return Matrix4.Identity;
        }

        // Vector Arithmetic Helpers
        private static Vector2 DivideVec2(Vector2 a, Vector2 b) => new Vector2(b.X != 0 ? a.X / b.X : 0f, b.Y != 0 ? a.Y / b.Y : 0f);
        private static Vector3 DivideVec3(Vector3 a, Vector3 b) => new Vector3(b.X != 0 ? a.X / b.X : 0f, b.Y != 0 ? a.Y / b.Y : 0f, b.Z != 0 ? a.Z / b.Z : 0f);
        private static Vector4 DivideVec4(Vector4 a, Vector4 b) => new Vector4(b.X != 0 ? a.X / b.X : 0f, b.Y != 0 ? a.Y / b.Y : 0f, b.Z != 0 ? a.Z / b.Z : 0f, b.W != 0 ? a.W / b.W : 0f);

        private static Vector2 ModuloVec2(Vector2 a, Vector2 b) => new Vector2(b.X != 0 ? a.X % b.X : 0f, b.Y != 0 ? a.Y % b.Y : 0f);
        private static Vector3 ModuloVec3(Vector3 a, Vector3 b) => new Vector3(b.X != 0 ? a.X % b.X : 0f, b.Y != 0 ? a.Y % b.Y : 0f, b.Z != 0 ? a.Z % b.Z : 0f);
        private static Vector4 ModuloVec4(Vector4 a, Vector4 b) => new Vector4(b.X != 0 ? a.X % b.X : 0f, b.Y != 0 ? a.Y % b.Y : 0f, b.Z != 0 ? a.Z % b.Z : 0f, b.W != 0 ? a.W % b.W : 0f);

        private static Vector2 PowVec2(Vector2 a, Vector2 b) => new Vector2((float)Math.Pow(a.X, b.X), (float)Math.Pow(a.Y, b.Y));
        private static Vector3 PowVec3(Vector3 a, Vector3 b) => new Vector3((float)Math.Pow(a.X, b.X), (float)Math.Pow(a.Y, b.Y), (float)Math.Pow(a.Z, b.Z));
        private static Vector4 PowVec4(Vector4 a, Vector4 b) => new Vector4((float)Math.Pow(a.X, b.X), (float)Math.Pow(a.Y, b.Y), (float)Math.Pow(a.Z, b.Z), (float)Math.Pow(a.W, b.W));

        private static Vector2 AbsVec2(Vector2 v) => new Vector2(Math.Abs(v.X), Math.Abs(v.Y));
        private static Vector3 AbsVec3(Vector3 v) => new Vector3(Math.Abs(v.X), Math.Abs(v.Y), Math.Abs(v.Z));
        private static Vector4 AbsVec4(Vector4 v) => new Vector4(Math.Abs(v.X), Math.Abs(v.Y), Math.Abs(v.Z), Math.Abs(v.W));

        private static Vector2 SinVec2(Vector2 v) => new Vector2((float)Math.Sin(v.X), (float)Math.Sin(v.Y));
        private static Vector3 SinVec3(Vector3 v) => new Vector3((float)Math.Sin(v.X), (float)Math.Sin(v.Y), (float)Math.Sin(v.Z));
        private static Vector4 SinVec4(Vector4 v) => new Vector4((float)Math.Sin(v.X), (float)Math.Sin(v.Y), (float)Math.Sin(v.Z), (float)Math.Sin(v.W));

        private static Vector2 CosVec2(Vector2 v) => new Vector2((float)Math.Cos(v.X), (float)Math.Cos(v.Y));
        private static Vector3 CosVec3(Vector3 v) => new Vector3((float)Math.Cos(v.X), (float)Math.Cos(v.Y), (float)Math.Cos(v.Z));
        private static Vector4 CosVec4(Vector4 v) => new Vector4((float)Math.Cos(v.X), (float)Math.Cos(v.Y), (float)Math.Cos(v.Z), (float)Math.Cos(v.W));

        private static Vector2 TanVec2(Vector2 v) => new Vector2((float)Math.Tan(v.X), (float)Math.Tan(v.Y));
        private static Vector3 TanVec3(Vector3 v) => new Vector3((float)Math.Tan(v.X), (float)Math.Tan(v.Y), (float)Math.Tan(v.Z));
        private static Vector4 TanVec4(Vector4 v) => new Vector4((float)Math.Tan(v.X), (float)Math.Tan(v.Y), (float)Math.Tan(v.Z), (float)Math.Tan(v.W));

        private static Vector2 SqrtVec2(Vector2 v) => new Vector2((float)Math.Sqrt(v.X), (float)Math.Sqrt(v.Y));
        private static Vector3 SqrtVec3(Vector3 v) => new Vector3((float)Math.Sqrt(v.X), (float)Math.Sqrt(v.Y), (float)Math.Sqrt(v.Z));
        private static Vector4 SqrtVec4(Vector4 v) => new Vector4((float)Math.Sqrt(v.X), (float)Math.Sqrt(v.Y), (float)Math.Sqrt(v.Z), (float)Math.Sqrt(v.W));

        private static Vector2 ClampVec2(Vector2 v, Vector2 min, Vector2 max) => new Vector2(Math.Clamp(v.X, min.X, max.X), Math.Clamp(v.Y, min.Y, max.Y));
        private static Vector3 ClampVec3(Vector3 v, Vector3 min, Vector3 max) => new Vector3(Math.Clamp(v.X, min.X, max.X), Math.Clamp(v.Y, min.Y, max.Y), Math.Clamp(v.Z, min.Z, max.Z));
        private static Vector4 ClampVec4(Vector4 v, Vector4 min, Vector4 max) => new Vector4(Math.Clamp(v.X, min.X, max.X), Math.Clamp(v.Y, min.Y, max.Y), Math.Clamp(v.Z, min.Z, max.Z), Math.Clamp(v.W, min.W, max.W));
    }

    public abstract class BinaryLogicMathNode : LogicNode
    {
        protected PinType _type = PinType.Wildcard;

        /// <summary>
        /// When true, a vector on one input can be paired with a float/int on the other
        /// (output stays the vector type). Unconnected inputs remain Wildcard so a scalar
        /// can still be wired after a vector.
        /// </summary>
        protected virtual bool AllowsScalarMixing => false;

        public BinaryLogicMathNode(string name, string description) : base(name, description)
        {
            AddInput("A", PinType.Wildcard, "0.0");
            AddInput("B", PinType.Wildcard, "0.0");
            AddOutput("Out", PinType.Wildcard);
        }

        public override void OnPinConnected(EditorPin pin, EditorPin otherPin)
        {
            RefreshAdaptedType();
        }

        public override void OnPinDisconnected(EditorPin pin)
        {
            RefreshAdaptedType();
        }

        private static bool IsVectorType(PinType t) => t is PinType.Vec2 or PinType.Vec3 or PinType.Vec4;

        private static PinType ConnectedSourceType(EditorPin pin)
        {
            if (pin.Links.Count == 0 || pin.Links[0].Start == null)
                return PinType.Wildcard;
            return pin.Links[0].Start.Type;
        }

        private static PinType ConnectedDestType(EditorPin pin)
        {
            if (pin.Links.Count == 0 || pin.Links[0].End == null)
                return PinType.Wildcard;
            return pin.Links[0].End.Type;
        }

        private void RefreshAdaptedType()
        {
            PinType typeA = ConnectedSourceType(Inputs[0]);
            PinType typeB = ConnectedSourceType(Inputs[1]);
            PinType typeOutHint = ConnectedDestType(Outputs[0]);

            PinType newType;
            PinType pinA;
            PinType pinB;
            PinType pinOut;

            if (AllowsScalarMixing)
            {
                PinType vector = IsVectorType(typeA) ? typeA
                    : IsVectorType(typeB) ? typeB
                    : IsVectorType(typeOutHint) ? typeOutHint
                    : PinType.Wildcard;

                if (vector != PinType.Wildcard)
                {
                    newType = vector;
                    pinOut = vector;
                    // Keep unconnected inputs as Wildcard so float/vec can still connect.
                    pinA = typeA != PinType.Wildcard ? typeA : PinType.Wildcard;
                    pinB = typeB != PinType.Wildcard ? typeB : PinType.Wildcard;
                    if (IsVectorType(typeA) && IsVectorType(typeB) && typeA != typeB)
                    {
                        newType = typeA;
                        pinOut = typeA;
                    }
                }
                else
                {
                    newType = typeA != PinType.Wildcard ? typeA
                        : typeB != PinType.Wildcard ? typeB
                        : typeOutHint;
                    pinOut = newType;
                    pinA = typeA != PinType.Wildcard ? typeA : PinType.Wildcard;
                    pinB = typeB != PinType.Wildcard ? typeB : PinType.Wildcard;
                }
            }
            else
            {
                newType = typeA != PinType.Wildcard ? typeA
                    : typeB != PinType.Wildcard ? typeB
                    : typeOutHint;
                pinA = pinB = pinOut = newType;
            }

            if (_type == newType && Inputs[0].Type == pinA && Inputs[1].Type == pinB && Outputs[0].Type == pinOut)
                return;

            _type = newType;
            Inputs[0].Type = pinA;
            Inputs[1].Type = pinB;
            Outputs[0].Type = pinOut;
            TriggerPinsChanged();
        }

        public override EditorPin? Execute(LogicContext context) => null;
    }

    public abstract class UnaryLogicMathNode : LogicNode
    {
        protected PinType _type = PinType.Wildcard;

        public UnaryLogicMathNode(string name, string description) : base(name, description)
        {
            AddInput("In", PinType.Wildcard, "0.0");
            AddOutput("Out", PinType.Wildcard);
        }

        public override void OnPinConnected(EditorPin pin, EditorPin otherPin)
        {
            if (otherPin.Type != PinType.Wildcard)
            {
                AdaptType(otherPin.Type);
            }
        }

        public override void OnPinDisconnected(EditorPin pin)
        {
            PinType activeType = PinType.Wildcard;
            foreach (var p in Inputs)
            {
                if (p.Links.Count > 0 && p.Links[0].Start != null && p.Links[0].Start.Type != PinType.Wildcard)
                {
                    activeType = p.Links[0].Start.Type;
                    break;
                }
            }

            if (activeType == PinType.Wildcard)
            {
                foreach (var p in Outputs)
                {
                    if (p.Links.Count > 0 && p.Links[0].End != null && p.Links[0].End.Type != PinType.Wildcard)
                    {
                        activeType = p.Links[0].End.Type;
                        break;
                    }
                }
            }

            AdaptType(activeType);
        }

        private void AdaptType(PinType newType)
        {
            if (_type != newType)
            {
                _type = newType;
                foreach (var p in Inputs) p.Type = newType;
                foreach (var p in Outputs) p.Type = newType;
                TriggerPinsChanged();
            }
        }

        public override EditorPin? Execute(LogicContext context) => null;
    }

    [Node("Add")]
    [NodeCategory("Math")]
    public class LogicAddNode : BinaryLogicMathNode
    {
        public LogicAddNode() : base("Add", "Adds two inputs together (supports int, float, vec2, vec3, vec4, matrices).") { }
        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            var valA = GetInputValue(Inputs[0], context);
            var valB = GetInputValue(Inputs[1], context);
            return LogicMathHelper.Add(valA, valB, _type);
        }
    }

    [Node("Subtract")]
    [NodeCategory("Math")]
    public class LogicSubtractNode : BinaryLogicMathNode
    {
        public LogicSubtractNode() : base("Subtract", "Subtracts input B from input A (supports int, float, vec2, vec3, vec4, matrices).") { }
        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            var valA = GetInputValue(Inputs[0], context);
            var valB = GetInputValue(Inputs[1], context);
            return LogicMathHelper.Subtract(valA, valB, _type);
        }
    }

    [Node("Multiply")]
    [NodeCategory("Math")]
    public class LogicMultiplyNode : BinaryLogicMathNode
    {
        protected override bool AllowsScalarMixing => true;

        public LogicMultiplyNode() : base("Multiply", "Multiplies two inputs. Vectors (vec2/vec3/vec4) can be scaled by a float or int (e.g. velocity * Delta Time).") { }
        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            var valA = GetInputValue(Inputs[0], context);
            var valB = GetInputValue(Inputs[1], context);
            return LogicMathHelper.Multiply(valA, valB, _type);
        }
    }

    [Node("Divide")]
    [NodeCategory("Math")]
    public class LogicDivideNode : BinaryLogicMathNode
    {
        public LogicDivideNode() : base("Divide", "Divides input A by input B (supports int, float, vec2, vec3, vec4).") { }
        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            var valA = GetInputValue(Inputs[0], context);
            var valB = GetInputValue(Inputs[1], context);
            return LogicMathHelper.Divide(valA, valB, _type);
        }
    }

    [Node("Modulo")]
    [NodeCategory("Math")]
    public class LogicModuloNode : BinaryLogicMathNode
    {
        public LogicModuloNode() : base("Modulo", "Returns the remainder of dividing input A by input B (supports int, float, vec2, vec3, vec4).") { }
        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            var valA = GetInputValue(Inputs[0], context);
            var valB = GetInputValue(Inputs[1], context);
            return LogicMathHelper.Modulo(valA, valB, _type);
        }
    }

    [Node("Min")]
    [NodeCategory("Math")]
    public class LogicMinNode : BinaryLogicMathNode
    {
        public LogicMinNode() : base("Min", "Returns the minimum of two inputs (supports int, float, vec2, vec3, vec4).") { }
        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            var valA = GetInputValue(Inputs[0], context);
            var valB = GetInputValue(Inputs[1], context);
            return LogicMathHelper.Min(valA, valB, _type);
        }
    }

    [Node("Max")]
    [NodeCategory("Math")]
    public class LogicMaxNode : BinaryLogicMathNode
    {
        public LogicMaxNode() : base("Max", "Returns the maximum of two inputs (supports int, float, vec2, vec3, vec4).") { }
        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            var valA = GetInputValue(Inputs[0], context);
            var valB = GetInputValue(Inputs[1], context);
            return LogicMathHelper.Max(valA, valB, _type);
        }
    }

    [Node("Power")]
    [NodeCategory("Math")]
    public class LogicPowerNode : BinaryLogicMathNode
    {
        public LogicPowerNode() : base("Power", "Returns base A raised to exponent B (supports int, float, vec2, vec3, vec4).") { }
        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            var valA = GetInputValue(Inputs[0], context);
            var valB = GetInputValue(Inputs[1], context);
            return LogicMathHelper.Power(valA, valB, _type);
        }
    }

    [Node("Abs")]
    [NodeCategory("Math")]
    public class LogicAbsNode : UnaryLogicMathNode
    {
        public LogicAbsNode() : base("Abs", "Returns the absolute value of the input (supports int, float, vec2, vec3, vec4).") { }
        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            var valIn = GetInputValue(Inputs[0], context);
            return LogicMathHelper.Abs(valIn, _type);
        }
    }

    [Node("Sin")]
    [NodeCategory("Math")]
    public class LogicSinNode : UnaryLogicMathNode
    {
        public LogicSinNode() : base("Sin", "Returns the sine of the input in radians (supports float, vec2, vec3, vec4).") { }
        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            var valIn = GetInputValue(Inputs[0], context);
            return LogicMathHelper.Sin(valIn, _type);
        }
    }

    [Node("Cos")]
    [NodeCategory("Math")]
    public class LogicCosNode : UnaryLogicMathNode
    {
        public LogicCosNode() : base("Cos", "Returns the cosine of the input in radians (supports float, vec2, vec3, vec4).") { }
        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            var valIn = GetInputValue(Inputs[0], context);
            return LogicMathHelper.Cos(valIn, _type);
        }
    }

    [Node("Tan")]
    [NodeCategory("Math")]
    public class LogicTanNode : UnaryLogicMathNode
    {
        public LogicTanNode() : base("Tan", "Returns the tangent of the input in radians (supports float, vec2, vec3, vec4).") { }
        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            var valIn = GetInputValue(Inputs[0], context);
            return LogicMathHelper.Tan(valIn, _type);
        }
    }

    [Node("Sqrt")]
    [NodeCategory("Math")]
    public class LogicSqrtNode : UnaryLogicMathNode
    {
        public LogicSqrtNode() : base("Sqrt", "Returns the square root of the input (supports float, vec2, vec3, vec4).") { }
        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            var valIn = GetInputValue(Inputs[0], context);
            return LogicMathHelper.Sqrt(valIn, _type);
        }
    }

    [Node("Clamp")]
    [NodeCategory("Math")]
    public class LogicClampNode : LogicNode
    {
        private PinType _type = PinType.Wildcard;

        public LogicClampNode() : base("Clamp", "Clamps the value between Min and Max (supports int, float, vec2, vec3, vec4).")
        {
            AddInput("In", PinType.Wildcard, "0.0");
            AddInput("Min", PinType.Wildcard, "0.0");
            AddInput("Max", PinType.Wildcard, "1.0");
            AddOutput("Out", PinType.Wildcard);
        }

        public override void OnPinConnected(EditorPin pin, EditorPin otherPin)
        {
            if (otherPin.Type != PinType.Wildcard)
            {
                AdaptType(otherPin.Type);
            }
        }

        public override void OnPinDisconnected(EditorPin pin)
        {
            PinType activeType = PinType.Wildcard;
            foreach (var p in Inputs)
            {
                if (p.Links.Count > 0 && p.Links[0].Start != null && p.Links[0].Start.Type != PinType.Wildcard)
                {
                    activeType = p.Links[0].Start.Type;
                    break;
                }
            }

            if (activeType == PinType.Wildcard)
            {
                foreach (var p in Outputs)
                {
                    if (p.Links.Count > 0 && p.Links[0].End != null && p.Links[0].End.Type != PinType.Wildcard)
                    {
                        activeType = p.Links[0].End.Type;
                        break;
                    }
                }
            }

            AdaptType(activeType);
        }

        private void AdaptType(PinType newType)
        {
            if (_type != newType)
            {
                _type = newType;
                foreach (var p in Inputs) p.Type = newType;
                foreach (var p in Outputs) p.Type = newType;
                TriggerPinsChanged();
            }
        }

        public override EditorPin? Execute(LogicContext context) => null;

        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            var valIn = GetInputValue(Inputs[0], context);
            var valMin = GetInputValue(Inputs[1], context);
            var valMax = GetInputValue(Inputs[2], context);
            return LogicMathHelper.Clamp(valIn, valMin, valMax, _type);
        }
    }

    [Node("Dot Product")]
    [NodeCategory("Math")]
    public class LogicDotNode : LogicNode
    {
        private PinType _type = PinType.Wildcard;

        public LogicDotNode() : base("Dot Product", "Calculates the dot product of two vectors (supports vec2, vec3, vec4).")
        {
            AddInput("A", PinType.Wildcard, "0.0");
            AddInput("B", PinType.Wildcard, "0.0");
            AddOutput("Out", PinType.Float);
        }

        public override void OnPinConnected(EditorPin pin, EditorPin otherPin)
        {
            if (pin != Outputs[0] && otherPin.Type != PinType.Wildcard)
            {
                AdaptType(otherPin.Type);
            }
        }

        public override void OnPinDisconnected(EditorPin pin)
        {
            if (pin == Outputs[0]) return;
            PinType activeType = PinType.Wildcard;
            foreach (var p in Inputs)
            {
                if (p.Links.Count > 0 && p.Links[0].Start != null && p.Links[0].Start.Type != PinType.Wildcard)
                {
                    activeType = p.Links[0].Start.Type;
                    break;
                }
            }
            AdaptType(activeType);
        }

        private void AdaptType(PinType newType)
        {
            if (_type != newType)
            {
                _type = newType;
                foreach (var p in Inputs) p.Type = newType;
                TriggerPinsChanged();
            }
        }

        public override EditorPin? Execute(LogicContext context) => null;

        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            var valA = GetInputValue(Inputs[0], context);
            var valB = GetInputValue(Inputs[1], context);
            return LogicMathHelper.Dot(valA, valB, _type);
        }
    }

    [Node("Cross Product")]
    [NodeCategory("Math")]
    public class LogicCrossNode : LogicNode
    {
        public LogicCrossNode() : base("Cross Product", "Calculates the cross product of two 3D vectors.")
        {
            AddInput("A", PinType.Vec3, "0,0,0");
            AddInput("B", PinType.Vec3, "0,0,0");
            AddOutput("Out", PinType.Vec3);
        }

        public override EditorPin? Execute(LogicContext context) => null;

        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            var valA = GetInputValue(Inputs[0], context);
            var valB = GetInputValue(Inputs[1], context);
            return LogicMathHelper.Cross(valA, valB);
        }
    }

    [Node("Normalize")]
    [NodeCategory("Math")]
    public class LogicNormalizeNode : LogicNode
    {
        private PinType _type = PinType.Wildcard;

        public LogicNormalizeNode() : base("Normalize", "Returns a vector normalized to a length of 1 (supports vec2, vec3, vec4).")
        {
            AddInput("In", PinType.Wildcard, "0.0");
            AddOutput("Out", PinType.Wildcard);
        }

        public override void OnPinConnected(EditorPin pin, EditorPin otherPin)
        {
            if (otherPin.Type != PinType.Wildcard)
            {
                AdaptType(otherPin.Type);
            }
        }

        public override void OnPinDisconnected(EditorPin pin)
        {
            PinType activeType = PinType.Wildcard;
            foreach (var p in Inputs)
            {
                if (p.Links.Count > 0 && p.Links[0].Start != null && p.Links[0].Start.Type != PinType.Wildcard)
                {
                    activeType = p.Links[0].Start.Type;
                    break;
                }
            }

            if (activeType == PinType.Wildcard)
            {
                foreach (var p in Outputs)
                {
                    if (p.Links.Count > 0 && p.Links[0].End != null && p.Links[0].End.Type != PinType.Wildcard)
                    {
                        activeType = p.Links[0].End.Type;
                        break;
                    }
                }
            }

            AdaptType(activeType);
        }

        private void AdaptType(PinType newType)
        {
            if (_type != newType)
            {
                _type = newType;
                foreach (var p in Inputs) p.Type = newType;
                foreach (var p in Outputs) p.Type = newType;
                TriggerPinsChanged();
            }
        }

        public override EditorPin? Execute(LogicContext context) => null;

        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            var valIn = GetInputValue(Inputs[0], context);
            return LogicMathHelper.Normalize(valIn, _type);
        }
    }

    [Node("Length")]
    [NodeCategory("Math")]
    public class LogicLengthNode : LogicNode
    {
        private PinType _type = PinType.Wildcard;

        public LogicLengthNode() : base("Length", "Returns the length of the input vector (supports vec2, vec3, vec4).")
        {
            AddInput("In", PinType.Wildcard, "0.0");
            AddOutput("Out", PinType.Float);
        }

        public override void OnPinConnected(EditorPin pin, EditorPin otherPin)
        {
            if (pin != Outputs[0] && otherPin.Type != PinType.Wildcard)
            {
                AdaptType(otherPin.Type);
            }
        }

        public override void OnPinDisconnected(EditorPin pin)
        {
            if (pin == Outputs[0]) return;
            PinType activeType = PinType.Wildcard;
            foreach (var p in Inputs)
            {
                if (p.Links.Count > 0 && p.Links[0].Start != null && p.Links[0].Start.Type != PinType.Wildcard)
                {
                    activeType = p.Links[0].Start.Type;
                    break;
                }
            }
            AdaptType(activeType);
        }

        private void AdaptType(PinType newType)
        {
            if (_type != newType)
            {
                _type = newType;
                foreach (var p in Inputs) p.Type = newType;
                TriggerPinsChanged();
            }
        }

        public override EditorPin? Execute(LogicContext context) => null;

        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            var valIn = GetInputValue(Inputs[0], context);
            return LogicMathHelper.Length(valIn, _type);
        }
    }

    [Node("Distance")]
    [NodeCategory("Math")]
    public class LogicDistanceNode : LogicNode
    {
        private PinType _type = PinType.Wildcard;

        public LogicDistanceNode() : base("Distance", "Returns the distance between two vector points (supports vec2, vec3, vec4).")
        {
            AddInput("A", PinType.Wildcard, "0.0");
            AddInput("B", PinType.Wildcard, "0.0");
            AddOutput("Out", PinType.Float);
        }

        public override void OnPinConnected(EditorPin pin, EditorPin otherPin)
        {
            if (pin != Outputs[0] && otherPin.Type != PinType.Wildcard)
            {
                AdaptType(otherPin.Type);
            }
        }

        public override void OnPinDisconnected(EditorPin pin)
        {
            if (pin == Outputs[0]) return;
            PinType activeType = PinType.Wildcard;
            foreach (var p in Inputs)
            {
                if (p.Links.Count > 0 && p.Links[0].Start != null && p.Links[0].Start.Type != PinType.Wildcard)
                {
                    activeType = p.Links[0].Start.Type;
                    break;
                }
            }
            AdaptType(activeType);
        }

        private void AdaptType(PinType newType)
        {
            if (_type != newType)
            {
                _type = newType;
                foreach (var p in Inputs) p.Type = newType;
                TriggerPinsChanged();
            }
        }

        public override EditorPin? Execute(LogicContext context) => null;

        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            var valA = GetInputValue(Inputs[0], context);
            var valB = GetInputValue(Inputs[1], context);
            return LogicMathHelper.Distance(valA, valB, _type);
        }
    }

    [Node("Transform")]
    [NodeCategory("Math")]
    public class LogicTransformNode : LogicNode
    {
        private PinType _type = PinType.Wildcard;

        public LogicTransformNode() : base("Transform", "Transforms a vector by a 4x4 matrix (supports vec3, vec4).")
        {
            AddInput("Vec", PinType.Wildcard, "0.0");
            AddInput("Matrix", PinType.Mat4);
            AddOutput("Out", PinType.Wildcard);
        }

        public override void OnPinConnected(EditorPin pin, EditorPin otherPin)
        {
            if (pin.Name == "Vec" && otherPin.Type != PinType.Wildcard)
            {
                AdaptType(otherPin.Type);
            }
        }

        public override void OnPinDisconnected(EditorPin pin)
        {
            if (pin.Name == "Vec")
            {
                AdaptType(PinType.Wildcard);
            }
        }

        private void AdaptType(PinType newType)
        {
            if (_type != newType)
            {
                _type = newType;
                Inputs[0].Type = newType;
                Outputs[0].Type = newType;
                TriggerPinsChanged();
            }
        }

        public override EditorPin? Execute(LogicContext context) => null;

        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            var valVec = GetInputValue(Inputs[0], context);
            var valMat = GetInputValue(Inputs[1], context);
            return LogicMathHelper.Transform(valVec, valMat, _type);
        }
    }

    [Node("Make Vec2")]
    [NodeCategory("Math")]
    public class LogicMakeVec2Node : LogicNode
    {
        public LogicMakeVec2Node() : base("Make Vec2", "Creates a Vector2 from two float inputs.")
        {
            AddInput("X", PinType.Float, "0.0");
            AddInput("Y", PinType.Float, "0.0");
            AddOutput("Out", PinType.Vec2);
        }

        public override EditorPin? Execute(LogicContext context) => null;

        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            float x = GetInputValue<float>(Inputs[0], context);
            float y = GetInputValue<float>(Inputs[1], context);
            return new Vector2(x, y);
        }
    }

    [Node("Make Vec3")]
    [NodeCategory("Math")]
    public class LogicMakeVec3Node : LogicNode
    {
        public LogicMakeVec3Node() : base("Make Vec3", "Creates a Vector3 from three float inputs.")
        {
            AddInput("X", PinType.Float, "0.0");
            AddInput("Y", PinType.Float, "0.0");
            AddInput("Z", PinType.Float, "0.0");
            AddOutput("Out", PinType.Vec3);
        }

        public override EditorPin? Execute(LogicContext context) => null;

        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            float x = GetInputValue<float>(Inputs[0], context);
            float y = GetInputValue<float>(Inputs[1], context);
            float z = GetInputValue<float>(Inputs[2], context);
            return new Vector3(x, y, z);
        }
    }

    [Node("Make Vec4")]
    [NodeCategory("Math")]
    public class LogicMakeVec4Node : LogicNode
    {
        public LogicMakeVec4Node() : base("Make Vec4", "Creates a Vector4 from four float inputs.")
        {
            AddInput("X", PinType.Float, "0.0");
            AddInput("Y", PinType.Float, "0.0");
            AddInput("Z", PinType.Float, "0.0");
            AddInput("W", PinType.Float, "0.0");
            AddOutput("Out", PinType.Vec4);
        }

        public override EditorPin? Execute(LogicContext context) => null;

        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            float x = GetInputValue<float>(Inputs[0], context);
            float y = GetInputValue<float>(Inputs[1], context);
            float z = GetInputValue<float>(Inputs[2], context);
            float w = GetInputValue<float>(Inputs[3], context);
            return new Vector4(x, y, z, w);
        }
    }

    [Node("Single To Vec2")]
    [NodeCategory("Math")]
    public class LogicSingleToVec2Node : LogicNode
    {
        public LogicSingleToVec2Node() : base("Single To Vec2", "Creates a Vector2 with both components set to a single float input.")
        {
            AddInput("Value", PinType.Float, "0.0");
            AddOutput("Out", PinType.Vec2);
        }

        public override EditorPin? Execute(LogicContext context) => null;

        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            float val = GetInputValue<float>(Inputs[0], context);
            return new Vector2(val, val);
        }
    }

    [Node("Single To Vec3")]
    [NodeCategory("Math")]
    public class LogicSingleToVec3Node : LogicNode
    {
        public LogicSingleToVec3Node() : base("Single To Vec3", "Creates a Vector3 with all three components set to a single float input.")
        {
            AddInput("Value", PinType.Float, "0.0");
            AddOutput("Out", PinType.Vec3);
        }

        public override EditorPin? Execute(LogicContext context) => null;

        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            float val = GetInputValue<float>(Inputs[0], context);
            return new Vector3(val, val, val);
        }
    }

    [Node("Single To Vec4")]
    [NodeCategory("Math")]
    public class LogicSingleToVec4Node : LogicNode
    {
        public LogicSingleToVec4Node() : base("Single To Vec4", "Creates a Vector4 with all four components set to a single float input.")
        {
            AddInput("Value", PinType.Float, "0.0");
            AddOutput("Out", PinType.Vec4);
        }

        public override EditorPin? Execute(LogicContext context) => null;

        public override object? GetOutputValue(EditorPin outputPin, LogicContext context)
        {
            float val = GetInputValue<float>(Inputs[0], context);
            return new Vector4(val, val, val, val);
        }
    }
}
