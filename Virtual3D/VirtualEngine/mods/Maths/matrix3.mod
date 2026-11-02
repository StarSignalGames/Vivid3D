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

    func operator *(other)
        try
            mut _ = other.m00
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
        catch e
            try
                mut _ = other.x
                mut r = new Vec3()
                r.x = m00 * other.x + m01 * other.y + m02 * other.z
                r.y = m10 * other.x + m11 * other.y + m12 * other.z
                r.z = m20 * other.x + m21 * other.y + m22 * other.z
                return r
            catch e2
                mut r = new Matrix3()
                r.m00 = m00 * other
                r.m10 = m10 * other
                r.m20 = m20 * other
                r.m01 = m01 * other
                r.m11 = m11 * other
                r.m21 = m21 * other
                r.m02 = m02 * other
                r.m12 = m12 * other
                r.m22 = m22 * other
                return r
            end
        end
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
