module Demo
struct Vec
    float mut x = 0.0
    float mut y = 0.0
end

class Probe
    mut bias = 1.0

    func Score(n)
        # Numeric locals and struct field reads take the typed path inside this method.
        mut p = new Vec()
        p.x = 3.0
        p.y = 4.0
        mut total = 0.0
        mut k = 0.0
        while k < n
            mut i = 0.0
            while i < 10.0
                total = total + p.x * p.y + i
                i = i + 1.0
            end
            k = k + 1.0
        end
        return total
    end

    func Writes()
        # Field and local writes, plain and compound, all on the typed path.
        mut q = new Vec()
        q.x = 2.0
        q.x += 3.0
        q.y = q.x * 2.0
        mut acc = 1.0
        acc *= 4.0
        acc -= 1.0
        if q.x != 5.0 or q.y != 10.0 or acc != 3.0
            throw "typed struct writes mismatch"
        end
        return acc
    end
end

func main()
    mut pr = new Probe()
    # Each outer iteration adds 10 * (3 * 4) + (0 + 1 + ... + 9) = 165
    if pr.Score(1.0) != 165.0
        throw "typed struct arithmetic mismatch"
    end
    if pr.Score(4.0) != 660.0
        throw "typed struct arithmetic mismatch"
    end
    if pr.Writes() != 3.0
        throw "typed struct writes mismatch"
    end
    return 0.0
end
