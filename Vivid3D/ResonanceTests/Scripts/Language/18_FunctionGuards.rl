module Demo
class Vial
    float mut amount = 10.0
    mut func drink(dose)
        when dose > 0.0
        when amount >= dose
        amount = amount - dose
    end
end
func main()
    mut v = new Vial()
    v.drink(3.0)
    print("left", v.amount)
    return v.amount
end
