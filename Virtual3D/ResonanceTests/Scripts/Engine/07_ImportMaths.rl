module EngineDemo
import Maths
import Maths.Matrix4 as M4
func main()
    mut v = new Maths.Vec3()
    v.x = 1.0
    v.y = 1.0
    v.z = 1.0
    mut m = new M4()
    mut r = m * v
    print(r.x, r.y, r.z)
    return r.x
end
