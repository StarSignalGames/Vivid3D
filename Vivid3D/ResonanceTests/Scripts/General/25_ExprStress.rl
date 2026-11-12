module Demo
func main()
    mut x = 0
    x = (1 + -2) * -(3 + -4) + 5 * -1
    mut y = ((10 - -5) / (2 + +3)) * -2
    print("x", x, "y", y)
    if x != null and y != null
        print("sum", x + y)
    end
    return x + y
end
