module Demo
func main()
    mut w = new Wallet()
    buy(w, ItemId.Potion)
    buy(w, ItemId.Sword)
    return w.gold
end
