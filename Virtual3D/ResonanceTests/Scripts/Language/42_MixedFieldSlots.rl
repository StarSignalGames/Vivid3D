module Demo

class Item
    mut Name = "item"
    mut Subs = null
end

class Screen
    mut _selected = null
    int mut _selectedSubIndex = -1
    mut _selectedId = null
    float mut _layX = 0.0

    func Select(quest)
        this._selected = quest
        this._selectedId = quest.Name
        this._selectedSubIndex = -1
        this._layX = 2.0
    end

    func Pick(index)
        this._selectedSubIndex = index
        this._layX = this._layX + 1.0
    end

    func Current()
        return this._selected
    end
end

class SubScreen < Screen
    float mut _extra = 0.0

    func Touch()
        this._extra = this._extra + 1.0
        this.Pick(3.0)
    end
end

func main()
    mut s = new SubScreen()
    mut it = new Item()
    s.Select(it)
    if s.Current() == null or s.Current().Name != "item"
        throw "object field clobbered by typed write"
    end
    s.Pick(2.0)
    s.Touch()
    if s.Current().Name != "item"
        throw "object field clobbered after typed subclass write"
    end
    return 0.0
end
