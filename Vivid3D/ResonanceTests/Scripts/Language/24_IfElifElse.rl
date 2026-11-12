module Demo
func sign(n)
    if n > 0
        return 1
    elif n < 0
        return -1
    else
        return 0
    end
end
func main()
    print(sign(5), sign(-2), sign(0))
    return sign(5)
end
