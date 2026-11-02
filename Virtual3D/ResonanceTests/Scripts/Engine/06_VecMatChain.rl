module EngineDemo
func main()
    mut v1 = vec3(2.0, 2.0, 2.0)
    mut v2 = vec3(0.5, 0.5, 0.5)
    mut m = mat3Scale(3.0)
    mut result = v1 * v2 * m
    print(result.x, result.y, result.z)
    return result.x
end
