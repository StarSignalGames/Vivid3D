module EngineDemo
import Maths
func main()
    mut a = vec2(1.0, 2.0)
    mut b = vec2(3.0, 4.0)
    mut c = a + b
    mut d = a * b
    mut e = a * 2.0
    mut f = -a
    print(c.x, c.y, d.x, d.y, e.x, e.y, f.x, f.y)
    return c.x + c.y
end
