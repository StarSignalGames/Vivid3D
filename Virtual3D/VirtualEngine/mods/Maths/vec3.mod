module Maths
class Vec3
    float mut x = 0.0
    float mut y = 0.0
    float mut z = 0.0

    func operator +()
        mut r = new Vec3()
        r.x = x
        r.y = y
        r.z = z
        return r
    end
    func operator -()
        mut r = new Vec3()
        r.x = 0.0 - x
        r.y = 0.0 - y
        r.z = 0.0 - z
        return r
    end
    func operator +(other)
        try
            mut _ = other.x
            mut r = new Vec3()
            r.x = x + other.x
            r.y = y + other.y
            r.z = z + other.z
            return r
        catch e
            mut r = new Vec3()
            r.x = x + other
            r.y = y + other
            r.z = z + other
            return r
        end
    end
    func operator -(other)
        try
            mut _ = other.x
            mut r = new Vec3()
            r.x = x - other.x
            r.y = y - other.y
            r.z = z - other.z
            return r
        catch e
            mut r = new Vec3()
            r.x = x - other
            r.y = y - other
            r.z = z - other
            return r
        end
    end
    func operator *(other)
        try
            mut _ = other.x
            mut r = new Vec3()
            r.x = x * other.x
            r.y = y * other.y
            r.z = z * other.z
            return r
        catch e
            try
                mut _ = other.m00
                return other * self
            catch e2
                mut r = new Vec3()
                r.x = x * other
                r.y = y * other
                r.z = z * other
                return r
            end
        end
    end
    func operator /(other)
        try
            mut _ = other.x
            mut r = new Vec3()
            r.x = x / other.x
            r.y = y / other.y
            r.z = z / other.z
            return r
        catch e
            mut r = new Vec3()
            r.x = x / other
            r.y = y / other
            r.z = z / other
            return r
        end
    end
    func dot(other)
        return x * other.x + y * other.y + z * other.z
    end
    func cross(other)
        mut r = new Vec3()
        r.x = y * other.z - z * other.y
        r.y = z * other.x - x * other.z
        r.z = x * other.y - y * other.x
        return r
    end

    func length()
        return MathF.Sqrt(x*x + y*y + z*z)
    end

    func lengthSquared()
        return x*x + y*y + z*z
    end

    func normalize()
        mut len = length()
        mut r = new Vec3()
        if len < 0.00000001
            return r
        end
        mut inv = 1.0 / len
        r.x = x * inv
        r.y = y * inv
        r.z = z * inv
        return r
    end

    # Type method: Vec3.Lerp(a, b, t)
    func Lerp(a, b, t)
        mut r = new Vec3()
        r.x = a.x + (b.x - a.x) * t
        r.y = a.y + (b.y - a.y) * t
        r.z = a.z + (b.z - a.z) * t
        return r
    end

    func UnitX()
        mut r = new Vec3()
        r.x = 1.0
        return r
    end

    func UnitY()
        mut r = new Vec3()
        r.y = 1.0
        return r
    end

    func UnitZ()
        mut r = new Vec3()
        r.z = 1.0
        return r
    end

    func Zero()
        return new Vec3()
    end

    func One()
        mut r = new Vec3()
        r.x = 1.0
        r.y = 1.0
        r.z = 1.0
        return r
    end
end

func vec3(x, y, z)
    mut v = new Vec3()
    v.x = x
    v.y = y
    v.z = z
    return v
end
