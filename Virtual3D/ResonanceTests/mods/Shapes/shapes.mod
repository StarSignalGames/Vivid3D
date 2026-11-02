module Shapes
virtual class Shape
    virtual func area()
        return 0.0
    end
    virtual func tag()
        return "shape"
    end
end
class Circle < Shape
    float mut r = 1.0
    override func area()
        return 3.14159 * r * r
    end
    override func tag()
        return "circle"
    end
end
class Rect < Shape
    float mut w = 1.0
    float mut h = 1.0
    override func area()
        return w * h
    end
    override func tag()
        return "rect"
    end
end
func showShape(s)
    print(s.tag(), "area", s.area())
end
