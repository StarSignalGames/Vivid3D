module Demo
class Vec2
    float mut x = 0.0
    float mut y = 0.0
    func operator +(other)
        mut r = new Vec2()
        r.x = x + other.x
        r.y = y + other.y
        return r
    end
end
func main()
    mut a = new Vec2()
    a.x = 1.0
    a.y = 2.0
    mut b = new Vec2()
    b.x = 3.0
    b.y = 4.0
    mut c = a + b
    print(c.x, c.y)
    return c.x
end
