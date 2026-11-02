module Util
class Handle
    float mut open = 0.0
    float mut uses = 0.0
    mut func acquire()
        open = 1.0
        print("acquired")
    end
    mut func use()
        when open == 1.0
        uses = uses + 1.0
        print("use", uses)
    end
    mut func dispose()
        open = 0.0
        print("disposed")
    end
end
class Timer
    float mut t = 0.0
    float mut max = 5.0
    mut func tick(dt)
        when dt > 0.0
        t = t + dt
        if t > max
            t = max
        end
    end
    func done()
        return t >= max
    end
end
func runTimer(timer, n)
    if n <= 0
        return timer.t
    end
    timer.tick(1.25)
    print("t", timer.t, "done", timer.done())
    return runTimer(timer, n - 1)
end
class Stats
    float mut str = 5.0
    float mut agi = 5.0
    float mut _bonus = 0.0
    property float Bonus
        get
            return _bonus
        end
        mut set
            _bonus = value
        end
    end
    func power()
        return str * 2.0 + agi + _bonus
    end
end
class Player
    float mut score = 0.0
    mut name = "p"
end
func rank(s)
    if s >= 100.0
        return "S"
    elif s >= 80.0
        return "A"
    elif s >= 50.0
        return "B"
    else
        return "C"
    end
end
class Member
    mut name = "?"
    float mut power = 1.0
end
func makeMember(name, power)
    mut m = new Member()
    m.name = name
    m.power = power
    return m
end
func totalPower(a, b, c)
    return a.power + b.power + c.power
end
class Gate
    mut func enter(key)
        when key > 0
        print("opened")
        return 1
    end
end
func tryEnter(g, key)
    try
        return g.enter(key)
    catch e
        print("guard failed:", e)
        return 0
    end
end
virtual class A
    virtual func id()
        return "A"
    end
end
virtual class B < A
    override func id()
        return base.id() + ">B"
    end
end
class C < B
    override func id()
        return base.id() + ">C"
    end
end
