module Demo
func orZero(x)
    if x == null
        return 0
    end
    return x
end
func main()
    print(orZero(null))
    print(orZero(9))
    return 1
end
