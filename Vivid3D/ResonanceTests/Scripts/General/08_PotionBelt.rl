module Demo
func main()
    mut h = new Hero()
    h.hp = 40.0
    mut med = new MedKit()
    mut mana = new ManaFlask()
    useItem(h, med)
    useItem(h, mana)
    useItem(h, mana)
    return h.hp
end
