module Demo
virtual class Character
    float mut health = 100.0
end
class Player < Character
end
func main()
    mut p = new Player()
    print("inherited health", p.health)
    return p.health
end
