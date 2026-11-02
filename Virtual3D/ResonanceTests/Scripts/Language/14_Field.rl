module Demo
class Counter
    float mut value = 3.0
end
func main()
    mut c = new Counter()
    print(c.value)
    return c.value
end
