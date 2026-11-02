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
    func operator +(other)
        try
            mut _ = other.x
            mut r = new Vec4()
            r.x = x + other.x
            r.y = y + other.y
            r.z = z + other.z
            r.w = w + other.w
            return r
        catch e
            mut r = new Vec4()
            r.x = x + other
            r.y = y + other
            r.z = z + other
            r.w = w + other
            return r
        end
    end
    func operator -(other)
        try
            mut _ = other.x
            mut r = new Vec4()
            r.x = x - other.x
            r.y = y - other.y
            r.z = z - other.z
            r.w = w - other.w
            return r
        catch e
            mut r = new Vec4()
            r.x = x - other
            r.y = y - other
            r.z = z - other
            r.w = w - other
            return r
        end
    end
    func operator *(other)
        try
            mut _ = other.x
            mut r = new Vec4()
            r.x = x * other.x
            r.y = y * other.y
            r.z = z * other.z
            r.w = w * other.w
            return r
        catch e
            try
                mut _ = other.m00
                return other * self
            catch e2
                mut r = new Vec4()
                r.x = x * other
                r.y = y * other
                r.z = z * other
                r.w = w * other
                return r
            end
        end
    end
    func operator /(other)
        try
            mut _ = other.x
            mut r = new Vec4()
            r.x = x / other.x
            r.y = y / other.y
            r.z = z / other.z
            r.w = w / other.w
            return r
        catch e
            mut r = new Vec4()
            r.x = x / other
            r.y = y / other
            r.z = z / other
            r.w = w / other
            return r
        end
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
