module Demo
# `this` is identical to `self` — receiver for fields and methods
class Box
    float mut n = 0.0
    mut func bump()
        this.n = this.n + 1.0
        self.n = this.n + 1.0
    end
    func value()
        return this.n
    end
end

func main()
    mut b = new Box()
    b.bump()
    print("this/self", b.value())
    return b.value()
end
