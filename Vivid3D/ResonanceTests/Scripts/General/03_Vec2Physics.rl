module Demo
func main()
    mut pos = new SimVec2()
    mut vel = new SimVec2()
    vel.x = 3.0
    vel.y = -2.0
    pos = step(pos, vel, 0)
    print("pos", pos.x, pos.y, "len2", pos.len2())
    return pos.x
end
