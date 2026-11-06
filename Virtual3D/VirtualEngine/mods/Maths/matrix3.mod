module Maths
# Column-major 3x3. Columns: (m00,m10,m20), (m01,m11,m21), (m02,m12,m22)
class Matrix3
    float mut m00 = 1.0
    float mut m10 = 0.0
    float mut m20 = 0.0
    float mut m01 = 0.0
    float mut m11 = 1.0
    float mut m21 = 0.0
    float mut m02 = 0.0
    float mut m12 = 0.0
    float mut m22 = 1.0

    # Type checks, not try/catch: a caught error per scalar operation is very slow.
    func operator *(other)
        if other is Matrix3
            mut r = new Matrix3()
            r.m00 = m00 * other.m00 + m01 * other.m10 + m02 * other.m20
            r.m10 = m10 * other.m00 + m11 * other.m10 + m12 * other.m20
            r.m20 = m20 * other.m00 + m21 * other.m10 + m22 * other.m20
            r.m01 = m00 * other.m01 + m01 * other.m11 + m02 * other.m21
            r.m11 = m10 * other.m01 + m11 * other.m11 + m12 * other.m21
            r.m21 = m20 * other.m01 + m21 * other.m11 + m22 * other.m21
            r.m02 = m00 * other.m02 + m01 * other.m12 + m02 * other.m22
            r.m12 = m10 * other.m02 + m11 * other.m12 + m12 * other.m22
            r.m22 = m20 * other.m02 + m21 * other.m12 + m22 * other.m22
            return r
        end
        if other is Vec3
            mut v = new Vec3()
            v.x = m00 * other.x + m01 * other.y + m02 * other.z
            v.y = m10 * other.x + m11 * other.y + m12 * other.z
            v.z = m20 * other.x + m21 * other.y + m22 * other.z
            return v
        end
        mut s = new Matrix3()
        s.m00 = m00 * other
        s.m10 = m10 * other
        s.m20 = m20 * other
        s.m01 = m01 * other
        s.m11 = m11 * other
        s.m21 = m21 * other
        s.m02 = m02 * other
        s.m12 = m12 * other
        s.m22 = m22 * other
        return s
    end
end

func mat3Identity()
    return new Matrix3()
end

func mat3Scale(s)
    mut m = new Matrix3()
    m.m00 = s
    m.m11 = s
    m.m22 = s
    return m
end
