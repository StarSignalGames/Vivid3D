module EngineDemo
import Maths.Vec3
func main()
    mut a = vec3(1.0, 0.0, 0.0)
    mut b = vec3(0.0, 1.0, 0.0)
    mut c = a * b
    mut x = a.cross(b)
    print("comp", c.x, c.y, c.z)
    print("cross", x.x, x.y, x.z, "dot", a.dot(b))
    return x.z
end
