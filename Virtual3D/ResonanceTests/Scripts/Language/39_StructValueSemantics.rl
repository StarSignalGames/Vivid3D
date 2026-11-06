module Demo
struct Point
    float mut x = 0.0
    float mut y = 0.0
end

class Holder
    mut p = null
end

func main()
    # Local assignment copies a struct: changing the copy leaves the original alone.
    mut a = new Point()
    a.x = 1.0
    mut b = a
    b.x = 9.0
    if a.x != 1.0
        throw "struct local assignment did not copy"
    end

    # Field store copies a struct: changing the original leaves the stored value alone.
    mut h = new Holder()
    h.p = a
    a.x = 5.0
    if h.p.x != 1.0
        throw "struct field store did not copy"
    end

    return 0.0
end
