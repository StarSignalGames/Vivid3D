module Demo
# foreach over List / Array (with and without parens / type name)
func main()
    mut L = [1.0, 2.0, 3.0]
    L.add(4.0)
    mut s = 0.0
    foreach x in L
        s = s + x
    end

    mut A = new Array(10.0, 20.0)
    foreach(y in A)
        s = s + y
    end

    mut names = new List()
    names.add("a")
    names.add("b")
    mut n = 0.0
    foreach item in names
        n = n + 1.0
    end

    print("foreach sum", s, "names", n)
    return s + n
end
