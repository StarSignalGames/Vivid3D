module Demo
func main()
    mut s = new Stats()
    s.str = 8.0
    s.agi = 6.0
    s.Bonus = 3.0
    print("power", s.power())
    return s.power()
end
