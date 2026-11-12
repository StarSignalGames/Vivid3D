module Items
enum ItemId
    Potion
    Sword
    Shield
end
enum Drop
    Junk
    Coin
    Relic
end
class Wallet
    float mut gold = 50.0
    mut func pay(cost)
        when cost > 0.0
        when gold >= cost
        gold = gold - cost
    end
end
func price(id)
    match id
        when ItemId.Potion
            return 10.0
        when ItemId.Sword
            return 25.0
        when ItemId.Shield
            return 20.0
        else
            return 0.0
    end
end
func label(id)
    match id
        when ItemId.Potion
            return "Potion"
        when ItemId.Sword
            return "Sword"
        when ItemId.Shield
            return "Shield"
        else
            return "?"
    end
end
mut func buy(w, id)
    mut c = price(id)
    w.pay(c)
    print("bought", label(id), "for", c, "gold left", w.gold)
end
func roll(n)
    if n < 50
        return Drop.Junk
    elif n < 90
        return Drop.Coin
    else
        return Drop.Relic
    end
end
func dropName(d)
    match d
        when Drop.Junk
            return "junk"
        when Drop.Coin
            return "coin"
        when Drop.Relic
            return "relic"
        else
            return "?"
    end
end
