# Uses preloaded Combat module (no import required)
module Demo
func main()
    mut h = new Hero()
    h.atk = 15.0
    mut g = new Goblin()
    g.hp = 40.0
    h.strike(g)
    h.strike(g)
    h.strike(g)
    print("goblin alive?", g.alive())
    print("via package:", Combat.Hero)
    return g.hp
end
