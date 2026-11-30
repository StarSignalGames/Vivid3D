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
    # Type checks, not try/catch: a caught error per scalar operation is very slow.
    func operator +(other)
        mut r = new Vec2()
        if other is Vec2
            r.x = x + other.x
            r.y = y + other.y
        else
            r.x = x + other
            r.y = y + other
        end
        return r
    end
    func operator -(other)
        mut r = new Vec2()
        if other is Vec2
            r.x = x - other.x
            r.y = y - other.y
        else
            r.x = x - other
            r.y = y - other
        end
        return r
    end
    func operator *(other)
        if other is Matrix3
            return other * self
        end
        if other is Matrix4
            return other * self
        end
        mut r = new Vec2()
        if other is Vec2
            r.x = x * other.x
            r.y = y * other.y
        else
            r.x = x * other
            r.y = y * other
        end
        return r
    end
    func operator /(other)
        mut r = new Vec2()
        if other is Vec2
            r.x = x / other.x
            r.y = y / other.y
        else
            r.x = x / other
            r.y = y / other
        end
        return r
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
