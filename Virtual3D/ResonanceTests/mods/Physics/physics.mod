module Physics
class SimVec2
    float mut x = 0.0
    float mut y = 0.0
    func operator +(other)
        mut r = new SimVec2()
        r.x = x + other.x
        r.y = y + other.y
        return r
    end
    mut func scale(s)
        x = x * s
        y = y * s
    end
    func len2()
        return x * x + y * y
    end
end
func step(pos, vel, n)
    if n >= 3
        return pos
    end
    mut next = pos + vel
    return step(next, vel, n + 1)
end
