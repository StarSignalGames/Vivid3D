module Maths
class Vec2
    float mut x = 0.0
    float mut y = 0.0

    func operator +()
        mut r = new Vec2()
        r.x = x
        r.y = y
        return r
    end
    func operator -()
        mut r = new Vec2()
        r.x = 0.0 - x
        r.y = 0.0 - y
        return r
    end
    func operator +(other)
        try
            mut _ = other.x
            mut r = new Vec2()
            r.x = x + other.x
            r.y = y + other.y
            return r
        catch e
            mut r = new Vec2()
            r.x = x + other
            r.y = y + other
            return r
        end
    end
    func operator -(other)
        try
            mut _ = other.x
            mut r = new Vec2()
            r.x = x - other.x
            r.y = y - other.y
            return r
        catch e
            mut r = new Vec2()
            r.x = x - other
            r.y = y - other
            return r
        end
    end
    func operator *(other)
        try
            mut _ = other.x
            mut r = new Vec2()
            r.x = x * other.x
            r.y = y * other.y
            return r
        catch e
            try
                mut _ = other.m00
                return other * self
            catch e2
                mut r = new Vec2()
                r.x = x * other
                r.y = y * other
                return r
            end
        end
    end
    func operator /(other)
        try
            mut _ = other.x
            mut r = new Vec2()
            r.x = x / other.x
            r.y = y / other.y
            return r
        catch e
            mut r = new Vec2()
            r.x = x / other
            r.y = y / other
            return r
        end
    end
    func dot(other)
        return x * other.x + y * other.y
    end
    func length()
        return (x * x + y * y)
    end
end

func vec2(x, y)
    mut v = new Vec2()
    v.x = x
    v.y = y
    return v
end
