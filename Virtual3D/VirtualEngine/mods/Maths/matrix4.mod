module Maths
# Column-major 4x4
class Matrix4
    float mut m00 = 1.0
    float mut m10 = 0.0
    float mut m20 = 0.0
    float mut m30 = 0.0
    float mut m01 = 0.0
    float mut m11 = 1.0
    float mut m21 = 0.0
    float mut m31 = 0.0
    float mut m02 = 0.0
    float mut m12 = 0.0
    float mut m22 = 1.0
    float mut m32 = 0.0
    float mut m03 = 0.0
    float mut m13 = 0.0
    float mut m23 = 0.0
    float mut m33 = 1.0

    func operator *(other)
        try
            mut _ = other.m00
            mut r = new Matrix4()
            r.m00 = m00*other.m00 + m01*other.m10 + m02*other.m20 + m03*other.m30
            r.m10 = m10*other.m00 + m11*other.m10 + m12*other.m20 + m13*other.m30
            r.m20 = m20*other.m00 + m21*other.m10 + m22*other.m20 + m23*other.m30
            r.m30 = m30*other.m00 + m31*other.m10 + m32*other.m20 + m33*other.m30
            r.m01 = m00*other.m01 + m01*other.m11 + m02*other.m21 + m03*other.m31
            r.m11 = m10*other.m01 + m11*other.m11 + m12*other.m21 + m13*other.m31
            r.m21 = m20*other.m01 + m21*other.m11 + m22*other.m21 + m23*other.m31
            r.m31 = m30*other.m01 + m31*other.m11 + m32*other.m21 + m33*other.m31
            r.m02 = m00*other.m02 + m01*other.m12 + m02*other.m22 + m03*other.m32
            r.m12 = m10*other.m02 + m11*other.m12 + m12*other.m22 + m13*other.m32
            r.m22 = m20*other.m02 + m21*other.m12 + m22*other.m22 + m23*other.m32
            r.m32 = m30*other.m02 + m31*other.m12 + m32*other.m22 + m33*other.m32
            r.m03 = m00*other.m03 + m01*other.m13 + m02*other.m23 + m03*other.m33
            r.m13 = m10*other.m03 + m11*other.m13 + m12*other.m23 + m13*other.m33
            r.m23 = m20*other.m03 + m21*other.m13 + m22*other.m23 + m23*other.m33
            r.m33 = m30*other.m03 + m31*other.m13 + m32*other.m23 + m33*other.m33
            return r
        catch e
            try
                mut _ = other.w
                mut r = new Vec4()
                r.x = m00*other.x + m01*other.y + m02*other.z + m03*other.w
                r.y = m10*other.x + m11*other.y + m12*other.z + m13*other.w
                r.z = m20*other.x + m21*other.y + m22*other.z + m23*other.w
                r.w = m30*other.x + m31*other.y + m32*other.z + m33*other.w
                return r
            catch e2
                try
                    mut _ = other.x
                    mut r = new Vec3()
                    r.x = m00*other.x + m01*other.y + m02*other.z + m03
                    r.y = m10*other.x + m11*other.y + m12*other.z + m13
                    r.z = m20*other.x + m21*other.y + m22*other.z + m23
                    return r
                catch e3
                    mut r = new Matrix4()
                    r.m00 = m00*other
                    r.m10 = m10*other
                    r.m20 = m20*other
                    r.m30 = m30*other
                    r.m01 = m01*other
                    r.m11 = m11*other
                    r.m21 = m21*other
                    r.m31 = m31*other
                    r.m02 = m02*other
                    r.m12 = m12*other
                    r.m22 = m22*other
                    r.m32 = m32*other
                    r.m03 = m03*other
                    r.m13 = m13*other
                    r.m23 = m23*other
                    r.m33 = m33*other
                    return r
                end
            end
        end
    end

    func ExtractRotation()
        mut r = new Quaternion()
        mut tr = m00 + m11 + m22
        if tr > 0.0
            mut s = 0.5 / MathF.Sqrt(tr + 1.0)
            r.w = 0.25 / s
            r.x = (m21 - m12) * s
            r.y = (m02 - m20) * s
            r.z = (m10 - m01) * s
        elif m00 > m11 and m00 > m22
            mut s2 = 2.0 * MathF.Sqrt(1.0 + m00 - m11 - m22)
            r.w = (m21 - m12) / s2
            r.x = 0.25 * s2
            r.y = (m01 + m10) / s2
            r.z = (m02 + m20) / s2
        elif m11 > m22
            mut s3 = 2.0 * MathF.Sqrt(1.0 + m11 - m00 - m22)
            r.w = (m02 - m20) / s3
            r.x = (m01 + m10) / s3
            r.y = 0.25 * s3
            r.z = (m12 + m21) / s3
        else
            mut s4 = 2.0 * MathF.Sqrt(1.0 + m22 - m00 - m11)
            r.w = (m10 - m01) / s4
            r.x = (m02 + m20) / s4
            r.y = (m12 + m21) / s4
            r.z = 0.25 * s4
        end
        return r
    end

    func ExtractTranslation()
        mut v = new Vec3()
        v.x = m03
        v.y = m13
        v.z = m23
        return v
    end

    func ExtractScale()
        mut v = new Vec3()
        v.x = MathF.Sqrt(m00*m00 + m10*m10 + m20*m20)
        v.y = MathF.Sqrt(m01*m01 + m11*m11 + m21*m21)
        v.z = MathF.Sqrt(m02*m02 + m12*m12 + m22*m22)
        return v
    end

    func CreateFromQuaternion(q)
        mut x = q.x
        mut y = q.y
        mut z = q.z
        mut w = q.w
        mut xx = x * x
        mut yy = y * y
        mut zz = z * z
        mut xy = x * y
        mut xz = x * z
        mut yz = y * z
        mut wx = w * x
        mut wy = w * y
        mut wz = w * z
        mut m = new Matrix4()
        m.m00 = 1.0 - 2.0 * (yy + zz)
        m.m10 = 2.0 * (xy + wz)
        m.m20 = 2.0 * (xz - wy)
        m.m01 = 2.0 * (xy - wz)
        m.m11 = 1.0 - 2.0 * (xx + zz)
        m.m21 = 2.0 * (yz + wx)
        m.m02 = 2.0 * (xz + wy)
        m.m12 = 2.0 * (yz - wx)
        m.m22 = 1.0 - 2.0 * (xx + yy)
        return m
    end
end

func mat4Identity()
    return new Matrix4()
end

func mat4Translate(x, y, z)
    mut m = new Matrix4()
    m.m03 = x
    m.m13 = y
    m.m23 = z
    return m
end

func mat4Scale(s)
    mut m = new Matrix4()
    m.m00 = s
    m.m11 = s
    m.m22 = s
    return m
end
