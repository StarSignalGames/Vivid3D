module Demo
virtual class Character
    float mut health = 100.0
    virtual func name()
        return "char"
    end
end
class Hero < Character
    override func name()
        return base.name() + ":hero"
    end
    mut func hurt(n)
        this.health = this.health - n
    end
end
func main()
    mut h = new Hero()
    h.hurt(5.0)
    print(h.name(), h.health)
    return h.health
end
