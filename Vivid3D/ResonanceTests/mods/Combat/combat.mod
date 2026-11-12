module Combat
# Exported for Language import-type / alias tests
class DamageInfo
    float mut amount = 0.0
    float mut armor = 0.0
end
virtual class Actor
    float mut hp = 100.0
    float mut atk = 10.0
    virtual func name()
        return "actor"
    end
    mut func alive()
        return hp > 0.0
    end
end
class Hero < Actor
    float mut mp = 10.0
    override func name()
        return "Hero"
    end
    mut func strike(target)
        when self.alive()
        when target.alive()
        target.hp = target.hp - self.atk
        print(self.name(), "hits for", self.atk, "->", target.hp)
    end
    mut func hurt(n)
        self.hp = self.hp - n
    end
end
class Goblin < Actor
    override func name()
        return "Goblin"
    end
end
class Enemy
    float mut health = 100.0
    float mut hp = 10.0
    mut func take(amount)
        when amount > 0.0
        health = health - amount
    end
end
class MedKit
    float mut charges = 2.0
    float heal = 30.0
end
class ManaFlask
    float mut charges = 1.0
    float mana = 50.0
end
class Combatant
    float mut hp = 50.0
    float mut max = 100.0
    mut func apply(delta)
        hp = hp + delta
        if hp < 0.0
            hp = 0.0
        end
        if hp > max
            hp = max
        end
    end
end
func damage(amount)
    return amount
end
func damage(amount, armor)
    mut d = amount - armor
    if d < 0.0
        return 0.0
    end
    return d
end
func damage(amount, armor, crit)
    mut d = damage(amount, armor)
    if crit
        return d * 2.0
    end
    return d
end
mut func useItem(hero, item)
    if item is MedKit m when m.charges > 0.0
        m.charges = m.charges - 1.0
        hero.hp = hero.hp + m.heal
        print("healed to", hero.hp)
        return 1
    end
    if item is ManaFlask f when f.charges > 0.0
        f.charges = f.charges - 1.0
        hero.mp = hero.mp + f.mana
        print("mana to", hero.mp)
        return 2
    end
    print("no use")
    return 0
end
