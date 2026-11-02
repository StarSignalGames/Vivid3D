module Demo
class MedKit
    float mut charges = 1.0
    float heal = 25.0
end
mut func tryUse(item)
    if item is MedKit m when m.charges > 0.0
        m.charges = m.charges - 1.0
        return m.heal
    end
    return 0.0
end
func main()
    mut kit = new MedKit()
    print(tryUse(kit))
    print(tryUse(kit))
    return 1
end
