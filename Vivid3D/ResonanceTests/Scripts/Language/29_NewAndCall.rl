module Demo
class Enemy
    float mut health = 100.0
    mut func take(amount)
        when amount > 0.0
        health = health - amount
    end
end
func main()
    mut e = new Enemy()
    e.take(10.0)
    print(e.health)
    return e.health
end
