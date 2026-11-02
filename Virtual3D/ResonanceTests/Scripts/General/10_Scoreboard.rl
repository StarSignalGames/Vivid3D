module Demo
func main()
    mut a = new Player()
    a.name = "Ada"
    a.score = 92.0
    mut b = new Player()
    b.name = "Bob"
    b.score = 47.0
    print(a.name, a.score, rank(a.score))
    print(b.name, b.score, rank(b.score))
    return a.score
end
