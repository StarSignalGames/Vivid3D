module Maths
class Vec4
    float mut x = 0.0
    float mut y = 0.0
    float mut z = 0.0
    float mut w = 0.0

    func operator +()
        mut r = new Vec4()
        r.x = x
        r.y = y
        r.z = z
        r.w = w
        return r
    end
    func operator -()
        mut r = new Vec4()
        r.x = 0.0 - x
        r.y = 0.0 - y
        r.z = 0.0 - z
        r.w = 0.0 - w
        return r
    end
    # Type checks, not try/catch: a caught error per scalar operation is very slow.
    func operator +(other)
        mut r = new Vec4()
        if other is Vec4
            r.x = x + other.x
            r.y = y + other.y
            r.z = z + other.z
            r.w = w + other.w
        else
            r.x = x + other
            r.y = y + other
            r.z = z + other
            r.w = w + other
        end
        return r
    end
    func operator -(other)
        mut r = new Vec4()
        if other is Vec4
            r.x = x - other.x
            r.y = y - other.y
            r.z = z - other.z
            r.w = w - other.w
        else
            r.x = x - other
            r.y = y - other
            r.z = z - other
            r.w = w - other
        end
        return r
    end
    func operator *(other)
        if other is Matrix4
            return other * self
        end
        mut r = new Vec4()
        if other is Vec4
            r.x = x * other.x
            r.y = y * other.y
            r.z = z * other.z
            r.w = w * other.w
        else
            r.x = x * other
            r.y = y * other
            r.z = z * other
            r.w = w * other
        end
        return r
    end
    func operator /(other)
        mut r = new Vec4()
        if other is Vec4
            r.x = x / other.x
            r.y = y / other.y
            r.z = z / other.z
            r.w = w / other.w
        else
            r.x = x / other
            r.y = y / other
            r.z = z / other
            r.w = w / other
        end
        return r
    end
    func dot(other)
        return x * other.x + y * other.y + z * other.z + w * other.w
    end
end

func vec4(x, y, z, w)
    mut v = new Vec4()
    v.x = x
    v.y = y
    v.z = z
    v.w = w
    return v
end
