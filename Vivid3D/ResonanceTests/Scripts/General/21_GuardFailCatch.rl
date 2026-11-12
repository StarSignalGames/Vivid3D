module Demo
func main()
    mut g = new Gate()
    print(tryEnter(g, 1))
    print(tryEnter(g, 0))
    return 1
end
