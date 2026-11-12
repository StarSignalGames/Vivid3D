module Demo
enum Kind
    A
    B
end
func label(k)
    match k
        when Kind.A
            return "A"
        when Kind.B
            return "B"
        else
            return "?"
    end
end
func main()
    print(label(Kind.A))
    print(label(Kind.B))
    return 1
end
