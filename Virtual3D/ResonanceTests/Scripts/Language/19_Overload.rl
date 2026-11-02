module Demo
func describe(x)
    return "one"
end
func describe(x, label)
    return label
end
func main()
    print(describe(1))
    print(describe(1, "two"))
    return 1
end
