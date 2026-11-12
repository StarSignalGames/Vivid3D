module EngineDemo
func main()
    mut t = mat4Translate(10.0, 20.0, 30.0)
    mut v = vec3(1.0, 2.0, 3.0)
    mut r = t * v
    mut p = vec4(1.0, 2.0, 3.0, 1.0)
    mut q = t * p
    print(r.x, r.y, r.z, q.x, q.w)
    return r.x
end
