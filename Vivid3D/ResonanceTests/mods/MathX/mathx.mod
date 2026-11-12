module MathX
func fib(n)
    if n <= 1
        return n
    end
    return fib(n - 1) + fib(n - 2)
end
func dumpFib(i, max)
    if i > max
        return 0
    end
    print("fib", i, "=", fib(i))
    return dumpFib(i + 1, max)
end
func div(a, b)
    if b == 0
        throw "divide by zero"
    end
    return a / b
end
func safe(a, b)
    try
        return div(a, b)
    catch e
        print("error", e)
        return 0
    end
end
func toC(f)
    return (f - 32.0) * 5.0 / 9.0
end
func toF(c)
    return c * 9.0 / 5.0 + 32.0
end
func convert(v, toFaren)
    if toFaren
        return toF(v)
    end
    return toC(v)
end
enum Op
    Add
    Sub
    Mul
    Div
end
func eval(op, a, b)
    match op
        when Op.Add
            return a + b
        when Op.Sub
            return a - b
        when Op.Mul
            return a * b
        when Op.Div
            return a / b
        else
            return 0
    end
end
func spawn()
    mut e = new Enemy()
    return e
end
func spawn(hp)
    mut e = new Enemy()
    e.hp = hp
    return e
end
func wave(n, total)
    if n <= 0
        return total
    end
    mut e = spawn(10.0 + n)
    print("spawned hp", e.hp)
    return wave(n - 1, total + e.hp)
end
func ticks(c, n)
    if n <= 0
        return c.hp
    end
    c.apply(-8.0)
    print("after hit", c.hp)
    c.apply(5.0)
    print("after regen", c.hp)
    return ticks(c, n - 1)
end
