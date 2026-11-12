module EngineDemo
func main()
    mut v = vec4(1.0, 2.0, 3.0, 4.0)
    mut s = v * 0.5
    print(s.x, s.y, s.z, s.w)
    return s.w
end
