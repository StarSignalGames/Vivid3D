module Demo
func parsePositive(n)
    if n <= 0
        throw "expected positive"
    end
    return n
end
func safe(n)
    try
        return parsePositive(n)
    catch e
        print("caught", e)
        return 0
    end
end
func main()
    print(safe(5))
    print(safe(-1))
    return 1
end
