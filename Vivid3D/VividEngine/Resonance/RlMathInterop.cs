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
                value = MakeVecCore(rt, 2, v2.X, v2.Y, 0f, 0f);
                return value.Kind == RlValueKind.Object;
            // Window.ClientSize / screen sizes are integer pairs — expose as Vec2 so `.x` / `.y` work.
            case Vector2i v2i:
                value = MakeVecCore(rt, 2, v2i.X, v2i.Y, 0f, 0f);
                return value.Kind == RlValueKind.Object;
            case Vector3 v3:
                value = MakeVecCore(rt, 3, v3.X, v3.Y, v3.Z, 0f);
                return value.Kind == RlValueKind.Object;
            case Vector4 v4:
                value = MakeVecCore(rt, 4, v4.X, v4.Y, v4.Z, v4.W);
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
            clr = new Vector2(Component(obj, 0), Component(obj, 1));
            return true;
        }

        if (targetType == typeof(Vector3))
        {
            // Vec2 / Vec3 / Vec4 (Vec2 has z = 0), or any RL struct/class with x and y (z optional),
            // such as a TestVertex struct used as a mesh vertex.
            if (obj.Type.Name is "Vec2" or "Vec3" or "Vec4")
            {
                clr = new Vector3(Component(obj, 0), Component(obj, 1), obj.Type.Name == "Vec2" ? 0f : Component(obj, 2));
                return true;
            }
            if (!obj.HasField("x") || !obj.HasField("y")) return false;
            clr = new Vector3(Component(obj, 0), Component(obj, 1), obj.HasField("z") ? Component(obj, 2) : 0f);
            return true;
        }

        if (targetType == typeof(Vector4))
        {
            if (obj.Type.Name is not ("Vec2" or "Vec3" or "Vec4")) return false;
            float z = obj.Type.Name == "Vec2" ? 0f : Component(obj, 2);
            float w = obj.Type.Name == "Vec4" ? Component(obj, 3) : 1f;
            clr = new Vector4(Component(obj, 0), Component(obj, 1), z, w);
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
            clr = new Quaternion(Component(obj, 0), Component(obj, 1), Component(obj, 2), Component(obj, 3));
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

    /// <summary>
    /// Reads an RL Vec2/Vec3/Vec4, or any struct/class with x and y (z optional), as a Vector3. No boxing:
    /// this is the per-element path for mesh positions coming from a GClass list.
    /// </summary>
    [ThreadStatic] static RlStructInfo? _vecInfo;
    [ThreadStatic] static int _vecX, _vecY, _vecZ;

    public static bool TryReadVector3(RlValue value, out Vector3 result)
    {
        result = default;
        if (value.Kind != RlValueKind.Object) return false;
        var obj = value.AsObject();
        if (obj.Payload != null && obj.PayloadInfo != null)
        {
            // Numeric struct: field positions are cached for the last struct type seen, so a list of
            // one struct type costs one lookup per field for the whole list.
            var info = obj.PayloadInfo;
            if (!ReferenceEquals(info, _vecInfo))
            {
                _vecInfo = info;
                _vecX = info.IndexOf("x");
                _vecY = info.IndexOf("y");
                _vecZ = info.IndexOf("z");
            }
            if (_vecX < 0 || _vecY < 0) return false;
            result = new Vector3(
                (float)info.ReadNumber(obj.Payload, _vecX),
                (float)info.ReadNumber(obj.Payload, _vecY),
                _vecZ >= 0 ? (float)info.ReadNumber(obj.Payload, _vecZ) : 0f);
            return true;
        }
        if (obj.Type.Name is "Vec2" or "Vec3" or "Vec4")
        {
            result = new Vector3(Component(obj, 0), Component(obj, 1), obj.Type.Name == "Vec2" ? 0f : Component(obj, 2));
            return true;
        }
        if (!obj.HasField("x") || !obj.HasField("y")) return false;
        result = new Vector3(Component(obj, 0), Component(obj, 1), obj.HasField("z") ? Component(obj, 2) : 0f);
        return true;
    }

    // Argument readers for the typed host-call path. Each one accepts exactly what TryFromRl accepts for the
    // same target type, and returns the value without boxing.
    public static bool TryReadVector2Arg(RlValue value, out Vector2 result)
    {
        result = default;
        if (value.Kind != RlValueKind.Object) return false;
        var obj = value.AsObject();
        if (!IsRlVec(obj)) return false;
        result = new Vector2(Component(obj, 0), Component(obj, 1));
        return true;
    }

    public static bool TryReadVector3Arg(RlValue value, out Vector3 result)
    {
        result = default;
        if (value.Kind != RlValueKind.Object) return false;
        var obj = value.AsObject();
        if (obj.Type.Name is "Vec2" or "Vec3" or "Vec4")
        {
            result = new Vector3(Component(obj, 0), Component(obj, 1), obj.Type.Name == "Vec2" ? 0f : Component(obj, 2));
            return true;
        }
        if (!obj.HasField("x") || !obj.HasField("y")) return false;
        result = new Vector3(Component(obj, 0), Component(obj, 1), obj.HasField("z") ? Component(obj, 2) : 0f);
        return true;
    }

    public static bool TryReadVector4Arg(RlValue value, out Vector4 result)
    {
        result = default;
        if (value.Kind != RlValueKind.Object) return false;
        var obj = value.AsObject();
        if (obj.Type.Name is not ("Vec2" or "Vec3" or "Vec4")) return false;
        float z = obj.Type.Name == "Vec2" ? 0f : Component(obj, 2);
        float w = obj.Type.Name == "Vec4" ? Component(obj, 3) : 1f;
        result = new Vector4(Component(obj, 0), Component(obj, 1), z, w);
        return true;
    }

    /// <summary>Unchecked read for the typed call path: call only after the matching TryRead… check passed.</summary>
    public static Vector2 ReadVector2Unchecked(RlValue value) { TryReadVector2Arg(value, out var r); return r; }
    public static Vector3 ReadVector3Unchecked(RlValue value) { TryReadVector3Arg(value, out var r); return r; }
    public static Vector4 ReadVector4Unchecked(RlValue value) { TryReadVector4Arg(value, out var r); return r; }

    // Field API, not Fields: numeric RL structs keep their values in the emitted payload.
    static float F(RlObject o, string name) =>
        o.TryGetField(name, out var v) && v.Kind == RlValueKind.Number
            ? (float)v.AsNumber()
            : 0f;

    /// <summary>Same result as <see cref="F"/> (0 when missing or not a number), read by cached slot.</summary>
    static float Component(RlObject o, int which)
    {
        int slot = o.Type.XyzSlots[which];
        if (slot < 0)
            return 0f;
        if (o.Payload != null)
        {
            var info = o.PayloadInfo!;
            if (info.FieldTypes[slot] == typeof(bool))
                return 0f;
            return (float)info.ReadNumber(o.Payload, slot);
        }
        var v = o.Fields.GetSlot(slot);
        return v.Kind == RlValueKind.Number ? (float)v.AsNumber() : 0f;
    }

    static void SetF(RlObject o, string name, float v) =>
        o.SetField(name, RlValue.FromNumber(v));

    // Vec2/Vec3/Vec4 classes per runtime, looked up once. Results are built straight from the class: running
    // the script constructor for every vector returned to script was the dominant cost.
    static object? _vecOwner;
    static RlClassType? _vec2Class, _vec3Class, _vec4Class;

    /// <summary>Builds a Vec2/Vec3/Vec4 result (dim 2–4). Components are written by slot; no per-call arrays.</summary>
    static RlValue MakeVecCore(ResonanceRT rt, int dim, float x, float y, float z, float w)
    {
        if (!ReferenceEquals(_vecOwner, rt))
        {
            _vecOwner = rt;
            _vec2Class = rt.TryGetClass("Vec2", out var c2) ? c2 : null;
            _vec3Class = rt.TryGetClass("Vec3", out var c3) ? c3 : null;
            _vec4Class = rt.TryGetClass("Vec4", out var c4) ? c4 : null;
        }
        var type = dim == 2 ? _vec2Class : dim == 3 ? _vec3Class : _vec4Class;
        if (type == null)
        {
            if (!rt.TryNew(dim == 2 ? "Vec2" : dim == 3 ? "Vec3" : "Vec4", out var fallback))
                return RlValue.Null;
            SetF(fallback, "x", x);
            SetF(fallback, "y", y);
            if (dim >= 3) SetF(fallback, "z", z);
            if (dim == 4) SetF(fallback, "w", w);
            return RlValue.FromObject(fallback);
        }

        var obj = new RlObject(type);
        var slots = type.XyzSlots;
        SetComponent(obj, slots[0], "x", x);
        SetComponent(obj, slots[1], "y", y);
        if (dim >= 3) SetComponent(obj, slots[2], "z", z);
        if (dim == 4) SetComponent(obj, slots[3], "w", w);
        return RlValue.FromObject(obj);
    }

    /// <summary>Vector results of typed host calls: built straight from the value, no boxing.</summary>
    public static RlValue VectorResult2(ResonanceRT rt, Vector2 v) => MakeVecCore(rt, 2, v.X, v.Y, 0f, 0f);
    public static RlValue VectorResult3(ResonanceRT rt, Vector3 v) => MakeVecCore(rt, 3, v.X, v.Y, v.Z, 0f);
    public static RlValue VectorResult4(ResonanceRT rt, Vector4 v) => MakeVecCore(rt, 4, v.X, v.Y, v.Z, v.W);

    static void SetComponent(RlObject obj, int slot, string name, float value)
    {
        if (slot >= 0)
            obj.Fields.SetSlot(slot, RlValue.FromNumber(value));
        else
            SetF(obj, name, value);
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
