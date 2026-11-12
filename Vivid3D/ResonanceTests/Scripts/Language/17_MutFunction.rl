module Demo
class Counter
    float mut value = 0.0
    mut func bump()
        value = value + 1.0
    end
end
func main()
    mut c = new Counter()
    c.bump()
    c.bump()
    print(c.value)
    return c.value
end
