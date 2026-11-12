module Demo
class Counter
    float mut _value = 0.0
    property float Value
        get
            return _value
        end
        mut set
            _value = value
        end
    end
end
func main()
    mut c = new Counter()
    c.Value = 42.0
    print(c.Value)
    return c.Value
end
