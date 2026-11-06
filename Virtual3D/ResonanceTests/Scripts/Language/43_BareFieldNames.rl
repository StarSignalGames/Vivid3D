module Demo

class Counter
    float mut total = 0.0
    mut label = "c"
    mut extra = null

    func Run(n)
        # Bare field names: reads and writes resolve to the fields of self.
        mut i = 0.0
        while i < n
            total = total + i
            total += 1.0
            i = i + 1.0
        end
        label = label + "!"
        extra = total
        return total
    end

    func Label()
        return label
    end

    func Extra()
        return extra
    end
end

func main()
    mut c = new Counter()
    # sum of 0..3 = 6, plus 4 increments of 1.0 = 10
    if c.Run(4.0) != 10.0
        throw "bare field read/write mismatch"
    end
    if c.Label() != "c!"
        throw "bare string field mismatch"
    end
    if c.Extra() != 10.0
        throw "bare field write mismatch"
    end
    return 0.0
end
