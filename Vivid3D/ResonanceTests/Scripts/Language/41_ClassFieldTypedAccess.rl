module Demo

class Base
    float mut a = 1.0
    mut label = "base"

    func Grow(k)
        # Numeric self fields take the typed slot path; `label` stays dynamic.
        mut i = 0.0
        while i < k
            self.a = self.a + 2.0
            self.a += 1.0
            i = i + 1.0
        end
        return self.a
    end

    func Name()
        return self.label
    end
end

class Derived < Base
    float mut b = 10.0

    func Mix()
        self.b = self.b * 2.0
        return self.a + self.b
    end
end

func main()
    mut d = new Derived()
    # Base method on a Derived instance: slot of `a` must be the same as on Base.
    # a: 1 + 3 iterations * (2 + 1) = 10
    if d.Grow(3.0) != 10.0
        throw "typed self field update mismatch"
    end
    # b: 10 * 2 = 20, then a + b = 30
    if d.Mix() != 30.0
        throw "typed self field read in subclass mismatch"
    end
    if d.Name() != "base"
        throw "dynamic self field mismatch"
    end
    # Undeclared dynamic fields still work through the overflow store.
    d.extra = 5.0
    if d.extra != 5.0
        throw "dynamic field store mismatch"
    end
    return 0.0
end
