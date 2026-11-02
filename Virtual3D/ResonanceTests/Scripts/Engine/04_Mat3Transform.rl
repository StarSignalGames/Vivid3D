module EngineDemo
func main()
    mut m = mat3Scale(2.0)
    mut v = vec3(1.0, 2.0, 3.0)
    mut r = m * v
    mut m2 = m * m
    print(r.x, r.y, r.z, m2.m00)
    return r.x
end
