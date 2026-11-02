using OpenTK.Mathematics;
using ResonanceLang;
using ResonanceLang.Runtime;

namespace VirtualEngine.Resonance;

/// <summary>
/// Converts Resonance Maths types (<c>Vec2/3/4</c>, <c>Matrix3/4</c>) ↔ OpenTK
/// <b>only</b> when crossing the C# host reflection boundary. RL scripts keep using
/// Maths types; engine properties stay OpenTK.
/// </summary>
public static class RlMathInterop
{
    public static bool IsRlVecName(string? typeName) =>
        typeName is "Vec2" or "Vec3" or "Vec4";

    public static bool IsRlMatrixName(string? typeName) =>
        typeName is "Matrix3" or "Matrix4";

    public static bool IsRlQuatName(string? typeName) =>
        typeName is "Quaternion";

    public static bool IsRlVec(RlObject? obj) =>
        obj != null && IsRlVecName(obj.Type.Name);

    public static bool IsRlMatrix(RlObject? obj) =>
        obj != null && IsRlMatrixName(obj.Type.Name);

    public static bool IsRlQuat(RlObject? obj) =>
        obj != null && IsRlQuatName(obj.Type.Name);

    /// <summary>OpenTK → RL Maths object (allocates a fresh Vec/Matrix).</summary>
    public static bool TryToRl(ResonanceRT rt, object? clr, out RlValue value)
    {
        value = RlValue.Null;
        if (rt == null || clr == null) return false;

        switch (clr)
        {
            case Vector2 v2:
                value = MakeVec(rt, "Vec2", v2.X, v2.Y);
                return value.Kind == RlValueKind.Object;
            case Vector3 v3:
                value = MakeVec(rt, "Vec3", v3.X, v3.Y, v3.Z);
                return value.Kind == RlValueKind.Object;
            case Vector4 v4:
                value = MakeVec(rt, "Vec4", v4.X, v4.Y, v4.Z, v4.W);
                return value.Kind == RlValueKind.Object;
            case Matrix3 m3:
                value = MakeMatrix3(rt, m3);
                return value.Kind == RlValueKind.Object;
            case Matrix4 m4:
                value = MakeMatrix4(rt, m4);
                return value.Kind == RlValueKind.Object;
            case Quaternion q:
                value = MakeQuat(rt, q);
                return value.Kind == RlValueKind.Object;
            default:
                return false;
        }
    }

    /// <summary>
    /// RL Maths object → OpenTK value for a specific CLR property/parameter type.
    /// Only converts when <paramref name="targetType"/> is an OpenTK vector/matrix.
    /// </summary>
    public static bool TryFromRl(RlValue value, Type targetType, out object? clr)
    {
        clr = null;
        targetType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (value.Kind != RlValueKind.Object) return false;

        var obj = value.AsObject();
        if (targetType == typeof(Vector2))
        {
            if (!IsRlVec(obj) && obj.Type.Name != "Vec2") return false;
            clr = new Vector2(F(obj, "x"), F(obj, "y"));
            return true;
        }

        if (targetType == typeof(Vector3))
        {
            // Allow Vec3, or Vec4 (xyz), or Vec2 (z=0)
            if (obj.Type.Name is not ("Vec2" or "Vec3" or "Vec4")) return false;
            clr = new Vector3(F(obj, "x"), F(obj, "y"), obj.Type.Name == "Vec2" ? 0f : F(obj, "z"));
            return true;
        }

        if (targetType == typeof(Vector4))
        {
            if (obj.Type.Name is not ("Vec2" or "Vec3" or "Vec4")) return false;
            float z = obj.Type.Name == "Vec2" ? 0f : F(obj, "z");
            float w = obj.Type.Name == "Vec4" ? F(obj, "w") : 1f;
            clr = new Vector4(F(obj, "x"), F(obj, "y"), z, w);
            return true;
        }

        if (targetType == typeof(Matrix3))
        {
            if (obj.Type.Name != "Matrix3") return false;
            clr = ReadMatrix3(obj);
            return true;
        }

        if (targetType == typeof(Matrix4))
        {
            if (obj.Type.Name != "Matrix4") return false;
            clr = ReadMatrix4(obj);
            return true;
        }

        if (targetType == typeof(Quaternion))
        {
            if (obj.Type.Name != "Quaternion") return false;
            clr = new Quaternion(F(obj, "x"), F(obj, "y"), F(obj, "z"), F(obj, "w"));
            return true;
        }

        return false;
    }

    static RlValue MakeQuat(ResonanceRT rt, Quaternion q)
    {
        if (!rt.TryNew("Quaternion", out var o)) return RlValue.Null;
        SetF(o, "x", q.X);
        SetF(o, "y", q.Y);
        SetF(o, "z", q.Z);
        SetF(o, "w", q.W);
        return RlValue.FromObject(o);
    }

    static float F(RlObject o, string name) =>
        o.Fields.TryGetValue(name, out var v) && v.Kind == RlValueKind.Number
            ? (float)v.AsNumber()
            : 0f;

    static void SetF(RlObject o, string name, float v) =>
        o.Fields[name] = RlValue.FromNumber(v);

    static RlValue MakeVec(ResonanceRT rt, string typeName, params float[] comps)
    {
        if (!rt.TryNew(typeName, out var obj))
            return RlValue.Null;
        if (comps.Length > 0) SetF(obj, "x", comps[0]);
        if (comps.Length > 1) SetF(obj, "y", comps[1]);
        if (comps.Length > 2) SetF(obj, "z", comps[2]);
        if (comps.Length > 3) SetF(obj, "w", comps[3]);
        return RlValue.FromObject(obj);
    }

    static RlValue MakeMatrix3(ResonanceRT rt, Matrix3 m)
    {
        if (!rt.TryNew("Matrix3", out var o)) return RlValue.Null;
        // RL column-major m_row_col vs OpenTK M_row_col (1-based)
        SetF(o, "m00", m.M11); SetF(o, "m10", m.M21); SetF(o, "m20", m.M31);
        SetF(o, "m01", m.M12); SetF(o, "m11", m.M22); SetF(o, "m21", m.M32);
        SetF(o, "m02", m.M13); SetF(o, "m12", m.M23); SetF(o, "m22", m.M33);
        return RlValue.FromObject(o);
    }

    static RlValue MakeMatrix4(ResonanceRT rt, Matrix4 m)
    {
        if (!rt.TryNew("Matrix4", out var o)) return RlValue.Null;
        SetF(o, "m00", m.M11); SetF(o, "m10", m.M21); SetF(o, "m20", m.M31); SetF(o, "m30", m.M41);
        SetF(o, "m01", m.M12); SetF(o, "m11", m.M22); SetF(o, "m21", m.M32); SetF(o, "m31", m.M42);
        SetF(o, "m02", m.M13); SetF(o, "m12", m.M23); SetF(o, "m22", m.M33); SetF(o, "m32", m.M43);
        SetF(o, "m03", m.M14); SetF(o, "m13", m.M24); SetF(o, "m23", m.M34); SetF(o, "m33", m.M44);
        return RlValue.FromObject(o);
    }

    static Matrix3 ReadMatrix3(RlObject o) => new(
        F(o, "m00"), F(o, "m01"), F(o, "m02"),
        F(o, "m10"), F(o, "m11"), F(o, "m12"),
        F(o, "m20"), F(o, "m21"), F(o, "m22"));

    static Matrix4 ReadMatrix4(RlObject o) => new(
        F(o, "m00"), F(o, "m01"), F(o, "m02"), F(o, "m03"),
        F(o, "m10"), F(o, "m11"), F(o, "m12"), F(o, "m13"),
        F(o, "m20"), F(o, "m21"), F(o, "m22"), F(o, "m23"),
        F(o, "m30"), F(o, "m31"), F(o, "m32"), F(o, "m33"));
}
