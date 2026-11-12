module Demo
func main()
    mut c = new Circle()
    c.r = 2.0
    mut r = new Rect()
    r.w = 3.0
    r.h = 4.0
    showShape(c)
    showShape(r)
    return r.area()
end
